using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>What a part of a log's surface is, for the shader. Must match the NA_LOG_ numbers in LogSurface.hlsl.</summary>
    internal enum LogPart { Bark, Wood, End, Fungus }

    /// <summary>
    /// A log's mesh as plain lists. The UV counts in pictures: across them round the log, up them along it. The colour carries what the
    /// shader can't know: R = how open to the sky a place is, G = how far the bark has come off there (on a fungus, 1 on top and 0
    /// below), B = the <see cref="LogPart"/> in thirds, A = how many metres one picture covers, in quarters.
    /// </summary>
    internal sealed class LogMeshData
    {
        internal const float MOST_PICTURES = 16f;   // the highest UV that can be packed
        internal const float MOST_METRES = 4f;      // the largest picture

        public readonly List<Vector3> Positions = new List<Vector3>();
        public readonly List<Vector3> Normals = new List<Vector3>();
        public readonly List<Vector4> Tangents = new List<Vector4>();   // the way U runs; w tells to which side of it V runs
        public readonly List<Vector2> UVs = new List<Vector2>();
        public readonly List<Vector4> Colors = new List<Vector4>();
        public readonly List<int> Indices = new List<int>();

        public int VertexCount => Positions.Count;
        public int TriangleCount => Indices.Count / 3;

        /// <summary>Bytes once packed: float3 position, 4 byte normal, 4 byte tangent, 4 byte UV, 4 byte colour, 16-bit indices.</summary>
        public int PackedBytes() => VertexCount * 28 + Indices.Count * 2;

        internal int Add(Vector3 position, Vector3 normal, Vector2 uv, Vector4 color)
        {
            Positions.Add(position);
            Normals.Add(normal);
            UVs.Add(uv);
            Colors.Add(color);
            return Positions.Count - 1;
        }

        /// <summary>Adds a triangle that faces the way its normals do.</summary>
        internal void Triangle(int a, int b, int c)
        {
            Vector3 face = Vector3.Cross(Positions[b] - Positions[a], Positions[c] - Positions[a]);
            if (face.magnitude < 1e-7f) return;
            bool turned = Vector3.Dot(face, Normals[a] + Normals[b] + Normals[c]) < 0f;
            Indices.Add(a);
            Indices.Add(turned ? c : b);
            Indices.Add(turned ? b : c);
        }

        /// <summary>Works out the tangents, once everything is there.</summary>
        internal void Finish()
        {
            Vector3[] across = new Vector3[VertexCount], up = new Vector3[VertexCount];
            for (int i = 0; i < Indices.Count; i += 3)
            {
                int a = Indices[i], b = Indices[i + 1], c = Indices[i + 2];
                Vector3 p = Positions[b] - Positions[a], q = Positions[c] - Positions[a];
                Vector2 u = UVs[b] - UVs[a], v = UVs[c] - UVs[a];
                float turn = u.x * v.y - v.x * u.y >= 0f ? 1f : -1f;
                Vector3 x = (p * v.y - q * u.y) * turn, y = (q * u.x - p * v.x) * turn;
                foreach (int k in new[] { a, b, c })
                {
                    across[k] += x;
                    up[k] += y;
                }
            }
            for (int i = 0; i < VertexCount; i++)
            {
                Vector3 n = Normals[i], t = across[i] - n * Vector3.Dot(across[i], n);
                if (t.magnitude < 1e-9f) t = Vector3.Cross(n, Mathf.Abs(n.y) < 0.9f ? Vector3.up : Vector3.right);
                t = t * (1f / t.magnitude);
                Tangents.Add(new Vector4(t.x, t.y, t.z, Vector3.Dot(Vector3.Cross(n, t), up[i]) < 0f ? -1f : 1f));
            }
        }
    }
}
