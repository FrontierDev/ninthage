using System;
using UnityEngine;

namespace Game.Client.Rendering
{
    /// <summary>
    /// One exported tile's talus rocks as the export placed them, a sub-asset of the tile's TerrainData. Each rock is
    /// TerrainTalusRocks.ROCK_BYTES bytes, little endian: the column and row (ushort each) of its placement cell, counted
    /// from TerrainTalusRocks.FirstCell of the tile's min corner. Everything else about a rock (its seed, where in the cell it
    /// lies, the ground under it, its shape) TerrainTalusRocks works out again from the cell and the tile's own heights when
    /// the tile loads, so the build stores 4 bytes per rock. Data written in an older format is ignored (no rocks) until the
    /// tile is exported again.
    /// </summary>
    public sealed class TerrainTalusData : ScriptableObject
    {
        public const int FORMAT = 2;   // 1 was 28 bytes per rock (seed, ground point, ground normal)

        [SerializeField] private int _format;
        [SerializeField] private int _originX, _originZ;
        [SerializeField] private byte[] _rocks = Array.Empty<byte>();

        public byte[] Rocks => _rocks;
        public int OriginX => _originX;
        public int OriginZ => _originZ;
        public bool Current => _format == FORMAT;
        public int Count => Current ? _rocks.Length / TerrainTalusRocks.ROCK_BYTES : 0;

#if UNITY_EDITOR
        /// <summary>Sets the rocks (cells from TerrainTileTalus.Build) and the tile's min corner in world metres.</summary>
        public void EditorAssign(byte[] rocks, int originX, int originZ)
        {
            _format = FORMAT;
            _rocks = rocks;
            _originX = originX;
            _originZ = originZ;
        }
#endif
    }
}
