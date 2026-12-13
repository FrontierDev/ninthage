using Game.Editor.WorldEditorV2.Data;
using Game.Shared;
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Heightmaps
{
    /// <summary>Provides bounded, synchronous access to the original world height raster.</summary>
    public sealed class HeightmapTileProvider : IDisposable
    {
        private const int SEGMENT_SIZE = 256;
        private const int CACHE_SIZE = 32;
        private readonly BinaryReader _reader;
        private readonly Dictionary<(int row, int segment), LinkedListNode<((int row, int segment) key, float[] samples)>> _cache = new();
        private readonly LinkedList<((int row, int segment) key, float[] samples)> _lru = new();

        /// <summary>Gets the validated immutable source configuration.</summary>
        public WorldAuthoringDefinition Definition { get; }
        /// <summary>Gets the selected raster file path.</summary>
        public string SourcePath { get; }
        /// <summary>Gets whether this provider reads the processed result.</summary>
        public bool IsProcessed { get; }
        /// <summary>Gets committed processing settings, or null for the original.</summary>
        public HeightmapProcessingDefinition Processing { get; }

        private HeightmapTileProvider(WorldAuthoringDefinition definition, BinaryReader reader, string sourcePath,
            HeightmapProcessingDefinition processing)
        {
            Definition = definition;
            _reader = reader;
            SourcePath = sourcePath;
            Processing = processing;
            IsProcessed = processing != null;
        }

        /// <summary>Opens and validates the persistent source using the supplied game configuration.</summary>
        public static HeightmapTileProvider Open(GameConfiguration configuration, bool processed = false)
        {
            var path = WorldAuthoringDefinition.DATA_PATH;
            var definition = JsonUtility.FromJson<WorldAuthoringDefinition>(File.ReadAllText(Path.Combine(path, "world.json")));
            if (definition == null)
                throw new InvalidDataException("World authoring definition is missing or invalid.");
            definition.Validate(configuration);

            var processing = processed ? HeightmapProcessor.ReadDefinition(definition) : null;
            if (processed && processing == null) throw new InvalidDataException("Processed heightmap is missing.");
            var sourcePath = Path.Combine(path, processed ? "Processed/heightmap.f32" : "heightmap.f32");
            var stream = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            try
            {
                if (stream.Length != checked((long)definition.SourceWidth * definition.SourceHeight * sizeof(float)))
                    throw new InvalidDataException("Heightmap length does not match the source dimensions.");
                return new HeightmapTileProvider(definition, new BinaryReader(stream), sourcePath, processing);
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }

        /// <summary>Samples the original elevation raster at an absolute position.</summary>
        public float Sample(double x, double z)
        {
            var sx = Math.Clamp((x - Definition.MinX) / Definition.Width, 0d, 1d)
                * (Definition.SourceWidth - 1);
            var sz = Math.Clamp((z - Definition.MinZ) / Definition.Depth, 0d, 1d)
                * (Definition.SourceHeight - 1);
            var x0 = (int)Math.Floor(sx);
            var z0 = (int)Math.Floor(sz);
            var x1 = Math.Min(x0 + 1, Definition.SourceWidth - 1);
            var z1 = Math.Min(z0 + 1, Definition.SourceHeight - 1);
            var tx = sx - x0;
            var tz = sz - z0;
            var a = ReadSample(x0, z0);
            var b = ReadSample(x1, z0);
            var c = ReadSample(x0, z1);
            var d = ReadSample(x1, z1);
            var lower = a + (b - (double)a) * tx;
            var upper = c + (d - (double)c) * tx;
            return (float)(lower + (upper - lower) * tz);
        }

        /// <summary>Maps a detailed tile vertex to a source sample index and fraction.</summary>
        public (int index, float fraction) GetSourceAxisSample(int chunk, int vertex, bool xAxis)
        {
            const int INTERVALS = WorldAuthoringDefinition.HEIGHTMAP_RESOLUTION - 1;
            var size = Definition.ChunkSize;
            var world = ((long)chunk * INTERVALS + vertex - INTERVALS / 2L)
                * (size / (double)INTERVALS);
            var min = xAxis ? Definition.MinX : Definition.MinZ;
            var extent = xAxis ? Definition.Width : Definition.Depth;
            var count = xAxis ? Definition.SourceWidth : Definition.SourceHeight;
            var source = Math.Clamp((world - min) / extent, 0d, 1d) * (count - 1);
            var index = (int)Math.Floor(source);
            return (index, (float)(source - index));
        }

        /// <summary>Reads a contiguous segment of one source row into the destination array.</summary>
        public void ReadSourceRowSegment(int row, int startX, float[] destination, int count)
        {
            if (destination == null)
                throw new ArgumentNullException(nameof(destination));
            if (row < 0 || row >= Definition.SourceHeight || startX < 0 || startX > Definition.SourceWidth
                || count < 0 || count > 1024 || count > destination.Length || count > Definition.SourceWidth - startX)
                throw new ArgumentOutOfRangeException(nameof(count), "Invalid source row segment bounds.");

            _reader.BaseStream.Seek(checked(((long)row * Definition.SourceWidth + startX) * sizeof(float)), SeekOrigin.Begin);
            for (var i = 0; i < count; i++)
                destination[i] = _reader.ReadSingle();
        }

        private float ReadSample(int x, int z)
        {
            var key = (row: z, segment: x / SEGMENT_SIZE);
            if (!_cache.TryGetValue(key, out var node))
            {
                if (_cache.Count == CACHE_SIZE)
                {
                    _cache.Remove(_lru.Last.Value.key);
                    _lru.RemoveLast();
                }
                var start = key.segment * SEGMENT_SIZE;
                var samples = new float[Math.Min(SEGMENT_SIZE, Definition.SourceWidth - start)];
                _reader.BaseStream.Seek(checked(((long)z * Definition.SourceWidth + key.segment * 256L) * sizeof(float)), SeekOrigin.Begin);
                for (var i = 0; i < samples.Length; i++)
                    samples[i] = _reader.ReadSingle();
                node = new LinkedListNode<((int row, int segment) key, float[] samples)>((key, samples));
                _cache.Add(key, node);
            }
            else
            {
                _lru.Remove(node);
            }
            _lru.AddFirst(node);
            return node.Value.samples[x % SEGMENT_SIZE];
        }

        /// <summary>Closes the source file and releases cached segments.</summary>
        public void Dispose()
        {
            _reader.Dispose();
            _cache.Clear();
            _lru.Clear();
        }
    }
}
