using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>
    /// Plain mesh arrays. Vertex colour carries the baked tree data the shader reads:
    /// R = how far out in the crown (0 core, 1 outer shell), G = height 0..1, B = wind weight, A = per-clump tone.
    /// UV1.x = wind phase, UV1.y = flutter amount.
    /// </summary>
    internal sealed class TreeMeshData
    {
        public readonly List<Vector3> Positions = new List<Vector3>();
        public readonly List<Vector3> Normals = new List<Vector3>();
        public readonly List<Vector2> Uv0 = new List<Vector2>();
        public readonly List<Vector2> Uv1 = new List<Vector2>();
        public readonly List<Vector4> Colors = new List<Vector4>();
        public readonly List<int> Indices = new List<int>();

        public int VertexCount => Positions.Count;
        public int TriangleCount => Indices.Count / 3;

        public int AddVertex(Vector3 p, Vector3 n, Vector2 uv0, Vector2 uv1, Vector4 color)
        {
            Positions.Add(p); Normals.Add(n); Uv0.Add(uv0); Uv1.Add(uv1); Colors.Add(color);
            return Positions.Count - 1;
        }

        public void AddTriangle(int a, int b, int c) { Indices.Add(a); Indices.Add(b); Indices.Add(c); }

        public void AddQuad(int a, int b, int c, int d) { AddTriangle(a, b, c); AddTriangle(a, c, d); }

        public void Append(TreeMeshData other)
        {
            int first = VertexCount;
            Positions.AddRange(other.Positions); Normals.AddRange(other.Normals); Uv0.AddRange(other.Uv0); Uv1.AddRange(other.Uv1); Colors.AddRange(other.Colors);
            foreach (int index in other.Indices) Indices.Add(first + index);
        }

        /// <summary>Bytes the mesh takes once packed: float3 position, 10-10-10-2 normal, half2 uv0, half2 uv1, 4 byte colour, 16-bit indices.</summary>
        public int PackedBytes() => VertexCount * (12 + 4 + 4 + 4 + 4) + Indices.Count * (VertexCount < 65536 ? 2 : 4);
    }
}
