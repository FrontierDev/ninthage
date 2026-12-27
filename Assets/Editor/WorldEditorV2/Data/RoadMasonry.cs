using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// The pictures of stonework that Ninth Age/Masonry draws on simple meshes, so that no stone needs a mesh of its own: heights the
    /// shader moves the surface by, their slopes, and a number of each stone's own. Every picture repeats without a seam.
    /// </summary>
    internal static class RoadMasonry
    {
        internal const int SIDE = 1024;
        internal const int PICTURES = 3;
        internal const int COURSED = 0;                 // walls: rows of squared stones, TILE metres of them across and up
        internal const int RUNS = 1;                    // ROWS separate rows of stones: the odd ones EVEN stones alike, the others uneven
        internal const int SINGLE = 2;                  // one stone
        internal const float TILE = 4f;                 // metres of wall the first picture shows
        internal const int ROWS = 8, EVEN = 10;
        internal const float UNEVEN = 0.8f;             // average length of an uneven stone in a row, in metres where the picture shows TILE

        private const string PATH = "Assets/Materials/tex_road_masonry_1.asset";   // raise the number when the pictures change
        private const int COURSES = 12;
        private const float MAX_SLOPE = 150f;           // heights a picture's width, the steepest it holds (NA_MASONRY_SLOPE in the shader)

        private struct Block
        {
            internal Vector2 Middle, Half;
            internal int Key;
        }

        /// <summary>The pictures, made and saved the first time they are asked for.</summary>
        internal static Texture2DArray Pictures()
        {
            var pictures = AssetDatabase.LoadAssetAtPath<Texture2DArray>(PATH);
            if (pictures != null) return pictures;
            pictures = new Texture2DArray(SIDE, SIDE, PICTURES, TextureFormat.RGBA32, true, true)
            {
                name = "tex_road_masonry", filterMode = FilterMode.Trilinear, wrapMode = TextureWrapMode.Repeat, anisoLevel = 8
            };
            for (var i = 0; i < PICTURES; i++) pictures.SetPixelData(Pixels(i), 0, i);
            pictures.Apply(true, false);
            AssetDatabase.CreateAsset(pictures, PATH);
            return pictures;
        }

        /// <summary>SIDE x SIDE texels of four bytes: slope across and up (its square root, about 0.5), height 0..1, and a number of each stone's own.</summary>
        internal static byte[] Pixels(int picture)
        {
            const int S = SIDE;
            var rows = Rows(picture);
            var single = picture == SINGLE;
            float joint = single ? 0.02f : 0.011f, round = single ? 0.16f : 0.03f;
            var heights = new float[S * S];
            var owns = new float[S * S];
            for (var v = 0; v < S; v++)
                for (var u = 0; u < S; u++)
                {
                    var p = new Vector2((u + 0.5f) * TILE / S, (v + 0.5f) * TILE / S);
                    // The outlines waver a little, as broken stone does.
                    var at = p + (single ? 0.12f : 0.022f) * new Vector2(Ripple(p, single ? 9 : 34, 951u) - 0.5f, Ripple(p, single ? 9 : 34, 952u) - 0.5f);
                    at = new Vector2(Mathf.Repeat(at.x, TILE), Mathf.Repeat(at.y, TILE));
                    var block = Find(rows, at, out var off);
                    // Metres to the stone's side, with its corners rounded.
                    var q = new Vector2(Mathf.Abs(off.x) - block.Half.x + round, Mathf.Abs(off.y) - block.Half.y + round);
                    var side = round - new Vector2(Mathf.Max(0f, q.x), Mathf.Max(0f, q.y)).magnitude - Mathf.Min(0f, Mathf.Max(q.x, q.y));
                    var t = Mathf.Clamp01((side - joint) / ((single ? 0.12f : 0.022f) + 0.03f * Hash(block.Key, 3, 953u)));
                    var dome = Mathf.Sqrt(1f - (1f - t) * (1f - t));
                    // Each stands out a little more or less, leans a little, and has a rough face.
                    var lean = new Vector2(2f * Hash(block.Key, 4, 953u) - 1f, 2f * Hash(block.Key, 5, 953u) - 1f);
                    var rough = 0.55f * Ripple(p, 23, 954u) + 0.3f * Ripple(p, 61, 955u) + 0.15f * Ripple(p, 150, 956u);
                    var h = dome * (0.78f + 0.22f * Hash(block.Key, 6, 953u) + (single ? 0.02f : 0.3f) * Vector2.Dot(off, lean) - 0.42f * (rough - 0.3f)) - 0.06f * (1f - dome) * Ripple(p, 150, 957u);
                    heights[v * S + u] = Mathf.Clamp01(0.08f + 0.92f * h);
                    owns[v * S + u] = Hash(block.Key, 7, 953u);
                }
            var pixels = new byte[S * S * 4];
            for (var v = 0; v < S; v++)
                for (var u = 0; u < S; u++)
                {
                    float Height(int du, int dv) => heights[(v + dv + S) % S * S + (u + du + S) % S];
                    var texel = (v * S + u) * 4;
                    pixels[texel] = Slope((Height(1, 0) - Height(-1, 0)) * 0.5f * S);
                    pixels[texel + 1] = Slope((Height(0, 1) - Height(0, -1)) * 0.5f * S);
                    pixels[texel + 2] = Byte(Height(0, 0));
                    pixels[texel + 3] = Byte(owns[v * S + u]);
                }
            return pixels;
        }

        // Each row's stones from left to right; the first may reach over the picture's left side, and comes back at its right.
        private static List<List<Block>> Rows(int picture)
        {
            var rows = new List<List<Block>>();
            if (picture == SINGLE)
            {
                rows.Add(new List<Block> { new Block { Middle = new Vector2(0.5f * TILE, 0.5f * TILE), Half = new Vector2(0.5f * TILE, 0.5f * TILE), Key = 1 } });
                return rows;
            }
            var count = picture == RUNS ? ROWS : COURSES;
            var heights = Shares(count, picture == RUNS ? 1f : 0.62f, 11);
            var low = 0f;
            for (var row = 0; row < count; row++)
            {
                var even = picture == RUNS && (row & 1) == 1;
                var number = even ? EVEN : Mathf.RoundToInt(TILE / (picture == RUNS ? UNEVEN : 0.62f)) + (picture == RUNS ? 0 : row % 3 - 1);
                var lengths = Shares(number, even ? 0.9f : 0.5f, 100 * picture + row + 20);
                var from = picture == RUNS ? 0f : Hash(row, 1, 958u) * TILE / number;
                var blocks = new List<Block>();
                for (var i = 0; i < number; i++)
                {
                    var key = 10000 * picture + 100 * row + 2 * i;
                    var half = new Vector2(0.5f * lengths[i], 0.5f * heights[row]);
                    // Here and there two flat stones lie where one would.
                    if (picture == COURSED && Hash(key, 2, 958u) < 0.05f)
                    {
                        var share = Mathf.Lerp(0.38f, 0.62f, Hash(key, 8, 958u));
                        blocks.Add(new Block { Middle = new Vector2(from + half.x, low + half.y * share), Half = new Vector2(half.x, half.y * share), Key = key });
                        blocks.Add(new Block { Middle = new Vector2(from + half.x, low + half.y * (1f + share)), Half = new Vector2(half.x, half.y * (1f - share)), Key = key + 1 });
                    }
                    else blocks.Add(new Block { Middle = new Vector2(from + half.x, low + half.y), Half = half, Key = key });
                    from += lengths[i];
                }
                rows.Add(blocks);
                low += heights[row];
            }
            return rows;
        }

        // `count` lengths that add up to TILE, the shortest `least` of the longest.
        private static float[] Shares(int count, float least, int key)
        {
            var shares = new float[count];
            var sum = 0f;
            for (var i = 0; i < count; i++) sum += shares[i] = Mathf.Lerp(least, 1f, Hash(i, key, 959u));
            for (var i = 0; i < count; i++) shares[i] *= TILE / sum;
            return shares;
        }

        // The stone at a place, and how far from its middle that is.
        private static Block Find(List<List<Block>> rows, Vector2 at, out Vector2 off)
        {
            var best = default(Block);
            off = default;
            var least = float.MaxValue;
            foreach (var row in rows)
            {
                var first = row[0];
                if (Mathf.Abs(at.y - first.Middle.y) > TILE / rows.Count * 2f) continue;
                foreach (var block in row)
                {
                    var d = at - block.Middle;
                    if (d.x > 0.5f * TILE) d.x -= TILE;
                    if (d.x < -0.5f * TILE) d.x += TILE;
                    var outside = Mathf.Max(Mathf.Abs(d.x) - block.Half.x, Mathf.Abs(d.y) - block.Half.y);
                    if (outside >= least) continue;
                    (least, best, off) = (outside, block, d);
                }
            }
            return best;
        }

        private static byte Slope(float slope) => Byte(0.5f + 0.5f * Mathf.Sign(slope) * Mathf.Sqrt(Mathf.Min(1f, Mathf.Abs(slope) / MAX_SLOPE)));

        private static byte Byte(float share) => (byte)Mathf.RoundToInt(Mathf.Clamp01(share) * 255f);

        // Smooth noise 0..1 that repeats with the picture, `across` bumps along it.
        private static float Ripple(Vector2 p, int across, uint seed)
        {
            float x = p.x / TILE * across, z = p.y / TILE * across;
            int i = Mathf.FloorToInt(x), j = Mathf.FloorToInt(z);
            float fx = x - i, fz = z - j;
            fx = fx * fx * (3f - 2f * fx);
            fz = fz * fz * (3f - 2f * fz);
            float At(int a, int b) => Hash((a % across + across) % across, (b % across + across) % across, seed);
            return Mathf.Lerp(Mathf.Lerp(At(i, j), At(i + 1, j), fx), Mathf.Lerp(At(i, j + 1), At(i + 1, j + 1), fx), fz);
        }

        /// <summary>A number 0..1 that is always the same for the same stone, use and seed.</summary>
        internal static float Hash(int a, int b, uint seed)
        {
            unchecked
            {
                var h = seed * 2654435761u ^ (uint)a * 374761393u ^ (uint)b * 668265263u;
                h = (h ^ (h >> 13)) * 1274126177u;
                h ^= h >> 16;
                return (h & 0xFFFFFF) / (float)0x1000000;
            }
        }
    }
}
