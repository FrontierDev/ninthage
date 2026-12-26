using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// The ground of an exported tile graded for roads (RoadGrade), kept apart from the World Editor's export, from water and from
    /// terrain edits made in Unity. The tile keeps a "Road Heights" map holding each sample's height before roads and as roads
    /// left it, so <see cref="Before"/> can give the ground without roads while keeping what was sculpted since.
    /// Roads are laid under water: the tile must hold no water shaping when <see cref="Shape"/> runs, and the caller shapes the
    /// water again afterwards.
    /// </summary>
    internal static class TerrainTileRoad
    {
        internal const string HEIGHTS_NAME = "Road Heights";
        /// <summary>Samples of ground read around the tile, so that a bank that crosses the tile's edge matches the next tile's. At least <see cref="RoadGrade.Reach"/> of the widest road.</summary>
        internal const int REACH = 32;

        private const int R = TerrainChunkExport.HEIGHTMAP_RESOLUTION;
        private const int CHUNK = TerrainChunkExport.CHUNK_METRES;
        private const float SAME = 1e-6f;   // stored heights closer than this are the same 16-bit value

        /// <summary>What one tile's grading changed. Samples are R x R, row = Z.</summary>
        internal sealed class Change
        {
            internal bool[] Shaped;    // roads shaped this sample before this run or shape it now
            internal bool Any;
        }

        /// <summary>
        /// The tile's heights (0..1, [row = Z, column = X]) without what roads did to them. A sample sculpted since the grading
        /// keeps that edit.
        /// </summary>
        internal static float[,] Before(TerrainData data) => Before(data, data.GetHeights(0, 0, R, R));

        /// <summary>
        /// The ground without roads, from <paramref name="heights"/>: the tile's heights as they are now, or without water when
        /// they come from <see cref="TerrainTileShore.Before"/>. A sample sculpted since the grading keeps that edit.
        /// </summary>
        internal static float[,] Before(TerrainData data, float[,] heights)
        {
            var stored = Find(data);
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

        /// <summary>The tile's heights as the export and terrain edits made them: without what water and roads did to them.</summary>
        internal static float[,] Ground(TerrainData data) => Before(data, TerrainTileShore.Before(data));

        /// <summary>Forgets the tile's road grading. Call after writing heights that roads haven't shaped.</summary>
        internal static void Clear(TerrainData data)
        {
            var texture = Find(data);
            if (texture == null) return;
            AssetDatabase.RemoveObjectFromAsset(texture);
            UnityEngine.Object.DestroyImmediate(texture, true);
            EditorUtility.SetDirty(data);
        }

        /// <summary>
        /// Grades tile (x, z) for <paramref name="roads"/> from its heights before roads and its neighbours', and writes its heights
        /// and the road heights map. <paramref name="before"/> returns a tile's heights before roads, or null where no tile was
        /// exported. With no road near, the tile goes back to its heights before roads.
        /// </summary>
        internal static Change Shape(TerrainData data, int x, int z, float baseY, IReadOnlyList<Road> roads, IReadOnlyList<RoadBridge> bridges, Func<int, int, float[,]> before)
        {
            var range = data.size.y;
            var own = before(x, z);
            const int SIDE = R + 2 * REACH;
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
            int originX = x * CHUNK - CHUNK / 2 - REACH, originZ = z * CHUNK - CHUNK / 2 - REACH;
            var graded = RoadGrade.Apply(field, SIDE, originX, originZ, roads, bridges);

            var change = new Change { Shaped = new bool[R * R] };
            var old = Find(data);
            if (old != null)
            {
                var pixels = old.GetPixelData<float>(0);
                for (var i = 0; i < R * R; i++)
                {
                    change.Shaped[i] = Mathf.Abs(pixels[i * 2] - pixels[i * 2 + 1]) > SAME;
                    change.Any |= change.Shaped[i];
                }
            }
            var near = false;
            if (!ReferenceEquals(graded, field))
                for (var i = 0; i < R * R && !near; i++) near = graded[(i / R + REACH) * SIDE + i % R + REACH] != field[(i / R + REACH) * SIDE + i % R + REACH];
            if (!near)
            {
                if (old == null) return change;
                data.SetHeights(0, 0, own);
                Undo.ClearUndo(data);   // undoing an older brush stroke would bring the old grading back without its map
                Clear(data);
                EditorUtility.SetDirty(data);
                return change;
            }

            var heights = new float[R, R];
            for (var k = 0; k < R; k++)
                for (var j = 0; j < R; j++)
                {
                    var wide = (k + REACH) * SIDE + j + REACH;
                    // Untouched samples keep their stored value exactly.
                    heights[k, j] = graded[wide] == field[wide] ? own[k, j] : Mathf.Clamp01((graded[wide] - baseY) / range);
                }
            data.SetHeights(0, 0, heights);
            Undo.ClearUndo(data);
            var written = data.GetHeights(0, 0, R, R);   // as the terrain rounded them

            var store = new float[R * R * 2];
            for (var k = 0; k < R; k++)
                for (var j = 0; j < R; j++)
                {
                    var i = k * R + j;
                    store[i * 2] = own[k, j];
                    store[i * 2 + 1] = written[k, j];
                    change.Shaped[i] |= Mathf.Abs(own[k, j] - written[k, j]) > SAME;
                }
            change.Any = true;
            TerrainTileShore.Write(data, HEIGHTS_NAME, TextureFormat.RGFloat, store);
            EditorUtility.SetDirty(data);
            return change;
        }

        private static Texture2D Find(TerrainData data) => TerrainTileShore.Find(data, HEIGHTS_NAME);
    }
}
