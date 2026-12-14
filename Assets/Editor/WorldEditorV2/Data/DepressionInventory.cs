using System;
using System.Diagnostics;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>Read-only review inventory of the applied drainage depressions.</summary>
    internal sealed class DepressionInventory
    {
        internal const int WATER_SEARCH_METRES = 256;
        internal const int MAX_RECORDS = 1000000;
        internal const double MINOR_AREA = 4096d;
        internal const float MINOR_DEPTH = 2f;
        internal const double SMALL_CONTEXT_AREA = 10000d;
        internal const double SUBSTANTIAL_AREA = 100000d;
        internal const float SUBSTANTIAL_DEPTH = 5f;
        internal const double STEEP_ANGLE = 35d;
        private static readonly double STEEP_GRADIENT = Math.Tan(STEEP_ANGLE * Math.PI / 180d);

        internal enum ReviewKind { Minor, CoastalOrCliff, SubstantialBasin, Other }

        internal sealed class Entry
        {
            internal readonly int ID;
            internal readonly DrainageFields.DepressionRecord Depression;
            internal RectInt Bounds { get; private set; }
            internal double Volume { get; private set; }
            internal uint MaxMemberArea { get; private set; }
            internal int OceanSteps { get; private set; } = int.MaxValue;
            internal int LakeSteps { get; private set; } = int.MaxValue;
            internal double MaxGradient { get; private set; }
            internal int Count { get; private set; }
            internal uint Units { get; private set; }
            internal float MaximumDepth { get; private set; }

            internal Entry(int id, DrainageFields.DepressionRecord depression)
            {
                ID = id;
                Depression = depression;
            }

            internal void Add(int x, int z, float depth, uint units, uint accumulation,
                double unitArea, int ocean, int lake, double gradient)
            {
                Bounds = Count == 0 ? new RectInt(x, z, 1, 1)
                    : new RectInt(Math.Min(x, Bounds.xMin), Math.Min(z, Bounds.yMin),
                        Math.Max(x + 1, Bounds.xMax) - Math.Min(x, Bounds.xMin),
                        Math.Max(z + 1, Bounds.yMax) - Math.Min(z, Bounds.yMin));
                Count++;
                Units = checked(Units + units);
                MaximumDepth = Math.Max(MaximumDepth, depth);
                Volume += depth * units * unitArea;
                MaxMemberArea = Math.Max(MaxMemberArea, accumulation);
                OceanSteps = Math.Min(OceanSteps, ocean);
                LakeSteps = Math.Min(LakeSteps, lake);
                MaxGradient = Math.Max(MaxGradient, gradient);
            }

            internal double Area(DrainageFields input) => input.AreaSquareMetres(Depression.AreaUnits);
            internal double MeanDepth(DrainageFields input) => Volume / Area(input);
            internal double SlopeDegrees => Math.Atan(MaxGradient) * 180d / Math.PI;
            internal bool NearOcean(int spacing) => OceanSteps <= WATER_SEARCH_METRES / spacing;
            internal bool NearLake(int spacing) => LakeSteps <= WATER_SEARCH_METRES / spacing;
            internal bool Steep => MaxGradient >= STEEP_GRADIENT;

            internal ReviewKind Review(DrainageFields input)
            {
                var area = Area(input);
                // Review buckets, not geological decisions. A small pit
                // with coastal/steep context merits that review first.
                if (area <= SMALL_CONTEXT_AREA && (NearOcean(input.Input.Spacing) || Steep))
                    return ReviewKind.CoastalOrCliff;
                if (area <= MINOR_AREA && Depression.MaxDepth <= MINOR_DEPTH) return ReviewKind.Minor;
                if (area >= SUBSTANTIAL_AREA && Depression.MaxDepth >= SUBSTANTIAL_DEPTH)
                    return ReviewKind.SubstantialBasin;
                return ReviewKind.Other;
            }

            internal void Write(BinaryWriter writer)
            {
                writer.Write(Bounds.x);
                writer.Write(Bounds.y);
                writer.Write(Bounds.width);
                writer.Write(Bounds.height);
                writer.Write(Volume);
                writer.Write(MaxMemberArea);
                writer.Write(OceanSteps);
                writer.Write(LakeSteps);
                writer.Write(MaxGradient);
                writer.Write(Count);
                writer.Write(Units);
                writer.Write(MaximumDepth);
            }

            internal void Read(BinaryReader reader)
            {
                Bounds = new RectInt(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32());
                Volume = reader.ReadDouble();
                MaxMemberArea = reader.ReadUInt32();
                OceanSteps = reader.ReadInt32();
                LakeSteps = reader.ReadInt32();
                MaxGradient = reader.ReadDouble();
                Count = reader.ReadInt32();
                Units = reader.ReadUInt32();
                MaximumDepth = reader.ReadSingle();
            }

            internal void Validate(DrainageFields input)
            {
                var grid = input.Input;
                if (Count != Depression.Samples || Units != Depression.AreaUnits
                    || Count <= 0 || Units == 0 || MaximumDepth != Depression.MaxDepth
                    || Bounds.x < 0 || Bounds.y < 0 || Bounds.width <= 0 || Bounds.height <= 0
                    || (long)Bounds.x + Bounds.width > grid.Width || (long)Bounds.y + Bounds.height > grid.Depth
                    || !Bounds.Contains(new Vector2Int(Depression.Root % grid.Width, Depression.Root / grid.Width))
                    || !Bounds.Contains(new Vector2Int(Depression.Spill % grid.Width, Depression.Spill / grid.Width))
                    || !double.IsFinite(Volume) || Volume <= 0d
                    || Volume > Area(input) * Depression.MaxDepth * (1d + 1e-10d)
                    || MaxMemberArea == 0 || MaxMemberArea > input.MaxAreaUnits
                    || !double.IsFinite(MaxGradient) || MaxGradient < 0d
                    || !ValidDistance(OceanSteps, grid.Spacing) || !ValidDistance(LakeSteps, grid.Spacing))
                    throw new InvalidDataException($"Invalid inventory record {ID}.");
            }

            private static bool ValidDistance(int value, int spacing)
                => value == int.MaxValue || value > 0 && value <= WATER_SEARCH_METRES / spacing;
        }

        private readonly Entry[] _entries;
        internal DrainageFields Input { get; }
        internal int Count => _entries.Length;
        internal double Seconds { get; }
        internal Entry Get(int id) => _entries[id - 1];

        private DepressionInventory(DrainageFields input, Entry[] entries, double seconds)
        {
            Input = input;
            _entries = entries;
            Seconds = seconds;
        }

        private static void Progress(string message, double fraction)
        {
            if (EditorUtility.DisplayCancelableProgressBar("Depression inventory", message, Mathf.Clamp01((float)fraction)))
                throw new OperationCanceledException("Depression inventory canceled.");
        }

        private static Entry[] Entries(DrainageFields input)
        {
            if (input.DepressionCount < 0 || input.DepressionCount > MAX_RECORDS)
                throw new InvalidOperationException("Inventory admits up to one million depression records.");
            var records = input.ReadDepressions();
            var entries = new Entry[records.Length];
            for (var i = 0; i < entries.Length; i++) entries[i] = new Entry(i + 1, records[i]);
            return entries;
        }

        // Exact truncated Manhattan distance to the chosen water SAMPLE
        // class, ignoring terrain as a barrier. This is proximity only,
        // not flow distance or distance to a continuous shoreline.
        private static void WaterDistance(byte[] types, int w, int d, byte target, int limit, int[] distance)
        {
            var far = limit + 1;
            for (var i = 0; i < types.Length; i++) distance[i] = types[i] == target ? 0 : far;
            for (var z = 0; z < d; z++)
                for (var x = 0; x < w; x++)
                {
                    var i = z * w + x;
                    if (x != 0) distance[i] = Math.Min(distance[i], distance[i - 1] + 1);
                    if (z != 0) distance[i] = Math.Min(distance[i], distance[i - w] + 1);
                }
            for (var z = d - 1; z >= 0; z--)
                for (var x = w - 1; x >= 0; x--)
                {
                    var i = z * w + x;
                    if (x + 1 < w) distance[i] = Math.Min(distance[i], distance[i + 1] + 1);
                    if (z + 1 < d) distance[i] = Math.Min(distance[i], distance[i + w] + 1);
                }
        }

        private static int Within(int steps, int limit) => steps <= limit ? steps : int.MaxValue;

        private static double Gradient(float[] h, byte[] types, int w, int d, int x, int z, int spacing)
        {
            var i = z * w + x;
            var max = 0d;
            void Edge(int j)
            {
                if (types[j] == CoastlineConditionedFields.LAND)
                    max = Math.Max(max, Math.Abs((double)h[i] - h[j]) / spacing);
            }
            if (x > 0) Edge(i - 1);
            if (x + 1 < w) Edge(i + 1);
            if (z > 0) Edge(i - w);
            if (z + 1 < d) Edge(i + w);
            return max;
        }

        private static uint LocalUnits(int x, int z, int w, int d)
            => (uint)((x == 0 || x == w - 1 ? 1 : 2) * (z == 0 || z == d - 1 ? 1 : 2));

        internal static DepressionInventory Build(DrainageFields input)
        {
            var watch = Stopwatch.StartNew();
            var entries = Entries(input);
            var grid = input.Input;
            const int BLOCK = ResampledHeightfields.BLOCK_SIZE;
            var limit = WATER_SEARCH_METRES / grid.Spacing;
            var halo = Math.Max(1, limit);
            var unitArea = grid.Spacing * (double)grid.Spacing / 4d;
            float[] filled = null, depth = null, heights = null;
            byte[] direction = null, types = null;
            uint[] area = null;
            int[] catchment = null, labels = null, ocean = null, lake = null;
            var total = (long)grid.BlocksX * grid.BlocksZ;

            for (var bz = 0; bz < grid.BlocksZ; bz++)
                for (var bx = 0; bx < grid.BlocksX; bx++)
                {
                    Progress($"Inspect block {bx + 1}, {bz + 1}", ((long)bz * grid.BlocksX + bx) / (double)total);
                    var x = bx * BLOCK;
                    var z = bz * BLOCK;
                    var bw = Math.Min(BLOCK, grid.Width - x);
                    var bd = Math.Min(BLOCK, grid.Depth - z);
                    var count = checked(bw * bd);
                    if (labels == null || labels.Length != count)
                    {
                        filled = new float[count];
                        depth = new float[count];
                        direction = new byte[count];
                        area = new uint[count];
                        catchment = new int[count];
                        labels = new int[count];
                    }
                    input.ReadBlock(bx, bz, filled, depth, direction, area, catchment, labels);
                    var any = false;
                    for (var i = 0; i < count; i++)
                        if (labels[i] != 0) { any = true; break; }
                    if (!any) continue;

                    var x0 = Math.Max(0, x - halo);
                    var z0 = Math.Max(0, z - halo);
                    var rw = Math.Min(grid.Width, x + bw + halo) - x0;
                    var rd = Math.Min(grid.Depth, z + bd + halo) - z0;
                    var length = checked(rw * rd);
                    if (length > ResampledHeightfields.MAX_READ_SAMPLES)
                        throw new InvalidOperationException("Inventory halo exceeds region admission.");
                    if (heights == null || heights.Length != length)
                    {
                        heights = new float[length];
                        types = new byte[length];
                        ocean = new int[length];
                        lake = new int[length];
                    }
                    grid.ReadRegion(x0, z0, rw, rd, heights, types);
                    WaterDistance(types, rw, rd, CoastlineConditionedFields.OCEAN, limit, ocean);
                    WaterDistance(types, rw, rd, CoastlineConditionedFields.INLAND_WATER, limit, lake);

                    for (var row = 0; row < bd; row++)
                        for (var col = 0; col < bw; col++)
                        {
                            var i = row * bw + col;
                            var id = labels[i];
                            if (id == 0) continue;
                            if ((uint)(id - 1) >= (uint)entries.Length || !float.IsFinite(depth[i]) || depth[i] <= 0f)
                                throw new InvalidDataException("Invalid depression membership.");
                            var gx = x + col;
                            var gz = z + row;
                            var lx = gx - x0;
                            var lz = gz - z0;
                            var j = lz * rw + lx;
                            if (types[j] != CoastlineConditionedFields.LAND)
                                throw new InvalidDataException("Depression contains excluded water.");
                            entries[id - 1].Add(gx, gz, depth[i], LocalUnits(gx, gz, grid.Width, grid.Depth),
                                area[i], unitArea, Within(ocean[j], limit), Within(lake[j], limit),
                                Gradient(heights, types, rw, rd, lx, lz, grid.Spacing));
                        }
                }

            ValidateTotals(input, entries);
            return new DepressionInventory(input, entries, watch.Elapsed.TotalSeconds);
        }

        private static void ValidateTotals(DrainageFields input, Entry[] entries)
        {
            long count = 0;
            var volume = 0d;
            foreach (var e in entries)
            {
                e.Validate(input);
                count += e.Count;
                volume += e.Volume;
            }
            if (count != input.RaisedSamples
                || Math.Abs(volume - input.FillVolume) > Math.Max(0.01d, input.FillVolume * 1e-8d))
                throw new InvalidDataException("Inventory totals differ from applied drainage.");
        }

        internal void WriteCheckpoint(BinaryWriter writer)
        {
            writer.Write(Count);
            writer.Write(Seconds);
            foreach (var e in _entries) e.Write(writer);
        }

        internal static DepressionInventory ReadCheckpoint(DrainageFields input, BinaryReader reader)
        {
            var count = reader.ReadInt32();
            var seconds = reader.ReadDouble();
            if (count != input.DepressionCount || count < 0 || count > MAX_RECORDS
                || !double.IsFinite(seconds) || seconds < 0d)
                throw new InvalidDataException("Inventory does not match applied drainage.");
            var entries = Entries(input);
            foreach (var e in entries) e.Read(reader);
            ValidateTotals(input, entries);
            return new DepressionInventory(input, entries, seconds);
        }

        internal static string ReviewName(ReviewKind kind) => kind switch
        {
            ReviewKind.Minor => "Minor pit review",
            ReviewKind.CoastalOrCliff => "Coastal / steep review",
            ReviewKind.SubstantialBasin => "Substantial basin review",
            _ => "Other drainage review"
        };
    }
}
