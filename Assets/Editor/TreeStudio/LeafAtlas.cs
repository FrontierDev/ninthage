using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>
    /// The one leaf texture every tree shares: two 512 px tiles, two channels (R = coverage, G = per-leaf tone).
    /// Left: a leafy sprig cluster. Right: a conifer bough. Colour never comes from here; the shader takes it from the palette.
    /// </summary>
    internal static class LeafAtlas
    {
        public const int TILE = 512;
        public const int WIDTH = TILE * 2;
        public const int HEIGHT = TILE;

        /// <summary>WIDTH*HEIGHT*2 bytes, bottom row first, R and G interleaved.</summary>
        public static byte[] Build(int seed)
        {
            float[] cov = new float[WIDTH * HEIGHT];
            float[] tone = new float[WIDTH * HEIGHT];
            TreeRng rng = new TreeRng(seed);
            PaintSprigs(cov, tone, rng, 0);
            PaintBough(cov, tone, rng, TILE);
            DropLooseLeaves(cov, 0);
            DropLooseLeaves(cov, TILE);
            byte[] data = new byte[WIDTH * HEIGHT * 2];
            for (int i = 0; i < cov.Length; i++)
            {
                data[i * 2] = (byte)Mathf.RoundToInt(Mathf.Clamp01(cov[i]) * 255f);
                data[i * 2 + 1] = (byte)Mathf.RoundToInt(Mathf.Clamp01(tone[i]) * 255f);
            }
            return data;
        }

        // Keeps only what is joined to the middle of the tile. A leaf that touches nothing would float in the air beside the crown.
        private static void DropLooseLeaves(float[] cov, int tileX)
        {
            bool[] joined = new bool[cov.Length];
            Stack<int> open = new Stack<int>();
            for (int y = HEIGHT / 2 - 40; y < HEIGHT / 2 + 40; y++)
                for (int x = TILE / 2 - 40; x < TILE / 2 + 40; x++)
                    if (cov[y * WIDTH + tileX + x] >= 0.5f) { joined[y * WIDTH + tileX + x] = true; open.Push(y * WIDTH + tileX + x); }
            while (open.Count > 0)
            {
                int i = open.Pop(), x = i % WIDTH - tileX, y = i / WIDTH;
                for (int k = 0; k < 4; k++)
                {
                    int nx = x + (k == 0 ? 1 : k == 1 ? -1 : 0), ny = y + (k == 2 ? 1 : k == 3 ? -1 : 0);
                    if (nx < 0 || ny < 0 || nx >= TILE || ny >= HEIGHT) continue;
                    int j = ny * WIDTH + tileX + nx;
                    if (joined[j] || cov[j] < 0.5f) continue;
                    joined[j] = true;
                    open.Push(j);
                }
            }
            for (int y = 0; y < HEIGHT; y++)
                for (int x = 0; x < TILE; x++)
                {
                    int i = y * WIDTH + tileX + x;
                    if (!joined[i] && cov[i] >= 0.5f) cov[i] = 0f;
                }
        }

        // One leaf or needle: a pointed stroke of a single flat tone, painted over what is already there.
        private static void Stroke(float[] cov, float[] tone, int tileX, float px, float py, float angle, float length, float halfWidth, float leafTone)
        {
            float ca = Mathf.Cos(angle), sa = Mathf.Sin(angle);
            int x0 = Mathf.Max(tileX + 3, Mathf.FloorToInt(px - length - 2f)), x1 = Mathf.Min(tileX + TILE - 4, Mathf.CeilToInt(px + length + 2f));
            int y0 = Mathf.Max(3, Mathf.FloorToInt(py - length - 2f)), y1 = Mathf.Min(HEIGHT - 4, Mathf.CeilToInt(py + length + 2f));
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    float dx = x + 0.5f - px, dy = y + 0.5f - py;
                    float along = (dx * ca + dy * sa) / length;
                    if (along <= 0f || along >= 1f) continue;
                    float w = halfWidth * Mathf.Pow(Mathf.Sin(Mathf.PI * Mathf.Pow(along, 0.8f)), 0.8f);
                    float c = Mathf.Clamp01(w - Mathf.Abs(dy * ca - dx * sa) + 0.5f);
                    if (c <= 0f) continue;
                    int i = y * WIDTH + x;
                    cov[i] = Mathf.Max(cov[i], c);
                    tone[i] = Mathf.Lerp(tone[i], leafTone, c);
                }
        }

        // Twigs radiate from the middle, leaves sit along them. Bare gaps between twig ends give the broken outline.
        private static void PaintSprigs(float[] cov, float[] tone, TreeRng rng, int tileX)
        {
            float half = TILE * 0.5f;
            const int TWIGS = 13;
            for (int pass = 0; pass < 2; pass++)          // a darker layer first, brighter leaves on top
                for (int t = 0; t < TWIGS; t++)
                {
                    float a = (t + rng.Range(-0.3f, 0.3f) + pass * 0.5f) * 6.283f / TWIGS;
                    float reach = half * rng.Range(0.6f, 0.9f) * (pass == 0 ? 1f : 0.86f);
                    float bend = rng.Range(-0.5f, 0.5f);
                    for (float d = 18f; d < reach; d += 17f)
                    {
                        float ang = a + bend * d / reach;
                        float x = tileX + half + Mathf.Cos(ang) * d, y = half + Mathf.Sin(ang) * d;
                        for (int side = -1; side <= 1; side += 2)
                        {
                            float len = rng.Range(40f, 62f) * Mathf.Lerp(1f, 0.78f, d / reach);
                            float tn = pass == 0 ? rng.Range(0f, 0.55f) : rng.Range(0.3f, 1f);
                            Stroke(cov, tone, tileX, x, y, ang + side * rng.Range(0.35f, 1.15f), len, len * rng.Range(0.2f, 0.28f), tn);
                        }
                    }
                }
        }

        // Stem from bottom to top, side TWIGS swept toward the tip, each one carrying short thick needle tufts.
        private static void PaintBough(float[] cov, float[] tone, TreeRng rng, int tileX)
        {
            float cx = tileX + TILE * 0.5f;
            for (int row = 0; row < 24; row++)
            {
                float u = row / 23f;
                float y = 10f + u * (TILE * 0.8f);
                float reach = TILE * 0.47f * Mathf.Sin(Mathf.PI * Mathf.Lerp(0.3f, 0.97f, u)) * rng.Range(0.72f, 1.08f) + 16f;
                for (int side = -1; side <= 1; side += 2)
                {
                    float a = Mathf.PI * 0.5f - side * rng.Range(0.75f, 1.05f);
                    for (float d = 4f; d < reach; d += 13f)
                    {
                        float x = cx + Mathf.Cos(a) * d, yy = y + Mathf.Sin(a) * d;
                        float tn = Mathf.Clamp01(0.2f + 0.45f * d / reach + rng.Range(-0.2f, 0.35f));
                        for (int k = -1; k <= 1; k++)
                            Stroke(cov, tone, tileX, x, yy, a + k * 0.6f + rng.Range(-0.2f, 0.2f), rng.Range(28f, 44f), rng.Range(4.5f, 7f), tn);
                    }
                }
            }
            for (int k = 0; k < 9; k++)
                Stroke(cov, tone, tileX, cx, TILE * 0.8f, Mathf.PI * 0.5f + (k - 4) * 0.16f, rng.Range(50f, 84f), 6f, rng.Range(0.4f, 1f));
        }
    }
}
