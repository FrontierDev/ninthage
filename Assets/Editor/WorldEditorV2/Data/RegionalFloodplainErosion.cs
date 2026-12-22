using System;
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
            return checked(5L * m.Width * m.Depth + 112L * padded * padded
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
                    if (mask[i] == 0 || contours.WatershedAt(i) == 0 || !cell.HasConnectedLand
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

            // Target floor and weight.
            var weightField = new double[n];
            var targetField = new double[n];
            for (var p = 0; p < n; p++)
            {
                if ((p & 65535) == 0) Progress(guard, "Fit floodplain floor", .73d + .04d * p / n);
                var c = reference[p];
                if (c < 0 || eligibleWeight[p] == 0d) continue;
                var hand = heights[p] - level[c];
                if (hand > FLOOD_HEIGHT_METRES) continue;
                var halfWidth = Math.Clamp(CHANNEL_HALF_WIDTH_MIN
                    + 6d * Math.Sqrt(area[c] * spacing * spacing / 4d / 1e6d),
                    CHANNEL_HALF_WIDTH_MIN, CHANNEL_HALF_WIDTH_MAX);
                var channelCut = CHANNEL_DEPTH_METRES * (1d - Smooth01(pathMetres[p] / halfWidth));
                weightField[p] = eligibleWeight[p]
                    * (1d - Smooth01((hand - .6d * FLOOD_HEIGHT_METRES) / (.4d * FLOOD_HEIGHT_METRES)));
                targetField[p] = level[c] + FLOOR_RISE_GRADE * pathMetres[p] - channelCut;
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
                if (weightField[p] > 0d) smoothTarget[p] = num[p] / den[p];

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
