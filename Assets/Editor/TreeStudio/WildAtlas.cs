using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>
    /// The one leaf texture all invented plants share: four 512 px tiles with the channels of <see cref="LeafAtlas"/>. Below: a
    /// cluster of round leaves, and one of long blades. Above: a plume from foot to tip, and hanging strands that repeat upward.
    /// </summary>
    internal static class WildAtlas
    {
        public const int TILE = 512;
        public const int SIZE = TILE * 2;
        private const int MARGIN = 5;   // pixels left empty round a tile, so that neighbours don't show in the smaller mip levels

        /// <summary>Where a tile lies: left, right, bottom, top, half a texel in.</summary>
        public static Vector4 Tile(int x, int y) => new Vector4(x * 0.5f + 0.001f, x * 0.5f + 0.499f, y * 0.5f + 0.001f, y * 0.5f + 0.499f);

        /// <summary>SIZE*SIZE*2 bytes, bottom row first, R and G interleaved.</summary>
        public static byte[] Build(int seed)
        {
            float[] cov = new float[SIZE * SIZE], tone = new float[SIZE * SIZE];
            TreeRng rng = new TreeRng(seed);
            PaintCoins(cov, tone, rng);
            PaintBlades(cov, tone, rng);
            PaintPlume(cov, tone, rng);
            PaintStrands(cov, tone, rng);
            byte[] data = new byte[SIZE * SIZE * 2];
            for (int i = 0; i < cov.Length; i++)
            {
                data[i * 2] = (byte)Mathf.RoundToInt(Mathf.Clamp01(cov[i]) * 255f);
                data[i * 2 + 1] = (byte)Mathf.RoundToInt(Mathf.Clamp01(tone[i]) * 255f);
            }
            return data;
        }

        // One leaf of a single flat tone from its foot in a direction. fat: where it is widest, 0 at the foot .. 1 at the tip.
        // A strand's leaves go on at the other end of the tile when they leave it (wraps).
        private static void Leaf(float[] cov, float[] tone, int tileX, int tileY, float px, float py, float angle, float length, float halfWidth, float fat, float round, float leafTone, bool wraps = false)
        {
            float ca = Mathf.Cos(angle), sa = Mathf.Sin(angle);
            int x0 = Mathf.Max(MARGIN, Mathf.FloorToInt(px - length - 2f)), x1 = Mathf.Min(TILE - 1 - MARGIN, Mathf.CeilToInt(px + length + 2f));
            int y0 = Mathf.FloorToInt(py - length - 2f), y1 = Mathf.CeilToInt(py + length + 2f);
            if (!wraps)
            {
                y0 = Mathf.Max(MARGIN, y0);
                y1 = Mathf.Min(TILE - 1 - MARGIN, y1);
            }
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    float dx = x + 0.5f - px, dy = y + 0.5f - py, along = (dx * ca + dy * sa) / length;
                    if (along <= 0f || along >= 1f) continue;
                    float bend = along < fat ? along / fat * 0.5f : 0.5f + (along - fat) / (1f - fat) * 0.5f;
                    float c = Mathf.Clamp01(halfWidth * Mathf.Pow(Mathf.Sin(Mathf.PI * bend), round) - Mathf.Abs(dy * ca - dx * sa) + 0.5f);
                    if (c <= 0f) continue;
                    int i = (tileY + (y + TILE) % TILE) * SIZE + tileX + x;
                    cov[i] = Mathf.Max(cov[i], c);
                    tone[i] = Mathf.Lerp(tone[i], leafTone, c);
                }
        }

        // Round leaves on short twigs, darker ones behind.
        private static void PaintCoins(float[] cov, float[] tone, TreeRng rng)
        {
            const float HALF = TILE * 0.5f;
            const int TWIGS = 11;
            for (int pass = 0; pass < 2; pass++)
                for (int t = 0; t < TWIGS; t++)
                {
                    float a = (t + rng.Range(-0.3f, 0.3f) + pass * 0.5f) * 6.283f / TWIGS, reach = HALF * rng.Range(0.62f, 0.86f) * (pass == 0 ? 1f : 0.84f);
                    Leaf(cov, tone, 0, 0, HALF, HALF, a, reach + 8f, 4f, 0.4f, 0.5f, 0.15f);
                    for (float d = 10f; d < reach; d += 27f)
                        for (int side = -1; side <= 1; side += 2)
                        {
                            float length = rng.Range(44f, 64f), turn = a + side * rng.Range(0.5f, 1.2f);
                            Leaf(cov, tone, 0, 0, HALF + Mathf.Cos(a) * d, HALF + Mathf.Sin(a) * d, turn, length, length * 0.42f, 0.58f, 0.52f, pass == 0 ? rng.Range(0f, 0.5f) : rng.Range(0.3f, 1f));
                        }
                }
        }

        // Long blades that burst from the middle.
        private static void PaintBlades(float[] cov, float[] tone, TreeRng rng)
        {
            const float HALF = TILE * 0.5f;
            const int BLADES = 15;
            for (int pass = 0; pass < 3; pass++)
                for (int i = 0; i < BLADES; i++)
                {
                    float a = (i + pass / 3f + rng.Range(-0.35f, 0.35f)) * 6.283f / BLADES;
                    float length = HALF * (pass == 0 ? rng.Range(0.8f, 0.97f) : pass == 1 ? rng.Range(0.6f, 0.85f) : rng.Range(0.35f, 0.55f));
                    Leaf(cov, tone, TILE, 0, HALF, HALF, a, length, rng.Range(12f, 18f), 0.42f, 0.85f, Mathf.Clamp01(pass * 0.32f + rng.Range(0f, 0.4f)));
                }
        }

        // A rib from bottom to top with leaflets that sweep toward the tip.
        private static void PaintPlume(float[] cov, float[] tone, TreeRng rng)
        {
            const float MIDDLE = TILE * 0.5f;
            const int LEAFLETS = 25;
            for (int i = 0; i < LEAFLETS; i++)
            {
                float u = i / (LEAFLETS - 1f), y = 14f + u * TILE * 0.86f;
                float reach = TILE * 0.5f * Mathf.Pow(Mathf.Sin(Mathf.PI * Mathf.Lerp(0.16f, 0.93f, Mathf.Pow(u, 0.8f))), 0.75f);
                for (int side = -1; side <= 1; side += 2)
                    Leaf(cov, tone, 0, TILE, MIDDLE, y + side * 4f, Mathf.PI * 0.5f - side * Mathf.Lerp(1.15f, 0.55f, u) + rng.Range(-0.07f, 0.07f), reach * rng.Range(0.94f, 1.1f), rng.Range(12f, 15f), 0.45f, 0.7f, rng.Range(0.15f, 1f));
            }
            Leaf(cov, tone, 0, TILE, MIDDLE, 2f, Mathf.PI * 0.5f, TILE * 0.97f, 7f, 0.1f, 0.4f, 0.75f);
        }

        // Three strands with small leaves in pairs that hang to the tile's foot. They meet themselves at its ends.
        private static void PaintStrands(float[] cov, float[] tone, TreeRng rng)
        {
            const int PAIRS = 13;
            for (int strand = 0; strand < 3; strand++)
            {
                float middle = TILE * (0.2f + 0.3f * strand), wave = rng.Range(0f, 6.283f);
                float At(float y) => middle + Mathf.Sin(y / TILE * 6.283f + wave) * 16f;
                for (int i = 0; i < 32; i++)
                    Leaf(cov, tone, TILE, TILE, At(i * 16f), i * 16f + 20f, -Mathf.PI * 0.5f, 26f, 3.4f, 0.5f, 0.2f, 0.3f, true);
                for (int i = 0; i < PAIRS; i++)
                    for (int side = -1; side <= 1; side += 2)
                    {
                        float y = (i + rng.Range(-0.2f, 0.2f) + (side > 0 ? 0.4f : 0f)) * TILE / PAIRS;
                        Leaf(cov, tone, TILE, TILE, At(y), y, -Mathf.PI * 0.5f + side * rng.Range(0.45f, 0.85f), rng.Range(58f, 78f), rng.Range(12f, 16f), 0.45f, 0.7f, rng.Range(0.1f, 1f), true);
                    }
            }
        }
    }
}
