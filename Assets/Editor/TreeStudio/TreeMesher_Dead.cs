using UnityEngine;

namespace Game.Editor.TreeStudio
{
    // What only dead and fallen trees have: splintered ends, a torn-out root plate, and wood that lies on the ground.
    internal static partial class TreeMesher
    {
        // Splinters round the edge of a broken end, and the broken face inside them. ring is the first of the end's sides + 1 vertices.
        private static void AddBreak(TreeMeshData m, int ring, int sides, Vector3 along, int seed)
        {
            Vector3 middle = Vector3.zero;
            for (int k = 0; k < sides; k++) middle += m.Positions[ring + k];
            middle /= sides;
            float radius = (m.Positions[ring] - middle).magnitude;
            Vector4 baked = m.Colors[ring];
            Vector4 fresh = new Vector4(baked.x, baked.y, baked.z, 1f), deep = new Vector4(baked.x * 0.55f, baked.y, baked.z, 0.6f);
            int face = m.VertexCount;
            for (int k = 0; k <= sides; k++)
            {
                // One side always stands up higher: that is where the wood held on longest.
                float a = k % sides * 6.283f / sides;
                float tall = 0.25f + 0.55f * TreeRng.Hash01(seed * 31 + k % sides) + 0.42f * Mathf.Max(0f, Mathf.Cos(a + seed));
                Vector3 rim = m.Positions[ring + k], spike = rim + along * (radius * tall) + (middle - rim) * 0.18f;
                Vector2 uv = m.Uv0[ring + k];
                Vector3 outward = (rim - middle).normalized;
                m.AddVertex(rim, outward, uv, Vector2.zero, baked);
                m.AddVertex(spike, outward, uv + new Vector2(0f, radius * tall / 2.4f), Vector2.zero, fresh);
                m.AddVertex(spike, (along - outward).normalized, uv, Vector2.zero, fresh);
                m.AddVertex(Vector3.Lerp(middle, rim, 0.45f) + along * (radius * 0.12f), along, uv + new Vector2(0f, radius / 2.4f), Vector2.zero, deep);
            }
            int centre = m.AddVertex(middle - along * (radius * 0.1f), along, m.Uv0[ring] + new Vector2(0.2f, 0.4f), Vector2.zero, deep);
            for (int k = 0; k < sides; k++)
            {
                int a = face + k * 4, b = a + 4;
                AddFacing(m, a, b, b + 1, m.Normals[a]);
                AddFacing(m, a, b + 1, a + 1, m.Normals[a]);
                AddFacing(m, a + 2, b + 2, b + 3, m.Normals[a + 2]);
                AddFacing(m, a + 2, b + 3, a + 3, m.Normals[a + 2]);
                AddFacing(m, a + 3, b + 3, centre, along);
            }
        }

        // A triangle turned so that its front faces the given way.
        private static void AddFacing(TreeMeshData m, int a, int b, int c, Vector3 front)
        {
            Vector3 turned = Vector3.Cross(m.Positions[b] - m.Positions[a], m.Positions[c] - m.Positions[a]);
            if (Vector3.Dot(turned, front) >= 0f) m.AddTriangle(a, b, c);
            else m.AddTriangle(a, c, b);
        }

        // The roots that came out of the ground with the trunk, all the way round, and the earth between them.
        private static void AddRootPlate(TreeMeshData m, TreeSkeleton s, LodSettings lod)
        {
            if (lod.RootSides == 0) lod.RootSides = 3;
            AddRoots(m, s, lod, Mathf.PI);
            const int ROUND = 12, RINGS = 6;
            float radius = s.TrunkRadius * 2.1f;
            int first = m.VertexCount;
            for (int i = 0; i <= RINGS; i++)
                for (int k = 0; k <= ROUND; k++)
                {
                    float t = i * Mathf.PI / RINGS, a = k * 6.283f / ROUND;
                    Vector3 d = new Vector3(Mathf.Sin(t) * Mathf.Cos(a), Mathf.Cos(t), Mathf.Sin(t) * Mathf.Sin(a));
                    float lump = i == 0 || i == RINGS ? 0.8f : 0.68f + 0.55f * TreeRng.Hash01(i * 57 + k % ROUND * 13 + (int)(s.Height * 10f));
                    Vector3 p = new Vector3(d.x * radius, d.y * radius * 0.3f, d.z * radius) * lump - Vector3.up * (s.TrunkRadius * 0.15f);
                    m.AddVertex(p, d, new Vector2(k * 0.5f, i * 0.31f), Vector2.zero, new Vector4(0.2f, 0f, 0f, 0f));
                }
            for (int i = 0; i < RINGS; i++)
                for (int k = 0; k < ROUND; k++)
                {
                    int a = first + i * (ROUND + 1) + k, c = a + ROUND + 1;
                    AddFacing(m, a, a + 1, c + 1, m.Normals[i == 0 ? c : a]);
                    AddFacing(m, a, c + 1, c, m.Normals[i == 0 ? c : a]);
                }
        }

        private static TreeMeshData BuildStump(TreeSkeleton stump, LodSettings lod)
        {
            TreeMeshData m = BuildWood(stump, lod);
            m.Append(BuildRoots(stump, lod));
            return m;
        }

        // Turns the wood of a standing tree into one that lies along +X, with its shade as it is there.
        private static void Lay(TreeMeshData m, TreeSkeleton s)
        {
            for (int i = 0; i < m.VertexCount; i++)
            {
                Vector3 p = m.Positions[i] = s.Laid(m.Positions[i]), n = m.Normals[i] = s.LaidDirection(m.Normals[i]);
                Vector4 baked = m.Colors[i];
                float open = Mathf.Lerp(0.35f, 1f, Mathf.Clamp01(p.y / 0.9f)) * Mathf.Lerp(0.6f, 1f, n.y * 0.5f + 0.5f);
                m.Colors[i] = new Vector4(open * Mathf.Lerp(0.6f, 1f, baked.x), 0f, 0f, baked.w);
            }
        }
    }
}
