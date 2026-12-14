using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>Solves a bounded convex displacement problem on one canonical region.</summary>
    internal static class SummitConstraintSolver
    {
        internal const int MAX_REGION_SAMPLES = 1048576;
        private const int MAX_ACTIVE_PASSES = 64;
        private const int MAX_CG_ITERATIONS = 6000;
        private const int MAX_TOTAL_ITERATIONS = 60000;
        private const double BOUND_TOLERANCE = 0.0001d;
        private const double KKT_TOLERANCE = 0.001d;
        private const double MIN_TERRAIN_COUPLING = 0.5d;
        private const double PREDICTED_BOUND_TOLERANCE = 0.05d;
        private const int MAX_EARLY_TRANSITIONS = 8;
        private const int MAX_PREDICTOR_CHECKS_PER_PASS = 2;
        private const int RESERVED_STRICT_PASSES = 16;

        internal static double DeformationLength(double influenceRadius) => influenceRadius / 3d;

        // A = M + L + L K L. L is the symmetric weighted graph Laplacian.
        // Fixed cells are included in every operator evaluation, including halo rows.
        internal sealed class Operator
        {
            private readonly int _width, _depth;
            private readonly double[] _mass, _curvature, _east, _north, _degree, _diagonal, _work;
            internal int Count => _mass.Length;
            internal int Width => _width;
            internal int Depth => _depth;
            internal double OriginalEast(int i) => _east[i];
            internal double OriginalNorth(int i) => _north[i];
            internal double Mass(int i) => _mass[i];
            internal double Curvature(int i) => _curvature[i];
            internal double Shift(int i) => Math.Sqrt(_mass[i]);
            internal double East(int i) => _east[i] * 0.5d * (Math.Sqrt(_curvature[i]) + Math.Sqrt(_curvature[i + 1]));
            internal double North(int i) => _north[i] * 0.5d * (Math.Sqrt(_curvature[i]) + Math.Sqrt(_curvature[i + _width]));

            internal Operator(int width, int depth, int spacing, float[] heights,
                float[] preservation, float[] influence, byte[] allowed)
            {
                _width = width;
                _depth = depth;
                var count = checked(width * depth);
                _mass = new double[count];
                _curvature = new double[count];
                _east = new double[count];
                _north = new double[count];
                _degree = new double[count];
                _diagonal = new double[count];
                _work = new double[count];

                double Weight(int a, int b)
                {
                    var p = Math.Max(preservation[a], preservation[b]);
                    var slope = ((double)heights[a] - heights[b]) / spacing;
                    return Math.Max(MIN_TERRAIN_COUPLING, 1d / (1d + 4d * p * slope * slope));
                }

                for (var z = 0; z < depth; z++)
                    for (var x = 0; x < width; x++)
                    {
                        var i = z * width + x;
                        // A constant-coefficient interior has the characteristic
                        // deformation length ell in physical metres. Keep the
                        // existing fixed-exterior coefficients and halo rows.
                        var ell = DeformationLength(Math.Max(spacing, influence[i]));
                        var ratio = ell / spacing;
                        _mass[i] = allowed[i] == 0 ? 1d : 0.5d / (ratio * ratio);
                        _curvature[i] = allowed[i] == 0 ? 1d : 0.5d * ratio * ratio;
                        if (x + 1 < width)
                        {
                            var w = Weight(i, i + 1);
                            _east[i] = w;
                            _degree[i] += w;
                            _degree[i + 1] += w;
                        }
                        if (z + 1 < depth)
                        {
                            var w = Weight(i, i + width);
                            _north[i] = w;
                            _degree[i] += w;
                            _degree[i + width] += w;
                        }
                    }

                for (var z = 0; z < depth; z++)
                    for (var x = 0; x < width; x++)
                    {
                        var i = z * width + x;
                        var degree = _degree[i];
                        var diagonal = _mass[i] + degree + _curvature[i] * degree * degree;
                        if (x > 0) diagonal += _curvature[i - 1] * _east[i - 1] * _east[i - 1];
                        if (x + 1 < width) diagonal += _curvature[i + 1] * _east[i] * _east[i];
                        if (z > 0) diagonal += _curvature[i - width] * _north[i - width] * _north[i - width];
                        if (z + 1 < depth) diagonal += _curvature[i + width] * _north[i] * _north[i];
                        _diagonal[i] = diagonal;
                    }
            }

            internal double Diagonal(int i) => _diagonal[i];

            private void Laplacian(double[] input, double[] output)
            {
                for (var z = 0; z < _depth; z++)
                    for (var x = 0; x < _width; x++)
                    {
                        var i = z * _width + x;
                        var value = _degree[i] * input[i];
                        if (x > 0) value -= _east[i - 1] * input[i - 1];
                        if (x + 1 < _width) value -= _east[i] * input[i + 1];
                        if (z > 0) value -= _north[i - _width] * input[i - _width];
                        if (z + 1 < _depth) value -= _north[i] * input[i + _width];
                        output[i] = value;
                    }
            }

            internal void Multiply(double[] input, double[] output)
            {
                Laplacian(input, _work);
                for (var i = 0; i < Count; i++)
                {
                    output[i] = _mass[i] * input[i] + _work[i];
                    _work[i] *= _curvature[i];
                }
                for (var z = 0; z < _depth; z++)
                    for (var x = 0; x < _width; x++)
                    {
                        var i = z * _width + x;
                        var value = _degree[i] * _work[i];
                        if (x > 0) value -= _east[i - 1] * _work[i - 1];
                        if (x + 1 < _width) value -= _east[i] * _work[i + 1];
                        if (z > 0) value -= _north[i - _width] * _work[i - _width];
                        if (z + 1 < _depth) value -= _north[i] * _work[i + _width];
                        output[i] += value;
                    }
            }
        }

        // B is a positive shifted weighted graph Laplacian on the current
        // free variables. Its Galerkin coarse operators use piecewise-constant
        // 2x2 aggregates. Two identical symmetric V-cycles approximate B^-2.
        // This is a fixed SPD preconditioner within one active-set pass.
        internal sealed class Multigrid
        {
            internal sealed class Level
            {
                internal readonly int Width, Depth, Count;
                internal readonly byte[] Present;
                internal readonly double[] Shift, East, North, Diagonal, Rhs, Solution;
                internal Level Coarse;
                internal double[] Factor;

                internal Level(int width, int depth)
                {
                    Width = width;
                    Depth = depth;
                    Count = checked(width * depth);
                    Present = new byte[Count];
                    Shift = new double[Count];
                    East = new double[Count];
                    North = new double[Count];
                    Diagonal = new double[Count];
                    Rhs = new double[Count];
                    Solution = new double[Count];
                }

                internal void Finish()
                {
                    for (var z = 0; z < Depth; z++)
                        for (var x = 0; x < Width; x++)
                        {
                            var i = z * Width + x;
                            if (Present[i] == 0) { Diagonal[i] = 1d; continue; }
                            var d = Shift[i];
                            if (x > 0) d += East[i - 1];
                            if (x + 1 < Width) d += East[i];
                            if (z > 0) d += North[i - Width];
                            if (z + 1 < Depth) d += North[i];
                            Diagonal[i] = d;
                        }
                }

                internal double NeighbourSum(int i, int x, int z)
                {
                    double sum = 0d;
                    if (x > 0) sum += East[i - 1] * Solution[i - 1];
                    if (x + 1 < Width) sum += East[i] * Solution[i + 1];
                    if (z > 0) sum += North[i - Width] * Solution[i - Width];
                    if (z + 1 < Depth) sum += North[i] * Solution[i + Width];
                    return sum;
                }

                internal void Smooth(bool reverse)
                {
                    for (var k = 0; k < Count; k++)
                    {
                        var i = reverse ? Count - 1 - k : k;
                        if (Present[i] == 0) continue;
                        Solution[i] = (Rhs[i] + NeighbourSum(i, i % Width, i / Width)) / Diagonal[i];
                    }
                }

                internal void MakeFactor()
                {
                    // Only the final <=32 rectangular cells use dense storage.
                    // Absent cells are decoupled identity rows with zero RHS.
                    Factor = new double[Count * Count];
                    for (var z = 0; z < Depth; z++)
                        for (var x = 0; x < Width; x++)
                        {
                            var i = z * Width + x;
                            Factor[i * Count + i] = Diagonal[i];
                            if (x > 0) Factor[i * Count + i - 1] = -East[i - 1];
                            if (z > 0) Factor[i * Count + i - Width] = -North[i - Width];
                        }
                    for (var i = 0; i < Count; i++)
                        for (var j = 0; j <= i; j++)
                        {
                            var value = Factor[i * Count + j];
                            for (var k = 0; k < j; k++)
                                value -= Factor[i * Count + k] * Factor[j * Count + k];
                            if (i == j)
                            {
                                if (!(value > 0d) || !double.IsFinite(value))
                                    throw new InvalidOperationException("Multigrid coarse operator is not positive definite.");
                                Factor[i * Count + j] = Math.Sqrt(value);
                            }
                            else Factor[i * Count + j] = value / Factor[j * Count + j];
                        }
                }

                internal void SolveCoarse()
                {
                    for (var i = 0; i < Count; i++)
                    {
                        var value = Rhs[i];
                        for (var j = 0; j < i; j++) value -= Factor[i * Count + j] * Solution[j];
                        Solution[i] = value / Factor[i * Count + i];
                    }
                    for (var i = Count - 1; i >= 0; i--)
                    {
                        var value = Solution[i];
                        for (var j = i + 1; j < Count; j++) value -= Factor[j * Count + i] * Solution[j];
                        Solution[i] = value / Factor[i * Count + i];
                    }
                }

                internal void Cycle()
                {
                    Array.Clear(Solution, 0, Count);
                    if (Coarse == null) { SolveCoarse(); return; }
                    Smooth(false);
                    Smooth(false);
                    Array.Clear(Coarse.Rhs, 0, Coarse.Count);
                    for (var z = 0; z < Depth; z++)
                        for (var x = 0; x < Width; x++)
                        {
                            var i = z * Width + x;
                            if (Present[i] == 0) continue;
                            var residual = Rhs[i] - Diagonal[i] * Solution[i] + NeighbourSum(i, x, z);
                            Coarse.Rhs[(z / 2) * Coarse.Width + x / 2] += residual;
                        }
                    Coarse.Cycle();
                    for (var z = 0; z < Depth; z++)
                        for (var x = 0; x < Width; x++)
                        {
                            var i = z * Width + x;
                            if (Present[i] != 0)
                                Solution[i] += Coarse.Solution[(z / 2) * Coarse.Width + x / 2];
                        }
                    Smooth(true);
                    Smooth(true);
                }
            }

            private readonly Level _fine;
            internal Level Fine => _fine;
            internal int Levels { get; }

            internal Multigrid(Operator op, byte[] fixedCell, byte[] active, Action<string> progress)
            {
                _fine = new Level(op.Width, op.Depth);
                for (var i = 0; i < op.Count; i++)
                    if (fixedCell[i] == 0 && active[i] == 0)
                    {
                        _fine.Present[i] = 1;
                        _fine.Shift[i] = op.Shift(i);
                    }

                void Edge(int a, int b, double weight, double[] edges)
                {
                    var freeA = _fine.Present[a] != 0;
                    var freeB = _fine.Present[b] != 0;
                    if (freeA && freeB) edges[a] = weight;
                    else if (freeA) _fine.Shift[a] += weight;
                    else if (freeB) _fine.Shift[b] += weight;
                }

                for (var z = 0; z < op.Depth; z++)
                {
                    if ((z & 127) == 0) progress("Build shifted-Laplacian preconditioner");
                    for (var x = 0; x < op.Width; x++)
                    {
                        var i = z * op.Width + x;
                        if (x + 1 < op.Width) Edge(i, i + 1, op.East(i), _fine.East);
                        if (z + 1 < op.Depth) Edge(i, i + op.Width, op.North(i), _fine.North);
                    }
                }
                _fine.Finish();
                var level = _fine;
                var levels = 1;
                while (level.Count > 32)
                {
                    var coarse = new Level((level.Width + 1) / 2, (level.Depth + 1) / 2);
                    for (var z = 0; z < level.Depth; z++)
                        for (var x = 0; x < level.Width; x++)
                        {
                            var i = z * level.Width + x;
                            if (level.Present[i] == 0) continue;
                            var c = (z / 2) * coarse.Width + x / 2;
                            coarse.Present[c] = 1;
                            coarse.Shift[c] += level.Shift[i];
                            // Internal edges of an aggregate cancel exactly in P^T B P.
                            if ((x & 1) != 0 && x + 1 < level.Width)
                                coarse.East[c] += level.East[i];
                            if ((z & 1) != 0 && z + 1 < level.Depth)
                                coarse.North[c] += level.North[i];
                        }
                    coarse.Finish();
                    level.Coarse = coarse;
                    level = coarse;
                    levels++;
                }
                level.MakeFactor();
                Levels = levels;
            }

            internal void Apply(double[] residual, double[] output)
            {
                Array.Copy(residual, _fine.Rhs, _fine.Count);
                _fine.Cycle();
                Array.Copy(_fine.Solution, _fine.Rhs, _fine.Count);
                _fine.Cycle();
                Array.Copy(_fine.Solution, output, _fine.Count);
            }
        }

        internal sealed class Statistics
        {
            internal long ActiveSetPasses, StrictPasses, HierarchyBuilds;
            internal long PredictorChecks, EarlyTransitions, BoundAdditions, BoundReleases;
            internal int MaxPassesPerGroup, PeakActiveBounds;
            internal double WorstFinalResidualRatio, WorstFinalProjectedGradient;
        }

        internal static double[] Solve(Operator op, byte[] fixedCell, double[] fixedValue,
            double[] upper, Action<string> progress, out int iterations,
            bool useGpu = false, GpuSummitSolver.Timings gpuTimings = null,
            Statistics statistics = null)
        {
            var n = op.Count;
            var displacement = (double[])fixedValue.Clone();
            var active = new byte[n];
            statistics ??= new Statistics();
            var bounded = new List<int>();
            for (var i = 0; i < n; i++)
                if (fixedCell[i] == 0 && double.IsFinite(upper[i])) bounded.Add(i);
            var activeCount = 0;
            var earlyTransitions = 0;
            var gradient = new double[n];
            var residual = new double[n];
            var preconditioned = new double[n];
            var direction = new double[n];
            var product = new double[n];
            var fixedOnly = new double[n];
            var watch = Stopwatch.StartNew();
            iterations = 0;
            var lastNorm = 0d;
            var lastTolerance = 0d;
            using var gpu = useGpu ? new GpuSummitSolver(op, gpuTimings ?? new GpuSummitSolver.Timings()) : null;

            // Exact face solves use the original add-before-release policy.
            // Early predictions are provisional working-set decisions only.
            bool ChangeActiveSet(bool predictive, out int added, out int released)
            {
                added = 0;
                released = 0;
                var hasPrimalViolation = false;
                var admission = predictive ? PREDICTED_BOUND_TOLERANCE : BOUND_TOLERANCE;
                foreach (var i in bounded)
                {
                    if (active[i] != 0) continue;
                    var excess = displacement[i] - upper[i];
                    if (excess > BOUND_TOLERANCE) hasPrimalViolation = true;
                    if (excess > admission)
                    {
                        active[i] = 1;
                        added++;
                    }
                }

                // Do not release while an unresolved primal violation exists.
                // For an inexact face, require a multiplier sign appreciably
                // stronger than the largest current free-row residual.
                if (added == 0 && !hasPrimalViolation && activeCount != 0)
                {
                    var releaseTolerance = KKT_TOLERANCE;
                    if (predictive)
                    {
                        var freeMaximum = 0d;
                        for (var i = 0; i < n; i++)
                            freeMaximum = Math.Max(freeMaximum, Math.Abs(residual[i]));
                        releaseTolerance = Math.Max(releaseTolerance, 4d * freeMaximum);
                    }
                    foreach (var i in bounded)
                    {
                        if (active[i] == 0 || gradient[i] <= releaseTolerance) continue;
                        active[i] = 0;
                        released++;
                    }
                }
                activeCount += added - released;
                statistics.BoundAdditions += added;
                statistics.BoundReleases += released;
                statistics.PeakActiveBounds = Math.Max(statistics.PeakActiveBounds, activeCount);
                return added != 0 || released != 0;
            }

            for (var pass = 0; pass < MAX_ACTIVE_PASSES; pass++)
            {
                statistics.ActiveSetPasses++;
                statistics.MaxPassesPerGroup = Math.Max(statistics.MaxPassesPerGroup, pass + 1);
                for (var i = 0; i < n; i++)
                {
                    if (fixedCell[i] != 0) displacement[i] = fixedValue[i];
                    else if (active[i] != 0) displacement[i] = upper[i];
                    fixedOnly[i] = fixedCell[i] != 0 || active[i] != 0 ? displacement[i] : 0d;
                }
                op.Multiply(fixedOnly, product);
                double rhsNorm2 = 0d;
                for (var i = 0; i < n; i++)
                    if (fixedCell[i] == 0 && active[i] == 0)
                        rhsNorm2 += product[i] * product[i];
                var tolerance = Math.Min(Math.Max(1e-5d, 1e-7d * Math.Sqrt(rhsNorm2)), KKT_TOLERANCE * 0.5d);
                lastTolerance = tolerance;

                double TrueResidual()
                {
                    op.Multiply(displacement, gradient);
                    double sum = 0d;
                    for (var i = 0; i < n; i++)
                    {
                        residual[i] = fixedCell[i] == 0 && active[i] == 0 ? -gradient[i] : 0d;
                        sum += residual[i] * residual[i];
                    }
                    return Math.Sqrt(sum);
                }

                double Dot(double[] a, double[] b)
                {
                    double sum = 0d;
                    for (var i = 0; i < n; i++) sum += a[i] * b[i];
                    return sum;
                }

                var norm = TrueResidual();
                var cg = 0;
                var changedEarly = false;
                if (!double.IsFinite(norm))
                    throw new InvalidOperationException("Nonfinite initial true residual.");
                if (norm > tolerance && gpu != null)
                {
                    statistics.HierarchyBuilds++;
                    var hierarchy = new Multigrid(op, fixedCell, active,
                        message => progress($"GPU active set {pass + 1}: {message}"));
                    gpu.PreparePass(hierarchy, message => progress($"GPU active set {pass + 1}: {message}"));
                    var bestNorm = norm;
                    var stalled = 0;
                    var refinements = 0;
                    var predictorChecks = 0;
                    var nextPredictionNorm = 0.25d * norm;
                    var canPredict = bounded.Count != 0
                        && earlyTransitions < MAX_EARLY_TRANSITIONS
                        && pass < MAX_ACTIVE_PASSES - RESERVED_STRICT_PASSES;
                    while (norm > tolerance)
                    {
                        var budget = Math.Min(MAX_CG_ITERATIONS - cg, MAX_TOTAL_ITERATIONS - iterations);
                        if (budget <= 0 || refinements >= 64)
                            throw new InvalidOperationException(
                                $"GPU summit solve budget exceeded: pass {pass + 1}, scheduled steps {cg:N0}, total {iterations:N0}, refinements {refinements}, true residual {norm:G6}, tolerance {tolerance:G6}.");
                        var steps = gpu.Refine(residual, norm, displacement, fixedCell, active, budget,
                            message => progress($"GPU active set {pass + 1}, refinement {refinements + 1}, true residual {norm:G5} / {tolerance:G5}, {watch.Elapsed.TotalSeconds:F1} s — {message}"));
                        cg += steps;
                        iterations += steps;
                        refinements++;
                        norm = TrueResidual();
                        if (!double.IsFinite(norm))
                            throw new InvalidOperationException("Nonfinite CPU true residual after GPU refinement.");
                        progress($"GPU active set {pass + 1}, refinement {refinements}, scheduled steps {iterations:N0}, true residual {norm:G6} / {tolerance:G6}");
                        if (norm <= tolerance) break;

                        // Reuse the CPU true residual and displacement already
                        // obtained at a normal GPU refinement boundary.
                        // Never test recursively updated Float32 residuals.
                        if (canPredict && predictorChecks < MAX_PREDICTOR_CHECKS_PER_PASS
                            && norm <= nextPredictionNorm)
                        {
                            predictorChecks++;
                            statistics.PredictorChecks++;
                            nextPredictionNorm = 0.1d * norm;
                            if (ChangeActiveSet(true, out var added, out var released))
                            {
                                earlyTransitions++;
                                statistics.EarlyTransitions++;
                                changedEarly = true;
                                lastNorm = norm;
                                progress($"GPU provisional active set {pass + 1}: +{added}, -{released}, "
                                    + $"active {activeCount:N0}, true residual {norm:G6} / {tolerance:G6}, "
                                    + $"scheduled steps {iterations:N0}; rebuild next face.");
                                break;
                            }
                        }

                        if (norm < bestNorm * 0.99d)
                        {
                            bestNorm = norm;
                            stalled = 0;
                        }
                        else if (++stalled >= 4)
                            throw new InvalidOperationException(
                                $"GPU refinement stalled: pass {pass + 1}, true residual {norm:G6}, best {bestNorm:G6}, tolerance {tolerance:G6}. Select CPU reference explicitly or report this case.");
                    }
                }
                else if (norm > tolerance)
                {
                    statistics.HierarchyBuilds++;
                    var mg = new Multigrid(op, fixedCell, active,
                        message => progress($"Active set {pass + 1}: {message}"));
                    mg.Apply(residual, preconditioned);
                    Array.Copy(preconditioned, direction, n);
                    var rho = Dot(residual, preconditioned);
                    while (norm > tolerance)
                    {
                        if (cg >= MAX_CG_ITERATIONS || iterations >= MAX_TOTAL_ITERATIONS)
                        {
                            norm = TrueResidual();
                            if (norm <= tolerance) break;
                            throw new InvalidOperationException(
                                $"Summit solve iteration budget exceeded: pass {pass + 1}, pass iterations {cg:N0}, total {iterations:N0}, true residual {norm:G6}, tolerance {tolerance:G6}, elapsed {watch.Elapsed.TotalSeconds:F1} s.");
                        }
                        if ((cg & 15) == 0)
                            progress($"Active set {pass + 1}, iteration {iterations:N0}, levels {mg.Levels}, residual {norm:G5} / {tolerance:G5}, {watch.Elapsed.TotalSeconds:F1} s");
                        op.Multiply(direction, product);
                        var denominator = Dot(direction, product);
                        if (!(denominator > 0d) || !(rho > 0d) || !double.IsFinite(rho) || !double.IsFinite(denominator))
                            throw new InvalidOperationException($"Summit solve lost positive definiteness at pass {pass + 1}, iteration {iterations:N0}.");
                        var alpha = rho / denominator;
                        double norm2 = 0d;
                        for (var i = 0; i < n; i++)
                        {
                            if (fixedCell[i] != 0 || active[i] != 0) continue;
                            displacement[i] += alpha * direction[i];
                            residual[i] -= alpha * product[i];
                            norm2 += residual[i] * residual[i];
                        }
                        norm = Math.Sqrt(norm2);
                        cg++;
                        iterations++;
                        if (!double.IsFinite(norm))
                            throw new InvalidOperationException("Nonfinite summit solution.");
                        // Restart only on material residual drift; keep conjugacy
                        // otherwise. Always verify a claimed convergence.
                        var restart = false;
                        if ((cg & 127) == 0 || norm <= tolerance)
                        {
                            var recursiveNorm = norm;
                            norm = TrueResidual();
                            restart = Math.Abs(norm - recursiveNorm) > Math.Max(tolerance * 0.1d, norm * 0.01d)
                                || recursiveNorm <= tolerance && norm > tolerance;
                        }
                        if (!double.IsFinite(norm)) throw new InvalidOperationException("Nonfinite true residual.");
                        if (norm <= tolerance) break;
                        mg.Apply(residual, preconditioned);
                        var nextRho = Dot(residual, preconditioned);
                        if (!(nextRho > 0d) || !double.IsFinite(nextRho))
                            throw new InvalidOperationException("Nonpositive preconditioned residual.");
                        var beta = restart ? 0d : nextRho / rho;
                        for (var i = 0; i < n; i++)
                            direction[i] = preconditioned[i] + beta * direction[i];
                        rho = nextRho;
                    }
                }

                // A predicted face change invalidates the current residual and
                // hierarchy. Restart with exact fixed/active values; never
                // publish a result or run the strict check on the old face.
                if (changedEarly) continue;

                lastNorm = TrueResidual();
                if (!double.IsFinite(lastNorm) || lastNorm > tolerance)
                    throw new InvalidOperationException($"Summit true residual {lastNorm:G6} exceeds tolerance {tolerance:G6} at pass {pass + 1}.");
                statistics.StrictPasses++;
                if (ChangeActiveSet(false, out var exactAdded, out var exactReleased))
                {
                    progress($"Strict active set {pass + 1}: +{exactAdded}, -{exactReleased}, "
                        + $"active {activeCount:N0}, true residual {lastNorm:G6} / {tolerance:G6}, "
                        + $"steps {iterations:N0}");
                    continue;
                }

                var projectedMaximum = 0d;
                for (var i = 0; i < n; i++)
                {
                    if (!double.IsFinite(displacement[i]))
                        throw new InvalidOperationException("Nonfinite final summit displacement.");
                    if (fixedCell[i] != 0)
                    {
                        if (displacement[i] != fixedValue[i])
                            throw new InvalidOperationException("Summit solution changed a fixed variable.");
                        continue;
                    }
                    if (displacement[i] > upper[i] + BOUND_TOLERANCE
                        || active[i] != 0 && displacement[i] != upper[i]
                        || !double.IsFinite(gradient[i]))
                        throw new InvalidOperationException("Summit solution failed the final feasibility check.");
                    var violation = active[i] != 0 ? Math.Max(0d, gradient[i]) : Math.Abs(gradient[i]);
                    projectedMaximum = Math.Max(projectedMaximum, violation);
                }
                if (projectedMaximum > KKT_TOLERANCE)
                    throw new InvalidOperationException("Summit solution failed the final projected KKT check.");
                statistics.WorstFinalResidualRatio = Math.Max(statistics.WorstFinalResidualRatio, lastNorm / tolerance);
                statistics.WorstFinalProjectedGradient = Math.Max(statistics.WorstFinalProjectedGradient, projectedMaximum);
                progress($"Converged: {pass + 1} active-set passes ({earlyTransitions} provisional), "
                    + $"{iterations:N0} steps, true residual {lastNorm:G6} / {tolerance:G6}, "
                    + $"projected gradient {projectedMaximum:G6}, {watch.Elapsed.TotalSeconds:F1} s");
                return displacement;
            }
            throw new InvalidOperationException(
                $"Summit active set did not converge: {MAX_ACTIVE_PASSES} passes ({earlyTransitions} provisional), {iterations:N0} steps, last true residual {lastNorm:G6}, tolerance {lastTolerance:G6}, elapsed {watch.Elapsed.TotalSeconds:F1} s.");
        }
    }
}
