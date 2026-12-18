using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>Stores spatially variable coastal conditioning parameters, excluding global sea level.</summary>
    public readonly struct CoastalProfile
    {
        /// <summary>Maximum local shelf width in metres at the current world scale.</summary>
        public const float MAX_SHELF_WIDTH = 256f;
        internal readonly Vector4 Values;

        /// <summary>Creates a coastal profile.</summary>
        public CoastalProfile(float freeboard, float landWidth, float depth, float shelfWidth)
            => Values = new Vector4(freeboard, landWidth, depth, shelfWidth);

        /// <summary>Gets a sandy-coast starting profile.</summary>
        public static CoastalProfile Sandy => new(0.5f, 250f, 30f, MAX_SHELF_WIDTH);
        /// <summary>Gets a rocky-coast starting profile.</summary>
        public static CoastalProfile Rocky => new(2f, 100f, 80f, 128f);
        /// <summary>Gets a high-coast starting profile (does not generate cliffs).</summary>
        public static CoastalProfile Cliff => new(5f, 64f, 100f, 64f);
        /// <summary>Gets a low-relief wetland starting profile.</summary>
        public static CoastalProfile Wetland => new(0.25f, 500f, 5f, MAX_SHELF_WIDTH);
        /// <summary>Gets a mountainous-inlet starting profile.</summary>
        public static CoastalProfile Inlet => new(1f, 64f, 150f, 96f);
        /// <summary>Gets the freeboard in metres.</summary>
        public float Freeboard => Values.x;
        /// <summary>Gets the inland blend width in metres.</summary>
        public float LandWidth => Values.y;
        /// <summary>Gets the maximum provisional local offshore depth.</summary>
        public float Depth => Values.z;
        /// <summary>Gets the offshore transition width in metres.</summary>
        public float ShelfWidth => Values.w;

    }

    /// <summary>Identifies connected ocean shorelines on one immutable aligned sample grid.</summary>
    public sealed class CoastlineProfiles
    {
        private const int MAX_CROSSINGS = 262144;

        private struct Crossing
        {
            public int A, B, N0, N1, Chain;
            public double Arc;
        }

        private readonly struct Chain
        {
            public readonly double Length;
            public readonly bool Closed;
            public Chain(double length, bool closed) { Length = length; Closed = closed; }
        }

        private readonly Crossing[] _nodes;
        private readonly Chain[] _chains;
        private readonly byte[] _classes;

        /// <summary>Gets the aligned source snapshot.</summary>
        public AlignedHeightfields Source { get; }
        /// <summary>Gets the number of ocean-connected samples.</summary>
        public int OceanSamples { get; }
        /// <summary>Gets the number of connected shoreline paths.</summary>
        public int ChainCount => _chains.Length;
        /// <summary>Gets the number of native-grid shoreline crossings.</summary>
        public int CrossingCount => _nodes.Length;

        internal void GetAppliedCrossing(AutomaticPlan plan, int index,
            out double worldX, out double worldZ, out byte kind, out CoastalProfile profile)
        {
            if (plan == null || plan.Kinds.Length != CrossingCount || plan.Values.Length != CrossingCount)
                throw new ArgumentException("Applied coastal plan does not match shoreline topology.", nameof(plan));
            if ((uint)index >= (uint)CrossingCount)
                throw new ArgumentOutOfRangeException(nameof(index));
            var node = _nodes[index];
            worldX = Source.MinX + X(Source, node);
            worldZ = Source.MinZ + Z(Source, node);
            kind = plan.Kinds[index];
            var value = plan.Values[index];
            profile = new CoastalProfile(value.x, value.y, value.z, value.w);
        }

        private CoastlineProfiles(AlignedHeightfields source, byte[] classes, int ocean,
            Crossing[] nodes, Chain[] chains)
        {
            Source = source; _classes = classes; OceanSamples = ocean; _nodes = nodes; _chains = chains;
        }

        internal void WriteCheckpoint(BinaryWriter writer)
        {
            writer.Write(OceanSamples); writer.Write(_classes); writer.Write(_nodes.Length);
            foreach (var node in _nodes)
            {
                writer.Write(node.A); writer.Write(node.B); writer.Write(node.N0);
                writer.Write(node.N1); writer.Write(node.Chain); writer.Write(node.Arc);
            }
            writer.Write(_chains.Length);
            foreach (var chain in _chains) { writer.Write(chain.Length); writer.Write(chain.Closed); }
        }

        internal static CoastlineProfiles ReadCheckpoint(AlignedHeightfields source, BinaryReader reader)
        {
            var count = checked(source.Width * source.Depth);
            var ocean = reader.ReadInt32(); var classes = WorldPipelineCheckpoints.ReadBytes(reader, count);
            var n = reader.ReadInt32();
            if (n < 0 || n > MAX_CROSSINGS) throw new InvalidDataException("Invalid shoreline node count.");
            var nodes = new Crossing[n];
            for (var i = 0; i < n; i++)
                nodes[i] = new Crossing { A = reader.ReadInt32(), B = reader.ReadInt32(), N0 = reader.ReadInt32(),
                    N1 = reader.ReadInt32(), Chain = reader.ReadInt32(), Arc = reader.ReadDouble() };
            var c = reader.ReadInt32();
            if (c < 0 || c > n || (n > 0 && c == 0)) throw new InvalidDataException("Invalid shoreline chain count.");
            var chains = new Chain[c];
            for (var i = 0; i < c; i++) chains[i] = new Chain(reader.ReadDouble(), reader.ReadBoolean());
            foreach (var node in nodes)
                if ((uint)node.A >= (uint)count || (uint)node.B >= (uint)count
                    || node.N0 < -1 || node.N0 >= n || node.N1 < -1 || node.N1 >= n
                    || (uint)node.Chain >= (uint)c || !double.IsFinite(node.Arc))
                    throw new InvalidDataException("Invalid shoreline topology checkpoint.");
            return new CoastlineProfiles(source, classes, ocean, nodes, chains);
        }

        internal static void WritePlan(BinaryWriter writer, AutomaticPlan plan)
        {
            writer.Write(plan.Values.Length);
            foreach (var v in plan.Values) { writer.Write(v.x); writer.Write(v.y); writer.Write(v.z); writer.Write(v.w); }
            writer.Write(plan.Kinds);
            for (var i = 0; i < KIND_COUNT; i++) writer.Write(plan.GetStretchCount(i));
        }

        internal AutomaticPlan ReadPlan(BinaryReader reader)
        {
            var count = reader.ReadInt32();
            if (count != CrossingCount) throw new InvalidDataException("Coastline plan does not match topology.");
            var values = new Vector4[count];
            for (var i = 0; i < count; i++)
                values[i] = new Vector4(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            var kinds = WorldPipelineCheckpoints.ReadBytes(reader, count); var runs = new int[KIND_COUNT];
            for (var i = 0; i < KIND_COUNT; i++) runs[i] = reader.ReadInt32();
            return new AutomaticPlan(values, kinds, runs);
        }

        internal byte[] CopyClasses() => (byte[])_classes.Clone();

        private static bool IsOcean(byte[] types, int i) => types[i] == CoastlineConditionedFields.OCEAN;

        private static int AddCrossing(List<Crossing> nodes, byte[] types, int a, int b)
        {
            if (IsOcean(types, a) == IsOcean(types, b)) return -1;
            if (nodes.Count >= MAX_CROSSINGS)
                throw new InvalidDataException("Too many native shoreline crossings for interactive authoring.");
            var id = nodes.Count;
            nodes.Add(new Crossing { A = a, B = b, N0 = -1, N1 = -1, Chain = -1 });
            return id;
        }

        private static void AddNeighbour(List<Crossing> nodes, int id, int neighbour)
        {
            var n = nodes[id];
            if (n.N0 < 0) n.N0 = neighbour;
            else if (n.N1 < 0) n.N1 = neighbour;
            else throw new InvalidDataException("Invalid shoreline topology.");
            nodes[id] = n;
        }

        private static void Link(List<Crossing> nodes, int a, int b)
        {
            if (a < 0 || b < 0) throw new InvalidDataException("Invalid shoreline crossing pair.");
            AddNeighbour(nodes, a, b);
            AddNeighbour(nodes, b, a);
        }

        private static double X(AlignedHeightfields s, Crossing n)
            => ((n.A % s.Width) + (n.B % s.Width)) * 0.5d * s.SpacingX;
        private static double Z(AlignedHeightfields s, Crossing n)
            => ((n.A / s.Width) + (n.B / s.Width)) * 0.5d * s.SpacingZ;

        private static double Length(AlignedHeightfields s, Crossing a, Crossing b)
        {
            var dx = X(s, a) - X(s, b);
            var dz = Z(s, a) - Z(s, b);
            return Math.Sqrt(dx * dx + dz * dz);
        }

        private static void Trace(AlignedHeightfields source, Crossing[] nodes, List<Chain> chains, int start)
        {
            var chain = chains.Count;
            var previous = -1;
            var current = start;
            var arc = 0d;
            var closed = false;
            while (current >= 0)
            {
                var n = nodes[current];
                n.Chain = chain;
                n.Arc = arc;
                nodes[current] = n;
                var next = n.N0 != previous ? n.N0 : n.N1;
                if (next < 0) break;
                arc += Length(source, n, nodes[next]);
                if (next == start) { closed = true; break; }
                if (nodes[next].Chain >= 0) throw new InvalidDataException("Shoreline trace joined an existing chain.");
                previous = current;
                current = next;
            }
            chains.Add(new Chain(arc, closed));
        }

        /// <summary>Identifies ocean-connected shoreline paths for the given source.</summary>
        public static CoastlineProfiles Build(AlignedHeightfields source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            var w = source.Width;
            var h = source.Depth;
            var count = checked(w * h);
            if (count > 4194304 || w > 16384 || h > 16384)
                throw new InvalidDataException("Interactive coastline profiles support at most 4,194,304 native samples and 16,384 per axis.");
            try
            {
                var types = new byte[count];
                var ocean = CoastlineConditionedFields.ClassifyOcean(source, types);
                if (ocean == 0 || source.LandSamples == 0)
                    throw new InvalidDataException("An ocean-connected water body and land are required.");
                var nodes = new List<Crossing>();
                var horizontal = new int[(w - 1) * h];
                var vertical = new int[w * (h - 1)];
                for (var z = 0; z < h; z++)
                {
                    if ((z & 31) == 0) CoastlineConditionedFields.Progress("Finding shoreline crossings", 0.2f + 0.3f * z / h);
                    for (var x = 0; x < w - 1; x++)
                    {
                        var i = z * w + x;
                        horizontal[z * (w - 1) + x] = AddCrossing(nodes, types, i, i + 1);
                    }
                    if (z == h - 1) continue;
                    for (var x = 0; x < w; x++)
                    {
                        var i = z * w + x;
                        vertical[z * w + x] = AddCrossing(nodes, types, i, i + w);
                    }
                }
                for (var z = 0; z < h - 1; z++)
                {
                    if ((z & 31) == 0) CoastlineConditionedFields.Progress("Connecting shoreline paths", 0.5f + 0.4f * z / (h - 1));
                    for (var x = 0; x < w - 1; x++)
                    {
                        var bottom = horizontal[z * (w - 1) + x];
                        var top = horizontal[(z + 1) * (w - 1) + x];
                        var left = vertical[z * w + x];
                        var right = vertical[z * w + x + 1];
                        if (bottom >= 0 && top >= 0 && left >= 0 && right >= 0)
                        {
                            if (IsOcean(types, z * w + x))
                            {
                                Link(nodes, bottom, left);
                                Link(nodes, top, right);
                            }
                            else
                            {
                                Link(nodes, bottom, right);
                                Link(nodes, top, left);
                            }
                            continue;
                        }
                        var first = -1;
                        var second = -1;
                        if (bottom >= 0) first = bottom;
                        if (right >= 0) { if (first < 0) first = right; else second = right; }
                        if (top >= 0) { if (first < 0) first = top; else second = top; }
                        if (left >= 0) { if (first < 0) first = left; else second = left; }
                        if (first >= 0) Link(nodes, first, second);
                    }
                }
                var array = nodes.ToArray();
                var chains = new List<Chain>();
                for (var i = 0; i < array.Length; i++)
                    if (array[i].Chain < 0 && (array[i].N0 < 0 || array[i].N1 < 0))
                        Trace(source, array, chains, i);
                for (var i = 0; i < array.Length; i++)
                    if (array[i].Chain < 0) Trace(source, array, chains, i);
                if (array.Length == 0) throw new InvalidDataException("No ocean shoreline crossings found.");
                return new CoastlineProfiles(source, types, ocean, array, chains.ToArray());
            }
            finally { EditorUtility.ClearProgressBar(); }
        }

        /// <summary>Number of automatic coastal character categories, including fallback.</summary>
        public const int KIND_COUNT = 6;

        /// <summary>Immutable automatic classification and continuous profile values.</summary>
        public sealed class AutomaticPlan
        {
            internal readonly Vector4[] Values;
            internal readonly byte[] Kinds;
            private readonly int[] _runs;
            internal AutomaticPlan(Vector4[] values, byte[] kinds, int[] runs)
            {
                Values = values; Kinds = kinds; _runs = runs;
                var total = 0;
                foreach (var n in runs) total += n;
                TotalStretches = total;
            }

            /// <summary>Gets the number of connected dominant-character stretches.</summary>
            public int TotalStretches { get; }

            /// <summary>Gets the number of connected stretches of a particular character.</summary>
            public int GetStretchCount(int kind) => _runs[kind];
        }

        private static float Smooth(float value, float low, float high)
        {
            var t = Mathf.Clamp01((value - low) / (high - low));
            return t * t * (3f - 2f * t);
        }

        // A continuous material response, not a rock-ID or formation-name switch.
        // Bedding contributes only where the sampled geological layer actually has it.
        internal static float CoastalSusceptibility(GeologyField.Sample rock)
        {
            var m = rock.Material;
            var bedding = rock.HasBedding
                ? .15d * m.BeddingIntensity * Math.Sin(rock.Dip * Math.PI / 180d)
                : 0d;
            return (float)Math.Clamp(.50d * (1d - m.Competence)
                + .30d * m.Weathering + .20d * m.Fracture + bedding, 0d, 1d);
        }

        private sealed class ConnectedTerrainSearch
        {
            private const double CONTEXT_RADIUS = 2000d;
            private const double NEAR_RADIUS = 600d;
            private const int MAX_WINDOW_SAMPLES = 262144;

            private readonly AlignedHeightfields _source;
            private readonly byte[] _classes;
            private readonly int _rx, _rz, _width, _depth;
            private readonly double[] _distance, _weight;
            private readonly int[] _visited, _queue;
            private readonly Dictionary<int, Vector2> _cache = new();
            private int _stamp;

            public ConnectedTerrainSearch(AlignedHeightfields source, byte[] classes)
            {
                _source = source;
                _classes = classes;
                _rx = (int)Math.Min(source.Width - 1d,
                    Math.Ceiling(CONTEXT_RADIUS / source.SpacingX));
                _rz = (int)Math.Min(source.Depth - 1d,
                    Math.Ceiling(CONTEXT_RADIUS / source.SpacingZ));
                _width = checked(2 * _rx + 1);
                _depth = checked(2 * _rz + 1);
                var count = (long)_width * _depth;
                if (count > MAX_WINDOW_SAMPLES)
                    throw new InvalidDataException(
                        "Coastal context search exceeds the supported native-grid window size.");
                var size = (int)count;
                _distance = new double[size];
                _weight = new double[size];
                _visited = new int[size];
                _queue = new int[size];

                for (var i = 0; i < size; i++)
                {
                    var dx = (i % _width - _rx) * source.SpacingX;
                    var dz = (i / _width - _rz) * source.SpacingZ;
                    var d = Math.Sqrt(dx * dx + dz * dz);
                    _distance[i] = d;
                    var taper = Math.Max(0d, 1d - d / CONTEXT_RADIUS);
                    _weight[i] = taper * taper;
                }
            }

            // X: distance-weighted broad flatness; Y: nearshore flatness.
            public Vector2 Measure(int land)
            {
                if (_cache.TryGetValue(land, out var cached)) return cached;
                if (_classes[land] != CoastlineConditionedFields.LAND)
                    throw new InvalidDataException("Coastal context must start on land.");

                var w = _source.Width;
                var h = _source.Depth;
                var originX = land % w;
                var originZ = land / w;
                var initial = _source.GetElevation(originX, originZ);
                var centre = _rz * _width + _rx;
                var stamp = ++_stamp;
                var head = 0;
                var tail = 1;
                _visited[centre] = stamp;
                _queue[0] = centre;

                double flat = 0d, total = 0d, nearFlat = 0d;
                var nearCount = 0;

                void Visit(int index)
                {
                    if (_visited[index] == stamp) return;
                    _visited[index] = stamp;
                    if (_distance[index] > CONTEXT_RADIUS) return;
                    var x = originX + index % _width - _rx;
                    var z = originZ + index / _width - _rz;
                    if ((uint)x >= (uint)w || (uint)z >= (uint)h
                        || _classes[z * w + x] != CoastlineConditionedFields.LAND)
                        return;
                    _queue[tail++] = index;
                }

                while (head < tail)
                {
                    var index = _queue[head++];
                    var localX = index % _width;
                    var localZ = index / _width;
                    var x = originX + localX - _rx;
                    var z = originZ + localZ - _rz;
                    var rise = Mathf.Max(0f, _source.GetElevation(x, z) - initial);
                    var weight = _weight[index];

                    // Approximate 8 m source quantisation: one increment is
                    // tolerated; several increments of rise are contrary evidence.
                    flat += weight * (1f - Smooth(rise, 8f, 30f));
                    total += weight;
                    if (_distance[index] <= NEAR_RADIUS)
                    {
                        nearFlat += 1f - Smooth(rise, 8f, 25f);
                        nearCount++;
                    }

                    if (localX > 0) Visit(index - 1);
                    if (localX + 1 < _width) Visit(index + 1);
                    if (localZ > 0) Visit(index - _width);
                    if (localZ + 1 < _depth) Visit(index + _width);
                }

                // The centre contributes positive weight and belongs to both
                // domains. Denominators cannot be zero for a valid land start.
                var result = new Vector2((float)(flat / total),
                    (float)(nearFlat / nearCount));
                _cache.Add(land, result);
                return result;
            }
        }

        private readonly struct Ray
        {
            public readonly double Length;
            public readonly float Relief, Gradient;

            public Ray(double length, float relief, float gradient)
            {
                Length = length;
                Relief = relief;
                Gradient = gradient;
            }
        }

        // Traverse actual grid cells in physical coordinates. Stop at the first
        // opposite-class cell rather than sampling terrain across a channel.
        // A ray leaving the map through ocean is considered open to its limit.
        private Ray TraceRay(int start, double dx, double dz, double limit, byte type)
        {
            var w = Source.Width;
            var h = Source.Depth;
            var x = start % w;
            var z = start / w;
            var stepX = Math.Sign(dx);
            var stepZ = Math.Sign(dz);
            var tx = stepX == 0 ? double.PositiveInfinity : Source.SpacingX / Math.Abs(dx);
            var tz = stepZ == 0 ? double.PositiveInfinity : Source.SpacingZ / Math.Abs(dz);
            var nextX = tx * 0.5d;
            var nextZ = tz * 0.5d;
            var travelled = 0d;
            var initial = type == CoastlineConditionedFields.LAND ? Source.GetElevation(x, z) : 0f;
            var min = initial;
            var max = initial;
            while (travelled < limit)
            {
                if ((uint)x >= (uint)w || (uint)z >= (uint)h)
                {
                    if (type == CoastlineConditionedFields.OCEAN) travelled = limit;
                    break;
                }
                if (_classes[z * w + x] != type) break;
                if (type == CoastlineConditionedFields.LAND)
                {
                    var height = Source.GetElevation(x, z);
                    min = Mathf.Min(min, height);
                    max = Mathf.Max(max, height);
                }
                var next = Math.Min(nextX, nextZ);
                if (next >= limit) { travelled = limit; break; }
                travelled = next;
                // Exact corner: require both orthogonal intermediate cells to
                // match before entering the diagonal cell.
                if (Math.Abs(nextX - nextZ) <= 1e-8)
                {
                    var nx = x + stepX;
                    var nz = z + stepZ;
                    if ((uint)nx >= (uint)w || (uint)nz >= (uint)h)
                    {
                        if (type == CoastlineConditionedFields.OCEAN) travelled = limit;
                        break;
                    }
                    if (_classes[z * w + nx] != type || _classes[nz * w + x] != type) break;
                    x = nx; z = nz; nextX += tx; nextZ += tz;
                }
                else if (nextX < nextZ) { x += stepX; nextX += tx; }
                else { z += stepZ; nextZ += tz; }
            }
            return new Ray(travelled, max - min,
                (float)(Math.Max(0f, max - initial) / Math.Max(100d, travelled)));
        }

        private struct Signals
        {
            // Height above sea, uphill gradient, relief, open-water fetch.
            public Vector4 Metrics;
            public float LandReach;
            public float GeologyWeakness;
            // Distance-weighted broad and nearshore flatness.
            public Vector2 Flatness;
        }

        private Signals Measure(int id, float sea, ConnectedTerrainSearch terrain, GeologyField geology)
        {
            var n = _nodes[id];
            var ocean = IsOcean(_classes, n.A) ? n.A : n.B;
            var land = ocean == n.A ? n.B : n.A;
            var w = Source.Width;
            var lx = land % w;
            var lz = land / w;
            var dx = (lx - ocean % w) * Source.SpacingX;
            var dz = (lz - ocean / w) * Source.SpacingZ;
            var length = Math.Sqrt(dx * dx + dz * dz);
            dx /= length; dz /= length;

            var gradient = 0f;
            var relief = 0f;
            var fetch = 0f;
            var reach = 0f;
            // Five deterministic fan directions, +/-45 degrees around each
            // side of the crossing normal. Land rays stop at water.
            for (var k = -2; k <= 2; k++)
            {
                var t = k * 0.5d;
                var norm = Math.Sqrt(1d + t * t);
                var rx = (dx - t * dz) / norm;
                var rz = (dz + t * dx) / norm;
                var inland = TraceRay(land, rx, rz, 600d, CoastlineConditionedFields.LAND);
                var seaward = TraceRay(ocean, -rx, -rz, 1500d, CoastlineConditionedFields.OCEAN);
                gradient += inland.Gradient;
                relief += inland.Relief;
                reach += (float)inland.Length;
                fetch += (float)seaward.Length;
            }
            var landHeight = Source.GetElevation(lx, lz);
            var worldX = Source.MinX + lx * Source.SpacingX;
            var worldZ = Source.MinZ + lz * Source.SpacingZ;
            if (!geology.TrySampleAt(worldX, landHeight - 1d, worldZ, out var rock))
                throw new InvalidDataException("Saved geology does not cover the coastal land sample.");
            var geologicalWeakness = CoastalSusceptibility(rock);
            return new Signals
            {
                Metrics = new Vector4(Mathf.Max(0f, Source.GetElevation(lx, lz) - sea),
                    gradient / 5f, relief / 5f, fetch / 5f),
                LandReach = reach / 5f,
                Flatness = terrain.Measure(land),
                GeologyWeakness = geologicalWeakness
            };
        }

        private Signals SmoothAlongPath(int id, Signals[] raw)
        {
            var n = _nodes[id];
            var chain = _chains[n.Chain];
            var radius = chain.Closed ? Math.Min(400d, chain.Length * 0.5d) : 400d;
            var sum = raw[id].Metrics;
            var reach = raw[id].LandReach;
            var geologicalWeakness = raw[id].GeologyWeakness;
            var flatness = raw[id].Flatness;
            var weight = 1f;
            if (radius <= 0d) return raw[id];

            for (var side = 0; side < 2; side++)
            {
                var previous = id;
                var current = side == 0 ? n.N0 : n.N1;
                var distance = 0d;
                while (current >= 0 && current != id)
                {
                    distance += Length(Source, _nodes[previous], _nodes[current]);
                    if (distance >= radius) break;
                    var a = 1f - Smooth((float)distance, 0f, (float)radius);
                    sum += raw[current].Metrics * a;
                    reach += raw[current].LandReach * a;
                    geologicalWeakness += raw[current].GeologyWeakness * a;
                    flatness += raw[current].Flatness * a;
                    weight += a;
                    var node = _nodes[current];
                    var next = node.N0 != previous ? node.N0 : node.N1;
                    previous = current; current = next;
                }
            }
            return new Signals
            {
                Metrics = sum / weight,
                LandReach = reach / weight,
                Flatness = flatness / weight,
                GeologyWeakness = geologicalWeakness / weight
            };
        }

        private static Vector4 Classify(Signals s, CoastalProfile baseline, CoastalPreferenceField preferences, double x, double z, out byte kind)
        {
            var v = s.Metrics;
            var steep = Mathf.Max(Smooth(v.x, 30f, 120f),
                Mathf.Max(Smooth(v.y, 0.18f, 0.5f), Smooth(v.z, 80f, 240f)));
            var low = (1f - steep) * (1f - Smooth(v.x, 8f, 40f))
                * (1f - Smooth(v.y, 0.03f, 0.12f)) * (1f - Smooth(v.z, 20f, 80f));
            // Low-relief character requires broad AND nearshore flatness.
            // A narrow flat strip beside hills is not sufficient evidence.
            low *= Smooth(s.Flatness.x, 0.65f, 0.9f)
                * Smooth(s.Flatness.y, 0.7f, 0.95f);
            var shelter = 1f - Smooth(v.w, 300f, 1200f);
            var confidence = Mathf.Max(Smooth(s.LandReach, 100f, 300f), Smooth(v.x, 20f, 80f));
            var fallback = 1f - confidence;
            var sandy = confidence * low * (1f - shelter);
            var rocky = confidence * Mathf.Max(0f, 1f - steep - low);
            var cliff = confidence * steep * (1f - shelter);
            var wetland = confidence * low * shelter;
            var inlet = confidence * steep * shelter;

            // Weak rock makes a persistent steep cliff less likely.
            // Do not infer sand or wetland sediment from sandstone or weak shale.
            var weakness = Smooth(s.GeologyWeakness, .25f, .85f);
            var cliffRetreat = .40f * weakness * cliff;
            cliff -= cliffRetreat;
            rocky += cliffRetreat * (1f - shelter);
            inlet += cliffRetreat * shelter;

            if (preferences != null)
            {
                var a = preferences.Sample(x, z, 1);
                var b = preferences.Sample(x, z, 2);
                var c = preferences.Sample(x, z, 3);
                var d = preferences.Sample(x, z, 4);
                var e = preferences.Sample(x, z, 5);
                var total = a + b + c + d + e;
                if (total > 0f)
                {
                    const float MAX_AUTHORED_INFLUENCE = 0.85f;
                    var strength = Mathf.Max(Mathf.Max(a, b), Mathf.Max(c, Mathf.Max(d, e)));
                    var authored = MAX_AUTHORED_INFLUENCE * strength;
                    var automatic = 1f - authored;
                    var scale = authored / total;

                    fallback *= automatic;
                    sandy = sandy * automatic + a * scale;
                    rocky = rocky * automatic + b * scale;
                    cliff = cliff * automatic + c * scale;
                    wetland = wetland * automatic + d * scale;
                    inlet = inlet * automatic + e * scale;
                }
            }

            kind = 0;
            var best = fallback;
            if (sandy > best) { kind = 1; best = sandy; }
            if (rocky > best) { kind = 2; best = rocky; }
            if (cliff > best) { kind = 3; best = cliff; }
            if (wetland > best) { kind = 4; best = wetland; }
            if (inlet > best) kind = 5;

            return baseline.Values * fallback + CoastalProfile.Sandy.Values * sandy
                + CoastalProfile.Rocky.Values * rocky + CoastalProfile.Cliff.Values * cliff
                + CoastalProfile.Wetland.Values * wetland + CoastalProfile.Inlet.Values * inlet;
        }

        private int[] CountStretches(byte[] kinds)
        {
            var counts = new int[KIND_COUNT];
            var visited = new bool[_nodes.Length];
            var stack = new int[_nodes.Length];
            for (var start = 0; start < _nodes.Length; start++)
            {
                if (visited[start]) continue;
                var kind = kinds[start];
                counts[kind]++;
                var count = 0;
                visited[start] = true;
                stack[count++] = start;
                while (count > 0)
                {
                    var node = _nodes[stack[--count]];
                    for (var side = 0; side < 2; side++)
                    {
                        var j = side == 0 ? node.N0 : node.N1;
                        if (j < 0 || visited[j] || kinds[j] != kind) continue;
                        visited[j] = true;
                        stack[count++] = j;
                    }
                }
            }
            return counts;
        }

        internal AutomaticPlan Analyse(float sea, CoastalProfile baseline, GeologyField geology,
            CoastalPreferenceField preferences = null)
        {
            var raw = new Signals[_nodes.Length];
            var values = new Vector4[_nodes.Length];
            var kinds = new byte[_nodes.Length];
            var terrain = new ConnectedTerrainSearch(Source, _classes);
            for (var i = 0; i < _nodes.Length; i++)
            {
                if ((i & 255) == 0)
                    CoastlineConditionedFields.Progress("Measuring coastal relief and shelter", 0.3f * i / _nodes.Length);
                raw[i] = Measure(i, sea, terrain, geology);
            }
            for (var i = 0; i < _nodes.Length; i++)
            {
                if ((i & 255) == 0)
                    CoastlineConditionedFields.Progress("Classifying connected coastal stretches", 0.3f + 0.1f * i / _nodes.Length);
                values[i] = Classify(SmoothAlongPath(i, raw), baseline, preferences,
                    Source.MinX + X(Source, _nodes[i]), Source.MinZ + Z(Source, _nodes[i]), out kinds[i]);
            }
            return new AutomaticPlan(values, kinds, CountStretches(kinds));
        }

        /// <summary>Gets the display colour for a dominant coastal character.</summary>
        public static Color32 KindColour(int kind) => kind switch
        {
            1 => new Color32(238, 210, 146, 255), // Sandy-like
            2 => new Color32(166, 166, 172, 255), // Rocky
            3 => new Color32(210, 123, 80, 255),  // Steep
            4 => new Color32(97, 190, 128, 255),  // Sheltered lowland
            5 => new Color32(97, 157, 224, 255),  // Steep inlet
            _ => new Color32(230, 230, 230, 255)  // Fallback
        };

        /// <summary>Creates a native-grid overlay of the applied dominant classifications.</summary>
        public Color32[] CreateOverlay(AutomaticPlan plan)
        {
            var pixels = new Color32[_classes.Length];
            for (var i = 0; i < _nodes.Length; i++)
            {
                var color = KindColour(plan.Kinds[i]);
                var n = _nodes[i];
                pixels[n.A] = color; pixels[n.B] = color;
            }
            return pixels;
        }

        private struct WeightedProfile
        {
            public Vector4 Sum;
            public float Weight, InletWeight;
        }

        // Zero-padded sliding box, normalized by full kernel width. Use double
        // running sums to avoid accumulated subtraction drift. Two box passes per
        // axis produce a tent-like continuous weighting, not a nearest-seed label.
        private static void BoxAxis(WeightedProfile[] source, WeightedProfile[] destination,
            int w, int h, int radius, bool alongX)
        {
            var n = alongX ? w : h;
            var lines = alongX ? h : w;
            var stride = alongX ? 1 : w;
            radius = Math.Min(radius, n - 1);
            var scale = 1d / (2d * radius + 1d);
            for (var line = 0; line < lines; line++)
            {
                var start = alongX ? line * w : line;
                double a = 0, b = 0, c = 0, d = 0, weight = 0, inlet = 0;
                void Add(int j, double sign)
                {
                    var p = source[start + j * stride];
                    a += sign * p.Sum.x; b += sign * p.Sum.y;
                    c += sign * p.Sum.z; d += sign * p.Sum.w;
                    weight += sign * p.Weight;
                    inlet += sign * p.InletWeight;
                }
                for (var j = 0; j <= radius; j++) Add(j, 1d);
                for (var j = 0; j < n; j++)
                {
                    destination[start + j * stride] = weight <= 1e-12d ? default : new WeightedProfile
                    {
                        Sum = new Vector4((float)(a * scale), (float)(b * scale),
                            (float)(c * scale), (float)(d * scale)),
                        Weight = (float)(weight * scale),
                        InletWeight = (float)(inlet * scale)
                    };
                    var remove = j - radius;
                    var add = j + radius + 1;
                    if (remove >= 0) Add(remove, -1d);
                    if (add < n) Add(add, 1d);
                }
            }
        }

        internal Vector4[] Extend(CoastalProfile baseline, AutomaticPlan plan,
            float[] distance, double[] inletWeights)
        {
            var w = Source.Width;
            var h = Source.Depth;
            var count = _classes.Length;
            Array.Clear(inletWeights, 0, count);
            var first = new WeightedProfile[count];
            var second = new WeightedProfile[count];
            var result = new Vector4[count];
            var radii = new[] { 192d, 768d, 3072d };
            var halfCell = (float)(0.5d * Math.Max(Source.SpacingX, Source.SpacingZ));
            for (var scale = 0; scale < radii.Length; scale++)
            {
                CoastlineConditionedFields.Progress("Blending coastal profiles at scale " + (scale + 1), 0.4f + 0.4f * scale / 3f);
                Array.Clear(first, 0, count);
                for (var i = 0; i < _nodes.Length; i++)
                {
                    var n = _nodes[i];
                    first[n.A].Sum += plan.Values[i]; first[n.A].Weight += 1f;
                    first[n.B].Sum += plan.Values[i]; first[n.B].Weight += 1f;
                    if (plan.Kinds[i] == 5)
                    {
                        first[n.A].InletWeight += 1f;
                        first[n.B].InletWeight += 1f;
                    }
                }
                var rx = (int)Math.Min(w - 1d, Math.Ceiling(radii[scale] / Source.SpacingX));
                var rz = (int)Math.Min(h - 1d, Math.Ceiling(radii[scale] / Source.SpacingZ));
                BoxAxis(first, second, w, h, rx, true);
                BoxAxis(second, first, w, h, rx, true);
                BoxAxis(first, second, w, h, rz, false);
                BoxAxis(second, first, w, h, rz, false);

                const float prior = 1e-6f;
                for (var i = 0; i < count; i++)
                {
                    var d = Mathf.Max(0f, Mathf.Abs(distance[i]) - halfCell);
                    var mid = Smooth(d, 96f, 288f);
                    var far = Smooth(d, 512f, 1024f);
                    var mix = scale == 0 ? 1f - mid : scale == 1 ? mid * (1f - far) : mid * far;
                    if (mix <= 0f) continue;
                    var sample = first[i];
                    var v = (sample.Sum + baseline.Values * prior) / (sample.Weight + prior);
                    result[i] += v * mix;
                    inletWeights[i] += sample.InletWeight
                        / (sample.Weight + prior) * mix;
                }
            }
            return result;
        }
    }
}
