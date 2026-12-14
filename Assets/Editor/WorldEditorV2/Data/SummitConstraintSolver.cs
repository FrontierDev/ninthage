using System;
using UnityEditor;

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

        // A = M + L + L K L. L is the symmetric weighted graph Laplacian.
        // Fixed cells are included in every operator evaluation, including halo rows.
        internal sealed class Operator
        {
            private readonly int _width, _depth;
            private readonly double[] _mass, _curvature, _east, _north, _degree, _diagonal, _work;
            internal int Count => _mass.Length;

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
                    return 1d / (1d + 4d * p * slope * slope);
                }

                for (var z = 0; z < depth; z++)
                    for (var x = 0; x < width; x++)
                    {
                        var i = z * width + x;
                        var p = preservation[i];
                        var r = Math.Max(spacing, influence[i]);
                        _mass[i] = allowed[i] == 0 ? 1d
                            : Math.Max(0.0001d, Math.Pow(spacing / (0.5d * r), 2d)) * (1d + 3d * p);
                        _curvature[i] = allowed[i] == 0 ? 1d
                            : Math.Min(256d, Math.Pow(Math.Max(spacing, r / 6d) / spacing, 2d));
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

        internal static double[] Solve(Operator op, byte[] fixedCell, double[] fixedValue,
            double[] upper, Action<string> progress, out int iterations)
        {
            var n = op.Count;
            var displacement = (double[])fixedValue.Clone();
            var active = new byte[n];
            var gradient = new double[n];
            var residual = new double[n];
            var direction = new double[n];
            var product = new double[n];
            var fixedOnly = new double[n];
            iterations = 0;

            for (var pass = 0; pass < MAX_ACTIVE_PASSES; pass++)
            {
                // Inactive free cells warm-start from the preceding solution.
                // Fixed values (including protected zero cells) never change.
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
                var tolerance = Math.Max(1e-5d, 1e-7d * Math.Sqrt(rhsNorm2));
                // Absolute projected KKT tolerance must also hold.
                tolerance = Math.Min(tolerance, KKT_TOLERANCE * 0.5d);

                op.Multiply(displacement, gradient);
                double rho = 0d, norm2 = 0d;
                for (var i = 0; i < n; i++)
                {
                    var free = fixedCell[i] == 0 && active[i] == 0;
                    residual[i] = free ? -gradient[i] : 0d;
                    direction[i] = residual[i] / op.Diagonal(i);
                    rho += residual[i] * direction[i];
                    norm2 += residual[i] * residual[i];
                }

                var cg = 0;
                for (; Math.Sqrt(norm2) > tolerance; cg++)
                {
                    if (cg >= MAX_CG_ITERATIONS || iterations >= MAX_TOTAL_ITERATIONS)
                        throw new InvalidOperationException("Summit constraint solve did not converge within its iteration budget.");
                    if ((iterations & 31) == 0)
                        progress($"Active set {pass + 1}, iteration {iterations:N0}");
                    op.Multiply(direction, product);
                    double denominator = 0d;
                    for (var i = 0; i < n; i++) denominator += direction[i] * product[i];
                    if (!(denominator > 0d) || !double.IsFinite(rho) || !double.IsFinite(denominator))
                        throw new InvalidOperationException("Summit constraint solve lost numerical definiteness.");
                    var alpha = rho / denominator;
                    double newRho = 0d;
                    norm2 = 0d;
                    for (var i = 0; i < n; i++)
                    {
                        if (fixedCell[i] != 0 || active[i] != 0) continue;
                        displacement[i] += alpha * direction[i];
                        residual[i] -= alpha * product[i];
                        norm2 += residual[i] * residual[i];
                        newRho += residual[i] * residual[i] / op.Diagonal(i);
                    }
                    if (!double.IsFinite(norm2) || !double.IsFinite(newRho))
                        throw new InvalidOperationException("Nonfinite summit solution.");
                    var beta = newRho / rho;
                    for (var i = 0; i < n; i++)
                        direction[i] = fixedCell[i] != 0 || active[i] != 0
                            ? 0d : residual[i] / op.Diagonal(i) + beta * direction[i];
                    rho = newRho;
                    iterations++;
                }

                op.Multiply(displacement, gradient);
                var added = false;
                for (var i = 0; i < n; i++)
                    if (fixedCell[i] == 0 && active[i] == 0
                        && displacement[i] > upper[i] + BOUND_TOLERANCE)
                    {
                        active[i] = 1;
                        added = true;
                    }
                if (added) continue;
                var released = false;
                for (var i = 0; i < n; i++)
                    if (active[i] != 0 && gradient[i] > KKT_TOLERANCE)
                    {
                        active[i] = 0;
                        released = true;
                    }
                if (released) continue;

                for (var i = 0; i < n; i++)
                {
                    if (!double.IsFinite(displacement[i])
                        || fixedCell[i] == 0 && displacement[i] > upper[i] + BOUND_TOLERANCE
                        || fixedCell[i] == 0 && active[i] == 0 && Math.Abs(gradient[i]) > KKT_TOLERANCE)
                        throw new InvalidOperationException("Summit solution failed the final feasibility/KKT check.");
                }
                return displacement;
            }
            throw new InvalidOperationException("Summit constraint active set did not converge.");
        }
    }
}
