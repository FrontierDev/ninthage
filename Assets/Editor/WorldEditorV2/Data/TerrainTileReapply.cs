using System;
using System.Collections.Generic;
using System.IO;
using Game.Client.Rendering;
using Game.Shared.Components;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// Applies the export's detail steps to terrain edits made in the Unity editor, and only to them. Every exported tile keeps
    /// a Source map (TerrainChunkExport.SOURCE_NAME): R the smooth field the detail pass ran on, G the heights the export
    /// wrote. A sample whose height differs from G was edited. The edit is added to R, the detail pass runs again on the
    /// result, and the new heights replace the old ones within INFLUENCE metres of an edited sample (fading out over the last
    /// FEATHER metres), across tile edges. The form map is rebuilt within DERIVED_REACH metres of an edit, the cliff and talus
    /// meshes are rebuilt for every tile that reaches, and Auto-Paint runs over the same DERIVED_REACH area only, so the
    /// rest of every tile keeps its heights, form and paint.
    /// </summary>
    internal static class TerrainTileReapply
    {
        internal struct Report
        {
            internal int Edited, Rewritten, Painted, NoSource, NoExport, NeighbourMissing;
            internal bool PaintSkipped, Cancelled;
        }

        private const int R = TerrainChunkExport.HEIGHTMAP_RESOLUTION;
        private const int CHUNK = TerrainChunkExport.CHUNK_METRES;
        private const int E = TerrainTileDetail.MARGIN;
        private const int SIDE = R + 2 * E;                                       // the field one tile is worked on: 377 x 377
        private const float EDIT_THRESHOLD = 0.01f;                               // metres: a sample further than this from G was edited
        private const float INFLUENCE = 40f;                                      // metres: the detail pass changes heights this far from an edit
        private const float FEATHER = 8f;                                         // metres over which the new heights fade back to the old
        private const int EDIT_SMOOTH = 8;                                        // metres: box radius an edit is smoothed over before it joins the smooth field
        private const float DERIVED_REACH = INFLUENCE + TerrainTileForm.REACH;    // metres: form map and paint follow heights this far
        private const float DETAIL_REACH = 52f;                                   // metres: how far one smooth sample moves the detail pass's result
        private const float MESH_REACH = DETAIL_REACH + EDIT_SMOOTH + TerrainTileCliffs.REACH;   // metres: cliff meshes follow an edit this far (74)
        private const float RESET_FADE = 24f;                                     // metres over which a neighbour's edits fade out towards a tile that was rolled back
        private const float FAR = 1e6f;
        private const float DIAGONAL = 1.4142135f;

        private sealed class Tile
        {
            internal int X, Y;
            internal Terrain Terrain;
            internal TerrainData Data;
            internal Texture2D Source;
            internal float BaseY, Range;
            internal float[] Smooth;    // R * R, world metres: the Source smooth field, without the edit
            internal float[] Edit;      // R * R, metres: how far the terrain stands from the heights the last Apply wrote
            internal float[] Current;   // R * R, world metres: the heights the terrain holds now
            internal bool[] Dirty;      // R * R: the sample was edited
            internal bool AnyDirty;
            internal bool MarginOnly;   // read from its TerrainData alone, to stand in the margin of the tiles around it
        }

        [MenuItem("Window/Terrain Edits/Apply Export Detail To Loaded Tiles")]
        private static void ApplyToLoadedTiles() => ShowReport(Apply(FindLoadedTerrains()));

        /// <summary>Every exported terrain tile in the open scenes.</summary>
        internal static List<Terrain> FindLoadedTerrains()
        {
            var terrains = new List<Terrain>();
            for (var i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded) continue;
                var terrain = FindTerrain(scene);
                if (terrain != null && terrain.GetComponent<TerrainTileComponent>() != null) terrains.Add(terrain);
            }
            return terrains;
        }

        [MenuItem("Window/Terrain Edits/Roll Back Loaded Tiles To World Editor Export")]
        private static void RollBackLoadedTiles()
        {
            var terrains = FindLoadedTerrains();
            if (terrains.Count > 0 && ConfirmReset(terrains.Count, true)) ShowResetReport(Reset(terrains, true));
        }

        internal static bool ConfirmReset(int tiles, bool toExport) => EditorUtility.DisplayDialog("Roll Back Terrain Edits",
            (toExport
                ? $"Put {tiles} tile(s) back to the heights the World Editor exported? Every terrain edit made on them in Unity is discarded, applied or not, with any hand paint."
                : $"Put {tiles} tile(s) back to the heights of the last Apply or export? Sculpting since then is discarded, with any hand paint.")
            + $"\n\nEdits on the tiles around them fade out over {RESET_FADE:0} m at the shared edges. Water stays on if it is on. This can't be undone.", "Roll back", "Cancel");

        internal static void ShowReport(Report report)
        {
            if (report.Cancelled) return;
            var message = report.Edited == 0
                ? "No edited terrain was found."
                : $"Found edits in {report.Edited} tile(s). Rewrote {report.Rewritten} tile(s) (neighbours the edits reach included) and repainted {report.Painted}.";
            if (report.PaintSkipped) message += "\nNothing was repainted: TerrainTileAutoPaint.compute was not found.";
            if (report.NoSource > 0) message += $"\n{report.NoSource} tile(s) have no Source map and were skipped: export them again (Overwrite hand-edited discards their edits).";
            if (report.NeighbourMissing > 0) message += $"\n{report.NeighbourMissing} tile(s) were left as they are: a tile next to them has no Source map, so their edge could not be matched to it. Export that tile again.";
            EditorUtility.DisplayDialog("Apply Export Detail To Edits", message, "OK");
        }

        /// <summary>
        /// Applies the export's detail steps to the edits in the given tiles and in the eight tiles around each. Scenes that
        /// are not open are opened for the run and closed again. Every tile the edits reach is saved.
        /// </summary>
        internal static Report Apply(IReadOnlyList<Terrain> scope) => Run(scope, new List<Scene>(), default, null);

        /// <summary>
        /// Gives the smooth field new heights over an area of samples (world X and Z in whole metres, both ends included) and writes
        /// the tiles under it again the way Apply does: the detail pass within INFLUENCE of every changed sample, then the form map,
        /// cliff and talus meshes, roads, water and paint. reshape is given each sample's X, Z, smooth height and the height the
        /// terrain holds now, and returns its new smooth height. Scenes of tiles that are not open are opened for the run and closed
        /// again. Edits made by hand on these tiles and not applied yet are applied with it. Cave mouths shape the land this way
        /// (CaveGround).
        /// </summary>
        internal static Report Reshape(RectInt area, Func<int, int, float, float, float> reshape, Func<int, int, bool> mark = null)
        {
            var opened = new List<Scene>();
            var scope = new List<Terrain>();
            int x0 = FloorDiv(area.xMin + CHUNK / 2, CHUNK), x1 = FloorDiv(area.xMax + CHUNK / 2, CHUNK);
            int z0 = FloorDiv(area.yMin + CHUNK / 2, CHUNK), z1 = FloorDiv(area.yMax + CHUNK / 2, CHUNK);
            for (var tz = z0; tz <= z1; tz++)
                for (var tx = x0; tx <= x1; tx++)
                {
                    var path = TerrainChunkExport.ScenePath(tx, tz);
                    if (!File.Exists(path)) continue;
                    var scene = SceneManager.GetSceneByPath(path);
                    if (!scene.IsValid() || !scene.isLoaded)
                    {
                        scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
                        opened.Add(scene);
                    }
                    var terrain = FindTerrain(scene);
                    if (terrain != null) scope.Add(terrain);
                }
            return Run(scope, opened, area, reshape, mark);
        }

        // Apply, with the smooth field first given new heights over area by reshape, when there is one. Closes the scenes in opened
        // when it is done.
        private static Report Run(IReadOnlyList<Terrain> scope, List<Scene> opened, RectInt area, Func<int, int, float, float, float> reshape,
            Func<int, int, bool> mark = null)
        {
            var report = new Report();
            var painter = TerrainTileAutoPainter.DefaultShader();
            var tables = AssetDatabase.LoadAssetAtPath<TerrainPaintTables>(TerrainChunkExport.TABLES_PATH);
            var detail = TerrainDetailSettings.Load();
            var cliffs = CliffMeshSettings.Load();
            var water = TerrainTileWaterApply.Applied();
            try
            {
                if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                {
                    report.Cancelled = true;
                    return report;
                }
                var tiles = Gather(scope, opened, ref report);
                if (reshape != null)
                    foreach (var tile in tiles.Values) Reshape(tile, area, reshape, mark);
                foreach (var tile in tiles.Values)
                    if (tile.AnyDirty) report.Edited++;
                if (report.Edited == 0) return report;

                // Every tile is worked from the heights read above, so the order does not matter and neighbours agree.
                var touched = new List<(Tile tile, bool[] paintMask)>();
                var count = 0;
                foreach (var tile in tiles.Values)
                {
                    EditorUtility.DisplayProgressBar("Applying export detail", $"{tile.X}, {tile.Y}", (float)count++ / tiles.Count);
                    if (tile.MarginOnly || !NearEdit(tiles, tile)) continue;
                    if (MissingNeighbour(tiles, tile))
                    {
                        report.NeighbourMissing++;
                        continue;
                    }
                    if (!Rewrite(tiles, tile, detail, cliffs, tables, water, out var paintMask)) continue;
                    touched.Add((tile, paintMask));
                    report.Rewritten++;
                }
                AssetDatabase.SaveAssets();
                var reached = new List<Vector2Int>();
                foreach (var (tile, _) in touched) reached.Add(new Vector2Int(tile.X, tile.Y));
                TerrainTileRoadApply.Run(water, reached);

                if (painter == null) report.PaintSkipped = true;
                else
                    foreach (var (tile, paintMask) in touched)
                    {
                        EditorUtility.DisplayProgressBar("Painting edited terrain", $"{tile.X}, {tile.Y}", (float)report.Painted / touched.Count);
                        if (tile.Terrain.GetComponent<TerrainTilePaint>() == null) continue;
                        TerrainTileAutoPainter.PaintTileWithin(tile.Terrain, painter, paintMask);
                        report.Painted++;
                    }

                foreach (var (tile, _) in touched) EditorSceneManager.SaveScene(tile.Terrain.gameObject.scene);
                AssetDatabase.SaveAssets();

                // Read the tiles back from the assets: right after an Apply no sample should differ from the Source map.
                var check = new Dictionary<(int, int), Tile>();
                var remaining = 0;
                foreach (var (tile, _) in touched)
                {
                    if (!AddTile(check, tile.Terrain)) continue;
                    foreach (var edited in check[(tile.X, tile.Y)].Dirty)
                        if (edited) remaining++;
                }
                if (remaining > 0) Debug.LogWarning($"Apply Export Detail: {remaining} samples in {touched.Count} tile(s) still differ from the Source map; the next Apply will take them for edits.");
            }
            finally
            {
                EditorUtility.ClearProgressBar();
                foreach (var scene in opened) EditorSceneManager.CloseScene(scene, true);
            }
            return report;
        }

        // The tiles in scope with their Source maps, plus the eight tiles around each (scenes that are not open are opened and added
        // to opened), linked as terrain neighbours. Scope tiles without a Source map are counted in report.NoSource.
        private static Dictionary<(int, int), Tile> Gather(IReadOnlyList<Terrain> scope, List<Scene> opened, ref Report report)
        {
            var tiles = new Dictionary<(int, int), Tile>();
            foreach (var terrain in scope)
                if (!AddTile(tiles, terrain)) report.NoSource++;

            var keys = new List<(int, int)>(tiles.Keys);
            foreach (var (x, y) in keys)
                for (var dz = -1; dz <= 1; dz++)
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        var key = (x + dx, y + dz);
                        if (tiles.ContainsKey(key)) continue;
                        var path = TerrainChunkExport.ScenePath(key.Item1, key.Item2);
                        if (!File.Exists(path)) continue;
                        var scene = SceneManager.GetSceneByPath(path);
                        if (!scene.IsValid() || !scene.isLoaded)
                        {
                            scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
                            opened.Add(scene);
                        }
                        var neighbour = FindTerrain(scene);
                        if (neighbour != null) AddTile(tiles, neighbour);
                    }

            // A second ring, read from the TerrainData assets alone. Every tile that may be rewritten is worked over a MARGIN metre
            // margin of the ground around it, so all eight of its own neighbours have to be here. Without them that margin was a
            // repeat of the tile's own edge, and its heights, cliff mesh, holes and form map near that edge came from ground that
            // does not exist, which is what parts at the boundary.
            foreach (var (x, y) in new List<(int, int)>(tiles.Keys))
                for (var dz = -1; dz <= 1; dz++)
                    for (var dx = -1; dx <= 1; dx++)
                        AddMarginTile(tiles, x + dx, y + dz);
    
            foreach (var tile in tiles.Values)
            {
                if (tile.MarginOnly) continue;
                tiles.TryGetValue((tile.X - 1, tile.Y), out var left);
                tiles.TryGetValue((tile.X + 1, tile.Y), out var right);
                tiles.TryGetValue((tile.X, tile.Y + 1), out var top);
                tiles.TryGetValue((tile.X, tile.Y - 1), out var bottom);
                tile.Terrain.SetNeighbors(left?.Terrain, top?.Terrain, right?.Terrain, bottom?.Terrain);
            }
            return tiles;
        }

        // The tile at (x, y) as a margin tile, when it is not in the set already: its scene's terrain if that scene happens to be
        // open, else its TerrainData asset, read without opening anything. Does nothing where the tile was never exported.
        private static void AddMarginTile(Dictionary<(int, int), Tile> tiles, int x, int y)
        {
            if (tiles.ContainsKey((x, y))) return;
            // Its scene may be open, but it is still only margin: its own neighbours beyond are not loaded, so rewriting it would
            // build its far edge from a repeat of that edge, and its heights and cliffs would part from the tile beyond (a step of
            // metres on a cliff). That is what happened when the open tiles reached past the ring of the tile Apply was run on.
            var scene = SceneManager.GetSceneByPath(TerrainChunkExport.ScenePath(x, y));
            Terrain terrain = null;
            if (scene.IsValid() && scene.isLoaded) terrain = FindTerrain(scene);
            var path = TerrainChunkExport.DataPath(x, y);
            var data = terrain != null ? terrain.terrainData : File.Exists(path) ? AssetDatabase.LoadAssetAtPath<TerrainData>(path) : null;
            // Every exported tile stands at the height range's foot, which the manifest records.
            if (data == null || !TerrainChunkExport.TryReadHeightRange(out var heightMin, out _)) return;
            AddTile(tiles, terrain, x, y, data, heightMin, true);
        }

        /// <summary>
        /// Rolls the given tiles back to the heights the World Editor's export wrote (<paramref name="toExport"/>), or only to those
        /// the last Apply wrote, and rebuilds their form map, meshes and paint. Sculpting and hand paint on them are discarded.
        /// Edits that run on into the tiles around them fade out over RESET_FADE metres towards the shared edge, so no step is
        /// left there. Water that is on the tiles goes back over the result. Rewritten counts the tiles rolled back.
        /// </summary>
        internal static Report Reset(IReadOnlyList<Terrain> scope, bool toExport)
        {
            var report = new Report();
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
            {
                report.Cancelled = true;
                return report;
            }

            var painter = TerrainTileAutoPainter.DefaultShader();
            var tables = AssetDatabase.LoadAssetAtPath<TerrainPaintTables>(TerrainChunkExport.TABLES_PATH);
            var cliffs = CliffMeshSettings.Load();
            var water = TerrainTileWaterApply.Applied();
            var opened = new List<Scene>();
            try
            {
                var tiles = Gather(scope, opened, ref report);
                // What each tile rolls back to: a copy of its Source map now, or of the one the export wrote.
                var goals = new Dictionary<Tile, float[]>();
                foreach (var tile in tiles.Values)
                    goals[tile] = tile.MarginOnly ? null : toExport ? ExportedSource(tile) : tile.Source.GetPixelData<float>(0).ToArray();
                var targets = new HashSet<Tile>();
                foreach (var terrain in scope)
                {
                    var component = terrain.GetComponent<TerrainTileComponent>();
                    if (component == null || !tiles.TryGetValue((component.TileX, component.TileZ), out var tile)) continue;
                    if (goals[tile] == null) report.NoExport++;
                    else targets.Add(tile);
                }
                if (targets.Count == 0) return report;

                // Heights first, for every tile, so each tile's margin sees its neighbours' final heights.
                foreach (var tile in tiles.Values)
                    if (!tile.MarginOnly && goals[tile] != null) RollBack(tile, goals[tile], targets, toExport);

                var everything = new bool[R * R];
                Array.Fill(everything, true);
                var touched = new List<(Tile tile, bool[] paintMask)>();
                var count = 0;
                foreach (var tile in tiles.Values)
                {
                    EditorUtility.DisplayProgressBar("Rolling back terrain", $"{tile.X}, {tile.Y}", (float)count++ / tiles.Count);
                    var mask = everything;
                    if (tile.MarginOnly) continue;
                    if (!targets.Contains(tile) && !NearDirty(tiles, tile, out mask)) continue;
                    Refresh(tile.Terrain, tile.X, tile.Y, PassField(tile.X, tile.Y) ?? CurrentField(tiles, tile), mask, cliffs, tables,
                        TerrainTileRoadApply.BodiesNear(water, new Vector2Int(tile.X, tile.Y)));
                    touched.Add((tile, mask));
                }
                report.Rewritten = targets.Count;
                AssetDatabase.SaveAssets();
                {
                    var reached = new List<Vector2Int>();
                    foreach (var (tile, _) in touched) reached.Add(new Vector2Int(tile.X, tile.Y));
                    TerrainTileRoadApply.Run(water, reached);
                }

                if (painter == null) report.PaintSkipped = true;
                else
                    foreach (var (tile, paintMask) in touched)
                    {
                        EditorUtility.DisplayProgressBar("Repainting terrain", $"{tile.X}, {tile.Y}", (float)report.Painted / touched.Count);
                        if (tile.Terrain.GetComponent<TerrainTilePaint>() == null) continue;
                        TerrainTileAutoPainter.PaintTileWithin(tile.Terrain, painter, paintMask);
                        report.Painted++;
                    }

                foreach (var (tile, _) in touched) EditorSceneManager.SaveScene(tile.Terrain.gameObject.scene);
                AssetDatabase.SaveAssets();
            }
            finally
            {
                EditorUtility.ClearProgressBar();
                foreach (var scene in opened) EditorSceneManager.CloseScene(scene, true);
            }
            return report;
        }

        // Moves a tile's heights and Source map to goal (laid out as the Source map): all the way in a target, and near one by the
        // share left of RESET_FADE. Afterwards Current holds the new heights and Dirty marks the samples that moved.
        private static void RollBack(Tile tile, float[] goal, HashSet<Tile> targets, bool toExport)
        {
            var isTarget = targets.Contains(tile);
            var pixels = tile.Source.GetPixelData<float>(0).ToArray();
            var heights = TerrainTileRoad.Ground(tile.Data);
            var moved = false;
            for (var k = 0; k < R; k++)
                for (var j = 0; j < R; j++)
                {
                    var i = k * R + j;
                    tile.Dirty[i] = false;
                    var keep = isTarget ? 0f : Mathf.Clamp01(DistanceToTarget(tile, targets, j, k) / RESET_FADE);
                    if (keep >= 1f) continue;
                    var height = goal[i * 2 + 1] + (tile.Current[i] - goal[i * 2 + 1]) * keep;
                    pixels[i * 2] = goal[i * 2] + (pixels[i * 2] - goal[i * 2]) * keep;
                    pixels[i * 2 + 1] = goal[i * 2 + 1] + (pixels[i * 2 + 1] - goal[i * 2 + 1]) * keep;
                    if (Mathf.Abs(height - tile.Current[i]) <= EDIT_THRESHOLD && !isTarget) continue;
                    tile.Dirty[i] = Mathf.Abs(height - tile.Current[i]) > EDIT_THRESHOLD;
                    tile.Current[i] = height;
                    heights[k, j] = Mathf.Clamp01((height - tile.BaseY) / tile.Range);
                    moved = true;
                }
            if (!moved) return;
            tile.Data.SetHeights(0, 0, heights);
            Undo.ClearUndo(tile.Data);
            TerrainTileShore.Clear(tile.Data);
            TerrainTileRoad.Clear(tile.Data);
            // The terrain rounds what it stores; the Source map follows, so rounding is never taken for an edit.
            heights = tile.Data.GetHeights(0, 0, R, R);
            if (!isTarget)
                for (var k = 0; k < R; k++)
                    for (var j = 0; j < R; j++)
                    {
                        var i = k * R + j;
                        if (DistanceToTarget(tile, targets, j, k) < RESET_FADE) pixels[i * 2 + 1] += tile.BaseY + heights[k, j] * tile.Range - tile.Current[i];
                    }
            tile.Source.SetPixelData(pixels, 0);
            tile.Source.Apply(false, false);
            EditorUtility.SetDirty(tile.Source);
            if (isTarget && toExport) TerrainChunkExport.RemoveMap(AssetDatabase.GetAssetPath(tile.Data), TerrainChunkExport.EXPORTED_NAME);
        }

        // Metres from sample (j, k) of a tile to the nearest target among the eight around it.
        private static float DistanceToTarget(Tile tile, HashSet<Tile> targets, int j, int k)
        {
            var nearest = FAR;
            foreach (var target in targets)
            {
                int dx = target.X - tile.X, dz = target.Y - tile.Y;
                if (Math.Abs(dx) > 1 || Math.Abs(dz) > 1) continue;
                float x = dx < 0 ? j : dx > 0 ? CHUNK - j : 0, z = dz < 0 ? k : dz > 0 ? CHUNK - k : 0;
                nearest = Mathf.Min(nearest, Mathf.Sqrt(x * x + z * z));
            }
            return nearest;
        }

        // Whether a Dirty sample of any tile is within the form map's reach of this one; mask marks this tile's samples that are.
        private static bool NearDirty(Dictionary<(int, int), Tile> tiles, Tile tile, out bool[] mask)
        {
            var distance = new float[SIDE * SIDE];
            for (var a = 0; a < SIDE; a++)
                for (var b = 0; b < SIDE; b++)
                {
                    int v = a - E, u = b - E, oz = FloorDiv(v, CHUNK), ox = FloorDiv(u, CHUNK);
                    distance[a * SIDE + b] = tiles.TryGetValue((tile.X + ox, tile.Y + oz), out var owner)
                        && owner.Dirty[(v - oz * CHUNK) * R + (u - ox * CHUNK)] ? 0f : FAR;
                }
            Chamfer(distance);
            mask = new bool[R * R];
            var any = false;
            for (var k = 0; k < R; k++)
                for (var j = 0; j < R; j++) any |= mask[k * R + j] = distance[(k + E) * SIDE + j + E] <= TerrainTileForm.REACH;
            return any;
        }

        // A copy of the Source map the export wrote: the one kept before the first Apply, else the Source map itself where it still
        // holds the exported heights. Null when an Apply overwrote it before copies were kept.
        private static float[] ExportedSource(Tile tile)
        {
            foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(AssetDatabase.GetAssetPath(tile.Data)))
                if (asset is Texture2D texture && texture.name == TerrainChunkExport.EXPORTED_NAME) return texture.GetPixelData<float>(0).ToArray();
            var pixels = tile.Source.GetPixelData<float>(0).ToArray();
            var heights = new float[R, R];
            for (var k = 0; k < R; k++)
                for (var j = 0; j < R; j++) heights[k, j] = Mathf.Clamp01((pixels[(k * R + j) * 2 + 1] - tile.BaseY) / tile.Range);
            return TerrainChunkExport.ReadExportedHashes().TryGetValue((tile.X, tile.Y), out var hash)
                && hash == TerrainChunkExport.HashAsStored(heights) ? pixels : null;
        }

        internal static void ShowResetReport(Report report)
        {
            if (report.Cancelled) return;
            var message = $"Rolled back {report.Rewritten} tile(s) and repainted {report.Painted} (neighbours included).";
            if (report.PaintSkipped) message += "\nNothing was repainted: TerrainTileAutoPaint.compute was not found.";
            if (report.NoSource > 0) message += $"\n{report.NoSource} tile(s) have no Source map and were skipped: export them again.";
            if (report.NoExport > 0) message += $"\n{report.NoExport} tile(s) no longer hold their exported heights and were skipped: export them again with Overwrite hand-edited.";
            EditorUtility.DisplayDialog("Roll Back Terrain Edits", message, "OK");
        }

        /// <summary>
        /// The field a pass rebuilds tile (x, z)'s form map and cliff meshes from (side SIDE, world metres), or null when the tile
        /// has no Source map. It is the field the export details the tile from (each tile's stored smooth field, detailed, with
        /// cave mouths laid) plus whatever roads and water have since done to each tile's ground. Two tiles built this way hold
        /// the same values where their fields overlap, whichever pass built them, so their cliff meshes and form maps meet at the
        /// shared edge. Reads every tile from its TerrainData asset, so Source maps must be final before it is called.
        /// </summary>
        internal static float[] PassField(int x, int z)
        {
            var owners = new Dictionary<(int, int), (float[] Smooth, float[,] Change)>();
            (float[] Smooth, float[,] Change) Owner(int ox, int oz)
            {
                if (owners.TryGetValue((ox, oz), out var found)) return found;
                (float[] Smooth, float[,] Change) result = (null, null);
                var data = AssetDatabase.LoadAssetAtPath<TerrainData>(TerrainChunkExport.DataPath(x + ox, z + oz));
                Texture2D source = null;
                if (data != null && data.heightmapResolution == R)
                    foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(AssetDatabase.GetAssetPath(data)))
                        if (asset is Texture2D texture && texture.name == TerrainChunkExport.SOURCE_NAME) source = texture;
                if (source != null && source.width == R && source.height == R)
                {
                    var pixels = source.GetPixelData<float>(0);
                    var smooth = new float[R * R];
                    for (var i = 0; i < smooth.Length; i++) smooth[i] = pixels[i * 2];
                    // What roads and water did: the heights now less the bare ground under them, in metres.
                    var change = data.GetHeights(0, 0, R, R);
                    var ground = TerrainTileRoad.Ground(data);
                    var range = data.size.y;
                    for (var k = 0; k < R; k++)
                        for (var j = 0; j < R; j++) change[k, j] = (change[k, j] - ground[k, j]) * range;
                    result = (smooth, change);
                }
                owners[(ox, oz)] = result;
                return result;
            }

            var own = Owner(0, 0);
            if (own.Smooth == null) return null;
            var field = new float[SIDE * SIDE];
            var changes = new float[SIDE * SIDE];
            for (var a = 0; a < SIDE; a++)
            {
                var v = a - E;
                var oz = FloorDiv(v, CHUNK);
                for (var b = 0; b < SIDE; b++)
                {
                    var u = b - E;
                    var ox = FloorDiv(u, CHUNK);
                    var owner = Owner(ox, oz);
                    int lu = u - ox * CHUNK, lv = v - oz * CHUNK;
                    if (owner.Smooth == null)
                    {
                        // Beyond the exported tiles: this tile's nearest sample, as Apply reads it there.
                        owner = own;
                        lu = Math.Clamp(u, 0, R - 1);
                        lv = Math.Clamp(v, 0, R - 1);
                    }
                    field[a * SIDE + b] = owner.Smooth[lv * R + lu];
                    changes[a * SIDE + b] = owner.Change[lv, lu];
                }
            }

            var detail = TerrainDetailSettings.Load();
            int originX = x * CHUNK - CHUNK / 2 - E, originZ = z * CHUNK - CHUNK / 2 - E;
            var detailed = detail.Enabled ? TerrainTileDetail.Apply(field, SIDE, originX, originZ, detail) : field;
            CaveGround.Lay(detailed, SIDE, originX, originZ);   // cave mouths, laid on the land after its detail, as the export does
            for (var i = 0; i < detailed.Length; i++) detailed[i] += changes[i];
            return detailed;
        }

        // The tile's detailed field (side SIDE, world metres) taken straight from the heights the tiles hold, with no detail pass;
        // beyond the loaded tiles it repeats this tile's nearest sample. Only for tiles PassField cannot build.
        private static float[] CurrentField(Dictionary<(int, int), Tile> tiles, Tile tile)
        {
            var field = new float[SIDE * SIDE];
            for (var a = 0; a < SIDE; a++)
            {
                var v = a - E;
                var oz = FloorDiv(v, CHUNK);
                for (var b = 0; b < SIDE; b++)
                {
                    var u = b - E;
                    var ox = FloorDiv(u, CHUNK);
                    field[a * SIDE + b] = tiles.TryGetValue((tile.X + ox, tile.Y + oz), out var owner)
                        ? owner.Current[(v - oz * CHUNK) * R + (u - ox * CHUNK)]
                        : tile.Current[Math.Clamp(v, 0, R - 1) * R + Math.Clamp(u, 0, R - 1)];
                }
            }
            return field;
        }

        private static Terrain FindTerrain(Scene scene)
        {
            foreach (var root in scene.GetRootGameObjects())
                if (root.name == TerrainChunkExport.TERRAIN_OBJECT_NAME && root.TryGetComponent<Terrain>(out var terrain)) return terrain;
            return null;
        }

        private static bool AddTile(Dictionary<(int, int), Tile> tiles, Terrain terrain)
        {
            var component = terrain.GetComponent<TerrainTileComponent>();
            if (component == null) return false;
            return AddTile(tiles, terrain, component.TileX, component.TileZ, terrain.terrainData, terrain.transform.position.y, false);
        }

        // Reads a tile's heights and Source map; false (and the tile is left out) when it has no usable Source map. terrain is null
        // for a tile read from its TerrainData asset without opening its scene. A margin tile is never rewritten, whether its scene
        // is open or not.
        private static bool AddTile(Dictionary<(int, int), Tile> tiles, Terrain terrain, int x, int y, TerrainData data, float baseY,
            bool marginOnly)
        {
            if (tiles.ContainsKey((x, y))) return true;
            Texture2D source = null;
            foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(AssetDatabase.GetAssetPath(data)))
                if (asset is Texture2D texture && texture.name == TerrainChunkExport.SOURCE_NAME) source = texture;
            if (source == null || source.width != R || source.height != R || data.heightmapResolution != R) return false;

            var tile = new Tile
            {
                X = x, Y = y, Terrain = terrain, Data = data, Source = source, MarginOnly = marginOnly,
                BaseY = baseY, Range = data.size.y,
                Smooth = new float[R * R], Edit = new float[R * R], Current = new float[R * R], Dirty = new bool[R * R]
            };
            // Without what water did to them: the Source map and the detail pass know nothing of water, which is applied again last.
            var heights = TerrainTileRoad.Ground(data);
            var pixels = source.GetPixelData<float>(0);
            for (var k = 0; k < R; k++)
                for (var j = 0; j < R; j++)
                {
                    var i = k * R + j;
                    var current = tile.BaseY + heights[k, j] * tile.Range;
                    var smooth = pixels[i * 2];
                    var written = pixels[i * 2 + 1];
                    var edited = Mathf.Abs(current - written) > EDIT_THRESHOLD;
                    tile.Current[i] = current;
                    tile.Dirty[i] = edited;
                    tile.Smooth[i] = smooth;
                    tile.Edit[i] = edited ? current - written : 0f;
                    tile.AnyDirty |= edited;
                }
            // A margin tile is there for its ground alone. It is never rewritten, and an edit of its own waits until it is in scope.
            if (tile.MarginOnly)
            {
                Array.Clear(tile.Dirty, 0, tile.Dirty.Length);
                Array.Clear(tile.Edit, 0, tile.Edit.Length);   // not in its Source map, so not in the field the export would build
                tile.AnyDirty = false;
            }
            tiles[(tile.X, tile.Y)] = tile;
            return true;
        }

        // Gives one tile's samples inside area their new smooth heights, and marks those that changed as edited.
        private static void Reshape(Tile tile, RectInt area, Func<int, int, float, float, float> reshape, Func<int, int, bool> mark)
        {
            int originX = tile.X * CHUNK - CHUNK / 2, originZ = tile.Y * CHUNK - CHUNK / 2;
            for (var k = 0; k < R; k++)
            {
                var z = originZ + k;
                if (z < area.yMin || z > area.yMax) continue;
                for (var j = 0; j < R; j++)
                {
                    var x = originX + j;
                    if (x < area.xMin || x > area.xMax) continue;
                    var i = k * R + j;
                    var smooth = reshape(x, z, tile.Smooth[i], tile.Current[i]);
                    if (Mathf.Abs(smooth - tile.Smooth[i]) <= EDIT_THRESHOLD && (mark == null || !mark(x, z))) continue;   // mark: written again all the same
                    tile.Smooth[i] = smooth;
                    tile.Dirty[i] = true;
                    tile.AnyDirty = true;
                }
            }
        }

        private static bool NearEdit(Dictionary<(int, int), Tile> tiles, Tile tile)
        {
            for (var dz = -1; dz <= 1; dz++)
                for (var dx = -1; dx <= 1; dx++)
                    if (tiles.TryGetValue((tile.X + dx, tile.Y + dz), out var other) && other.AnyDirty) return true;
            return false;
        }

        // Whether one of the eight tiles round this one was exported but is not here (it has no usable Source map). Rewrite would
        // then stand in a repeat of this tile's edge for its ground, and the two would part along their shared edge.
        private static bool MissingNeighbour(Dictionary<(int, int), Tile> tiles, Tile tile)
        {
            for (var dz = -1; dz <= 1; dz++)
                for (var dx = -1; dx <= 1; dx++)
                    if ((dx != 0 || dz != 0) && !tiles.ContainsKey((tile.X + dx, tile.Y + dz))
                        && File.Exists(TerrainChunkExport.DataPath(tile.X + dx, tile.Y + dz))) return true;
            return false;
        }

        // Re-runs the detail pass for one tile over the 3 x 3 tiles around it and writes what changed. Returns false when no edit
        // is within MESH_REACH metres of the tile. paintMask (R x R, row = Z) marks the samples Auto-Paint must repaint.
        private static bool Rewrite(Dictionary<(int, int), Tile> tiles, Tile tile, in TerrainDetailSettings detail,
            in CliffMeshSettings cliffs, TerrainPaintTables tables, WaterDocument water, out bool[] paintMask)
        {
            paintMask = null;
            var smooth = new float[SIDE * SIDE];
            var edit = new float[SIDE * SIDE];
            var current = new float[SIDE * SIDE];
            var distance = new float[SIDE * SIDE];
            for (var a = 0; a < SIDE; a++)
            {
                var v = a - E;
                var oz = FloorDiv(v, CHUNK);
                for (var b = 0; b < SIDE; b++)
                {
                    var u = b - E;
                    var ox = FloorDiv(u, CHUNK);
                    var i = a * SIDE + b;
                    if (tiles.TryGetValue((tile.X + ox, tile.Y + oz), out var owner))
                    {
                        var s = (v - oz * CHUNK) * R + (u - ox * CHUNK);
                        smooth[i] = owner.Smooth[s];
                        edit[i] = owner.Edit[s];
                        current[i] = owner.Current[s];
                        distance[i] = owner.Dirty[s] ? 0f : FAR;
                    }
                    else
                    {
                        // Beyond the loaded tiles: repeat this tile's nearest sample. It is never counted as an edit.
                        var s = Math.Clamp(v, 0, R - 1) * R + Math.Clamp(u, 0, R - 1);
                        smooth[i] = tile.Smooth[s];
                        edit[i] = tile.Edit[s];
                        current[i] = tile.Current[s];
                        distance[i] = FAR;
                    }
                }
            }

            // The edit joins the smooth field smoothed over EDIT_SMOOTH metres. The heights it is measured against carry the detail
            // of earlier runs, so an unsmoothed edit would put that detail into the smooth field and the pass would carve it a
            // second time. Smoothed, each edit moves the land once and the pass puts its own detail on the result once.
            SmoothEdit(edit);
            for (var i = 0; i < smooth.Length; i++) smooth[i] += edit[i];

            Chamfer(distance);
            var nearest = FAR;
            for (var k = 0; k < R; k++)
                for (var j = 0; j < R; j++) nearest = Math.Min(nearest, distance[(k + E) * SIDE + j + E]);
            if (nearest >= MESH_REACH) return false;

            int originX = tile.X * CHUNK - CHUNK / 2 - E, originZ = tile.Y * CHUNK - CHUNK / 2 - E;
            var detailed = detail.Enabled ? TerrainTileDetail.Apply(smooth, SIDE, originX, originZ, detail) : (float[])smooth.Clone();
            CaveGround.Lay(detailed, SIDE, originX, originZ);   // cave mouths, laid on the land after its detail
            var field = new float[SIDE * SIDE];
            for (var i = 0; i < field.Length; i++)
                field[i] = current[i] + Mathf.Clamp01((INFLUENCE - distance[i]) / FEATHER) * (detailed[i] - current[i]);

            var heights = TerrainTileRoad.Ground(tile.Data);
            paintMask = new bool[R * R];
            for (var k = 0; k < R; k++)
                for (var j = 0; j < R; j++)
                {
                    var i = (k + E) * SIDE + j + E;
                    paintMask[k * R + j] = distance[i] < DERIVED_REACH;
                    if (distance[i] < INFLUENCE) heights[k, j] = Mathf.Clamp01((field[i] - tile.BaseY) / tile.Range);
                }
            if (nearest < INFLUENCE)
            {
                // The first Apply keeps the exported Source map, so the edits can be rolled back past it.
                var exported = ExportedSource(tile);
                if (exported != null) TerrainChunkExport.WriteExportedSource(tile.Data, exported);
                tile.Data.SetHeights(0, 0, heights);
                Undo.ClearUndo(tile.Data);   // undoing an older brush stroke would leave the heights out of step with the Source map
                TerrainTileShore.Clear(tile.Data);
                TerrainTileRoad.Clear(tile.Data);
                heights = tile.Data.GetHeights(0, 0, R, R);   // as the terrain rounded them
                var pixels = new float[R * R * 2];
                for (var k = 0; k < R; k++)
                    for (var j = 0; j < R; j++)
                    {
                        var i = (k * R + j) * 2;
                        pixels[i] = smooth[(k + E) * SIDE + j + E];
                        pixels[i + 1] = tile.BaseY + heights[k, j] * tile.Range;
                    }
                tile.Source.SetPixelData(pixels, 0);
                tile.Source.Apply(false, false);
                EditorUtility.SetDirty(tile.Source);
            }

            // The form map and cliffs come from detailed, not field: detailed is exactly what the export builds from these Source
            // maps, so every tile, whichever pass built it last, has the same ground along a shared edge. field blends into
            // heights read back from the terrain, which differ from it by rounding, by the feather and by older detail.
            Refresh(tile.Terrain, tile.X, tile.Y, detailed, paintMask, cliffs, tables,
                TerrainTileRoadApply.BodiesNear(water, new Vector2Int(tile.X, tile.Y)));
            return true;
        }

        // Rebuilds everything that follows a tile's heights: the form map (new where mask is true, as it was elsewhere), the cliff
        // and talus meshes from the detailed field (side SIDE, world metres; cliffs stay clear of the rivers among bodies), and the scene's Cliffs and Talus objects.
        internal static void Refresh(Terrain terrain, int x, int z, float[] field, bool[] mask, in CliffMeshSettings cliffs, TerrainPaintTables tables,
            IReadOnlyList<WaterBody> bodies = null)
        {
            var data = terrain.terrainData;
            var dataPath = AssetDatabase.GetAssetPath(data);
            var form = TerrainTileForm.Bake(field, SIDE, E);
            Texture2D formTexture = null;
            foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(dataPath))
                if (asset is Texture2D texture && texture.name == TerrainChunkExport.FORM_NAME) formTexture = texture;
            if (formTexture != null && formTexture.width == TerrainTileForm.SIDE)
            {
                var old = formTexture.GetRawTextureData<byte>();
                for (var k = 0; k < R; k++)
                    for (var j = 0; j < R; j++)
                    {
                        if (mask[k * R + j]) continue;
                        var p = (k * R + j) * 4;
                        form[p] = old[p];
                        form[p + 1] = old[p + 1];
                        form[p + 2] = old[p + 2];
                        form[p + 3] = old[p + 3];
                    }
                formTexture.SetPixelData(form, 0);
                formTexture.Apply(false, false);
            }

            TerrainChunkExport.WriteCliffs(data, dataPath, x, z, field, cliffs, bodies);
            var rules = tables != null ? tables.Rules[0] : Vector4.zero;
            TerrainChunkExport.WriteTalus(data, dataPath, x, z, form, tables != null, rules.x, rules.y);
            EditorUtility.SetDirty(data);
            AssetDatabase.SaveAssetIfDirty(data);

            var terrainObject = terrain.gameObject;
            var painted = terrainObject.TryGetComponent<TerrainTilePaint>(out var paint);
            var pending = new TerrainChunkExport.Pending { X = x, Y = z, Painted = painted };
            var cliffRenderer = TerrainChunkExport.ApplyCliffs(terrainObject, pending, dataPath, terrainObject.layer);
            var talusRenderers = TerrainChunkExport.ApplyTalus(terrainObject, pending, dataPath, terrainObject.layer);
            if (painted)
            {
                paint.EditorAssignCliffs(cliffRenderer);
                paint.EditorAssignTalus(talusRenderers);
                paint.Rebind();
                EditorUtility.SetDirty(paint);
            }
            EditorSceneManager.MarkSceneDirty(terrainObject.scene);
        }

        // A box mean of radius EDIT_SMOOTH metres over the mosaic, in place; the rim repeats its edge sample. Every tile that
        // shares a sample reads the same neighbours around it, so they stay in step at their shared edges.
        private static void SmoothEdit(float[] values)
        {
            const int W = 2 * EDIT_SMOOTH + 1;
            var rows = new float[values.Length];
            for (var a = 0; a < SIDE; a++)
            {
                var row = a * SIDE;
                var sum = values[row] * EDIT_SMOOTH;
                for (var b = 0; b <= EDIT_SMOOTH; b++) sum += values[row + b];
                for (var b = 0; b < SIDE; b++)
                {
                    rows[row + b] = sum / W;
                    sum += values[row + Math.Min(b + EDIT_SMOOTH + 1, SIDE - 1)] - values[row + Math.Max(b - EDIT_SMOOTH, 0)];
                }
            }
            for (var b = 0; b < SIDE; b++)
            {
                var sum = rows[b] * EDIT_SMOOTH;
                for (var a = 0; a <= EDIT_SMOOTH; a++) sum += rows[a * SIDE + b];
                for (var a = 0; a < SIDE; a++)
                {
                    values[a * SIDE + b] = sum / W;
                    sum += rows[Math.Min(a + EDIT_SMOOTH + 1, SIDE - 1) * SIDE + b] - rows[Math.Max(a - EDIT_SMOOTH, 0) * SIDE + b];
                }
            }
        }

        // Turns d (0 at an edited sample, FAR elsewhere) into the distance in metres to the nearest edited sample.
        private static void Chamfer(float[] d)
        {
            for (var a = 0; a < SIDE; a++)
                for (var b = 0; b < SIDE; b++)
                {
                    var i = a * SIDE + b;
                    var best = d[i];
                    if (b > 0) best = Math.Min(best, d[i - 1] + 1f);
                    if (a > 0)
                    {
                        best = Math.Min(best, d[i - SIDE] + 1f);
                        if (b > 0) best = Math.Min(best, d[i - SIDE - 1] + DIAGONAL);
                        if (b < SIDE - 1) best = Math.Min(best, d[i - SIDE + 1] + DIAGONAL);
                    }
                    d[i] = best;
                }
            for (var a = SIDE - 1; a >= 0; a--)
                for (var b = SIDE - 1; b >= 0; b--)
                {
                    var i = a * SIDE + b;
                    var best = d[i];
                    if (b < SIDE - 1) best = Math.Min(best, d[i + 1] + 1f);
                    if (a < SIDE - 1)
                    {
                        best = Math.Min(best, d[i + SIDE] + 1f);
                        if (b < SIDE - 1) best = Math.Min(best, d[i + SIDE + 1] + DIAGONAL);
                        if (b > 0) best = Math.Min(best, d[i + SIDE - 1] + DIAGONAL);
                    }
                    d[i] = best;
                }
        }

        private static int FloorDiv(int value, int divisor) => (int)Math.Floor(value / (double)divisor);
    }
}
