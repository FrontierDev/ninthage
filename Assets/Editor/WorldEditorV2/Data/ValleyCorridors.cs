using System;
using System.Diagnostics;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    internal sealed class ValleyCorridors
    {
        internal const int CELL_SIZE = 32, MAX_CELLS = 12000000, DEFAULT_FLOOR = 128, DEFAULT_TRANSITION = 96;
        private static readonly int[] DX = { 1, 1, 0, -1, -1, -1, 0, 1 };
        private static readonly int[] DZ = { 0, 1, 1, 1, 0, -1, -1, -1 };
        private static readonly double FLOOR_GRADE = Math.Tan(15d * Math.PI / 180d), TRANSITION_GRADE = Math.Tan(35d * Math.PI / 180d);
        internal enum Region : byte { ExcludedWaterOrMixed, RetainedRelief, AxisOnly, Floor, Transition }
        internal readonly struct Settings : IEquatable<Settings>
        {
            internal readonly int FloorHalfWidth, TransitionWidth;
            internal Settings(int floorHalfWidth, int transitionWidth) { FloorHalfWidth = floorHalfWidth; TransitionWidth = transitionWidth; }
            public bool Equals(Settings other) => FloorHalfWidth == other.FloorHalfWidth && TransitionWidth == other.TransitionWidth;
            public override bool Equals(object obj) => obj is Settings other && Equals(other);
            public override int GetHashCode() => HashCode.Combine(FloorHalfWidth, TransitionWidth);
        }
        internal readonly struct Cell
        {
            internal readonly Region Kind;
            internal readonly int SegmentID, SourceOffset;
            internal readonly float Height, Grade;
            internal Cell(Region kind, int segmentID, int sourceOffset, float height, float grade)
            { Kind = kind; SegmentID = segmentID; SourceOffset = sourceOffset; Height = height; Grade = grade; }
        }
        private readonly byte[] _region;
        private readonly float[] _height, _grade;
        private readonly int[] _owner, _seedSegment, _seedOffset;
        internal ValleyNetwork Network { get; }
        internal Settings Applied { get; }
        internal int Width { get; }
        internal int Depth { get; }
        internal int FloorCells { get; private set; }
        internal int TransitionCells { get; private set; }
        internal int AxisOnlyCells { get; private set; }
        internal int RetainedCells { get; private set; }
        internal int ExcludedCells { get; private set; }
        internal int SeedCells { get; private set; }
        internal int ExcludedAxisSamples { get; private set; }
        internal double Seconds { get; private set; }
        internal long ResultBytes => 21L * _region.Length;
        private ValleyCorridors(ValleyNetwork network, Settings settings, int w, int d)
        {
            Network = network; Applied = settings; Width = w; Depth = d;
            var n = checked(w * d); _region = new byte[n]; _height = new float[n]; _grade = new float[n];
            _owner = new int[n]; _seedSegment = new int[n]; _seedOffset = new int[n];
        }
        internal Cell GetCell(int index)
        {
            if ((uint)index >= (uint)_region.Length) throw new ArgumentOutOfRangeException(nameof(index));
            var seed = _owner[index] - 1;
            return new Cell((Region)_region[index], seed < 0 ? 0 : _seedSegment[seed], seed < 0 ? -1 : _seedOffset[seed], _height[index], _grade[index]);
        }
        internal int CellAt(double worldX, double worldZ)
        {
            var g = Network.Input.Grid; var x = worldX - g.MinX; var z = worldZ - g.MinZ;
            if (!double.IsFinite(x) || !double.IsFinite(z) || x < 0d || z < 0d || x > Width * (double)CELL_SIZE || z > Depth * (double)CELL_SIZE) return -1;
            return Math.Min(Depth - 1, (int)(z / CELL_SIZE)) * Width + Math.Min(Width - 1, (int)(x / CELL_SIZE));
        }
        internal double CellAreaKm2(int count) => count * (CELL_SIZE * (double)CELL_SIZE / 1000000d);
        internal static long EstimatedWorkingBytes(ResampledHeightfields grid)
        {
            var k = CELL_SIZE / grid.Spacing; var n = (long)((grid.Width - 1) / k) * ((grid.Depth - 1) / k);
            return checked(40L * n + 16L * grid.PreviewWidth * grid.PreviewDepth + 128L * 1024L * 1024L);
        }
        internal static string AdmissionError(ResampledHeightfields grid)
        {
            if (grid == null || grid.Width < 2 || grid.Depth < 2 || grid.Spacing <= 0 || CELL_SIZE % grid.Spacing != 0) return "A valid 32 m compatible conditioned grid is required.";
            var k = CELL_SIZE / grid.Spacing;
            if ((grid.Width - 1) % k != 0 || (grid.Depth - 1) % k != 0) return "Conditioned grid dimensions do not align to 32 m.";
            var n = (long)((grid.Width - 1) / k) * ((grid.Depth - 1) / k);
            if (n < 1 || n > MAX_CELLS) return "Corridor analysis exceeds the 12 million cell limit.";
            var bytes = EstimatedWorkingBytes(grid); var memory = (long)SystemInfo.systemMemorySize * 1024L * 1024L;
            if (bytes > 4096L * 1024L * 1024L || memory > 0 && bytes > memory / 2) return "Corridor working-set estimate exceeds the memory limit.";
            return null;
        }
        private static void Progress(string message, double fraction)
        {
            if (EditorUtility.DisplayCancelableProgressBar("Valley corridors", message, Mathf.Clamp01((float)fraction)))
                throw new OperationCanceledException("Valley corridor analysis canceled.");
        }
        private bool Root(int i, bool transition) => transition ? _region[i] == (byte)Region.Floor || _region[i] == (byte)Region.AxisOnly : _seedSegment[i] != 0;
        private bool Admitted(int i, int seed, int multiplier, bool transition)
        {
            if (_region[i] == (byte)Region.ExcludedWaterOrMixed) return false;
            if (Root(i, transition) && _owner[i] == seed + 1) return true;
            return _grade[i] <= (transition ? TRANSITION_GRADE : FLOOR_GRADE)
                && Math.Abs((double)_height[i] - _height[seed]) <= (transition ? 60d : 20d) * multiplier;
        }
        private sealed class Heap
        {
            private readonly ValleyCorridors _result;
            private readonly int[] _heap, _position, _distance;
            internal int Count { get; private set; }
            internal Heap(ValleyCorridors result, int[] distance)
            { _result = result; _distance = distance; _heap = new int[distance.Length]; _position = new int[distance.Length]; Array.Fill(_position, -1); }
            internal void Reset() { Count = 0; Array.Fill(_position, -1); Array.Fill(_distance, int.MaxValue); }
            internal bool Settled(int i) => _position[i] == -2;
            private int Rank(int seed) => (int)_result.Network.GetSegment(_result._seedSegment[seed]).Kind;
            internal bool Better(int distance, int seed, int target)
            {
                if (distance != _distance[target]) return distance < _distance[target];
                var old = _result._owner[target] - 1;
                return old < 0 || Rank(seed) > Rank(old) || Rank(seed) == Rank(old) && seed < old;
            }
            private bool Less(int a, int b)
            {
                if (_distance[a] != _distance[b]) return _distance[a] < _distance[b];
                var sa = _result._owner[a] - 1; var sb = _result._owner[b] - 1;
                var ra = Rank(sa); var rb = Rank(sb);
                return ra != rb ? ra > rb : sa != sb ? sa < sb : a < b;
            }
            private void Swap(int a, int b) { var t = _heap[a]; _heap[a] = _heap[b]; _heap[b] = t; _position[_heap[a]] = a; _position[_heap[b]] = b; }
            internal void InsertOrDecrease(int item)
            {
                var p = _position[item]; if (p < 0) { p = Count++; _heap[p] = item; _position[item] = p; }
                while (p > 0) { var parent = (p - 1) / 2; if (!Less(_heap[p], _heap[parent])) break; Swap(p, parent); p = parent; }
            }
            internal int Pop()
            {
                var item = _heap[0]; _position[item] = -2; Count--;
                if (Count > 0)
                {
                    _heap[0] = _heap[Count]; _position[_heap[0]] = 0; var p = 0;
                    while (true) { var l = p * 2 + 1; if (l >= Count) break; var r = l + 1; var c = r < Count && Less(_heap[r], _heap[l]) ? r : l; if (!Less(_heap[c], _heap[p])) break; Swap(c, p); p = c; }
                }
                return item;
            }
        }
        private void Grow(bool transition, Heap heap, int[] distance)
        {
            heap.Reset(); var n = _region.Length;
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress(transition ? "Prepare transitions" : "Prepare floors", (transition ? 0.65d : 0.40d));
                if (!Root(i, transition)) { _owner[i] = 0; continue; }
                distance[i] = 0; heap.InsertOrDecrease(i);
            }
            var settled = 0;
            while (heap.Count > 0)
            {
                if ((settled++ & 65535) == 0) Progress(transition ? "Grow transitions" : "Grow floors", (transition ? 0.65d : 0.40d) + (transition ? 0.23d : 0.25d) * settled / n);
                var i = heap.Pop(); var seed = _owner[i] - 1;
                var multiplier = 1 << ((int)Network.GetSegment(_seedSegment[seed]).Kind - 1);
                if (!Root(i, transition)) _region[i] = (byte)(transition ? Region.Transition : Region.Floor);
                var x = i % Width; var z = i / Width;
                for (var k = 0; k < 8; k++)
                {
                    var nx = x + DX[k]; var nz = z + DZ[k];
                    if ((uint)nx >= (uint)Width || (uint)nz >= (uint)Depth) continue;
                    var j = nz * Width + nx;
                    if (Root(j, transition) || heap.Settled(j) || !Admitted(j, seed, multiplier, transition)) continue;
                    if ((k & 1) != 0 && (!Admitted(z * Width + nx, seed, multiplier, transition) || !Admitted(nz * Width + x, seed, multiplier, transition))) continue;
                    var next = distance[i] + ((k & 1) == 0 ? 32000 : 45255);
                    var cap = (transition ? Applied.TransitionWidth : Applied.FloorHalfWidth) * multiplier * 1000;
                    if (next > cap || !heap.Better(next, seed, j)) continue;
                    _owner[j] = seed + 1; distance[j] = next; heap.InsertOrDecrease(j);
                }
            }
        }
        internal static ValleyCorridors Build(ValleyNetwork network, Settings settings, out Color32[][] pixels)
        {
            if (settings.FloorHalfWidth < 64 || settings.FloorHalfWidth > 512 || settings.TransitionWidth < 32 || settings.TransitionWidth > 256)
                throw new ArgumentOutOfRangeException(nameof(settings));
            var g = network.Input.Grid; var error = AdmissionError(g);
            if (error != null) throw new InvalidOperationException(error);
            var watch = Stopwatch.StartNew(); var k = CELL_SIZE / g.Spacing;
            var result = new ValleyCorridors(network, settings, (g.Width - 1) / k, (g.Depth - 1) / k);
            var w = result.Width; var d = result.Depth; var n = w * d;
            float[] heights = null; byte[] types = null;
            var tilesX = (w + 31) / 32; var tilesZ = (d + 31) / 32;
            for (var tz = 0; tz < tilesZ; tz++) for (var tx = 0; tx < tilesX; tx++)
            {
                Progress("Read conditioned terrain", 0.28d * ((long)tz * tilesX + tx) / ((long)tilesX * tilesZ));
                var x = tx * 32; var z = tz * 32; var tw = Math.Min(32, w - x); var td = Math.Min(32, d - z);
                var rw = tw * k + 1; var rd = td * k + 1; var count = rw * rd;
                if (heights == null || heights.Length != count) { heights = new float[count]; types = new byte[count]; }
                g.ReadRegion(x * k, z * k, rw, rd, heights, types);
                for (var row = 0; row < td; row++) for (var col = 0; col < tw; col++)
                {
                    var min = float.PositiveInfinity; var max = float.NegativeInfinity; var land = true;
                    for (var j = 0; j <= k; j++) for (var i = 0; i <= k; i++)
                    {
                        var at = (row * k + j) * rw + col * k + i; var h = heights[at];
                        if (!float.IsFinite(h)) throw new InvalidDataException("Nonfinite conditioned terrain height.");
                        min = Math.Min(min, h); max = Math.Max(max, h);
                        if (types[at] != CoastlineConditionedFields.LAND) land = false;
                    }
                    var p = (z + row) * w + x + col;
                    result._height[p] = heights[(row * k + k / 2) * rw + col * k + k / 2];
                    result._grade[p] = (float)(((double)max - min) / CELL_SIZE);
                    result._region[p] = (byte)(land ? Region.RetainedRelief : Region.ExcludedWaterOrMixed);
                }
            }
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Compute terrain grade", 0.28d + 0.06d * i / n);
                if (result._region[i] == (byte)Region.ExcludedWaterOrMixed) continue;
                var x = i % w; var z = i / w;
                for (var j = 0; j < 4; j++)
                {
                    var nx = x + DX[j * 2]; var nz = z + DZ[j * 2];
                    if ((uint)nx >= (uint)w || (uint)nz >= (uint)d) continue;
                    var other = nz * w + nx;
                    if (result._region[other] == (byte)Region.ExcludedWaterOrMixed) continue;
                    result._grade[i] = Math.Max(result._grade[i], (float)(Math.Abs((double)result._height[i] - result._height[other]) / CELL_SIZE));
                }
            }
            long visited = 0;
            for (var id = 1; id <= network.SegmentCount; id++)
            {
                var segment = network.GetSegment(id);
                for (var offset = 0; offset < segment.Count; offset++)
                {
                    if ((visited++ & 65535) == 0) Progress("Project valley axes", 0.34d + 0.06d * visited / Math.Max(1, network.SelectedSamples));
                    var index = network.GetSampleIndex(id, offset); var x = Math.Min(w - 1, index % g.Width / k); var z = Math.Min(d - 1, index / g.Width / k); var p = z * w + x;
                    if (result._region[p] == (byte)Region.ExcludedWaterOrMixed) { result.ExcludedAxisSamples++; continue; }
                    var old = result._seedSegment[p];
                    if (old != 0 && ((int)segment.Kind < (int)network.GetSegment(old).Kind
                        || segment.Kind == network.GetSegment(old).Kind && (id > old || id == old && offset >= result._seedOffset[p]))) continue;
                    result._seedSegment[p] = id; result._seedOffset[p] = offset;
                }
            }
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Prepare valley seeds", 0.39d + 0.01d * i / n);
                if (result._seedSegment[i] == 0) continue;
                result.SeedCells++; result._owner[i] = i + 1;
                result._region[i] = (byte)(result._grade[i] <= FLOOR_GRADE ? Region.Floor : Region.AxisOnly);
            }
            var distance = new int[n]; var heap = new Heap(result, distance);
            result.Grow(false, heap, distance); result.Grow(true, heap, distance);
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Count corridor cells", 0.88d + 0.05d * i / n);
                var r = (Region)result._region[i];
                switch (r) { case Region.ExcludedWaterOrMixed: result.ExcludedCells++; break; case Region.RetainedRelief: result.RetainedCells++; break;
                    case Region.AxisOnly: result.AxisOnlyCells++; break; case Region.Floor: result.FloorCells++; break; case Region.Transition: result.TransitionCells++; break; }
                if ((result._owner[i] != 0) != (r == Region.AxisOnly || r == Region.Floor || r == Region.Transition))
                    throw new InvalidDataException("Invalid corridor ownership.");
            }
            var pw = g.PreviewWidth; var pd = g.PreviewDepth;
            pixels = new[] { new Color32[pw * pd], new Color32[pw * pd], new Color32[pw * pd] };
            for (var z = 0; z < pd; z++)
            {
                if ((z & 31) == 0) Progress("Build corridor previews", 0.93d + 0.05d * z / pd);
                for (var x = 0; x < pw; x++)
                {
                    var p = z * pw + x; var index = result.CellAt(g.MinX + x * (double)g.Definition.Width / (pw - 1), g.MinZ + z * (double)g.Definition.Depth / (pd - 1));
                    var r = (Region)result._region[index]; var color = r == Region.Floor ? new Color32(99, 188, 115, 180)
                        : r == Region.Transition ? new Color32(229, 165, 73, 170) : r == Region.AxisOnly ? new Color32(177, 125, 216, 220) : new Color32(0, 0, 0, 0);
                    pixels[0][p] = color; if (r == Region.Floor || r == Region.AxisOnly) pixels[1][p] = color;
                    if (r == Region.Transition || r == Region.AxisOnly) pixels[2][p] = color;
                }
            }
            result.Seconds = watch.Elapsed.TotalSeconds; return result;
        }
    }
}
