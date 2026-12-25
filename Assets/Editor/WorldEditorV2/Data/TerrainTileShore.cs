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
    /// surface in world metres, G edge, B exposure, A soil (WaterShore.Result). A tile away from water has neither.
    /// </summary>
    internal static class TerrainTileShore
    {
        internal const string HEIGHTS_NAME = "Shore Heights", MAP_NAME = "Shore Map";
        private const int R = TerrainChunkExport.HEIGHTMAP_RESOLUTION;
        private const int CHUNK = TerrainChunkExport.CHUNK_METRES;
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
        /// Shapes tile (x, z) from its heights before water and its neighbours', and writes its heights and shore maps.
        /// <paramref name="before"/> returns a tile's heights before water, or null where no tile was exported.
        /// </summary>
        internal static Change Shape(TerrainData data, int x, int z, float baseY, IReadOnlyList<WaterBody> bodies, Func<int, int, float[,]> before)
        {
            var range = data.size.y;
            var own = before(x, z);
            const int REACH = WaterShore.REACH, SIDE = R + 2 * REACH;
            var field = new float[SIDE * SIDE];
            for (var a = 0; a < SIDE; a++)
                for (var b = 0; b < SIDE; b++)
                {
                    int v = a - REACH, u = b - REACH;
                    int dz = v < 0 ? -1 : v >= R ? 1 : 0, dx = u < 0 ? -1 : u >= R ? 1 : 0;
                    var source = dx == 0 && dz == 0 ? own : before(x + dx, z + dz);
                    // Beyond the exported tiles: repeat this tile's nearest sample.
                    var height = source != null ? source[v - dz * CHUNK, u - dx * CHUNK] : own[Math.Clamp(v, 0, R - 1), Math.Clamp(u, 0, R - 1)];
                    field[a * SIDE + b] = baseY + height * range;
                }
            // Rivers cut their channels and flood plains first; then every shore is shaped alike.
            int originX = x * CHUNK - CHUNK / 2 - REACH, originZ = z * CHUNK - CHUNK / 2 - REACH;
            var carved = RiverBed.Carve(field, SIDE, originX, originZ, bodies);
            var shore = WaterShore.Shape(carved, SIDE, originX, originZ, bodies);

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

        private static void Write(TerrainData data, string name, TextureFormat format, float[] pixels)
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

        private static Texture2D Find(TerrainData data, string name)
        {
            foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(AssetDatabase.GetAssetPath(data)))
                if (asset is Texture2D texture && texture.name == name) return texture;
            return null;
        }
    }
}
