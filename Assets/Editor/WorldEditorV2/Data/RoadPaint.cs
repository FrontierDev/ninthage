using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// The paint a road leaves on the ground: dirt under every road and on dirt paths, gravel on gravel roads, no grass or loose
    /// stones on it, feathered into the ground beside it. <see cref="Of"/> works out where, from the road alone;
    /// <see cref="Apply"/> writes it into the tile's control, weights and cover maps over what Auto-Paint left.
    /// </summary>
    internal static class RoadPaint
    {
        private const int R = TerrainChunkExport.HEIGHTMAP_RESOLUTION;
        private const int CHUNK = TerrainChunkExport.CHUNK_METRES;
        private const float VERGE = 0.4f;       // metres past the surface that the paint is still full
        private const float FEATHER = 0.8f;     // metres over which it fades into the ground beside
        private const byte NONE = 255;
        private const float MIN_WEIGHT = 0.004f;

        /// <summary>Where a tile is painted for roads: a share 0..1 and the material (1 dirt, 2 gravel) at each sample. Samples are R x R, row = Z.</summary>
        internal sealed class Footprint
        {
            internal float[] Weight;
            internal byte[] Kind;
        }

        /// <summary>The footprint of <paramref name="roads"/> on tile (x, z), or null when none touches it.</summary>
        internal static Footprint Of(IReadOnlyList<Road> roads, int x, int z)
        {
            var weight = new float[R * R];
            var kind = new byte[R * R];
            var any = false;
            int originX = x * CHUNK - CHUNK / 2, originZ = z * CHUNK - CHUNK / 2;
            foreach (var road in roads)
            {
                var course = road.Course;
                if (course == null || course.Count < 2) continue;
                var seed = (uint)road.Seed;
                var wear = road.Wear;
                var material = road.Surface == RoadSurface.Gravel ? (byte)2 : (byte)1;
                var extra = road.Surface == RoadSurface.Dirt ? 0.3f : 0f;   // a dirt path is its paint, so it is a little wider
                for (var i = 0; i + 1 < course.Count; i++)
                {
                    Vector2 a = course[i].Position, b = course[i + 1].Position;
                    var half = Mathf.Max(course[i].HalfWidth, course[i + 1].HalfWidth);
                    var reach = half + extra + VERGE + FEATHER + wear.EdgeErosion;
                    int x0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(a.x, b.x) - reach) - originX), x1 = Mathf.Min(R - 1, Mathf.CeilToInt(Mathf.Max(a.x, b.x) + reach) - originX);
                    int z0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(a.y, b.y) - reach) - originZ), z1 = Mathf.Min(R - 1, Mathf.CeilToInt(Mathf.Max(a.y, b.y) + reach) - originZ);
                    if (x0 > x1 || z0 > z1) continue;
                    var ab = b - a;
                    var length2 = Mathf.Max(1e-6f, ab.sqrMagnitude);
                    for (var k = z0; k <= z1; k++)
                        for (var j = x0; j <= x1; j++)
                        {
                            float wx = originX + j, wz = originZ + k;
                            var t = Mathf.Clamp01(((wx - a.x) * ab.x + (wz - a.y) * ab.y) / length2);
                            var dx = wx - (a.x + ab.x * t);
                            var dz = wz - (a.y + ab.y * t);
                            var h = Mathf.Lerp(course[i].HalfWidth, course[i + 1].HalfWidth, t) + extra;
                            // Ragged edges: the more eroded the road, the more the line of the paint wanders.
                            var d = Mathf.Sqrt(dx * dx + dz * dz) + (TerrainTileDetail.Noise(wx * 0.7f, wz * 0.7f, seed) - 0.5f) * wear.EdgeErosion * 1.2f;
                            var share = 1f - Smooth((d - h * 0.9f) / (h * 0.1f + VERGE + FEATHER));
                            // Grass creeps over a paint that is not kept up.
                            share *= 1f - 0.6f * wear.Overgrowth * TerrainTileDetail.Noise(wx * 0.35f, wz * 0.35f, seed + 1u);
                            var s = k * R + j;
                            if (share <= weight[s]) continue;
                            weight[s] = share;
                            kind[s] = material;
                            any |= share > MIN_WEIGHT;
                        }
                }
            }
            return any ? new Footprint { Weight = weight, Kind = kind } : null;
        }

        /// <summary>
        /// Writes the footprint into the tile's control, weights and cover maps: the road's material takes its share of each
        /// sample and the old materials share the rest, and the grass and stone densities fall by the same share. The maps must exist
        /// (Auto-Paint made them). Does nothing for a sample whose material id is negative.
        /// </summary>
        internal static void Apply(TerrainData data, Footprint footprint, int dirt, int gravel)
        {
            if (!TerrainTileMaps.TryGetControl(data, out var control, out var weights) || !TerrainTileMaps.TryGetCover(data, out var cover)) return;
            var ids = control.GetRawTextureData<byte>();
            var shares = weights.GetRawTextureData<byte>();
            var covers = cover.GetRawTextureData<byte>();
            var candidates = new List<(int Id, float Weight)>(4);
            for (var i = 0; i < R * R; i++)
            {
                var w = footprint.Weight[i];
                if (w <= MIN_WEIGHT) continue;
                var id = footprint.Kind[i] == 2 ? gravel : dirt;
                if (id < 0) continue;
                var p = i * 4;
                candidates.Clear();
                candidates.Add((id, w));
                for (var slot = 0; slot < 3; slot++)
                {
                    var old = ids[p + slot];
                    var share = shares[p + slot] / 255f * (1f - w);
                    if (old == NONE || share <= 0f) continue;
                    var at = candidates.FindIndex(c => c.Id == old);
                    if (at >= 0) candidates[at] = (old, candidates[at].Weight + share);
                    else candidates.Add((old, share));
                }
                candidates.Sort((a, b) => b.Weight.CompareTo(a.Weight));
                var kept = Math.Min(3, candidates.Count);
                var sum = 0f;
                for (var c = 0; c < kept; c++) sum += candidates[c].Weight;
                var left = 255;
                for (var slot = 0; slot < 3; slot++)
                {
                    if (slot >= kept)
                    {
                        ids[p + slot] = NONE;
                        shares[p + slot] = 0;
                        continue;
                    }
                    var value = slot == kept - 1 ? left : Mathf.RoundToInt(candidates[slot].Weight / sum * 255f);
                    value = Mathf.Clamp(value, 0, left);
                    ids[p + slot] = (byte)candidates[slot].Id;
                    shares[p + slot] = (byte)value;
                    left -= value;
                }
                // Nothing grows or lies on a road.
                covers[p] = (byte)Mathf.RoundToInt(covers[p] * (1f - w));
                covers[p + 1] = (byte)Mathf.RoundToInt(covers[p + 1] * (1f - w));
                if (w > 0.5f) covers[p + 2] = NONE;
            }
            control.Apply(false, false);
            weights.Apply(false, false);
            cover.Apply(false, false);
            EditorUtility.SetDirty(control);
            EditorUtility.SetDirty(weights);
            EditorUtility.SetDirty(cover);
            EditorUtility.SetDirty(data);
            AssetDatabase.SaveAssetIfDirty(data);
        }

        private static float Smooth(float t)
        {
            t = Mathf.Clamp01(t);
            return t * t * (3f - 2f * t);
        }
    }
}
