using System;
using System.Threading.Tasks;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>
    /// Makes the pictures of broken stone that the rock shader lays over the simple meshes, one for each <see cref="RockSurface"/>.
    /// They have no colour, so any rock can wear them, and they repeat without a seam. R and G are the slope across and up, B the
    /// height, A how far a place lies below (dark) or above (light) what is round it.
    /// </summary>
    internal static class RockRelief
    {
        internal const int SIDE = 1024, PICTURES = 3;
        internal const float MOST_SLOPE = 60f;       // height from lowest to highest, per picture width; must equal NA_ROCK_SLOPE in RockSurface.hlsl
        private const int BLUR = 26;                 // texels round a place that say whether it is a hollow

        internal static byte[] Build(int picture) => Draw(picture switch { 0 => Weathered, 1 => Layered, _ => (Func<Vector2, float>)Cracked });

        /// <summary>Draws a picture from the height at each place of it, both 0 to 1 across. The height may have any range.</summary>
        internal static byte[] Draw(Func<Vector2, float> shape)
        {
            float[] height = new float[SIDE * SIDE];
            Parallel.For(0, SIDE, y =>
            {
                for (int x = 0; x < SIDE; x++) height[y * SIDE + x] = shape(new Vector2((x + 0.5f) / SIDE, (y + 0.5f) / SIDE));
            });
            Soften(height);
            float low = float.MaxValue, high = float.MinValue;
            foreach (float h in height)
            {
                low = Mathf.Min(low, h);
                high = Mathf.Max(high, h);
            }
            for (int i = 0; i < height.Length; i++) height[i] = (height[i] - low) / (high - low);
            float[] around = Blurred(height);
            byte[] pixels = new byte[SIDE * SIDE * 4];
            Parallel.For(0, SIDE, y =>
            {
                int above = (y + 1) % SIDE * SIDE, below = (y + SIDE - 1) % SIDE * SIDE;
                for (int x = 0; x < SIDE; x++)
                {
                    int i = y * SIDE + x;
                    float across = (height[y * SIDE + (x + 1) % SIDE] - height[y * SIDE + (x + SIDE - 1) % SIDE]) * SIDE * 0.5f;
                    float up = (height[above + x] - height[below + x]) * SIDE * 0.5f;
                    pixels[i * 4] = Slope(across);
                    pixels[i * 4 + 1] = Slope(up);
                    pixels[i * 4 + 2] = Byte(height[i]);
                    pixels[i * 4 + 3] = Byte(0.5f + (height[i] - around[i]) * 2.2f);
                }
            });
            return pixels;
        }

        #region Pictures

        // Broad worn scoops with ridges between them, pits, and a few long cracks.
        private static float Weathered(Vector2 p)
        {
            Vector2 q = Bend(p, 4, 0.035f, 1);
            float h = 0.9f * Scoops(q, 5, 1f, 11) + 0.6f * Scoops(Bend(p, 9, 0.012f, 3), 12, 1f, 12) + 0.14f * Swell(p, 6, 13);
            h += 0.05f * Swell(p, 48, 14) + 0.03f * Swell(p, 110, 15);
            float crack = Between(Bend(p, 5, 0.06f, 5), 3, 1f, 16, out _);
            h -= 0.2f * Mathf.Clamp01(1f - crack / 0.009f) * Mathf.Clamp01(Swell(p, 7, 17) * 3f - 1.45f);
            // Pits where a grain has fallen out, crowded in some places and rare in others.
            Between(Bend(p, 20, 0.004f, 19), 30, 1f, 18, out Vector3 pit);
            float wide = 0.0055f * Mathf.Clamp01(pit.z * 2.4f - 1.75f + 0.7f * Swell(p, 5, 20));
            return h - 0.05f * Mathf.Clamp01(1.6f * (1f - new Vector2(pit.x, pit.y).magnitude / Mathf.Max(wide, 1e-4f)));
        }

        // Beds that crumble back by different amounts, broken here and there by upright joints.
        private static float Layered(Vector2 p)
        {
            const int BEDS = 12;
            Vector2 q = Bend(p, 5, 0.022f, 21);
            float v = Repeat01(q.y + 0.012f * (Swell(p, 22, 22) - 0.5f) + 0.1f * (Wave(q.y, 5, 23) - 0.5f)) * BEDS;
            int bed = Mathf.FloorToInt(v);
            float inside = v - bed;
            // Along a bed, pieces have broken off to different depths.
            int pieces = 3 + (int)(Hash(bed, 1, 24) * 5f);
            float u = Repeat01(q.x + Hash(bed, 2, 24)) * pieces + 0.35f * (Swell(p, 12, 25) - 0.5f);
            int piece = Mathf.FloorToInt(u);
            float across = u - piece;
            piece = (piece % pieces + pieces) % pieces;
            float out_ = 0.55f * Hash(bed, 3, 26) + 0.3f * Hash(bed, 10 + piece, 27);
            // Some beds part from the next in a deep furrow, others have grown together, and few do either all the way along.
            float furrow = Mathf.Clamp01(1.5f * Hash(inside < 0.5f ? bed : (bed + 1) % BEDS, 4, 26) - 0.7f + 0.9f * Swell(p, 4, 31));
            float edge = 1f - furrow * (1f - Mathf.Min(1f, Mathf.Min(inside / 0.2f, (1f - inside) / 0.34f)));
            float joint = Mathf.Min(1f, Mathf.Min(across, 1f - across) * 14f / pieces);
            float h = out_ * (0.35f + 0.65f * edge) - 0.18f * (1f - joint) - 0.2f * (1f - edge);
            return h + 0.32f * Scoops(q, 9, 1f, 28) + 0.05f * Swell(p, 40, 29) + 0.03f * Swell(p, 110, 30);
        }

        // Plates split off along joints: flat, each tilted its own way, with open cracks between some of them.
        private static float Cracked(Vector2 p)
        {
            Vector2 q = Bend(p, 5, 0.03f, 31);
            float gap = Between(q, 4, 0.6f, 32, out Vector3 plate);
            float h = 0.5f * plate.z + 1.5f * (plate.x * (Hash((int)(plate.z * 1e6f), 1, 33) - 0.5f) + plate.y * (Hash((int)(plate.z * 1e6f), 2, 33) - 0.5f));
            float open = Hash((int)(plate.z * 1e6f), 3, 33);
            h -= 0.35f * open * Mathf.Clamp01(1f - gap / 0.02f);
            float finer = Between(Bend(p, 9, 0.014f, 34), 10, 0.7f, 35, out Vector3 chip);
            h += 0.16f * chip.z + 0.7f * (chip.x * (Hash((int)(chip.z * 1e6f), 1, 36) - 0.5f) + chip.y * (Hash((int)(chip.z * 1e6f), 2, 36) - 0.5f));
            h -= 0.07f * Mathf.Clamp01(1f - finer / 0.012f);
            return h + 0.12f * Scoops(q, 16, 1f, 37) + 0.035f * Swell(p, 60, 38);
        }

        #endregion

        #region Patterns

        // Shallow bowls that meet in ridges, as where flakes have broken off.
        private static float Scoops(Vector2 p, int across, float deep, int key)
        {
            int cx = Mathf.FloorToInt(p.x * across), cy = Mathf.FloorToInt(p.y * across);
            float least = 1e9f;
            for (int j = -2; j <= 2; j++)
                for (int i = -2; i <= 2; i++)
                {
                    int kx = Wrap(cx + i, across), ky = Wrap(cy + j, across);
                    float dx = p.x * across - (cx + i + Hash(kx, ky, key)), dy = p.y * across - (cy + j + Hash(kx, ky, key + 100));
                    float tilt = dx * (Hash(kx, ky, key + 200) - 0.5f) + dy * (Hash(kx, ky, key + 300) - 0.5f);
                    least = Mathf.Min(least, deep * (dx * dx + dy * dy) * 0.62f + tilt * 0.7f + 0.55f * Hash(kx, ky, key + 400));
                }
            return least;
        }

        // How far a place is from the line between the two nearest of scattered points, in picture widths; and from the nearest one, with a number of
        // its own in z. Narrow makes the cells taller than wide.
        internal static float Between(Vector2 p, int across, float narrow, int key, out Vector3 cell)
        {
            int down = Mathf.Max(1, Mathf.RoundToInt(across * narrow));
            int cx = Mathf.FloorToInt(p.x * across), cy = Mathf.FloorToInt(p.y * down);
            float first = 1e9f, second = 1e9f;
            cell = Vector3.zero;
            for (int j = -2; j <= 2; j++)
                for (int i = -2; i <= 2; i++)
                {
                    int kx = Wrap(cx + i, across), ky = Wrap(cy + j, down);
                    float dx = p.x - (cx + i + Hash(kx, ky, key)) / across, dy = p.y - (cy + j + Hash(kx, ky, key + 100)) / down;
                    float far = Mathf.Sqrt(dx * dx + dy * dy * narrow * narrow);
                    if (far < first)
                    {
                        second = first;
                        first = far;
                        cell = new Vector3(dx, dy, Hash(kx, ky, key + 200));
                    }
                    else second = Mathf.Min(second, far);
                }
            return (second - first) * 0.5f;
        }

        // Smooth noise that repeats.
        internal static float Swell(Vector2 p, int across, int key)
        {
            float x = p.x * across, y = p.y * across;
            int cx = Mathf.FloorToInt(x), cy = Mathf.FloorToInt(y);
            float u = x - cx, v = y - cy;
            u = u * u * (3f - 2f * u);
            v = v * v * (3f - 2f * v);
            float At(int i, int j) => Hash(Wrap(cx + i, across), Wrap(cy + j, across), key);
            return Mathf.Lerp(Mathf.Lerp(At(0, 0), At(1, 0), u), Mathf.Lerp(At(0, 1), At(1, 1), u), v);
        }

        private static float Wave(float x, int across, int key) => Swell(new Vector2(0.5f / across, x), across, key);

        internal static Vector2 Bend(Vector2 p, int across, float by, int key) =>
            p + new Vector2(Swell(p, across, key) - 0.5f + 0.4f * (Swell(p, across * 4, key + 50) - 0.5f), Swell(p, across, key + 51) - 0.5f + 0.4f * (Swell(p, across * 4, key + 52) - 0.5f)) * (2f * by);

        internal static int Wrap(int i, int across) => (i % across + across) % across;

        private static float Repeat01(float x) => x - Mathf.Floor(x);

        internal static float Hash(int x, int y, int key)
        {
            uint h = (uint)x * 73856093u ^ (uint)y * 19349663u ^ (uint)key * 2971215073u;
            h = (h ^ h >> 15) * 2246822519u;
            h = (h ^ h >> 13) * 3266489917u;
            return ((h ^ h >> 16) & 0xFFFFFF) / 16777216f;
        }

        #endregion

        // Takes the steps off edges that run aslant between the texels.
        private static void Soften(float[] height)
        {
            float[] from = (float[])height.Clone();
            Parallel.For(0, SIDE, y =>
            {
                int above = (y + 1) % SIDE * SIDE, below = (y + SIDE - 1) % SIDE * SIDE, here = y * SIDE;
                for (int x = 0; x < SIDE; x++)
                {
                    int left = (x + SIDE - 1) % SIDE, right = (x + 1) % SIDE;
                    height[here + x] = 0.25f * from[here + x] + 0.125f * (from[here + left] + from[here + right] + from[above + x] + from[below + x])
                        + 0.0625f * (from[above + left] + from[above + right] + from[below + left] + from[below + right]);
                }
            });
        }

        // The mean of the square round each place, twice over.
        private static float[] Blurred(float[] from)
        {
            for (int pass = 0; pass < 4; pass++)
            {
                float[] source = from, to = new float[from.Length];
                int step = pass % 2 == 0 ? 1 : SIDE, other = pass % 2 == 0 ? SIDE : 1;
                Parallel.For(0, SIDE, line =>
                {
                    float sum = 0f;
                    for (int k = -BLUR; k <= BLUR; k++) sum += source[line * other + Wrap(k, SIDE) * step];
                    for (int k = 0; k < SIDE; k++)
                    {
                        to[line * other + k * step] = sum / (2 * BLUR + 1);
                        sum += source[line * other + Wrap(k + BLUR + 1, SIDE) * step] - source[line * other + Wrap(k - BLUR, SIDE) * step];
                    }
                });
                from = to;
            }
            return from;
        }

        // Small slopes keep more of the byte's steps than steep ones.
        private static byte Slope(float slope) => Byte(0.5f + 0.5f * Mathf.Sign(slope) * Mathf.Sqrt(Mathf.Min(1f, Mathf.Abs(slope) / MOST_SLOPE)));

        private static byte Byte(float share) => (byte)Mathf.RoundToInt(Mathf.Clamp01(share) * 255f);
    }
}
