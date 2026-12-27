using System;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>
    /// The pictures of wood that the log shader lays over the simple meshes: furrowed bark, plated bark, bare weathered wood and a sawn
    /// end. Across the picture is round the log, up is along it. Packed as in <see cref="RockRelief"/>.
    /// </summary>
    internal static class WoodRelief
    {
        internal const int PICTURES = 4;

        internal static byte[] Build(int picture) => RockRelief.Draw(picture switch { 0 => Furrowed, 1 => Plated, 2 => Bare, _ => (Func<Vector2, float>)End });

        // Long ridges that part and meet again, with deep furrows between them.
        private static float Furrowed(Vector2 p)
        {
            Vector2 q = RockRelief.Bend(p, 5, 0.03f, 101);
            float gap = RockRelief.Between(q, 13, 0.24f, 102, out Vector3 ridge);
            float up = Mathf.Clamp01(gap / 0.026f);
            up = 1f - (1f - up) * (1f - up);
            // Ridges break across here and there.
            float broken = RockRelief.Between(RockRelief.Bend(p, 14, 0.012f, 103), 11, 0.9f, 104, out Vector3 piece);
            float h = up * (0.72f + 0.28f * ridge.z) + up * 0.16f * piece.z - up * 0.22f * Mathf.Clamp01(1f - broken / 0.007f);
            return h + up * 0.12f * Grain(p, 70, 12, 105) + 0.06f * Grain(p, 130, 40, 106);
        }

        // Scales that lie over each other and lift at the lower edge.
        private static float Plated(Vector2 p)
        {
            Vector2 q = RockRelief.Bend(p, 8, 0.02f, 111);
            float gap = RockRelief.Between(q, 11, 0.55f, 112, out Vector3 plate);
            float lift = (RockRelief.Hash((int)(plate.z * 1e6f), 1, 113) - 0.5f) * 2.4f;
            float h = 0.42f * plate.z + plate.x * lift - plate.y * 1.3f;
            h -= 0.5f * Mathf.Clamp01(1f - gap / 0.011f);
            float finer = RockRelief.Between(RockRelief.Bend(p, 16, 0.01f, 114), 27, 0.6f, 115, out Vector3 flake);
            return h + 0.15f * flake.z - 0.07f * Mathf.Clamp01(1f - finer / 0.005f) + 0.07f * Grain(p, 90, 60, 116);
        }

        // Grey grain that swerves round knots, with long checks where it dried.
        private static float Bare(Vector2 p)
        {
            RockRelief.Between(RockRelief.Bend(p, 3, 0.05f, 121), 3, 1f, 122, out Vector3 knot);
            bool there = knot.z > 0.45f;
            float far = new Vector2(knot.x, knot.y * 0.55f).magnitude, wide = 0.018f + 0.025f * knot.z;
            float push = there ? Mathf.Exp(-far * far / (wide * wide * 1.4f)) : 0f;
            Vector2 q = RockRelief.Bend(new Vector2(p.x, p.y), 4, 0.012f, 123);
            q.x += push * 0.03f * Mathf.Sign(knot.x);
            float h = 0.5f * Grain(q, 46, 3, 124) + 0.3f * Grain(q, 110, 6, 125) + 0.22f * Grain(q, 14, 2, 126);
            float check = RockRelief.Between(RockRelief.Bend(p, 9, 0.006f, 127), 9, 0.12f, 128, out _);
            h -= 0.75f * Mathf.Clamp01(1f - check / 0.0045f) * Mathf.Clamp01(3.2f * Grain(p, 8, 3, 129) - 1.7f);
            if (!there) return h;
            float inside = Mathf.Clamp01(1.4f - far / wide);
            return Mathf.Lerp(h, 0.75f + 0.18f * Mathf.Sin(far * 420f) - 0.7f * Mathf.Clamp01(1f - far / (wide * 0.35f)), inside);
        }

        // Rings round the heart, cracks that run out from it, the marks of the saw, and bark round the edge.
        private static float End(Vector2 p)
        {
            Vector2 d = p - new Vector2(0.5f, 0.5f);
            float angle = Mathf.Atan2(d.y, d.x) / (2f * Mathf.PI) + 0.5f, r = d.magnitude * 2f;
            float wobble = 0.05f * (Round(angle, 5, 131) - 0.5f) + 0.02f * (Round(angle, 13, 132) - 0.5f);
            float ring = r * (1f + wobble) * 24f + 1.6f * RockRelief.Swell(p, 7, 133), inside = ring - Mathf.Floor(ring);
            float h = 0.62f + 0.13f * inside * inside + 0.05f * RockRelief.Hash(Mathf.FloorToInt(ring), 1, 134) + 0.05f * RockRelief.Swell(p, 90, 135);
            h += 0.035f * Mathf.Sin((p.x * 0.92f + p.y * 0.38f) * 300f + 5f * RockRelief.Swell(p, 6, 136)) * RockRelief.Swell(p, 5, 137);
            // Cracks as it dried: a few from the heart, more from the edge inward.
            for (int i = 0; i < 11; i++)
            {
                float at = (i + 0.7f * RockRelief.Hash(i, 2, 138)) / 11f + 0.012f * (RockRelief.Swell(p, 9, 139) - 0.5f);
                float off = Mathf.Abs(angle - at);
                off = Mathf.Min(off, 1f - off) * 2f * Mathf.PI * Mathf.Max(r, 0.02f) * 0.5f;
                bool heart = i % 3 == 0;
                float length = 0.35f + 0.45f * RockRelief.Hash(i, 3, 138);
                float open = heart ? 0.007f * Mathf.Clamp01(1.3f * (1f - r / length)) : 0.0055f * Mathf.Clamp01((r - 1f + length) / length);
                if (open > 1e-4f) h -= 0.55f * Mathf.Clamp01(1.5f * (1f - off / open));
            }
            float rim = 0.9f + 0.025f * (Round(angle, 40, 141) - 0.5f);
            if (r > rim - 0.02f) h = Mathf.Lerp(h, 0.42f + 0.4f * Round(angle, 60, 142) + 0.15f * RockRelief.Swell(p, 70, 143), Mathf.Clamp01((r - rim + 0.02f) / 0.02f)) - 0.35f * Mathf.Clamp01(1f - Mathf.Abs(r - rim) / 0.012f);
            return h;
        }

        // Smooth noise that repeats, stretched along the log.
        private static float Grain(Vector2 p, int across, int up, int key)
        {
            float x = p.x * across, y = p.y * up;
            int cx = Mathf.FloorToInt(x), cy = Mathf.FloorToInt(y);
            float u = x - cx, v = y - cy;
            u = u * u * (3f - 2f * u);
            v = v * v * (3f - 2f * v);
            float At(int i, int j) => RockRelief.Hash(RockRelief.Wrap(cx + i, across), RockRelief.Wrap(cy + j, up), key);
            return Mathf.Lerp(Mathf.Lerp(At(0, 0), At(1, 0), u), Mathf.Lerp(At(0, 1), At(1, 1), u), v);
        }

        // Smooth noise round a circle.
        private static float Round(float angle, int across, int key) => Grain(new Vector2(angle, 0f), across, 1, key);
    }
}
