using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.Client.Rendering;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// Applies the saved roads to the exported tiles: grades the ground (TerrainTileRoad) under the water, if there is any, puts
    /// the water back over it, rebuilds the form map, cliffs and talus where the ground changed, builds each tile's Road child
    /// (RoadBridges), Road Stones child (RoadStones: slabs and kerbs) and Road Cutting child (RoadCutting: the rock of cuts), and gives the terrain the maps
    /// it draws roads from (RoadPaint). Roads are a layer between the World Editor's export (with the
    /// terrain edits made in Unity) and water. What the tiles hold is recorded (<see cref="APPLIED_PATH"/>, with every road as it
    /// was applied), so only the tiles a change reaches are built again, and the export and terrain edits can put the roads back
    /// over new ground (<see cref="Run"/>).
    /// </summary>
    internal static class TerrainTileRoadApply
    {
        internal const string OBJECT_NAME = "Road";
        internal const string FOLDER_NAME = "Roads";
        internal const string FOLDER = TerrainChunkExport.SCENE_FOLDER + "/" + FOLDER_NAME;
        internal const string APPLIED_PATH = TerrainChunkExport.SCENE_FOLDER + "/Roads.applied.json";
        private const string STONES_OBJECT_NAME = "Road Stones";
        private const string CUTTING_OBJECT_NAME = "Road Cutting";
        private const string STONE_MATERIAL_PATH = "Assets/Materials/mat_road_stone.mat";
        private const string STONE_SHADER = "Ninth Age/Road Stone";
        private const string MASONRY_MATERIAL_PATH = "Assets/Materials/mat_road_masonry.mat";
        private const string MASONRY_SHADER = "Ninth Age/Masonry";
        private const string DECK_MATERIAL_PATH = "Assets/Materials/mat_road_deck.mat";
        private const string DECK_SHADER = "Ninth Age/Road Deck";
        // Raise this with every change to how roads shape, paint or build a tile: the next Apply then builds them all.
        internal const int BUILD = 14;

        private const int R = TerrainChunkExport.HEIGHTMAP_RESOLUTION;
        private const int CHUNK = TerrainChunkExport.CHUNK_METRES;
        private const int CACHED_TILES = 256;   // tiles of heights kept in memory at once
        private const int PART_TILES = 32;      // tiles that are finished and recorded before the next are begun

        internal sealed class Report
        {
            internal int Shaped, Built;                       // tiles whose ground roads shape; tiles that hold a road mesh
            internal int Tiles;                               // tiles that were looked at
            internal readonly List<string> Notes = new();     // one sentence per tile or road left out
            internal bool PaintSkipped;
            internal bool Stopped;                            // by the user, before all were done
        }

        [Serializable]
        private sealed class AppliedRoad
        {
            public int ID;
            public string Hash;       // of Json
            public string Json;       // the road as it was applied, with its course
            public Vector2Int[] Tiles;
        }

        [Serializable]
        private sealed class Record
        {
            public int Build;
            public List<AppliedRoad> Roads = new();
            public List<Vector2Int> Unfinished = new();   // tiles still to build, from a run that was stopped
        }

        /// <summary>What the tiles hold.</summary>
        internal sealed class State
        {
            internal readonly Dictionary<int, string> Roads = new();   // the <see cref="Text"/> of each road, by ID
            internal int Unfinished;                                   // tiles still to build, from a run that was stopped
            internal bool Current;                                     // built the way this version builds them
        }

        internal static string AssetPath(int x, int z) => $"{FOLDER}/RoadTile_{x}_{z}.asset";
        private static string StonesPath(int x, int z) => $"{FOLDER}/RoadStones_{x}_{z}.asset";
        private static string CuttingPath(int x, int z) => $"{FOLDER}/RoadCutting_{x}_{z}.asset";

        /// <summary>Whether roads are being laid on the tiles or taken off them now: the ground changes, but not the land itself.</summary>
        internal static bool Laying { get; private set; }

        private static List<Road> _recorded;       // the roads of the record as it was when last read, for On
        private static DateTime _recordedAt;

        /// <summary>The applied roads that reach tile (x, z).</summary>
        internal static List<Road> On(int x, int z)
        {
            if (!File.Exists(APPLIED_PATH)) return new List<Road>();
            var at = File.GetLastWriteTimeUtc(APPLIED_PATH);
            if (_recorded == null || at != _recordedAt)
            {
                _recorded = ReadRecord().Roads.ConvertAll(Read);
                _recordedAt = at;
            }
            var area = Rect.MinMaxRect((x - 0.5f) * CHUNK, (z - 0.5f) * CHUNK, (x + 0.5f) * CHUNK, (z + 0.5f) * CHUNK);
            return _recorded.FindAll(road => Inflate(road.Bounds(), RoadGrade.Reach(road) + TerrainTileCliffs.REACH).Overlaps(area));
        }

        /// <summary>The roads on the tiles; null when there are none and no run that was stopped has tiles left. Throws <see cref="InvalidDataException"/> when the record can't be read.</summary>
        internal static State Applied()
        {
            var record = ReadRecord();
            if (record.Roads.Count == 0 && record.Unfinished.Count == 0) return null;
            var state = new State { Unfinished = record.Unfinished.Count, Current = record.Build == BUILD };
            foreach (var road in record.Roads) state.Roads[road.ID] = road.Json;
            return state;
        }

        /// <summary>What of a laid road (RoadLayout) goes on the tiles, as text: all but its name.</summary>
        internal static string Text(Road road)
        {
            var name = road.Name;
            road.Name = "";
            road.Pack();
            try { return JsonUtility.ToJson(road); }
            finally { road.Name = name; }
        }

        /// <summary>
        /// Brings the exported tiles up to date with the document: roads that changed, or were removed, are built again on the
        /// tiles they reach now and reached before. With <paramref name="everything"/> all of them are. Works in parts of
        /// <see cref="PART_TILES"/> tiles and records each, so it can be stopped between two and go on another time. Scenes that are not
        /// open are opened and closed again, and every changed scene is saved; the caller has already asked about unsaved scenes.
        /// Throws <see cref="InvalidOperationException"/> when the export manifest or the road shader is missing.
        /// </summary>
        internal static Report Apply(RoadDocument document, bool everything = false)
        {
            var report = new Report();
            var wanted = new List<AppliedRoad>();
            var water = TerrainTileWaterApply.Applied();
            foreach (var road in document.Roads)
                if (road.Course == null || road.Course.Count < 2) report.Notes.Add($"{Name(road)}: has no course yet, so it is not applied.");
            var notes = new List<(int ID, string Text)>();
            var laid = RoadLayout.Lay(document.Roads, document.Junctions, Rivers(water), notes);
            foreach (var (id, text) in notes) report.Notes.Add($"{Name(document.Find(id))}: {text}");
            var bridges = RoadCrossings.Find(laid, Rivers(water));
            foreach (var road in laid)
            {
                var json = Text(road);
                // A road whose bridges change counts as changed.
                var hash = Hash128.Compute(json + "|" + RoadCrossings.Text(bridges, road.ID)).ToString();
                wanted.Add(new AppliedRoad { ID = road.ID, Json = json, Hash = hash, Tiles = TilesOf(road).ToArray() });
            }
            Bring(wanted, ReadRecord(), everything, report, water);
            return report;
        }

        /// <summary>Takes every road off the exported tiles: the ground goes back to exactly what it was before roads, terrain edits included. The saved roads are kept.</summary>
        internal static Report Remove()
        {
            var report = new Report();
            Bring(new List<AppliedRoad>(), ReadRecord(), true, report, TerrainTileWaterApply.Applied());
            return report;
        }

        /// <summary>
        /// For the export and Terrain Edits, which write new ground under the tiles in <paramref name="around"/>: puts the applied
        /// roads over it again on those tiles and the eight around each, then the applied <paramref name="water"/> (null when there is none).
        /// With no road applied this is just the water.
        /// </summary>
        internal static void Run(WaterDocument water, IEnumerable<Vector2Int> around)
        {
            var tiles = around.ToList();
            var record = ReadRecord();
            if (record.Roads.Count == 0)
            {
                if (water != null && tiles.Count > 0) TerrainTileWaterApply.Run(water, tiles);
                return;
            }
            var wanted = new HashSet<Vector2Int>();
            foreach (var tile in tiles)
                for (var dz = -1; dz <= 1; dz++)
                    for (var dx = -1; dx <= 1; dx++) wanted.Add(new Vector2Int(tile.x + dx, tile.y + dz));
            var reached = new HashSet<Vector2Int>();
            foreach (var road in record.Roads) reached.UnionWith(road.Tiles);
            reached.IntersectWith(wanted);
            var report = new Report();
            var roads = record.Roads.ConvertAll(Read);
            var bridges = RoadCrossings.Find(roads, Rivers(water));
            if (reached.Count > 0) Build(reached.ToList(), roads, bridges, report, water, true, (text, done) => EditorUtility.DisplayProgressBar("Applying roads", text, done));
            EditorUtility.ClearProgressBar();
            // The tiles that roads do not reach still get their water.
            var rest = tiles.Where(tile => !reached.Contains(tile)).ToList();
            if (water != null && rest.Count > 0) TerrainTileWaterApply.Run(water, rest);
        }

        // Turns what the tiles hold, which is `record`, into `wanted`, part by part.
        private static void Bring(List<AppliedRoad> wanted, Record record, bool everything, Report report, WaterDocument water)
        {
            everything |= record.Build != BUILD;
            var was = record.Roads.ToDictionary(road => road.ID);
            var open = new HashSet<Vector2Int>(record.Unfinished);
            foreach (var road in wanted)
            {
                var old = was.TryGetValue(road.ID, out var found) ? found : null;
                if (!everything && old != null && old.Hash == road.Hash) continue;
                open.UnionWith(road.Tiles);
                if (old != null) open.UnionWith(old.Tiles);
            }
            var kept = new HashSet<int>(wanted.Select(road => road.ID));
            foreach (var old in record.Roads)
                if (everything || !kept.Contains(old.ID)) open.UnionWith(old.Tiles);

            // Recorded before the first tile changes, so a run that stops halfway can still be finished or removed.
            record.Build = BUILD;
            record.Roads = wanted;
            var tiles = open.OrderBy(tile => tile.y).ThenBy(tile => tile.x).ToList();
            var roads = wanted.ConvertAll(Read);
            var bridges = RoadCrossings.Find(roads, Rivers(water));
            foreach (var bridge in bridges)
                if (bridge.Clearance < RoadCrossings.LOW_CLEARANCE)
                    report.Notes.Add($"The bridge over {bridge.RiverName} at ({bridge.Place.x:0}, {bridge.Place.y:0}) is only {Mathf.Max(0f, bridge.Clearance):0.0} m above the water: floods will reach it. Move a node so the road crosses higher up.");
            Laying = true;
            try
            {
                for (var start = 0; start < tiles.Count; start += PART_TILES)
                {
                    var batch = tiles.GetRange(start, Math.Min(PART_TILES, tiles.Count - start));
                    record.Unfinished = tiles.GetRange(start, tiles.Count - start);
                    WriteRecord(record);
                    var parts = (tiles.Count + PART_TILES - 1) / PART_TILES;
                    var part = start / PART_TILES;
                    var label = parts > 1 ? $"Part {part + 1:N0} of {parts:N0}. " : "";
                    Build(batch, roads, bridges, report, water, false, (text, done) =>
                    {
                        if (parts == 1) EditorUtility.DisplayProgressBar("Applying roads", text, done);
                        else if (EditorUtility.DisplayCancelableProgressBar(report.Stopped ? "Stopping after this part" : "Applying roads", label + text, (part + done) / parts))
                            report.Stopped = true;
                    });
                    var left = start + batch.Count;
                    record.Unfinished = tiles.GetRange(left, tiles.Count - left);
                    WriteRecord(record);
                    report.Stopped &= left < tiles.Count;
                    if (report.Stopped) return;
                    if (parts > 1) EditorUtility.UnloadUnusedAssetsImmediate();
                }
            }
            finally
            {
                Laying = false;
                EditorUtility.ClearProgressBar();
            }
            record.Unfinished = new List<Vector2Int>();
            WriteRecord(record);
        }

        // Shapes the ground of these tiles for the roads (taking it back where there are none), puts the water over it again, and
        // builds each tile's mesh and paint. Building a tile again without changes gives the same tile. `newLand` is whether the
        // ground under the roads is new as well, so that rivers may have to find another course.
        private static void Build(List<Vector2Int> tiles, List<Road> roads, List<RoadBridge> bridges, Report report, WaterDocument water, bool newLand, Action<string, float> progress)
        {
            if (tiles.Count == 0) return;
            report.Tiles += tiles.Count;
            if (!TerrainChunkExport.TryReadHeightRange(out var baseY, out var range))
                throw new InvalidOperationException($"{TerrainChunkExport.MANIFEST_PATH} is missing: export the terrain first.");
            var paved = roads.Exists(RoadPaint.IsPaved);
            var stoneMaterial = roads.Count > 0 ? LoadMaterial(STONE_MATERIAL_PATH, STONE_SHADER) : null;
            var masonryMaterial = bridges.Count > 0 ? LoadMaterial(MASONRY_MATERIAL_PATH, MASONRY_SHADER) : null;
            if (masonryMaterial != null)
            {
                masonryMaterial.SetTexture("_Masonry", RoadMasonry.Pictures());
                EditorUtility.SetDirty(masonryMaterial);
            }
            var deckMaterial = bridges.Count > 0 ? LoadMaterial(DECK_MATERIAL_PATH, DECK_SHADER) : null;
            var cobbles = paved ? RoadStones.Cobbles() : null;
            var boxes = roads.ToDictionary(road => road, road => Inflate(road.Bounds(), RoadGrade.Reach(road) + TerrainTileRoad.REACH));

            // A tile's data when it is exported and shares the current height range, else null.
            TerrainData Data(int x, int z)
            {
                var data = AssetDatabase.LoadAssetAtPath<TerrainData>(TerrainChunkExport.DataPath(x, z));
                return data != null && data.heightmapResolution == R && Mathf.Approximately(data.size.y, range) ? data : null;
            }
            Func<int, int, float[,]> Cached(Func<TerrainData, float[,]> read)
            {
                var cache = new Dictionary<(int, int), float[,]>();
                return (x, z) =>
                {
                    if (cache.TryGetValue((x, z), out var heights)) return heights;
                    if (cache.Count >= CACHED_TILES) cache.Clear();
                    var data = Data(x, z);
                    return cache[(x, z)] = data != null ? read(data) : null;
                };
            }
            List<Road> Near(Vector2Int tile)
            {
                var area = Rect.MinMaxRect((tile.x - 0.5f) * CHUNK, (tile.y - 0.5f) * CHUNK, (tile.x + 0.5f) * CHUNK, (tile.y + 0.5f) * CHUNK);
                return roads.FindAll(road => boxes[road].Overlaps(area));
            }

            try
            {
                // Ground first, for every tile. Each is worked from heights before roads and water, so the order does not matter.
                var changes = new Dictionary<Vector2Int, bool[]>();
                var written = new List<Vector2Int>();
                var before = Cached(TerrainTileRoad.Ground);
                for (var i = 0; i < tiles.Count; i++)
                {
                    var tile = tiles[i];
                    progress($"Grading World_{tile.x}_{tile.y}", 0.4f * i / tiles.Count);
                    var data = Data(tile.x, tile.y);
                    var near = Near(tile);
                    if (data == null)
                    {
                        if (near.Count > 0) report.Notes.Add($"World_{tile.x}_{tile.y}: not exported at the current height range, skipped.");
                        continue;
                    }
                    var hadWater = TerrainTileShore.Find(data, TerrainTileShore.HEIGHTS_NAME) != null;
                    var change = TerrainTileRoad.Shape(data, tile.x, tile.y, baseY, near, bridges, before);
                    if (!change.Any) continue;
                    // The heights were written without the water: its record of them no longer holds, and the water is shaped again below.
                    if (hadWater) TerrainTileShore.Clear(data);
                    changes[tile] = change.Shaped;
                    written.Add(tile);
                    report.Shaped++;
                }
                AssetDatabase.SaveAssets();
                if (water != null && written.Count > 0)
                {
                    progress("Putting the water back over the new ground", 0.4f);
                    TerrainTileWaterApply.Run(water, written, newLand);
                }

                // Then everything that follows from the ground, now that every neighbour holds its final heights.
                var after = Cached(data => data.GetHeights(0, 0, R, R));
                var painter = TerrainTileAutoPainter.DefaultShader();
                report.PaintSkipped = painter == null;
                var tables = AssetDatabase.LoadAssetAtPath<TerrainPaintTables>(TerrainChunkExport.TABLES_PATH);
                var cliffs = CliffMeshSettings.Load();
                RoadPaintSettings.Resolve(tables, out var dirt, out var gravel, out var problem);
                if (problem != null && roads.Count > 0) report.Notes.Add(problem);
                for (var i = 0; i < tiles.Count; i++)
                {
                    var tile = tiles[i];
                    progress($"Building World_{tile.x}_{tile.y}", 0.5f + 0.5f * i / tiles.Count);
                    var data = Data(tile.x, tile.y);
                    if (data == null) continue;
                    var near = Near(tile);
                    var maps = RoadPaint.Of(near, bridges, tile.x, tile.y);
                    var reshaped = NearShaped(changes, tile, out var mask);
                    if (!reshaped && maps == null && !RoadPaint.Has(data) && !File.Exists(AssetPath(tile.x, tile.y))) continue;
                    var note = Finish(tile, near, bridges, stoneMaterial, masonryMaterial, deckMaterial, cobbles, reshaped, mask, maps, (dirt, gravel), after, baseY, range, painter, tables, cliffs,
                        BodiesNear(water, tile), out var built);
                    if (note != null) report.Notes.Add(note);
                    if (built) report.Built++;
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
                AssetDatabase.SaveAssets();
            }
        }

        // One tile's scene: form map, cliffs and talus where the ground changed, the paint there, the road maps, and the Road and Road Stones children. Saves the scene.
        // Returns null when done, or a sentence saying why the tile was skipped.
        private static string Finish(Vector2Int tile, List<Road> roads, List<RoadBridge> bridges, Material stoneMaterial, Material masonryMaterial, Material deckMaterial, Texture2D cobbles, bool reshaped, bool[] mask, RoadPaint.Maps maps, (int Dirt, int Gravel) materials,
            Func<int, int, float[,]> after, float baseY, float range, ComputeShader painter, TerrainPaintTables tables, in CliffMeshSettings cliffs,
            List<WaterBody> bodies, out bool built)
        {
            built = false;
            int x = tile.x, z = tile.y;
            var scenePath = TerrainChunkExport.ScenePath(x, z);
            if (!File.Exists(scenePath)) return $"World_{x}_{z}: no exported scene, skipped.";
            var open = SceneManager.GetSceneByPath(scenePath);
            var wasOpen = open.IsValid() && open.isLoaded;
            var scene = wasOpen ? open : EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive);
            try
            {
                GameObject terrainObject = null;
                foreach (var root in scene.GetRootGameObjects())
                    if (root.name == TerrainChunkExport.TERRAIN_OBJECT_NAME && root.GetComponent<Terrain>() != null) { terrainObject = root; break; }
                if (terrainObject == null) return $"World_{x}_{z}: no Terrain object, skipped.";
                var terrain = terrainObject.GetComponent<Terrain>();

                if (reshaped)
                {
                    // The field the export details the tile from, plus what roads and water did, so that this tile's cliffs meet
                    // those of neighbours built by the export or by Apply. A tile with no Source map falls back to its heights.
                    var field = TerrainTileReapply.PassField(x, z);
                    if (field == null)
                    {
                        const int E = TerrainTileDetail.MARGIN, SIDE = R + 2 * E;
                        var own = after(x, z);
                        field = new float[SIDE * SIDE];
                        for (var a = 0; a < SIDE; a++)
                            for (var b = 0; b < SIDE; b++)
                            {
                                int v = a - E, u = b - E;
                                int dz = v < 0 ? -1 : v >= R ? 1 : 0, dx = u < 0 ? -1 : u >= R ? 1 : 0;
                                var source = dx == 0 && dz == 0 ? own : after(x + dx, z + dz);
                                var height = source != null ? source[v - dz * CHUNK, u - dx * CHUNK] : own[Math.Clamp(v, 0, R - 1), Math.Clamp(u, 0, R - 1)];
                                field[a * SIDE + b] = baseY + height * range;
                            }
                    }
                    TerrainTileReapply.Refresh(terrain, x, z, field, mask, cliffs, tables, bodies);
                }

                var painted = terrainObject.TryGetComponent<TerrainTilePaint>(out var paint);
                // Like the talus, the stones are drawn grey on a tile that has no paint.
                var material = painted ? stoneMaterial : GraphicsSettings.currentRenderPipeline.defaultMaterial;
                var stones = BuildStones(terrainObject, x, z, roads, bridges, material, after, range, out var stoneMap);
                var cutting = BuildCutting(terrainObject, x, z, roads, bridges, material, after, range);
                var spans = BuildBridges(terrainObject, x, z, roads, bridges, painted ? masonryMaterial : material, painted ? deckMaterial : material, after, range);
                built = stones.Length > 0 || cutting.Length > 0 || spans.Length > 0;

                if (painted)
                {
                    // New banks and ditches get the ground their slope calls for; the road itself is drawn over that from its maps.
                    if (painter != null && reshaped) TerrainTileAutoPainter.PaintTileWithin(terrain, painter, mask);
                    var (roadMap, wearMap) = RoadPaint.Write(terrain.terrainData, maps);
                    paint.EditorAssignRoad(roadMap, wearMap, materials.Dirt, materials.Gravel);
                    paint.EditorAssignRoadStones(RoadPaint.WriteStones(terrain.terrainData, stoneMap), cobbles, stones.Concat(cutting).Concat(spans).ToArray());
                    EditorUtility.SetDirty(paint);
                    AssetDatabase.SaveAssetIfDirty(terrain.terrainData);
                    paint.Rebind();
                }
                EditorSceneManager.MarkSceneDirty(scene);
                EditorSceneManager.SaveScene(scene);
                return null;
            }
            finally
            {
                if (!wasOpen) EditorSceneManager.CloseScene(scene, true);
            }
        }

        // The slabs and kerbs of the tile's paved roads: a Road Stones child with one child per draw section, whole stones near by and
        // plain ones further off. Removed when the tile has none. Returns the section renderers, and in `map` where the stones are.
        private static Renderer[] BuildStones(GameObject terrainObject, int x, int z, List<Road> roads, List<RoadBridge> bridges, Material material, Func<int, int, float[,]> after, float range, out byte[] map)
        {
            var originY = terrainObject.transform.position.y;
            var result = RoadStones.Build(roads, x, z, originY, (wx, wz) => originY + range * Sample(after, wx, wz), bridges);
            map = result?.Map;
            var assetPath = StonesPath(x, z);
            var child = terrainObject.transform.Find(STONES_OBJECT_NAME);
            if (child != null) UnityEngine.Object.DestroyImmediate(child.gameObject);
            if (File.Exists(assetPath)) AssetDatabase.DeleteAsset(assetPath);
            if (result == null || result.Count == 0) return Array.Empty<Renderer>();

            if (!AssetDatabase.IsValidFolder(FOLDER)) AssetDatabase.CreateFolder(TerrainChunkExport.SCENE_FOLDER, FOLDER_NAME);
            child = new GameObject(STONES_OBJECT_NAME) { layer = terrainObject.layer }.transform;
            child.SetParent(terrainObject.transform, false);
            var renderers = new List<Renderer>();
            var stored = false;
            for (var i = 0; i < result.Whole.Length; i++)
            {
                if (result.Whole[i] == null) continue;
                int sx = i % RoadStones.SECTIONS, sz = i / RoadStones.SECTIONS;
                TerrainChunkExport.AddRockSection(child, $"Section {sx} {sz}", material, terrainObject.layer, renderers,
                    (Store(result.Whole[i], $"Stones {sx} {sz}"), RoadStones.LOD1_METRES), (Store(result.Plain[i], $"Stones {sx} {sz} Plain"), RoadStones.CULL_METRES));
            }
            foreach (var renderer in renderers) renderer.lightProbeUsage = LightProbeUsage.Off;
            AssetDatabase.SaveAssets();
            return renderers.ToArray();

            Mesh Store(RoadStones.Part part, string name)
            {
                var mesh = Stored(part, name, assetPath, !stored);
                stored = true;
                return mesh;
            }
        }

        // The rock of the tile's road cuts: a Road Cutting child with one child per draw section, which also collides. Removed when the
        // tile has none. Returns the section renderers.
        private static Renderer[] BuildCutting(GameObject terrainObject, int x, int z, List<Road> roads, List<RoadBridge> bridges, Material material, Func<int, int, float[,]> after, float range)
        {
            var originY = terrainObject.transform.position.y;
            var parts = RoadCutting.Build(roads, x, z, originY, (wx, wz) => originY + range * Sample(after, wx, wz), bridges);
            var assetPath = CuttingPath(x, z);
            var child = terrainObject.transform.Find(CUTTING_OBJECT_NAME);
            if (child != null) UnityEngine.Object.DestroyImmediate(child.gameObject);
            if (File.Exists(assetPath)) AssetDatabase.DeleteAsset(assetPath);
            if (parts == null) return Array.Empty<Renderer>();

            if (!AssetDatabase.IsValidFolder(FOLDER)) AssetDatabase.CreateFolder(TerrainChunkExport.SCENE_FOLDER, FOLDER_NAME);
            child = new GameObject(CUTTING_OBJECT_NAME) { layer = terrainObject.layer }.transform;
            child.SetParent(terrainObject.transform, false);
            var renderers = new List<Renderer>();
            for (var i = 0; i < parts.Length; i++)
            {
                if (parts[i] == null) continue;
                var name = $"Section {i % RoadCutting.SECTIONS} {i / RoadCutting.SECTIONS}";
                var mesh = Stored(parts[i], name, assetPath, renderers.Count == 0);
                TerrainChunkExport.AddRockSection(child, name, material, terrainObject.layer, renderers, (mesh, RoadCutting.CULL_METRES));
                renderers[renderers.Count - 1].gameObject.AddComponent<MeshCollider>().sharedMesh = mesh;
            }
            foreach (var renderer in renderers) renderer.lightProbeUsage = LightProbeUsage.Off;
            AssetDatabase.SaveAssets();
            return renderers.ToArray();
        }

        // A part's mesh, saved as an asset of its own when it is the first of its file, else added to that.
        private static Mesh Stored(RoadStones.Part part, string name, string assetPath, bool first)
        {
            var mesh = new Mesh { name = name, indexFormat = part.Vertices.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            mesh.SetVertices(part.Vertices);
            mesh.SetNormals(part.Normals);
            mesh.SetUVs(0, part.Centres);
            mesh.SetUVs(1, part.States);
            mesh.SetTriangles(part.Triangles, 0);
            mesh.RecalculateBounds();
            if (first) AssetDatabase.CreateAsset(mesh, assetPath);
            else AssetDatabase.AddObjectToAsset(mesh, assetPath);
            return mesh;
        }

        // The tile's bridges: a Road child with one child per bridge, which also collides. Removed when the tile has none. Returns
        // the bridges' renderers.
        private static Renderer[] BuildBridges(GameObject terrainObject, int x, int z, List<Road> roads, List<RoadBridge> bridges, Material material, Material deckMaterial, Func<int, int, float[,]> after, float range)
        {
            var originY = terrainObject.transform.position.y;
            var built = RoadBridges.Build(roads, bridges, x, z, originY, (wx, wz) => originY + range * Sample(after, wx, wz));
            var assetPath = AssetPath(x, z);
            var child = terrainObject.transform.Find(OBJECT_NAME);
            if (child != null) UnityEngine.Object.DestroyImmediate(child.gameObject);
            if (File.Exists(assetPath)) AssetDatabase.DeleteAsset(assetPath);
            if (built.Count == 0) return Array.Empty<Renderer>();

            if (!AssetDatabase.IsValidFolder(FOLDER)) AssetDatabase.CreateFolder(TerrainChunkExport.SCENE_FOLDER, FOLDER_NAME);
            child = new GameObject(OBJECT_NAME) { layer = terrainObject.layer }.transform;
            child.SetParent(terrainObject.transform, false);
            var renderers = new List<Renderer>();
            foreach (var bridge in built)
            {
                var mesh = new Mesh { name = bridge.Name };
                mesh.SetVertices(bridge.Vertices);
                mesh.SetNormals(bridge.Normals);
                mesh.SetTangents(bridge.Tangents);
                mesh.SetUVs(0, bridge.Places);
                mesh.SetUVs(1, bridge.Stones);
                mesh.SetUVs(2, bridge.Soils);
                mesh.SetUVs(3, bridge.Middles);
                mesh.subMeshCount = 2;
                mesh.SetTriangles(bridge.Triangles, 0);
                mesh.SetTriangles(bridge.RoadTriangles, 1);
                mesh.RecalculateBounds();
                if (renderers.Count == 0) AssetDatabase.CreateAsset(mesh, assetPath);
                else AssetDatabase.AddObjectToAsset(mesh, assetPath);
                TerrainChunkExport.AddRockSection(child, bridge.Name, material, terrainObject.layer, renderers, (mesh, RoadBridges.CULL_METRES));
                var drawn = renderers[renderers.Count - 1];
                drawn.sharedMaterials = new[] { material, deckMaterial };
                drawn.gameObject.AddComponent<MeshCollider>().sharedMesh = mesh;
            }
            foreach (var renderer in renderers) renderer.lightProbeUsage = LightProbeUsage.Off;
            AssetDatabase.SaveAssets();
            return renderers.ToArray();
        }

        // The ground height 0..1 of the exported tiles at a world X, Z, bilinear across tile edges. A missing neighbour repeats this one's nearest sample.
        internal static float Sample(Func<int, int, float[,]> after, float wx, float wz)
        {
            int tx = Mathf.FloorToInt((wx + CHUNK / 2) / CHUNK), tz = Mathf.FloorToInt((wz + CHUNK / 2) / CHUNK);
            var heights = after(tx, tz);
            if (heights == null) return 0f;
            float u = Mathf.Clamp(wx - (tx * CHUNK - CHUNK / 2), 0f, CHUNK), v = Mathf.Clamp(wz - (tz * CHUNK - CHUNK / 2), 0f, CHUNK);
            int j = Mathf.Min(Mathf.FloorToInt(u), R - 2), k = Mathf.Min(Mathf.FloorToInt(v), R - 2);
            float fu = u - j, fv = v - k;
            return Mathf.Lerp(Mathf.Lerp(heights[k, j], heights[k, j + 1], fu), Mathf.Lerp(heights[k + 1, j], heights[k + 1, j + 1], fu), fv);
        }

        // Marks the tile's samples within the form map's reach of ground roads have shaped, in this tile or the eight around it. False when there are none.
        private static bool NearShaped(Dictionary<Vector2Int, bool[]> changes, Vector2Int tile, out bool[] mask)
        {
            const int REACH = TerrainTileForm.REACH, SIDE = R + 2 * REACH;
            mask = new bool[R * R];
            var shaped = new bool[SIDE * SIDE];
            var any = false;
            for (var dz = -1; dz <= 1; dz++)
                for (var dx = -1; dx <= 1; dx++)
                {
                    if (!changes.TryGetValue(new Vector2Int(tile.x + dx, tile.y + dz), out var own)) continue;
                    for (var k = 0; k < R; k++)
                    {
                        var a = k + dz * CHUNK + REACH;
                        if (a < 0 || a >= SIDE) continue;
                        for (var j = 0; j < R; j++)
                        {
                            var b = j + dx * CHUNK + REACH;
                            if (b < 0 || b >= SIDE || !own[k * R + j]) continue;
                            shaped[a * SIDE + b] = true;
                            any = true;
                        }
                    }
                }
            if (!any) return false;

            // Grow by REACH along X, then along Z: each sample asks how long ago a marked one was passed, in both directions.
            var rows = new bool[SIDE * SIDE];
            for (var a = 0; a < SIDE; a++) Grow(shaped, rows, a * SIDE, 1, SIDE, REACH);
            var grown = new bool[SIDE * SIDE];
            for (var b = 0; b < SIDE; b++) Grow(rows, grown, b, SIDE, SIDE, REACH);
            for (var k = 0; k < R; k++)
                for (var j = 0; j < R; j++) mask[k * R + j] = grown[(k + REACH) * SIDE + j + REACH];
            return true;
        }

        private static void Grow(bool[] from, bool[] to, int start, int step, int count, int reach)
        {
            var since = reach + 1;
            for (var i = 0; i < count; i++)
            {
                since = from[start + i * step] ? 0 : since + 1;
                to[start + i * step] |= since <= reach;
            }
            since = reach + 1;
            for (var i = count - 1; i >= 0; i--)
            {
                since = from[start + i * step] ? 0 : since + 1;
                to[start + i * step] |= since <= reach;
            }
        }

        // The water bodies near a tile, so that rebuilt cliffs keep clear of its rivers. Terrain edits rebuild cliffs too
        // (TerrainTileReapply), so they ask for the same list.
        internal static List<WaterBody> BodiesNear(WaterDocument water, Vector2Int tile)
        {
            if (water == null) return null;
            const float MARGIN = 64f;
            var area = Rect.MinMaxRect((tile.x - 0.5f) * CHUNK - MARGIN, (tile.y - 0.5f) * CHUNK - MARGIN, (tile.x + 0.5f) * CHUNK + MARGIN, (tile.y + 0.5f) * CHUNK + MARGIN);
            return water.Bodies.FindAll(body => (body.Kind != WaterKind.River || body.Course.Count > 0) && body.Bounds().Overlaps(area));
        }

        // The tiles a road changes: those within its reach of its course.
        private static HashSet<Vector2Int> TilesOf(Road road)
        {
            var box = Inflate(road.Bounds(), RoadGrade.Reach(road));
            int x0 = Mathf.FloorToInt((box.xMin + CHUNK / 2) / CHUNK), x1 = Mathf.FloorToInt((box.xMax + CHUNK / 2) / CHUNK);
            int z0 = Mathf.FloorToInt((box.yMin + CHUNK / 2) / CHUNK), z1 = Mathf.FloorToInt((box.yMax + CHUNK / 2) / CHUNK);
            var tiles = new HashSet<Vector2Int>();
            for (var z = z0; z <= z1; z++)
                for (var x = x0; x <= x1; x++) tiles.Add(new Vector2Int(x, z));
            return tiles;
        }

        private static Rect Inflate(Rect box, float metres) => Rect.MinMaxRect(box.xMin - metres, box.yMin - metres, box.xMax + metres, box.yMax + metres);

        // The rivers of the applied water: what roads cross, on bridges or through fords.
        private static List<WaterBody> Rivers(WaterDocument water)
            => water == null ? new List<WaterBody>() : water.Bodies.FindAll(body => body.Kind == WaterKind.River && body.Course.Count > 1);

        private static string Name(Road road) => string.IsNullOrEmpty(road.Name) ? $"Road {road.ID}" : road.Name;

        private static Road Read(AppliedRoad applied)
        {
            var road = JsonUtility.FromJson<Road>(applied.Json);
            road.Unpack();
            return road;
        }

        // The material at a path, made the first time it is asked for.
        private static Material LoadMaterial(string path, string shaderName)
        {
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material != null) return material;
            var shader = Shader.Find(shaderName);
            if (shader == null) throw new InvalidOperationException($"The shader {shaderName} is missing: add the road shaders first.");
            material = new Material(shader) { name = Path.GetFileNameWithoutExtension(path) };
            AssetDatabase.CreateAsset(material, path);
            return material;
        }

        private static Record ReadRecord()
        {
            if (!File.Exists(APPLIED_PATH)) return new Record();
            try { return JsonUtility.FromJson<Record>(File.ReadAllText(APPLIED_PATH)) ?? new Record(); }
            catch (ArgumentException exception) { throw new InvalidDataException($"{APPLIED_PATH} can't be read: {exception.Message}", exception); }
        }

        private static void WriteRecord(Record record)
        {
            File.WriteAllText(APPLIED_PATH, JsonUtility.ToJson(record));
        }
    }
}
