using Game.Editor.WorldEditorV2.Heightmaps;
using Game.Editor.WorldEditorV2.Scenes;
using System;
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
        [SerializeField] private int _seed, _waterIterations, _thermalIterations;
        [SerializeField] private float _directionDegrees, _ridgeAmplitude, _valleyAmplitude, _reliefLimit;
        [SerializeField] private float _rain, _evaporation, _capacity, _erosionRate, _depositionRate, _talus, _thermalRate;
        [SerializeField] private string _sourceRevision, _sourceSha256, _revision, _algorithm, _device;
        [NonSerialized] private HeightmapTileProvider _verifiedSource;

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
                || _algorithm != "regional-v1" || !Guid.TryParseExact(_revision, "N", out _)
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
                _revision = Guid.NewGuid().ToString("N"), _algorithm = "regional-v1", _device = DeviceFingerprint(),
                _verifiedSource = source
            };
            settings.Validate(source, false);
            foreach (var output in new[] { TerrainTileSceneService.SCENE_PATH, TerrainTileSceneService.TERRAIN_DATA_PATH,
                WorldAuthoringDefinition.DATA_PATH + ".backup", Path.Combine(WorldAuthoringDefinition.DATA_PATH, "Processed.backup") })
                if (File.Exists(output) || Directory.Exists(output) || File.Exists(output + ".meta"))
                    throw new IOException($"Regional settings cannot be committed while authored output or recovery data exists: {output}");
            var path = Path.Combine(DATA_PATH, "settings.json");
            var backup = path + ".backup";
            if (File.Exists(backup) || Directory.Exists(backup)) throw new IOException($"Recover regional settings backup before retrying: {backup}");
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
