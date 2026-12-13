using Game.Shared;
using System;
using System.IO;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>Stores the immutable base raster and its absolute world footprint.</summary>
    [Serializable]
    public sealed class WorldAuthoringDefinition
    {
        [SerializeField] private int _sourceWidth;
        [SerializeField] private int _sourceHeight;
        [SerializeField] private int _minChunkX;
        [SerializeField] private int _minChunkZ;
        [SerializeField] private int _chunksX;
        [SerializeField] private int _chunksZ;
        [SerializeField] private int _chunkSize;
        [SerializeField] private float _minHeight;
        [SerializeField] private float _maxHeight;

        /// <summary>Gets the persistent source folder.</summary>
        public const string DATA_PATH = "Assets/Data/Terrain/WorldEditorV2";
        /// <summary>Gets the detailed Unity Terrain vertex resolution.</summary>
        public const int HEIGHTMAP_RESOLUTION = 2049;
        /// <summary>Gets the source width in samples.</summary>
        public int SourceWidth => _sourceWidth;
        /// <summary>Gets the source depth in samples.</summary>
        public int SourceHeight => _sourceHeight;
        /// <summary>Gets the configured environment tile size.</summary>
        public int ChunkSize => _chunkSize;
        /// <summary>Gets the minimum included chunk.</summary>
        public Vector2Int MinChunk => new(_minChunkX, _minChunkZ);
        /// <summary>Gets the exclusive maximum chunk coordinate.</summary>
        public Vector2Int MaxChunkExclusive => new(_minChunkX + _chunksX, _minChunkZ + _chunksZ);
        /// <summary>Gets the minimum absolute world X.</summary>
        public double MinX => ((double)_minChunkX - 0.5d) * _chunkSize;
        /// <summary>Gets the minimum absolute world Z.</summary>
        public double MinZ => ((double)_minChunkZ - 0.5d) * _chunkSize;
        /// <summary>Gets the absolute width in metres.</summary>
        public double Width => (double)_chunksX * _chunkSize;
        /// <summary>Gets the absolute depth in metres.</summary>
        public double Depth => (double)_chunksZ * _chunkSize;
        /// <summary>Gets the elevation represented by normalized zero.</summary>
        public float MinHeight => _minHeight;
        /// <summary>Gets the elevation represented by normalized one.</summary>
        public float MaxHeight => _maxHeight;

        /// <summary>Initializes the base raster mapping.</summary>
        public WorldAuthoringDefinition(int sourceWidth, int sourceHeight, Vector2Int minChunk,
            Vector2Int chunks, int chunkSize, float minHeight, float maxHeight)
        {
            _sourceWidth = sourceWidth;
            _sourceHeight = sourceHeight;
            _minChunkX = minChunk.x;
            _minChunkZ = minChunk.y;
            _chunksX = chunks.x;
            _chunksZ = chunks.y;
            _chunkSize = chunkSize;
            _minHeight = minHeight;
            _maxHeight = maxHeight;
        }

        /// <summary>Validates the immutable source configuration before opening it.</summary>
        public void Validate(GameConfiguration configuration)
        {
            if (configuration == null)
                throw new InvalidOperationException("GameConfiguration asset is missing.");
            configuration.ValidateWorldGridConfiguration();
            if (_chunkSize != configuration.ChunkSize || _sourceWidth < 2 || _sourceHeight < 2
                || _chunksX <= 0 || _chunksZ <= 0 || !float.IsFinite(_minHeight)
                || !float.IsFinite(_maxHeight) || !float.IsFinite(_maxHeight - _minHeight)
                || _maxHeight <= _minHeight)
                throw new InvalidDataException("Invalid world authoring configuration.");
            checked
            {
                _ = _minChunkX + _chunksX;
                _ = _minChunkZ + _chunksZ;
                _ = (long)_sourceWidth * _sourceHeight * sizeof(float);
            }
        }

        /// <summary>Returns whether a chunk lies in the configured footprint.</summary>
        public bool ContainsChunk(Vector2Int chunk) => chunk.x >= _minChunkX
            && chunk.y >= _minChunkZ && chunk.x < MaxChunkExclusive.x && chunk.y < MaxChunkExclusive.y;

        /// <summary>Converts a position to its centre-anchored chunk coordinate.</summary>
        public Vector2Int GetChunk(double x, double z) => new(
            checked((int)Math.Floor((x + _chunkSize * 0.5d) / _chunkSize)),
            checked((int)Math.Floor((z + _chunkSize * 0.5d) / _chunkSize)));
    }
}
