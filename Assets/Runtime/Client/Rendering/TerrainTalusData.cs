using System;
using UnityEngine;

namespace Game.Client.Rendering
{
    /// <summary>
    /// One exported tile's talus rocks as the export placed them, a sub-asset of the tile's TerrainData. Each rock is
    /// TerrainTalusRocks.ROCK_BYTES bytes, little endian: its seed (uint), the ground point it rests on (3 floats,
    /// terrain-local metres) and the ground normal there (3 floats). TerrainTalusRocks builds the meshes and the collision
    /// mesh from this when the tile loads, so the build stores about 28 bytes per rock instead of whole meshes.
    /// </summary>
    public sealed class TerrainTalusData : ScriptableObject
    {
        [SerializeField] private byte[] _rocks = Array.Empty<byte>();

        public byte[] Rocks => _rocks;
        public int Count => _rocks.Length / TerrainTalusRocks.ROCK_BYTES;

#if UNITY_EDITOR
        public void EditorAssign(byte[] rocks)
        {
            _rocks = rocks;
        }
#endif
    }
}
