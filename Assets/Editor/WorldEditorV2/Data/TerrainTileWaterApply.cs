using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Game.Client.Rendering;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// Applies the saved water bodies to the exported tiles: shapes the ground along every shore (TerrainTileShore), rebuilds
    /// the form map, cliffs and talus there, builds each tile's water (TerrainTileWater) and river boulders (TerrainTileBoulders)
    /// as Water and Boulders children of its Terrain object, and repaints the shores. Water is the last layer on a tile, over the World Editor's export and the terrain edits made in
    /// Unity: only the Local Terrain Editor puts it on or takes it off. The export and Terrain Edits change the ground beneath, and run
    /// it again with the bodies last applied only while water is on. What the tiles hold is recorded (WaterStore.APPLIED_FOLDER), so
    /// only the tiles that a change reaches are built again.
    /// </summary>
    internal static class TerrainTileWaterApply
    {
        internal const string OBJECT_NAME = "Water";
        internal const string FOLDER_NAME = "Water";
        internal const string FOLDER = TerrainChunkExport.SCENE_FOLDER + "/" + FOLDER_NAME;
        internal const string BASE_MATERIAL_PATH = "Assets/Materials/mat_terrain_water.mat";

        private const int R = TerrainChunkExport.HEIGHTMAP_RESOLUTION;
        private const int CHUNK = TerrainChunkExport.CHUNK_METRES;
        private const int CACHED_TILES = 256;   // tiles of heights kept in memory at once
        private const int PART_TILES = 64;      // tiles, about, that are finished and recorded before the next are begun
        // Raise this with every change to the code that gives other tiles for the same water: the next Apply then builds them all.
        internal const int BUILD = 9;
        private const float SHORE = TerrainTileForm.REACH;                  // metres past a body's erosion range that it may change
        private const float FAR = WaterShore.REACH + MarshBed.REACH;        // metres within which it has a say in what another one's shore is like

        internal sealed class Report
        {
            internal int Shaped, Built;                       // tiles whose ground water shapes; tiles that hold water
            internal readonly List<string> Notes = new();     // one sentence per tile or body left out
            internal bool PaintSkipped;
            internal int Tiles;                               // tiles that were looked at
            internal bool Stopped;                            // by the user, before all were done
            internal WaterDocument Applied;                   // what the tiles hold now
        }

        // Changed bodies whose tiles must be built together, and those tiles.
        private sealed class Part
        {
            internal readonly HashSet<int> IDs = new();
            internal readonly HashSet<Vector2Int> Tiles = new();
        }

        private static readonly Regex AssetName = new(@"^WaterTile_(-?\d+)_(-?\d+)\.asset$", RegexOptions.Compiled);

        internal static string AssetPath(int x, int z) => $"{FOLDER}/WaterTile_{x}_{z}.asset";

        /// <summary>The bodies the exported tiles hold now, or null when no water is on them.</summary>
        internal static WaterDocument Applied()
        {
            WaterDocument document;
            if (WaterStore.Exists(WaterStore.APPLIED_FOLDER)) document = WaterStore.Open(WaterStore.APPLIED_FOLDER);
            // Tiles from before that was recorded hold the saved bodies.
            else if (Directory.Exists(FOLDER) && Directory.GetFiles(FOLDER, "WaterTile_*.asset").Length > 0)
            {
                document = WaterStore.Open();
                document.Build = 0;   // so the next Apply builds them all
            }
            else return null;
            return document.Bodies.Count > 0 || document.Unfinished.Count > 0 ? document : null;
        }

        /// <summary>
        /// Brings the exported tiles up to date with the document. Rivers and marshes that changed, or whose ground did, are worked out
        /// first; then only the tiles that a changed body reaches, or reached before, are built. With <paramref name="everything"/>
        /// all of them are. Works in parts, and records each as applied, so it can be stopped between two and go on another time.
        /// Scenes that are not open are opened and closed again, and every changed scene is saved; the caller has already asked
        /// about unsaved scenes. Throws <see cref="InvalidOperationException"/> when the base material or the export manifest is missing.
        /// </summary>
        internal static Report Apply(WaterDocument document, bool everything = false)
        {
            var report = new Report();
            var ground = WaterGround.Open(true) ?? throw new InvalidOperationException($"{TerrainChunkExport.MANIFEST_PATH} is missing: export the terrain first.");
            var applied = Applied() ?? new WaterDocument();
            everything |= applied.Build != BUILD;
            // A terrain edit or an export marks what is applied there, because the saved bodies were not open then.
            var changed = document.Bodies.FindAll(body => everything || body.Stale || applied.Find(body.ID) is not { Stale: false });
            try
            {
                if (changed.Count > 0)
                {
                    EditorUtility.DisplayProgressBar("Applying water", "Finding the rivers' courses", 0f);
                    var site = RiverWorld.Open(document, ground, out var unknown);
                    if (unknown != null && document.Bodies.Exists(body => body.Kind != WaterKind.Lake)) report.Notes.Add(unknown);
                    var settled = RiverCourse.Settle(document, changed, ground.Height, ground.Sea, ground.Drainage, site,
                        (done, all) => EditorUtility.DisplayProgressBar("Applying water", $"Finding the rivers' courses: {done:N0} of {all:N0}", (float)done / all));
                    foreach (var body in document.Bodies)
                        if (settled.Contains(body))
                            foreach (var note in body.Notes) report.Notes.Add($"{RiverCourse.Name(body)}: {note}");
                }
            }
            finally { EditorUtility.ClearProgressBar(); }
            if (document.Bodies.Count > 0)
            {
                // Each body takes the World Editor's wind at its centre.
                var winds = WaterWind.Open(out var problem);
                foreach (var body in document.Bodies)
                    body.Wind = winds != null ? WaterWind.Direction(winds, body.Centre().y) : Vector2.zero;
                if (winds == null) report.Notes.Add(problem + " The waves run in a default direction.");
            }
            Bring(document, applied, everything, report);
            return report;
        }

        /// <summary>
        /// Takes all water off the exported tiles: the ground goes back to exactly what it was before water, terrain edits
        /// included, and the Water objects are removed. The saved bodies are kept.
        /// </summary>
        internal static Report Remove()
        {
            var report = new Report();
            Bring(new WaterDocument(), Applied() ?? new WaterDocument(), true, report);
            return report;
        }

        /// <summary>
        /// Builds applied water again on the tiles in <paramref name="around"/>, whose ground has changed, and the eight around each.
        /// Rivers keep the courses and bodies the wind they have, so these tiles still match the ones around them. With
        /// <paramref name="newLand"/> the next Apply finds out whether the new ground gives other courses; without it only roads
        /// were laid or taken off, which rivers take no notice of.
        /// </summary>
        internal static Report Run(WaterDocument applied, IEnumerable<Vector2Int> around, bool newLand = true)
        {
            var report = new Report { Applied = applied };
            var wanted = new HashSet<Vector2Int>();
            foreach (var tile in around)
                for (var dz = -1; dz <= 1; dz++)
                    for (var dx = -1; dx <= 1; dx++) wanted.Add(new Vector2Int(tile.x + dx, tile.y + dz));
            if (newLand)
                foreach (var body in applied.Bodies)
                    if (body.Kind != WaterKind.Lake && Reach(body, FAR).Overlaps(wanted)) body.Stale = true;
            WaterStore.Save(applied, WaterStore.APPLIED_FOLDER);
            wanted.IntersectWith(Shores(applied, wanted));
            Build(applied, wanted, report, (text, done) => EditorUtility.DisplayProgressBar("Applying water", text, done));
            return report;
        }

        // Turns what the tiles hold, which is `applied`, into `document`, part by part.
        private static void Bring(WaterDocument document, WaterDocument applied, bool everything, Report report)
        {
            report.Applied = applied;
            if (everything)
                foreach (var body in applied.Bodies) body.Stale = true;   // until its turn comes, also when that is in another run
            var parts = new List<Part>();
            void Add(int id, WaterBody was, WaterBody now)
            {
                var part = new Part();
                part.IDs.Add(id);
                if (was != null) part.Tiles.UnionWith(Reach(was, FAR));
                if (now != null) part.Tiles.UnionWith(Reach(now, FAR));
                parts.Add(part);
            }
            foreach (var body in document.Bodies)
            {
                var was = applied.Find(body.ID);
                if (was == null || was.Wind != body.Wind || !was.SameOnTiles(body)) Add(body.ID, was, body);
                else applied.Put(body.Copy());
            }
            foreach (var body in applied.Bodies)
                if (document.Find(body.ID) == null) Add(body.ID, body, null);

            var reached = new HashSet<Vector2Int>();
            foreach (var part in parts) reached.UnionWith(part.Tiles);
            if (everything)
                foreach (var body in applied.Bodies) reached.UnionWith(Reach(body, FAR));
            var shores = Shores(document, reached);
            shores.UnionWith(Shores(applied, reached));
            // Tiles that must be built whatever changed: those an earlier run left, and with everything also all others on a shore and
            // those with water that no body accounts for. They are recorded, so a run that was stopped goes on where it was.
            var open = new HashSet<Vector2Int>(applied.Unfinished);
            if (everything)
            {
                open.UnionWith(shores);
                open.UnionWith(Built());
            }
            shores.UnionWith(open);
            foreach (var tile in open)
            {
                var part = new Part();
                part.Tiles.Add(tile);
                parts.Add(part);
            }

            applied.Build = BUILD;
            applied.NextID = Math.Max(applied.NextID, document.NextID);
            applied.Stage = document.Stage;
            applied.Climates = document.Climates.ConvertAll(climate => climate.Copy());
            var batches = Batches(parts, shores);
            for (var i = 0; i < batches.Count; i++)
            {
                var batch = batches[i];
                // Recorded before the first tile changes, so a run that stops halfway can still be finished or removed.
                foreach (var id in batch.IDs)
                    if (document.Find(id) is { } body) applied.Put(body.Copy());
                    else applied.Take(id);
                open.UnionWith(batch.Tiles);
                applied.Unfinished = new List<Vector2Int>(open);
                WaterStore.Save(applied, WaterStore.APPLIED_FOLDER);

                var part = batches.Count > 1 ? $"Part {i + 1:N0} of {batches.Count:N0}. " : "";
                Build(document, batch.Tiles, report, (text, done) =>
                {
                    if (batches.Count == 1) EditorUtility.DisplayProgressBar("Applying water", text, done);
                    else if (EditorUtility.DisplayCancelableProgressBar(report.Stopped ? "Stopping after this part" : "Applying water", part + text, (i + done) / batches.Count))
                        report.Stopped = true;
                });
                open.ExceptWith(batch.Tiles);
                applied.Unfinished = new List<Vector2Int>(open);
                report.Stopped &= i + 1 < batches.Count;
                WaterStore.Save(applied, WaterStore.APPLIED_FOLDER);
                if (report.Stopped) return;
                if (batches.Count > 1) EditorUtility.UnloadUnusedAssetsImmediate();
            }
            if (batches.Count == 0) WaterStore.Save(applied, WaterStore.APPLIED_FOLDER);
        }

        // Joins parts that share a tile, leaves only tiles on a shore in them, and puts small ones that lie close together into one.
        private static List<Part> Batches(List<Part> parts, HashSet<Vector2Int> shores)
        {
            var owners = new Dictionary<Vector2Int, int>();
            var roots = Enumerable.Range(0, parts.Count).ToArray();
            int Root(int part)
            {
                while (roots[part] != part) part = roots[part] = roots[roots[part]];
                return part;
            }
            for (var i = 0; i < parts.Count; i++)
                foreach (var tile in parts[i].Tiles)
                    if (owners.TryGetValue(tile, out var other)) roots[Root(i)] = Root(other);
                    else owners[tile] = i;
            var joined = new Dictionary<int, Part>();
            for (var i = 0; i < parts.Count; i++)
            {
                var root = Root(i);
                if (!joined.TryGetValue(root, out var whole)) joined[root] = whole = new Part();
                whole.IDs.UnionWith(parts[i].IDs);
                foreach (var tile in parts[i].Tiles)
                    if (shores.Contains(tile)) whole.Tiles.Add(tile);
            }
            static int Row(Part part) => part.Tiles.Count > 0 ? RegionFiles.Of((Vector2)part.Tiles.First() * CHUNK).y : int.MinValue;
            static int Column(Part part) => part.Tiles.Count > 0 ? part.Tiles.First().x : 0;
            var batches = new List<Part>();
            foreach (var part in joined.Values.OrderBy(Row).ThenBy(Column))
            {
                if (batches.Count == 0 || batches[^1].Tiles.Count + part.Tiles.Count > PART_TILES) batches.Add(new Part());
                batches[^1].IDs.UnionWith(part.IDs);
                batches[^1].Tiles.UnionWith(part.Tiles);
            }
            return batches;
        }

        private static HashSet<Vector2Int> Reach(WaterBody body, float metres)
        {
            var tiles = new HashSet<Vector2Int>();
            if (body.Kind != WaterKind.River || body.Course.Count > 0) body.AddChunks(tiles, metres);
            return tiles;
        }

        // Those of these tiles whose ground the document's bodies may change: within a body's erosion range, and the form map's reach past it.
        private static HashSet<Vector2Int> Shores(WaterDocument document, HashSet<Vector2Int> tiles)
        {
            var shores = new HashSet<Vector2Int>();
            foreach (var body in Around(document, tiles))
                foreach (var tile in Reach(body, body.ErosionRange + SHORE))
                    if (tiles.Contains(tile)) shores.Add(tile);
            return shores;
        }

        // The bodies whose bounds come near any of these tiles' bounds.
        private static List<WaterBody> Around(WaterDocument document, HashSet<Vector2Int> tiles)
        {
            if (tiles.Count == 0) return new List<WaterBody>();
            int x0 = tiles.Min(tile => tile.x), x1 = tiles.Max(tile => tile.x), z0 = tiles.Min(tile => tile.y), z1 = tiles.Max(tile => tile.y);
            const float MARGIN = FAR + RiverBed.REACH;
            var area = Rect.MinMaxRect((x0 - 0.5f) * CHUNK - MARGIN, (z0 - 0.5f) * CHUNK - MARGIN, (x1 + 0.5f) * CHUNK + MARGIN, (z1 + 0.5f) * CHUNK + MARGIN);
            return document.Bodies.FindAll(body => (body.Kind != WaterKind.River || body.Course.Count > 0) && body.Bounds().Overlaps(area));
        }

        // Tiles that have water now, and the ones around them.
        private static HashSet<Vector2Int> Built()
        {
            var tiles = new HashSet<Vector2Int>();
            if (!Directory.Exists(FOLDER)) return tiles;
            foreach (var file in Directory.GetFiles(FOLDER, "WaterTile_*.asset"))
            {
                var match = AssetName.Match(Path.GetFileName(file));
                if (!match.Success) continue;
                int x = int.Parse(match.Groups[1].Value), z = int.Parse(match.Groups[2].Value);
                for (var dz = -1; dz <= 1; dz++)
                    for (var dx = -1; dx <= 1; dx++) tiles.Add(new Vector2Int(x + dx, z + dz));
            }
            return tiles;
        }

        // Shapes the ground of these tiles and puts the document's water on them, or takes it off where there is none. Building a tile
        // again without changes gives the same tile. `progress` is told what is being done and how far that is, 0..1.
        private static void Build(WaterDocument document, HashSet<Vector2Int> chosen, Report report, Action<string, float> progress)
        {
            if (chosen.Count == 0) return;
            var tiles = new List<Vector2Int>(chosen);
            tiles.Sort((a, b) => a.y != b.y ? a.y.CompareTo(b.y) : a.x.CompareTo(b.x));
            report.Tiles += tiles.Count;

            var baseMaterial = AssetDatabase.LoadAssetAtPath<Material>(BASE_MATERIAL_PATH);
            if (baseMaterial == null && document.Bodies.Count > 0) throw new InvalidOperationException($"{BASE_MATERIAL_PATH} is missing.");
            if (!TerrainChunkExport.TryReadHeightRange(out var baseY, out var range))
                throw new InvalidOperationException($"{TerrainChunkExport.MANIFEST_PATH} is missing: export the terrain first.");

            // For each tile, the bodies that have a say in it, with those they are joined to, in the order of their IDs.
            var bodies = new Dictionary<Vector2Int, SortedSet<WaterBody>>();
            var wet = new HashSet<Vector2Int>();   // tiles a body lies over
            foreach (var tile in tiles) bodies[tile] = new SortedSet<WaterBody>(WaterDocument.BY_ID);
            foreach (var body in Around(document, chosen))
            {
                var reach = Reach(body, FAR);
                if (!reach.Overlaps(chosen)) continue;
                if (!Whole(body))
                {
                    if (body.Kind != WaterKind.River) report.Notes.Add($"{RiverCourse.Name(body)}: not built because its outline crosses itself.");
                    continue;
                }
                foreach (var tile in reach)
                {
                    if (!bodies.TryGetValue(tile, out var near)) continue;
                    near.Add(body);
                    if (document.Find(body.FromID) is { } from && Whole(from)) near.Add(from);
                    // All the way down to the lake or the sea: rivers are drawn in an order that follows from that, and it must be
                    // the same on every tile.
                    for (var into = document.Find(body.IntoID); into != null && Whole(into) && near.Add(into);) into = document.Find(into.IntoID);
                }
                body.AddChunks(wet, 0f);
            }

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

            try
            {
                // Ground first, for every tile. Each is worked from heights before water, so the order does not matter.
                var changes = new Dictionary<Vector2Int, TerrainTileShore.Change>();
                var before = Cached(TerrainTileShore.Before);
                for (var i = 0; i < tiles.Count; i++)
                {
                    var tile = tiles[i];
                    progress($"Shaping World_{tile.x}_{tile.y}", 0.5f * i / tiles.Count);
                    var data = Data(tile.x, tile.y);
                    if (data == null)
                    {
                        if (wet.Contains(tile)) report.Notes.Add($"World_{tile.x}_{tile.y}: not exported at the current height range, skipped.");
                        continue;
                    }
                    var change = TerrainTileShore.Shape(data, tile.x, tile.y, baseY, bodies[tile].ToList(), before);
                    if (!change.Any) continue;
                    changes[tile] = change;
                    report.Shaped++;
                }
                AssetDatabase.SaveAssets();

                // Then everything that follows from the ground, now that every neighbour holds its final heights.
                var after = Cached(data => data.GetHeights(0, 0, R, R));
                var painter = TerrainTileAutoPainter.DefaultShader();
                report.PaintSkipped = painter == null;
                var tables = AssetDatabase.LoadAssetAtPath<TerrainPaintTables>(TerrainChunkExport.TABLES_PATH);
                var cliffs = CliffMeshSettings.Load();
                for (var i = 0; i < tiles.Count; i++)
                {
                    var tile = tiles[i];
                    progress($"Building World_{tile.x}_{tile.y}", 0.5f + 0.5f * i / tiles.Count);
                    if (Data(tile.x, tile.y) == null) continue;
                    var reshaped = NearShaped(changes, tile, out var mask);
                    if (!reshaped && !changes.ContainsKey(tile) && !wet.Contains(tile) && !File.Exists(AssetPath(tile.x, tile.y))
                        && !File.Exists(TerrainTileBoulderObjects.AssetPath(tile.x, tile.y))) continue;
                    var note = Finish(tile, bodies[tile].ToList(), baseMaterial, reshaped, mask, changes.TryGetValue(tile, out var own) ? own.Painted : null,
                        after, baseY, range, painter, tables, cliffs, out var built);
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

        // Whether a body can be built: a lake or marsh whose outline crosses itself can't.
        private static bool Whole(WaterBody body) => body.Kind == WaterKind.River ? body.Course.Count > 1 : WaterGeometry.IsSimple(body.Outline);

        // Marks the tile's samples within the form map's reach of ground water has shaped, in this tile or the eight around it.
        // False when there are none.
        private static bool NearShaped(Dictionary<Vector2Int, TerrainTileShore.Change> changes, Vector2Int tile, out bool[] mask)
        {
            const int REACH = TerrainTileForm.REACH, SIDE = R + 2 * REACH;
            mask = new bool[R * R];
            var shaped = new bool[SIDE * SIDE];
            var any = false;
            for (var dz = -1; dz <= 1; dz++)
                for (var dx = -1; dx <= 1; dx++)
                {
                    if (!changes.TryGetValue(new Vector2Int(tile.x + dx, tile.y + dz), out var change)) continue;
                    for (var k = 0; k < R; k++)
                    {
                        var a = k + dz * CHUNK + REACH;
                        if (a < 0 || a >= SIDE) continue;
                        for (var j = 0; j < R; j++)
                        {
                            var b = j + dx * CHUNK + REACH;
                            if (b < 0 || b >= SIDE || !change.Shaped[k * R + j]) continue;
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

        // One tile's scene: form map, cliffs and talus where the ground changed, the Water child, then the paint. Saves the scene.
        // Returns null when done, or a sentence saying why the tile was skipped.
        private static string Finish(Vector2Int tile, List<WaterBody> bodies, Material baseMaterial, bool reshaped, bool[] mask, bool[] shorePaint,
            Func<int, int, float[,]> after, float baseY, float range, ComputeShader painter, TerrainPaintTables tables, in CliffMeshSettings cliffs, out bool built)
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

                var rocks = TerrainTileBoulderObjects.Apply(terrain, x, z, bodies, (wx, wz) => baseY + range * TerrainTileRoadApply.Sample(after, wx, wz));
                built = BuildWater(terrainObject, terrain, x, z, bodies, rocks, baseMaterial);

                if (painter != null && terrainObject.TryGetComponent<TerrainTilePaint>(out _) && (reshaped || shorePaint != null))
                {
                    if (shorePaint != null)
                        for (var i = 0; i < mask.Length; i++) mask[i] |= shorePaint[i];
                    TerrainTileAutoPainter.PaintTileWithin(terrain, painter, mask);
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

        // The tile's water mesh, depth map and material, and the Water child that draws them. Removes all of it when no water
        // touches the tile. Returns whether the tile holds water.
        private static bool BuildWater(GameObject terrainObject, Terrain terrain, int x, int z, List<WaterBody> bodies, IReadOnlyList<TerrainTileWaterRocks.Rock> rocks, Material baseMaterial)
        {
            var originY = terrainObject.transform.position.y;
            var result = TerrainTileWater.Build(bodies, x, z, originY, (wx, wz) => terrain.SampleHeight(new Vector3(wx, 0f, wz)) + originY,
                TerrainTileShore.Pools(terrain.terrainData, originY));
            var assetPath = AssetPath(x, z);
            var child = terrainObject.transform.Find(OBJECT_NAME);

            if (result == null)
            {
                if (child != null) UnityEngine.Object.DestroyImmediate(child.gameObject);
                if (File.Exists(assetPath)) AssetDatabase.DeleteAsset(assetPath);
                return false;
            }

            if (!AssetDatabase.IsValidFolder(FOLDER)) AssetDatabase.CreateFolder(TerrainChunkExport.SCENE_FOLDER, FOLDER_NAME);
            AssetDatabase.DeleteAsset(assetPath);
            var mesh = new Mesh { name = OBJECT_NAME, indexFormat = result.Vertices.Length > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            mesh.SetVertices(result.Vertices);
            mesh.SetUVs(0, result.Uvs);
            mesh.SetUVs(1, result.Winds);
            mesh.SetUVs(2, result.Flows);
            mesh.SetUVs(3, result.Currents);
            mesh.SetNormals(result.Normals);
            mesh.SetTriangles(result.Triangles, 0);
            mesh.RecalculateBounds();
            var depth = new Texture2D(TerrainTileWater.DEPTH_SIDE, TerrainTileWater.DEPTH_SIDE, TextureFormat.R8, false, true)
            {
                name = "WaterDepth", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear
            };
            depth.SetPixelData(result.Depth, 0);
            depth.Apply(false, false);
            Texture2D rockMap = null;
            if (TerrainTileWaterRocks.Build(rocks) is { } map)
            {
                rockMap = new Texture2D(TerrainTileWaterRocks.SIDE, map.Length / (4 * TerrainTileWaterRocks.SIDE), TextureFormat.RGBAHalf, false, true)
                {
                    name = "WaterRocks", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Point
                };
                rockMap.SetPixelData(map, 0);
                rockMap.Apply(false, false);
            }
            // A variant holding only this tile's maps, so edits to the base material show on every lake at once.
            var material = new Material(baseMaterial) { name = OBJECT_NAME, parent = baseMaterial };
            material.RevertAllPropertyOverrides();
            material.SetTexture("_DepthMap", depth);
            if (rockMap != null) material.SetTexture("_RockMap", rockMap);
            AssetDatabase.CreateAsset(mesh, assetPath);
            AssetDatabase.AddObjectToAsset(depth, assetPath);
            if (rockMap != null) AssetDatabase.AddObjectToAsset(rockMap, assetPath);
            AssetDatabase.AddObjectToAsset(material, assetPath);
            AssetDatabase.SaveAssets();

            if (child == null)
            {
                child = new GameObject(OBJECT_NAME).transform;
                child.SetParent(terrainObject.transform, false);
            }
            child.gameObject.layer = terrainObject.layer;
            child.localPosition = Vector3.zero;
            child.localRotation = Quaternion.identity;
            child.localScale = Vector3.one;
            if (!child.TryGetComponent<MeshFilter>(out var filter)) filter = child.gameObject.AddComponent<MeshFilter>();
            filter.sharedMesh = mesh;
            if (!child.TryGetComponent<MeshRenderer>(out var renderer)) renderer = child.gameObject.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = true;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            return true;
        }
    }
}
