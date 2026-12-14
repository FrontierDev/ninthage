using System;
using System.IO;
using UnityEditor;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>Stores an immutable native-grid dequantisation result.</summary>
    public sealed class DequantisedHeightfields
    {
        private const int MAX_SAMPLES = 4194304;
        private const byte UNKNOWN_DISTANCE = byte.MaxValue;
        private const byte LAND = CoastlineConditionedFields.LAND;
        private static readonly int[] FIT_RADII = { 2, 4, 8 };
        private readonly float[] _elevation;

        /// <summary>Gets the exact applied coastline input.</summary>
        public CoastlineConditionedFields Input { get; }
        /// <summary>Gets the original aligned source.</summary>
        public AlignedHeightfields Source => Input.Source;
        /// <summary>Gets the applied correction strength.</summary>
        public float Strength { get; }
        /// <summary>Gets the compatible elevation lattice interval in metres.</summary>
        public double QuantisationInterval { get; }
        /// <summary>Gets the number of occupied original lattice levels.</summary>
        public int OccupiedLevels { get; }
        /// <summary>Gets the number of land samples whose stored elevation changed.</summary>
        public int ModifiedLandSamples { get; }
        /// <summary>Gets the signed mean correction over all land samples.</summary>
        public double MeanCorrection { get; }
        /// <summary>Gets the RMS correction over all land samples.</summary>
        public double RMSCorrection { get; }
        /// <summary>Gets the largest absolute stored correction.</summary>
        public float MaxCorrection { get; }
        /// <summary>Gets the number of land samples excluded by explicit guards.</summary>
        public int ProtectedLandSamples { get; }
        /// <summary>Gets the original equal cardinal land-pair count within 0.01 m.</summary>
        public long EqualPairsBefore { get; }
        /// <summary>Gets the reconstructed equal cardinal land-pair count within 0.01 m.</summary>
        public long EqualPairsAfter { get; }
        /// <summary>Gets the minimum output bed elevation.</summary>
        public float MinElevation { get; }
        /// <summary>Gets the maximum output bed elevation.</summary>
        public float MaxElevation { get; }

        private DequantisedHeightfields(CoastlineConditionedFields input, float[] elevation,
            float strength, double interval, int occupied, int modified, int protectedLand,
            double mean, double rms, float maxCorrection, long before, long after, float min, float max)
        {
            Input = input;
            _elevation = elevation;
            Strength = strength;
            QuantisationInterval = interval;
            OccupiedLevels = occupied;
            ModifiedLandSamples = modified;
            ProtectedLandSamples = protectedLand;
            MeanCorrection = mean;
            RMSCorrection = rms;
            MaxCorrection = maxCorrection;
            EqualPairsBefore = before;
            EqualPairsAfter = after;
            MinElevation = min;
            MaxElevation = max;
        }

        internal void WriteCheckpoint(BinaryWriter writer)
        {
            WorldPipelineCheckpoints.WriteFloats(writer, _elevation);
            writer.Write(Strength);
            writer.Write(QuantisationInterval);
            writer.Write(OccupiedLevels);
            writer.Write(ModifiedLandSamples);
            writer.Write(ProtectedLandSamples);
            writer.Write(MeanCorrection);
            writer.Write(RMSCorrection);
            writer.Write(MaxCorrection);
            writer.Write(EqualPairsBefore);
            writer.Write(EqualPairsAfter);
            writer.Write(MinElevation);
            writer.Write(MaxElevation);
        }

        internal static DequantisedHeightfields ReadCheckpoint(CoastlineConditionedFields input, BinaryReader reader)
        {
            var count = checked(input.Source.Width * input.Source.Depth);
            if (count > MAX_SAMPLES) throw new InvalidDataException("Checkpoint grid exceeds native limit.");
            return new DequantisedHeightfields(input, WorldPipelineCheckpoints.ReadFloats(reader, count), reader.ReadSingle(), reader.ReadDouble(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadDouble(), reader.ReadDouble(), reader.ReadSingle(), reader.ReadInt64(), reader.ReadInt64(), reader.ReadSingle(), reader.ReadSingle());
        }

        /// <summary>Gets the reconstructed elevation at the canonical lattice coordinate.</summary>
        public float GetElevation(int x, int z)
        {
            if ((uint)x >= (uint)Source.Width || (uint)z >= (uint)Source.Depth)
                throw new ArgumentOutOfRangeException(nameof(x));
            return _elevation[z * Source.Width + x];
        }

        /// <summary>Gets the unchanged coastline water classification.</summary>
        public byte GetWaterClass(int x, int z) => Input.GetWaterClass(x, z);

        private static void Progress(string message, float fraction)
        {
            if (EditorUtility.DisplayCancelableProgressBar("Dequantisation", message, fraction))
                throw new OperationCanceledException("Dequantisation canceled.");
        }

        private static double Smooth01(double t)
        {
            t = Math.Clamp(t, 0d, 1d);
            return t * t * (3d - 2d * t);
        }

        private static bool IsBoundary(byte[] levels, byte[] types, int i, int j, int sign)
            => types[j] == LAND && sign * (levels[j] - levels[i]) > 0;

        private static void VisitWater(byte[] distance, int[] queue, ref int tail, int j, byte next)
        {
            if (distance[j] != UNKNOWN_DISTANCE) return;
            distance[j] = next;
            queue[tail++] = j;
        }

        private static void FillWaterDistance(byte[] types, byte[] distance, int[] queue,
            int width, int depth)
        {
            Array.Fill(distance, UNKNOWN_DISTANCE);
            var head = 0;
            var tail = 0;
            for (var z = 0; z < depth; z++)
            {
                if ((z & 31) == 0) Progress("Finding water samples", 0.10f + 0.04f * z / depth);
                for (var x = 0; x < width; x++)
                {
                    var i = z * width + x;
                    if (types[i] == LAND) continue;
                    distance[i] = 0;
                    queue[tail++] = i;
                }
            }

            while (head < tail)
            {
                if ((head & 16383) == 0)
                    Progress("Measuring distance from water", 0.14f + 0.06f * head / distance.Length);
                var i = queue[head++];
                if (distance[i] >= 21) continue;
                var next = (byte)(distance[i] + 1);
                var x = i % width;
                var z = i / width;
                if (x > 0) VisitWater(distance, queue, ref tail, i - 1, next);
                if (x + 1 < width) VisitWater(distance, queue, ref tail, i + 1, next);
                if (z > 0) VisitWater(distance, queue, ref tail, i - width, next);
                if (z + 1 < depth) VisitWater(distance, queue, ref tail, i + width, next);
            }
        }

        private static void VisitTerrace(byte[] levels, byte[] types, byte[] distance,
            int[] queue, ref int tail, int j, byte level, byte next)
        {
            if (distance[j] != UNKNOWN_DISTANCE || types[j] != LAND || levels[j] != level) return;
            distance[j] = next;
            queue[tail++] = j;
        }

        private static void FillTerraceDistance(byte[] levels, byte[] types, byte[] distance,
            int[] queue, int width, int depth, int sign)
        {
            Array.Fill(distance, UNKNOWN_DISTANCE);
            var head = 0;
            var tail = 0;
            var start = sign < 0 ? 0.20f : 0.35f;
            var label = sign < 0 ? "lower" : "higher";
            for (var z = 0; z < depth; z++)
            {
                if ((z & 31) == 0) Progress("Finding " + label + " terrace edges", start + 0.05f * z / depth);
                for (var x = 0; x < width; x++)
                {
                    var i = z * width + x;
                    if (types[i] != LAND) continue;
                    if (!(x > 0 && IsBoundary(levels, types, i, i - 1, sign))
                        && !(x + 1 < width && IsBoundary(levels, types, i, i + 1, sign))
                        && !(z > 0 && IsBoundary(levels, types, i, i - width, sign))
                        && !(z + 1 < depth && IsBoundary(levels, types, i, i + width, sign)))
                        continue;
                    distance[i] = 0;
                    queue[tail++] = i;
                }
            }

            while (head < tail)
            {
                if ((head & 16383) == 0)
                    Progress("Tracing " + label + " terrace edges", start + 0.05f + 0.10f * head / distance.Length);
                var i = queue[head++];
                if (distance[i] >= 24) continue;
                var next = (byte)(distance[i] + 1);
                var level = levels[i];
                var x = i % width;
                var z = i / width;
                if (x > 0) VisitTerrace(levels, types, distance, queue, ref tail, i - 1, level, next);
                if (x + 1 < width) VisitTerrace(levels, types, distance, queue, ref tail, i + 1, level, next);
                if (z > 0) VisitTerrace(levels, types, distance, queue, ref tail, i - width, level, next);
                if (z + 1 < depth) VisitTerrace(levels, types, distance, queue, ref tail, i + width, level, next);
            }
        }

        private static void Fit(byte[] levels, byte[] types, int width,
            int x, int z, int radius, out double confidence, out double mean)
        {
            confidence = 0d;
            mean = 0d;
            double sum = 0d, sumSquared = 0d, momentX = 0d, momentZ = 0d;
            var side = 2 * radius + 1;
            var n = side * side;
            var moment = (double)n * radius * (radius + 1) / 3d;
            for (var dz = -radius; dz <= radius; dz++)
                for (var dx = -radius; dx <= radius; dx++)
                {
                    var j = (z + dz) * width + x + dx;
                    if (types[j] != LAND) return;
                    var value = (double)levels[j];
                    sum += value;
                    sumSquared += value * value;
                    momentX += dx * value;
                    momentZ += dz * value;
                }

            mean = sum / n;
            var gradient = Math.Sqrt(momentX * momentX + momentZ * momentZ) / moment;
            var residual = Math.Sqrt(Math.Max(0d, (sumSquared - sum * sum / n
                - (momentX * momentX + momentZ * momentZ) / moment) / n));
            confidence = (1d - Smooth01((residual - 0.30d) / 0.40d))
                * Smooth01((gradient - 0.03d) / 0.09d)
                * (1d - Smooth01((gradient - 0.8d) / 0.8d));
        }

        /// <summary>Builds a bounded reconstruction without mutating its input.</summary>
        public static DequantisedHeightfields Build(CoastlineConditionedFields input,
            WorldAuthoringDefinition definition, float strength)
        {
            if (input == null) throw new ArgumentNullException(nameof(input));
            if (definition == null) throw new ArgumentNullException(nameof(definition));
            if (!float.IsFinite(strength) || strength < 0f || strength > 1f)
                throw new ArgumentException("Correction strength must be between zero and one.", nameof(strength));

            var source = input.Source;
            var width = source.Width;
            var depth = source.Depth;
            if (width > 16384 || depth > 16384 || (long)width * depth > MAX_SAMPLES)
                throw new InvalidDataException("Dequantisation supports at most 4,194,304 samples and 16,384 per axis.");
            if (definition.SourceWidth != width || definition.SourceHeight != depth
                || definition.MinX != source.MinX || definition.MinZ != source.MinZ
                || definition.Width / (width - 1d) != source.SpacingX
                || definition.Depth / (depth - 1d) != source.SpacingZ)
                throw new ArgumentException("The source definition does not match the coastline input.", nameof(definition));

            var interval = ((double)definition.MaxHeight - definition.MinHeight) / 255d;
            if (!double.IsFinite(interval) || interval <= 0d)
                throw new InvalidDataException("Invalid configured elevation range.");

            try
            {
                var count = checked(width * depth);
                var levels = new byte[count];
                var types = new byte[count];
                var elevation = new float[count];
                var occupied = new bool[256];
                var occupiedCount = 0;
                for (var z = 0; z < depth; z++)
                {
                    if ((z & 31) == 0) Progress("Measuring original elevation lattice", 0.10f * z / depth);
                    for (var x = 0; x < width; x++)
                    {
                        var i = z * width + x;
                        var normalized = (source.GetElevation(x, z) - (double)definition.MinHeight) / interval;
                        var code = (int)Math.Round(normalized);
                        if ((uint)code > 255u || Math.Abs(normalized - code) > 0.0002d)
                            throw new InvalidDataException("Source is not compatible with an 8-bit elevation lattice.");
                        levels[i] = (byte)code;
                        if (!occupied[code])
                        {
                            occupied[code] = true;
                            occupiedCount++;
                        }
                        types[i] = input.GetWaterClass(x, z);
                        elevation[i] = input.GetElevation(x, z);
                    }
                }

                var adjacentCodes = false;
                for (var i = 1; i < occupied.Length; i++)
                    if (occupied[i] && occupied[i - 1])
                    {
                        adjacentCodes = true;
                        break;
                    }
                if (!adjacentCodes)
                    throw new InvalidDataException("The source elevation interval is ambiguous: no consecutive occupied levels.");

                var nearWater = new byte[count];
                var lower = new byte[count];
                var higher = new byte[count];
                var queue = new int[count];
                FillWaterDistance(types, nearWater, queue, width, depth);
                FillTerraceDistance(levels, types, lower, queue, width, depth, -1);
                FillTerraceDistance(levels, types, higher, queue, width, depth, 1);

                var protectedLand = 0;
                var sea = input.Applied.Sea;
                for (var z = 0; z < depth; z++)
                {
                    if ((z & 31) == 0) Progress("Reconstructing eligible land slopes", 0.50f + 0.40f * z / depth);
                    for (var x = 0; x < width; x++)
                    {
                        var i = z * width + x;
                        if (types[i] != LAND) continue;
                        var original = elevation[i];
                        if (nearWater[i] <= 10 || levels[i] == 0
                            || lower[i] == UNKNOWN_DISTANCE || higher[i] == UNKNOWN_DISTANCE
                            || source.GetElevation(x, z) != original
                            || x < 8 || x >= width - 8 || z < 8 || z >= depth - 8)
                        {
                            protectedLand++;
                            continue;
                        }
                        if (strength == 0f) continue;
                        var span = (double)lower[i] + higher[i] + 1d;
                        var taper = (1d - Smooth01((span - 8d) / 16d))
                            * Smooth01(((double)nearWater[i] - 10d) / 10d);
                        var cap = 0.5d * taper;
                        if (cap <= 0d) continue;

                        var bestConfidence = 0d;
                        var bestMean = (double)levels[i];
                        foreach (var radius in FIT_RADII)
                        {
                            Fit(levels, types, width, x, z, radius, out var confidence, out var mean);
                            if (confidence <= bestConfidence) continue;
                            bestConfidence = confidence;
                            bestMean = mean;
                        }
                        var correction = interval * strength * bestConfidence
                            * Math.Clamp(bestMean - levels[i], -cap, cap);
                        var value = (float)(original + correction);
                        // Preserve the applied sea-side classification and the bounded correction.
                        // Reject a representable value if float rounding exceeds the allowed cap.
                        if (float.IsFinite(value) && (value <= sea) == (original <= sea)
                            && Math.Abs((double)value - original) <= interval * 0.5d * strength + 0.001d)
                            elevation[i] = value;
                    }
                }

                var modified = 0;
                double sum = 0d, sumSquared = 0d;
                var maxCorrection = 0f;
                var min = float.PositiveInfinity;
                var max = float.NegativeInfinity;
                long before = 0, after = 0;
                for (var z = 0; z < depth; z++)
                {
                    if ((z & 31) == 0) Progress("Measuring applied reconstruction", 0.90f + 0.10f * z / depth);
                    for (var x = 0; x < width; x++)
                    {
                        var i = z * width + x;
                        var value = elevation[i];
                        min = Math.Min(min, value);
                        max = Math.Max(max, value);
                        if (types[i] != LAND) continue;
                        var original = input.GetElevation(x, z);
                        var correction = (double)value - original;
                        if (value != original) modified++;
                        sum += correction;
                        sumSquared += correction * correction;
                        maxCorrection = Math.Max(maxCorrection, (float)Math.Abs(correction));

                        if (x + 1 < width && types[i + 1] == LAND)
                        {
                            if (Math.Abs((double)original - input.GetElevation(x + 1, z)) < 0.01d) before++;
                            if (Math.Abs((double)value - elevation[i + 1]) < 0.01d) after++;
                        }
                        if (z + 1 < depth && types[i + width] == LAND)
                        {
                            if (Math.Abs((double)original - input.GetElevation(x, z + 1)) < 0.01d) before++;
                            if (Math.Abs((double)value - elevation[i + width]) < 0.01d) after++;
                        }
                    }
                }
                Progress("Completing dequantisation", 1f);
                return new DequantisedHeightfields(input, elevation, strength, interval, occupiedCount,
                    modified, protectedLand, sum / source.LandSamples, Math.Sqrt(sumSquared / source.LandSamples),
                    maxCorrection, before, after, min, max);
            }
            finally { EditorUtility.ClearProgressBar(); }
        }
    }
}
