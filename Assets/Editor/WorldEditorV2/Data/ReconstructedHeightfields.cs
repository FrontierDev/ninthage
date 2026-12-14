using System;
using System.IO;
using UnityEditor;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>Stores the smooth native-grid geographical foundation before resampling.</summary>
    public sealed class ReconstructedHeightfields
    {
        private const int MAX_SAMPLES = 4194304;
        private const byte LAND = CoastlineConditionedFields.LAND;
        private const byte UNKNOWN_DISTANCE = byte.MaxValue;
        private const int PROTECTION_RADIUS = 12;
        private readonly float[] _elevation;

        /// <summary>Gets the exact applied dequantisation input.</summary>
        public DequantisedHeightfields Input { get; }
        /// <summary>Gets the original aligned source.</summary>
        public AlignedHeightfields Source => Input.Source;
        /// <summary>Gets the applied fine smoothing standard deviation in metres.</summary>
        public float Scale { get; }
        /// <summary>Gets the applied reconstruction strength.</summary>
        public float Strength { get; }
        /// <summary>Gets the applied absolute elevation correction limit in metres.</summary>
        public float CorrectionLimit { get; }
        /// <summary>Gets the number of protected land samples.</summary>
        public int ProtectedLandSamples { get; }
        /// <summary>Gets the number of modified land samples.</summary>
        public int ModifiedLandSamples { get; }
        /// <summary>Gets the number of land candidates limited by the correction cap.</summary>
        public int LimitedLandSamples { get; }
        /// <summary>Gets the signed mean correction over all land.</summary>
        public double MeanCorrection { get; }
        /// <summary>Gets the RMS correction over all land.</summary>
        public double RMSCorrection { get; }
        /// <summary>Gets the maximum absolute stored correction.</summary>
        public float MaxCorrection { get; }
        /// <summary>Gets the maximum input land elevation.</summary>
        public float InputLandPeak { get; }
        /// <summary>Gets the maximum reconstructed land elevation.</summary>
        public float OutputLandPeak { get; }
        /// <summary>Gets the input RMS native-grid second elevation difference in metres.</summary>
        public double RoughnessBefore { get; }
        /// <summary>Gets the output RMS native-grid second elevation difference in metres.</summary>
        public double RoughnessAfter { get; }
        /// <summary>Gets the land-sample-weighted RMS of mean corrections in 4 km blocks.</summary>
        public double EnvelopeRMS { get; }
        /// <summary>Gets the largest absolute mean correction in a 4 km block.</summary>
        public double EnvelopeMax { get; }
        /// <summary>Gets the minimum output bed elevation.</summary>
        public float MinElevation { get; }
        /// <summary>Gets the maximum output bed elevation.</summary>
        public float MaxElevation { get; }

        private ReconstructedHeightfields(DequantisedHeightfields input, float[] elevation,
            float scale, float strength, float correctionLimit, int protectedLand, int modified,
            int limited, double mean, double rms, float maxCorrection, float inputPeak, float outputPeak,
            double roughnessBefore, double roughnessAfter, double envelopeRms, double envelopeMax,
            float min, float max)
        {
            Input = input;
            _elevation = elevation;
            Scale = scale;
            Strength = strength;
            CorrectionLimit = correctionLimit;
            ProtectedLandSamples = protectedLand;
            ModifiedLandSamples = modified;
            LimitedLandSamples = limited;
            MeanCorrection = mean;
            RMSCorrection = rms;
            MaxCorrection = maxCorrection;
            InputLandPeak = inputPeak;
            OutputLandPeak = outputPeak;
            RoughnessBefore = roughnessBefore;
            RoughnessAfter = roughnessAfter;
            EnvelopeRMS = envelopeRms;
            EnvelopeMax = envelopeMax;
            MinElevation = min;
            MaxElevation = max;
        }

        internal void WriteCheckpoint(BinaryWriter writer)
        {
            WorldPipelineCheckpoints.WriteFloats(writer, _elevation);
            writer.Write(Scale);
            writer.Write(Strength);
            writer.Write(CorrectionLimit);
            writer.Write(ProtectedLandSamples);
            writer.Write(ModifiedLandSamples);
            writer.Write(LimitedLandSamples);
            writer.Write(MeanCorrection);
            writer.Write(RMSCorrection);
            writer.Write(MaxCorrection);
            writer.Write(InputLandPeak);
            writer.Write(OutputLandPeak);
            writer.Write(RoughnessBefore);
            writer.Write(RoughnessAfter);
            writer.Write(EnvelopeRMS);
            writer.Write(EnvelopeMax);
            writer.Write(MinElevation);
            writer.Write(MaxElevation);
        }

        internal static ReconstructedHeightfields ReadCheckpoint(DequantisedHeightfields input, BinaryReader reader)
        {
            var count = checked(input.Source.Width * input.Source.Depth);
            if (count > MAX_SAMPLES) throw new InvalidDataException("Checkpoint grid exceeds native limit.");
            return new ReconstructedHeightfields(input, WorldPipelineCheckpoints.ReadFloats(reader, count), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadDouble(), reader.ReadDouble(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble(), reader.ReadSingle(), reader.ReadSingle());
        }

        /// <summary>Gets the reconstructed elevation at the canonical native-grid coordinate.</summary>
        public float GetElevation(int x, int z)
        {
            if ((uint)x >= (uint)Source.Width || (uint)z >= (uint)Source.Depth)
                throw new ArgumentOutOfRangeException(nameof(x));
            return _elevation[z * Source.Width + x];
        }

        /// <summary>Gets the original applied water classification.</summary>
        public byte GetWaterClass(int x, int z) => Input.GetWaterClass(x, z);

        private static void Progress(string message, float fraction)
        {
            if (EditorUtility.DisplayCancelableProgressBar("Elevation reconstruction", message, fraction))
                throw new OperationCanceledException("Elevation reconstruction canceled.");
        }

        private static double Smooth01(double t)
        {
            t = Math.Clamp(t, 0d, 1d);
            return t * t * (3d - 2d * t);
        }

        // Three centred uniform box passes have variance r*(r+1) samples squared.
        // Choose the closest achievable integer radius by standard deviation.
        private static int Radius(double sigma, double spacing, int length)
        {
            var target = sigma / spacing;
            var exact = (Math.Sqrt(1d + 4d * target * target) - 1d) * 0.5d;
            if (exact >= length - 1d) return length - 1;
            var a = (int)Math.Floor(exact);
            var b = a + 1;
            return target - Math.Sqrt((double)a * (a + 1))
                <= Math.Sqrt((double)b * (b + 1)) - target ? a : b;
        }

        private static void Visit(byte[] distance, int[] queue, ref int tail, int i, byte next)
        {
            if (distance[i] != UNKNOWN_DISTANCE) return;
            distance[i] = next;
            queue[tail++] = i;
        }

        private static void TraceProtection(byte[] distance, int[] queue, int tail, int width, int depth)
        {
            var head = 0;
            while (head < tail)
            {
                if ((head & 16383) == 0)
                    Progress("Feathering protected terrain", 0.05f + 0.10f * head / distance.Length);
                var i = queue[head++];
                if (distance[i] >= PROTECTION_RADIUS) continue;
                var next = (byte)(distance[i] + 1);
                var x = i % width;
                var z = i / width;
                if (x > 0) Visit(distance, queue, ref tail, i - 1, next);
                if (x + 1 < width) Visit(distance, queue, ref tail, i + 1, next);
                if (z > 0) Visit(distance, queue, ref tail, i - width, next);
                if (z + 1 < depth) Visit(distance, queue, ref tail, i + width, next);
            }
        }

        // Each contiguous land run is filtered independently. No sample across
        // a water gap contributes directly to a run, and no padding is invented.
        private static void BoxAxis(float[] input, float[] output, byte[] types,
            int width, int depth, int radius, bool alongX, float start, float duration)
        {
            var length = alongX ? width : depth;
            var lines = alongX ? depth : width;
            var stride = alongX ? 1 : width;
            for (var line = 0; line < lines; line++)
            {
                if ((line & 31) == 0)
                    Progress(alongX ? "Smoothing east-west" : "Smoothing north-south",
                        start + duration * line / lines);
                var origin = alongX ? line * width : line;
                var position = 0;
                while (position < length)
                {
                    var i = origin + position * stride;
                    if (types[i] != LAND)
                    {
                        output[i] = input[i];
                        position++;
                        continue;
                    }
                    var first = position;
                    while (position < length && types[origin + position * stride] == LAND)
                        position++;
                    var last = position - 1;
                    var left = first;
                    var right = Math.Min(last, first + radius);
                    double sum = 0d;
                    for (var j = left; j <= right; j++)
                        sum += input[origin + j * stride];
                    for (var j = first; j <= last; j++)
                    {
                        output[origin + j * stride] = (float)(sum / (right - left + 1));
                        var nextLeft = Math.Max(first, j + 1 - radius);
                        var nextRight = Math.Min(last, j + 1 + radius);
                        while (left < nextLeft && left <= right)
                            sum -= input[origin + left++ * stride];
                        while (right < nextRight)
                            sum += input[origin + ++right * stride];
                    }
                }
            }
        }

        private static void Filter(float[] first, float[] second, byte[] types,
            AlignedHeightfields source, double sigma, float start, float duration)
        {
            var rx = Radius(sigma, source.SpacingX, source.Width);
            var rz = Radius(sigma, source.SpacingZ, source.Depth);
            var pass = duration / 6f;
            // Each pair writes the result back to first; three pairs, no extra buffers.
            for (var i = 0; i < 3; i++)
            {
                BoxAxis(first, second, types, source.Width, source.Depth, rx, true,
                    start + (2 * i) * pass, pass);
                BoxAxis(second, first, types, source.Width, source.Depth, rz, false,
                    start + (2 * i + 1) * pass, pass);
            }
        }

        /// <summary>Builds a smooth base without modifying any preceding operation.</summary>
        public static ReconstructedHeightfields Build(DequantisedHeightfields input,
            float scale, float strength, float correctionLimit)
        {
            if (input == null) throw new ArgumentNullException(nameof(input));
            if (!float.IsFinite(scale) || scale < 100f || scale > 800f
                || !float.IsFinite(strength) || strength < 0f || strength > 1f
                || !float.IsFinite(correctionLimit) || correctionLimit < 25f || correctionLimit > 300f)
                throw new ArgumentException("Invalid elevation reconstruction settings.");

            var source = input.Source;
            var coast = input.Input;
            var width = source.Width;
            var depth = source.Depth;
            if (width > 16384 || depth > 16384 || (long)width * depth > MAX_SAMPLES)
                throw new InvalidDataException("Elevation reconstruction supports at most 4,194,304 samples and 16,384 per axis.");
            if (!double.IsFinite(source.SpacingX) || !double.IsFinite(source.SpacingZ)
                || source.SpacingX <= 0d || source.SpacingZ <= 0d)
                throw new InvalidDataException("Invalid native sample spacing.");

            try
            {
                var count = checked(width * depth);
                var types = new byte[count];
                var distance = new byte[count];
                Array.Fill(distance, UNKNOWN_DISTANCE);
                var queue = new int[count];
                var first = new float[count];
                var second = new float[count];
                var elevation = new float[count];
                var tail = 0;
                var sea = coast.Applied.Sea;
                var inputPeak = float.NegativeInfinity;
                for (var z = 0; z < depth; z++)
                {
                    if ((z & 31) == 0) Progress("Preparing applied dequantised input", 0.05f * z / depth);
                    for (var x = 0; x < width; x++)
                    {
                        var i = z * width + x;
                        var type = input.GetWaterClass(x, z);
                        var value = input.GetElevation(x, z);
                        types[i] = type;
                        first[i] = value;
                        if (type == LAND) inputPeak = Math.Max(inputPeak, value);
                        // Preserve all water, existing low land, and every actual
                        // coastline modification, even if located far inland.
                        if (type == LAND && value > sea
                            && source.GetElevation(x, z) == coast.GetElevation(x, z))
                            continue;
                        distance[i] = 0;
                        queue[tail++] = i;
                    }
                }
                TraceProtection(distance, queue, tail, width, depth);

                if (strength > 0f)
                {
                    Filter(first, second, types, source, scale, 0.15f, 0.25f);
                    Array.Copy(first, elevation, count);
                    // Both scales independently filter the SAME dequantised input.
                    for (var z = 0; z < depth; z++)
                    {
                        if ((z & 31) == 0) Progress("Restoring input for broad smoothing", 0.40f + 0.05f * z / depth);
                        for (var x = 0; x < width; x++)
                            first[z * width + x] = input.GetElevation(x, z);
                    }
                    Filter(first, second, types, source, 3d * scale, 0.45f, 0.25f);
                }

                var protectedLand = 0;
                var modified = 0;
                var limited = 0;
                double sum = 0d, sumSquared = 0d;
                var maxCorrection = 0f;
                var min = float.PositiveInfinity;
                var max = float.NegativeInfinity;
                var outputPeak = float.NegativeInfinity;
                for (var z = 0; z < depth; z++)
                {
                    if ((z & 31) == 0) Progress("Blending the reconstructed base", 0.70f + 0.15f * z / depth);
                    for (var x = 0; x < width; x++)
                    {
                        var i = z * width + x;
                        var original = input.GetElevation(x, z);
                        var value = original;
                        if (types[i] == LAND)
                        {
                            if (distance[i] <= 2)
                                protectedLand++;
                            else if (strength > 0f)
                            {
                                var weight = strength * Smooth01(((double)distance[i] - 2d) / 10d);
                                var target = 0.75d * elevation[i] + 0.25d * first[i];
                                var requested = weight * (target - original);
                                if (Math.Abs(requested) > correctionLimit) limited++;
                                var delta = Math.Clamp(requested, -correctionLimit, correctionLimit);
                                // Land originally above sea remains above sea. For
                                // values very close to sea do not raise the input floor.
                                var floor = Math.Min((double)original, (double)sea + 0.01d);
                                var candidate = (float)Math.Max(floor, original + delta);
                                if (float.IsFinite(candidate) && candidate > sea
                                    && Math.Abs((double)candidate - original) <= correctionLimit + 0.001d)
                                    value = candidate;
                            }
                            var correction = (double)value - original;
                            if (value != original) modified++;
                            sum += correction;
                            sumSquared += correction * correction;
                            maxCorrection = Math.Max(maxCorrection, (float)Math.Abs(correction));
                            outputPeak = Math.Max(outputPeak, value);
                        }
                        elevation[i] = value;
                        min = Math.Min(min, value);
                        max = Math.Max(max, value);
                    }
                }

                // Metric only: retain all valid cardinal land triples, including
                // protected terrain. No normalisation by physical spacing here.
                double roughBefore = 0d, roughAfter = 0d;
                long triples = 0;
                for (var z = 0; z < depth; z++)
                {
                    if ((z & 31) == 0) Progress("Measuring native terrain roughness", 0.85f + 0.08f * z / depth);
                    for (var x = 0; x < width; x++)
                    {
                        var i = z * width + x;
                        if (types[i] != LAND) continue;
                        var original = (double)input.GetElevation(x, z);
                        var value = (double)elevation[i];
                        if (x > 0 && x + 1 < width && types[i - 1] == LAND && types[i + 1] == LAND)
                        {
                            var a = input.GetElevation(x - 1, z) + (double)input.GetElevation(x + 1, z) - 2d * original;
                            var b = elevation[i - 1] + (double)elevation[i + 1] - 2d * value;
                            roughBefore += a * a;
                            roughAfter += b * b;
                            triples++;
                        }
                        if (z > 0 && z + 1 < depth && types[i - width] == LAND && types[i + width] == LAND)
                        {
                            var a = input.GetElevation(x, z - 1) + (double)input.GetElevation(x, z + 1) - 2d * original;
                            var b = elevation[i - width] + (double)elevation[i + width] - 2d * value;
                            roughBefore += a * a;
                            roughAfter += b * b;
                            triples++;
                        }
                    }
                }

                // Approximate 4 km blocks, anchored at source minimum X/Z.
                // Each sample belongs to exactly one block; weight each block
                // by its land count, not the number of raster cells or blocks.
                var blockX = (int)Math.Clamp(Math.Round(4000d / source.SpacingX), 1d, width);
                var blockZ = (int)Math.Clamp(Math.Round(4000d / source.SpacingZ), 1d, depth);
                double envelopeSquared = 0d, envelopeMax = 0d;
                for (var bz = 0; bz < depth; bz += blockZ)
                {
                    Progress("Measuring geographical envelope", 0.93f + 0.07f * bz / depth);
                    for (var bx = 0; bx < width; bx += blockX)
                    {
                        var land = 0;
                        double correction = 0d;
                        for (var z = bz; z < Math.Min(depth, bz + blockZ); z++)
                            for (var x = bx; x < Math.Min(width, bx + blockX); x++)
                            {
                                var i = z * width + x;
                                if (types[i] != LAND) continue;
                                correction += (double)elevation[i] - input.GetElevation(x, z);
                                land++;
                            }
                        if (land == 0) continue;
                        var mean = correction / land;
                        envelopeSquared += land * mean * mean;
                        envelopeMax = Math.Max(envelopeMax, Math.Abs(mean));
                    }
                }

                Progress("Completing elevation reconstruction", 1f);
                return new ReconstructedHeightfields(input, elevation, scale, strength, correctionLimit,
                    protectedLand, modified, limited, sum / source.LandSamples,
                    Math.Sqrt(sumSquared / source.LandSamples), maxCorrection, inputPeak, outputPeak,
                    triples == 0 ? 0d : Math.Sqrt(roughBefore / triples),
                    triples == 0 ? 0d : Math.Sqrt(roughAfter / triples),
                    Math.Sqrt(envelopeSquared / source.LandSamples), envelopeMax, min, max);
            }
            finally { EditorUtility.ClearProgressBar(); }
        }
    }
}
