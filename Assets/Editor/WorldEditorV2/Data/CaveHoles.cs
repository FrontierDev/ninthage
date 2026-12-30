using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// The holes cave mouths cut in the terrain, and where cliff meshes are kept off round them: one file for each baked cave, listing the 1 m
    /// terrain cells (world X and Z of the cell's corner) where the cave's open air comes up through the ground, and the terrain
    /// samples (world X and Z) round them where no cliff mesh is built. The terrain export cuts the holes and keeps the cliff
    /// meshes off every time it writes a tile (TerrainChunkExport.WriteCliffs), and a bake cuts the holes at once.
    /// </summary>
    internal static class CaveHoles
    {
        internal const string FOLDER = CaveStore.FOLDER + "/Holes";
        private const int FORMAT = 3;
        private const int SIDE = TerrainChunkExport.HEIGHTMAP_RESOLUTION - 1;   // hole cells along a tile's side

        [Serializable]
        private sealed class HoleFile
        {
            public int Format = FORMAT;
            public List<Vector2Int> Cells = new();
            public List<Vector2Int> Bare = new();
            public List<OpeningFile> Openings = new();
        }

        // The open air of a mouth walked in through a face, as its way out's sections there: the cliff meshes leave it out.
        [Serializable]
        private sealed class OpeningFile
        {
            public float Collar;
            public List<Section> Sections = new();
        }

        [Serializable]
        private sealed class Section
        {
            public Vector3 Floor;
            public float Width, Height, Round, Lean;
        }

        private const float CALM_INSIDE = 1f;     // metres inside a collar's edge from which the cliff mesh's buttresses come back
        private const float OPENING_REACH = 8f;   // metres round an opening within which its distance is worked out; farther is "far"

        private static string PathOf(int id) => $"{FOLDER}/Cave_{id}.json";

        private static HoleFile ReadFile(string path)
        {
            if (!File.Exists(path)) return new HoleFile();
            var file = JsonUtility.FromJson<HoleFile>(File.ReadAllText(path));
            if (file == null || file.Format < 1 || file.Format > FORMAT) return new HoleFile();
            file.Cells ??= new List<Vector2Int>();
            file.Bare ??= new List<Vector2Int>();
            file.Openings ??= new List<OpeningFile>();
            return file;
        }

        /// <summary>The cells a cave cut when it was last baked; empty for none.</summary>
        internal static List<Vector2Int> Read(int id) => ReadFile(PathOf(id)).Cells;

        /// <summary>
        /// Saves a cave's cells, the samples kept free of cliff meshes round its holes and the open air of its mouths walked in through
        /// a face, cuts the cells in the terrain tiles, and fills in again the cells it cut before and no longer does (a tile's cliffs
        /// may cut some of those again at its next write).
        /// </summary>
        internal static void Write(int id, List<Vector2Int> cells, List<Vector2Int> bare, IEnumerable<(CavePassage Passage, float Collar)> openings)
        {
            var before = new HashSet<Vector2Int>(Read(id));
            var file = new HoleFile { Cells = cells, Bare = bare };
            foreach (var (passage, collar) in openings)
            {
                var opening = new OpeningFile { Collar = collar };
                foreach (var section in passage.Sections)
                    opening.Sections.Add(new Section { Floor = section.Floor, Width = section.Width, Height = section.Height, Round = section.Round, Lean = section.Lean });
                file.Openings.Add(opening);
            }
            Directory.CreateDirectory(FOLDER);
            File.WriteAllText(PathOf(id), JsonUtility.ToJson(file, true));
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
            {
                if (!CaveStore.Owns(path)) continue;   // a cave that is gone cuts nothing
                foreach (var cell in ReadFile(path).Cells)
                {
                    int j = cell.x - originX, k = cell.y - originZ;
                    if (j >= 0 && k >= 0 && j < SIDE && k < SIDE) solid[k, j] = false;
                }
            }
        }

        /// <summary>
        /// Marks the samples kept free of cliff meshes round every cave's cuts in a side x side mask of samples kept free of cliffs (row = Z), whose sample
        /// (0, 0) is at world (originX, originZ). Returns the mask, made when wet is null and a cave's samples reach it.
        /// </summary>
        internal static bool[] Bare(bool[] wet, int side, int originX, int originZ)
        {
            if (!Directory.Exists(FOLDER)) return wet;
            foreach (var path in Directory.GetFiles(FOLDER, "Cave_*.json"))
            {
                if (!CaveStore.Owns(path)) continue;
                foreach (var sample in ReadFile(path).Bare)
                {
                    int j = sample.x - originX, k = sample.y - originZ;
                    if (j < 0 || k < 0 || j >= side || k >= side) continue;
                    wet ??= new bool[side * side];
                    wet[k * side + j] = true;
                }
            }
            return wet;
        }

        /// <summary>
        /// The distance at a world place to the open air of every cave mouth walked in through a face near a tile whose corner is at
        /// originX, originZ (below 0 in it, without the walls' noise), for the tile's cliff meshes (TerrainTileCliffs.Build); null
        /// when no such mouth comes near it.
        /// </summary>
        internal static Func<Vector3, float> Opening(int originX, int originZ)
        {
            if (!Directory.Exists(FOLDER)) return null;
            var near = new List<(CavePassage Passage, Bounds Bounds, float Calm)>();
            var tile = new Rect(originX - TerrainTileCliffs.REACH, originZ - TerrainTileCliffs.REACH, SIDE + 2 * TerrainTileCliffs.REACH, SIDE + 2 * TerrainTileCliffs.REACH);
            foreach (var path in Directory.GetFiles(FOLDER, "Cave_*.json"))
            {
                if (!CaveStore.Owns(path)) continue;
                foreach (var opening in ReadFile(path).Openings)
                {
                    if (opening.Sections == null || opening.Sections.Count < 2) continue;
                    var passage = new CavePassage();
                    var bounds = new Bounds(opening.Sections[0].Floor, Vector3.zero);
                    foreach (var section in opening.Sections)
                    {
                        passage.Sections.Add(new CaveSection { Floor = section.Floor, Width = section.Width, Height = section.Height, Round = section.Round, Lean = section.Lean });
                        var size = Mathf.Max(section.Width, section.Height);
                        bounds.Encapsulate(new Bounds(section.Floor + Vector3.up * section.Height * 0.5f, Vector3.one * size));
                    }
                    var calm = Mathf.Max(0f, opening.Collar - CALM_INSIDE);   // the cliff mesh stays calm over the collar, so no buttress pokes through it
                    bounds.Expand(2f * (OPENING_REACH + calm));
                    if (tile.Overlaps(Rect.MinMaxRect(bounds.min.x, bounds.min.z, bounds.max.x, bounds.max.z))) near.Add((passage, bounds, calm));
                }
            }
            if (near.Count == 0) return null;
            return place =>
            {
                var best = OPENING_REACH;
                foreach (var (passage, bounds, calm) in near)
                    if (bounds.Contains(place)) best = Mathf.Min(best, CaveShape.Passage(passage, place) - calm);
                return best;
            };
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
