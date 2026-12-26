using System;
using System.Collections.Generic;
using System.IO;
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
    /// Unity: only the Water Editor puts it on or takes it off. The export and Terrain Edits change the ground beneath, and run
    /// it again with the bodies last applied only while water is on.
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

        internal sealed class Report
        {
            internal int Shaped, Built;                       // tiles whose ground water shapes; tiles that hold water
            internal readonly List<string> Notes = new();     // one sentence per tile or body left out
            internal bool PaintSkipped;
        }

        private static readonly Regex AssetName = new(@"^WaterTile_(-?\d+)_(-?\d+)\.asset$", RegexOptions.Compiled);

        internal static string AssetPath(int x, int z) => $"{FOLDER}/WaterTile_{x}_{z}.asset";

        /// <summary>The bodies the exported tiles hold now, or null when no water is on them.</summary>
        internal static WaterDocument Applied()
        {
            WaterDocument document;
            if (File.Exists(WaterStore.APPLIED_FILE)) document = WaterStore.Open(WaterStore.APPLIED_FILE);
            // Tiles from before that file existed hold the saved bodies.
            else if (Directory.Exists(FOLDER) && Directory.GetFiles(FOLDER, "WaterTile_*.asset").Length > 0) document = WaterStore.Open();
            else return null;
            return document.Bodies.Count > 0 ? document : null;
        }

        /// <summary>
        /// Takes all water off the exported tiles: the ground goes back to exactly what it was before water, terrain edits
        /// included, and the Water objects are removed. The saved bodies are kept.
        /// </summary>
        internal static Report Remove() => Run(new WaterDocument());

        /// <summary>
        /// Every tile water may change: those within any body's erosion range (and the form map's reach past it), plus tiles that
        /// already have a water asset and the tiles around them, so old water and old shores can be cleaned up.
        /// </summary>
        internal static List<Vector2Int> Tiles(WaterDocument document)
        {
            var tiles = new HashSet<Vector2Int>();
            foreach (var body in document.Bodies) body.AddChunks(tiles, body.ErosionRange + TerrainTileForm.REACH);
            if (Directory.Exists(FOLDER))
                foreach (var file in Directory.GetFiles(FOLDER, "WaterTile_*.asset"))
                {
                    var match = AssetName.Match(Path.GetFileName(file));
                    if (!match.Success) continue;
                    int x = int.Parse(match.Groups[1].Value), z = int.Parse(match.Groups[2].Value);
                    for (var dz = -1; dz <= 1; dz++)
                        for (var dx = -1; dx <= 1; dx++) tiles.Add(new Vector2Int(x + dx, z + dz));
                }
            var list = new List<Vector2Int>(tiles);
            list.Sort((a, b) => a.y != b.y ? a.y.CompareTo(b.y) : a.x.CompareTo(b.x));
            return list;
        }

        /// <summary>
        /// Applies the document to every tile water may change or is on now, and records it as applied; or, for a document that is
        /// already applied, only runs it again on the tiles in <paramref name="around"/> and the eight around each.
        /// Scenes that are not open are opened and closed again, and every changed scene is saved; the caller has
        /// already asked about unsaved scenes. Running it again without changes gives the same ground.
        /// Throws <see cref="InvalidOperationException"/> when the base material or the export manifest is missing.
        /// </summary>
        internal static Report Run(WaterDocument document, IEnumerable<Vector2Int> around = null)
        {
            var report = new Report();
            // Rivers find their way over the ground as it is now. Running applied water again keeps the courses it has, so the
            // tiles run again still match the ones around them.
            if (around == null && document.Bodies.Exists(body => body.Kind != WaterKind.Lake))
            {
                var ground = WaterGround.Open() ?? throw new InvalidOperationException($"{TerrainChunkExport.MANIFEST_PATH} is missing: export the terrain first.");
                EditorUtility.DisplayProgressBar("Applying water", "Finding the rivers' courses", 0f);
                try
                {
                    var site = RiverWorld.Open(document, ground, out var unknown);
                    if (unknown != null) report.Notes.Add(unknown);
                    foreach (var (id, problems) in RiverCourse.SolveAll(document, ground.Height, ground.Sea, ground.Drainage, site))
                        foreach (var problem in problems) report.Notes.Add($"{RiverCourse.Name(document.Find(id))}: {problem}");
                }
                finally { EditorUtility.ClearProgressBar(); }
            }
            var tiles = Tiles(document);
            if (around == null)
            {
                var old = Applied();
                if (old != null)
                    foreach (var tile in Tiles(old))
                        if (!tiles.Contains(tile)) tiles.Add(tile);
            }
            else
            {
                var wanted = new HashSet<Vector2Int>();
                foreach (var tile in around)
                    for (var dz = -1; dz <= 1; dz++)
                        for (var dx = -1; dx <= 1; dx++) wanted.Add(new Vector2Int(tile.x + dx, tile.y + dz));
                tiles.RemoveAll(tile => !wanted.Contains(tile));
            }
            if (tiles.Count == 0) return report;

            var baseMaterial = AssetDatabase.LoadAssetAtPath<Material>(BASE_MATERIAL_PATH);
            if (baseMaterial == null && document.Bodies.Count > 0) throw new InvalidOperationException($"{BASE_MATERIAL_PATH} is missing.");
            if (!TerrainChunkExport.TryReadHeightRange(out var baseY, out var range))
                throw new InvalidOperationException($"{TerrainChunkExport.MANIFEST_PATH} is missing: export the terrain first.");

            var bodies = new List<WaterBody>();
            foreach (var body in document.Bodies)
                if (body.Kind == WaterKind.River)
                {
                    if (body.Course.Count > 1) bodies.Add(body);
                }
                else if (WaterGeometry.IsSimple(body.Outline)) bodies.Add(body);
                else report.Notes.Add($"{(body.Name.Length > 0 ? body.Name : $"#{body.ID}")}: not built because its outline crosses itself.");

            var wet = new HashSet<Vector2Int>();   // tiles a body lies over
            foreach (var body in bodies) body.AddChunks(wet, 0f);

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

            // Each body takes the World Editor's wind at its centre. Running applied water again keeps the wind it has, so the
            // tiles run again still match the ones around them.
            if (around == null && document.Bodies.Count > 0)
            {
                var winds = WaterWind.Open(out var problem);
                foreach (var body in document.Bodies)
                    body.Wind = winds != null ? WaterWind.Direction(winds, body.Centre().y) : Vector2.zero;
                if (winds == null) report.Notes.Add(problem + " The waves run in a default direction.");
            }

            // Recorded before the first tile changes, so a run that stops halfway can still be removed.
            if (around == null && document.Bodies.Count > 0) WaterStore.Save(document, WaterStore.APPLIED_FILE);
            try
            {
                // Ground first, for every tile. Each is worked from heights before water, so the order does not matter.
                var changes = new Dictionary<Vector2Int, TerrainTileShore.Change>();
                var before = Cached(TerrainTileShore.Before);
                for (var i = 0; i < tiles.Count; i++)
                {
                    var tile = tiles[i];
                    EditorUtility.DisplayProgressBar("Shaping shores", $"World_{tile.x}_{tile.y}", (float)i / tiles.Count);
                    var data = Data(tile.x, tile.y);
                    if (data == null)
                    {
                        if (wet.Contains(tile)) report.Notes.Add($"World_{tile.x}_{tile.y}: not exported at the current height range, skipped.");
                        continue;
                    }
                    var change = TerrainTileShore.Shape(data, tile.x, tile.y, baseY, bodies, before);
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
                    EditorUtility.DisplayProgressBar("Applying water", $"World_{tile.x}_{tile.y}", (float)i / tiles.Count);
                    if (Data(tile.x, tile.y) == null) continue;
                    var reshaped = NearShaped(changes, tile, out var mask);
                    if (!reshaped && !changes.ContainsKey(tile) && !wet.Contains(tile) && !File.Exists(AssetPath(tile.x, tile.y))
                        && !File.Exists(TerrainTileBoulderObjects.AssetPath(tile.x, tile.y))) continue;
                    var note = Finish(tile, bodies, baseMaterial, reshaped, mask, changes.TryGetValue(tile, out var own) ? own.Painted : null,
                        after, baseY, range, painter, tables, cliffs, out var built);
                    if (note != null) report.Notes.Add(note);
                    if (built) report.Built++;
                }
                if (around == null && document.Bodies.Count == 0) WaterStore.Save(document, WaterStore.APPLIED_FILE);
            }
            finally
            {
                EditorUtility.ClearProgressBar();
                AssetDatabase.SaveAssets();
            }
            return report;
        }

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
                    const int E = TerrainTileDetail.MARGIN, SIDE = R + 2 * E;
                    var own = after(x, z);
                    var field = new float[SIDE * SIDE];
                    for (var a = 0; a < SIDE; a++)
                        for (var b = 0; b < SIDE; b++)
                        {
                            int v = a - E, u = b - E;
                            int dz = v < 0 ? -1 : v >= R ? 1 : 0, dx = u < 0 ? -1 : u >= R ? 1 : 0;
                            var source = dx == 0 && dz == 0 ? own : after(x + dx, z + dz);
                            var height = source != null ? source[v - dz * CHUNK, u - dx * CHUNK] : own[Math.Clamp(v, 0, R - 1), Math.Clamp(u, 0, R - 1)];
                            field[a * SIDE + b] = baseY + height * range;
                        }
                    TerrainTileReapply.Refresh(terrain, x, z, field, mask, cliffs, tables, bodies);
                }

                built = BuildWater(terrainObject, terrain, x, z, bodies, baseMaterial);
                TerrainTileBoulderObjects.Apply(terrain, x, z, bodies);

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
        private static bool BuildWater(GameObject terrainObject, Terrain terrain, int x, int z, List<WaterBody> bodies, Material baseMaterial)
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
            // A variant holding only this tile's depth map, so edits to the base material show on every lake at once.
            var material = new Material(baseMaterial) { name = OBJECT_NAME, parent = baseMaterial };
            material.RevertAllPropertyOverrides();
            material.SetTexture("_DepthMap", depth);
            AssetDatabase.CreateAsset(mesh, assetPath);
            AssetDatabase.AddObjectToAsset(depth, assetPath);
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
