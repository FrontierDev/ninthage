using Game.Editor.WorldEditorV2.Data;
using Game.Editor.WorldEditorV2.Scenes;
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Heightmaps
{
    /// <summary>Reads and explicitly builds persistent regional terrain cores.</summary>
    public sealed class RegionalHeightmapProvider : IDisposable
    {
        /// <summary>Gets the number of chunks along each regional axis.</summary>
        public const int REGION_CHUNKS = 8;
        /// <summary>Gets the regional sample spacing in metres.</summary>
        public const int SAMPLE_SPACING = 2;
        /// <summary>Gets the number of intervals in a full core.</summary>
        public const int CORE_INTERVALS = 1024;
        /// <summary>Gets the halo width in samples.</summary>
        public const int HALO = 96;
        /// <summary>Gets the number of sample intervals per chunk.</summary>
        public const int SAMPLES_PER_CHUNK = 128;
        private readonly HeightmapTileProvider _source;
        private readonly RegionalSynthesisDefinition _settings;
        private readonly ComputeShader _shader;
        private readonly Dictionary<Vector2Int, LinkedListNode<(Vector2Int region, Vector2Int size, float[] samples)>> _cache = new();
        private readonly LinkedList<(Vector2Int region, Vector2Int size, float[] samples)> _lru = new();

        /// <summary>Initializes a regional provider for the committed processed source and profile.</summary>
        public RegionalHeightmapProvider(HeightmapTileProvider source, RegionalSynthesisDefinition settings, ComputeShader shader)
        {
            _source = source; _settings = settings; _shader = shader;
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            settings.ValidateSource(source);
        }

        /// <summary>Gets the region containing an absolute chunk coordinate.</summary>
        public static Vector2Int GetRegion(WorldAuthoringDefinition definition, Vector2Int chunk)
        {
            if (!definition.ContainsChunk(chunk)) throw new ArgumentOutOfRangeException(nameof(chunk));
            var offset = chunk - definition.MinChunk;
            return new Vector2Int(offset.x / REGION_CHUNKS, offset.y / REGION_CHUNKS);
        }

        internal static void GetBounds(WorldAuthoringDefinition definition, Vector2Int region,
            out Vector2Int coreMin, out Vector2Int coreMax, out Vector2Int workMin, out Vector2Int workMax)
        {
            var maxX = checked((int)(((long)definition.MaxChunkExclusive.x - definition.MinChunk.x) * SAMPLES_PER_CHUNK));
            var maxZ = checked((int)(((long)definition.MaxChunkExclusive.y - definition.MinChunk.y) * SAMPLES_PER_CHUNK));
            var x = (long)region.x * CORE_INTERVALS; var z = (long)region.y * CORE_INTERVALS;
            if (region.x < 0 || region.y < 0 || x >= maxX || z >= maxZ) throw new ArgumentOutOfRangeException(nameof(region));
            coreMin = new Vector2Int((int)x, (int)z);
            coreMax = new Vector2Int((int)Math.Min(x + CORE_INTERVALS, maxX), (int)Math.Min(z + CORE_INTERVALS, maxZ));
            workMin = new Vector2Int(Math.Max(0, coreMin.x - HALO), Math.Max(0, coreMin.y - HALO));
            workMax = new Vector2Int((int)Math.Min((long)maxX, (long)coreMax.x + HALO), (int)Math.Min((long)maxZ, (long)coreMax.y + HALO));
        }

        private string PathFor(Vector2Int region) => Path.Combine(RegionalSynthesisDefinition.DATA_PATH, "regions", _settings.Revision,
            FormattableString.Invariant($"Region_{region.x}_{region.y}.bin"));

        private float[] ReadFile(Vector2Int region, out Vector2Int size)
        {
            GetBounds(_source.Definition, region, out var min, out var max, out _, out _);
            size = max - min + Vector2Int.one;
            var path = PathFor(region);
            using var reader = new BinaryReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read));
            var length = checked(size.x * size.y * sizeof(float));
            if (reader.BaseStream.Length != 36L + length + 32 || reader.ReadUInt32() != 0x52454731
                || new Guid(reader.ReadBytes(16)) != Guid.ParseExact(_settings.Revision, "N")
                || reader.ReadInt32() != region.x || reader.ReadInt32() != region.y
                || reader.ReadInt32() != size.x || reader.ReadInt32() != size.y)
                throw new InvalidDataException($"Invalid regional cache header or length: {path}");
            var bytes = reader.ReadBytes(length);
            var expected = reader.ReadBytes(32);
            using var sha = SHA256.Create();
            var actual = sha.ComputeHash(bytes);
            for (var i = 0; i < 32; i++) if (actual[i] != expected[i]) throw new InvalidDataException($"Regional cache checksum mismatch: {path}");
            var samples = new float[size.x * size.y];
            using var payload = new BinaryReader(new MemoryStream(bytes, false));
            for (var i = 0; i < samples.Length; i++)
            {
                samples[i] = payload.ReadSingle();
                if (!float.IsFinite(samples[i]) || samples[i] < 0 || samples[i] > 1)
                    throw new InvalidDataException($"Invalid regional cache sample: {path}");
            }
            return samples;
        }

        private void Cache(Vector2Int region, Vector2Int size, float[] samples)
        {
            if (_cache.Count == 2)
            {
                _cache.Remove(_lru.Last.Value.region); _lru.RemoveLast();
            }
            var node = _lru.AddFirst((region, size, samples));
            _cache.Add(region, node);
        }

        private bool TryGet(Vector2Int region, out float[] samples, out Vector2Int size)
        {
            GetBounds(_source.Definition, region, out _, out _, out _, out _);
            if (_cache.TryGetValue(region, out var node))
            {
                _lru.Remove(node); _lru.AddFirst(node);
                samples = node.Value.samples; size = node.Value.size; return true;
            }
            if (!File.Exists(PathFor(region))) { samples = null; size = default; return false; }
            samples = ReadFile(region, out size); Cache(region, size, samples); return true;
        }

        /// <summary>Reads a committed core without building it; the returned array is independent.</summary>
        public bool TryRead(Vector2Int region, out float[] samples, out Vector2Int size)
        {
            if (!TryGet(region, out var cached, out size)) { samples = null; return false; }
            samples = (float[])cached.Clone(); return true;
        }

        /// <summary>Reads or explicitly builds a core; the returned array is independent.</summary>
        public float[] GetOrBuild(Vector2Int region, out Vector2Int size)
        {
            if (TryGet(region, out var cached, out size)) return (float[])cached.Clone();
            _settings.ValidateSource(_source);
            if (!_settings.DeviceMatches) throw new InvalidOperationException("Graphics device differs from the committed regional profile; cached regions remain readable but generation is disabled.");
            var definition = _source.Definition;
            var startX = (long)definition.MinChunk.x + (long)region.x * REGION_CHUNKS;
            var startZ = (long)definition.MinChunk.y + (long)region.y * REGION_CHUNKS;
            for (var z = startZ; z < Math.Min(startZ + REGION_CHUNKS, definition.MaxChunkExclusive.y); z++)
                for (var x = startX; x < Math.Min(startX + REGION_CHUNKS, definition.MaxChunkExclusive.x); x++)
                {
                    var chunk = new Vector2Int((int)x, (int)z);
                    var scenePath = TerrainTileSceneService.GetScenePath(chunk);
                    var dataPath = TerrainTileSceneService.GetTerrainDataPath(chunk);
                    if (File.Exists(scenePath) || Directory.Exists(scenePath) || File.Exists(scenePath + ".meta")
                        || File.Exists(dataPath) || Directory.Exists(dataPath) || File.Exists(dataPath + ".meta"))
                        throw new IOException($"Regional cache for {region} is missing while authored tile {chunk} exists; recover the cache before continuing.");
                }
            var samples = RegionalHeightmapGenerator.Generate(_source, _settings, region, _shader, out size);
            try
            {
                if (EditorUtility.DisplayCancelableProgressBar("Regional synthesis", "Validating and publishing region", 0.99f))
                    throw new OperationCanceledException("Regional generation canceled.");
                CompareNeighbours(region, samples, size);
                Publish(region, samples, size);
            }
            finally { EditorUtility.ClearProgressBar(); }
            Cache(region, size, samples);
            return (float[])samples.Clone();
        }

        private void CompareNeighbours(Vector2Int region, float[] samples, Vector2Int size)
        {
            GetBounds(_source.Definition, region, out var min, out var max, out _, out _);
            for (var dz = -1; dz <= 1; dz++)
                for (var dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dz == 0) continue;
                    var nx = (long)region.x + dx; var nz = (long)region.y + dz;
                    if (nx < 0 || nz < 0 || nx > int.MaxValue || nz > int.MaxValue) continue;
                    var neighbour = new Vector2Int((int)nx, (int)nz);
                    var path = PathFor(neighbour);
                    if (!File.Exists(path)) continue;
                    GetBounds(_source.Definition, neighbour, out var otherMin, out var otherMax, out _, out _);
                    var other = ReadFile(neighbour, out var otherSize);
                    for (var z = Math.Max(min.y, otherMin.y); z <= Math.Min(max.y, otherMax.y); z++)
                        for (var x = Math.Max(min.x, otherMin.x); x <= Math.Min(max.x, otherMax.x); x++)
                            if (samples[(z - min.y) * size.x + x - min.x] != other[(z - otherMin.y) * otherSize.x + x - otherMin.x])
                                throw new InvalidDataException($"Regional seam mismatch at ({x}, {z}) between {region} and {neighbour}; check graphics backend and algorithm.");
                }
        }

        private void Publish(Vector2Int region, float[] samples, Vector2Int size)
        {
            var path = PathFor(region); var directory = Path.GetDirectoryName(path);
            Directory.CreateDirectory(directory);
            var temp = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");
            try
            {
                using var memory = new MemoryStream(samples.Length * sizeof(float));
                using (var payloadWriter = new BinaryWriter(memory, System.Text.Encoding.UTF8, true))
                    foreach (var sample in samples) payloadWriter.Write(sample);
                var payload = memory.ToArray();
                using var sha = SHA256.Create();
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new BinaryWriter(stream))
                {
                    writer.Write(0x52454731u); writer.Write(Guid.ParseExact(_settings.Revision, "N").ToByteArray());
                    writer.Write(region.x); writer.Write(region.y); writer.Write(size.x); writer.Write(size.y);
                    writer.Write(payload); writer.Write(sha.ComputeHash(payload));
                    writer.Flush(); stream.Flush(true);
                }
                File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        /// <summary>Returns an independent 129 by 129 sample array for a chunk.</summary>
        public float[] GetChunkSamples(Vector2Int chunk)
        {
            var region = GetRegion(_source.Definition, chunk);
            var samples = GetOrBuild(region, out var size);
            var offset = chunk - _source.Definition.MinChunk - region * REGION_CHUNKS;
            var result = new float[129 * 129];
            for (var z = 0; z < 129; z++) Array.Copy(samples, (offset.y * 128 + z) * size.x + offset.x * 128, result, z * 129, 129);
            return result;
        }

        /// <summary>Releases cached cores without closing the borrowed source.</summary>
        public void Dispose() { _cache.Clear(); _lru.Clear(); }
    }
}
