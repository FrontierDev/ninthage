using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// The per-tile form map baked at export from the final 1 m heights: 257 x 257 RGBA8 (linear), texel (j, k) at the
    /// tile's heightmap sample (j, k). R fine convexity and G broad convexity (0.5 = flat, above = ridge, below = hollow),
    /// B sky visibility (1 = open sky), A dark streaks running downhill from small hollows. Every texel reads heights within
    /// REACH metres, so neighbouring tiles agree at their shared edges.
    /// </summary>
    internal static class TerrainTileForm
    {
        internal const int SIDE = 257;
        internal const int REACH = 20;                  // metres of exact heights needed around the tile
        private const int FINE_RADIUS = 2;              // box radius (m) of the fine convexity
        private const float FINE_RANGE = 1.5f;          // metres of fine convexity at full R
        private const int BROAD_RADIUS = 12;            // box radius (m) of the broad convexity
        private const float BROAD_RANGE = 6f;           // metres of broad convexity at full G
        private const int SKY_DIRECTIONS = 8;
        private static readonly int[] SKY_STEPS = { 1, 2, 3, 4, 6, 8, 12, 16 };   // metres; the last is the horizon reach
        private const int SLOPE_RADIUS = 4;             // box radius (m) of the heights the streak direction is taken from
        private const float HOLLOW_DEPTH = 1f;          // metres of fine hollow that starts a full-strength streak
        private const int STREAK_METRES = 16;           // how far a streak runs downhill, fading to nothing

        /// <summary>
        /// Bakes the form map from a side x side detailed field (world metres) whose tile sample (0, 0) is at field sample
        /// (margin, margin). The field must be exact within REACH metres of the tile.
        /// </summary>
        internal static byte[] Bake(float[] field, int side, int margin)
        {
            var count = side * side;
            var fineMean = BoxMean(field, side, FINE_RADIUS);
            var broadMean = BoxMean(field, side, BROAD_RADIUS);
            var slopeMean = BoxMean(field, side, SLOPE_RADIUS);
            var hollow = new float[count];
            for (var i = 0; i < count; i++) hollow[i] = Mathf.Clamp01((fineMean[i] - field[i]) / HOLLOW_DEPTH);

            var pixels = new byte[SIDE * SIDE * 4];
            for (var k = 0; k < SIDE; k++)
                for (var j = 0; j < SIDE; j++)
                {
                    int fj = j + margin, fk = k + margin, i = fk * side + fj;
                    var h = field[i];

                    var sky = 0f;
                    for (var a = 0; a < SKY_DIRECTIONS; a++)
                    {
                        var angle = a * 2f * Mathf.PI / SKY_DIRECTIONS;
                        float dx = Mathf.Cos(angle), dz = Mathf.Sin(angle), rise = 0f;
                        foreach (var step in SKY_STEPS)
                            rise = Mathf.Max(rise, (TerrainTileDetail.Bilinear(field, side, fj, fk, dx * step, dz * step) - h) / step);
                        sky += 1f - rise / Mathf.Sqrt(1f + rise * rise);
                    }
                    sky /= SKY_DIRECTIONS;

                    var gx = (slopeMean[i + 1] - slopeMean[i - 1]) * 0.5f;
                    var gz = (slopeMean[i + side] - slopeMean[i - side]) * 0.5f;
                    var length = Mathf.Sqrt(gx * gx + gz * gz);
                    var streak = 0f;
                    if (length > 1e-6f)
                    {
                        float upX = gx / length, upZ = gz / length;
                        for (var step = 1; step <= STREAK_METRES; step++)
                            streak = Mathf.Max(streak, TerrainTileDetail.Bilinear(hollow, side, fj, fk, upX * step, upZ * step)
                                * (1f - step / (STREAK_METRES + 1f)));
                    }

                    var o = (k * SIDE + j) * 4;
                    pixels[o] = Encode(0.5f + 0.5f * Mathf.Clamp((h - fineMean[i]) / FINE_RANGE, -1f, 1f));
                    pixels[o + 1] = Encode(0.5f + 0.5f * Mathf.Clamp((h - broadMean[i]) / BROAD_RANGE, -1f, 1f));
                    pixels[o + 2] = Encode(sky);
                    pixels[o + 3] = Encode(streak);
                }
            return pixels;
        }

        private static byte Encode(float value) => (byte)Mathf.RoundToInt(Mathf.Clamp01(value) * 255f);

        // Mean over the (2 radius + 1) square around each sample, with the field's edge samples repeated outside it. Each
        // mean adds the same samples in the same order wherever the tile sits, so neighbouring tiles get identical values.
        private static float[] BoxMean(float[] field, int side, int radius)
        {
            var rows = new float[side * side];
            for (var k = 0; k < side; k++)
                for (var j = 0; j < side; j++)
                {
                    var sum = 0f;
                    for (var d = -radius; d <= radius; d++) sum += field[k * side + Mathf.Clamp(j + d, 0, side - 1)];
                    rows[k * side + j] = sum;
                }
            var mean = new float[side * side];
            var area = (2 * radius + 1) * (2 * radius + 1);
            for (var k = 0; k < side; k++)
                for (var j = 0; j < side; j++)
                {
                    var sum = 0f;
                    for (var d = -radius; d <= radius; d++) sum += rows[Mathf.Clamp(k + d, 0, side - 1) * side + j];
                    mean[k * side + j] = sum / area;
                }
            return mean;
        }
    }
}
