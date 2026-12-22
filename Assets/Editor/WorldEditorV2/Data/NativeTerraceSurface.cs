using System;
using UnityEditor;

namespace Game.Editor.WorldEditorV2.Data
{
    internal sealed class NativeTerraceSurface
    {
        private const int FIT_ITERATIONS = 64, SOLVER_HALO = 2 * FIT_ITERATIONS, CORE_SIZE = 513;
        private const double TRANSITION_TAPER = 32d;
        private const double FLOOR_SLOPE_WEIGHT = 32d, EXISTING_GENTLE_WEIGHT = 8d, TRANSITION_SLOPE_WEIGHT = 4d;
        private const double BEND_WEIGHT = 4d;
        private const double FIT_STEP = 1d / (1d + 18d * FLOOR_SLOPE_WEIGHT + 32d * BEND_WEIGHT);
        private const double TERRACE_STEP_METRES = 8d;        // bench-to-bench height
        private const double TERRACE_RISER_GRADE = .90d;      // riser steepness, about 42 degrees
        private const double TERRACE_SMOOTH_METRES = 48d;     // contour smoothing radius
        private const double TERRACE_WARP_METRES = 2.5d;      // vertical contour warp amplitude
        private const double TERRACE_WARP_WAVELENGTH = 256d;  // contour warp wavelength
        private const double TERRACE_MIN_GRADE = .05d, TERRACE_FULL_GRADE = .08d;  // below: valley floor pads
        private const double TERRACE_FADE_GRADE = .55d, TERRACE_MAX_GRADE = .70d;  // above: leave steep ground
        private const double TERRACE_EDGE_WARP_METRES = 24d;
        private const double TERRACE_CUT_METRES = TERRACE_STEP_METRES + 2d * TERRACE_WARP_METRES;

        internal ValleyTerraceProposal Input { get; }
        internal ResampledHeightfields Grid => Input.Input.Input.Morphology.Input.Grid;
        private TerrainMorphology Morphology => Input.Input.Input.Morphology;

        internal NativeTerraceSurface(ValleyTerraceProposal input)
        {
            Input = input ?? throw new ArgumentNullException(nameof(input));
        }

        internal bool IsNativeFloorAt(int i)
            => Input.CutAt(i) > 0d && (Input.PlannedAt(i) || Input.WidthAfterAt(i));

        private readonly struct FitCell
        {
            internal readonly double Original, Proposed, Cut, Cap, Datum, Terrace;
            internal readonly bool Valid, Floor;
            internal FitCell(double original, double cut, double cap, double datum, bool valid, bool floor, double terrace)
            { Original = original; Proposed = original - cut; Cut = cut; Cap = cap; Datum = datum; Valid = valid; Floor = floor; Terrace = terrace; }
        }

        private sealed class CellWindow
        {
            private readonly int _x, _z, _width;
            private readonly FitCell[] _cells;
            internal CellWindow(NativeTerraceSurface surface, int x, int z, int width, int depth, Action<float> progress)
            {
                var m = surface.Morphology;
                var k = m.CellSize / surface.Grid.Spacing;
                var halo = Math.Max(3, (int)Math.Ceiling(TRANSITION_TAPER / m.CellSize) + 1);
                _x = Math.Max(0, x / k - halo);
                _z = Math.Max(0, z / k - halo);
                var x1 = Math.Min(m.Width - 1, (x + width - 1) / k + halo);
                var z1 = Math.Min(m.Depth - 1, (z + depth - 1) / k + halo);
                _width = x1 - _x + 1; _cells = new FitCell[checked(_width * (z1 - _z + 1))];
                for (var cz = _z; cz <= z1; cz++)
                {
                    if (((cz - _z) & 31) == 0) progress?.Invoke(0f);
                    for (var cx = _x; cx <= x1; cx++)
                    {
                        var i = cz * m.Width + cx; var b = m.GetCell(i);
                        var valid = b.HasConnectedLand && !b.IsMixed && b.LandUnits > 0 && float.IsFinite(b.MeanHeight);
                        var e = surface.Input.Input; var kind = e.ClassAt(i);
                        var terrace = valid && e.ProtectionAt(i) == ValleyExpansionPotential.Protection.None
                            && kind != ValleyExpansionPotential.Classification.Water
                            && kind != ValleyExpansionPotential.Classification.Unresolved ? 1d : 0d;
                        _cells[(cz - _z) * _width + cx - _x] = new FitCell(b.MeanHeight, surface.Input.CutAt(i),
                            surface.Input.NativeCutCapAt(i), surface.Input.DatumAt(i), valid, surface.IsNativeFloorAt(i), terrace);
                    }
                }
            }
            internal FitCell At(int x, int z) => _cells[(z - _z) * _width + x - _x];
        }

        private static double Smooth01(double t)
        {
            t = Math.Clamp(t, 0d, 1d);
            return t * t * (3d - 2d * t);
        }
        private static double Lerp(double a, double b, double t) => a + (b - a) * t;

        private static double LatticeNoise(int x, int z)
        {
            unchecked
            {
                var hash = (uint)x * 374761393u + (uint)z * 668265263u;
                hash = (hash ^ (hash >> 13)) * 1274126177u;
                hash ^= hash >> 16;
                return (hash & 0xFFFFFFu) / (double)0x7FFFFF - 1d;
            }
        }

        // Deterministic smooth value noise in [-1, 1].
        private static double ValueNoise(double x, double z)
        {
            var x0 = (int)Math.Floor(x); var z0 = (int)Math.Floor(z);
            var tx = Smooth01(x - x0); var tz = Smooth01(z - z0);
            return Lerp(Lerp(LatticeNoise(x0, z0), LatticeNoise(x0 + 1, z0), tx),
                Lerp(LatticeNoise(x0, z0 + 1), LatticeNoise(x0 + 1, z0 + 1), tx), tz);
        }

        private static double TerraceTarget(double h, double smooth, double grade, int gx, int gz, double spacing, out double rise)
        {
            var warp = TERRACE_WARP_METRES * ValueNoise(gx * spacing / TERRACE_WARP_WAVELENGTH,
                gz * spacing / TERRACE_WARP_WAVELENGTH);
            var q = (smooth + warp) / TERRACE_STEP_METRES;
            var level = Math.Floor(q);
            var t = q - level;                                               // 0 at bench foot, 1 at next bench
            var share = Math.Clamp(grade / TERRACE_RISER_GRADE, .05d, 1d);   // riser share of each step
            rise = t <= 1d - share ? 0d : Smooth01((t - (1d - share)) / share);
            return Math.Min(h, (level + rise) * TERRACE_STEP_METRES - warp);
        }
        private static void CubicWeights(double t, Span<double> w)
        {
            var t2 = t * t; var t3 = t2 * t; var u = 1d - t;
            w[0] = u * u * u / 6d; w[1] = (3d * t3 - 6d * t2 + 4d) / 6d;
            w[2] = (-3d * t3 + 3d * t2 + 3d * t + 1d) / 6d; w[3] = t3 / 6d;
        }

        // Cubic B-spline of a per-cell value over the 4x4 stencil around a native sample,
        // sampled at an optionally warped position, as Prepare samples Proposed.
        private double SampleCells(int gx, int gz, CellWindow cells, double offsetX, double offsetZ, bool datum)
        {
            var m = Morphology; var size = m.CellSize;
            var qx = (gx * (double)Grid.Spacing + offsetX) / size - .5d;
            var qz = (gz * (double)Grid.Spacing + offsetZ) / size - .5d;
            var bx = (int)Math.Floor(qx); var bz = (int)Math.Floor(qz);
            Span<double> wx = stackalloc double[4]; Span<double> wz = stackalloc double[4];
            CubicWeights(qx - bx, wx); CubicWeights(qz - bz, wz);
            double sum = 0d, value = 0d;
            for (var iz = 0; iz < 4; iz++)
            for (var ix = 0; ix < 4; ix++)
            {
                var cell = cells.At(Math.Clamp(bx - 1 + ix, 0, m.Width - 1), Math.Clamp(bz - 1 + iz, 0, m.Depth - 1));
                var weight = wx[ix] * wz[iz]; sum += weight;
                value += weight * (datum ? cell.Datum : cell.Terrace);
            }
            return sum > 0d ? value / sum : 0d;
        }

        private double TerraceEligibility(int gx, int gz, CellWindow cells)
        {
            var spacing = (double)Grid.Spacing;
            var ox = TERRACE_EDGE_WARP_METRES * ValueNoise(gx * spacing / TERRACE_WARP_WAVELENGTH + 17.3d, gz * spacing / TERRACE_WARP_WAVELENGTH);
            var oz = TERRACE_EDGE_WARP_METRES * ValueNoise(gx * spacing / TERRACE_WARP_WAVELENGTH, gz * spacing / TERRACE_WARP_WAVELENGTH + 41.9d);
            return SampleCells(gx, gz, cells, ox, oz, false);
        }

        private double SmoothDatum(int gx, int gz, CellWindow cells) => SampleCells(gx, gz, cells, 0d, 0d, true);

        private void Prepare(int gx, int gz, float height, byte type, CellWindow cells,
            out double preferred, out double lower, out double floorBlend, out double padLevel)
        {
            var h = (double)height; preferred = lower = h; floorBlend = 0d; padLevel = double.NaN;
            if (type != CoastlineConditionedFields.LAND) return;
            var m = Morphology; var spacing = Grid.Spacing; var k = m.CellSize / spacing;
            var ownerX = Math.Min(gx / k, m.Width - 1); var ownerZ = Math.Min(gz / k, m.Depth - 1);
            var x0 = gx % k == 0 && gx > 0 ? Math.Min(gx / k - 1, ownerX) : ownerX;
            var z0 = gz % k == 0 && gz > 0 ? Math.Min(gz / k - 1, ownerZ) : ownerZ;
            var datum = double.NegativeInfinity;
            for (var z = z0; z <= ownerZ; z++)
            for (var x = x0; x <= ownerX; x++)
            {
                var cell = cells.At(x, z);
                if (cell.Cap == 0d) return;
                datum = Math.Max(datum, cell.Datum);
            }
            var worldX = gx * (double)spacing; var worldZ = gz * (double)spacing;
            var cap = (double)Input.MaximumCut; var taper = 1d; var size = m.CellSize;
            var searchRadius = Math.Max(2, (int)Math.Ceiling(TRANSITION_TAPER / size) + 1);
            for (var z = Math.Max(0, ownerZ - searchRadius); z <= Math.Min(m.Depth - 1, ownerZ + searchRadius); z++)
            for (var x = Math.Max(0, ownerX - searchRadius); x <= Math.Min(m.Width - 1, ownerX + searchRadius); x++)
            {
                var dx = Math.Max(Math.Max(x * (double)size - worldX, 0d), worldX - (x + 1d) * size);
                var dz = Math.Max(Math.Max(z * (double)size - worldZ, 0d), worldZ - (z + 1d) * size);
                var distance = Math.Sqrt(dx * dx + dz * dz);
                if (distance > TRANSITION_TAPER) continue;
                var cell = cells.At(x, z); var s = Smooth01(distance / TRANSITION_TAPER);
                cap = Math.Min(cap, Lerp(cell.Cap, Input.MaximumCut, s));
                if (cell.Cap == 0d) taper = Math.Min(taper, s);
            }
            lower = h - Math.Min(cap, Math.Max(0d, h - datum));
            if (lower == h) return;
            var qx = worldX / size - .5d; var qz = worldZ / size - .5d;
            var bx = (int)Math.Floor(qx); var bz = (int)Math.Floor(qz);
            Span<double> wx = stackalloc double[4]; Span<double> wz = stackalloc double[4];
            CubicWeights(qx - bx, wx); CubicWeights(qz - bz, wz);
            double sum = 0d, mean = 0d, cut = 0d, floor = 0d, floorMean = 0d;
            for (var iz = 0; iz < 4; iz++)
            for (var ix = 0; ix < 4; ix++)
            {
                var cell = cells.At(Math.Clamp(bx - 1 + ix, 0, m.Width - 1), Math.Clamp(bz - 1 + iz, 0, m.Depth - 1));
                if (!cell.Valid) continue;
                var weight = wx[ix] * wz[iz]; sum += weight;
                mean += weight * cell.Proposed; cut += weight * cell.Cut;
                if (cell.Floor) { floor += weight; floorMean += weight * cell.Proposed; }
            }
            if (sum <= 0d) throw new InvalidOperationException("Native terrace fit has no valid coarse elevation evidence.");
            padLevel = floor > 0d ? floorMean / floor : double.NaN;
            var level = double.IsNaN(padLevel) ? mean / sum : padLevel;
            var f = Smooth01(floor / sum); var target = Lerp(h - cut / sum, level, f);
            preferred = Math.Clamp(h + taper * (target - h), lower, h);
            floorBlend = taper * f;
        }

        private static void AccumulateSlope(double[] h, double[] gradient, int right, int leg1, int leg2, double limit, double weight)
        {
            var dx = h[leg1] - h[right]; var dz = h[leg2] - h[right];
            var norm = Math.Sqrt(dx * dx + dz * dz);
            if (norm <= limit || norm == 0d) return;
            var f = weight * (norm - limit) / norm; var gx = f * dx; var gz = f * dz;
            gradient[leg1] += gx; gradient[leg2] += gz; gradient[right] -= gx + gz;
        }

        private static void AccumulateBend(double[] h, float[] original, double[] floorBlend, double[] gradient, int left, int centre, int right)
        {
            var f = Math.Min(floorBlend[left], Math.Min(floorBlend[centre], floorBlend[right]));
            var r = (h[left] - 2d * h[centre] + h[right])
                - (1d - f) * ((double)original[left] - 2d * original[centre] + original[right]);
            var d = BEND_WEIGHT * r;
            gradient[left] += d; gradient[centre] -= 2d * d; gradient[right] += d;
        }

        private void FitPatch(int x, int z, int width, int depth, float[] original, float[] proposed, byte[] types, float[] lowerBounds, Action<float> progress)
        {
            var grid = Grid;
            var px = Math.Max(0, x - SOLVER_HALO); var pz = Math.Max(0, z - SOLVER_HALO);
            var endX = (int)Math.Min(grid.Width, (long)x + width + SOLVER_HALO);
            var endZ = (int)Math.Min(grid.Depth, (long)z + depth + SOLVER_HALO);
            var w = endX - px; var d = endZ - pz; var count = checked(w * d);
            var source = new float[count]; var classes = new byte[count];
            grid.ReadRegion(px, pz, w, d, source, classes);
            var spacing = (double)grid.Spacing;
            var smooth = new double[count]; var grade = new double[count];
            var terrace = new double[count]; var bench = new bool[count];
            {
                var radius = Math.Max(1, (int)Math.Round(TERRACE_SMOOTH_METRES / spacing));
                var rowSum = new double[count]; var rowCount = new int[count];
                for (var j = 0; j < d; j++)
                for (var i = 0; i < w; i++)
                {
                    double sum = 0d; var n = 0;
                    for (var k = Math.Max(0, i - radius); k <= Math.Min(w - 1, i + radius); k++)
                    {
                        var q = j * w + k;
                        if (classes[q] != CoastlineConditionedFields.LAND) continue;
                        sum += source[q]; n++;
                    }
                    rowSum[j * w + i] = sum; rowCount[j * w + i] = n;
                }
                for (var j = 0; j < d; j++)
                for (var i = 0; i < w; i++)
                {
                    var p = j * w + i;
                    if (classes[p] != CoastlineConditionedFields.LAND) { smooth[p] = double.NaN; continue; }
                    double sum = 0d; var n = 0;
                    for (var k = Math.Max(0, j - radius); k <= Math.Min(d - 1, j + radius); k++)
                    { sum += rowSum[k * w + i]; n += rowCount[k * w + i]; }
                    smooth[p] = n > 0 ? sum / n : double.NaN;
                }
                for (var j = 0; j < d; j++)
                for (var i = 0; i < w; i++)
                {
                    var p = j * w + i;
                    if (i == 0 || j == 0 || i == w - 1 || j == d - 1) { grade[p] = double.NaN; continue; }
                    var gx = (smooth[p + 1] - smooth[p - 1]) / (2d * spacing);
                    var gz = (smooth[p + w] - smooth[p - w]) / (2d * spacing);
                    grade[p] = Math.Sqrt(gx * gx + gz * gz);   // NaN where a neighbour is not land
                }
            }
            var cells = new CellWindow(this, px, pz, w, d, progress);
            var lower = new double[count]; var preferred = new double[count]; var blend = new double[count]; var padLevel = new double[count];
            var current = new double[count]; var next = new double[count]; var gradient = new double[count];
            var movable = false;
            for (var j = 0; j < d; j++)
            {
                if ((j & 31) == 0) progress?.Invoke(0f);
                for (var i = 0; i < w; i++)
                {
                    var p = j * w + i;
                    Prepare(px + i, pz + j, source[p], classes[p], cells, out preferred[p], out lower[p], out blend[p], out padLevel[p]);
                    if (classes[p] == CoastlineConditionedFields.LAND)
                    {
                        var pad = blend[p];
                        var g = grade[p];
                        var gradeWeight = double.IsNaN(g) ? 0d
                            : Smooth01((g - TERRACE_MIN_GRADE) / (TERRACE_FULL_GRADE - TERRACE_MIN_GRADE))
                              * (1d - Smooth01((g - TERRACE_FADE_GRADE) / (TERRACE_MAX_GRADE - TERRACE_FADE_GRADE)));
                        var tw = gradeWeight > 0d && pad < .5d
                            ? Smooth01((TerraceEligibility(px + i, pz + j, cells) - .25d) / .5d) * gradeWeight
                              * (1d - Smooth01(pad / .5d)) : 0d;
                        if (tw > 0d)
                        {
                            var datum = SmoothDatum(px + i, pz + j, cells);
                            var terraceLower = Math.Max(source[p] - TERRACE_CUT_METRES, Math.Min(source[p], datum));
                            lower[p] = Math.Min(lower[p], terraceLower);
                            var target = Math.Clamp(TerraceTarget(source[p], smooth[p], g, px + i, pz + j, spacing, out var rise), lower[p], source[p]);
                            preferred[p] = Lerp(preferred[p], target, tw);
                            blend[p] = Math.Max(blend[p], tw);
                            terrace[p] = tw;
                            bench[p] = rise == 0d && target > lower[p];
                        }
                    }
                    current[p] = preferred[p];
                    if (lower[p] != source[p]) movable = true;
                }
            }
            const double PAD_TOLERANCE = .5d;
            var nativeFloor = new bool[count];
            for (var p = 0; p < count; p++)
                nativeFloor[p] = blend[p] >= .5d && !double.IsNaN(padLevel[p])
                    && source[p] >= padLevel[p] - PAD_TOLERANCE      // not below the pad: cutting cannot raise ground
                    && lower[p] <= padLevel[p] + PAD_TOLERANCE      // pad level reachable within the cut cap
                    || terrace[p] >= .5d && bench[p];
            if (movable)
            {
                var quadWidth = w - 1; var triangleCount = checked(2 * quadWidth * (d - 1));
                var limits = new double[triangleCount]; var weights = new byte[triangleCount];
                var land = CoastlineConditionedFields.LAND;
                var goal = Input.Input.GradePercent / 100d * grid.Spacing;
                var transition = Input.TransitionPercent / 100d * grid.Spacing;
                void RegisterTriangle(int t, int right, int leg1, int leg2, bool floor, bool riser)
                {
                    if (classes[right] != land || classes[leg1] != land || classes[leg2] != land
                        || lower[right] == source[right] && lower[leg1] == source[leg1] && lower[leg2] == source[leg2]) return;
                    var dx = (double)source[leg1] - source[right]; var dz = (double)source[leg2] - source[right];
                    var norm = Math.Sqrt(dx * dx + dz * dz);
                    if (floor) { limits[t] = goal; weights[t] = 1; }
                    else if (norm <= goal) { limits[t] = goal; weights[t] = 2; }
                    else { limits[t] = Math.Max(norm, riser ? TERRACE_RISER_GRADE * grid.Spacing : transition); weights[t] = 3; }
                }
                for (var j = 0; j < d - 1; j++)
                {
                    if ((j & 31) == 0) progress?.Invoke(0f);
                    for (var i = 0; i < w - 1; i++)
                    {
                        var a = j * w + i; var b = a + 1; var c = a + w; var e = c + 1;
                        var floor = nativeFloor[a] && nativeFloor[b] && nativeFloor[c];
                        var floor2 = nativeFloor[e] && nativeFloor[c] && nativeFloor[b];
                        var riser = terrace[a] >= .5d && terrace[b] >= .5d && terrace[c] >= .5d;
                        var riser2 = terrace[e] >= .5d && terrace[c] >= .5d && terrace[b] >= .5d;
                        var t = 2 * (j * quadWidth + i);
                        RegisterTriangle(t, a, b, c, floor, riser); RegisterTriangle(t + 1, e, c, b, floor2, riser2);
                    }
                }
                for (var iteration = 0; iteration < FIT_ITERATIONS; iteration++)
                {
                    for (var p = 0; p < count; p++) gradient[p] = current[p] - preferred[p];
                    for (var j = 0; j < d - 1; j++)
                    for (var i = 0; i < w - 1; i++)
                    {
                        var a = j * w + i; var b = a + 1; var c = a + w; var e = c + 1;
                        var t = 2 * (j * quadWidth + i);
                        if (weights[t] != 0)
                            AccumulateSlope(current, gradient, a, b, c, limits[t], weights[t] == 1 ? FLOOR_SLOPE_WEIGHT : weights[t] == 2 ? EXISTING_GENTLE_WEIGHT : TRANSITION_SLOPE_WEIGHT);
                        if (weights[t + 1] != 0)
                            AccumulateSlope(current, gradient, e, c, b, limits[t + 1], weights[t + 1] == 1 ? FLOOR_SLOPE_WEIGHT : weights[t + 1] == 2 ? EXISTING_GENTLE_WEIGHT : TRANSITION_SLOPE_WEIGHT);
                    }
                    for (var j = 0; j < d; j++)
                    for (var i = 1; i < w - 1; i++)
                    {
                        var c = j * w + i; var a = c - 1; var b = c + 1;
                        if (classes[a] == land && classes[c] == land && classes[b] == land
                            && (lower[a] != source[a] || lower[c] != source[c] || lower[b] != source[b]))
                            AccumulateBend(current, source, blend, gradient, a, c, b);
                    }
                    for (var j = 1; j < d - 1; j++)
                    for (var i = 0; i < w; i++)
                    {
                        var c = j * w + i; var a = c - w; var b = c + w;
                        if (classes[a] == land && classes[c] == land && classes[b] == land
                            && (lower[a] != source[a] || lower[c] != source[c] || lower[b] != source[b]))
                            AccumulateBend(current, source, blend, gradient, a, c, b);
                    }
                    for (var p = 0; p < count; p++)
                        next[p] = lower[p] == source[p] ? source[p] : Math.Clamp(current[p] - FIT_STEP * gradient[p], lower[p], source[p]);
                    (current, next) = (next, current);
                    progress?.Invoke((iteration + 1f) / FIT_ITERATIONS);
                }
            }
            var offsetX = x - px; var offsetZ = z - pz;
            for (var j = 0; j < depth; j++)
            {
                var src = (offsetZ + j) * w + offsetX; var dst = j * width;
                Array.Copy(source, src, original, dst, width); Array.Copy(classes, src, types, dst, width);
                for (var i = 0; i < width; i++)
                {
                    proposed[dst + i] = movable ? (float)current[src + i] : source[src + i];
                    if (lowerBounds != null) lowerBounds[dst + i] = (float)lower[src + i];
                }
            }
        }

        internal void ReadRegion(int x, int z, int width, int depth, float[] original, float[] proposed, byte[] types, float[] lowerBounds = null)
        {
            var grid = Grid;
            if (x < 0 || z < 0 || width <= 0 || depth <= 0 || (long)x + width > grid.Width
                || (long)z + depth > grid.Depth || (long)width * depth > ResampledHeightfields.MAX_READ_SAMPLES)
                throw new ArgumentOutOfRangeException(nameof(width), "Invalid or oversized resampling read.");
            var count = width * depth;
            if (original == null || proposed == null || types == null || original.Length != count
                || proposed.Length != count || types.Length != count || ReferenceEquals(original, proposed)
                || lowerBounds != null && (lowerBounds.Length != count || ReferenceEquals(lowerBounds, original) || ReferenceEquals(lowerBounds, proposed)))
                throw new ArgumentException("Distinct read buffers must match the requested rectangle.");
            var columns = (width + CORE_SIZE - 1) / CORE_SIZE; var rows = (depth + CORE_SIZE - 1) / CORE_SIZE;
            var total = columns * rows; var patch = 0;
            try
            {
                for (var dz = 0; dz < depth; dz += CORE_SIZE)
                for (var dx = 0; dx < width; dx += CORE_SIZE)
                {
                    var cw = Math.Min(CORE_SIZE, width - dx); var cd = Math.Min(CORE_SIZE, depth - dz);
                    var n = cw * cd; var before = new float[n]; var after = new float[n]; var kinds = new byte[n];
                    var bounds = lowerBounds == null ? null : new float[n];
                    FitPatch(x + dx, z + dz, cw, cd, before, after, kinds, bounds, fraction =>
                    {
                        if (EditorUtility.DisplayCancelableProgressBar("Native terrace reconstruction", "Fitting conditioned elevation", (patch + fraction) / total))
                            throw new OperationCanceledException("Native terrace reconstruction canceled.");
                    });
                    for (var j = 0; j < cd; j++)
                    {
                        var dst = (dz + j) * width + dx; var src = j * cw;
                        Array.Copy(before, src, original, dst, cw); Array.Copy(after, src, proposed, dst, cw); Array.Copy(kinds, src, types, dst, cw);
                        if (bounds != null) Array.Copy(bounds, src, lowerBounds, dst, cw);
                    }
                    patch++;
                }
            }
            finally { EditorUtility.ClearProgressBar(); }
        }
    }
}
