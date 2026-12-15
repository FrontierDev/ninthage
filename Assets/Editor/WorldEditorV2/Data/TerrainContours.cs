using System;
using System.Diagnostics;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    internal sealed class TerrainContours
    {
        internal const double MIN_CHANNEL_AREA = 0.1d;
        internal const int VIEW_COUNT = 4;
        private const byte MINOR_FLOOR = 1, MAJOR_FLOOR = 2;
        private const double SUPPORT_SLOPE = 8d, ENTRY_GRADE = 0.10510423527d;
        private const double WALL_GRADE = 0.17632698071d;
        private const long MIB = 1024L * 1024L;

        internal static readonly Color32 RIDGE = new(167, 91, 196, 255);
        internal static readonly Color32 DIVIDE = new(151, 132, 174, 215);
        internal static readonly Color32 WALL = new(244, 154, 43, 255);
        internal static readonly Color32 FLOOR = new(36, 149, 235, 255);
        internal static readonly Color32 TRIBUTARY = new(94, 195, 220, 220);
        internal static readonly Color32 COINCIDENT = new(232, 92, 113, 255);

        internal TerrainMorphology Morphology { get; }
        internal CoastalMorphology Coast { get; }
        internal ValleyNetwork Network { get; }
        internal double Seconds { get; private set; }

        private readonly int[] _reference, _labels;
        private readonly float[] _relative;
        private readonly byte[] _floor, _low, _divide, _ridge, _wall;
        internal long LandUnits { get; private set; }
        internal long ChannelReferenceUnits { get; private set; }
        internal long TerminalReferenceUnits { get; private set; }
        internal long UnresolvedUnits { get; private set; }
        internal long NegativeRelativeUnits { get; private set; }
        internal int ReachCount { get; private set; }
        internal int NativeMinorNodes { get; private set; }
        internal int NativeMajorNodes { get; private set; }
        internal long DivideFaces { get; private set; }
        internal long RidgeFaces { get; private set; }
        internal long JunctionCuts { get; private set; }
        internal long WallFaces { get; private set; }
        internal long CoincidentFaces { get; private set; }
        internal long WallNearRidgeFaces { get; private set; }
        internal long CombinedOverlapPixels { get; private set; }

        internal long ResultBytes => 17L * _labels.LongLength;
        internal int ReferenceAt(int i) => _reference[i] - 1;
        internal int WatershedAt(int i) => _labels[i];
        internal float RelativeAt(int i) => _relative[i];
        internal bool IsPrimaryFloor(int i) => (_floor[i] & MAJOR_FLOOR) != 0;
        internal bool IsTributaryFloor(int i) => (_floor[i] & MINOR_FLOOR) != 0;
        internal bool HasLowSupport(int i) => _low[i] != 0;
        internal byte DivideAt(int i) => _divide[i];
        internal byte RidgeAt(int i) => _ridge[i];
        internal byte WallAt(int i) => _wall[i];

        private TerrainContours(TerrainMorphology morphology, CoastalMorphology coast, ValleyNetwork network)
        {
            Morphology = morphology;
            Coast = coast;
            Network = network;
            var n = checked(morphology.Width * morphology.Depth);
            _reference = new int[n];
            _labels = new int[n];
            _relative = new float[n];
            Array.Fill(_relative, float.NaN);
            _floor = new byte[n];
            _low = new byte[n];
            _divide = new byte[n];
            _ridge = new byte[n];
            _wall = new byte[n];
        }

        internal static long EstimatedWorkingBytes(TerrainMorphology morphology, ValleyNetwork network)
        {
            var g = morphology.Input.Grid;
            return checked(14L * g.SampleCount + 48L * morphology.Width * morphology.Depth
                + 48L * g.PreviewWidth * g.PreviewDepth + 128L * MIB);
        }

        internal static string AdmissionError(TerrainMorphology morphology,
            CoastalMorphology coast, ValleyNetwork network)
        {
            if (morphology == null || coast == null || network == null
                || !ReferenceEquals(coast.Base, morphology)
                || !ReferenceEquals(network.Input, morphology.Input))
                return "Build current valleys, morphology and coastal morphology first.";
            var g = morphology.Input.Grid;
            if (g.SampleCount > DrainageFields.MAX_SAMPLES)
                return "Terrain contours exceed the canonical sample limit.";
            var bytes = checked(EstimatedWorkingBytes(morphology, network)
                + morphology.ResultBytes + coast.ResultBytes + network.ResultBytes
                + 36L * g.PreviewWidth * g.PreviewDepth);
            var physical = (long)SystemInfo.systemMemorySize * MIB;
            return bytes > 4096L * MIB || physical > 0 && bytes > physical / 2
                ? "Contour analysis exceeds the working memory limit." : null;
        }

        private static void Progress(string message, double fraction)
        {
            if (EditorUtility.DisplayCancelableProgressBar("Terrain contours", message,
                    Mathf.Clamp01((float)fraction)))
                throw new OperationCanceledException("Terrain contour analysis canceled.");
        }

        private int AnalysisCell(int native)
        {
            var g = Morphology.Input.Grid;
            var k = TerrainMorphology.CELL_SIZE / g.Spacing;
            return Math.Min(Morphology.Depth - 1, native / g.Width / k) * Morphology.Width
                + Math.Min(Morphology.Width - 1, native % g.Width / k);
        }

        private int Neighbour(int i, int direction)
        {
            var w = Morphology.Width;
            var x = i % w;
            var z = i / w;
            return direction switch
            {
                0 => x + 1 < w ? i + 1 : -1,
                1 => z + 1 < Morphology.Depth ? i + w : -1,
                2 => x > 0 ? i - 1 : -1,
                3 => z > 0 ? i - w : -1,
                _ => -1
            };
        }

        private static void SetFace(byte[] faces, int i, int j, int dir)
        {
            faces[i] |= (byte)(1 << dir);
            faces[j] |= (byte)(1 << ((dir + 2) & 3));
        }

        private static double Distance(TerrainMorphology.Cell a, TerrainMorphology.Cell b)
        {
            var dx = b.LandX - a.LandX;
            var dz = b.LandZ - a.LandZ;
            return Math.Sqrt(dx * dx + dz * dz);
        }

        private byte[] ReadGraph(out uint[] area)
        {
            var g = Morphology.Input.Grid;
            var n = checked((int)g.SampleCount);
            var direction = new byte[n];
            area = new uint[n];
            var block = ResampledHeightfields.BLOCK_SIZE;
            byte[] localDirection = null;
            uint[] localArea = null;
            for (var bz = 0; bz < g.BlocksZ; bz++)
            for (var bx = 0; bx < g.BlocksX; bx++)
            {
                Progress("Read ordinary drainage", 0.12d * (bz * (double)g.BlocksX + bx)
                    / (g.BlocksX * (double)g.BlocksZ));
                var sx = bx * block;
                var sz = bz * block;
                var bw = Math.Min(block, g.Width - sx);
                var bd = Math.Min(block, g.Depth - sz);
                var count = bw * bd;
                if (localDirection == null || localDirection.Length != count)
                {
                    localDirection = new byte[count];
                    localArea = new uint[count];
                }
                Morphology.Input.After.ReadValleyBlock(bx, bz, localDirection, localArea);
                for (var z = 0; z < bd; z++)
                {
                    var dest = (sz + z) * g.Width + sx;
                    Array.Copy(localDirection, z * bw, direction, dest, bw);
                    Array.Copy(localArea, z * bw, area, dest, bw);
                }
            }
            return direction;
        }

        private uint ChannelThreshold()
        {
            var g = Morphology.Input.Grid;
            return (uint)Math.Ceiling(MIN_CHANNEL_AREA * 1000000d
                / (g.Spacing * (double)g.Spacing / 4d));
        }

        private static bool Channel(byte d, uint area, uint threshold)
            => d <= DrainageFields.EDGE_OUTLET && area >= threshold;

        private int[] BuildReaches(byte[] direction, uint[] area, uint threshold)
        {
            var g = Morphology.Input.Grid;
            var n = direction.Length;
            var indegree = new byte[n];
            var reach = new int[n];
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Count channel junctions", 0.12d + 0.06d * i / n);
                if (!Channel(direction[i], area[i], threshold) || direction[i] >= 8) continue;
                var j = DrainageFields.Receiver(i, direction[i], g.Width);
                if (!Channel(direction[j], area[j], threshold))
                    throw new InvalidDataException("Channel loses downstream receiver.");
                indegree[j]++;
            }
            var work = 0;
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Trace drainage reaches", 0.18d + 0.08d * i / n);
                if (!Channel(direction[i], area[i], threshold) || indegree[i] == 1) continue;
                ReachCount++;
                var j = i;
                while (true)
                {
                    if ((work++ & 65535) == 0) Progress("Trace drainage reaches", 0.18d + 0.08d * i / n);
                    if (reach[j] != 0) throw new InvalidDataException("Duplicate channel membership.");
                    reach[j] = i + 1;
                    if (direction[j] >= 8) break;
                    var next = DrainageFields.Receiver(j, direction[j], g.Width);
                    if (indegree[next] != 1) break;
                    j = next;
                }
            }
            return reach;
        }

        private int[] ResolveReferences(byte[] direction, uint[] area, int[] reach, uint threshold)
        {
            var g = Morphology.Input.Grid;
            var n = direction.Length;
            var reference = new int[n];
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Register channels and terminals", 0.26d + 0.03d * i / n);
                var d = direction[i];
                if (d > DrainageFields.EDGE_OUTLET) continue;
                var channel = Channel(d, area[i], threshold);
                if (channel && reach[i] == 0)
                    throw new InvalidDataException("Unlabelled channel reach.");
                reference[i] = channel || d >= 8 ? i + 1 : -1;
            }
            var work = 0;
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Resolve every terrestrial drainage path", 0.29d + 0.11d * i / n);
                if (reference[i] != -1) continue;
                var j = i;
                while (reference[j] == -1)
                {
                    if ((work++ & 65535) == 0) Progress("Resolve every terrestrial drainage path", 0.29d + 0.11d * i / n);
                    reference[j] = -2;
                    j = DrainageFields.Receiver(j, direction[j], g.Width);
                    if ((uint)j >= (uint)n) throw new InvalidDataException("Receiver outside the grid.");
                }
                var resolved = reference[j];
                if (resolved <= 0) throw new InvalidDataException("Cyclic or non-land drainage path.");
                j = i;
                while (reference[j] == -2)
                {
                    if ((work++ & 65535) == 0) Progress("Resolve every terrestrial drainage path", 0.29d + 0.11d * i / n);
                    reference[j] = resolved;
                    j = DrainageFields.Receiver(j, direction[j], g.Width);
                }
            }
            return reference;
        }

        private static int Label(int native, int[] reference, int[] reach)
        {
            var r = reference[native];
            if (r <= 0) return 0;
            return reach[r - 1] != 0 ? reach[r - 1] : r;
        }

        private void RegisterReferences(byte[] direction, uint[] area, int[] reach, int[] reference,
            uint threshold, byte[] floorPixels)
        {
            var g = Morphology.Input.Grid;
            var best = new double[_labels.Length];
            Array.Fill(best, double.PositiveInfinity);
            for (var i = 0; i < direction.Length; i++)
            {
                if ((i & 65535) == 0) Progress("Register land references and channel lines", 0.40d + 0.14d * i / direction.Length);
                if (direction[i] > DrainageFields.EDGE_OUTLET) continue;
                var cell = AnalysisCell(i);
                var b = Morphology.GetCell(cell);
                var x = i % g.Width;
                var z = i / g.Width;
                if (Channel(direction[i], area[i], threshold))
                {
                    var major = Morphology.Input.After.AreaSquareMetres(area[i]) / 1000000d >= Network.MinimumArea;
                    var flag = major ? MAJOR_FLOOR : MINOR_FLOOR;
                    _floor[cell] |= flag;
                    if (major) NativeMajorNodes++; else NativeMinorNodes++;
                    var px = DrainageFields.MapIndex(x, g.Width, g.PreviewWidth);
                    var pz = DrainageFields.MapIndex(z, g.Depth, g.PreviewDepth);
                    floorPixels[pz * g.PreviewWidth + px] |= flag;
                }
                if (b.LandUnits == 0 || !double.IsFinite(b.LandX) || !double.IsFinite(b.LandZ)) continue;
                var dx = g.MinX + x * (double)g.Spacing - b.LandX;
                var dz = g.MinZ + z * (double)g.Spacing - b.LandZ;
                var dist = dx * dx + dz * dz;
                if (dist >= best[cell]) continue;
                best[cell] = dist;
                _reference[cell] = reference[i];
                _labels[cell] = Label(i, reference, reach);
            }

            for (var i = 0; i < _labels.Length; i++)
            {
                if ((i & 65535) == 0) Progress("Account for every terrestrial cell", 0.54d + 0.02d * i / _labels.Length);
                var b = Morphology.GetCell(i);
                if (b.LandUnits == 0) continue;
                LandUnits += b.LandUnits;
                var r = ReferenceAt(i);
                if (r < 0 || _labels[i] == 0 || !b.HasConnectedLand || !float.IsFinite(b.MeanHeight))
                {
                    UnresolvedUnits += b.LandUnits;
                    continue;
                }
                var referenceCell = Morphology.GetCell(AnalysisCell(r));
                if (!referenceCell.HasConnectedLand || !float.IsFinite(referenceCell.MeanHeight))
                {
                    UnresolvedUnits += b.LandUnits;
                    continue;
                }
                _relative[i] = b.MeanHeight - referenceCell.MeanHeight;
                if (_relative[i] < 0f) NegativeRelativeUnits += b.LandUnits;
                if (reach[r] != 0) ChannelReferenceUnits += b.LandUnits;
                else TerminalReferenceUnits += b.LandUnits;
            }
        }

        private void MarkJoinFace(byte[] cuts, int a, int b, int labelA, int labelB)
        {
            if (a == b) return;
            if (!((_labels[a] == labelA && _labels[b] == labelB)
                || (_labels[a] == labelB && _labels[b] == labelA))) return;
            for (var dir = 0; dir < 4; dir++)
            {
                if (Neighbour(a, dir) != b || !Morphology.CanConnect(a, b, dir)) continue;
                SetFace(cuts, a, b, dir);
                return;
            }
        }

        private byte[] FindJunctionCuts(byte[] direction, int[] reference, int[] reach)
        {
            var g = Morphology.Input.Grid;
            var w = Morphology.Width;
            var cuts = new byte[_labels.Length];
            for (var i = 0; i < direction.Length; i++)
            {
                if ((i & 65535) == 0) Progress("Separate channel junction cuts from divides", 0.56d + 0.07d * i / direction.Length);
                if (reach[i] == 0 || direction[i] >= 8) continue;
                var j = DrainageFields.Receiver(i, direction[i], g.Width);
                var la = Label(i, reference, reach);
                var lb = Label(j, reference, reach);
                if (la == lb) continue;
                var a = AnalysisCell(i);
                var b = AnalysisCell(j);
                if (a == b) continue;
                var ax = a % w; var az = a / w;
                var bx = b % w; var bz = b / w;
                if (ax == bx || az == bz) MarkJoinFace(cuts, a, b, la, lb);
                else
                {
                    var c = az * w + bx;
                    var d = bz * w + ax;
                    MarkJoinFace(cuts, a, c, la, lb);
                    MarkJoinFace(cuts, c, b, la, lb);
                    MarkJoinFace(cuts, a, d, la, lb);
                    MarkJoinFace(cuts, d, b, la, lb);
                }
            }
            return cuts;
        }

        private bool CrestEvidence(int i)
        {
            var b = Morphology.GetCell(i);
            return b.Kind == TerrainMorphology.Landform.RidgeOrSummit
                && b.CrestScale != byte.MaxValue;
        }

        private void TraceDivides(byte[] cuts)
        {
            var n = _labels.Length;
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Trace watershed boundaries", 0.63d + 0.06d * i / n);
                if (_labels[i] == 0) continue;
                for (var dir = 0; dir < 2; dir++)
                {
                    var j = Neighbour(i, dir);
                    if (j < 0 || _labels[j] == 0 || _labels[i] == _labels[j]
                        || !Morphology.CanConnect(i, j, dir)) continue;
                    if ((cuts[i] & (1 << dir)) != 0)
                    {
                        JunctionCuts++;
                        continue;
                    }
                    SetFace(_divide, i, j, dir);
                    DivideFaces++;
                    if (!CrestEvidence(i) && !CrestEvidence(j)) continue;
                    SetFace(_ridge, i, j, dir);
                    RidgeFaces++;
                }
            }
        }

        private bool SupportsBottom(int i)
        {
            var b = Morphology.GetCell(i);
            var h = _relative[i];
            if (!b.HasConnectedLand || !float.IsFinite(b.MeanHeight) || !float.IsFinite(b.SlopeDegrees)
                || !float.IsFinite(h) || CrestEvidence(i)
                || b.Kind == TerrainMorphology.Landform.SteepSlope) return false;
            var relief = Morphology.Applied.MinimumRelief;
            double sigma = 0d;
            for (var scale = 1; scale <= 2; scale++)
            {
                var v = Morphology.GetScale(i, scale);
                if (v.Valid) sigma = Math.Max(sigma, v.StandardDeviation);
            }
            var upper = Math.Max(relief, Math.Clamp(0.5d * sigma, 8d, 48d));
            return h >= -Math.Max(16d, 2d * relief) && h <= upper
                && b.SlopeDegrees <= Math.Min(SUPPORT_SLOPE, Morphology.Applied.GentleDegrees);
        }

        private bool ConnectedGentle(int i, int j, int dir)
        {
            if (!Morphology.CanConnect(i, j, dir)) return false;
            var a = Morphology.GetCell(i);
            var b = Morphology.GetCell(j);
            var length = Distance(a, b);
            var grade = Math.Tan(Math.Min(SUPPORT_SLOPE, Morphology.Applied.GentleDegrees) * Math.PI / 180d);
            return length > 0d && Math.Abs((double)b.MeanHeight - a.MeanHeight) <= grade * length;
        }

        private void BuildBottomSupport()
        {
            var n = _labels.Length;
            var queue = new int[n];
            var tail = 0;
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Register bottom references", 0.69d + 0.03d * i / n);
                var b = Morphology.GetCell(i);
                if (!b.HasConnectedLand || !float.IsFinite(b.MeanHeight)) continue;
                var channel = _floor[i] != 0 && !CrestEvidence(i);
                var r = ReferenceAt(i);
                var terminal = r >= 0 && AnalysisCell(r) == i && SupportsBottom(i);
                if (!channel && !terminal) continue;
                _low[i] = 1;
                queue[tail++] = i;
            }
            for (var head = 0; head < tail; head++)
            {
                if ((head & 65535) == 0) Progress("Trace connected near-bottom support", 0.72d + 0.06d * head / n);
                var i = queue[head];
                for (var dir = 0; dir < 4; dir++)
                {
                    var j = Neighbour(i, dir);
                    if (j < 0 || _low[j] != 0 || !SupportsBottom(j) || !ConnectedGentle(i, j, dir)) continue;
                    _low[j] = 1;
                    queue[tail++] = j;
                }
            }
        }

        private bool RisingWall(int low, int high, int dir)
        {
            if (!Morphology.CanConnect(low, high, dir)) return false;
            var a = Morphology.GetCell(low);
            var b = Morphology.GetCell(high);
            if (!float.IsFinite(a.MeanHeight) || !float.IsFinite(b.MeanHeight)
                || !float.IsFinite(b.SlopeDegrees) || b.SlopeDegrees < SUPPORT_SLOPE) return false;
            var d1 = Distance(a, b);
            var dh1 = (double)b.MeanHeight - a.MeanHeight;
            if (d1 <= 0d || dh1 <= 0.5d || dh1 < ENTRY_GRADE * d1) return false;
            for (var turn = -1; turn <= 1; turn++)
            {
                var nextDir = (dir + turn + 4) & 3;
                var k = Neighbour(high, nextDir);
                if (k < 0 || _low[k] != 0 || !Morphology.CanConnect(high, k, nextDir)) continue;
                var c = Morphology.GetCell(k);
                if (!float.IsFinite(c.MeanHeight)) continue;
                var d2 = Distance(b, c);
                var dh2 = (double)c.MeanHeight - b.MeanHeight;
                var length = d1 + d2;
                if (d2 > 0d && dh2 > 0.5d && length >= 48d
                    && dh1 + dh2 >= WALL_GRADE * length
                    && dh1 + dh2 >= Morphology.Applied.MinimumRelief)
                    return true;
            }
            return false;
        }

        private bool NearRidge(int i)
        {
            var w = Morphology.Width;
            var x = i % w;
            var z = i / w;
            for (var dz = -2; dz <= 2; dz++)
            for (var dx = -2; dx <= 2; dx++)
            {
                if (dx * dx + dz * dz > 4) continue;
                var a = x + dx; var b = z + dz;
                if ((uint)a < (uint)w && (uint)b < (uint)Morphology.Depth && _ridge[b * w + a] != 0)
                    return true;
            }
            return false;
        }

        private void TraceWalls()
        {
            var n = _labels.Length;
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Locate lower breaks of enclosing slopes", 0.78d + 0.10d * i / n);
                if (_low[i] == 0) continue;
                for (var dir = 0; dir < 4; dir++)
                {
                    var j = Neighbour(i, dir);
                    if (j < 0 || _low[j] != 0 || !RisingWall(i, j, dir)) continue;
                    SetFace(_wall, i, j, dir);
                    WallFaces++;
                    if ((_divide[i] & (1 << dir)) != 0) CoincidentFaces++;
                    if (NearRidge(i) || NearRidge(j)) WallNearRidgeFaces++;
                }
            }
        }

        private static void PaintLine(byte[] target, int width, int height,
            int x0, int z0, int x1, int z1, byte flag)
        {
            var dx = Math.Abs(x1 - x0);
            var dz = -Math.Abs(z1 - z0);
            var sx = x0 < x1 ? 1 : -1;
            var sz = z0 < z1 ? 1 : -1;
            var error = dx + dz;
            while (true)
            {
                if ((uint)x0 < (uint)width && (uint)z0 < (uint)height)
                    target[z0 * width + x0] |= flag;
                if (x0 == x1 && z0 == z1) break;
                var twice = 2 * error;
                if (twice >= dz) { error += dz; x0 += sx; }
                if (twice <= dx) { error += dx; z0 += sz; }
            }
        }

        private void RegisterFloorEdges(byte[] direction, uint[] area, uint threshold, byte[] pixels)
        {
            var g = Morphology.Input.Grid;
            for (var i = 0; i < direction.Length; i++)
            {
                if ((i & 65535) == 0) Progress("Register actual channel edges", 0.88d);
                if (!Channel(direction[i], area[i], threshold) || direction[i] >= 8) continue;
                var j = DrainageFields.Receiver(i, direction[i], g.Width);
                var major = Morphology.Input.After.AreaSquareMetres(area[i]) / 1000000d >= Network.MinimumArea;
                PaintLine(pixels, g.PreviewWidth, g.PreviewDepth,
                    DrainageFields.MapIndex(i % g.Width, g.Width, g.PreviewWidth),
                    DrainageFields.MapIndex(i / g.Width, g.Depth, g.PreviewDepth),
                    DrainageFields.MapIndex(j % g.Width, g.Width, g.PreviewWidth),
                    DrainageFields.MapIndex(j / g.Width, g.Depth, g.PreviewDepth),
                    major ? MAJOR_FLOOR : MINOR_FLOOR);
            }
        }

        private void PaintFace(byte[] target, int i, int dir, byte flag)
        {
            var g = Morphology.Input.Grid;
            var k = TerrainMorphology.CELL_SIZE / g.Spacing;
            var x = i % Morphology.Width * k;
            var z = i / Morphology.Width * k;
            int x0, z0, x1, z1;
            if (dir == 0)
            {
                x0 = x1 = x + k; z0 = z; z1 = z + k;
            }
            else
            {
                x0 = x; x1 = x + k; z0 = z1 = z + k;
            }
            PaintLine(target, g.PreviewWidth, g.PreviewDepth,
                DrainageFields.MapIndex(x0, g.Width, g.PreviewWidth),
                DrainageFields.MapIndex(z0, g.Depth, g.PreviewDepth),
                DrainageFields.MapIndex(x1, g.Width, g.PreviewWidth),
                DrainageFields.MapIndex(z1, g.Depth, g.PreviewDepth), flag);
        }

        private Color32[][] MakePreviews(byte[] floorPixels)
        {
            var g = Morphology.Input.Grid;
            var count = checked(g.PreviewWidth * g.PreviewDepth);
            var divides = new byte[count];
            var walls = new byte[count];
            for (var i = 0; i < _labels.Length; i++)
            {
                if ((i & 65535) == 0) Progress("Register watershed and wall contours", 0.90d + 0.04d * i / _labels.Length);
                for (var dir = 0; dir < 2; dir++)
                {
                    var bit = 1 << dir;
                    if ((_divide[i] & bit) != 0)
                        PaintFace(divides, i, dir, (_ridge[i] & bit) != 0 ? (byte)2 : (byte)1);
                    if ((_wall[i] & bit) != 0) PaintFace(walls, i, dir, 1);
                }
            }
            var result = new Color32[VIEW_COUNT][];
            for (var view = 0; view < VIEW_COUNT; view++) result[view] = new Color32[count];
            for (var p = 0; p < count; p++)
            {
                if ((p & 65535) == 0) Progress("Compose contour review views", 0.94d + 0.05d * p / count);
                if (!Morphology.IsPreviewLand(p)) continue;
                var divide = divides[p] != 0;
                var wall = walls[p] != 0;
                var floor = floorPixels[p] != 0;
                if (divide) result[1][p] = (divides[p] & 2) != 0 ? RIDGE : DIVIDE;
                if (wall) result[2][p] = WALL;
                if (floor) result[3][p] = (floorPixels[p] & MAJOR_FLOOR) != 0 ? FLOOR : TRIBUTARY;
                if (divide && wall)
                {
                    CombinedOverlapPixels++;
                    result[0][p] = COINCIDENT;
                }
                else if (floor) result[0][p] = result[3][p];
                else if (wall) result[0][p] = WALL;
                else if (divide) result[0][p] = result[1][p];
            }
            return result;
        }

        internal static TerrainContours Build(TerrainMorphology morphology, CoastalMorphology coast,
            ValleyNetwork network, out Color32[][] pixels)
        {
            var admission = AdmissionError(morphology, coast, network);
            if (admission != null) throw new InvalidOperationException(admission);
            var watch = Stopwatch.StartNew();
            var t = new TerrainContours(morphology, coast, network);
            var g = morphology.Input.Grid;
            var floorPixels = new byte[checked(g.PreviewWidth * g.PreviewDepth)];
            var direction = t.ReadGraph(out var area);
            var threshold = t.ChannelThreshold();
            var reach = t.BuildReaches(direction, area, threshold);
            var reference = t.ResolveReferences(direction, area, reach, threshold);
            t.RegisterReferences(direction, area, reach, reference, threshold, floorPixels);
            var cuts = t.FindJunctionCuts(direction, reference, reach);
            t.TraceDivides(cuts);
            t.BuildBottomSupport();
            t.TraceWalls();
            t.RegisterFloorEdges(direction, area, threshold, floorPixels);
            pixels = t.MakePreviews(floorPixels);
            t.Seconds = watch.Elapsed.TotalSeconds;
            return t;
        }
    }
}
