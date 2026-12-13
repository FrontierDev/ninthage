using Game.Editor.WorldEditorV2.Heightmaps;
using Game.Editor.WorldEditorV2.Scenes;
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>Stores a committed regional synthesis profile and its source binding.</summary>
    [Serializable]
    public sealed class RegionalSynthesisDefinition
    {
        /// <summary>Gets the separate persistent regional data root.</summary>
        public const string DATA_PATH = "Assets/Data/Terrain/WorldEditorV2Regional";
        /// <summary>Identifies the legacy regional synthesis algorithm.</summary>
        public const string LEGACY_ALGORITHM = "regional-v1";
        /// <summary>Identifies the globally planned mountain algorithm.</summary>
        public const string MOUNTAIN_ALGORITHM = "regional-mountains-v3";
        [SerializeField] private int _seed, _waterIterations, _thermalIterations;
        [SerializeField] private float _directionDegrees, _ridgeAmplitude, _valleyAmplitude, _reliefLimit;
        [SerializeField] private float _rain, _evaporation, _capacity, _erosionRate, _depositionRate, _talus, _thermalRate;
        [SerializeField] private string _sourceRevision, _sourceSha256, _revision, _algorithm, _device;
        [SerializeField] private float _mountainDiameter, _summitSeparation, _mountainProminence, _mountainMinimumElevation;
        [SerializeField] private MountainFeature[] _mountains;
        [NonSerialized] private HeightmapTileProvider _verifiedSource;
        [NonSerialized] private bool _mountainsValidated;

        /// <summary>Identifies the manual mountain generation algorithm.</summary>
        public const string AUTHORED_MOUNTAIN_ALGORITHM = "regional-authored-mountains-v4";
        /// <summary>Gets the manual mountain compute shader asset path.</summary>
        public const string AUTHORED_MOUNTAIN_SHADER_PATH = "Assets/Shaders/WorldEditorV2RegionalAuthoredMountains.compute";
        [SerializeField] private AuthoredMountain[] _authoredMountains;
        [NonSerialized] private bool _authoredMountainsValidated;
        /// <summary>Gets whether this revision uses authored mountains.</summary>
        public bool IsAuthoredMountainPlan => _algorithm == AUTHORED_MOUNTAIN_ALGORITHM;
        /// <summary>Gets the number of authored mountains.</summary>
        public int AuthoredMountainCount => IsAuthoredMountainPlan ? _authoredMountains.Length : 0;
        /// <summary>Gets a copy of the indexed authored mountain.</summary>
        public AuthoredMountain GetAuthoredMountain(int index) => _authoredMountains[index];

        /// <summary>Gets the compute shader asset path for this committed algorithm.</summary>
        public string ComputeShaderPath => _algorithm switch
        {
            LEGACY_ALGORITHM => "Assets/Shaders/WorldEditorV2RegionalSynthesis.compute",
            MOUNTAIN_ALGORITHM => "Assets/Shaders/WorldEditorV2RegionalSynthesis.compute",
            AUTHORED_MOUNTAIN_ALGORITHM => AUTHORED_MOUNTAIN_SHADER_PATH,
            _ => throw new InvalidDataException($"Unsupported regional algorithm '{_algorithm}'.")
        };

        /// <summary>Gets whether the committed algorithm uses a global mountain plan.</summary>
        public bool IsMountainPlan => _algorithm == MOUNTAIN_ALGORITHM;
        /// <summary>Gets the typical mountain diameter in metres.</summary>
        public float MountainDiameter => _mountainDiameter;
        /// <summary>Gets the minimum summit separation in metres.</summary>
        public float SummitSeparation => _summitSeparation;
        /// <summary>Gets the requested mountain prominence in metres.</summary>
        public float MountainProminence => _mountainProminence;
        /// <summary>Gets the absolute minimum mountain elevation in metres.</summary>
        public float MountainMinimumElevation => _mountainMinimumElevation;
        /// <summary>Gets the number of committed mountain features.</summary>
        public int MountainCount => IsMountainPlan ? _mountains.Length : 0;
        /// <summary>Returns a copy of one committed mountain feature.</summary>
        public MountainFeature GetMountain(int index) => _mountains[index];

        /// <summary>Gets the noise seed.</summary>
        public int Seed => _seed;
        /// <summary>Gets ridge direction in degrees relative to positive X.</summary>
        public float DirectionDegrees => _directionDegrees;
        /// <summary>Gets ridge amplitude in metres.</summary>
        public float RidgeAmplitude => _ridgeAmplitude;
        /// <summary>Gets valley amplitude in metres.</summary>
        public float ValleyAmplitude => _valleyAmplitude;
        /// <summary>Gets the maximum relief change in metres.</summary>
        public float ReliefLimit => _reliefLimit;
        /// <summary>Gets the water iteration count.</summary>
        public int WaterIterations => _waterIterations;
        /// <summary>Gets the thermal iteration count.</summary>
        public int ThermalIterations => _thermalIterations;
        /// <summary>Gets rainfall per iteration in metres.</summary>
        public float Rain => _rain;
        /// <summary>Gets the water evaporation fraction.</summary>
        public float Evaporation => _evaporation;
        /// <summary>Gets sediment capacity.</summary>
        public float Capacity => _capacity;
        /// <summary>Gets the erosion rate.</summary>
        public float ErosionRate => _erosionRate;
        /// <summary>Gets the deposition rate.</summary>
        public float DepositionRate => _depositionRate;
        /// <summary>Gets the talus slope threshold.</summary>
        public float Talus => _talus;
        /// <summary>Gets the thermal transport rate.</summary>
        public float ThermalRate => _thermalRate;
        /// <summary>Gets the committed regional revision.</summary>
        public string Revision => _revision;
        /// <summary>Gets the processed source revision.</summary>
        public string SourceRevision => _sourceRevision;
        /// <summary>Gets the processed raster SHA256.</summary>
        public string SourceSha256 => _sourceSha256;
        /// <summary>Gets the regional algorithm version.</summary>
        public string Algorithm => _algorithm;
        /// <summary>Gets the graphics device fingerprint used to commit this profile.</summary>
        public string DeviceFingerprintValue => _device;
        /// <summary>Gets whether the active graphics device matches the committed device.</summary>
        public bool DeviceMatches => _device == DeviceFingerprint();

        private static string DeviceFingerprint() => string.Join("|", SystemInfo.graphicsDeviceType.ToString(),
            SystemInfo.graphicsDeviceName, SystemInfo.graphicsDeviceVendorID.ToString(), SystemInfo.graphicsDeviceID.ToString(), SystemInfo.graphicsDeviceVersion);

        private static string HashSource(HeightmapTileProvider source)
        {
            using var sha = SHA256.Create();
            using var stream = File.OpenRead(source.SourcePath);
            return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
        }

        private void Validate(HeightmapTileProvider source, bool checkHash)
        {
            if (source == null || !source.IsProcessed || source.Processing == null)
                throw new InvalidOperationException("A committed processed source is required.");
            var world = source.Definition;
            if (world.ChunkSize != 256 || !float.IsFinite(world.MinHeight) || !float.IsFinite(world.MaxHeight)
                || !float.IsFinite(world.MaxHeight - world.MinHeight) || world.MaxHeight <= world.MinHeight)
                throw new InvalidDataException("Invalid regional world configuration.");
            checked { _ = (world.MaxChunkExclusive.x - (long)world.MinChunk.x) * 128 <= int.MaxValue ? 0 : throw new InvalidDataException("World lattice is too wide.");
                _ = (world.MaxChunkExclusive.y - (long)world.MinChunk.y) * 128 <= int.MaxValue ? 0 : throw new InvalidDataException("World lattice is too deep."); }
            if (!float.IsFinite(_directionDegrees) || _directionDegrees < 0 || _directionDegrees >= 360
                || !float.IsFinite(_ridgeAmplitude) || _ridgeAmplitude < 0 || _ridgeAmplitude > 100
                || !float.IsFinite(_valleyAmplitude) || _valleyAmplitude < 0 || _valleyAmplitude > 100
                || !float.IsFinite(_reliefLimit) || _reliefLimit < 1 || _reliefLimit > 150
                || _waterIterations < 0 || _waterIterations > 32 || _thermalIterations < 0 || _thermalIterations > 24
                || _waterIterations + _thermalIterations > 40 || !float.IsFinite(_rain) || _rain < 0 || _rain > 0.1f
                || !float.IsFinite(_evaporation) || _evaporation < 0 || _evaporation > 1
                || !float.IsFinite(_capacity) || _capacity < 0 || _capacity > 10
                || !float.IsFinite(_erosionRate) || _erosionRate < 0 || _erosionRate > 1
                || !float.IsFinite(_depositionRate) || _depositionRate < 0 || _depositionRate > 1
                || !float.IsFinite(_talus) || _talus < 0 || _talus > 2
                || !float.IsFinite(_thermalRate) || _thermalRate < 0 || _thermalRate > 0.25f
                || (_algorithm != LEGACY_ALGORITHM && _algorithm != MOUNTAIN_ALGORITHM && _algorithm != AUTHORED_MOUNTAIN_ALGORITHM) || !Guid.TryParseExact(_revision, "N", out _)
                || string.IsNullOrEmpty(_device) || _sourceSha256 == null || _sourceSha256.Length != 64)
                throw new InvalidDataException("Invalid regional synthesis settings.");
            foreach (var c in _sourceSha256) if (!Uri.IsHexDigit(c)) throw new InvalidDataException("Invalid regional source hash.");
            if (_sourceRevision != source.Processing.Revision)
                throw new InvalidDataException("Regional settings refer to a stale processed source; recover or recommit settings before generating.");
            if (checkHash || !ReferenceEquals(_verifiedSource, source))
            {
                if (!string.Equals(_sourceSha256, HashSource(source), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Regional settings refer to a stale processed source; recover or recommit settings before generating.");
                _verifiedSource = source;
            }
            if (IsMountainPlan && !_mountainsValidated) ValidateMountains(source);
            if (IsAuthoredMountainPlan && !_authoredMountainsValidated)
                ValidateAuthoredMountains(source);
        }

        private void ValidateAuthoredMountains(HeightmapTileProvider source)
        {
            if (_authoredMountains == null || _authoredMountains.Length > AuthoredMountain.MAX_COUNT
                || _seed != 0 || _directionDegrees != 0f || _ridgeAmplitude != 0f || _valleyAmplitude != 0f
                || _reliefLimit != 150f || _waterIterations != 12 || _thermalIterations != 8
                || _rain != 0.025f || _evaporation != 0.1f || _capacity != 2f
                || _erosionRate != 0.25f || _depositionRate != 0.25f || _talus != 0.65f || _thermalRate != 0.2f)
                throw new InvalidDataException("Invalid authored mountain settings.");
            var previousId = 0;
            var summits = new HashSet<Vector2>();
            foreach (var mountain in _authoredMountains)
            {
                mountain.Validate(source, true);
                if (mountain.Id <= previousId || !summits.Add(new Vector2(mountain.X, mountain.Z)))
                    throw new InvalidDataException("Mountain IDs or summit coordinates are duplicated or unordered.");
                previousId = mountain.Id;
            }
            _authoredMountainsValidated = true;
        }

        private void ValidateMountains(HeightmapTileProvider source)
        {
            MountainFeaturePlanner.ValidateParameters(_mountainDiameter, _summitSeparation, _mountainProminence);
            if (!float.IsFinite(_mountainMinimumElevation) || _mountainMinimumElevation < source.Processing.SeaLevel + 150f
                || _mountains == null || _mountains.Length > 2000000 || (_mountainProminence == 0f && _mountains.Length != 0)
                || _directionDegrees != 0f || _ridgeAmplitude != 0f || _valleyAmplitude != 0f || _reliefLimit != 150f
                || _waterIterations != 12 || _thermalIterations != 8 || _rain != 0.025f || _evaporation != 0.10f
                || _capacity != 2f || _erosionRate != 0.25f || _depositionRate != 0.25f || _talus != 0.65f || _thermalRate != 0.20f)
                throw new InvalidDataException("Invalid mountain plan settings or fixed weathering parameters.");
            const float TOLERANCE = 0.0001f;
            var world = source.Definition;
            var margin = 0.6d * _mountainDiameter;
            var buckets = new Dictionary<Vector2Int, List<MountainFeature>>();
            var separationSquared = (double)_summitSeparation * _summitSeparation;
            for (var i = 0; i < _mountains.Length; i++)
            {
                var m = _mountains[i];
                var axisLength = (double)m.AxisX * m.AxisX + (double)m.AxisZ * m.AxisZ;
                if (m.Id != i || !float.IsFinite(m.X) || !float.IsFinite(m.Z) || m.X % 128f != 0f || m.Z % 128f != 0f
                    || m.X < margin || m.Z < margin || m.X > world.Width - margin || m.Z > world.Depth - margin
                    || !float.IsFinite(m.MajorRadius) || m.MajorRadius < 0.4f * _mountainDiameter - TOLERANCE
                    || m.MajorRadius > 0.6f * _mountainDiameter + TOLERANCE || !float.IsFinite(m.MinorRadius)
                    || m.MinorRadius < 0.72f * m.MajorRadius - TOLERANCE || m.MinorRadius > 0.95f * m.MajorRadius + TOLERANCE
                    || !float.IsFinite(m.AxisX) || !float.IsFinite(m.AxisZ) || Math.Abs(axisLength - 1d) > 0.00001d
                    || !float.IsFinite(m.Uplift) || m.Uplift < 0f || m.Uplift > 1.15f * _mountainProminence + TOLERANCE
                    || !float.IsFinite(m.Incision) || m.Incision < 0f || m.Incision > Math.Min(120f, 0.69f * _mountainProminence) + TOLERANCE
                    || (m.Uplift == 0f && m.Incision == 0f) || !float.IsFinite(m.Phase)
                    || m.Phase < -TOLERANCE || m.Phase > 2f * Mathf.PI + TOLERANCE)
                    throw new InvalidDataException($"Invalid mountain feature at index {i}.");
                var bx = (int)Math.Floor(m.X / (double)_summitSeparation);
                var bz = (int)Math.Floor(m.Z / (double)_summitSeparation);
                for (var dz = -1; dz <= 1; dz++)
                    for (var dx = -1; dx <= 1; dx++)
                        if (buckets.TryGetValue(new Vector2Int(bx + dx, bz + dz), out var neighbours))
                            foreach (var other in neighbours)
                            {
                                var x = (double)m.X - other.X; var z = (double)m.Z - other.Z;
                                if (x * x + z * z < separationSquared)
                                    throw new InvalidDataException($"Mountain features {other.Id} and {i} violate summit separation.");
                            }
                var key = new Vector2Int(bx, bz);
                if (!buckets.TryGetValue(key, out var bucket)) { bucket = new List<MountainFeature>(); buckets.Add(key, bucket); }
                bucket.Add(m);
            }
            _mountainsValidated = true;
        }

        internal void ValidateSource(HeightmapTileProvider source) => Validate(source, false);

        private static RegionalSynthesisDefinition ParseSettings(string json, string path)
        {
            foreach (var field in new[] { "_seed", "_waterIterations", "_thermalIterations", "_directionDegrees",
                "_ridgeAmplitude", "_valleyAmplitude", "_reliefLimit", "_rain", "_evaporation", "_capacity",
                "_erosionRate", "_depositionRate", "_talus", "_thermalRate", "_sourceRevision", "_sourceSha256",
                "_revision", "_algorithm", "_device" })
                if (json.IndexOf("\"" + field + "\"", StringComparison.Ordinal) < 0)
                    throw new InvalidDataException($"Regional settings field '{field}' is missing: {path}");
            var settings = JsonUtility.FromJson<RegionalSynthesisDefinition>(json);
            if (settings == null) throw new InvalidDataException($"Invalid regional settings: {path}");
            if (settings.IsMountainPlan)
                foreach (var field in new[] { "_mountainDiameter", "_summitSeparation", "_mountainProminence", "_mountainMinimumElevation", "_mountains" })
                    if (json.IndexOf("\"" + field + "\"", StringComparison.Ordinal) < 0)
                        throw new InvalidDataException($"Regional settings field '{field}' is missing: {path}");
            if (settings.IsAuthoredMountainPlan
                && json.IndexOf("\"_authoredMountains\"", StringComparison.Ordinal) < 0)
                throw new InvalidDataException($"Regional settings field '_authoredMountains' is missing: {path}");
            return settings;
        }

        internal void ValidateCurrent(HeightmapTileProvider source)
        {
            ValidateSource(source);
            var path = Path.Combine(DATA_PATH, "settings.json");
            if (!File.Exists(path)) throw new InvalidDataException($"Regional settings are missing; recover '{path}' before generating.");
            var current = ParseSettings(File.ReadAllText(path), path);
            if (current._revision != _revision
                || JsonUtility.ToJson(current) != JsonUtility.ToJson(this))
                throw new InvalidDataException("Regional settings changed; reopen the committed profile before generating.");
        }

        /// <summary>Reads committed settings and validates their processed source, or returns null if absent.</summary>
        public static RegionalSynthesisDefinition Read(HeightmapTileProvider source)
        {
            var path = Path.Combine(DATA_PATH, "settings.json");
            if (Directory.Exists(path)) throw new InvalidDataException($"Regional settings path is a directory: {path}");
            if (!File.Exists(path))
            {
                var backup = path + ".backup";
                if (File.Exists(backup) || Directory.Exists(backup)) throw new IOException($"Recover regional settings backup before retrying: {backup}");
                return null;
            }
            var result = ParseSettings(File.ReadAllText(path), path);
            result.Validate(source, true);
            return result;
        }

        /// <summary>Commits a new profile before detailed terrain authoring begins.</summary>
        public static RegionalSynthesisDefinition Commit(HeightmapTileProvider source, int seed, float directionDegrees,
            float ridgeAmplitude, float valleyAmplitude, float reliefLimit, int waterIterations, int thermalIterations,
            float rain, float evaporation, float capacity, float erosionRate, float depositionRate, float talus, float thermalRate)
        {
            if (source == null || !source.IsProcessed || source.Processing == null) throw new InvalidOperationException("A committed processed source is required.");
            var settings = new RegionalSynthesisDefinition
            {
                _seed = seed, _directionDegrees = directionDegrees == 360f ? 0f : directionDegrees,
                _ridgeAmplitude = ridgeAmplitude, _valleyAmplitude = valleyAmplitude, _reliefLimit = reliefLimit,
                _waterIterations = waterIterations, _thermalIterations = thermalIterations, _rain = rain,
                _evaporation = evaporation, _capacity = capacity, _erosionRate = erosionRate,
                _depositionRate = depositionRate, _talus = talus, _thermalRate = thermalRate,
                _sourceRevision = source.Processing.Revision, _sourceSha256 = HashSource(source),
                _revision = Guid.NewGuid().ToString("N"), _algorithm = LEGACY_ALGORITHM, _device = DeviceFingerprint(),
                _verifiedSource = source
            };
            return Publish(source, settings);
        }

        /// <summary>Plans and atomically commits a new global mountain generation revision.</summary>
        public static RegionalSynthesisDefinition CommitMountains(HeightmapTileProvider source,
            float diameter = MountainFeaturePlanner.DEFAULT_DIAMETER, float separation = MountainFeaturePlanner.DEFAULT_SEPARATION,
            float prominence = MountainFeaturePlanner.DEFAULT_PROMINENCE, int seed = MountainFeaturePlanner.DEFAULT_SEED)
        {
            if (source == null || !source.IsProcessed || source.Processing == null)
                throw new InvalidOperationException("A committed processed source is required.");
            MountainFeaturePlanner.ValidateParameters(diameter, separation, prominence);
            ValidateCommitAdmission();
            var mountains = MountainFeaturePlanner.Plan(source, diameter, separation, prominence, seed, out var threshold);
            var settings = new RegionalSynthesisDefinition
            {
                _seed = seed, _directionDegrees = 0f, _ridgeAmplitude = 0f, _valleyAmplitude = 0f, _reliefLimit = 150f,
                _waterIterations = 12, _thermalIterations = 8, _rain = 0.025f, _evaporation = 0.10f,
                _capacity = 2f, _erosionRate = 0.25f, _depositionRate = 0.25f, _talus = 0.65f, _thermalRate = 0.20f,
                _sourceRevision = source.Processing.Revision, _sourceSha256 = HashSource(source),
                _revision = Guid.NewGuid().ToString("N"), _algorithm = MOUNTAIN_ALGORITHM, _device = DeviceFingerprint(),
                _mountainDiameter = diameter, _summitSeparation = separation, _mountainProminence = prominence,
                _mountainMinimumElevation = threshold, _mountains = mountains, _verifiedSource = source
            };
            return Publish(source, settings);
        }

        /// <summary>Commits the authored mountain collection as a new immutable generation revision.</summary>
        public static RegionalSynthesisDefinition CommitAuthoredMountains(HeightmapTileProvider source, AuthoredMountain[] mountains)
        {
            if (source == null || !source.IsProcessed || source.Processing == null)
                throw new InvalidOperationException("A committed processed source is required.");
            if (mountains == null || mountains.Length > AuthoredMountain.MAX_COUNT)
                throw new ArgumentException("Invalid mountain collection.", nameof(mountains));
            ValidateCommitAdmission();
            var snapshot = (AuthoredMountain[])mountains.Clone();
            Array.Sort(snapshot, (a, b) => a.Id.CompareTo(b.Id));
            var settings = new RegionalSynthesisDefinition
            {
                _seed = 0, _directionDegrees = 0f, _ridgeAmplitude = 0f, _valleyAmplitude = 0f,
                _reliefLimit = 150f, _waterIterations = 12, _thermalIterations = 8,
                _rain = 0.025f, _evaporation = 0.1f, _capacity = 2f,
                _erosionRate = 0.25f, _depositionRate = 0.25f, _talus = 0.65f, _thermalRate = 0.2f,
                _authoredMountains = snapshot, _sourceRevision = source.Processing.Revision,
                _sourceSha256 = HashSource(source), _revision = Guid.NewGuid().ToString("N"),
                _algorithm = AUTHORED_MOUNTAIN_ALGORITHM, _device = DeviceFingerprint(), _verifiedSource = source
            };
            return Publish(source, settings);
        }

        private static void ValidateCommitAdmission()
        {
            foreach (var output in new[] { TerrainTileSceneService.SCENE_PATH, TerrainTileSceneService.TERRAIN_DATA_PATH,
                WorldAuthoringDefinition.DATA_PATH + ".backup", Path.Combine(WorldAuthoringDefinition.DATA_PATH, "Processed.backup") })
                if (File.Exists(output) || Directory.Exists(output) || File.Exists(output + ".meta"))
                    throw new IOException($"Regional settings cannot be committed while authored output or recovery data exists: {output}");
            var backup = Path.Combine(DATA_PATH, "settings.json.backup");
            if (File.Exists(backup) || Directory.Exists(backup)) throw new IOException($"Recover regional settings backup before retrying: {backup}");
        }

        private static RegionalSynthesisDefinition Publish(HeightmapTileProvider source, RegionalSynthesisDefinition settings)
        {
            settings.Validate(source, false);
            ValidateCommitAdmission();
            var path = Path.Combine(DATA_PATH, "settings.json");
            var backup = path + ".backup";
            Directory.CreateDirectory(DATA_PATH);
            var temp = Path.Combine(DATA_PATH, $"settings-{Guid.NewGuid():N}.tmp");
            try
            {
                File.WriteAllText(temp, JsonUtility.ToJson(settings, true));
                if (File.Exists(path)) File.Replace(temp, path, backup);
                else File.Move(temp, path);
                if (File.Exists(backup))
                {
                    try { File.Delete(backup); }
                    catch (Exception exception) { Debug.LogWarning($"Regional settings committed; backup remains at '{backup}': {exception.Message}"); }
                }
            }
            catch (Exception exception)
            {
                if (File.Exists(backup) || Directory.Exists(backup))
                    throw new IOException($"Regional settings publication failed; inspect backup '{backup}' before retrying.", exception);
                throw;
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            return settings;
        }
    }
}
