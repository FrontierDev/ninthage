using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// The holes cave mouths cut in the terrain, and where their portals stand: one file for each baked cave, listing the 1 m
    /// terrain cells (world X and Z of the cell's corner) where the cave's open air comes up through the ground, and the terrain
    /// samples (world X and Z) its portal covers, where no cliff mesh is built. The terrain export cuts the holes and keeps the cliff
    /// meshes off every time it writes a tile (TerrainChunkExport.WriteCliffs), and a bake cuts the holes at once.
    /// </summary>
    internal static class CaveHoles
    {
        internal const string FOLDER = CaveStore.FOLDER + "/Holes";
        private const int FORMAT = 2;
        private const int SIDE = TerrainChunkExport.HEIGHTMAP_RESOLUTION - 1;   // hole cells along a tile's side

        [Serializable]
        private sealed class HoleFile
        {
            public int Format = FORMAT;
            public List<Vector2Int> Cells = new();
            public List<Vector2Int> Bare = new();
        }

        private static string PathOf(int id) => $"{FOLDER}/Cave_{id}.json";

        private static HoleFile ReadFile(string path)
        {
            if (!File.Exists(path)) return new HoleFile();
            var file = JsonUtility.FromJson<HoleFile>(File.ReadAllText(path));
            if (file == null || file.Format < 1 || file.Format > FORMAT) return new HoleFile();
            file.Cells ??= new List<Vector2Int>();
            file.Bare ??= new List<Vector2Int>();
            return file;
        }

        /// <summary>The cells a cave cut when it was last baked; empty for none.</summary>
        internal static List<Vector2Int> Read(int id) => ReadFile(PathOf(id)).Cells;

        /// <summary>
        /// Saves a cave's cells and the samples its portal covers, cuts the cells in the terrain tiles, and fills in again the cells
        /// it cut before and no longer does (a tile's cliffs may cut some of those again at its next write).
        /// </summary>
        internal static void Write(int id, List<Vector2Int> cells, List<Vector2Int> bare)
        {
            var before = new HashSet<Vector2Int>(Read(id));
            Directory.CreateDirectory(FOLDER);
            File.WriteAllText(PathOf(id), JsonUtility.ToJson(new HoleFile { Cells = cells, Bare = bare }, true));
            before.ExceptWith(cells);
            Set(before);
            Set(cells);
        }

        /// <summary>
        /// Forgets a cave's holes and fills their cells in again in every terrain tile, open or not, keeping the cells other caves
        /// still cut. A cell a tile's cliffs cut is cut again at the tile's next write.
        /// </summary>
        internal static void Remove(int id)
        {
            var cells = Read(id);
            if (File.Exists(PathOf(id))) File.Delete(PathOf(id));
            Set(cells);
        }

        /// <summary>Cuts every cave's holes into a tile's solid map (row = Z, column = X; true = solid), whose corner is at originX, originZ.</summary>
        internal static void Cut(bool[,] solid, int originX, int originZ)
        {
            if (!Directory.Exists(FOLDER)) return;
            foreach (var path in Directory.GetFiles(FOLDER, "Cave_*.json"))
                foreach (var cell in ReadFile(path).Cells)
                {
                    int j = cell.x - originX, k = cell.y - originZ;
                    if (j >= 0 && k >= 0 && j < SIDE && k < SIDE) solid[k, j] = false;
                }
        }

        /// <summary>
        /// Marks the samples every cave's portal covers in a side x side mask of samples kept free of cliffs (row = Z), whose sample
        /// (0, 0) is at world (originX, originZ). Returns the mask, made when wet is null and a portal reaches it.
        /// </summary>
        internal static bool[] Bare(bool[] wet, int side, int originX, int originZ)
        {
            if (!Directory.Exists(FOLDER)) return wet;
            foreach (var path in Directory.GetFiles(FOLDER, "Cave_*.json"))
                foreach (var sample in ReadFile(path).Bare)
                {
                    int j = sample.x - originX, k = sample.y - originZ;
                    if (j < 0 || k < 0 || j >= side || k >= side) continue;
                    wet ??= new bool[side * side];
                    wet[k * side + j] = true;
                }
            return wet;
        }

        // Writes the holes of every cave into the terrain tiles under the given cells, open or not: the cells are filled in, then
        // every cave's holes are cut again, so a cell one cave gave up and another still cuts stays cut.
        private static void Set(ICollection<Vector2Int> cells)
        {
            if (cells.Count == 0) return;
            const int chunk = TerrainChunkExport.CHUNK_METRES, half = chunk / 2;
            var byTile = new Dictionary<Vector2Int, List<Vector2Int>>();
            foreach (var cell in cells)
            {
                var tile = new Vector2Int(Mathf.FloorToInt((cell.x + half) / (float)chunk), Mathf.FloorToInt((cell.y + half) / (float)chunk));
                if (!byTile.TryGetValue(tile, out var inTile)) byTile[tile] = inTile = new List<Vector2Int>();
                inTile.Add(cell);
            }
            foreach (var (tile, inTile) in byTile)
            {
                var data = AssetDatabase.LoadAssetAtPath<TerrainData>(TerrainChunkExport.DataPath(tile.x, tile.y));
                if (data == null || data.holesResolution != SIDE) continue;
                int originX = tile.x * chunk - half, originZ = tile.y * chunk - half;
                var solid = data.GetHoles(0, 0, SIDE, SIDE);
                foreach (var cell in inTile)
                {
                    int j = cell.x - originX, k = cell.y - originZ;
                    if (j >= 0 && k >= 0 && j < SIDE && k < SIDE) solid[k, j] = true;
                }
                Cut(solid, originX, originZ);
                data.SetHoles(0, 0, solid);
                EditorUtility.SetDirty(data);
                AssetDatabase.SaveAssetIfDirty(data);
            }
        }
    }
}
