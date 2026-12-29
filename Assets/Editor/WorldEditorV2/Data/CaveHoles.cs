using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// The holes cave mouths cut in the terrain: one file for each baked cave, listing the 1 m terrain cells (world X and Z of the
    /// cell's corner) where the cave's open air comes up through the ground. The terrain export cuts them every time it writes a
    /// tile's holes (TerrainChunkExport.WriteCliffs), and a bake cuts them at once in the tiles that are open.
    /// </summary>
    internal static class CaveHoles
    {
        internal const string FOLDER = CaveStore.FOLDER + "/Holes";
        private const int FORMAT = 1;
        private const int SIDE = TerrainChunkExport.HEIGHTMAP_RESOLUTION - 1;   // hole cells along a tile's side

        [Serializable]
        private sealed class HoleFile
        {
            public int Format = FORMAT;
            public List<Vector2Int> Cells = new();
        }

        private static string PathOf(int id) => $"{FOLDER}/Cave_{id}.json";

        /// <summary>The cells a cave cut when it was last baked; empty for none.</summary>
        internal static List<Vector2Int> Read(int id)
        {
            var path = PathOf(id);
            if (!File.Exists(path)) return new List<Vector2Int>();
            var file = JsonUtility.FromJson<HoleFile>(File.ReadAllText(path));
            return file != null && file.Format == FORMAT && file.Cells != null ? file.Cells : new List<Vector2Int>();
        }

        /// <summary>
        /// Saves a cave's cells, cuts them in the terrain tiles that are open now, and fills in again the cells it cut before and no
        /// longer does (a tile's cliffs may cut some of those again at its next export).
        /// </summary>
        internal static void Write(int id, List<Vector2Int> cells)
        {
            var before = new HashSet<Vector2Int>(Read(id));
            Directory.CreateDirectory(FOLDER);
            File.WriteAllText(PathOf(id), JsonUtility.ToJson(new HoleFile { Cells = cells }, true));
            var now = new HashSet<Vector2Int>(cells);
            before.ExceptWith(now);
            Apply(before, false);
            Apply(now, true);
        }

        /// <summary>Cuts every cave's holes into a tile's solid map (row = Z, column = X; true = solid), whose corner is at originX, originZ.</summary>
        internal static void Cut(bool[,] solid, int originX, int originZ)
        {
            if (!Directory.Exists(FOLDER)) return;
            foreach (var path in Directory.GetFiles(FOLDER, "Cave_*.json"))
            {
                var file = JsonUtility.FromJson<HoleFile>(File.ReadAllText(path));
                if (file?.Cells == null) continue;
                foreach (var cell in file.Cells)
                {
                    int j = cell.x - originX, k = cell.y - originZ;
                    if (j >= 0 && k >= 0 && j < SIDE && k < SIDE) solid[k, j] = false;
                }
            }
        }

        // Cuts (hole) or fills in cells of the terrain tiles open in the Editor, and saves their TerrainData.
        private static void Apply(HashSet<Vector2Int> cells, bool hole)
        {
            if (cells.Count == 0) return;
            foreach (var terrain in Terrain.activeTerrains)
            {
                var data = terrain.terrainData;
                if (data == null || data.holesResolution != SIDE) continue;
                var corner = terrain.transform.position;
                int originX = Mathf.RoundToInt(corner.x), originZ = Mathf.RoundToInt(corner.z);
                var solid = data.GetHoles(0, 0, SIDE, SIDE);
                var changed = false;
                foreach (var cell in cells)
                {
                    int j = cell.x - originX, k = cell.y - originZ;
                    if (j < 0 || k < 0 || j >= SIDE || k >= SIDE || solid[k, j] == !hole) continue;
                    solid[k, j] = !hole;
                    changed = true;
                }
                if (!changed) continue;
                data.SetHoles(0, 0, solid);
                EditorUtility.SetDirty(data);
                AssetDatabase.SaveAssetIfDirty(data);
            }
        }
    }
}
