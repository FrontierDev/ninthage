using UnityEngine;

namespace Game.Editor.TreeStudio
{
    // What only invented plants have: plumes and strands, caps, crystals and pods. Solid parts carry how far they glow as a
    // negative card flag (UV1.y); the leaf shader reads it.
    internal static partial class TreeMesher
    {
        private const float GILL_GLOW = 0.55f, SHARD_GLOW = 0.5f;

        private static void AddWild(TreeMeshData m, TreeSkeleton s, LodSettings lod)
        {
            int detail = lod.BoughSegments > 1 ? 0 : lod.BoughKeep > 0.5f ? 1 : 2;
            foreach (Frond f in s.Fronds)
                if (TreeRng.Hash01(f.Id * 13 + 5) <= lod.BoughKeep) AddFrond(m, s, f, detail, lod.BoughKeep);
            foreach (Cap c in s.Caps) AddCap(m, s, c, detail);
            foreach (Shard c in s.Shards)
                if (detail < 2 || c.Id % 2 == 0) AddShard(m, s, c, detail);
            if (detail < 2)
                foreach (Clump p in s.Pods) AddPod(m, s, p, detail == 0 ? 10 : 6);
        }

        // A strip with a rib along its middle, so that it is never seen edge-on from all sides at once.
        private static void AddFrond(TreeMeshData m, TreeSkeleton s, Frond f, int detail, float keep)
        {
            Vector4 tile = WildAtlas.Tile(f.Strand ? 1 : 0, 1);
            float phase = TreeRng.Hash01(f.Id * 3 + 1), half = f.Width * 0.5f * (keep > 0.9f ? 1f : Mathf.Lerp(1.6f, 1.2f, keep)), run = 0f, whole = 0f;
            int last = f.Points.Length - 1, stride = detail == 0 ? 1 : detail == 1 ? 2 : Mathf.Max(2, last / 2);
            for (int i = 1; i <= last; i++) whole += (f.Points[i] - f.Points[i - 1]).magnitude;
            Vector3 heading = f.Points[last] - f.Points[0], outward = f.Strand ? new Vector3(f.Points[0].x - s.CrownCenter.x, 0f, f.Points[0].z - s.CrownCenter.z) : heading;
            Vector3 side = Vector3.Cross(Vector3.up, new Vector3(outward.x, 0f, outward.z)).normalized;
            if (side.sqrMagnitude < 0.5f) side = Vector3.right;
            if (f.Strand) side = Quaternion.AngleAxis(phase * 80f - 40f, Vector3.up) * side;
            // Strands repeat their picture, each time over a piece of about its own shape. Their pieces share no vertices.
            int repeats = f.Strand ? Mathf.Clamp(Mathf.RoundToInt(whole / (f.Width * 1.6f)), 1, detail == 0 ? 6 : detail == 1 ? 3 : 2) : 1;
            if (f.Strand)
            {
                for (int i = 0; i < repeats; i++)
                {
                    float from = i / (float)repeats, to = (i + 1f) / repeats;
                    int a = AddRow(m, s, f, from, tile.w, tile, half, side, phase), b = AddRow(m, s, f, to, tile.z, tile, half, side, phase);
                    AddStrip(m, a, b);
                }
                return;
            }
            int before = -1;
            for (int i = 0; ; i = Mathf.Min(i + stride, last))
            {
                if (i > 0) run = i / (float)last;
                int row = AddRow(m, s, f, run, Mathf.Lerp(tile.z, tile.w, run), tile, half, side, phase);
                if (before >= 0) AddStrip(m, before, row);
                before = row;
                if (i == last) break;
            }
        }

        // Three vertices across a frond at a share of its length.
        private static int AddRow(TreeMeshData m, TreeSkeleton s, Frond f, float at, float v, Vector4 tile, float half, Vector3 side, float phase)
        {
            int last = f.Points.Length - 1, i = Mathf.Min((int)(at * last), last - 1);
            Vector3 p = Vector3.Lerp(f.Points[i], f.Points[i + 1], at * last - i), along = (f.Points[i + 1] - f.Points[i]).normalized;
            Vector3 up = Vector3.Cross(along, side).normalized;
            if (f.Strand ? Vector3.Dot(up, p - s.CrownCenter) < 0f : up.y < 0f) up = -up;
            int first = m.VertexCount;
            for (int k = -1; k <= 1; k++)
            {
                Vector3 q = p + side * (half * k) - up * (half * 0.34f * Mathf.Abs(k));
                Vector3 n = (up * 0.75f + side * (0.4f * k) + s.Outward(q) * 0.45f + Vector3.up * 0.2f).normalized;
                float open = f.Strand ? 0.3f + 0.5f * at + 0.15f * s.Shell(q) : 0.12f + 0.68f * at + 0.15f * Mathf.Clamp01(up.y);
                m.AddVertex(q, n, new Vector2(k < 0 ? tile.x : k > 0 ? tile.y : (tile.x + tile.y) * 0.5f, v), new Vector2(phase, 1f),
                    new Vector4(Mathf.Clamp01(open), Mathf.Clamp01(q.y / s.Height), Wind(s, q) * (f.Strand ? 1f + at : 1f), f.Tone));
            }
            return first;
        }

        private static void AddStrip(TreeMeshData m, int a, int b)
        {
            m.AddQuad(a, a + 1, b + 1, b);
            m.AddQuad(a + 1, a + 2, b + 2, b + 1);
        }

        // A dome with an uneven rim, and gills below that run up to the stalk.
        private static void AddCap(TreeMeshData m, TreeSkeleton s, Cap c, int detail)
        {
            int sides = detail == 0 ? 16 : detail == 1 ? 9 : 6, rings = detail == 0 ? 5 : detail == 1 ? 3 : 2;
            Vector3 right = Vector3.Cross(c.Axis, Mathf.Abs(c.Axis.x) > 0.9f ? Vector3.forward : Vector3.right).normalized, ahead = Vector3.Cross(right, c.Axis);
            float phase = TreeRng.Hash01(c.Id * 3 + 1);
            Vector3 At(int k, float out1, float up)
            {
                float a = k % sides * 6.283f / sides, rim = 1f + 0.05f * out1 * Mathf.Sin(a * 3f + phase * 20f);
                return c.Rim + (right * Mathf.Cos(a) + ahead * Mathf.Sin(a)) * (c.Radius * out1 * rim) + c.Axis * (c.Tall * (up + 0.05f * out1 * Mathf.Sin(a * 2f + phase * 9f)));
            }
            void Put(Vector3 p, Vector3 n, float open, float glow) =>
                m.AddVertex(p, n, Vector2.zero, new Vector2(phase, -glow), new Vector4(open, Mathf.Clamp01(p.y / s.Height), Wind(s, c.Rim), c.Tone));
            int first = m.VertexCount;
            for (int i = 0; i <= rings; i++)
            {
                float t = i / (float)rings * 1.75f, out1 = Mathf.Sin(Mathf.Min(t, 1.571f)), up = Mathf.Cos(t);   // past the widest part, so that the rim turns under
                for (int k = 0; k <= sides; k++)
                {
                    Vector3 p = At(k, out1, up), away = (p - c.Rim - c.Axis * Vector3.Dot(p - c.Rim, c.Axis)).normalized;
                    Put(p, (away * (out1 / c.Radius) + c.Axis * (up / c.Tall)).normalized, Mathf.Lerp(1f, 0.42f, Mathf.Pow(t / 1.75f, 1.6f)), 0f);
                }
            }
            for (int i = 0; i < rings; i++)
                for (int k = 0; k < sides; k++) AddFaces(m, first + i * (sides + 1) + k, sides + 1);
            first = m.VertexCount;
            for (int i = 0; i <= 1; i++)
                for (int k = 0; k <= sides; k++)
                {
                    Vector3 p = At(k, i == 0 ? 0.985f : 0.12f, i == 0 ? -0.18f : 0.3f);
                    // Every other gill is in shade.
                    Put(p, (-c.Axis + (p - c.Rim).normalized * 0.3f).normalized, (i == 0 ? 0.3f : 0.12f) + (k % 2 == 0 ? 0.16f : 0f), GILL_GLOW * (i == 0 ? 0.5f : 1f));
                }
            for (int k = 0; k < sides; k++) AddFaces(m, first + k, sides + 1);
        }

        // The two triangles between a vertex, the next one on its ring, and the ring after it, turned to their normals.
        private static void AddFaces(TreeMeshData m, int a, int ring)
        {
            Vector3 front = m.Normals[a] + m.Normals[a + ring + 1];
            AddFacing(m, a, a + 1, a + ring + 1, front);
            AddFacing(m, a, a + ring + 1, a + ring, front);
        }

        // A crystal with flat faces: narrow at its foot, widest above the middle, then a point.
        private static void AddShard(TreeMeshData m, TreeSkeleton s, Shard c, int detail)
        {
            int sides = detail == 0 ? 6 : detail == 1 ? 4 : 3;
            float shoulder = 0.62f + 0.16f * TreeRng.Hash01(c.Id * 7 + 2), phase = TreeRng.Hash01(c.Id * 3 + 1);
            Vector3 along = c.Along.normalized, right = Vector3.Cross(along, Mathf.Abs(along.y) > 0.9f ? Vector3.right : Vector3.up).normalized, ahead = Vector3.Cross(right, along), tip = c.Foot + c.Along;
            Vector3 At(int k, float up, float wide)
            {
                float a = (k % sides + 0.35f * TreeRng.Hash01(c.Id * 31 + k % sides)) * 6.283f / sides;
                return c.Foot + c.Along * up + (right * Mathf.Cos(a) + ahead * Mathf.Sin(a)) * (c.Radius * wide);
            }
            for (int k = 0; k < sides; k++)
            {
                Vector3 a = At(k, 0f, 0.6f), b = At(k + 1, 0f, 0.6f), d = At(k, shoulder, 1f), e = At(k + 1, shoulder, 1f);
                float tone = Mathf.Clamp01(c.Tone * 0.5f + 0.5f * TreeRng.Hash01(c.Id * 17 + k));
                void Face(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float low, float high, bool pointed)
                {
                    Vector3 n = Vector3.Cross(p1 - p0, p2 - p0).normalized;
                    if (Vector3.Dot(n, p0 - c.Foot - along * Vector3.Dot(p0 - c.Foot, along)) < 0f) n = -n;
                    int first = m.VertexCount;
                    float light = 0.1f * n.y + 0.22f * (tone - 0.5f);
                    void Put(Vector3 p, float up) => m.AddVertex(p, n, Vector2.zero, new Vector2(phase, -SHARD_GLOW * (1f - 0.7f * up)),
                        new Vector4(Mathf.Clamp01(0.22f + 0.72f * up + light), Mathf.Clamp01(p.y / s.Height), Wind(s, c.Foot), tone));
                    Put(p0, low);
                    Put(p1, low);
                    Put(p2, high);
                    if (!pointed) Put(p3, high);
                    AddFacing(m, first, first + 1, first + 2, n);
                    if (!pointed) AddFacing(m, first, first + 2, first + 3, n);
                }
                Face(a, b, e, d, 0f, shoulder, false);
                Face(d, e, tip, tip, shoulder, 1f, true);
            }
        }

        // A hanging fruit that glows all over, most at its foot.
        private static void AddPod(TreeMeshData m, TreeSkeleton s, Clump c, int sides)
        {
            int first = m.VertexCount, rings = sides / 2;
            for (int i = 0; i <= rings; i++)
            {
                // A drop: drawn out to a stalk above, round below.
                float t = i * Mathf.PI / rings, wide = Mathf.Sin(t) * Mathf.Lerp(0.55f, 1f, Mathf.Clamp01(t / 1.8f)), up = Mathf.Cos(t) * (t < 1.571f ? 1.35f : 1f);
                for (int k = 0; k <= sides; k++)
                {
                    float a = k * 6.283f / sides;
                    Vector3 d = new Vector3(Mathf.Cos(a) * wide, up, Mathf.Sin(a) * wide), p = c.Center + Vector3.Scale(d, c.Radii);
                    m.AddVertex(p, new Vector3(Mathf.Cos(a) * Mathf.Sin(t), Mathf.Cos(t), Mathf.Sin(a) * Mathf.Sin(t)), Vector2.zero, new Vector2(c.Tone, -Mathf.Lerp(0.15f, 1f, i / (float)rings)),
                        new Vector4(0.75f - 0.35f * i / rings, Mathf.Clamp01(p.y / s.Height), Wind(s, c.Center), c.Tone));
                }
            }
            for (int i = 0; i < rings; i++)
                for (int k = 0; k < sides; k++) AddFaces(m, first + i * (sides + 1) + k, sides + 1);
        }
    }
}
