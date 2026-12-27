using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>
    /// A rock's mesh as plain lists. The colour carries what the shader can't know: R = how open to the sky a place is, G = how sharp the
    /// edge there is (0.5 = flat, above = an edge that sticks out, below = a cleft), B = metres above the foot as a share of the
    /// height, A = how fine the rock's grain is drawn, a quarter of the number of times the terrain's.
    /// </summary>
    internal sealed class RockMeshData
    {
        public readonly List<Vector3> Positions = new List<Vector3>();
        public readonly List<Vector3> Normals = new List<Vector3>();
        public readonly List<Vector4> Colors = new List<Vector4>();
        public readonly List<int> Indices = new List<int>();

        public int VertexCount => Positions.Count;
        public int TriangleCount => Indices.Count / 3;

        /// <summary>Bytes once packed: float3 position, 4 byte normal, 4 byte colour, 16-bit indices.</summary>
        public int PackedBytes() => VertexCount * 20 + Indices.Count * 2;
    }
}
