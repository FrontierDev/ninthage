using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>
    /// The one tiling bark texture every tree shares, 1.6 m wide by 2.4 m tall. R = tone, G and B = normal x and y, A = occlusion.
    /// Long broken plates divided by deep fissures, so trunks carry the same kind of relief as the cliffs.
    /// </summary>
    internal static class BarkTexture
    {
        public const int WIDTH = 512;
        public const int HEIGHT = 512;
        private const int COLUMNS = 13, ROWS = 4;

        public static byte[] Build(int seed)
        {
            float[] height = new float[WIDTH * HEIGHT];
            float[] tone = new float[WIDTH * HEIGHT];
            for (int y = 0; y < HEIGHT; y++)
                for (int x = 0; x < WIDTH; x++)
                {
                    float u = x / (float)WIDTH, v = y / (float)HEIGHT;
                    u += 0.035f * (Noise(u, v, 3, 4, seed) - 0.5f) + 0.012f * (Noise(u, v, 12, 10, seed + 1) - 0.5f);
                    v += 0.06f * (Noise(u, v, 9, 3, seed + 2) - 0.5f);
                    // Nearest and second nearest plate centre: the gap between them is the fissure.
                    float best = 9f, second = 9f; int id = 0;
                    int cx = Mathf.FloorToInt(u * COLUMNS), cy = Mathf.FloorToInt(v * ROWS);
                    for (int j = -1; j <= 1; j++)
                        for (int i = -1; i <= 1; i++)
                        {
                            int gx = Wrap(cx + i, COLUMNS), gy = Wrap(cy + j, ROWS), h = gy * COLUMNS + gx + seed * 101;
                            float dx = cx + i + 0.2f + 0.6f * TreeRng.Hash01(h * 2) - u * COLUMNS, dy = cy + j + 0.1f + 0.8f * TreeRng.Hash01(h * 2 + 1) - v * ROWS;
                            float d = Mathf.Sqrt(dx * dx + dy * dy * 0.7f);
                            if (d < best) { second = best; best = d; id = h; } else if (d < second) second = d;
                        }
                    float plate = Smooth(0.02f, 0.34f, second - best);
                    float grain = Noise(u, v, 42, 7, seed + 3), fine = Noise(u, v, 90, 34, seed + 4);
                    int k = y * WIDTH + x;
                    height[k] = plate * (0.72f + 0.28f * TreeRng.Hash01(id + 7)) + 0.16f * grain + 0.07f * fine;
                    tone[k] = Mathf.Clamp01(0.2f + 0.36f * plate + 0.2f * (TreeRng.Hash01(id + 31) - 0.5f) + 0.36f * (grain - 0.5f) + 0.16f * (fine - 0.5f) + 0.1f);
                }
            byte[] data = new byte[WIDTH * HEIGHT * 4];
            for (int y = 0; y < HEIGHT; y++)
                for (int x = 0; x < WIDTH; x++)
                {
                    int k = y * WIDTH + x;
                    float hx = height[y * WIDTH + Wrap(x + 1, WIDTH)] - height[y * WIDTH + Wrap(x - 1, WIDTH)];
                    float hy = height[Wrap(y + 1, HEIGHT) * WIDTH + x] - height[Wrap(y - 1, HEIGHT) * WIDTH + x];
                    Vector3 n = new Vector3(-hx * 5f, -hy * 3.5f, 1f).normalized;
                    data[k * 4] = Byte(tone[k]);
                    data[k * 4 + 1] = Byte(n.x * 0.5f + 0.5f);
                    data[k * 4 + 2] = Byte(n.y * 0.5f + 0.5f);
                    data[k * 4 + 3] = Byte(Mathf.Lerp(0.3f, 1f, Mathf.Clamp01(height[k] * 1.25f)));
                }
            return data;
        }

        // 0 below a, 1 above b, eased between them. (Mathf.SmoothStep is a different thing: it blends a into b.)
        private static float Smooth(float a, float b, float v)
        {
            float t = Mathf.InverseLerp(a, b, v);
            return t * t * (3f - 2f * t);
        }

        private static byte Byte(float v) => (byte)Mathf.RoundToInt(Mathf.Clamp01(v) * 255f);
        private static int Wrap(int i, int n) => ((i % n) + n) % n;

        // Smooth value noise that repeats after nx by ny cells.
        private static float Noise(float u, float v, int nx, int ny, int seed)
        {
            float x = u * nx, y = v * ny;
            int ix = Mathf.FloorToInt(x), iy = Mathf.FloorToInt(y);
            float fx = x - ix, fy = y - iy;
            fx = fx * fx * (3f - 2f * fx); fy = fy * fy * (3f - 2f * fy);
            float A(int i, int j) => TreeRng.Hash01((Wrap(iy + j, ny) * nx + Wrap(ix + i, nx)) * 13 + seed * 7919);
            return Mathf.Lerp(Mathf.Lerp(A(0, 0), A(1, 0), fx), Mathf.Lerp(A(0, 1), A(1, 1), fx), fy);
        }
    }
}
