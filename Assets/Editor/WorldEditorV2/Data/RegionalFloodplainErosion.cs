using System;
using System.Diagnostics;
using UnityEditor;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>A temporary lowering-only floodplain crop derived from saved EDEN terrain.</summary>
    internal sealed class RegionalFloodplainErosion
    {
        private const int PROFILE_REACH_METRES = 256, HALO_METRES = 320;
        private const double INCISION = 4d, MAX_CUT = 32d, MAX_GRADE = .04d;
        private const double BANK_TRANSITION = 16d, BANK_CUT_RATIO = .5d;
        private static readonly int[] DX = { 1, 0, -1, 0 };
        private static readonly int[] DZ = { 0, 1, 0, -1 };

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
            return checked(5L * m.Width * m.Depth + 40L * padded * padded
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
            var block = ResampledHeightfields.BLOCK_SIZE;
            for (var bz = z0 / block; bz <= (z0 + d - 1) / block; bz++)
            for (var bx = x0 / block; bx <= (x0 + w - 1) / block; bx++)
            {
                guard.Check("Floodplain drainage block");
                var raw = drainage.ReadDirectionBlock(bx, bz);
                var bx0 = bx * block; var bz0 = bz * block;
                var bw = Math.Min(block, g.Width - bx0);
                var a = Math.Max(x0, bx0);
                var b = Math.Min(x0 + w, bx0 + bw);
                var c = Math.Max(z0, bz0);
                var e = Math.Min(z0 + d, bz0 + Math.Min(block, g.Depth - bz0));
                for (var z = c; z < e; z++)
                    Array.Copy(raw, (z - bz0) * bw + a - bx0,
                        direction, (z - z0) * w + a - x0, b - a);
            }

            var valid = new byte[nc];
            var labels = new int[nc];
            var global = new int[nc];
            var ceiling = new double[nc];
            var next = new double[nc];
            var votes = new int[checked(nc * 4)];
            var samples = new float[checked(k * k)];
            var protection = ValleyExpansionPotential.Protection.Ridge
                | ValleyExpansionPotential.Protection.Shoreline
                | ValleyExpansionPotential.Protection.Upland;

            for (var z = 0; z < cd; z++)
            {
                if ((z & 15) == 0) Progress(guard, "Measure broad floodplain surface", .54d + .08d * z / cd);
                for (var x = 0; x < cw; x++)
                {
                    var c = z * cw + x;
                    var i = (cz0 + z) * m.Width + cx0 + x;
                    global[c] = i;
                    labels[c] = contours.WatershedAt(i);
                    var cell = m.GetCell(i);
                    if (mask[i] == 0 || labels[c] == 0 || !cell.HasConnectedLand
                        || cell.IsMixed || cell.LandUnits == 0 || !float.IsFinite(cell.MeanHeight)
                        || cell.Kind == TerrainMorphology.Landform.Uncertain
                        || (expansion.ProtectionAt(i) & protection) != 0 || expansion.SummitGroundAt(i))
                        continue;

                    var count = 0;
                    for (var j = 0; j < k; j++)
                    for (var l = 0; l < k; l++)
                    {
                        var p = (z * k + j) * w + x * k + l;
                        if (types[p] != land) continue;
                        if (!float.IsFinite(heights[p]))
                            throw new InvalidOperationException("Nonfinite EDEN floodplain input.");
                        samples[count++] = heights[p];
                    }
                    if (count == 0) continue;
                    Array.Sort(samples, 0, count);
                    ceiling[c] = samples[(count - 1) / 4] - INCISION;
                    valid[c] = 1;
                }
            }

            int Owner(int x, int z)
                => Math.Min(z / k, cd - 1) * cw + Math.Min(x / k, cw - 1);

            int Neighbour(int c, int dir)
            {
                var x = c % cw + DX[dir]; var z = c / cw + DZ[dir];
                return (uint)x < (uint)cw && (uint)z < (uint)cd ? z * cw + x : -1;
            }

            bool Connected(int a, int b, int dir)
                => a >= 0 && b >= 0 && valid[a] != 0 && valid[b] != 0
                    && labels[a] == labels[b] && m.CanConnect(global[a], global[b], dir);

            int Cardinal(int a, int b)
            {
                var dx = b % cw - a % cw;
                var dz = b / cw - a / cw;
                if (dz == 0) return dx == 1 ? 0 : dx == -1 ? 2 : -1;
                if (dx == 0) return dz == 1 ? 1 : dz == -1 ? 3 : -1;
                return -1;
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

            for (var z = 0; z < d; z++)
            {
                if ((z & 31) == 0) Progress(guard, "Register downstream face evidence", .62d + .06d * z / d);
                for (var x = 0; x < w; x++)
                {
                    var p = z * w + x;
                    if (types[p] != land) continue;
                    var a = Owner(x, z);
                    if (valid[a] == 0) continue;
                    var r = Receiver(p);
                    if (r < 0 || types[r] != land) continue;
                    var b = Owner(r % w, r / w);
                    var dir = Cardinal(a, b);
                    if (dir >= 0 && Connected(a, b, dir)) votes[4 * a + dir]++;
                }
            }

            // A finite-range min-plus solve over the whole floodplain surface.
            // A lower neighbour constrains the ceiling, never raises it.
            var profilePasses = (PROFILE_REACH_METRES + m.CellSize - 1) / m.CellSize;
            for (var pass = 0; pass < profilePasses; pass++)
            {
                Progress(guard, "Fit floodplain elevation ceiling", .68d + .08d * pass / profilePasses);
                for (var a = 0; a < nc; a++)
                {
                    var h = ceiling[a];
                    if (valid[a] != 0)
                    {
                        for (var dir = 0; dir < 4; dir++)
                        {
                            var b = Neighbour(a, dir);
                            if (!Connected(a, b, dir)) continue;
                            var reverse = (dir + 2) & 3;
                            var cost = votes[4 * b + reverse] > votes[4 * a + dir]
                                ? 0d : MAX_GRADE * m.CellSize;
                            h = Math.Min(h, ceiling[b] + cost);
                        }
                    }
                    next[a] = h;
                }
                (ceiling, next) = (next, ceiling);
            }

            // All incident cells must permit a vertex, including shared faces.
            var allowed = new byte[n];
            for (var z = 1; z < d - 1; z++)
            {
                if ((z & 31) == 0) Progress(guard, "Protect floodplain margins", .76d + .05d * z / d);
                for (var x = 1; x < w - 1; x++)
                {
                    var p = z * w + x;
                    if (types[p] != land) continue;
                    var gx = x0 + x; var gz = z0 + z;
                    if (gx == 0 || gz == 0 || gx == g.Width - 1 || gz == g.Depth - 1)
                        continue;
                    var ax = x / k; var az = z / k;
                    var lx = x % k == 0 ? ax - 1 : ax;
                    var lz = z % k == 0 ? az - 1 : az;
                    var a = az * cw + ax;
                    if (valid[a] == 0) continue;
                    var ok = true;
                    for (var cz = lz; cz <= az; cz++)
                    for (var cx = lx; cx <= ax; cx++)
                    {
                        var b = cz * cw + cx;
                        if (valid[b] == 0 || labels[b] != labels[a]) ok = false;
                        if (cx < ax && !Connected(b, b + 1, 0)) ok = false;
                        if (cz < az && !Connected(b, b + cw, 1)) ok = false;
                    }
                    if (!ok) continue;
                    for (var dz = -1; dz <= 1; dz++)
                    for (var dx = -1; dx <= 1; dx++)
                        if (types[p + dz * w + dx] != land) ok = false;
                    if (ok) allowed[p] = 1;
                }
            }

            // Distance to the nearest excluded vertex, conservatively bounded
            // in metres. Only the first 64 m matter for the cap and taper.
            var distance = new int[n];
            Array.Fill(distance, int.MaxValue);
            var queue = new int[n];
            var tail = 0;
            var maxSteps = (int)Math.Ceiling(MAX_CUT / BANK_CUT_RATIO * Math.Sqrt(2d) / spacing);
            for (var p = 0; p < n; p++)
            {
                if ((p & 65535) == 0) guard.Check("Floodplain margin distance seeds");
                if (allowed[p] != 0) continue;
                distance[p] = 0;
                queue[tail++] = p;
            }
            for (var head = 0; head < tail; head++)
            {
                if ((head & 65535) == 0) Progress(guard, "Measure distance inside floodplain", .81d + .05d * head / n);
                var p = queue[head];
                if (distance[p] >= maxSteps) continue;
                var x = p % w; var z = p / w;
                for (var dir = 0; dir < 4; dir++)
                {
                    var xx = x + DX[dir]; var zz = z + DZ[dir];
                    if ((uint)xx >= (uint)w || (uint)zz >= (uint)d) continue;
                    var q = zz * w + xx;
                    if (distance[q] != int.MaxValue) continue;
                    distance[q] = distance[p] + 1;
                    queue[tail++] = q;
                }
            }

            double BoundaryDistance(int p)
                => Math.Min(maxSteps, distance[p]) * spacing / Math.Sqrt(2d);

            bool Contributor(int a, int b)
            {
                if (a == b) return true;
                var dir = Cardinal(a, b);
                if (dir >= 0) return Connected(a, b, dir);
                // Only immediate diagonal contributors are possible.
                var dx = b % cw - a % cw;
                var dz = b / cw - a / cw;
                if (Math.Abs(dx) != 1 || Math.Abs(dz) != 1) return false;
                var horizontal = dx > 0 ? 0 : 2;
                var vertical = dz > 0 ? 1 : 3;
                var h = Neighbour(a, horizontal);
                var v = Neighbour(a, vertical);
                return Connected(a, h, horizontal) && Connected(h, b, vertical)
                    || Connected(a, v, vertical) && Connected(v, b, horizontal);
            }

            double Target(int x, int z)
            {
                var a = Owner(x, z);
                var u = Math.Clamp(x / (double)k - .5d, 0d, cw - 1d);
                var v = Math.Clamp(z / (double)k - .5d, 0d, cd - 1d);
                var ix = (int)u; var iz = (int)v;
                var jx = Math.Min(ix + 1, cw - 1);
                var jz = Math.Min(iz + 1, cd - 1);
                var fx = u - ix; var fz = v - iz;
                double sum = 0d, weight = 0d;

                void Add(int cx, int cz, double s)
                {
                    var b = cz * cw + cx;
                    if (s <= 0d || valid[b] == 0 || labels[b] != labels[a]
                        || !Contributor(a, b)) return;
                    sum += s * ceiling[b]; weight += s;
                }

                Add(ix, iz, (1d - fx) * (1d - fz));
                Add(jx, iz, fx * (1d - fz));
                Add(ix, jz, (1d - fx) * fz);
                Add(jx, jz, fx * fz);
                return weight > 0d ? sum / weight : ceiling[a];
            }

            var cropX = selection.X - x0; var cropZ = selection.Z - z0;
            var countCrop = checked(side * side);
            var baseline = new float[countCrop];
            var result = new float[countCrop];
            var cropTypes = new byte[countCrop];
            var footprint = 0; var eligible = 0; var changed = 0; var limited = 0;
            double sumCut = 0d, maxCut = 0d;

            for (var z = 0; z < side; z++)
            {
                if ((z & 15) == 0) Progress(guard, "Apply lowering-only floodplain ceiling", .86d + .07d * z / side);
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
                    if (allowed[p] == 0) continue;
                    eligible++;
                    var dist = BoundaryDistance(p);
                    var fade = Smooth01(dist / BANK_TRANSITION);
                    var cap = Math.Min(MAX_CUT, Math.Min(BANK_CUT_RATIO * dist, Math.Max(0d, h - sea)));
                    var requested = Math.Max(0d, h - Target(cropX + x, cropZ + z));
                    var cut = Math.Min(requested, cap) * fade;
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
                    if (allowed[p] == 0 || BoundaryDistance(p) < BANK_TRANSITION) continue;
                    var r = Receiver(p);
                    if (r < 0 || allowed[r] == 0 || BoundaryDistance(r) < BANK_TRANSITION) continue;
                    var rx = r % w - cropX; var rz = r / w - cropZ;
                    if ((uint)rx >= (uint)side || (uint)rz >= (uint)side) continue;
                    if (labels[Owner(cropX + x, cropZ + z)] != labels[Owner(r % w, r / w)]) continue;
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
                    || (allowed[p] == 0 || cropTypes[q] != land)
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
