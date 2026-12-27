using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// Water's effect on one exported tile's ground, kept in two sub-assets of its TerrainData, 257 x 257, row = Z, sample
    /// (j, k) at the terrain sample of the same index. Shore Heights (RGFloat): R the height before water shaped it, G the
    /// height the shaping wrote, both as the terrain stores them (0..1). Shaping always starts from R, so applying water again
    /// never erodes twice and moving a lake puts the old shore back. Shore Map (RGBAFloat), read by Auto-Paint: R the water
    /// surface in world metres, G edge, B exposure, A soil (WaterShore.Result). In a marsh R is the water in the ground, open water where
    /// the ground is lower, and A is MARSH plus how far the ground has turned into marsh, 0..1. A tile away from water has neither.
    /// </summary>
    internal static class TerrainTileShore
    {
        internal const string HEIGHTS_NAME = "Shore Heights", MAP_NAME = "Shore Map";
        private const int R = TerrainChunkExport.HEIGHTMAP_RESOLUTION;
        private const int CHUNK = TerrainChunkExport.CHUNK_METRES;
        private const float MARSH = 2f;           // TerrainRules.hlsl uses the same number
        private const float MARSH_SHORE = 0.15f;  // share of a shore's reach that keeps its own look inside a marsh
        private const float SAME = 1e-6f;   // stored heights closer than this are the same 16-bit value

        /// <summary>What one tile's shaping changed. Samples are R x R, row = Z.</summary>
        internal sealed class Change
        {
            internal bool[] Shaped;    // water shaped this sample before this run or shapes it now
            internal bool[] Painted;   // the sample is or was within a shore, so its paint must be redone
            internal bool Any;
        }

        /// <summary>
        /// The tile's heights (0..1, [row = Z, column = X]) without what water did to them. A sample sculpted since the shaping
        /// keeps that edit.
        /// </summary>
        internal static float[,] Before(TerrainData data)
        {
            var heights = data.GetHeights(0, 0, R, R);
            var stored = Find(data, HEIGHTS_NAME);
            if (stored == null) return heights;
            var pixels = stored.GetPixelData<float>(0);
            for (var k = 0; k < R; k++)
                for (var j = 0; j < R; j++)
                {
                    var i = (k * R + j) * 2;
                    var edit = heights[k, j] - pixels[i + 1];
                    heights[k, j] = Mathf.Abs(edit) <= SAME ? pixels[i] : Mathf.Clamp01(pixels[i] + edit);
                }
            return heights;
        }

        /// <summary>Forgets the tile's shore. Call after writing heights that water hasn't shaped.</summary>
        internal static void Clear(TerrainData data)
        {
            foreach (var name in new[] { HEIGHTS_NAME, MAP_NAME })
            {
                var texture = Find(data, name);
                if (texture == null) continue;
                AssetDatabase.RemoveObjectFromAsset(texture);
                UnityEngine.Object.DestroyImmediate(texture, true);
                EditorUtility.SetDirty(data);
            }
        }

        /// <summary>The map Auto-Paint reads, or null on a tile away from water.</summary>
        internal static Texture2D Map(TerrainData data) => Find(data, MAP_NAME);

        /// <summary>
        /// The world Y of the open water in the marshes of a tile, R x R, row = Z, or null when there is none;
        /// MarshBed.NO_POOL where the ground is dry. <paramref name="baseY"/> is the Terrain object's world Y.
        /// </summary>
        internal static float[] Pools(TerrainData data, float baseY)
        {
            var map = Map(data);
            if (map == null) return null;
            var pixels = map.GetPixelData<float>(0);
            var heights = data.GetHeights(0, 0, R, R);
            float[] pools = null;
            for (var i = 0; i < R * R; i++)
            {
                if (pixels[i * 4 + 3] < MARSH || pixels[i * 4] <= baseY + heights[i / R, i % R] * data.size.y) continue;
                if (pools == null) Array.Fill(pools = new float[R * R], MarshBed.NO_POOL);
                pools[i] = pixels[i * 4];
            }
            return pools;
        }

        /// <summary>
        /// Shapes tile (x, z) from its heights before water and its neighbours', and writes its heights and shore maps.
        /// <paramref name="before"/> returns a tile's heights before water, or null where no tile was exported.
        /// </summary>
        internal static Change Shape(TerrainData data, int x, int z, float baseY, IReadOnlyList<WaterBody> bodies, Func<int, int, float[,]> before)
        {
            var range = data.size.y;
            var own = before(x, z);
            const int REACH = WaterShore.REACH, SIDE = R + 2 * REACH;
            // The heights of the tile and reach metres around it.
            float[] Field(int reach)
            {
                var side = R + 2 * reach;
                var heights = new float[side * side];
                for (var a = 0; a < side; a++)
                    for (var b = 0; b < side; b++)
                    {
                        int v = a - reach, u = b - reach;
                        int dz = v < 0 ? -1 : v >= R ? 1 : 0, dx = u < 0 ? -1 : u >= R ? 1 : 0;
                        var source = dx == 0 && dz == 0 ? own : before(x + dx, z + dz);
                        // Beyond the exported tiles: repeat this tile's nearest sample.
                        var height = source != null ? source[v - dz * CHUNK, u - dx * CHUNK] : own[Math.Clamp(v, 0, R - 1), Math.Clamp(u, 0, R - 1)];
                        heights[a * side + b] = baseY + height * range;
                    }
                return heights;
            }
            var field = Field(REACH);
            // Rivers cut their channels and flood plains first, and marshes are laid around them; then every shore is shaped alike.
            int originX = x * CHUNK - CHUNK / 2 - REACH, originZ = z * CHUNK - CHUNK / 2 - REACH;
            const int WIDE = MarshBed.REACH, WIDE_SIDE = SIDE + 2 * WIDE;
            // A river's valley takes no ground from under a road beside it.
            var roads = TerrainTileRoadApply.On(x, z);
            float[] Cut(float[] ground, int side, int cornerX, int cornerZ)
                => RoadHold.Apply(RiverBed.Carve(ground, side, cornerX, cornerZ, bodies), ground, side, cornerX, cornerZ, roads, bodies);
            var marsh = MarshBed.Near(bodies, SIDE, originX, originZ)
                ? MarshBed.Print(Cut(Field(REACH + WIDE), WIDE_SIDE, originX - WIDE, originZ - WIDE), WIDE_SIDE, originX - WIDE, originZ - WIDE, bodies)
                : null;
            var laid = marsh != null ? marsh.Ground : Cut(field, SIDE, originX, originZ);
            var shore = WaterShore.Shape(laid, SIDE, originX, originZ, bodies);
            if (marsh != null)
            {
                shore ??= WaterShore.None(laid, SIDE);
                for (var i = 0; i < R * R; i++)
                {
                    var wide = (i / R + REACH) * SIDE + i % R + REACH;
                    var share = marsh.Share[wide];
                    if (share <= 0f || shore.Edge[i] < Mathf.Lerp(1f, MARSH_SHORE, share)) continue;
                    // A shore cut through a pool drains it.
                    shore.Level[i] = shore.Ground[i] < laid[wide] - 0.05f ? Mathf.Min(marsh.Level[wide], shore.Ground[i] - 0.1f) : marsh.Level[wide];
                    shore.Edge[i] = 0.5f;
                    shore.Soil[i] = MARSH + share;
                }
            }

            var change = new Change { Shaped = new bool[R * R], Painted = new bool[R * R] };
            var oldHeights = Find(data, HEIGHTS_NAME);
            var oldMap = Find(data, MAP_NAME);
            if (oldHeights != null && oldMap != null)
            {
                var pixels = oldHeights.GetPixelData<float>(0);
                var map = oldMap.GetPixelData<float>(0);
                for (var i = 0; i < R * R; i++)
                {
                    change.Shaped[i] = Mathf.Abs(pixels[i * 2] - pixels[i * 2 + 1]) > SAME;
                    change.Painted[i] = map[i * 4 + 1] < 1f;
                    change.Any |= change.Shaped[i] || change.Painted[i];
                }
            }
            var near = false;
            if (shore != null)
                for (var i = 0; i < R * R && !near; i++) near = shore.Edge[i] < 1f || shore.Ground[i] != field[(i / R + REACH) * SIDE + i % R + REACH];
            if (!near)
            {
                if (oldHeights == null && oldMap == null) return change;
                data.SetHeights(0, 0, own);
                Undo.ClearUndo(data);   // undoing an older brush stroke would bring the old shore back without its maps
                Clear(data);
                EditorUtility.SetDirty(data);
                return change;
            }

            var heights = new float[R, R];
            for (var k = 0; k < R; k++)
                for (var j = 0; j < R; j++)
                {
                    var i = k * R + j;
                    var metres = shore.Ground[i];
                    // Untouched samples keep their stored value exactly.
                    heights[k, j] = metres == field[(k + REACH) * SIDE + j + REACH] ? own[k, j] : Mathf.Clamp01((metres - baseY) / range);
                }
            data.SetHeights(0, 0, heights);
            Undo.ClearUndo(data);
            var written = data.GetHeights(0, 0, R, R);   // as the terrain rounded them

            var store = new float[R * R * 2];
            var fields = new float[R * R * 4];
            for (var k = 0; k < R; k++)
                for (var j = 0; j < R; j++)
                {
                    var i = k * R + j;
                    store[i * 2] = own[k, j];
                    store[i * 2 + 1] = written[k, j];
                    fields[i * 4] = shore.Level[i];
                    fields[i * 4 + 1] = shore.Edge[i];
                    fields[i * 4 + 2] = shore.Exposure[i];
                    fields[i * 4 + 3] = shore.Soil[i];
                    change.Shaped[i] |= Mathf.Abs(own[k, j] - written[k, j]) > SAME;
                    change.Painted[i] |= shore.Edge[i] < 1f || shore.Ground[i] != field[(k + REACH) * SIDE + j + REACH];
                }
            change.Any = true;
            Write(data, HEIGHTS_NAME, TextureFormat.RGFloat, store);
            Write(data, MAP_NAME, TextureFormat.RGBAFloat, fields);
            EditorUtility.SetDirty(data);
            return change;
        }

        internal static void Write(TerrainData data, string name, TextureFormat format, float[] pixels)
        {
            var texture = Find(data, name);
            if (texture == null)
            {
                texture = new Texture2D(R, R, format, false, true) { name = name, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                AssetDatabase.AddObjectToAsset(texture, data);
            }
            texture.SetPixelData(pixels, 0);
            texture.Apply(false, false);
            EditorUtility.SetDirty(texture);
        }

        internal static Texture2D Find(TerrainData data, string name)
        {
            foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(AssetDatabase.GetAssetPath(data)))
                if (asset is Texture2D texture && texture.name == name) return texture;
            return null;
        }
    }
}
