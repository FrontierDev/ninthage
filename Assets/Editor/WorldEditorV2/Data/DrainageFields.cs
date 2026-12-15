using System;
using System.Diagnostics;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>Immutable analytical drainage fields for an applied canonical grid.</summary>
    internal sealed class DrainageFields
    {
        internal const long MAX_SAMPLES = 128000000L;
        internal const int VIEW_COUNT = 5;
        internal const byte OCEAN_OUTLET = 8, LAKE_OUTLET = 9, EDGE_OUTLET = 10;
        internal const byte OCEAN = 252, LAKE = 253;
        private const byte UNSEEN = 255;
        private const int BLOCK = ResampledHeightfields.BLOCK_SIZE;
        private const int BYTES_PER_SAMPLE = 21, DEPRESSION_BYTES = 28;
        private const long MIB = 1024L * 1024L;
        private static readonly int[] DX = { 1, 1, 0, -1, -1, -1, 0, 1 };
        private static readonly int[] DZ = { 0, 1, 1, 1, 0, -1, -1, -1 };
        private static readonly string[] DIRECTIONS = { "E", "NE", "N", "NW", "W", "SW", "S", "SE",
            "Ocean shoreline", "Inland-water shoreline", "World edge" };
        private readonly string _directory;

        internal ResampledHeightfields Input { get; }
        internal int OceanOutlets { get; }
        internal int LakeOutlets { get; }
        internal int EdgeOutlets { get; }
        internal int DepressionCount { get; }
        internal int RaisedSamples { get; }
        internal int FlatSamples { get; }
        internal int RaisedFlatSamples { get; }
        internal int ChangedFlatSamples { get; }
        internal int NoHigherFlatSamples { get; }
        internal int MaxFlatDistance { get; }
        internal double DirectionSeconds { get; }
        internal double TopologySeconds { get; }
        internal ulong LandAreaUnits { get; }
        internal ulong OceanAreaUnits { get; }
        internal ulong LakeAreaUnits { get; }
        internal ulong EdgeAreaUnits { get; }
        internal uint MaxAreaUnits { get; }
        internal float MaxDepth { get; }
        internal double FillVolume { get; }
        internal double BuildSeconds { get; }
        internal long PayloadBytes => Input.SampleCount * BYTES_PER_SAMPLE + (long)DepressionCount * DEPRESSION_BYTES;
        internal double AreaSquareMetres(ulong units) => units * (Input.Spacing * (double)Input.Spacing / 4d);

        private sealed class Metrics
        {
            internal int OceanOutlets, LakeOutlets, EdgeOutlets, Depressions, Raised;
            internal int FlatSamples, RaisedFlatSamples, ChangedFlatSamples, NoHigherFlatSamples, MaxFlatDistance;
            internal double DirectionSeconds, TopologySeconds;
            internal ulong LandArea, OceanArea, LakeArea, EdgeArea;
            internal uint MaxArea;
            internal float MaxDepth;
            internal double Volume, Seconds;
        }

        internal readonly struct Sample
        {
            internal readonly float Filled, Depth;
            internal readonly byte Direction;
            internal readonly uint AreaUnits;
            internal readonly int Catchment, Depression;
            internal Sample(float filled, float depth, byte direction, uint area, int catchment, int depression)
            {
                Filled = filled;
                Depth = depth;
                Direction = direction;
                AreaUnits = area;
                Catchment = catchment;
                Depression = depression;
            }
        }

        internal readonly struct DepressionRecord
        {
            internal readonly int Root, Spill, Receiver, Samples;
            internal readonly float Level, MaxDepth;
            internal readonly uint AreaUnits;
            internal DepressionRecord(int root, int spill, int receiver, float level, float maxDepth,
                int samples, uint areaUnits)
            {
                Root = root;
                Spill = spill;
                Receiver = receiver;
                Level = level;
                MaxDepth = maxDepth;
                Samples = samples;
                AreaUnits = areaUnits;
            }
        }

        private DrainageFields(ResampledHeightfields input, string directory, Metrics m)
        {
            Input = input;
            _directory = directory;
            OceanOutlets = m.OceanOutlets;
            LakeOutlets = m.LakeOutlets;
            EdgeOutlets = m.EdgeOutlets;
            DepressionCount = m.Depressions;
            RaisedSamples = m.Raised;
            FlatSamples = m.FlatSamples;
            RaisedFlatSamples = m.RaisedFlatSamples;
            ChangedFlatSamples = m.ChangedFlatSamples;
            NoHigherFlatSamples = m.NoHigherFlatSamples;
            MaxFlatDistance = m.MaxFlatDistance;
            DirectionSeconds = m.DirectionSeconds;
            TopologySeconds = m.TopologySeconds;
            LandAreaUnits = m.LandArea;
            OceanAreaUnits = m.OceanArea;
            LakeAreaUnits = m.LakeArea;
            EdgeAreaUnits = m.EdgeArea;
            MaxAreaUnits = m.MaxArea;
            MaxDepth = m.MaxDepth;
            FillVolume = m.Volume;
            BuildSeconds = m.Seconds;
        }

        internal static long EstimatedWorkingBytes(ResampledHeightfields input)
            => checked(21L * input.SampleCount + 8L * input.LandSamples
                + 28L * input.PreviewWidth * input.PreviewDepth + 128L * MIB);

        internal static string AdmissionError(ResampledHeightfields input)
        {
            if (input == null) return "Apply resampling first.";
            if (input.SampleCount > MAX_SAMPLES)
                return "Global drainage admits at most 128 million samples. Choose a coarser grid; no automatic decimation.";
            if (input.Width < 2 || input.Depth < 2 || input.LandSamples < 0 || input.LandSamples > input.SampleCount)
                return "Invalid resampled dimensions or land count.";
            var estimate = EstimatedWorkingBytes(input);
            if (estimate > 4096L * MIB) return "Drainage working-set estimate exceeds 4 GiB.";
            var physical = (long)SystemInfo.systemMemorySize * MIB;
            return physical > 0 && estimate > physical / 2L
                ? "Drainage working-set estimate exceeds half the reported physical RAM." : null;
        }

        private static void Progress(string message, double fraction)
        {
            if (EditorUtility.DisplayCancelableProgressBar("Global drainage analysis", message,
                Mathf.Clamp01((float)fraction)))
                throw new OperationCanceledException("Drainage analysis canceled.");
        }

        internal static bool IsLand(byte d) => d <= EDGE_OUTLET || d == UNSEEN;
        internal static string DirectionName(byte d) => d <= EDGE_OUTLET ? DIRECTIONS[d]
            : d == OCEAN ? "Ocean (excluded)" : d == LAKE ? "Inland water (excluded)" : "Invalid";

        private static int Neighbour(int x, int z, int k, int w, int d, byte[] direction)
        {
            var nx = x + DX[k];
            var nz = z + DZ[k];
            if ((uint)nx >= (uint)w || (uint)nz >= (uint)d) return -1;
            if ((k & 1) != 0 && (!IsLand(direction[z * w + nx]) || !IsLand(direction[nz * w + x])))
                return -1;
            return nz * w + nx;
        }

        internal static int Receiver(int i, byte d, int w) => d < 8 ? i + DZ[d] * w + DX[d] : -1;

        internal static uint LocalArea(int i, int w, int d)
        {
            var x = i % w;
            var z = i / w;
            return (uint)((x == 0 || x == w - 1 ? 1 : 2) * (z == 0 || z == d - 1 ? 1 : 2));
        }

        private sealed class Heap
        {
            private readonly float[] _filled;
            internal readonly int[] Items;
            private int _count;
            internal int Count => _count;

            internal Heap(float[] filled, int capacity)
            {
                _filled = filled;
                Items = new int[capacity];
            }

            private bool Less(int a, int b) => _filled[a] < _filled[b] || _filled[a] == _filled[b] && a < b;

            internal void Push(int item)
            {
                var i = _count++;
                while (i > 0)
                {
                    var p = (i - 1) / 2;
                    if (!Less(item, Items[p])) break;
                    Items[i] = Items[p];
                    i = p;
                }
                Items[i] = item;
            }

            internal int Pop()
            {
                var result = Items[0];
                var item = Items[--_count];
                var i = 0;
                while (i < _count / 2)
                {
                    var child = 2 * i + 1;
                    if (child + 1 < _count && Less(Items[child + 1], Items[child])) child++;
                    if (!Less(Items[child], item)) break;
                    Items[i] = Items[child];
                    i = child;
                }
                if (_count != 0) Items[i] = item;
                return result;
            }
        }

        private static string BlockPath(string directory, int bx, int bz) => Path.Combine(directory, $"h_{bx}_{bz}.bin");
        private static string DepressionPath(string directory) => Path.Combine(directory, "depressions.bin");
        private static string OverviewPath(string directory) => Path.Combine(directory, "overview.bin");

        private static void LoadInput(ResampledHeightfields input, float[] filled, float[] original, byte[] direction)
        {
            var w = input.Width;
            var d = input.Depth;
            long land = 0, ocean = 0, lake = 0;
            float[] heights = null;
            byte[] types = null;
            var blocks = (long)input.BlocksX * input.BlocksZ;
            for (var bz = 0; bz < input.BlocksZ; bz++)
                for (var bx = 0; bx < input.BlocksX; bx++)
                {
                    Progress($"Read base block {bx + 1}, {bz + 1}", 0.12d * ((long)bz * input.BlocksX + bx) / blocks);
                    var x = bx * BLOCK;
                    var z = bz * BLOCK;
                    var bw = Math.Min(BLOCK, w - x);
                    var bd = Math.Min(BLOCK, d - z);
                    var count = checked(bw * bd);
                    if (heights == null || heights.Length != count)
                    {
                        heights = new float[count];
                        types = new byte[count];
                    }
                    input.ReadRegion(x, z, bw, bd, heights, types);
                    for (var row = 0; row < bd; row++)
                    {
                        var src = row * bw;
                        var dst = (z + row) * w + x;
                        Array.Copy(heights, src, filled, dst, bw);
                        Array.Copy(heights, src, original, dst, bw);
                        for (var k = 0; k < bw; k++)
                        {
                            var i = src + k;
                            if (!float.IsFinite(heights[i])) throw new InvalidDataException("Nonfinite resampled elevation.");
                            switch (types[i])
                            {
                                case CoastlineConditionedFields.LAND: direction[dst + k] = UNSEEN; land++; break;
                                case CoastlineConditionedFields.OCEAN: direction[dst + k] = OCEAN; ocean++; break;
                                case CoastlineConditionedFields.INLAND_WATER: direction[dst + k] = LAKE; lake++; break;
                                default: throw new InvalidDataException("Unknown resampled classification.");
                            }
                        }
                    }
                }
            if (land != input.LandSamples || ocean != input.OceanSamples || lake != input.LakeSamples)
                throw new InvalidDataException("Resampled class totals do not match canonical data.");
        }

        private static void Seed(int w, int d, byte[] direction, Heap heap, Metrics m)
        {
            for (var i = 0; i < direction.Length; i++)
            {
                if ((i & 65535) == 0) Progress("Find terminal samples", 0.12d + 0.06d * i / direction.Length);
                if (direction[i] != UNSEEN) continue;
                var x = i % w;
                var z = i / w;
                var ocean = false;
                var lake = false;
                for (var k = 0; k < 8; k += 2)
                {
                    var j = Neighbour(x, z, k, w, d, direction);
                    if (j < 0) continue;
                    ocean |= direction[j] == OCEAN;
                    lake |= direction[j] == LAKE;
                }
                if (ocean) { direction[i] = OCEAN_OUTLET; m.OceanOutlets++; }
                else if (lake) { direction[i] = LAKE_OUTLET; m.LakeOutlets++; }
                else if (x == 0 || z == 0 || x == w - 1 || z == d - 1)
                { direction[i] = EDGE_OUTLET; m.EdgeOutlets++; }
                else continue;
                heap.Push(i);
            }
        }

        private static void Flood(int w, int d, float[] filled, byte[] direction, Heap heap, int[] order)
        {
            var used = 0;
            while (heap.Count > 0)
            {
                var head = used;
                order[used++] = heap.Pop();
                // The order tail is the FIFO for the current flood level.
                while (head < used)
                {
                    if ((head & 65535) == 0) Progress("Priority-Flood", 0.18d + 0.28d * head / Math.Max(1, order.Length));
                    var i = order[head++];
                    var x = i % w;
                    var z = i / w;
                    var level = filled[i];
                    for (var k = 0; k < 8; k++)
                    {
                        var j = Neighbour(x, z, k, w, d, direction);
                        if (j < 0 || direction[j] != UNSEEN) continue;
                        direction[j] = (byte)((k + 4) & 7);
                        if (filled[j] <= level)
                        {
                            filled[j] = level;
                            order[used++] = j;
                        }
                        else heap.Push(j);
                    }
                }
            }
            if (used != order.Length) throw new InvalidDataException("Flood did not reach every land sample.");
        }

        // One-based graph distances on legal equal-filled-height edges.
        // Zero means unreached; no elevation perturbation is performed.
        private static void PropagateFlatDistance(int w, int d, float[] filled, byte[] direction,
            int[] order, int[] distance, int[] queue, string message, double start, double span)
        {
            var tail = 0;
            for (var p = 0; p < order.Length; p++)
            {
                if ((p & 65535) == 0) Progress(message + " — seeds", start + span * 0.2d * p / Math.Max(1, order.Length));
                var i = order[p];
                if (distance[i] == 1) queue[tail++] = i;
            }
            var head = 0;
            while (head < tail)
            {
                if ((head & 65535) == 0) Progress(message,
                    start + span * (0.2d + 0.8d * head / Math.Max(1, order.Length)));
                var i = queue[head++];
                var x = i % w;
                var z = i / w;
                for (var k = 0; k < 8; k++)
                {
                    var j = Neighbour(x, z, k, w, d, direction);
                    if (j < 0 || !IsLand(direction[j]) || distance[j] != 0 || filled[j] != filled[i]) continue;
                    distance[j] = distance[i] + 1;
                    queue[tail++] = j;
                }
            }
        }

        // Twice the toward-low distance dominates the away-high distance.
        private static int FlatPotential(int i, int[] toward, int[] away)
            => 2 * toward[i] - away[i];

        private static void ResolveDirections(int w, int d, float[] filled, float[] original,
            byte[] direction, int[] order, int[] toward, int[] away, int[] queue, Metrics m)
        {
            var watch = Stopwatch.StartNew();

            // Keep the provisional flood parent on unresolved flats until
            // final selection so we can count changed directions.
            for (var p = 0; p < order.Length; p++)
            {
                if ((p & 65535) == 0) Progress("Find flat boundaries and strict D8 receivers",
                    0.46d + 0.045d * p / Math.Max(1, order.Length));
                var i = order[p];
                var terminal = direction[i] >= 8;
                var x = i % w;
                var z = i / w;
                var best = 0d;
                var receiver = direction[i];
                for (var k = 0; k < 8; k++)
                {
                    var j = Neighbour(x, z, k, w, d, direction);
                    if (j < 0 || !IsLand(direction[j])) continue;
                    var drop = (double)filled[i] - filled[j];
                    if (drop < 0d) away[i] = 1;
                    if (terminal || drop <= 0d) continue;
                    var slope = drop * ((k & 1) == 0 ? 1d : 0.7071067811865475d);
                    if (slope > best)
                    {
                        best = slope;
                        receiver = (byte)k;
                    }
                }
                if (terminal || best > 0d)
                {
                    toward[i] = 1;
                    direction[i] = receiver;
                }
            }

            // Priority-Flood guarantees every equal-height component has
            // a route to lower ground or a terminal. The old heap array
            // is available as a bounded FIFO after the flood completes.
            PropagateFlatDistance(w, d, filled, direction, order, toward, queue,
                "Propagate distance towards drainage exits", 0.505d, 0.045d);
            PropagateFlatDistance(w, d, filled, direction, order, away, queue,
                "Propagate distance away from higher terrain", 0.55d, 0.045d);

            for (var p = 0; p < order.Length; p++)
            {
                if ((p & 65535) == 0) Progress("Resolve flat drainage gradients",
                    0.595d + 0.04d * p / Math.Max(1, order.Length));
                var i = order[p];
                if (toward[i] == 0)
                    throw new InvalidDataException("Filled flat has no reachable drainage exit.");
                if (toward[i] == 1) continue;

                m.FlatSamples++;
                if (filled[i] > original[i]) m.RaisedFlatSamples++;
                if (away[i] == 0) m.NoHigherFlatSamples++;
                m.MaxFlatDistance = Math.Max(m.MaxFlatDistance, toward[i] - 1);

                var potential = FlatPotential(i, toward, away);
                var x = i % w;
                var z = i / w;
                var best = 0d;
                var receiver = -1;
                for (var k = 0; k < 8; k++)
                {
                    var j = Neighbour(x, z, k, w, d, direction);
                    if (j < 0 || !IsLand(direction[j]) || filled[j] != filled[i]) continue;
                    var drop = potential - FlatPotential(j, toward, away);
                    if (drop <= 0) continue;
                    var slope = drop * ((k & 1) == 0 ? 1d : 0.7071067811865475d);
                    if (slope > best)
                    {
                        best = slope;
                        receiver = k;
                    }
                }
                if (receiver < 0)
                    throw new InvalidDataException("Flat gradient has no strictly decreasing receiver.");
                if (direction[i] != receiver) m.ChangedFlatSamples++;
                direction[i] = (byte)receiver;
            }

            m.DirectionSeconds = watch.Elapsed.TotalSeconds;
            // Reclaim existing planes for catchment and depression labels.
            Array.Clear(toward, 0, toward.Length);
            Array.Clear(away, 0, away.Length);
        }

        private static void Route(int w, int d, float[] filled, float[] raise, byte[] direction,
            int[] order, uint[] area, int[] catchment, int[] labels, int[] queue, Metrics m, int spacing)
        {
            ResolveDirections(w, d, filled, raise, direction, order, catchment, labels, queue, m);

            // The new directions need not follow Priority-Flood visit order.
            // Build final graph indegrees and retain original summation order
            // for the unchanged analytical fill totals.
            var watch = Stopwatch.StartNew();
            for (var p = 0; p < order.Length; p++)
            {
                if ((p & 65535) == 0) Progress("Build drainage dependencies and local area",
                    0.635d + 0.04d * p / Math.Max(1, order.Length));
                var i = order[p];
                var dir = direction[i];
                if (dir < 8)
                {
                    var j = Receiver(i, dir, w);
                    if ((uint)j >= (uint)filled.Length || !IsLand(direction[j]))
                        throw new InvalidDataException("Invalid drainage dependency.");
                    catchment[j]++;
                }
                else if (dir > EDGE_OUTLET)
                    throw new InvalidDataException("Unresolved land direction.");

                area[i] = LocalArea(i, w, d);
                m.LandArea += area[i];
                var delta = filled[i] - raise[i];
                if (!float.IsFinite(delta) || delta < 0f)
                    throw new InvalidDataException("Invalid analytical depth.");
                raise[i] = delta;
                if (delta > 0f)
                {
                    m.Raised++;
                    m.MaxDepth = Math.Max(m.MaxDepth, delta);
                    m.Volume += (double)delta * area[i] * spacing * spacing / 4d;
                }
            }
            for (var i = 0; i < direction.Length; i++)
            {
                if ((i & 65535) == 0) Progress("Exclude water depth",
                    0.675d + 0.01d * i / direction.Length);
                if (!IsLand(direction[i])) raise[i] = 0f;
            }

            // Reuse order as the headwater-to-outlet FIFO. During initial
            // compaction the write cursor never passes the read cursor.
            var tail = 0;
            for (var p = 0; p < order.Length; p++)
            {
                if ((p & 65535) == 0) Progress("Seed headwater dependencies",
                    0.685d + 0.01d * p / Math.Max(1, order.Length));
                var i = order[p];
                if (catchment[i] == 0) order[tail++] = i;
            }
            var head = 0;
            while (head < tail)
            {
                if ((head & 65535) == 0) Progress("Accumulate area in topological order",
                    0.695d + 0.04d * head / Math.Max(1, order.Length));
                var i = order[head++];
                var dir = direction[i];
                m.MaxArea = Math.Max(m.MaxArea, area[i]);
                if (dir < 8)
                {
                    var j = Receiver(i, dir, w);
                    area[j] = checked(area[j] + area[i]);
                    if (--catchment[j] == 0) order[tail++] = j;
                }
                else if (dir == OCEAN_OUTLET) m.OceanArea += area[i];
                else if (dir == LAKE_OUTLET) m.LakeArea += area[i];
                else if (dir == EDGE_OUTLET) m.EdgeArea += area[i];
                else throw new InvalidDataException("Unresolved land direction.");
            }
            if (head != order.Length)
                throw new InvalidDataException("Drainage receiver graph contains a cycle or unresolved dependency.");
            if (m.LandArea != m.OceanArea + m.LakeArea + m.EdgeArea)
                throw new InvalidDataException("Contributing-area conservation failed.");

            // Land indegrees are now zero. Resolve terminal labels with
            // downstream vertices first, using reverse topological order.
            for (var p = order.Length - 1; p >= 0; p--)
            {
                if ((p & 65535) == 0) Progress("Resolve terminal catchments",
                    0.735d + 0.025d * (order.Length - 1 - p) / Math.Max(1, order.Length));
                var i = order[p];
                var dir = direction[i];
                if (dir >= 8) catchment[i] = i + 1;
                else
                {
                    var terminal = catchment[Receiver(i, dir, w)];
                    if (terminal == 0) throw new InvalidDataException("Missing downstream catchment label.");
                    catchment[i] = terminal;
                }
            }
            m.TopologySeconds = watch.Elapsed.TotalSeconds;
        }

        private static void LabelDepressions(string directory, int w, int d, float[] filled, float[] raise,
            byte[] direction, int[] labels, int[] queue, Metrics m)
        {
            WorldPipelineCheckpoints.WriteFile(DepressionPath(directory), writer =>
            {
                var labelled = 0L;
                for (var root = 0; root < labels.Length; root++)
                {
                    if ((root & 65535) == 0) Progress("Label depressions", 0.76d + 0.10d * root / labels.Length);
                    if (!IsLand(direction[root]) || raise[root] <= 0f || labels[root] != 0) continue;
                    var id = ++m.Depressions;
                    var level = filled[root];
                    var head = 0;
                    var tail = 1;
                    var maxDepth = 0f;
                    uint units = 0;
                    queue[0] = root;
                    labels[root] = id;
                    while (head < tail)
                    {
                        if ((head & 65535) == 0 && head != 0) Progress($"Trace depression {id:N0}", 0.76d + 0.10d * root / labels.Length);
                        var i = queue[head++];
                        units = checked(units + LocalArea(i, w, d));
                        maxDepth = Math.Max(maxDepth, raise[i]);
                        var x = i % w;
                        var z = i / w;
                        for (var k = 0; k < 8; k++)
                        {
                            var j = Neighbour(x, z, k, w, d, direction);
                            if (j < 0 || labels[j] != 0 || !IsLand(direction[j]) || raise[j] <= 0f || filled[j] != level) continue;
                            labels[j] = id;
                            queue[tail++] = j;
                        }
                    }
                    var spill = int.MaxValue;
                    var receiver = -1;
                    for (var p = 0; p < tail; p++)
                    {
                        if ((p & 65535) == 0 && p != 0) Progress($"Find spill {id:N0}", 0.76d + 0.10d * root / labels.Length);
                        var i = queue[p];
                        var j = Receiver(i, direction[i], w);
                        if (j < 0) throw new InvalidDataException("Raised sample is a terminal.");
                        if (labels[j] != id && i < spill) { spill = i; receiver = j; }
                    }
                    if (receiver < 0) throw new InvalidDataException("Depression has no directed spill.");
                    writer.Write(root);
                    writer.Write(spill);
                    writer.Write(receiver);
                    writer.Write(level);
                    writer.Write(maxDepth);
                    writer.Write(tail);
                    writer.Write(units);
                    labelled += tail;
                }
                if (labelled != m.Raised) throw new InvalidDataException("Depression coverage mismatch.");
            });
        }

        internal static void WritePlane(BinaryWriter writer, Array plane, int stride, int w,
            int x, int z, int bw, int bd, byte[] scratch)
        {
            var bytes = bw * stride;
            for (var row = 0; row < bd; row++)
            {
                Buffer.BlockCopy(plane, ((z + row) * w + x) * stride, scratch, 0, bytes);
                writer.Write(scratch, 0, bytes);
            }
        }

        private static void WriteBlocks(ResampledHeightfields input, string directory, float[] filled,
            float[] raise, byte[] direction, uint[] area, int[] catchment, int[] labels)
        {
            var scratch = new byte[BLOCK * sizeof(float)];
            var blocks = (long)input.BlocksX * input.BlocksZ;
            for (var bz = 0; bz < input.BlocksZ; bz++)
                for (var bx = 0; bx < input.BlocksX; bx++)
                {
                    Progress($"Write drainage block {bx + 1}, {bz + 1}", 0.86d + 0.08d * ((long)bz * input.BlocksX + bx) / blocks);
                    var x = bx * BLOCK;
                    var z = bz * BLOCK;
                    var bw = Math.Min(BLOCK, input.Width - x);
                    var bd = Math.Min(BLOCK, input.Depth - z);
                    WorldPipelineCheckpoints.WriteFile(BlockPath(directory, bx, bz), writer =>
                    {
                        WritePlane(writer, filled, 4, input.Width, x, z, bw, bd, scratch);
                        WritePlane(writer, raise, 4, input.Width, x, z, bw, bd, scratch);
                        WritePlane(writer, direction, 1, input.Width, x, z, bw, bd, scratch);
                        WritePlane(writer, area, 4, input.Width, x, z, bw, bd, scratch);
                        WritePlane(writer, catchment, 4, input.Width, x, z, bw, bd, scratch);
                        WritePlane(writer, labels, 4, input.Width, x, z, bw, bd, scratch);
                    });
                }
        }

        internal static int MapIndex(int i, int from, int to) => (int)(((long)i * (to - 1) + (from - 1) / 2L) / (from - 1));

        private static Color32 LabelColour(int id)
        {
            var h = unchecked((uint)id * 2654435761u);
            h ^= h >> 16;
            return new Color32((byte)(80 + (h & 127)), (byte)(80 + ((h >> 8) & 127)), (byte)(80 + ((h >> 16) & 127)), 255);
        }

        private static Color32 DirectionColour(byte dir)
        {
            if (dir < 8) return Color.HSVToRGB(dir / 8f, 0.75f, 0.9f);
            if (dir == OCEAN_OUTLET) return new Color32(20, 220, 245, 255);
            if (dir == LAKE_OUTLET) return new Color32(205, 155, 255, 255);
            return new Color32(255, 220, 110, 255);
        }

        private static Color32[][] BuildOverview(ResampledHeightfields input, float[] raise,
            byte[] direction, uint[] area, int[] catchment, int[] labels, Metrics m)
        {
            var w = input.Width;
            var d = input.Depth;
            var pw = input.PreviewWidth;
            var pd = input.PreviewDepth;
            var count = checked(pw * pd);
            var maxArea = new uint[count];
            var maxDepth = new float[count];
            var xMap = new int[w];
            for (var x = 0; x < w; x++) xMap[x] = MapIndex(x, w, pw);
            for (var z = 0; z < d; z++)
            {
                if ((z & 31) == 0) Progress("Pool overview", 0.94d + 0.035d * z / d);
                var row = z * w;
                var outRow = MapIndex(z, d, pd) * pw;
                for (var x = 0; x < w; x++)
                {
                    var i = row + x;
                    if (!IsLand(direction[i])) continue;
                    var p = outRow + xMap[x];
                    maxArea[p] = Math.Max(maxArea[p], area[i]);
                    maxDepth[p] = Math.Max(maxDepth[p], raise[i]);
                }
            }
            var pixels = new Color32[VIEW_COUNT][];
            for (var k = 0; k < VIEW_COUNT; k++) pixels[k] = new Color32[count];
            var unit = input.Spacing * (double)input.Spacing / 4d;
            var logMax = Math.Log10(1d + m.MaxArea * unit / 10000d);
            var dark = new Color32(32, 44, 37, 255);
            var blue = new Color32(38, 65, 92, 255);
            var lake = new Color32(75, 120, 166, 255);
            for (var z = 0; z < pd; z++)
            {
                if ((z & 31) == 0) Progress("Colour overview", 0.975d + 0.02d * z / pd);
                var row = MapIndex(z, pd, d) * w;
                for (var x = 0; x < pw; x++)
                {
                    var p = z * pw + x;
                    var i = row + MapIndex(x, pw, w);
                    var dir = direction[i];
                    if (!IsLand(dir))
                    {
                        var water = dir == OCEAN ? blue : lake;
                        for (var k = 0; k < VIEW_COUNT; k++) pixels[k][p] = water;
                        continue;
                    }
                    var metres = Math.Max(maxArea[p], area[i]) * unit;
                    var a = logMax > 0d ? (float)(Math.Log10(1d + metres / 10000d) / logMax) : 0f;
                    var fill = Math.Max(maxDepth[p], raise[i]);
                    var v = m.MaxDepth > 0f ? Mathf.Sqrt(fill / m.MaxDepth) : 0f;
                    pixels[0][p] = Color32.Lerp(dark, new Color32(98, 231, 245, 255), a);
                    pixels[1][p] = Color32.Lerp(dark, new Color32(255, 154, 62, 255), v);
                    pixels[2][p] = DirectionColour(dir);
                    pixels[3][p] = LabelColour(catchment[i]);
                    pixels[4][p] = labels[i] == 0 ? dark : LabelColour(labels[i]);
                }
            }
            return pixels;
        }

        private static void WriteOverview(string directory, Color32[][] pixels)
        {
            WorldPipelineCheckpoints.WriteFile(OverviewPath(directory), writer =>
            {
                var scratch = new byte[65536];
                foreach (var plane in pixels)
                    for (var offset = 0; offset < plane.Length;)
                    {
                        var n = Math.Min(scratch.Length / 4, plane.Length - offset);
                        for (var j = 0; j < n; j++)
                        {
                            var c = plane[offset + j];
                            scratch[4 * j] = c.r;
                            scratch[4 * j + 1] = c.g;
                            scratch[4 * j + 2] = c.b;
                            scratch[4 * j + 3] = c.a;
                        }
                        writer.Write(scratch, 0, n * 4);
                        offset += n;
                    }
            });
        }

        internal static DrainageFields Build(ResampledHeightfields input, string directory, out Color32[][] pixels)
        {
            var error = AdmissionError(input);
            if (error != null) throw new InvalidOperationException(error);
            var watch = Stopwatch.StartNew();
            var n = checked((int)input.SampleCount);
            var land = checked((int)input.LandSamples);
            var disk = checked(input.SampleCount * BYTES_PER_SAMPLE + (long)land * DEPRESSION_BYTES
                + 20L * input.PreviewWidth * input.PreviewDepth + 64L * MIB);
            if (new DriveInfo(Path.GetPathRoot(Path.GetFullPath(directory))).AvailableFreeSpace < disk)
                throw new IOException("Insufficient free disk space for worst-case drainage checkpoint.");
            var filled = new float[n];
            var raise = new float[n];
            var direction = new byte[n];
            var order = new int[land];
            var heap = new Heap(filled, land);
            var m = new Metrics();
            LoadInput(input, filled, raise, direction);
            Seed(input.Width, input.Depth, direction, heap, m);
            Flood(input.Width, input.Depth, filled, direction, heap, order);
            var area = new uint[n];
            var catchment = new int[n];
            var labels = new int[n];
            Route(input.Width, input.Depth, filled, raise, direction, order, area,
                catchment, labels, heap.Items, m, input.Spacing);
            LabelDepressions(directory, input.Width, input.Depth, filled, raise, direction, labels, heap.Items, m);
            WriteBlocks(input, directory, filled, raise, direction, area, catchment, labels);
            pixels = BuildOverview(input, raise, direction, area, catchment, labels, m);
            WriteOverview(directory, pixels);
            m.Seconds = watch.Elapsed.TotalSeconds;
            return new DrainageFields(input, directory, m);
        }

        internal void WriteCheckpoint(BinaryWriter writer)
        {
            writer.Write(Input.Width);
            writer.Write(Input.Depth);
            writer.Write(Input.Spacing);
            writer.Write(Input.PreviewWidth);
            writer.Write(Input.PreviewDepth);
            writer.Write(OceanOutlets);
            writer.Write(LakeOutlets);
            writer.Write(EdgeOutlets);
            writer.Write(DepressionCount);
            writer.Write(RaisedSamples);
            writer.Write(LandAreaUnits);
            writer.Write(OceanAreaUnits);
            writer.Write(LakeAreaUnits);
            writer.Write(EdgeAreaUnits);
            writer.Write(MaxAreaUnits);
            writer.Write(MaxDepth);
            writer.Write(FillVolume);
            writer.Write(BuildSeconds);
            writer.Write(FlatSamples);
            writer.Write(RaisedFlatSamples);
            writer.Write(ChangedFlatSamples);
            writer.Write(NoHigherFlatSamples);
            writer.Write(MaxFlatDistance);
            writer.Write(DirectionSeconds);
            writer.Write(TopologySeconds);
        }

        internal static DrainageFields ReadCheckpoint(ResampledHeightfields input, string directory, BinaryReader reader)
        {
            if (reader.ReadInt32() != input.Width || reader.ReadInt32() != input.Depth
                || reader.ReadInt32() != input.Spacing || reader.ReadInt32() != input.PreviewWidth
                || reader.ReadInt32() != input.PreviewDepth || input.SampleCount > MAX_SAMPLES)
                throw new InvalidDataException("Drainage dimensions do not match resampling.");
            var m = new Metrics
            {
                OceanOutlets = reader.ReadInt32(),
                LakeOutlets = reader.ReadInt32(),
                EdgeOutlets = reader.ReadInt32(),
                Depressions = reader.ReadInt32(),
                Raised = reader.ReadInt32(),
                LandArea = reader.ReadUInt64(),
                OceanArea = reader.ReadUInt64(),
                LakeArea = reader.ReadUInt64(),
                EdgeArea = reader.ReadUInt64(),
                MaxArea = reader.ReadUInt32(),
                MaxDepth = reader.ReadSingle(),
                Volume = reader.ReadDouble(),
                Seconds = reader.ReadDouble(),
                FlatSamples = reader.ReadInt32(),
                RaisedFlatSamples = reader.ReadInt32(),
                ChangedFlatSamples = reader.ReadInt32(),
                NoHigherFlatSamples = reader.ReadInt32(),
                MaxFlatDistance = reader.ReadInt32(),
                DirectionSeconds = reader.ReadDouble(),
                TopologySeconds = reader.ReadDouble()
            };
            var terminals = (long)m.OceanOutlets + m.LakeOutlets + m.EdgeOutlets;
            if (m.OceanOutlets < 0 || m.LakeOutlets < 0 || m.EdgeOutlets < 0
                || terminals > input.LandSamples || (terminals == 0) != (input.LandSamples == 0)
                || m.Depressions < 0 || m.Raised < m.Depressions || m.Raised > input.LandSamples
                || m.LandArea > 4UL * (ulong)input.LandSamples || m.OceanArea > m.LandArea
                || m.LakeArea > m.LandArea || m.EdgeArea > m.LandArea
                || m.LandArea != m.OceanArea + m.LakeArea + m.EdgeArea || m.MaxArea > m.LandArea
                || !float.IsFinite(m.MaxDepth) || m.MaxDepth < 0f || !double.IsFinite(m.Volume)
                || m.Volume < 0d || !double.IsFinite(m.Seconds) || m.Seconds < 0d
                || m.FlatSamples < 0 || m.FlatSamples > input.LandSamples - terminals
                || m.RaisedFlatSamples < 0 || m.RaisedFlatSamples > m.FlatSamples || m.RaisedFlatSamples > m.Raised
                || m.ChangedFlatSamples < 0 || m.ChangedFlatSamples > m.FlatSamples
                || m.NoHigherFlatSamples < 0 || m.NoHigherFlatSamples > m.FlatSamples
                || m.MaxFlatDistance < 0 || m.MaxFlatDistance >= Math.Max(1L, input.LandSamples)
                || (m.MaxFlatDistance == 0) != (m.FlatSamples == 0)
                || !double.IsFinite(m.DirectionSeconds) || m.DirectionSeconds < 0d
                || !double.IsFinite(m.TopologySeconds) || m.TopologySeconds < 0d)
                throw new InvalidDataException("Invalid drainage diagnostics.");
            for (var bz = 0; bz < input.BlocksZ; bz++)
                for (var bx = 0; bx < input.BlocksX; bx++)
                {
                    var bw = Math.Min(BLOCK, input.Width - bx * BLOCK);
                    var bd = Math.Min(BLOCK, input.Depth - bz * BLOCK);
                    if (new FileInfo(BlockPath(directory, bx, bz)).Length != (long)bw * bd * BYTES_PER_SAMPLE)
                        throw new InvalidDataException("Invalid drainage block length.");
                }
            if (new FileInfo(DepressionPath(directory)).Length != (long)m.Depressions * DEPRESSION_BYTES
                || new FileInfo(OverviewPath(directory)).Length != 4L * VIEW_COUNT * input.PreviewWidth * input.PreviewDepth)
                throw new InvalidDataException("Invalid depression or overview length.");
            return new DrainageFields(input, directory, m);
        }

        internal Color32[][] ReadOverview()
        {
            var pixels = new Color32[VIEW_COUNT][];
            var n = checked(Input.PreviewWidth * Input.PreviewDepth);
            WorldPipelineCheckpoints.ReadFile(OverviewPath(_directory), reader =>
            {
                for (var k = 0; k < pixels.Length; k++)
                {
                    var bytes = WorldPipelineCheckpoints.ReadBytes(reader, checked(n * 4));
                    var plane = new Color32[n];
                    for (var i = 0; i < n; i++)
                        plane[i] = new Color32(bytes[4 * i], bytes[4 * i + 1], bytes[4 * i + 2], bytes[4 * i + 3]);
                    pixels[k] = plane;
                }
            });
            return pixels;
        }

        private static void ReadPlane(BinaryReader reader, Array plane, int bytes, byte[] scratch)
        {
            for (var offset = 0; offset < bytes;)
            {
                var count = Math.Min(scratch.Length, bytes - offset);
                for (var read = 0; read < count;)
                {
                    var next = reader.Read(scratch, read, count - read);
                    if (next == 0) throw new EndOfStreamException();
                    read += next;
                }
                Buffer.BlockCopy(scratch, 0, plane, offset, count);
                offset += count;
            }
        }

        internal void ReadBlock(int bx, int bz, float[] filled, float[] raise, byte[] direction,
            uint[] area, int[] catchment, int[] depression)
        {
            if ((uint)bx >= (uint)Input.BlocksX || (uint)bz >= (uint)Input.BlocksZ)
                throw new ArgumentOutOfRangeException(nameof(bx));
            var bw = Math.Min(BLOCK, Input.Width - bx * BLOCK);
            var bd = Math.Min(BLOCK, Input.Depth - bz * BLOCK);
            var n = checked(bw * bd);
            if (filled?.Length != n || raise?.Length != n || direction?.Length != n
                || area?.Length != n || catchment?.Length != n || depression?.Length != n)
                throw new ArgumentException("Drainage planes must match actual block dimensions.");
            var scratch = new byte[65536];
            WorldPipelineCheckpoints.ReadFile(BlockPath(_directory, bx, bz), reader =>
            {
                ReadPlane(reader, filled, 4 * n, scratch);
                ReadPlane(reader, raise, 4 * n, scratch);
                ReadPlane(reader, direction, n, scratch);
                ReadPlane(reader, area, 4 * n, scratch);
                ReadPlane(reader, catchment, 4 * n, scratch);
                ReadPlane(reader, depression, 4 * n, scratch);
            });
        }

        internal void ReadValleyBlock(int bx, int bz, byte[] direction, uint[] area)
        {
            if ((uint)bx >= (uint)Input.BlocksX || (uint)bz >= (uint)Input.BlocksZ)
                throw new ArgumentOutOfRangeException(nameof(bx));
            var bw = Math.Min(BLOCK, Input.Width - bx * BLOCK);
            var bd = Math.Min(BLOCK, Input.Depth - bz * BLOCK);
            var n = checked(bw * bd);
            if (direction?.Length != n || area?.Length != n) throw new ArgumentException("Valley planes must match actual block dimensions.");
            using var reader = new BinaryReader(File.OpenRead(BlockPath(_directory, bx, bz)));
            if (reader.BaseStream.Length != (long)n * BYTES_PER_SAMPLE) throw new InvalidDataException("Invalid drainage block length.");
            reader.BaseStream.Position = 8L * n;
            var scratch = new byte[65536];
            ReadPlane(reader, direction, n, scratch);
            ReadPlane(reader, area, 4 * n, scratch);
        }

        internal void ReadContourBlock(int bx, int bz, byte[] direction, uint[] area, int[] catchment)
        {
            if ((uint)bx >= (uint)Input.BlocksX || (uint)bz >= (uint)Input.BlocksZ)
                throw new ArgumentOutOfRangeException(nameof(bx));
            var bw = Math.Min(BLOCK, Input.Width - bx * BLOCK);
            var bd = Math.Min(BLOCK, Input.Depth - bz * BLOCK);
            var n = checked(bw * bd);
            if (direction?.Length != n || area?.Length != n || catchment?.Length != n)
                throw new ArgumentException("Contour planes must match actual block dimensions.");
            using var reader = new BinaryReader(File.OpenRead(BlockPath(_directory, bx, bz)));
            if (reader.BaseStream.Length != (long)n * BYTES_PER_SAMPLE)
                throw new InvalidDataException("Invalid drainage block length.");
            reader.BaseStream.Position = 8L * n;
            var scratch = new byte[65536];
            ReadPlane(reader, direction, n, scratch);
            ReadPlane(reader, area, 4 * n, scratch);
            ReadPlane(reader, catchment, 4 * n, scratch);
        }

        internal byte[] ReadDirectionBlock(int bx, int bz)
        {
            if ((uint)bx >= (uint)Input.BlocksX || (uint)bz >= (uint)Input.BlocksZ)
                throw new ArgumentOutOfRangeException(nameof(bx));
            var bw = Math.Min(BLOCK, Input.Width - bx * BLOCK);
            var bd = Math.Min(BLOCK, Input.Depth - bz * BLOCK);
            var n = checked(bw * bd);
            using var reader = new BinaryReader(File.OpenRead(BlockPath(_directory, bx, bz)));
            var stream = reader.BaseStream;
            if (stream.Length != (long)n * BYTES_PER_SAMPLE) throw new InvalidDataException("Invalid drainage block length.");
            stream.Position = 8L * n;
            return WorldPipelineCheckpoints.ReadBytes(reader, n);
        }

        internal Sample ReadSample(int index)
        {
            if (index < 0 || index >= Input.SampleCount) throw new ArgumentOutOfRangeException(nameof(index));
            var x = index % Input.Width;
            var z = index / Input.Width;
            var bx = x / BLOCK;
            var bz = z / BLOCK;
            var bw = Math.Min(BLOCK, Input.Width - bx * BLOCK);
            var bd = Math.Min(BLOCK, Input.Depth - bz * BLOCK);
            var n = (long)bw * bd;
            var i = (z - bz * BLOCK) * bw + x - bx * BLOCK;
            using var reader = new BinaryReader(File.OpenRead(BlockPath(_directory, bx, bz)));
            var stream = reader.BaseStream;
            if (stream.Length != n * BYTES_PER_SAMPLE) throw new InvalidDataException("Invalid drainage block length.");
            stream.Position = 4L * i;
            var filled = reader.ReadSingle();
            stream.Position = 4L * n + 4L * i;
            var raise = reader.ReadSingle();
            stream.Position = 8L * n + i;
            var dir = reader.ReadByte();
            stream.Position = 9L * n + 4L * i;
            var area = reader.ReadUInt32();
            stream.Position = 13L * n + 4L * i;
            var catchment = reader.ReadInt32();
            stream.Position = 17L * n + 4L * i;
            return new Sample(filled, raise, dir, area, catchment, reader.ReadInt32());
        }

        // Read the immutable record table in one sequential operation.
        internal DepressionRecord[] ReadDepressions()
        {
            var records = new DepressionRecord[DepressionCount];
            WorldPipelineCheckpoints.ReadFile(DepressionPath(_directory), reader =>
            {
                for (var i = 0; i < records.Length; i++)
                    records[i] = new DepressionRecord(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(),
                        reader.ReadSingle(), reader.ReadSingle(), reader.ReadInt32(), reader.ReadUInt32());
            });
            return records;
        }

        // Regional inspection needs only the canonical label plane, not
        // six full blocks or a per-pixel file open.
        internal void ReadDepressionLabels(int x, int z, int width, int depth, int[] labels)
        {
            if (x < 0 || z < 0 || width < 1 || depth < 1
                || (long)x + width > Input.Width || (long)z + depth > Input.Depth
                || (long)width * depth > ResampledHeightfields.MAX_READ_SAMPLES
                || labels?.Length != (long)width * depth)
                throw new ArgumentException("Invalid depression label region.");

            var scratch = new byte[BLOCK * sizeof(int)];
            for (var bz = z / BLOCK; bz <= (z + depth - 1) / BLOCK; bz++)
                for (var bx = x / BLOCK; bx <= (x + width - 1) / BLOCK; bx++)
                {
                    var sx = bx * BLOCK;
                    var sz = bz * BLOCK;
                    var bw = Math.Min(BLOCK, Input.Width - sx);
                    var bd = Math.Min(BLOCK, Input.Depth - sz);
                    var left = Math.Max(x, sx);
                    var right = Math.Min(x + width, sx + bw);
                    var bottom = Math.Max(z, sz);
                    var top = Math.Min(z + depth, sz + bd);
                    var count = (long)bw * bd;
                    using var reader = new BinaryReader(File.OpenRead(BlockPath(_directory, bx, bz)));
                    if (reader.BaseStream.Length != count * BYTES_PER_SAMPLE)
                        throw new InvalidDataException("Invalid drainage block length.");
                    var bytes = (right - left) * sizeof(int);
                    for (var row = bottom; row < top; row++)
                    {
                        reader.BaseStream.Position = 17L * count + 4L * ((row - sz) * bw + left - sx);
                        for (var read = 0; read < bytes;)
                        {
                            var next = reader.Read(scratch, read, bytes - read);
                            if (next == 0) throw new EndOfStreamException();
                            read += next;
                        }
                        Buffer.BlockCopy(scratch, 0, labels, 4 * ((row - z) * width + left - x), bytes);
                    }
                }
        }

        internal DepressionRecord ReadDepression(int id)
        {
            if (id <= 0 || id > DepressionCount) throw new ArgumentOutOfRangeException(nameof(id));
            using var reader = new BinaryReader(File.OpenRead(DepressionPath(_directory)));
            if (reader.BaseStream.Length != (long)DepressionCount * DEPRESSION_BYTES)
                throw new InvalidDataException("Invalid depression record length.");
            reader.BaseStream.Position = (long)(id - 1) * DEPRESSION_BYTES;
            return new DepressionRecord(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(),
                reader.ReadSingle(), reader.ReadSingle(), reader.ReadInt32(), reader.ReadUInt32());
        }
    }
}
