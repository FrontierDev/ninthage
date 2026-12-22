using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEditor;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>A temporary lowering-only floodplain crop derived from saved EDEN terrain.</summary>
    internal sealed class RegionalFloodplainErosion
    {
        private const int HALO_METRES = 320, PROFILE_PASSES = 4;
        private const double FLOOD_HEIGHT_METRES = 6d;      // HAND at which floodplain fades out
        private const double FLOOR_RISE_GRADE = .01d;       // cross-valley rise away from the channel
        private const double TARGET_SMOOTH_METRES = 16d;    // Gaussian sigma of the floor target
        private const double CHANNEL_DEPTH_METRES = 1.5d;   // extra incision on the channel line
        private const double CHANNEL_HALF_WIDTH_MIN = 6d, CHANNEL_HALF_WIDTH_MAX = 24d;
        private const double MAX_CUT = 32d, MAX_GRADE = .04d;
        private const double MEANDER_WAVELENGTH = 11d, MEANDER_AMPLITUDE = 1.5d;

        internal WorldEdenErosion Input { get; }
        internal int Cell { get; }
        internal int Extent { get; }
        internal int X { get; }
        internal int Z { get; }
        internal int Side { get; }
        internal int FootprintSamples { get; }
        internal int EligibleSamples { get; }
        internal int ChangedSamples { get; }
        internal int LimitedSamples { get; }
        internal long GradeEdges { get; }
        internal long BeforeGradeViolations { get; }
        internal long AfterGradeViolations { get; }
        internal double MeanCut { get; }
        internal double MaximumCut { get; }
        internal double Seconds { get; }

        private readonly float[] _baseline, _result;
        private readonly byte[] _types;

        private RegionalFloodplainErosion(WorldEdenErosion input,
            RegionalEdenErosion.Selection selection, float[] baseline, float[] result, byte[] types,
            int footprint, int eligible, int changed, int limited, long edges, long before, long after,
            double mean, double maximum, double seconds)
        {
            Input = input;
            Cell = selection.Cell; Extent = selection.Extent;
            X = selection.X; Z = selection.Z; Side = selection.Side;
            _baseline = baseline; _result = result; _types = types;
            FootprintSamples = footprint; EligibleSamples = eligible;
            ChangedSamples = changed; LimitedSamples = limited;
            GradeEdges = edges; BeforeGradeViolations = before; AfterGradeViolations = after;
            MeanCut = mean; MaximumCut = maximum; Seconds = seconds;
        }

        internal void CopyTo(float[] baseline, float[] result, byte[] types)
        {
            var n = checked(Side * Side);
            if (baseline?.Length != n || result?.Length != n || types?.Length != n)
                throw new ArgumentException("Floodplain crop buffer differs.");
            Array.Copy(_baseline, baseline, n);
            Array.Copy(_result, result, n);
            Array.Copy(_types, types, n);
        }

        private static double Smooth01(double value)
        {
            var t = Math.Clamp(value, 0d, 1d);
            return t * t * (3d - 2d * t);
        }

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

        private static double Hash01(int x, int z) => .5d * (LatticeNoise(x, z) + 1d) * .999999d;

        // Deterministic smooth value noise in [-1, 1].
        private static double ValueNoise(double x, double z)
        {
            var x0 = (int)Math.Floor(x); var z0 = (int)Math.Floor(z);
            var tx = Smooth01(x - x0); var tz = Smooth01(z - z0);
            double Lerp(double a, double b, double t) => a + (b - a) * t;
            return Lerp(Lerp(LatticeNoise(x0, z0), LatticeNoise(x0 + 1, z0), tx),
                Lerp(LatticeNoise(x0, z0 + 1), LatticeNoise(x0 + 1, z0 + 1), tx), tz);
        }

        private static void CubicWeights(double t, Span<double> w)
        {
            var t2 = t * t; var t3 = t2 * t; var u = 1d - t;
            w[0] = u * u * u / 6d; w[1] = (3d * t3 - 6d * t2 + 4d) / 6d;
            w[2] = (-3d * t3 + 3d * t2 + 3d * t + 1d) / 6d; w[3] = t3 / 6d;
        }

        internal static long EstimateWorkspace(WorldEdenErosion input,
            RegionalEdenErosion.Selection selection)
        {
            var g = input.Grid;
            var m = input.Input.Input.Input.Input.Morphology;
            var k = m.CellSize / g.Spacing;
            var haloCells = (HALO_METRES + m.CellSize - 1) / m.CellSize;
            var padded = selection.Side + 2L * haloCells * k;
            // Global mask and BFS; bounded padded data, queues, block scratch,
            // coarse fields and transient preview meshes.
            return checked(5L * m.Width * m.Depth + 160L * padded * padded
                + 200L * selection.Side * selection.Side + 16L * ErosionMemoryGuard.MIB);
        }

        private static void Progress(ErosionMemoryGuard guard, string message, double fraction)
        {
            guard.Check(message);
            if (EditorUtility.DisplayCancelableProgressBar("Regional floodplain erosion",
                    message, (float)Math.Clamp(fraction, 0d, 1d)))
                throw new OperationCanceledException("Floodplain erosion canceled.");
        }

        internal static RegionalFloodplainErosion Build(WorldEdenErosion input,
            RegionalEdenErosion.Selection selection, ErosionMemoryGuard guard)
        {
            if (input == null || guard == null) throw new ArgumentNullException();
            var watch = Stopwatch.StartNew();
            var g = input.Grid;
            var proposal = input.Input.Input;
            var expansion = proposal.Input;
            var contours = expansion.Input;
            var m = contours.Morphology;
            var drainage = contours.Network.Input.After;
            var spacing = g.Spacing;
            var k = m.CellSize / spacing;
            var land = CoastlineConditionedFields.LAND;
            var sea = (double)contours.Coast.Coast.Applied.Sea;
            var side = selection.Side;
            if (side < 2 || side > 513 || k <= 0 || m.CellSize % spacing != 0
                || selection.X < 0 || selection.Z < 0
                || selection.X % k != 0 || selection.Z % k != 0 || (side - 1) % k != 0
                || (long)selection.X + side > g.Width || (long)selection.Z + side > g.Depth
                || g.Width != (long)m.Width * k + 1 || g.Depth != (long)m.Depth * k + 1
                || drainage.Input.Width != g.Width || drainage.Input.Depth != g.Depth
                || drainage.Input.Spacing != spacing || g.SampleCount > int.MaxValue
                || !double.IsFinite(sea))
                throw new InvalidOperationException("Floodplain inputs or grid registration differ.");

            // Physical 320 m halo aligned to morphology cells; include bounding native vertices.
            var haloCells = (HALO_METRES + m.CellSize - 1) / m.CellSize;
            var cx0 = Math.Max(0, selection.X / k - haloCells);
            var cz0 = Math.Max(0, selection.Z / k - haloCells);
            var cx1 = Math.Min(m.Width, (selection.X + side - 1) / k + haloCells);
            var cz1 = Math.Min(m.Depth, (selection.Z + side - 1) / k + haloCells);
            var cw = cx1 - cx0; var cd = cz1 - cz0;
            var nc = checked(cw * cd);
            var x0 = cx0 * k; var z0 = cz0 * k;
            var w = checked(cw * k + 1); var d = checked(cd * k + 1);
            var n = checked(w * d);
            if (n > ResampledHeightfields.MAX_READ_SAMPLES)
                throw new InvalidOperationException("Floodplain halo exceeds native read limit.");

            Progress(guard, "Read connected floodplain mask", 0d);
            var mask = contours.BuildFloodplainMask();
            Progress(guard, "Read saved EDEN heights", .51d);
            var heights = new float[n];
            var types = new byte[n];
            input.ReadRegion(x0, z0, w, d, heights, types);
            var direction = new byte[n];
            var area = new uint[n];
            var block = ResampledHeightfields.BLOCK_SIZE;
            for (var bz = z0 / block; bz <= (z0 + d - 1) / block; bz++)
            for (var bx = x0 / block; bx <= (x0 + w - 1) / block; bx++)
            {
                guard.Check("Floodplain drainage block");
                var bx0 = bx * block; var bz0 = bz * block;
                var bw = Math.Min(block, g.Width - bx0);
                var bd = Math.Min(block, g.Depth - bz0);
                var rawDirection = new byte[bw * bd];
                var rawArea = new uint[bw * bd];
                drainage.ReadValleyBlock(bx, bz, rawDirection, rawArea);
                var a = Math.Max(x0, bx0);
                var b = Math.Min(x0 + w, bx0 + bw);
                var c = Math.Max(z0, bz0);
                var e = Math.Min(z0 + d, bz0 + bd);
                for (var z = c; z < e; z++)
                {
                    Array.Copy(rawDirection, (z - bz0) * bw + a - bx0,
                        direction, (z - z0) * w + a - x0, b - a);
                    Array.Copy(rawArea, (z - bz0) * bw + a - bx0,
                        area, (z - z0) * w + a - x0, b - a);
                }
            }

            var threshold = contours.ChannelThreshold();
            var channel = new bool[n];
            for (var p = 0; p < n; p++)
                channel[p] = types[p] == land && TerrainContours.Channel(direction[p], area[p], threshold);

            // Per-cell eligibility, then a native-resolution cubic B-spline of it.
            var cellOk = new double[nc];
            var global = new int[nc];
            var protection = ValleyExpansionPotential.Protection.Ridge
                | ValleyExpansionPotential.Protection.Shoreline
                | ValleyExpansionPotential.Protection.Upland;
            for (var z = 0; z < cd; z++)
            {
                if ((z & 15) == 0) Progress(guard, "Measure floodplain eligibility", .54d + .06d * z / cd);
                for (var x = 0; x < cw; x++)
                {
                    var c = z * cw + x;
                    var i = (cz0 + z) * m.Width + cx0 + x;
                    global[c] = i;
                    var cell = m.GetCell(i);
                    if (contours.WatershedAt(i) == 0 || !cell.HasConnectedLand
                        || cell.IsMixed || cell.LandUnits == 0 || !float.IsFinite(cell.MeanHeight)
                        || cell.Kind == TerrainMorphology.Landform.Uncertain
                        || (expansion.ProtectionAt(i) & protection) != 0 || expansion.SummitGroundAt(i))
                        continue;
                    cellOk[c] = 1d;
                }
            }

            var eligibleWeight = new double[n];
            Span<double> wx = stackalloc double[4];
            Span<double> wz = stackalloc double[4];
            for (var z = 0; z < d; z++)
            {
                if ((z & 31) == 0) Progress(guard, "Smooth floodplain eligibility", .60d + .04d * z / d);
                var qz = z / (double)k - .5d;
                var bz = (int)Math.Floor(qz);
                CubicWeights(qz - bz, wz);
                for (var x = 0; x < w; x++)
                {
                    var p = z * w + x;
                    if (types[p] != land) continue;
                    var qx = x / (double)k - .5d;
                    var bx = (int)Math.Floor(qx);
                    CubicWeights(qx - bx, wx);
                    double sum = 0d, value = 0d;
                    for (var iz = 0; iz < 4; iz++)
                    for (var ix = 0; ix < 4; ix++)
                    {
                        var weight = wx[ix] * wz[iz];
                        sum += weight;
                        value += weight * cellOk[Math.Clamp(bz - 1 + iz, 0, cd - 1) * cw
                            + Math.Clamp(bx - 1 + ix, 0, cw - 1)];
                    }
                    eligibleWeight[p] = Smooth01((value / sum - .25d) / .5d);
                }
            }

            int Receiver(int p)
            {
                var dir = direction[p];
                if (dir >= 8) return -1;
                var gi = checked((z0 + p / w) * g.Width + x0 + p % w);
                var r = DrainageFields.Receiver(gi, dir, g.Width);
                if (r < 0 || (long)r >= g.SampleCount)
                    throw new InvalidOperationException("Invalid saved floodplain drainage receiver.");
                var x = r % g.Width - x0; var z = r / g.Width - z0;
                return (uint)x < (uint)w && (uint)z < (uint)d ? z * w + x : -1;
            }

            double StepMetres(int p, int r)
                => (p % w == r % w || p / w == r / w) ? spacing : spacing * Math.Sqrt(2d);

            // Native channel reference (HAND): follow the saved receivers to the first channel sample.
            // reference: -2 unresolved, -1 none.
            var reference = new int[n];
            Array.Fill(reference, -2);
            var pathMetres = new double[n];
            var stack = new int[n];
            for (var start = 0; start < n; start++)
            {
                if ((start & 65535) == 0) Progress(guard, "Find nearest drainage channel", .64d + .06d * start / n);
                if (reference[start] != -2) continue;
                if (types[start] != land) { reference[start] = -1; continue; }
                var depth = 0;
                var p = start;
                int resolved;
                double metres;
                while (true)
                {
                    if (reference[p] != -2) { resolved = reference[p]; metres = pathMetres[p]; break; }
                    if (channel[p]) { reference[p] = p; pathMetres[p] = 0d; resolved = p; metres = 0d; break; }
                    stack[depth++] = p;
                    var r = Receiver(p);
                    if (r < 0 || types[r] != land) { resolved = -1; metres = 0d; break; }
                    p = r;
                }
                while (depth > 0)
                {
                    var q = stack[--depth];
                    if (resolved >= 0)
                    {
                        metres += StepMetres(q, Receiver(q));
                        if (metres > HALO_METRES) { resolved = -1; }
                    }
                    reference[q] = resolved;
                    pathMetres[q] = metres;
                }
            }

            // Smoothed river profile along the channel network.
            var level = new double[n];
            var down = new int[n];
            var channels = 0;
            for (var p = 0; p < n; p++)
            {
                if (!channel[p]) continue;
                level[p] = heights[p];
                var r = Receiver(p);
                down[p] = r >= 0 && channel[r] ? r : -1;
                channels++;
            }
            var members = new int[channels];
            channels = 0;
            for (var p = 0; p < n; p++) if (channel[p]) members[channels++] = p;
            var upSum = new double[n];
            var upCount = new int[n];
            var keys = new double[channels];
            for (var pass = 0; pass < PROFILE_PASSES; pass++)
            {
                Progress(guard, "Smooth river profile", .70d + .03d * pass / PROFILE_PASSES);
                Array.Clear(upSum, 0, n); Array.Clear(upCount, 0, n);
                foreach (var c in members)
                    if (down[c] >= 0) { upSum[down[c]] += level[c]; upCount[down[c]]++; }
                var smoothed = new double[channels];
                for (var j = 0; j < channels; j++)
                {
                    var c = members[j];
                    var below = down[c] >= 0 ? level[down[c]] : level[c];
                    smoothed[j] = Math.Min(heights[c],
                        (level[c] + below + upSum[c]) / (2 + upCount[c]));
                }
                for (var j = 0; j < channels; j++) { level[members[j]] = smoothed[j]; keys[j] = -smoothed[j]; }
                var order = (int[])members.Clone();
                Array.Sort(keys, order);
                bool lowered;
                do
                {
                    lowered = false;
                    foreach (var c in order)
                        if (down[c] >= 0 && level[down[c]] > level[c]) { level[down[c]] = level[c]; lowered = true; }
                } while (lowered);
            }

            double HalfWidth(int c) => Math.Clamp(CHANNEL_HALF_WIDTH_MIN
                + 6d * Math.Sqrt(area[c] * spacing * spacing / 4d / 1e6d),
                CHANNEL_HALF_WIDTH_MIN, CHANNEL_HALF_WIDTH_MAX);

            // Channel reaches: start at a channel sample with no or several channel donors and follow
            // receivers to the next such sample (shared as the end point so confluences join), water or the halo edge.
            Array.Clear(upCount, 0, n);
            foreach (var c in members)
                if (down[c] >= 0) upCount[down[c]]++;
            var pointX = new List<double>();
            var pointZ = new List<double>();
            var pointHalf = new List<double>();

            bool MeanderValid(double px, double pz)
            {
                var ix = (int)Math.Round(px / spacing); var iz = (int)Math.Round(pz / spacing);
                if ((uint)ix >= (uint)w || (uint)iz >= (uint)d) return false;
                var q = iz * w + ix;
                return types[q] == land && reference[q] >= 0
                    && heights[q] - level[reference[q]] <= .5d * FLOOD_HEIGHT_METRES;
            }

            void AddReach(List<(double X, double Z)> line, double half, int startX, int startZ)
            {
                var pts = line;
                for (var it = 0; it < 3 && pts.Count > 2; it++)
                {
                    var cut = new List<(double X, double Z)> { pts[0] };
                    for (var i = 0; i + 1 < pts.Count; i++)
                    {
                        var a = pts[i]; var b = pts[i + 1];
                        cut.Add((.75d * a.X + .25d * b.X, .75d * a.Z + .25d * b.Z));
                        cut.Add((.25d * a.X + .75d * b.X, .25d * a.Z + .75d * b.Z));
                    }
                    cut.Add(pts[pts.Count - 1]);
                    pts = cut;
                }
                var cum = new double[pts.Count];
                for (var i = 1; i < pts.Count; i++)
                    cum[i] = cum[i - 1] + Math.Sqrt((pts[i].X - pts[i - 1].X) * (pts[i].X - pts[i - 1].X)
                        + (pts[i].Z - pts[i - 1].Z) * (pts[i].Z - pts[i - 1].Z));
                var total = cum[pts.Count - 1];
                var segments = Math.Max(1, (int)Math.Ceiling(total / spacing));
                var count = total > 0d ? segments + 1 : 1;
                var cx = new double[count]; var cz = new double[count]; var s = new double[count];
                for (var i = 0; i < count; i++)
                {
                    s[i] = count == 1 ? 0d : total * i / segments;
                    var j = 0;
                    while (j + 2 < pts.Count && cum[j + 1] < s[i]) j++;
                    var t = pts.Count == 1 || cum[j + 1] == cum[j] ? 0d : Math.Clamp((s[i] - cum[j]) / (cum[j + 1] - cum[j]), 0d, 1d);
                    var next = Math.Min(j + 1, pts.Count - 1);
                    cx[i] = pts[j].X + (pts[next].X - pts[j].X) * t;
                    cz[i] = pts[j].Z + (pts[next].Z - pts[j].Z) * t;
                }
                var nx = new double[count]; var nz = new double[count];
                for (var i = 0; i < count; i++)
                {
                    var tx = cx[Math.Min(i + 1, count - 1)] - cx[Math.Max(i - 1, 0)];
                    var tz = cz[Math.Min(i + 1, count - 1)] - cz[Math.Max(i - 1, 0)];
                    var len = Math.Sqrt(tx * tx + tz * tz);
                    if (len == 0d) { tx = 1d; tz = 0d; len = 1d; }
                    nx[i] = -tz / len; nz[i] = tx / len;
                }

                var width = 2d * half;
                var lambda = MEANDER_WAVELENGTH * width;
                var phase = 2d * Math.PI * Hash01(startX, startZ);
                var seed = 64d * Hash01(startZ, startX);
                var px = new double[count]; var pz = new double[count];
                var amplitude = MEANDER_AMPLITUDE * width;
                for (var attempt = 0; attempt <= 4; attempt++)
                {
                    var amp = attempt < 4 && total > 0d ? amplitude / (1 << attempt) : 0d;
                    var valid = true;
                    for (var i = 0; i < count && valid; i++)
                    {
                        var o = amp == 0d ? 0d : amp * (1d + .35d * ValueNoise(s[i] / lambda, seed))
                            * Math.Sin(2d * Math.PI * s[i] / lambda + phase)
                            * Smooth01(s[i] / lambda) * Smooth01((total - s[i]) / lambda);
                        px[i] = cx[i] + o * nx[i]; pz[i] = cz[i] + o * nz[i];
                        valid = amp == 0d || MeanderValid(px[i], pz[i]);
                    }
                    if (valid) break;
                }
                for (var i = 0; i < count; i++) { pointX.Add(px[i]); pointZ.Add(pz[i]); pointHalf.Add(half); }
            }

            var raw = new List<(double X, double Z)>();
            for (var j = 0; j < channels; j++)
            {
                var first = members[j];
                if (upCount[first] == 1) continue;
                if ((j & 4095) == 0) Progress(guard, "Trace channel centrelines", .73d + .02d * j / channels);
                raw.Clear();
                var cur = first;
                while (true)
                {
                    raw.Add((cur % w * spacing, cur / w * spacing));
                    var nxt = down[cur];
                    if (nxt < 0) break;
                    if (upCount[nxt] != 1) { raw.Add((nxt % w * spacing, nxt / w * spacing)); cur = nxt; break; }
                    cur = nxt;
                }
                AddReach(raw, HalfWidth(cur), x0 + first % w, z0 + first / w);
            }

            // Rasterise: nearest centreline point within the maximum half width, via 32 m bins.
            const double BIN = 32d;
            var binsX = (int)(w * spacing / BIN) + 2; var binsZ = (int)(d * spacing / BIN) + 2;
            var binStart = new int[binsX * binsZ + 1];
            int Bin(double px, double pz)
                => Math.Clamp((int)(pz / BIN), 0, binsZ - 1) * binsX + Math.Clamp((int)(px / BIN), 0, binsX - 1);
            for (var i = 0; i < pointX.Count; i++) binStart[Bin(pointX[i], pointZ[i]) + 1]++;
            for (var i = 0; i < binsX * binsZ; i++) binStart[i + 1] += binStart[i];
            var fill = (int[])binStart.Clone();
            var binItems = new int[pointX.Count];
            for (var i = 0; i < pointX.Count; i++) binItems[fill[Bin(pointX[i], pointZ[i])]++] = i;
            var channelDistance = new double[n];
            var channelHalfWidth = new double[n];
            Array.Fill(channelDistance, double.PositiveInfinity);
            for (var z = 0; z < d; z++)
            {
                if ((z & 31) == 0) Progress(guard, "Rasterise channel centrelines", .75d + .02d * z / d);
                var bz = Math.Min((int)(z * spacing / BIN), binsZ - 1);
                for (var x = 0; x < w; x++)
                {
                    var p = z * w + x;
                    if (types[p] != land) continue;
                    var bx = Math.Min((int)(x * spacing / BIN), binsX - 1);
                    var best = CHANNEL_HALF_WIDTH_MAX * CHANNEL_HALF_WIDTH_MAX;
                    var found = -1;
                    for (var iz = Math.Max(0, bz - 1); iz <= Math.Min(binsZ - 1, bz + 1); iz++)
                    for (var ix = Math.Max(0, bx - 1); ix <= Math.Min(binsX - 1, bx + 1); ix++)
                        for (var j = binStart[iz * binsX + ix]; j < binStart[iz * binsX + ix + 1]; j++)
                        {
                            var item = binItems[j];
                            var dx = pointX[item] - x * spacing; var dz = pointZ[item] - z * spacing;
                            var dist = dx * dx + dz * dz;
                            if (dist > best) continue;
                            best = dist; found = item;
                        }
                    if (found < 0) continue;
                    channelDistance[p] = Math.Sqrt(best);
                    channelHalfWidth[p] = pointHalf[found];
                }
            }

            // Target floor and weight. The floor term is blurred; the channel cut is subtracted afterwards.
            var weightField = new double[n];
            var targetField = new double[n];
            var cutField = new double[n];
            for (var p = 0; p < n; p++)
            {
                if ((p & 65535) == 0) Progress(guard, "Fit floodplain floor", .77d + .02d * p / n);
                var c = reference[p];
                if (c < 0 || eligibleWeight[p] == 0d) continue;
                var hand = heights[p] - level[c];
                var channelCut = double.IsFinite(channelDistance[p])
                    ? CHANNEL_DEPTH_METRES * (1d - Smooth01(channelDistance[p] / channelHalfWidth[p])) : 0d;
                if (hand > FLOOD_HEIGHT_METRES && channelCut <= 0d) continue;
                var weight = hand > FLOOD_HEIGHT_METRES ? 0d : eligibleWeight[p]
                    * (1d - Smooth01((hand - .6d * FLOOD_HEIGHT_METRES) / (.4d * FLOOD_HEIGHT_METRES)));
                if (channelCut > 0d) weight = Math.Max(weight, eligibleWeight[p]);
                weightField[p] = weight;
                cutField[p] = channelCut;
                targetField[p] = level[c] + FLOOR_RISE_GRADE * pathMetres[p];
            }

            // Weighted separable Gaussian of the target, normalised by the blurred weight.
            var sigma = TARGET_SMOOTH_METRES / spacing;
            var radius = (int)Math.Ceiling(3d * sigma);
            var kernel = new double[radius + 1];
            for (var j = 0; j <= radius; j++) kernel[j] = Math.Exp(-j * (double)j / (2d * sigma * sigma));
            var num = new double[n];
            var den = new double[n];
            var tmpNum = new double[n];
            var tmpDen = new double[n];
            for (var p = 0; p < n; p++) { num[p] = weightField[p] * targetField[p]; den[p] = weightField[p]; }
            for (var z = 0; z < d; z++)
            {
                if ((z & 31) == 0) Progress(guard, "Smooth floodplain floor", .77d + .04d * z / d);
                for (var x = 0; x < w; x++)
                {
                    double sn = 0d, sd = 0d;
                    for (var j = Math.Max(-radius, -x); j <= Math.Min(radius, w - 1 - x); j++)
                    {
                        var q = z * w + x + j;
                        sn += kernel[Math.Abs(j)] * num[q]; sd += kernel[Math.Abs(j)] * den[q];
                    }
                    tmpNum[z * w + x] = sn; tmpDen[z * w + x] = sd;
                }
            }
            for (var z = 0; z < d; z++)
            {
                if ((z & 31) == 0) Progress(guard, "Smooth floodplain floor", .81d + .04d * z / d);
                for (var x = 0; x < w; x++)
                {
                    double sn = 0d, sd = 0d;
                    for (var j = Math.Max(-radius, -z); j <= Math.Min(radius, d - 1 - z); j++)
                    {
                        var q = (z + j) * w + x;
                        sn += kernel[Math.Abs(j)] * tmpNum[q]; sd += kernel[Math.Abs(j)] * tmpDen[q];
                    }
                    num[z * w + x] = sn; den[z * w + x] = sd;
                }
            }
            var smoothTarget = num;
            for (var p = 0; p < n; p++)
                if (weightField[p] > 0d) smoothTarget[p] = num[p] / den[p] - cutField[p];

            int Owner(int x, int z)
                => Math.Min(z / k, cd - 1) * cw + Math.Min(x / k, cw - 1);

            var cropX = selection.X - x0; var cropZ = selection.Z - z0;
            var countCrop = checked(side * side);
            var baseline = new float[countCrop];
            var result = new float[countCrop];
            var cropTypes = new byte[countCrop];
            var footprint = 0; var eligible = 0; var changed = 0; var limited = 0;
            double sumCut = 0d, maxCut = 0d;

            for (var z = 0; z < side; z++)
            {
                if ((z & 15) == 0) Progress(guard, "Apply lowering-only floodplain floor", .86d + .07d * z / side);
                for (var x = 0; x < side; x++)
                {
                    var p = (cropZ + z) * w + cropX + x;
                    var q = z * side + x;
                    var h = heights[p];
                    if (!float.IsFinite(h)) throw new InvalidOperationException("Nonfinite EDEN crop.");
                    baseline[q] = result[q] = h;
                    cropTypes[q] = types[p];
                    var a = Owner(cropX + x, cropZ + z);
                    if (types[p] == land && mask[global[a]] != 0) footprint++;
                    if (weightField[p] <= 0d) continue;
                    eligible++;
                    var cap = Math.Min(MAX_CUT, Math.Max(0d, h - sea));
                    var requested = Math.Max(0d, h - smoothTarget[p]);
                    var cut = Math.Min(requested, cap) * weightField[p];
                    var value = (float)Math.Min(h, (double)h - cut);
                    // Roundoff must not create a raising or over-cap result.
                    if ((double)h - value > cap)
                        value = BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(value)
                            + (value < 0f ? -1 : 1));
                    if (!float.IsFinite(value) || value > h || (double)h - value > cap
                        || (h >= sea && value < sea))
                        throw new InvalidOperationException("Floodplain lowering exceeds its constraint.");
                    result[q] = value;
                    var actual = (double)h - value;
                    if (requested - actual > .01d) limited++;
                    if (actual > .001d) changed++;
                    sumCut += actual; maxCut = Math.Max(maxCut, actual);
                }
            }

            long edges = 0, before = 0, after = 0;
            for (var z = 0; z < side; z++)
            {
                if ((z & 31) == 0) Progress(guard, "Check actual floodplain grades", .93d + .06d * z / side);
                for (var x = 0; x < side; x++)
                {
                    var p = (cropZ + z) * w + cropX + x;
                    if (weightField[p] < .99d) continue;
                    var r = Receiver(p);
                    if (r < 0 || weightField[r] < .99d) continue;
                    var rx = r % w - cropX; var rz = r / w - cropZ;
                    if ((uint)rx >= (uint)side || (uint)rz >= (uint)side) continue;
                    var a = z * side + x; var b = rz * side + rx;
                    var length = spacing * Math.Sqrt((rx - x) * (rx - x) + (rz - z) * (rz - z));
                    var limit = MAX_GRADE * length + .01d;
                    var oldDrop = (double)baseline[a] - baseline[b];
                    var newDrop = (double)result[a] - result[b];
                    edges++;
                    if (oldDrop < -.01d || oldDrop > limit) before++;
                    if (newDrop < -.01d || newDrop > limit) after++;
                }
            }

            Progress(guard, "Verify floodplain result", .99d);
            // Verify every crop sample, including unchanged water/margins.
            for (var q = 0; q < countCrop; q++)
            {
                var p = (cropZ + q / side) * w + cropX + q % side;
                if (!float.IsFinite(result[q]) || result[q] > baseline[q]
                    || cropTypes[q] != types[p]
                    || (weightField[p] == 0d || cropTypes[q] != land)
                    && BitConverter.SingleToInt32Bits(result[q]) != BitConverter.SingleToInt32Bits(baseline[q]))
                    throw new InvalidOperationException("Invalid floodplain crop result.");
            }

            watch.Stop();
            return new RegionalFloodplainErosion(input, selection, baseline, result, cropTypes,
                footprint, eligible, changed, limited, edges, before, after,
                eligible == 0 ? 0d : sumCut / eligible, maxCut, watch.Elapsed.TotalSeconds);
        }
    }
}
