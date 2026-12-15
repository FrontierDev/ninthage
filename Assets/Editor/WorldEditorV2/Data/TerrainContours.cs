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
        internal const int VIEW_COUNT = 5;
        internal const double DEFAULT_MICRO_AREA = 0.1d;
        private const double SUPPORT_SLOPE = 12d;
        private const double WEAK_ENTRY = 0.03492076949d; // tan 2°
        private const double STRONG_ENTRY = 0.06992681194d; // tan 4°
        internal static readonly Color32 FRINGE = new(116, 137, 148, 220);
        private const byte MINOR_FLOOR = 1, MAJOR_FLOOR = 2;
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

        private readonly int[] _rawLabels;
        private readonly byte[] _fringe, _fringeFace;
        internal double MicroArea { get; }
        internal int RawCatchments { get; private set; }
        internal int RetainedCatchments { get; private set; }
        internal int MicroCatchments { get; private set; }
        internal int FringeGroups { get; private set; }
        internal ulong NativeLandUnits { get; private set; }
        internal ulong NativeFringeUnits { get; private set; }
        internal ulong NativeRetainedUnits => NativeLandUnits - NativeFringeUnits;
        internal long NativeDivideFaces { get; private set; }
        internal long NativeFringeFaces { get; private set; }
        internal long NativeCrestFaces { get; private set; }
        internal long SuppressedMicroFaces { get; private set; }
        internal long StrongWallFaces { get; private set; }
        internal long WeakWallFaces { get; private set; }
        internal long AcceptedWeakWallFaces { get; private set; }
        internal int RawCatchmentAt(int i) => _rawLabels[i];
        internal bool IsCoastalFringe(int i) => _fringe[i] != 0;

        private readonly int[] _reference, _labels;
        private readonly float[] _relative;
        private readonly byte[] _floor, _low, _divide, _ridge, _wall;
        internal long LandUnits { get; private set; }
        internal long ChannelReferenceUnits { get; private set; }
        internal long TerminalReferenceUnits { get; private set; }
        internal long UnresolvedUnits { get; private set; }
        internal long NegativeRelativeUnits { get; private set; }
        internal int NativeMinorNodes { get; private set; }
        internal int NativeMajorNodes { get; private set; }
        internal long DivideFaces { get; private set; }
        internal long RidgeFaces { get; private set; }
        internal long WallFaces { get; private set; }
        internal long CoincidentFaces { get; private set; }
        internal long WallNearRidgeFaces { get; private set; }
        internal long CombinedOverlapPixels { get; private set; }

        internal long ResultBytes => 23L * _labels.LongLength;
        internal int ReferenceAt(int i) => _reference[i] - 1;
        internal int WatershedAt(int i) => _labels[i];
        internal float RelativeAt(int i) => _relative[i];
        internal bool IsPrimaryFloor(int i) => (_floor[i] & MAJOR_FLOOR) != 0;
        internal bool IsTributaryFloor(int i) => (_floor[i] & MINOR_FLOOR) != 0;
        internal bool HasLowSupport(int i) => _low[i] != 0;
        internal byte DivideAt(int i) => _divide[i];
        internal byte RidgeAt(int i) => _ridge[i];
        internal byte WallAt(int i) => _wall[i];

        private TerrainContours(TerrainMorphology morphology, CoastalMorphology coast, ValleyNetwork network, double microArea)
        {
            Morphology = morphology;
            Coast = coast;
            Network = network;
            MicroArea = microArea;
            var n = checked(morphology.Width * morphology.Depth);
            _reference = new int[n];
            _labels = new int[n];
            _rawLabels = new int[n];
            _fringe = new byte[n];
            _fringeFace = new byte[n];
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
            return checked(17L * g.SampleCount + 64L * morphology.Width * morphology.Depth
                + 64L * g.PreviewWidth * g.PreviewDepth + 128L * MIB);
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

        private byte[] ReadGraph(out uint[] area, out int[] catchment)
        {
            var g = Morphology.Input.Grid;
            var n = checked((int)g.SampleCount);
            var direction = new byte[n];
            area = new uint[n];
            catchment = new int[n];
            var block = ResampledHeightfields.BLOCK_SIZE;
            byte[] localDirection = null;
            uint[] localArea = null;
            int[] localCatchment = null;
            for (var bz = 0; bz < g.BlocksZ; bz++)
            for (var bx = 0; bx < g.BlocksX; bx++)
            {
                Progress("Read accepted catchments and drainage", 0.12d * (bz * (double)g.BlocksX + bx)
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
                    localCatchment = new int[count];
                }
                Morphology.Input.After.ReadContourBlock(bx, bz, localDirection, localArea, localCatchment);
                for (var z = 0; z < bd; z++)
                {
                    var dest = (sz + z) * g.Width + sx;
                    Array.Copy(localDirection, z * bw, direction, dest, bw);
                    Array.Copy(localArea, z * bw, area, dest, bw);
                    Array.Copy(localCatchment, z * bw, catchment, dest, bw);
                }
            }
            return direction;
        }

        private uint ChannelThreshold()
        {
            var g = Morphology.Input.Grid;
            return (uint)Math.Ceiling(Math.Min(MIN_CHANNEL_AREA, Network.MinimumArea) * 1000000d
                / (g.Spacing * (double)g.Spacing / 4d));
        }

        private static bool Channel(byte d, uint area, uint threshold)
            => d <= DrainageFields.EDGE_OUTLET && area >= threshold;

        private static int Root(int[] parent, int id)
        {
            var root = id;
            while (parent[root - 1] != root) root = parent[root - 1];
            while (id != root)
            {
                var next = parent[id - 1];
                parent[id - 1] = root;
                id = next;
            }
            return root;
        }

        private static int GroupID(int raw, int[] parent)
            => raw == 0 ? 0 : parent[raw - 1] == 0 ? raw : parent[raw - 1];

        private static bool IsMicro(int raw, int[] parent)
            => raw > 0 && parent[raw - 1] != 0;

        private void JoinMicro(int i, int j, int[] catchment, int[] parent, int dir)
        {
            var a = catchment[i];
            var b = catchment[j];
            if (a == b || !IsMicro(a, parent) || !IsMicro(b, parent)) return;
            var ra = Root(parent, a);
            var rb = Root(parent, b);
            if (ra == rb) return;
            var ca = AnalysisCell(i);
            var cb = AnalysisCell(j);
            if (!Morphology.GetCell(ca).HasConnectedLand || !Morphology.GetCell(cb).HasConnectedLand
                || CrestEvidence(ca) || CrestEvidence(cb)) return;
            if (ca != cb && !Morphology.CanConnect(ca, cb, dir)) return;
            parent[Math.Max(ra, rb) - 1] = Math.Min(ra, rb);
        }

        private int[] BuildWatersheds(byte[] direction, uint[] area, int[] catchment)
        {
            var g = Morphology.Input.Grid;
            var n = direction.Length;
            var parent = new int[n];
            var drainage = Morphology.Input.After;
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Register original terminal catchments", 0.12d + 0.06d * i / n);
                var d = direction[i];
                if (d < DrainageFields.OCEAN_OUTLET || d > DrainageFields.EDGE_OUTLET) continue;
                if (catchment[i] != i + 1)
                    throw new InvalidDataException("Terminal catchment label does not match stored outlet.");
                RawCatchments++;
                NativeLandUnits += area[i];
                if (d == DrainageFields.OCEAN_OUTLET
                    && drainage.AreaSquareMetres(area[i]) < MicroArea * 1000000d)
                {
                    parent[i] = i + 1;
                    MicroCatchments++;
                    NativeFringeUnits += area[i];
                }
                else RetainedCatchments++;
            }
            if (NativeLandUnits != drainage.LandAreaUnits)
                throw new InvalidDataException("Terminal catchment areas do not account for all drainage land.");

            ulong registered = 0;
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Group adjacent coastal micro-catchments", 0.18d + 0.08d * i / n);
                if (direction[i] > DrainageFields.EDGE_OUTLET)
                {
                    if (catchment[i] != 0)
                        throw new InvalidDataException("Excluded vertex has a catchment.");
                    continue;
                }
                var raw = catchment[i];
                if (raw <= 0 || raw > n || direction[raw - 1] < DrainageFields.OCEAN_OUTLET
                    || direction[raw - 1] > DrainageFields.EDGE_OUTLET || catchment[raw - 1] != raw)
                    throw new InvalidDataException("Terrestrial vertex has no valid stored terminal.");
                registered += DrainageFields.LocalArea(i, g.Width, g.Depth);
                if (!IsMicro(raw, parent)) continue;
                if (i % g.Width + 1 < g.Width)
                    JoinMicro(i, i + 1, catchment, parent, 0);
                if (i / g.Width + 1 < g.Depth)
                    JoinMicro(i, i + g.Width, catchment, parent, 1);
            }
            if (registered != NativeLandUnits)
                throw new InvalidDataException("Native catchment assignment does not conserve land.");
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Finalize geographical fringe IDs", 0.26d + 0.02d * i / n);
                if (parent[i] == 0) continue;
                parent[i] = Root(parent, i + 1);
                if (parent[i] == i + 1) FringeGroups++;
            }
            return parent;
        }

        private int[] ResolveWallReferences(byte[] direction, uint[] area, uint threshold)
        {
            var g = Morphology.Input.Grid;
            var n = direction.Length;
            var reference = new int[n];
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Register wall reference sources", 0.28d + 0.03d * i / n);
                var d = direction[i];
                if (d > DrainageFields.EDGE_OUTLET) continue;
                reference[i] = Channel(d, area[i], threshold) || d >= 8 ? i + 1 : -1;
            }
            var work = 0;
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Resolve wall-relative drainage height", 0.31d + 0.10d * i / n);
                if (reference[i] != -1) continue;
                var j = i;
                while (reference[j] == -1)
                {
                    if ((work++ & 65535) == 0)
                        Progress("Resolve wall-relative drainage height", 0.31d + 0.10d * i / n);
                    reference[j] = -2;
                    j = DrainageFields.Receiver(j, direction[j], g.Width);
                    if ((uint)j >= (uint)n) throw new InvalidDataException("Receiver outside the grid.");
                }
                var resolved = reference[j];
                if (resolved <= 0) throw new InvalidDataException("Cyclic or non-land drainage path.");
                j = i;
                while (reference[j] == -2)
                {
                    if ((work++ & 65535) == 0)
                        Progress("Resolve wall-relative drainage height", 0.31d + 0.10d * i / n);
                    reference[j] = resolved;
                    j = DrainageFields.Receiver(j, direction[j], g.Width);
                }
            }
            return reference;
        }

        private void RegisterReferences(byte[] direction, uint[] area, int[] catchment,
            int[] parent, int[] reference, uint threshold, byte[] floorPixels)
        {
            var g = Morphology.Input.Grid;
            var best = new double[_labels.Length];
            Array.Fill(best, double.PositiveInfinity);
            for (var i = 0; i < direction.Length; i++)
            {
                if ((i & 65535) == 0) Progress("Register land references and channel lines", 0.41d + 0.11d * i / direction.Length);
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
                var raw = catchment[i];
                _rawLabels[cell] = raw;
                _labels[cell] = GroupID(raw, parent);
                _fringe[cell] = IsMicro(raw, parent) ? (byte)1 : (byte)0;
            }

            for (var i = 0; i < _labels.Length; i++)
            {
                if ((i & 65535) == 0) Progress("Account for every terrestrial cell", 0.52d + 0.02d * i / _labels.Length);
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
                if (Channel(direction[r], area[r], threshold)) ChannelReferenceUnits += b.LandUnits;
                else TerminalReferenceUnits += b.LandUnits;
            }
        }

        private bool CrestEvidence(int i)
        {
            var b = Morphology.GetCell(i);
            return b.Kind == TerrainMorphology.Landform.RidgeOrSummit
                && b.CrestScale != byte.MaxValue;
        }

        private byte NativeBoundaryKind(int a, int b, int[] parent, int ca, int cb)
        {
            if (a == 0 || b == 0 || a == b) return 0;
            var ma = IsMicro(a, parent);
            var mb = IsMicro(b, parent);
            if (ma && mb) return 0;
            // 1 ordinary analytical divide, 2 crest-supported, 4 fringe interface.
            if (CrestEvidence(ca) || CrestEvidence(cb)) return 2;
            return ma || mb ? (byte)4 : (byte)1;
        }

        private void PaintNativeFace(byte[] target, int i, int dir, byte flag)
        {
            var g = Morphology.Input.Grid;
            var x = 2 * (i % g.Width);
            var z = 2 * (i / g.Width);
            var maxX = 2 * (g.Width - 1);
            var maxZ = 2 * (g.Depth - 1);
            int x0, x1, z0, z1;
            if (dir == 0)
            {
                x0 = x1 = x + 1;
                z0 = Math.Max(0, z - 1);
                z1 = Math.Min(maxZ, z + 1);
            }
            else
            {
                z0 = z1 = z + 1;
                x0 = Math.Max(0, x - 1);
                x1 = Math.Min(maxX, x + 1);
            }
            PaintLine(target, g.PreviewWidth, g.PreviewDepth,
                DrainageFields.MapIndex(x0, maxX + 1, g.PreviewWidth),
                DrainageFields.MapIndex(z0, maxZ + 1, g.PreviewDepth),
                DrainageFields.MapIndex(x1, maxX + 1, g.PreviewWidth),
                DrainageFields.MapIndex(z1, maxZ + 1, g.PreviewDepth), flag);
        }

        private byte[] TraceNativeDivides(int[] catchment, int[] parent)
        {
            var g = Morphology.Input.Grid;
            var n = catchment.Length;
            var pixels = new byte[checked(g.PreviewWidth * g.PreviewDepth)];
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Trace existing watershed interfaces", 0.54d + 0.08d * i / n);
                var a = catchment[i];
                if (a == 0) continue;
                if (i % g.Width + 1 < g.Width) Face(i + 1, 0);
                if (i / g.Width + 1 < g.Depth) Face(i + g.Width, 1);

                void Face(int j, int dir)
                {
                    var b = catchment[j];
                    if (b == 0 || a == b) return;
                    if (IsMicro(a, parent) && IsMicro(b, parent))
                    {
                        SuppressedMicroFaces++;
                        return;
                    }
                    var flag = NativeBoundaryKind(a, b, parent, AnalysisCell(i), AnalysisCell(j));
                    if (flag == 0) return;
                    NativeDivideFaces++;
                    if (flag == 2) NativeCrestFaces++;
                    if (IsMicro(a, parent) || IsMicro(b, parent)) NativeFringeFaces++;
                    PaintNativeFace(pixels, i, dir, flag);
                }
            }
            return pixels;
        }

        private void TraceDivides()
        {
            var n = _labels.Length;
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Register coarse divide inspection evidence", 0.62d + 0.03d * i / n);
                if (_labels[i] == 0) continue;
                for (var dir = 0; dir < 2; dir++)
                {
                    var j = Neighbour(i, dir);
                    if (j < 0 || _labels[j] == 0 || _labels[i] == _labels[j]
                        || (_fringe[i] != 0 && _fringe[j] != 0)
                        || !Morphology.CanConnect(i, j, dir)) continue;
                    SetFace(_divide, i, j, dir);
                    DivideFaces++;
                    if (_fringe[i] != 0 || _fringe[j] != 0) SetFace(_fringeFace, i, j, dir);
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
            var upper = Math.Max(relief, Math.Clamp(0.75d * sigma, 12d, 64d));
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
                if ((i & 65535) == 0) Progress("Register bottom references", 0.65d + 0.03d * i / n);
                var b = Morphology.GetCell(i);
                if (!b.HasConnectedLand || !float.IsFinite(b.MeanHeight)) continue;
                var channel = _floor[i] != 0 && !CrestEvidence(i);
                var r = ReferenceAt(i);
                var terminal = r >= 0 && AnalysisCell(r) == i && _fringe[i] == 0 && SupportsBottom(i);
                if (!channel && !terminal) continue;
                _low[i] = 1;
                queue[tail++] = i;
            }
            for (var head = 0; head < tail; head++)
            {
                if ((head & 65535) == 0) Progress("Trace connected near-bottom support", 0.68d + 0.05d * head / n);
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

        private byte WallEvidence(int low, int high, int dir)
        {
            if (!Morphology.CanConnect(low, high, dir)) return 0;
            var a = Morphology.GetCell(low);
            var b = Morphology.GetCell(high);
            if (!float.IsFinite(a.MeanHeight) || !float.IsFinite(b.MeanHeight)
                || !float.IsFinite(a.SlopeDegrees) || !float.IsFinite(b.SlopeDegrees)) return 0;
            var d1 = Distance(a, b);
            var dh1 = (double)b.MeanHeight - a.MeanHeight;
            if (d1 <= 0d || dh1 <= 0d || dh1 < WEAK_ENTRY * d1) return 0;
            // Detect a local change in slope, not a global absolute steepness class.
            var contrast = b.SlopeDegrees - Math.Min(a.SlopeDegrees, (float)SUPPORT_SLOPE);
            if (b.SlopeDegrees < 4f || contrast < 2f) return 0;
            var relief = Math.Clamp(0.5d * Morphology.Applied.MinimumRelief, 3d, 12d);
            var strong = dh1 >= STRONG_ENTRY * d1 && b.SlopeDegrees >= 6f && contrast >= 3f;
            for (var turn = -1; turn <= 1; turn++)
            {
                var nextDir = (dir + turn + 4) & 3;
                var k = Neighbour(high, nextDir);
                if (k < 0 || _low[k] != 0 || !Morphology.CanConnect(high, k, nextDir)) continue;
                var c = Morphology.GetCell(k);
                if (!float.IsFinite(c.MeanHeight)) continue;
                var d2 = Distance(b, c);
                var dh2 = (double)c.MeanHeight - b.MeanHeight;
                if (d2 <= 0d || dh2 <= 0d || d1 + d2 < 48d) continue;
                if (strong && dh1 + dh2 >= relief
                    && dh1 + dh2 >= STRONG_ENTRY * (d1 + d2)) return 2;
            }
            return 1;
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

        private int EdgeID(int i, int dir)
        {
            if (dir < 2) return 2 * i + dir;
            return 2 * Neighbour(i, dir) + (dir - 2);
        }

        private void EdgeCorners(int edge, out int x0, out int z0, out int x1, out int z1)
        {
            var i = edge / 2;
            var x = i % Morphology.Width;
            var z = i / Morphology.Width;
            if ((edge & 1) == 0)
            {
                x0 = x1 = x + 1; z0 = z; z1 = z + 1;
            }
            else
            {
                x0 = x; x1 = x + 1; z0 = z1 = z + 1;
            }
        }

        private int IncidentEdge(int x, int z, int dir)
        {
            if ((uint)x >= (uint)Morphology.Width || (uint)z >= (uint)Morphology.Depth)
                return -1;
            var i = z * Morphology.Width + x;
            return Neighbour(i, dir) < 0 ? -1 : 2 * i + dir;
        }

        private void ExtendWallAtCorner(int vx, int vz, byte[] candidates, int[] queue, ref int tail)
        {
            Span<int> edges = stackalloc int[4]
            {
                IncidentEdge(vx - 1, vz - 1, 0),
                IncidentEdge(vx - 1, vz, 0),
                IncidentEdge(vx - 1, vz - 1, 1),
                IncidentEdge(vx, vz - 1, 1)
            };
            var degree = 0;
            foreach (var edge in edges)
                if (edge >= 0 && (candidates[edge / 2] & (1 << (edge & 1))) != 0)
                    degree++;
            if (degree > 2) return;
            foreach (var edge in edges)
            {
                if (edge < 0) continue;
                var i = edge / 2;
                var dir = edge & 1;
                var bit = 1 << dir;
                if ((candidates[i] & bit) == 0 || (_wall[i] & bit) != 0) continue;
                SetFace(_wall, i, Neighbour(i, dir), dir);
                queue[tail++] = edge;
                AcceptedWeakWallFaces++;
            }
        }

        private void TraceWalls()
        {
            var n = _labels.Length;
            var candidates = new byte[n];
            var queue = new int[checked(2 * n)];
            var tail = 0;
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Detect candidate valley slope breaks", 0.73d + 0.06d * i / n);
                if (_low[i] == 0) continue;
                for (var dir = 0; dir < 4; dir++)
                {
                    var j = Neighbour(i, dir);
                    if (j < 0 || _low[j] != 0) continue;
                    var evidence = WallEvidence(i, j, dir);
                    if (evidence == 0) continue;
                    var edge = EdgeID(i, dir);
                    var cell = edge / 2;
                    var positive = edge & 1;
                    candidates[cell] |= (byte)(1 << positive);
                    if (evidence == 1)
                    {
                        WeakWallFaces++;
                        continue;
                    }
                    StrongWallFaces++;
                    SetFace(_wall, i, j, dir);
                    queue[tail++] = edge;
                }
            }
            for (var head = 0; head < tail; head++)
            {
                if ((head & 65535) == 0)
                    Progress("Trace supported connected valley wall lines", 0.79d + 0.04d * head / Math.Max(1, 2d * n));
                EdgeCorners(queue[head], out var x0, out var z0, out var x1, out var z1);
                ExtendWallAtCorner(x0, z0, candidates, queue, ref tail);
                ExtendWallAtCorner(x1, z1, candidates, queue, ref tail);
            }
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Measure wall and divide separation", 0.83d + 0.04d * i / n);
                for (var dir = 0; dir < 2; dir++)
                {
                    var bit = 1 << dir;
                    if ((_wall[i] & bit) == 0) continue;
                    WallFaces++;
                    if ((_divide[i] & bit) != 0) CoincidentFaces++;
                    var j = Neighbour(i, dir);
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

        private static Color32 WatershedColour(int id, bool fringe)
        {
            var h = unchecked((uint)id * 2654435761u);
            h ^= h >> 16;
            if (fringe)
                return new Color32((byte)(92 + (h & 31)),
                    (byte)(120 + ((h >> 8) & 31)), (byte)(134 + ((h >> 16) & 31)), 255);
            return new Color32((byte)(80 + (h & 127)),
                (byte)(80 + ((h >> 8) & 127)), (byte)(80 + ((h >> 16) & 127)), 255);
        }

        private Color32[][] MakePreviews(byte[] floorPixels, byte[] divides, int[] catchment, int[] parent)
        {
            var g = Morphology.Input.Grid;
            var pw = g.PreviewWidth;
            var pd = g.PreviewDepth;
            var count = checked(pw * pd);
            var walls = new byte[count];
            for (var i = 0; i < _labels.Length; i++)
            {
                if ((i & 65535) == 0) Progress("Register valley wall contours", 0.90d + 0.03d * i / _labels.Length);
                for (var dir = 0; dir < 2; dir++)
                    if ((_wall[i] & (1 << dir)) != 0) PaintFace(walls, i, dir, 1);
            }
            var result = new Color32[VIEW_COUNT][];
            for (var view = 0; view < VIEW_COUNT; view++) result[view] = new Color32[count];
            for (var p = 0; p < count; p++)
            {
                if ((p & 65535) == 0) Progress("Compose contour and region review", 0.93d + 0.06d * p / count);
                if (!Morphology.IsPreviewLand(p)) continue;
                var native = DrainageFields.MapIndex(p / pw, pd, g.Depth) * g.Width
                    + DrainageFields.MapIndex(p % pw, pw, g.Width);
                var raw = catchment[native];
                if (raw != 0) result[4][p] = WatershedColour(GroupID(raw, parent), IsMicro(raw, parent));
                var divide = divides[p] != 0;
                var wall = walls[p] != 0;
                var floor = floorPixels[p] != 0;
                if (divide)
                    result[1][p] = (divides[p] & 2) != 0 ? RIDGE
                        : (divides[p] & 1) != 0 ? DIVIDE : FRINGE;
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
            ValleyNetwork network, double microArea, out Color32[][] pixels)
        {
            var admission = AdmissionError(morphology, coast, network);
            if (admission != null) throw new InvalidOperationException(admission);
            if (!double.IsFinite(microArea) || microArea < 0d || microArea > 2d)
                throw new ArgumentOutOfRangeException(nameof(microArea));
            var watch = Stopwatch.StartNew();
            var t = new TerrainContours(morphology, coast, network, microArea);
            var g = morphology.Input.Grid;
            var floorPixels = new byte[checked(g.PreviewWidth * g.PreviewDepth)];
            var direction = t.ReadGraph(out var area, out var catchment);
            var parent = t.BuildWatersheds(direction, area, catchment);
            var threshold = t.ChannelThreshold();
            var reference = t.ResolveWallReferences(direction, area, threshold);
            t.RegisterReferences(direction, area, catchment, parent, reference, threshold, floorPixels);
            var divides = t.TraceNativeDivides(catchment, parent);
            t.TraceDivides();
            t.BuildBottomSupport();
            t.TraceWalls();
            t.RegisterFloorEdges(direction, area, threshold, floorPixels);
            pixels = t.MakePreviews(floorPixels, divides, catchment, parent);
            t.Seconds = watch.Elapsed.TotalSeconds;
            return t;
        }
    }
}
