using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>Stores an immutable native-grid coastline conditioning result.</summary>
    public sealed class CoastlineConditionedFields
    {
        /// <summary>Ocean-connected water.</summary>
        public const byte OCEAN = 0;
        /// <summary>Land, exactly as imported.</summary>
        public const byte LAND = 1;
        /// <summary>Enclosed water whose surface elevation and outlet are unresolved.</summary>
        public const byte INLAND_WATER = 2;

        /// <summary>Defines the physical coastline conditioning parameters.</summary>
        public readonly struct Settings
        {
            /// <summary>Gets ocean surface elevation in metres.</summary>
            public float Sea { get; }
            /// <summary>Gets nearshore land freeboard in metres.</summary>
            public float Freeboard { get; }
            /// <summary>Gets inland blending width in metres.</summary>
            public float LandWidth { get; }
            /// <summary>Gets provisional maximum offshore depth in metres.</summary>
            public float OffshoreDepth { get; }
            /// <summary>Gets offshore transition width in metres.</summary>
            public float ShelfWidth { get; }
            /// <summary>Gets the common provisional open-ocean depth in metres.</summary>
            public float DeepOceanDepth { get; }

            /// <summary>Creates a coastline parameter snapshot.</summary>
            public Settings(float sea, float freeboard, float landWidth, float offshoreDepth, float shelfWidth, float deepOceanDepth)
            {
                Sea = sea; Freeboard = freeboard; LandWidth = landWidth;
                OffshoreDepth = offshoreDepth; ShelfWidth = shelfWidth; DeepOceanDepth = deepOceanDepth;
            }

            internal void Validate()
            {
                if (!float.IsFinite(Sea) || Mathf.Abs(Sea) > 100000f
                    || !float.IsFinite(Freeboard) || Freeboard < 0f || Freeboard > 20f
                    || !float.IsFinite(LandWidth) || LandWidth < 64f || LandWidth > 2048f
                    || !float.IsFinite(OffshoreDepth) || OffshoreDepth < 0.5f || OffshoreDepth > 500f
                    || !float.IsFinite(ShelfWidth) || ShelfWidth < 64f
                    || ShelfWidth > CoastalProfile.MAX_SHELF_WIDTH
                    || !float.IsFinite(DeepOceanDepth) || DeepOceanDepth < 150f || DeepOceanDepth > 500f
                    || OffshoreDepth > DeepOceanDepth)
                    throw new ArgumentException("Invalid coastline parameters.");
            }
        }

        private readonly float[] _elevation, _distance, _lakeSurfaceLevel;
        private readonly byte[] _waterClass;

        /// <summary>Gets the exact aligned source of this result.</summary>
        public AlignedHeightfields Source { get; }
        /// <summary>Gets the applied parameters, not the current UI draft.</summary>
        public Settings Applied { get; }
        /// <summary>Gets the number of ocean-connected samples.</summary>
        public int OceanSamples { get; }
        /// <summary>Gets the number of enclosed-water samples.</summary>
        public int InlandWaterSamples { get; }
        /// <summary>Gets the number of raised land samples.</summary>
        public int RaisedLandSamples { get; }
        /// <summary>Gets the number of land samples still at or below sea.</summary>
        public int LowLandSamples { get; }
        /// <summary>Gets the maximum applied land uplift in metres.</summary>
        public float MaxLandUplift { get; }
        /// <summary>Gets the minimum conditioned bed elevation.</summary>
        public float MinElevation { get; }
        /// <summary>Gets the maximum conditioned bed elevation.</summary>
        public float MaxElevation { get; }

        /// <summary>Gets the automatic plan used by this result.</summary>
        public CoastlineProfiles.AutomaticPlan Plan { get; }
        /// <summary>Gets the number of applied connected character stretches.</summary>
        public int AppliedStretchCount => Plan.TotalStretches;
        /// <summary>Gets the shared offshore depth used to scale preview colour.</summary>
        public float PreviewDepth => Applied.DeepOceanDepth;

        private CoastlineConditionedFields(AlignedHeightfields source, Settings settings,
            float[] elevation, float[] distance, byte[] waterClass, int ocean, int inland,
            int raised, int low, float uplift, float min, float max, CoastlineProfiles.AutomaticPlan plan,
            float[] lakeSurfaceLevel)
        {
            Source = source; Applied = settings;
            _elevation = elevation; _distance = distance; _waterClass = waterClass;
            _lakeSurfaceLevel = lakeSurfaceLevel;
            OceanSamples = ocean; InlandWaterSamples = inland; RaisedLandSamples = raised;
            LowLandSamples = low; MaxLandUplift = uplift; MinElevation = min; MaxElevation = max;
            Plan = plan;
        }

        internal static void WriteSettings(BinaryWriter writer, Settings value)
        {
            writer.Write(value.Sea); writer.Write(value.Freeboard); writer.Write(value.LandWidth);
            writer.Write(value.OffshoreDepth); writer.Write(value.ShelfWidth); writer.Write(value.DeepOceanDepth);
        }

        internal static Settings ReadSettings(BinaryReader reader, bool validate = true)
        {
            var value = new Settings(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            if (validate) value.Validate();
            return value;
        }

        internal void WriteCheckpoint(BinaryWriter writer)
        {
            WriteSettings(writer, Applied);
            writer.Write(OceanSamples);
            writer.Write(InlandWaterSamples);
            writer.Write(RaisedLandSamples);
            writer.Write(LowLandSamples);
            writer.Write(MaxLandUplift);
            writer.Write(MinElevation);
            writer.Write(MaxElevation);
            WorldPipelineCheckpoints.WriteFloats(writer, _elevation); WorldPipelineCheckpoints.WriteFloats(writer, _distance);
            writer.Write(_waterClass); CoastlineProfiles.WritePlan(writer, Plan);
            WorldPipelineCheckpoints.WriteFloats(writer, _lakeSurfaceLevel);
        }

        internal static CoastlineConditionedFields ReadCheckpoint(AlignedHeightfields source, CoastlineProfiles profiles, BinaryReader reader)
        {
            var count = checked(source.Width * source.Depth); var settings = ReadSettings(reader);
            var ocean = reader.ReadInt32(); var inland = reader.ReadInt32(); var raised = reader.ReadInt32(); var low = reader.ReadInt32();
            var uplift = reader.ReadSingle(); var min = reader.ReadSingle(); var max = reader.ReadSingle();
            var elevation = WorldPipelineCheckpoints.ReadFloats(reader, count); var distance = WorldPipelineCheckpoints.ReadFloats(reader, count);
            var water = WorldPipelineCheckpoints.ReadBytes(reader, count); var plan = profiles.ReadPlan(reader);
            var lakeSurfaceLevel = WorldPipelineCheckpoints.ReadFloats(reader, count);
            for (var i = 0; i < count; i++)
            {
                if (water[i] == INLAND_WATER ? !float.IsFinite(lakeSurfaceLevel[i]) : lakeSurfaceLevel[i] != 0f)
                    throw new InvalidDataException("Invalid stored lake surface.");
            }
            return new CoastlineConditionedFields(source, settings, elevation, distance, water, ocean, inland, raised, low, uplift, min, max, plan, lakeSurfaceLevel);
        }

        private int Index(int x, int z)
        {
            if ((uint)x >= (uint)Source.Width || (uint)z >= (uint)Source.Depth)
                throw new ArgumentOutOfRangeException(nameof(x));
            return z * Source.Width + x;
        }

        /// <summary>Gets conditioned bed elevation in physical metres.</summary>
        public float GetElevation(int x, int z) => _elevation[Index(x, z)];

        /// <summary>Gets signed approximate distance to the ocean interface in metres.</summary>
        public float GetCoastalDistance(int x, int z) => _distance[Index(x, z)];

        /// <summary>Gets the preserved land or classified water type.</summary>
        public byte GetWaterClass(int x, int z) => _waterClass[Index(x, z)];

        /// <summary>Gets the single surface elevation assigned to the containing
        /// enclosed lake; NaN for ocean and land.</summary>
        public float GetLakeSurfaceLevel(int x, int z)
        {
            var i = Index(x, z);
            return _waterClass[i] == INLAND_WATER ? _lakeSurfaceLevel[i] : float.NaN;
        }

        /// <summary>Copies the three fields into distinct caller-owned buffers.</summary>
        public void CopyTo(float[] elevation, float[] distance, byte[] waterClass)
        {
            if (elevation == null || distance == null || waterClass == null
                || elevation.Length != _elevation.Length || distance.Length != _distance.Length
                || waterClass.Length != _waterClass.Length || ReferenceEquals(elevation, distance))
                throw new ArgumentException("Supply separate buffers matching the complete fields.");
            Array.Copy(_elevation, elevation, _elevation.Length);
            Array.Copy(_distance, distance, _distance.Length);
            Array.Copy(_waterClass, waterClass, _waterClass.Length);
        }

        internal static void Progress(string message, float fraction)
        {
            if (EditorUtility.DisplayCancelableProgressBar("Coastline conditioning", message, fraction))
                throw new OperationCanceledException("Coastline conditioning canceled.");
        }

        private static void EnqueueOcean(byte[] types, int[] queue, ref int tail, int i)
        {
            if (types[i] != INLAND_WATER) return;
            types[i] = OCEAN;
            queue[tail++] = i;
        }

        internal static int ClassifyOcean(AlignedHeightfields source, byte[] types)
        {
            var w = source.Width;
            var h = source.Depth;
            for (var z = 0; z < h; z++)
            {
                if ((z & 31) == 0) Progress("Classifying land and water", 0.1f * z / h);
                for (var x = 0; x < w; x++)
                    types[z * w + x] = source.GetLand(x, z) > 0.5f ? LAND : INLAND_WATER;
            }

            var queue = new int[types.Length];
            var head = 0;
            var tail = 0;
            for (var x = 0; x < w; x++)
            {
                EnqueueOcean(types, queue, ref tail, x);
                EnqueueOcean(types, queue, ref tail, (h - 1) * w + x);
            }
            for (var z = 1; z < h - 1; z++)
            {
                EnqueueOcean(types, queue, ref tail, z * w);
                EnqueueOcean(types, queue, ref tail, z * w + w - 1);
            }
            while (head < tail)
            {
                if ((head & 16383) == 0) Progress("Tracing ocean-connected water", 0.1f + 0.1f * head / types.Length);
                var i = queue[head++];
                var x = i % w;
                var z = i / w;
                if (x > 0) EnqueueOcean(types, queue, ref tail, i - 1);
                if (x + 1 < w) EnqueueOcean(types, queue, ref tail, i + 1);
                if (z > 0) EnqueueOcean(types, queue, ref tail, i - w);
                if (z + 1 < h) EnqueueOcean(types, queue, ref tail, i + w);
            }
            return tail;
        }

        // Lower envelope of parabolas: min_j(input[j] + spacing^2 * (i-j)^2).
        // Skip infinite sites, including entirely seedless lines. Intersections use
        // physical squared distances and double precision. No per-sample site search.
        internal static void TransformLine(double[] input, double[] output, int length, double spacing,
            int[] sites, double[] cuts)
        {
            var a = spacing * spacing;
            var k = -1;
            for (var q = 0; q < length; q++)
            {
                if (double.IsPositiveInfinity(input[q])) continue;
                var cut = double.NegativeInfinity;
                while (k >= 0)
                {
                    var v = sites[k];
                    cut = ((input[q] - input[v]) / a + (double)q * q - (double)v * v)
                        / (2d * (q - v));
                    if (cut > cuts[k]) break;
                    k--;
                }
                k++;
                sites[k] = q;
                cuts[k] = k == 0 ? double.NegativeInfinity : cut;
                cuts[k + 1] = double.PositiveInfinity;
            }
            if (k < 0)
            {
                for (var q = 0; q < length; q++)
                {
                    output[q] = double.PositiveInfinity;
                }
                return;
            }
            var envelope = 0;
            for (var q = 0; q < length; q++)
            {
                while (envelope < k && cuts[envelope + 1] < q) envelope++;
                var v = sites[envelope];
                var d = (double)q - v;
                output[q] = input[v] + a * d * d;
            }
        }

        private static void WriteDistances(AlignedHeightfields source, byte[] types, float[] distance,
            bool oceanSeeds, double[] work, double[] input, double[] output, int[] sites, double[] cuts)
        {
            var w = source.Width;
            var h = source.Depth;
            var start = oceanSeeds ? 0.2f : 0.5f;
            for (var z = 0; z < h; z++)
            {
                if ((z & 31) == 0) Progress("Coastal distance: X pass", start + 0.15f * z / h);
                var row = z * w;
                for (var x = 0; x < w; x++)
                    input[x] = ((types[row + x] == OCEAN) == oceanSeeds) ? 0d : double.PositiveInfinity;
                TransformLine(input, output, w, source.SpacingX, sites, cuts);
                Array.Copy(output, 0, work, row, w);
            }

            var half = 0.5d * Math.Min(source.SpacingX, source.SpacingZ);
            for (var x = 0; x < w; x++)
            {
                if ((x & 31) == 0) Progress("Coastal distance: Z pass", start + 0.15f + 0.15f * x / w);
                for (var z = 0; z < h; z++) input[z] = work[z * w + x];
                TransformLine(input, output, h, source.SpacingZ, sites, cuts);
                for (var z = 0; z < h; z++)
                {
                    var i = z * w + x;
                    if ((types[i] == OCEAN) == oceanSeeds) continue;
                    var value = (float)Math.Max(0d, Math.Sqrt(output[z]) - half);
                    if (!float.IsFinite(value)) throw new InvalidDataException("Invalid coastal distance.");
                    distance[i] = oceanSeeds ? value : -value;
                }
            }
        }

        private static float Smooth01(float t)
        {
            t = Mathf.Clamp01(t);
            return t * t * (3f - 2f * t);
        }

        // Metres from the real ocean shoreline, not from the first ocean sample.
        private static float OceanShorefaceDepth(float offshore, float localDepth, float width)
        {
            var swimWidth = Mathf.Min(10f, .25f * width);
            var dropWidth = Mathf.Min(50f, .75f * width);
            var swimDepth = Mathf.Min(2.5f, .25f * localDepth);
            var dropDepth = .65f * localDepth;
            if (offshore <= swimWidth)
                return swimDepth * offshore / swimWidth;
            if (offshore <= dropWidth)
                return Mathf.Lerp(swimDepth, dropDepth,
                    Smooth01((offshore - swimWidth) / (dropWidth - swimWidth)));
            return Mathf.Lerp(dropDepth, localDepth,
                Smooth01((offshore - dropWidth) / (width - dropWidth)));
        }

        // Work is the no-longer-used inlet-weight/distance scratch after the output loop.
        private static void CarveLakeBeds(AlignedHeightfields source, byte[] types,
            GeologyField geology, float[] elevation, float[] lakeSurfaceLevel,
            double[] work, double[] input, double[] output, int[] sites, double[] cuts)
        {
            var width = source.Width;
            var height = source.Depth;
            var count = elevation.Length;
            var halfCell = .5d * Math.Min(source.SpacingX, source.SpacingZ);

            // Squared physical distance to land, not to ocean or other lake cells.
            for (var z = 0; z < height; z++)
            {
                if ((z & 31) == 0) Progress("Lake shoreline distance X", .90f + .025f * z / height);
                var row = z * width;
                for (var x = 0; x < width; x++)
                    input[x] = types[row + x] == LAND ? 0d : double.PositiveInfinity;
                TransformLine(input, output, width, source.SpacingX, sites, cuts);
                Array.Copy(output, 0, work, row, width);
            }
            for (var x = 0; x < width; x++)
            {
                if ((x & 31) == 0) Progress("Lake shoreline distance Z", .925f + .025f * x / width);
                for (var z = 0; z < height; z++) input[z] = work[z * width + x];
                TransformLine(input, output, height, source.SpacingZ, sites, cuts);
                for (var z = 0; z < height; z++)
                {
                    var p = z * width + x;
                    if (types[p] == INLAND_WATER)
                        work[p] = Math.Max(0d, Math.Sqrt(output[z]) - halfCell);
                }
            }

            var visited = new byte[count];
            var queue = new int[count];
            for (var seed = 0; seed < count; seed++)
            {
                if (types[seed] != INLAND_WATER || visited[seed] != 0) continue;
                var head = 0;
                var tail = 1;
                queue[0] = seed;
                visited[seed] = 1;
                var lakeLevel = float.PositiveInfinity;
                var shoreMaximum = float.NegativeInfinity;
                var inradius = 0d;

                void Visit(int p)
                {
                    if (types[p] == LAND)
                    {
                        lakeLevel = Mathf.Min(lakeLevel, elevation[p]);
                        shoreMaximum = Mathf.Max(shoreMaximum, elevation[p]);
                    }
                    else if (types[p] == INLAND_WATER && visited[p] == 0)
                    {
                        visited[p] = 1;
                        queue[tail++] = p;
                    }
                }

                // Match ClassifyOcean's four-cardinal connected-water definition.
                while (head < tail)
                {
                    var p = queue[head++];
                    var x = p % width;
                    var z = p / width;
                    inradius = Math.Max(inradius, work[p]);
                    if (x > 0) Visit(p - 1);
                    if (x + 1 < width) Visit(p + 1);
                    if (z > 0) Visit(p - width);
                    if (z + 1 < height) Visit(p + width);
                }
                if (!float.IsFinite(lakeLevel) || !float.IsFinite(shoreMaximum)
                    || !double.IsFinite(inradius) || inradius <= 0d)
                    throw new InvalidDataException("Enclosed lake has no finite land shoreline or interior distance.");

                // The lowest conditioned shore is a conservative geometric surface estimate.
                var reliefWeight = Smooth01(Mathf.Clamp01((shoreMaximum - lakeLevel) / 150f));
                var radius = (float)inradius;
                var shallowDepth = Mathf.Min(30f, .05f * radius);
                var steepDepth = Mathf.Min(180f, .30f * radius);
                var maximumDepth = Mathf.Max(.5f, Mathf.Lerp(shallowDepth, steepDepth, reliefWeight));
                const float NEAR_DEPTH = .25f;
                for (var j = 0; j < tail; j++)
                {
                    var p = queue[j];
                    var x = p % width;
                    var z = p / width;
                    var t = Mathf.Clamp01((float)(work[p] / inradius));
                    var shaped = t;
                    if (t > 0f && t < 1f)
                    {
                        var provisional = Mathf.Lerp(NEAR_DEPTH, maximumDepth, Smooth01(t));
                        var worldX = source.MinX + x * source.SpacingX;
                        var worldZ = source.MinZ + z * source.SpacingZ;
                        var bedY = lakeLevel - provisional;
                        if (!geology.TrySampleAt(worldX, bedY - 4d, worldZ, out var below)
                            || !geology.TrySampleAt(worldX, bedY, worldZ, out var exposed)
                            || !geology.TrySampleAt(worldX, bedY + 4d, worldZ, out var above))
                            throw new InvalidDataException("Saved geology does not cover the lakebed.");
                        var weakness = .25f * CoastlineProfiles.CoastalSusceptibility(below)
                            + .50f * CoastlineProfiles.CoastalSusceptibility(exposed)
                            + .25f * CoastlineProfiles.CoastalSusceptibility(above);
                        var bias = .18f * (1f - 2f * weakness);
                        shaped = Mathf.Clamp01(t + bias * t * (1f - t));
                    }
                    var depth = Mathf.Lerp(NEAR_DEPTH, maximumDepth, Smooth01(shaped));
                    lakeSurfaceLevel[p] = lakeLevel;
                    elevation[p] = lakeLevel - depth;
                }
                Progress("Carving enclosed lake beds", .95f + .05f * seed / count);
            }
        }

        /// <summary>Builds a coastline-conditioned physical heightfield without modifying either source.</summary>
        internal static CoastlineConditionedFields Build(AlignedHeightfields source, Settings settings,
            CoastlineProfiles profiles, GeologyField geology, CoastalPreferenceField preferences = null)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            settings.Validate();
            if (profiles == null || profiles.Source != source)
                throw new ArgumentException("Identify coastlines for the current aligned source first.");
            if (preferences != null && preferences.Source != source)
                throw new ArgumentException("Coastal preferences belong to a different aligned source.");
            var rockDocument = geology?.Document;
            if (rockDocument == null || !rockDocument.HasRegions
                || rockDocument.MinX != source.MinX || rockDocument.MinZ != source.MinZ
                || Math.Abs(rockDocument.Width - source.SpacingX * (source.Width - 1d))
                    > Math.Max(1d, rockDocument.Width) * 1e-10d
                || Math.Abs(rockDocument.Depth - source.SpacingZ * (source.Depth - 1d))
                    > Math.Max(1d, rockDocument.Depth) * 1e-10d)
                throw new ArgumentException("Saved geology does not match the coastline source.", nameof(geology));
            var baseline = new CoastalProfile(settings.Freeboard, settings.LandWidth, settings.OffshoreDepth, settings.ShelfWidth);
            var w = source.Width;
            var h = source.Depth;
            var count = checked(w * h);
            if (w > 16384 || h > 16384 || count > 16777216)
                throw new InvalidDataException("Coastline conditioning supports at most 16384 samples per axis and 16,777,216 total.");
            if (!double.IsFinite(source.SpacingX) || !double.IsFinite(source.SpacingZ)
                || source.SpacingX <= 0d || source.SpacingZ <= 0d)
                throw new InvalidDataException("Invalid aligned sample spacing.");

            try
            {
                var types = profiles.CopyClasses();
                var ocean = profiles.OceanSamples;
                if (ocean == 0 || source.LandSamples == 0)
                    throw new InvalidDataException("An ocean-connected water body and land are required for coastline conditioning.");
                var inland = count - source.LandSamples - ocean;
                var distance = new float[count];
                var work = new double[count];
                var length = Math.Max(w, h);
                var input = new double[length];
                var output = new double[length];
                var sites = new int[length];
                var cuts = new double[length + 1];
                WriteDistances(source, types, distance, true, work, input, output, sites, cuts);
                WriteDistances(source, types, distance, false, work, input, output, sites, cuts);
                var plan = profiles.Analyse(settings.Sea, baseline, geology, preferences);
                var local = profiles.Extend(baseline, plan, distance, work);

                var elevation = new float[count];
                var lakeSurfaceLevel = new float[count];
                var min = float.PositiveInfinity;
                var max = float.NegativeInfinity;
                var maxUplift = 0f;
                var raised = 0;
                var low = 0;
                // The first adjacent land/ocean sample is fully within the nearshore band.
                var halfCell = (float)(0.5d * Math.Max(source.SpacingX, source.SpacingZ));
                for (var z = 0; z < h; z++)
                {
                    if ((z & 31) == 0) Progress("Conditioning coastal elevations", 0.8f + 0.1f * z / h);
                    for (var x = 0; x < w; x++)
                    {
                        var i = z * w + x;
                        var original = source.GetElevation(x, z);
                        var value = original;
                        var d = Mathf.Max(0f, Mathf.Abs(distance[i]) - halfCell);
                        var parameters = local[i];
                        if (types[i] == OCEAN)
                        {
                            // WriteDistances already removed half a native cell.
                            var offshore = Mathf.Abs(distance[i]);
                            var inletStrength = Mathf.Clamp01((float)work[i]);
                            var shelfWidth = Mathf.Lerp(parameters.w,
                                .60f * parameters.w, inletStrength);
                            var swimWidth = Mathf.Min(10f, .25f * shelfWidth);
                            var shelf = OceanShorefaceDepth(offshore, parameters.z, shelfWidth);
                            var outer = Smooth01((offshore - shelfWidth) / shelfWidth);

                            // Geology does not change the entry or the local/deep anchors.
                            if (offshore > swimWidth && offshore < shelfWidth)
                            {
                                var rockInfluence = Smooth01((parameters.z - 30f) / 120f);
                                if (rockInfluence > 0f)
                                {
                                    var worldX = source.MinX + x * source.SpacingX;
                                    var worldZ = source.MinZ + z * source.SpacingZ;
                                    var provisionalDepth = Mathf.Lerp(shelf, settings.DeepOceanDepth, outer);
                                    var bedY = settings.Sea - provisionalDepth;
                                    // Sample the candidate seabed and soften rapid layer/contact changes.
                                    if (!geology.TrySampleAt(worldX, bedY - 4d, worldZ, out var below)
                                        || !geology.TrySampleAt(worldX, bedY, worldZ, out var exposed)
                                        || !geology.TrySampleAt(worldX, bedY + 4d, worldZ, out var above))
                                        throw new InvalidDataException("Saved geology does not cover the ocean seabed.");

                                    var weakness = .25f * CoastlineProfiles.CoastalSusceptibility(below)
                                        + .50f * CoastlineProfiles.CoastalSusceptibility(exposed)
                                        + .25f * CoastlineProfiles.CoastalSusceptibility(above);
                                    var position = Smooth01((offshore - swimWidth) / (shelfWidth - swimWidth));
                                    var span = parameters.z - Mathf.Min(1f, parameters.z);
                                    var maximumBias = Mathf.Min(.75f, 64f / Mathf.Max(1f, span));
                                    var bias = rockInfluence * maximumBias * (1f - 2f * weakness);
                                    var correction = span * bias * position * (1f - position);
                                    shelf = Mathf.Clamp(shelf + correction,
                                        OceanShorefaceDepth(swimWidth, parameters.z, shelfWidth), parameters.z);
                                }
                            }
                            var depth = Mathf.Lerp(shelf, settings.DeepOceanDepth, outer);
                            value = settings.Sea - depth;
                        }
                        else if (types[i] == LAND)
                        {
                            var correction = Mathf.Max(0f, settings.Sea + parameters.x - original);
                            value = original + correction * (1f - Smooth01(d / parameters.y));
                            if (value > original)
                            {
                                raised++;
                                maxUplift = Mathf.Max(maxUplift, value - original);
                            }
                            if (value <= settings.Sea) low++;
                        }
                        if (!float.IsFinite(value)) throw new InvalidDataException("Non-finite conditioned elevation.");
                        elevation[i] = value;
                        min = Mathf.Min(min, value);
                        max = Mathf.Max(max, value);
                    }
                }

                if (inland > 0)
                    CarveLakeBeds(source, types, geology, elevation, lakeSurfaceLevel, work, input, output, sites, cuts);
                min = float.PositiveInfinity;
                max = float.NegativeInfinity;
                for (var i = 0; i < count; i++)
                {
                    min = Mathf.Min(min, elevation[i]);
                    max = Mathf.Max(max, elevation[i]);
                }
                return new CoastlineConditionedFields(source, settings, elevation, distance, types,
                    ocean, inland, raised, low, maxUplift, min, max, plan, lakeSurfaceLevel);
            }
            finally { EditorUtility.ClearProgressBar(); }
        }
    }
}
