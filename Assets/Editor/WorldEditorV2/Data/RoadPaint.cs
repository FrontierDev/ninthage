using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// The maps from which the terrain draws roads in its own ground (TerrainRoad.hlsl). For every road near a tile they hold where
    /// its edge is, how wide it is, where the wheels run, whether it is dirt, gravel or cobbles, and how worn it is. They are drawn from the
    /// worked-out course, not from the 1 m paint maps, so a road follows its curve smoothly and Auto-Paint can't paint over it.
    /// </summary>
    internal static class RoadPaint
    {
        internal const string ROAD_NAME = "Road", WEAR_NAME = "Road Wear";
        internal const int SIDE = 513;                  // texels along a side: one every half metre, the last on the next tile's first

        private const int CHUNK = TerrainChunkExport.CHUNK_METRES;
        private const float SPACING = CHUNK / (float)(SIDE - 1);
        private const float REACH = 5f;                 // metres beyond a road's edge that are filled in (the shader looks up to 3)
        private const float PATH_VERGE = 0.1f, ROAD_VERGE = 0.3f;   // metres of bare ground beside the width that is walked or driven on

        private const float SLAB_BED = 0.45f;           // share of gravel in the earth under slabs

        /// <summary>A tile's maps, SIDE x SIDE texels, row = Z.</summary>
        internal sealed class Maps
        {
            internal ushort[] Road;   // four half floats a texel: metres to the edge, half width, half gauge, and what it is made of: 1 gravel, 0 earth, -1 cobbles
            internal byte[] Wear;     // four bytes a texel: ruts, overgrowth, lost surface, potholes
        }

        /// <summary>
        /// The maps of <paramref name="roads"/> on tile (x, z), or null when none comes near it. Under a bridge
        /// (<paramref name="bridges"/>, may be null) the ground is left alone. Where roads meet, their corners are rounded and the greater one
        /// (RoadLayout.Outranks) runs on through the other.
        /// </summary>
        internal static Maps Of(IReadOnlyList<Road> roads, IReadOnlyList<RoadBridge> bridges, int x, int z)
        {
            float originX = x * CHUNK - CHUNK / 2, originZ = z * CHUNK - CHUNK / 2;
            var edge = new float[SIDE * SIDE];      // metres to the edge of all roads together,
            Array.Fill(edge, REACH);
            var own = new float[SIDE * SIDE];       // to that of the road that is drawn there,
            var aside = new float[SIDE * SIDE];     // and to its middle
            var owner = new int[SIDE * SIDE];
            Array.Fill(owner, -1);
            float[] near = new float[SIDE * SIDE], half = new float[SIDE * SIDE];     // one road's edge, and half its width there,
            var past = new bool[SIDE * SIDE];       // and whether that is past an end in the middle of another road
            var rings = RoadLayout.Rings(roads);
            var any = false;
            for (var index = 0; index < roads.Count; index++)
            {
                var road = roads[index];
                var course = road.Course;
                if (course == null || course.Count < 2) continue;
                var broad = RoadLayout.Broad(road);
                var drawn = false;
                var along = 0f;
                for (var i = 0; i + 1 < course.Count; i++)
                {
                    Vector2 a = course[i].Position, b = course[i + 1].Position;
                    var ab = b - a;
                    var length2 = Mathf.Max(1e-6f, ab.sqrMagnitude);
                    var middle = along + 0.5f * Mathf.Sqrt(length2);
                    along += Mathf.Sqrt(length2);
                    if (RoadCrossings.Past(bridges, road.ID, middle, RoadCrossings.BEARING) > 0f)
                    {
                        // The ground under a bridge is no road, but the deck over it is drawn only on a tile that has maps.
                        any |= Mathf.Min(a.x, b.x) < originX + CHUNK && Mathf.Max(a.x, b.x) >= originX && Mathf.Min(a.y, b.y) < originZ + CHUNK && Mathf.Max(a.y, b.y) >= originZ;
                        continue;
                    }
                    var reach = Mathf.Max(course[i].HalfWidth, course[i + 1].HalfWidth) + ROAD_VERGE + REACH + broad;
                    int u0 = Mathf.Max(0, Mathf.FloorToInt((Mathf.Min(a.x, b.x) - reach - originX) / SPACING)), u1 = Mathf.Min(SIDE - 1, Mathf.CeilToInt((Mathf.Max(a.x, b.x) + reach - originX) / SPACING));
                    int v0 = Mathf.Max(0, Mathf.FloorToInt((Mathf.Min(a.y, b.y) - reach - originZ) / SPACING)), v1 = Mathf.Min(SIDE - 1, Mathf.CeilToInt((Mathf.Max(a.y, b.y) + reach - originZ) / SPACING));
                    for (var v = v0; v <= v1; v++)
                        for (var u = u0; u <= u1; u++)
                        {
                            float wx = originX + u * SPACING, wz = originZ + v * SPACING;
                            var t = Mathf.Clamp01(((wx - a.x) * ab.x + (wz - a.y) * ab.y) / length2);
                            float dx = wx - (a.x + ab.x * t), dz = wz - (a.y + ab.y * t);
                            var width = Width(road, Mathf.Lerp(course[i].HalfWidth, course[i + 1].HalfWidth, t), wx, wz);
                            var distance = Mathf.Sqrt(dx * dx + dz * dz) - width;
                            if (road.Shape == RoadShape.Area) distance = course[i].HalfWidth + RoadLayout.Box(road, new Vector2(wx, wz)) - width;
                            var texel = v * SIDE + u;
                            if (!drawn)
                            {
                                Array.Fill(near, float.PositiveInfinity);
                                drawn = true;
                            }
                            if (distance >= near[texel]) continue;
                            near[texel] = distance;
                            half[texel] = width;
                            past[texel] = RoadLayout.Past(road, i, t, new Vector2(wx, wz));
                        }
                }
                if (!drawn) continue;
                for (var i = 0; i < near.Length; i++)
                {
                    if (near[i] >= REACH + broad || past[i] || rings.Count > 0 && RoadLayout.InRing(rings, road, new Vector2(originX + i % SIDE * SPACING, originZ + i / SIDE * SPACING))) continue;
                    any |= near[i] < REACH;
                    if (owner[i] >= 0)
                    {
                        var other = roads[owner[i]];
                        edge[i] = RoadLayout.Blend(edge[i], near[i], RoadLayout.Corner(other, road));
                        if (near[i] < 0f && own[i] < 0f ? RoadLayout.Outranks(other, road) : near[i] >= own[i]) continue;
                    }
                    else edge[i] = near[i];
                    own[i] = near[i];
                    aside[i] = near[i] + half[i];
                    owner[i] = index;
                }
            }
            if (!any) return null;

            var maps = new Maps { Road = new ushort[SIDE * SIDE * 4], Wear = new byte[SIDE * SIDE * 4] };
            for (var i = 0; i < SIDE * SIDE; i++)
            {
                maps.Road[i * 4] = Mathf.FloatToHalf(Mathf.Min(edge[i], REACH));
                if (edge[i] >= REACH) continue;
                var road = roads[owner[i]];
                var wear = road.Wear;
                // The shader finds the way to the middle from these two, and the wheel tracks from that: they run on straight past a corner.
                maps.Road[i * 4 + 1] = Mathf.FloatToHalf(aside[i] - edge[i]);
                maps.Road[i * 4 + 2] = Mathf.FloatToHalf(road.Gauge * 0.5f);
                maps.Road[i * 4 + 3] = Mathf.FloatToHalf(Made(road.Surface));
                maps.Wear[i * 4] = Byte(wear.Ruts);
                maps.Wear[i * 4 + 1] = Byte(wear.Overgrowth);
                maps.Wear[i * 4 + 2] = Byte(wear.SurfaceLoss);
                maps.Wear[i * 4 + 3] = Byte(wear.Potholes);
            }
            return maps;
        }

        /// <summary>Metres from the middle of a road to its edge at a world X, Z, with the bare ground beside what is driven on.</summary>
        internal static float Width(Road road, float halfWidth, float x, float z)
        {
            var width = halfWidth + (road.Kind == RoadKind.DirtPath ? PATH_VERGE : ROAD_VERGE);
            // Worn edges: the road is narrower here and wider there, over several metres. The shader frays them finely.
            return width * (1f + road.Wear.EdgeErosion * 0.7f * (TerrainTileDetail.Noise(x / 7f, z / 7f, (uint)road.Seed) - 0.5f));
        }

        /// <summary>What a road is made of, as the maps hold it. Slabs are bedded in earth with some gravel in it.</summary>
        internal static float Made(RoadSurface surface) => surface switch
        {
            RoadSurface.Gravel => 1f,
            RoadSurface.Flagstone => SLAB_BED,
            RoadSurface.Cobble => -1f,
            _ => 0f
        };

        /// <summary>Whether a road has separate stones (RoadStones): slabs, or kerbs beside its cobbles.</summary>
        internal static bool IsPaved(Road road) => road.Surface == RoadSurface.Cobble || road.Surface == RoadSurface.Flagstone;

        /// <summary>Stores a tile's maps in its terrain data and gives back the textures; takes them out when <paramref name="maps"/> is null.</summary>
        internal static (Texture2D Road, Texture2D Wear) Write(TerrainData data, Maps maps)
        {
            var road = TerrainTileShore.Find(data, ROAD_NAME);
            var wear = TerrainTileShore.Find(data, WEAR_NAME);
            if (maps == null)
            {
                Remove(data, road);
                Remove(data, wear);
                return (null, null);
            }
            road = Fill(data, road, ROAD_NAME, SIDE, TextureFormat.RGBAHalf, false, maps.Road);
            wear = Fill(data, wear, WEAR_NAME, SIDE, TextureFormat.RGBA32, false, maps.Wear);
            return (road, wear);
        }

        /// <summary>Stores the map of a tile's separate stones (RoadStones) in its terrain data and gives back the texture; takes it out when <paramref name="map"/> is null.</summary>
        internal static Texture2D WriteStones(TerrainData data, byte[] map)
        {
            var texture = TerrainTileShore.Find(data, RoadStones.MAP_NAME);
            if (map != null) return Fill(data, texture, RoadStones.MAP_NAME, RoadStones.MAP_SIDE, TextureFormat.R8, true, map);
            Remove(data, texture);
            return null;
        }

        /// <summary>Whether the tile holds road maps.</summary>
        internal static bool Has(TerrainData data) => TerrainTileShore.Find(data, ROAD_NAME) != null;

        private static Texture2D Fill<T>(TerrainData data, Texture2D texture, string name, int side, TextureFormat format, bool mips, T[] pixels) where T : struct
        {
            if (texture == null)
            {
                texture = new Texture2D(side, side, format, mips, true) { name = name, filterMode = mips ? FilterMode.Trilinear : FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
                AssetDatabase.AddObjectToAsset(texture, data);
            }
            texture.SetPixelData(pixels, 0);
            texture.Apply(mips, false);
            EditorUtility.SetDirty(texture);
            EditorUtility.SetDirty(data);
            return texture;
        }

        private static void Remove(TerrainData data, Texture2D texture)
        {
            if (texture == null) return;
            AssetDatabase.RemoveObjectFromAsset(texture);
            UnityEngine.Object.DestroyImmediate(texture, true);
            EditorUtility.SetDirty(data);
        }

        private static byte Byte(float share) => (byte)Mathf.RoundToInt(Mathf.Clamp01(share) * 255f);
    }
}
