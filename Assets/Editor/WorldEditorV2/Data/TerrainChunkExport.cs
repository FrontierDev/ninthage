using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using Game.Client.Rendering;
using Game.Shared.Components;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>Exports the eroded heightfield and its baked paint maps to one Unity Terrain scene per 256 m chunk.</summary>
    internal sealed class TerrainChunkExport
    {
        internal const string SCENE_FOLDER = "Assets/Scenes/terrain";
        internal const string DATA_FOLDER = SCENE_FOLDER + "/TerrainData";
        internal const string MANIFEST_PATH = SCENE_FOLDER + "/TerrainExport.manifest.json";
        internal const string PAINT_FOLDER = "Assets/Generated/TerrainPaint";
        internal const string TABLES_PATH = PAINT_FOLDER + "/TerrainPaintTables.asset";
        internal const string MATERIAL_PATH = PAINT_FOLDER + "/TerrainArray.mat";
        internal const string TERRAIN_SHADER = "Ninth Age/Terrain Array";
        internal const string CLIFF_MATERIAL_PATH = PAINT_FOLDER + "/CliffArray.mat";
        private const string GRASS_COMPUTE_PATH = "Assets/Runtime/Client/Shaders/GrassGeneration.compute";
        private const string GRASS_MATERIAL_PATH = "Assets/Materials/mat_grass.mat";
        private const string STONE_COMPUTE_PATH = "Assets/Runtime/Client/Shaders/StoneGeneration.compute";
        private const string STONE_SHADER_PATH = "Assets/Runtime/Client/Shaders/TerrainStones.shader";
        internal const string CLIFF_SHADER = "Ninth Age/Cliff Array";
        internal const string CLIFFS_OBJECT_NAME = "Cliffs";
        internal const string TALUS_MATERIAL_PATH = PAINT_FOLDER + "/TerrainTalus.mat";
        internal const string TALUS_SHADER = "Ninth Age/Terrain Talus";
        internal const string TALUS_OBJECT_NAME = "Talus";
        private const float TALUS_LOD1_METRES = 35f;      // full rocks to here, then 8-triangle rocks without shadows
        private const float TALUS_CULL_METRES = 90f;      // no talus drawn past here (the scree texture carries on)
        private const float TALUS_FADE_WIDTH = 0.3f;      // share of each LOD band spent cross-fading into the next
        private const float TALUS_REFERENCE_FOV = 60f;    // vertical field of view the distances are converted at
        internal const int HEIGHTMAP_RESOLUTION = 257;
        internal const int CHUNK_METRES = 256;
        internal const int HEIGHT_MARGIN_METRES = 32;
        internal const int EXPORT_VERSION = 8;   // 8: rewrites tiles whose edges Apply built with a neighbour missing (edits kept)
        internal const string ADDRESSABLE_GROUP = "World_Scenes";
        internal const string TERRAIN_OBJECT_NAME = "Terrain";
        internal const int GROUPING_ID = 1;
        private const int MANIFEST_SAVE_INTERVAL = 16;
        private const int ID_MAP_SIDE = 33;
        private const int ID_MAP_MARGIN_METRES = 128;
        private const float BASEMAP_DISTANCE = 100000f;
        internal const string FIELDS_NAME = "Fields";
        private const string IDS_NAME = "IDs";
        internal const string FORM_NAME = "Form", SOURCE_NAME = "Source", EXPORTED_NAME = "Exported Source";
        private const int AUTO_PAINT_BLOCK = 8;

        internal enum TileStatus { New, OutOfDate, UpToDate, HandEdited, Ocean }

        internal struct Counts
        {
            internal int Land, New, OutOfDate, UpToDate, HandEdited, Ocean, MapsOutOfDate;
        }

        internal struct Report
        {
            internal int Written, Unchanged, KeptHandEdited, Ocean, StaleRemoved, MapsRefreshed, AutoPainted;
            internal int Neighbours;    // of Written: tiles outside the rectangle written because they were older than a neighbour
            internal double Seconds;
            internal bool Cancelled;
        }

        /// <summary>A current rule bake with its palette and the saved paint rules.</summary>
        internal sealed class PaintInputs
        {
            internal TerrainRuleData Data;
            internal TerrainMaterialPalette Palette;
            internal TerrainTextureDocument.PaintRules Rules;
        }

        [Serializable]
        private sealed class Entry
        {
            public int x, y;
            public string sourceHash, heightsHash, mapsKey;
            public string eden;          // the EDEN generation its smooth field belongs to; absent in a manifest from before #1105
        }

        [Serializable]
        private sealed class Manifest
        {
            public int version;
            public int spacing;
            public float heightMin, heightMax;
            public bool hasSeaLevel;     // false in a manifest from before it was recorded
            public float seaLevel;       // world Y
            public string edenGenerationID;
            public List<Entry> tiles = new();
        }

        internal struct Pending
        {
            internal int X, Y;
            internal bool Painted;
            internal string SourceHash;    // null when the heights were kept
        }

        private readonly ResampledHeightfields _grid;
        private readonly PaintInputs _paint;
        private readonly Vector2Int _minChunk;
        private readonly int _spacing, _n, _m, _k;   // _k: margin cells read on each side of the tile
        private readonly TerrainDetailSettings _detail;
        private readonly CliffMeshSettings _cliffs;
        private readonly Manifest _manifest;
        private readonly Dictionary<(int, int), Entry> _entries = new();
        private readonly bool _sameGrid;                                   // the stored smooth fields still describe this world
        private readonly Dictionary<(int, int), float[]> _stored = new();   // tile -> its Source map's smooth field, read once
        private readonly float[] _elevation, _margin;
        private readonly byte[] _types, _scratch, _marginBytes;

        /// <summary>Gets the lowest terrain height (Y position) shared by every tile.</summary>
        internal float HeightMin { get; }
        /// <summary>Gets the terrain size Y shared by every tile.</summary>
        internal float HeightMax { get; }
        internal int TilesX { get; }
        internal int TilesZ { get; }
        internal int ManifestTileCount => _manifest.tiles.Count;
        internal Vector2Int MinChunk => _minChunk;

        internal TerrainChunkExport(ResampledHeightfields grid, string edenGenerationID, PaintInputs paint = null)
        {
            _grid = grid;
            _paint = paint;
            _minChunk = grid.Definition.MinChunk;
            _spacing = grid.Spacing;
            _n = CHUNK_METRES / _spacing;
            // Enough margin cells for the Catmull-Rom stencil around the tile plus the detail pass's MARGIN metres.
            _k = (TerrainTileDetail.MARGIN + _spacing - 1) / _spacing + 1;
            _m = _n + 2 * _k + 2;
            _detail = TerrainDetailSettings.Load();
            _cliffs = CliffMeshSettings.Load();
            TilesX = (grid.Width - 1) / _n;
            TilesZ = (grid.Depth - 1) / _n;
            _elevation = new float[_m * _m];
            _margin = new float[_m * _m];
            _types = new byte[_m * _m];
            _scratch = new byte[ResampledHeightfields.BLOCK_SIZE * 4];
            _marginBytes = new byte[_m * _m * sizeof(float)];

            _manifest = File.Exists(MANIFEST_PATH) ? JsonUtility.FromJson<Manifest>(File.ReadAllText(MANIFEST_PATH)) : new Manifest();
            foreach (var entry in _manifest.tiles) _entries[(entry.x, entry.y)] = entry;
            // A tile's Source map holds the smooth field its heights were made from: this export's own field, plus whatever Apply
            // has added to it. It only stands while the world behind it is the one it was written for. A manifest from before the
            // tiles recorded their own EDEN generation is trusted as a whole, which is as far as it can be read.
            _sameGrid = _manifest.version >= 7 && _manifest.spacing == _spacing && _manifest.edenGenerationID == edenGenerationID;
            _manifest.edenGenerationID = edenGenerationID;
            if (_manifest.heightMin <= grid.MinElevation && _manifest.heightMax >= grid.MaxElevation && _manifest.heightMax > _manifest.heightMin)
            {
                HeightMin = _manifest.heightMin;
                HeightMax = _manifest.heightMax;
            }
            else
            {
                HeightMin = Mathf.Floor(grid.MinElevation) - HEIGHT_MARGIN_METRES;
                HeightMax = Mathf.Ceil(grid.MaxElevation) + HEIGHT_MARGIN_METRES;
            }
        }

        internal static string ScenePath(int x, int y) => $"{SCENE_FOLDER}/World_{x}_{y}.unity";
        internal static string DataPath(int x, int y) => $"{DATA_FOLDER}/TerrainData_{x}_{y}.asset";

        /// <summary>The lowest height and the height range every exported tile shares; false before the first export.</summary>
        internal static bool TryReadHeightRange(out float heightMin, out float heightRange)
        {
            heightMin = heightRange = 0f;
            if (!File.Exists(MANIFEST_PATH)) return false;
            var manifest = JsonUtility.FromJson<Manifest>(File.ReadAllText(MANIFEST_PATH));
            heightMin = manifest.heightMin;
            heightRange = manifest.heightMax - manifest.heightMin;
            return heightRange > 0f;
        }

        /// <summary>World Y of the sea the tiles were exported with, or NaN when no export has recorded it.</summary>
        internal static float ReadSeaLevel()
        {
            if (!File.Exists(MANIFEST_PATH)) return float.NaN;
            var manifest = JsonUtility.FromJson<Manifest>(File.ReadAllText(MANIFEST_PATH));
            return manifest.hasSeaLevel ? manifest.seaLevel : float.NaN;
        }

        /// <summary>The hash of the heights the export last wrote to every tile (Entry.heightsHash), by chunk.</summary>
        internal static Dictionary<(int, int), string> ReadExportedHashes()
        {
            var hashes = new Dictionary<(int, int), string>();
            if (!File.Exists(MANIFEST_PATH)) return hashes;
            foreach (var entry in JsonUtility.FromJson<Manifest>(File.ReadAllText(MANIFEST_PATH)).tiles) hashes[(entry.x, entry.y)] = entry.heightsHash;
            return hashes;
        }

        /// <summary>The hash the export would record for heights ([row = Z, column = X], 0..1) once a terrain has rounded them.</summary>
        internal static string HashAsStored(float[,] heights)
        {
            var data = new TerrainData { heightmapResolution = HEIGHTMAP_RESOLUTION };
            data.SetHeights(0, 0, heights);
            var hash = HeightsHash(data.GetHeights(0, 0, HEIGHTMAP_RESOLUTION, HEIGHTMAP_RESOLUTION));
            UnityEngine.Object.DestroyImmediate(data);
            return hash;
        }

        /// <summary>Gets the total size of the exported TerrainData assets.</summary>
        internal static long DataBytesOnDisk()
        {
            if (!Directory.Exists(DATA_FOLDER)) return 0L;
            long total = 0L;
            foreach (var file in Directory.GetFiles(DATA_FOLDER, "*.asset")) total += new FileInfo(file).Length;
            return total;
        }

        /// <summary>The paint rules packed as the Paint page and the shader read them (_NATerrainRules0..4).</summary>
        internal static Vector4[] PackRules(TerrainTextureDocument.PaintRules r) => new[]
        {
            new Vector4(r.RockSlopeStart, r.RockSlopeFull, r.RidgeRockSlopeStart, r.ScreeSlopeMin),
            new Vector4(r.ScreeSlopeMax, r.ScreeDepositMetres, r.DirtSlopeStart, r.DirtSlopeFull),
            new Vector4(r.DirtErodedMetres, r.MudSlopeMax, r.MudFlowKm2, r.GravelFlowKm2),
            new Vector4(r.GravelSlopeMin, r.ShoreMetres, r.BarDepositMetres, r.SnowLineMetres),
            new Vector4(r.SnowTemperatureC, r.VariantPatchMetres, r.RegionBorderMetres, 0f)
        };

        /// <summary>Creates or updates the global paint tables asset from a current bake and the saved rules.</summary>
        internal static TerrainPaintTables WriteTablesAsset(PaintInputs paint)
        {
            EnsureFolder(PAINT_FOLDER);
            var tables = AssetDatabase.LoadAssetAtPath<TerrainPaintTables>(TABLES_PATH);
            var created = tables == null;
            if (created) tables = ScriptableObject.CreateInstance<TerrainPaintTables>();
            tables.EditorAssign(paint.Data.RegionTable, paint.Data.RockTable, PackRules(paint.Rules), paint.Palette, paint.Data.TablesKey);
            if (created) AssetDatabase.CreateAsset(tables, TABLES_PATH);
            else EditorUtility.SetDirty(tables);
            var problem = TreeStudio.GroundFloraBaker.Attach(tables);
            if (problem != null) Debug.LogWarning($"Ground flowers and mushrooms: {problem}");
            AssetDatabase.SaveAssets();
            return tables;
        }

        private static Material EnsureMaterial()
        {
            EnsureFolder(PAINT_FOLDER);
            var material = AssetDatabase.LoadAssetAtPath<Material>(MATERIAL_PATH);
            if (material != null) return material;
            var shader = Shader.Find(TERRAIN_SHADER) ?? throw new InvalidOperationException($"The shader '{TERRAIN_SHADER}' was not found.");
            material = new Material(shader);
            AssetDatabase.CreateAsset(material, MATERIAL_PATH);
            return material;
        }

        private static void EnsureCliffMaterial()
        {
            if (AssetDatabase.LoadAssetAtPath<Material>(CLIFF_MATERIAL_PATH) != null) return;
            var shader = Shader.Find(CLIFF_SHADER) ?? throw new InvalidOperationException($"The shader '{CLIFF_SHADER}' was not found.");
            AssetDatabase.CreateAsset(new Material(shader), CLIFF_MATERIAL_PATH);
        }

        private static void EnsureTalusMaterial()
        {
            if (AssetDatabase.LoadAssetAtPath<Material>(TALUS_MATERIAL_PATH) != null) return;
            var shader = Shader.Find(TALUS_SHADER) ?? throw new InvalidOperationException($"The shader '{TALUS_SHADER}' was not found.");
            AssetDatabase.CreateAsset(new Material(shader), TALUS_MATERIAL_PATH);
        }

        /// <summary>Counts the non-ocean chunks in a tile rectangle; returns -1 when cancelled.</summary>
        internal int CountLand(int tx0, int tz0, int width, int depth)
        {
            var land = 0;
            var done = 0;
            var total = width * depth;
            for (var tz = tz0; tz < tz0 + depth; tz++)
                for (var tx = tx0; tx < tx0 + width; tx++)
                {
                    if (!Prepare(tx, tz)) land++;
                    if (++done % 32 == 0 && EditorUtility.DisplayCancelableProgressBar("Counting land chunks", $"{done:N0} / {total:N0}", (float)done / total))
                    {
                        EditorUtility.ClearProgressBar();
                        return -1;
                    }
                }
            EditorUtility.ClearProgressBar();
            return land;
        }

        /// <summary>Tallies the tile statuses of a tile rectangle; returns false when cancelled.</summary>
        internal bool Count(int tx0, int tz0, int width, int depth, out Counts counts)
        {
            counts = default;
            var done = 0;
            var total = width * depth;
            for (var tz = tz0; tz < tz0 + depth; tz++)
                for (var tx = tx0; tx < tx0 + width; tx++)
                {
                    switch (Evaluate(tx, tz, out _, out var mapsStale))
                    {
                        case TileStatus.Ocean: counts.Ocean++; break;
                        case TileStatus.New: counts.New++; break;
                        case TileStatus.OutOfDate: counts.OutOfDate++; break;
                        case TileStatus.UpToDate: counts.UpToDate++; break;
                        case TileStatus.HandEdited: counts.HandEdited++; break;
                    }
                    if (mapsStale) counts.MapsOutOfDate++;
                    if (++done % 32 == 0 && EditorUtility.DisplayCancelableProgressBar("Checking tiles", $"{done:N0} / {total:N0}", (float)done / total))
                    {
                        EditorUtility.ClearProgressBar();
                        return false;
                    }
                }
            EditorUtility.ClearProgressBar();
            counts.Land = width * depth - counts.Ocean;
            return true;
        }

        /// <summary>
        /// Writes every tile of a tile rectangle that needs it. Pass one writes the TerrainData assets and paint maps; pass two,
        /// once those assets are imported, writes the scenes that reference them. Hand-edited tiles keep their heights but
        /// get current paint maps. Exported tiles outside the rectangle that are out of date and touch a tile whose heights
        /// were written are written too, and so on outwards, so no seam is left between new heights and old ones.
        /// </summary>
        internal Report Export(int tx0, int tz0, int width, int depth, bool overwriteHandEdited, string groundLayerName, bool autoPaint = false)
        {
            var report = new Report();
            var painterShader = autoPaint && _paint != null ? TerrainTileAutoPainter.DefaultShader() : null;
            if (autoPaint && _paint != null && painterShader == null) throw new InvalidOperationException("TerrainTileAutoPaint.compute was not found in the project.");
            var layer = LayerMask.NameToLayer(groundLayerName);
            if (layer < 0) layer = LayerMask.NameToLayer(TERRAIN_OBJECT_NAME);
            if (layer < 0) throw new InvalidOperationException($"The layer '{groundLayerName}' is not defined in the project.");
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
            {
                report.Cancelled = true;
                return report;
            }

            var water = TerrainTileWaterApply.Applied();   // before anything is written, so an unreadable water file stops the export here
            var started = EditorApplication.timeSinceStartup;
            EnsureFolder(DATA_FOLDER);
            if (_paint != null)
            {
                WriteTablesAsset(_paint);
                EnsureMaterial();
                EnsureCliffMaterial();
                EnsureTalusMaterial();
            }
            var pending = new List<Pending>();
            var total = width * depth;
            var done = 0;
            try
            {
                AssetDatabase.StartAssetEditing();
                try
                {
                    for (var tz = tz0; tz < tz0 + depth && !report.Cancelled; tz++)
                        for (var tx = tx0; tx < tx0 + width; tx++)
                        {
                            if (EditorUtility.DisplayCancelableProgressBar("Exporting terrain data", $"{done:N0} / {total:N0}", (float)done / total))
                            {
                                report.Cancelled = true;
                                break;
                            }
                            done++;
                            var status = Evaluate(tx, tz, out var sourceHash, out var mapsStale);
                            if (status == TileStatus.Ocean) { report.Ocean++; continue; }
                            var writeHeights = status == TileStatus.New || status == TileStatus.OutOfDate
                                || status == TileStatus.HandEdited && overwriteHandEdited;
                            if (status == TileStatus.HandEdited && !overwriteHandEdited) report.KeptHandEdited++;
                            if (!writeHeights && !mapsStale)
                            {
                                if (status == TileStatus.UpToDate) report.Unchanged++;
                                continue;
                            }
                            int x = _minChunk.x + tx, y = _minChunk.y + tz;
                            var painted = WriteData(x, y, tx, tz, writeHeights);
                            pending.Add(new Pending { X = x, Y = y, Painted = painted, SourceHash = writeHeights ? sourceHash : null });
                            if (writeHeights) report.Written++;
                            if (painted) report.MapsRefreshed++;
                        }
                    WriteStaleNeighbours(tx0, tz0, width, depth, overwriteHandEdited, pending, ref report);
                }
                finally { AssetDatabase.StopAssetEditing(); }

                var scenes = 0;
                AssetDatabase.StartAssetEditing();
                try
                {
                    foreach (var tile in pending)
                    {
                        EditorUtility.DisplayProgressBar("Exporting terrain scenes", $"{scenes:N0} / {pending.Count:N0}", (float)scenes / pending.Count);
                        WriteScene(tile, layer);
                        if (++scenes % MANIFEST_SAVE_INTERVAL == 0) SaveManifest();
                    }
                }
                finally { AssetDatabase.StopAssetEditing(); }

                // Where water is on the tiles it goes back over the new ground, and over the neighbours, which read it. An export
                // never puts water on by itself.
                SaveManifest();
                var written = new List<Vector2Int>();
                foreach (var tile in pending)
                    if (tile.SourceHash != null) written.Add(new Vector2Int(tile.X, tile.Y));
                if (written.Count > 0) TerrainTileRoadApply.Run(water, written);

                if (painterShader != null && !report.Cancelled)
                {
                    var paintCancelled = false;
                    report.AutoPainted = AutoPaintTiles(pending, painterShader, ref paintCancelled);
                    report.Cancelled |= paintCancelled;
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
                SaveManifest();
                report.StaleRemoved = RegisterAddressables(pending);
                report.Seconds = EditorApplication.timeSinceStartup - started;
            }
            return report;
        }

        // Auto-paints the tiles whose heights were just written, once every scene of the run exists. Scenes open additively in
        // blocks of AUTO_PAINT_BLOCK x AUTO_PAINT_BLOCK tiles plus a one-tile ring, so each tile has its neighbours loaded.
        private int AutoPaintTiles(List<Pending> pending, ComputeShader shader, ref bool cancelled)
        {
            var blocks = new SortedDictionary<(int, int), List<(int, int)>>();
            foreach (var tile in pending)
            {
                if (!tile.Painted || tile.SourceHash == null) continue;
                var key = (FloorDiv(tile.X, AUTO_PAINT_BLOCK), FloorDiv(tile.Y, AUTO_PAINT_BLOCK));
                if (!blocks.TryGetValue(key, out var list)) blocks[key] = list = new List<(int, int)>();
                list.Add((tile.X, tile.Y));
            }

            var total = 0;
            foreach (var list in blocks.Values) total += list.Count;
            var painted = 0;
            foreach (var block in blocks)
            {
                var opened = new List<Scene>();
                try
                {
                    var terrains = new Dictionary<(int, int), Terrain>();
                    for (var y = block.Key.Item2 * AUTO_PAINT_BLOCK - 1; y <= (block.Key.Item2 + 1) * AUTO_PAINT_BLOCK; y++)
                        for (var x = block.Key.Item1 * AUTO_PAINT_BLOCK - 1; x <= (block.Key.Item1 + 1) * AUTO_PAINT_BLOCK; x++)
                        {
                            var path = ScenePath(x, y);
                            if (!File.Exists(path)) continue;
                            var scene = SceneManager.GetSceneByPath(path);
                            if (!scene.IsValid() || !scene.isLoaded)
                            {
                                scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
                                opened.Add(scene);
                            }
                            foreach (var root in scene.GetRootGameObjects())
                                if (root.name == TERRAIN_OBJECT_NAME && root.GetComponent<Terrain>() != null)
                                {
                                    terrains[(x, y)] = root.GetComponent<Terrain>();
                                    break;
                                }
                        }
                    foreach (var entry in terrains)
                    {
                        var (x, y) = entry.Key;
                        terrains.TryGetValue((x - 1, y), out var left);
                        terrains.TryGetValue((x + 1, y), out var right);
                        terrains.TryGetValue((x, y + 1), out var top);
                        terrains.TryGetValue((x, y - 1), out var bottom);
                        entry.Value.SetNeighbors(left, top, right, bottom);
                    }

                    foreach (var coordinates in block.Value)
                    {
                        if (EditorUtility.DisplayCancelableProgressBar("Auto-painting terrain", $"{painted:N0} / {total:N0}", (float)painted / total))
                        {
                            cancelled = true;
                            return painted;
                        }
                        if (!terrains.TryGetValue(coordinates, out var terrain)) continue;
                        TerrainTileAutoPainter.PaintTile(terrain, shader);
                        EditorSceneManager.SaveScene(terrain.gameObject.scene);
                        painted++;
                    }
                }
                finally
                {
                    foreach (var scene in opened) EditorSceneManager.CloseScene(scene, true);
                }
            }
            return painted;
        }

        // Two neighbouring tiles written from different heights or settings disagree along their shared edge, which opens cracks
        // in the ground there, widest on steep faces. So every exported tile outside the rectangle that touches (by edge or
        // corner) a tile whose heights were just written, and is out of date, is written as well, and its own neighbours are
        // checked in turn. Tiles that were never exported stay so, up-to-date tiles already match, and hand-edited tiles keep
        // their heights unless overwriteHandEdited (they are counted as kept). Adds each written tile to pending.
        private void WriteStaleNeighbours(int tx0, int tz0, int width, int depth, bool overwriteHandEdited, List<Pending> pending, ref Report report)
        {
            var seen = new HashSet<Vector2Int>();
            for (var tz = tz0; tz < tz0 + depth; tz++)
                for (var tx = tx0; tx < tx0 + width; tx++) seen.Add(new Vector2Int(tx, tz));
            var queue = new Queue<Vector2Int>();
            foreach (var tile in pending)
                if (tile.SourceHash != null) queue.Enqueue(new Vector2Int(tile.X - _minChunk.x, tile.Y - _minChunk.y));
            while (queue.Count > 0 && !report.Cancelled)
            {
                var at = queue.Dequeue();
                for (var dz = -1; dz <= 1 && !report.Cancelled; dz++)
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        var next = new Vector2Int(at.x + dx, at.y + dz);
                        if (next.x < 0 || next.y < 0 || next.x >= TilesX || next.y >= TilesZ || !seen.Add(next)) continue;
                        if (EditorUtility.DisplayCancelableProgressBar("Exporting out-of-date neighbours", $"{report.Neighbours:N0} written", 0f))
                        {
                            report.Cancelled = true;
                            break;
                        }
                        var status = Evaluate(next.x, next.y, out var sourceHash, out _);
                        if (status == TileStatus.HandEdited && !overwriteHandEdited)
                        {
                            // Its heights stay, but the spread carries on past it, so one kept tile does not leave a whole area stale.
                            report.KeptHandEdited++;
                            queue.Enqueue(next);
                            continue;
                        }
                        if (status != TileStatus.OutOfDate && status != TileStatus.HandEdited) continue;   // new, ocean or up to date
                        int x = _minChunk.x + next.x, y = _minChunk.y + next.y;
                        var painted = WriteData(x, y, next.x, next.y, true);
                        pending.Add(new Pending { X = x, Y = y, Painted = painted, SourceHash = sourceHash });
                        report.Written++;
                        report.Neighbours++;
                        if (painted) report.MapsRefreshed++;
                        queue.Enqueue(next);
                    }
            }
        }

        private static int FloorDiv(int value, int divisor) => (int)Math.Floor(value / (double)divisor);

        private TileStatus Evaluate(int tx, int tz, out string sourceHash, out bool mapsStale)
        {
            sourceHash = null;
            mapsStale = false;
            if (Prepare(tx, tz)) return TileStatus.Ocean;
            sourceHash = SourceHash();
            int x = _minChunk.x + tx, y = _minChunk.y + tz;
            _entries.TryGetValue((x, y), out var entry);
            mapsStale = _paint != null && (entry == null || entry.mapsKey != _paint.Data.InputKey);
            var data = AssetDatabase.LoadAssetAtPath<TerrainData>(DataPath(x, y));
            if (data == null) return TileStatus.New;
            // Heights that only water or roads changed are not hand edits, and neither are the ones Apply wrote: those edits are in
            // the tile's stored smooth field, so a rewrite puts them back under the current detail pass instead of losing them.
            if (entry == null || HeightsHash(data.GetHeights(0, 0, HEIGHTMAP_RESOLUTION, HEIGHTMAP_RESOLUTION)) != entry.heightsHash
                && HeightsHash(TerrainTileRoad.Ground(data)) != entry.heightsHash && !(_sameGrid && Applied(data)))
                return TileStatus.HandEdited;
            return entry.sourceHash == sourceHash && File.Exists(ScenePath(x, y)) ? TileStatus.UpToDate : TileStatus.OutOfDate;
        }

        // Whether the tile stands exactly where Apply left it: every ground height is the one its Source map recorded. Such a tile
        // holds nothing the owner has sculpted and not applied, so rewriting it loses nothing. The tolerance is the one Apply reads
        // an edit by (TerrainTileReapply.EDIT_THRESHOLD), so the two always agree on which tiles are untouched.
        private bool Applied(TerrainData data)
        {
            const int R = HEIGHTMAP_RESOLUTION;
            const float TOLERANCE = 0.01f;
            var map = FindMap(AssetDatabase.GetAssetPath(data), SOURCE_NAME);
            if (map == null || map.width != R || map.height != R) return false;
            var pixels = map.GetPixelData<float>(0);
            var ground = TerrainTileRoad.Ground(data);
            var range = HeightMax - HeightMin;
            for (var k = 0; k < R; k++)
                for (var j = 0; j < R; j++)
                    if (Mathf.Abs(HeightMin + ground[k, j] * range - pixels[(k * R + j) * 2 + 1]) > TOLERANCE) return false;
            return true;
        }

        // Reads the tile's samples with a clamped margin into _margin; returns true when the tile is open sea.
        private bool Prepare(int tx, int tz)
        {
            int bx0 = tx * _n - _k, bz0 = tz * _n - _k;
            int rx0 = Math.Max(0, bx0), rz0 = Math.Max(0, bz0);
            int rx1 = Math.Min(_grid.Width - 1, bx0 + _m - 1), rz1 = Math.Min(_grid.Depth - 1, bz0 + _m - 1);
            int rw = rx1 - rx0 + 1, rd = rz1 - rz0 + 1;
            _grid.ReadRegionInto(rx0, rz0, rw, rd, _elevation, _types, _scratch);
            var ocean = true;
            for (var a = 0; a < _m; a++)
            {
                var row = (Math.Clamp(bz0 + a, 0, _grid.Depth - 1) - rz0) * rw;
                for (var b = 0; b < _m; b++)
                {
                    var i = row + Math.Clamp(bx0 + b, 0, _grid.Width - 1) - rx0;
                    _margin[a * _m + b] = _elevation[i];
                    if (a >= _k && a <= _k + _n && b >= _k && b <= _k + _n && _types[i] != CoastlineConditionedFields.OCEAN) ocean = false;
                }
            }
            return ocean;
        }

        private string SourceHash()
        {
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            sha.AppendData(BitConverter.GetBytes(EXPORT_VERSION));
            sha.AppendData(BitConverter.GetBytes(_spacing));
            sha.AppendData(BitConverter.GetBytes(HeightMin));
            sha.AppendData(BitConverter.GetBytes(HeightMax));
            _detail.AppendTo(sha);
            _cliffs.AppendTo(sha);
            sha.AppendData(BitConverter.GetBytes(TerrainTileTalus.VERSION));
            if (_paint != null)
            {
                sha.AppendData(BitConverter.GetBytes(_paint.Rules.RockSlopeStart));
                sha.AppendData(BitConverter.GetBytes(_paint.Rules.RockSlopeFull));
            }
            Buffer.BlockCopy(_margin, 0, _marginBytes, 0, _marginBytes.Length);
            sha.AppendData(_marginBytes);
            return Hex(sha.GetHashAndReset());
        }

        private static string Hex(byte[] hash) => BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();

        private static string HeightsHash(float[,] heights)
        {
            var bytes = new byte[heights.Length * sizeof(float)];
            Buffer.BlockCopy(heights, 0, bytes, 0, bytes.Length);
            using var sha = SHA256.Create();
            return Hex(sha.ComputeHash(bytes));
        }

        // The smooth field (separable Catmull-Rom of the margin samples at 1 m) over the tile plus the detail margin, then the
        // cliff detail pass and the form map baked from it, then the tile's own samples normalised to the shared height range;
        // heights[row = Z, column = X]. field is the detailed field (side R + 2 MARGIN, world metres), for the cliff meshes;
        // smooth is the field before the detail pass (same size), for the Source map.
        private float[,] Heights(int x, int y, out byte[] form, out float[] field, out float[] smooth)
        {
            const int R = HEIGHTMAP_RESOLUTION;
            const int E = TerrainTileDetail.MARGIN;
            const int side = R + 2 * E;
            var rows = new float[_m * side];
            for (var a = 0; a < _m; a++)
                for (var j = 0; j < side; j++)
                {
                    Locate(j - E, out var i0, out var t);
                    var o = a * _m + i0;
                    rows[a * side + j] = t == 0f ? _margin[o] : CatmullRom(_margin[o - 1], _margin[o], _margin[o + 1], _margin[o + 2], t);
                }
            field = new float[side * side];
            for (var k = 0; k < side; k++)
            {
                Locate(k - E, out var a0, out var t);
                for (var j = 0; j < side; j++)
                    field[k * side + j] = t == 0f ? rows[a0 * side + j]
                        : CatmullRom(rows[(a0 - 1) * side + j], rows[a0 * side + j], rows[(a0 + 1) * side + j], rows[(a0 + 2) * side + j], t);
            }

            if (_sameGrid) TakeStoredFields(field, side, x, y);
            smooth = field;   // Apply returns a new array and leaves its input alone
            {
                int originX = x * CHUNK_METRES - CHUNK_METRES / 2 - E, originZ = y * CHUNK_METRES - CHUNK_METRES / 2 - E;
                field = _detail.Enabled ? TerrainTileDetail.Apply(field, side, originX, originZ, _detail) : (float[])field.Clone();
                CaveGround.Lay(field, side, originX, originZ);   // cave mouths, laid on the land after its detail
            }
            form = TerrainTileForm.Bake(field, side, E);

            var range = HeightMax - HeightMin;
            var heights = new float[R, R];
            for (var k = 0; k < R; k++)
                for (var j = 0; j < R; j++)
                    heights[k, j] = Mathf.Clamp01((field[(k + E) * side + j + E] - HeightMin) / range);
            return heights;
        }

        // Over the tile and its margin, puts each tile's stored smooth field in place of the one just computed, where it has one.
        // For a tile nothing has touched the two hold the same values, sample for sample, so nothing changes. For one Apply has
        // written, the stored field is this one plus the edits Apply smoothed into it, so the detail pass runs over the edited
        // shape and the whole tile is written with the pass as it stands now. A tile that was never exported, or one from another
        // EDEN generation, keeps the field computed here, and so does the margin beyond the exported tiles.
        private void TakeStoredFields(float[] field, int side, int x, int y)
        {
            const int E = TerrainTileDetail.MARGIN;
            const int R = HEIGHTMAP_RESOLUTION;
            for (var a = 0; a < side; a++)
            {
                var v = a - E;
                var oz = FloorDiv(v, CHUNK_METRES);
                for (var b = 0; b < side; b++)
                {
                    var u = b - E;
                    var ox = FloorDiv(u, CHUNK_METRES);
                    // A tile with no stored field (never exported, from another EDEN generation, or exported for the first time in
                    // this run) keeps the field computed here, which is the one its own export details. Repeating this tile's edge
                    // there instead gave its neighbour different ground along their shared edge.
                    var stored = StoredField(x + ox, y + oz);
                    if (stored != null) field[a * side + b] = stored[(v - oz * CHUNK_METRES) * R + (u - ox * CHUNK_METRES)];
                }
            }
        }

        // The smooth field (metres, row = Z) a tile's Source map holds, or null when it has none, or when it was written from
        // another EDEN generation. Read once per run: an export of its own writes the map back with the same values, so it makes
        // no difference whether the tile has been written yet.
        private float[] StoredField(int x, int y)
        {
            if (_stored.TryGetValue((x, y), out var cached)) return cached;
            if (_stored.Count > 256) _stored.Clear();   // about 70 MB of fields is enough to hold; reading a map again is cheap
            const int R = HEIGHTMAP_RESOLUTION;
            float[] values = null;
            var entry = _entries.TryGetValue((x, y), out var found) ? found : null;
            var current = entry != null && (entry.eden == null || entry.eden == _manifest.edenGenerationID);
            if (current && File.Exists(DataPath(x, y)))
            {
                var map = FindMap(DataPath(x, y), SOURCE_NAME);
                if (map != null && map.width == R && map.height == R)
                {
                    var pixels = map.GetPixelData<float>(0);
                    values = new float[R * R];
                    for (var i = 0; i < values.Length; i++) values[i] = pixels[i * 2];
                }
            }
            _stored[(x, y)] = values;
            return values;
        }

        // The margin index and Catmull-Rom fraction of a 1 m sample, metre metres from the tile's min edge (may be negative).
        private void Locate(int metre, out int index, out float t)
        {
            var g = metre + _k * _spacing;   // at least _spacing, so the stencil's first index is never negative
            index = g / _spacing;
            t = g % _spacing / (float)_spacing;
        }

        private static float CatmullRom(float p0, float p1, float p2, float p3, float t)
            => 0.5f * (2f * p1 + (p2 - p0) * t + (2f * p0 - 5f * p1 + 4f * p2 - p3) * t * t + (3f * (p1 - p2) + p3 - p0) * t * t * t);

        private Entry EntryFor(int x, int y)
        {
            if (_entries.TryGetValue((x, y), out var entry)) return entry;
            entry = new Entry { x = x, y = y };
            _entries[(x, y)] = entry;
            _manifest.tiles.Add(entry);
            return entry;
        }

        // Pass one: the TerrainData asset (heights unless they are kept) and its paint maps. Returns whether the tile is painted.
        private bool WriteData(int x, int y, int tx, int tz, bool writeHeights)
        {
            var dataPath = DataPath(x, y);
            var data = AssetDatabase.LoadAssetAtPath<TerrainData>(dataPath);
            if (data == null)
            {
                data = new TerrainData();
                AssetDatabase.CreateAsset(data, dataPath);
            }
            if (writeHeights)
            {
                data.heightmapResolution = HEIGHTMAP_RESOLUTION;
                data.size = new Vector3(CHUNK_METRES, HeightMax - HeightMin, CHUNK_METRES);
                data.alphamapResolution = 16;
                data.baseMapResolution = 16;
                data.terrainLayers = Array.Empty<TerrainLayer>();
                data.SetHeights(0, 0, Heights(x, y, out var form, out var field, out var smooth));
                TerrainTileShore.Clear(data);
                TerrainTileRoad.Clear(data);
                var formTexture = PrepareMap(data, dataPath, FORM_NAME, TerrainTileForm.SIDE, TextureFormat.RGBA32, FilterMode.Bilinear);
                formTexture.SetPixelData(form, 0);
                formTexture.Apply(false, false);
                WriteCliffs(data, dataPath, x, y, field, _cliffs);
                WriteTalus(data, dataPath, x, y, form, _paint != null, _paint?.Rules.RockSlopeStart ?? 0f, _paint?.Rules.RockSlopeFull ?? 0f);
                WriteSource(data, dataPath, smooth, HeightMin, HeightMax - HeightMin);
                EditorUtility.SetDirty(data);
                var written = EntryFor(x, y);
                written.heightsHash = HeightsHash(data.GetHeights(0, 0, HEIGHTMAP_RESOLUTION, HEIGHTMAP_RESOLUTION));
                written.eden = _manifest.edenGenerationID;
            }
            var painted = WriteMaps(data, dataPath, tx, tz);
            AssetDatabase.SaveAssetIfDirty(data);
            return painted;
        }

        // The tile's Source sub-asset: 257 x 257 RGFloat, row = Z, sample (j, k) at the terrain sample of the same index. R is
        // the smooth 1 m field the detail pass ran on and G the height the terrain holds as written (after the terrain's own
        // 16-bit rounding), both in world metres. TerrainTileReapply measures a Unity-editor edit against G and adds it to R; before
        // it first overwrites the map it keeps this one as the EXPORTED_NAME sub-asset, which a new export makes out of date.
        private static void WriteSource(TerrainData data, string dataPath, float[] smooth, float heightMin, float heightRange)
        {
            const int R = HEIGHTMAP_RESOLUTION;
            const int E = TerrainTileDetail.MARGIN;
            const int side = R + 2 * E;
            var written = data.GetHeights(0, 0, R, R);
            var pixels = new float[R * R * 2];
            for (var k = 0; k < R; k++)
                for (var j = 0; j < R; j++)
                {
                    var i = (k * R + j) * 2;
                    pixels[i] = smooth[(k + E) * side + j + E];
                    pixels[i + 1] = heightMin + written[k, j] * heightRange;
                }
            var texture = PrepareMap(data, dataPath, SOURCE_NAME, R, TextureFormat.RGFloat, FilterMode.Point);
            texture.SetPixelData(pixels, 0);
            texture.Apply(false, false);
            RemoveMap(dataPath, EXPORTED_NAME);
        }

        /// <summary>Keeps pixels (laid out as the Source map) as the tile's exported state.</summary>
        internal static void WriteExportedSource(TerrainData data, float[] pixels)
        {
            var texture = PrepareMap(data, AssetDatabase.GetAssetPath(data), EXPORTED_NAME, HEIGHTMAP_RESOLUTION, TextureFormat.RGFloat, FilterMode.Point);
            texture.SetPixelData(pixels, 0);
            texture.Apply(false, false);
            EditorUtility.SetDirty(texture);
        }

        // The tile's cliff meshes, from the detailed field and the heights just written. The meshes are sub-assets of the
        // TerrainData, reused so their file IDs never change; a tile without cliffs keeps them empty. The terrain well inside
        // a mesh is cut away, so that it is not drawn behind the rock; everywhere else it stays whole but for cave mouths
        // (CaveHoles), and holes an earlier export cut are cleared. They stay clear of the rivers among bodies, if any.
        internal static void WriteCliffs(TerrainData data, string dataPath, int x, int y, float[] field, in CliffMeshSettings cliffs, IReadOnlyList<WaterBody> bodies = null)
        {
            const int E = TerrainTileDetail.MARGIN;   // exact detailed heights reach about 24 m past the tile, more than TerrainTileCliffs.REACH
            var mesh = PrepareMesh(data, dataPath, TerrainTileCliffs.MESH_NAME);
            var collision = PrepareMesh(data, dataPath, TerrainTileCliffs.COLLISION_NAME);
            const int side = HEIGHTMAP_RESOLUTION + 2 * E;
            int originX = x * CHUNK_METRES - CHUNK_METRES / 2, originZ = y * CHUNK_METRES - CHUNK_METRES / 2;
            var wet = bodies != null ? RiverBed.Corridor(bodies, side, originX - E, originZ - E) : null;
            // The faces of hewn road cuts stand there already.
            var hewn = RoadCutting.Hewn(TerrainTileRoadApply.On(x, y), field, side, originX - E, originZ - E);
            if (wet == null) wet = hewn;
            else if (hewn != null)
                for (var i = 0; i < wet.Length; i++) wet[i] |= hewn[i];
            wet = CaveHoles.Bare(wet, side, originX - E, originZ - E);   // no cliff mesh round a cave's holes
            // The cells cave mouths cut: the cliff mesh leaves out exactly those, so it ends where the terrain does.
            var caveSolid = new bool[HEIGHTMAP_RESOLUTION - 1, HEIGHTMAP_RESOLUTION - 1];
            for (var k = 0; k < HEIGHTMAP_RESOLUTION - 1; k++)
                for (var j = 0; j < HEIGHTMAP_RESOLUTION - 1; j++)
                    caveSolid[k, j] = true;
            CaveHoles.Cut(caveSolid, originX, originZ);
            var caveCut = new bool[HEIGHTMAP_RESOLUTION - 1, HEIGHTMAP_RESOLUTION - 1];
            for (var k = 0; k < HEIGHTMAP_RESOLUTION - 1; k++)
                for (var j = 0; j < HEIGHTMAP_RESOLUTION - 1; j++)
                    caveCut[k, j] = !caveSolid[k, j];
            var solid = new bool[HEIGHTMAP_RESOLUTION - 1, HEIGHTMAP_RESOLUTION - 1];
            TerrainTileCliffs.Build(field, wet, side, E, originX, originZ,
                data.GetHeights(0, 0, HEIGHTMAP_RESOLUTION, HEIGHTMAP_RESOLUTION), data.size.y,
                cliffs, mesh, collision, solid, caveCut, CaveHoles.Opening(originX, originZ));
            CaveHoles.Cut(solid, originX, originZ);   // cave mouths (CaveBake) cut the terrain as well
            data.SetHoles(0, 0, solid);
            EditorUtility.SetDirty(mesh);
            EditorUtility.SetDirty(collision);
        }

        // The tile's talus rocks (TerrainTileTalus), from the heights just written, the form map and the Texturing rules' rock
        // slope, as the TerrainTalusData sub-asset of the TerrainData (written in place, so its file ID never changes). The
        // meshes an export before Talus VERSION 3 stored as sub-assets are removed. Without paint inputs the tile has no rocks.
        internal static void WriteTalus(TerrainData data, string dataPath, int x, int y, byte[] form, bool painted, float rockSlopeStart, float rockSlopeFull)
        {
            TerrainTalusData talus = null;
            foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(dataPath))
            {
                if (asset is TerrainTalusData found) talus = found;
                else if (asset is Mesh legacy && (legacy.name == TerrainTileTalus.LEGACY_MESH_NAME
                    || legacy.name.StartsWith(TerrainTileTalus.LEGACY_SECTION_PREFIX, StringComparison.Ordinal)))
                {
                    AssetDatabase.RemoveObjectFromAsset(legacy);
                    UnityEngine.Object.DestroyImmediate(legacy, true);
                }
            }
            if (talus == null)
            {
                talus = ScriptableObject.CreateInstance<TerrainTalusData>();
                talus.name = TerrainTileTalus.DATA_NAME;
                AssetDatabase.AddObjectToAsset(talus, data);
            }
            int originX = x * CHUNK_METRES - CHUNK_METRES / 2, originZ = y * CHUNK_METRES - CHUNK_METRES / 2;
            talus.EditorAssign(painted
                ? TerrainTileTalus.Build(data.GetHeights(0, 0, HEIGHTMAP_RESOLUTION, HEIGHTMAP_RESOLUTION), data.size.y, form,
                    rockSlopeStart, rockSlopeFull, originX, originZ,
                    data.GetHoles(0, 0, data.holesResolution, data.holesResolution))
                : Array.Empty<byte>(), originX, originZ);
            EditorUtility.SetDirty(talus);
        }

        private static Mesh FindMesh(string dataPath, string name)
        {
            foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(dataPath))
                if (asset is Mesh mesh && mesh.name == name) return mesh;
            return null;
        }

        private static Mesh PrepareMesh(TerrainData data, string dataPath, string name)
        {
            var mesh = FindMesh(dataPath, name);
            if (mesh != null) return mesh;
            mesh = new Mesh { name = name };
            AssetDatabase.AddObjectToAsset(mesh, data);
            return mesh;
        }

        // Writes the tile's Fields and IDs sub-assets in place, so their file IDs never change; false (and none left) when
        // there is no bake or the tile has no bake file.
        private bool WriteMaps(TerrainData data, string dataPath, int tx, int tz)
        {
            if (_paint == null)
            {
                RemoveMaps(dataPath);
                return false;
            }

            var side = _paint.Data.FieldSide;
            var fields = new byte[side * side * 4];
            var own = new ushort[TerrainRuleBake.ID_SIDE * TerrainRuleBake.ID_SIDE * 4];
            if (!_paint.Data.TryReadTile(tx, tz, fields, own))
            {
                RemoveMaps(dataPath);
                return false;
            }

            var fieldTexture = PrepareMap(data, dataPath, FIELDS_NAME, side, TextureFormat.RGBA32, FilterMode.Bilinear);
            fieldTexture.SetPixelData(fields, 0);
            fieldTexture.Apply(false, false);

            var idTexture = PrepareMap(data, dataPath, IDS_NAME, ID_MAP_SIDE, TextureFormat.RGBAFloat, FilterMode.Point);
            idTexture.SetPixelData(BuildIdMap(tx, tz, own), 0);
            idTexture.Apply(false, false);

            EditorUtility.SetDirty(data);
            return true;
        }

        private static Texture2D FindMap(string dataPath, string name)
        {
            foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(dataPath))
                if (asset is Texture2D texture && texture.name == name) return texture;
            return null;
        }

        private static void RemoveMaps(string dataPath)
        {
            foreach (var name in new[] { FIELDS_NAME, IDS_NAME }) RemoveMap(dataPath, name);
        }

        internal static void RemoveMap(string dataPath, string name)
        {
            var existing = FindMap(dataPath, name);
            if (existing == null) return;
            AssetDatabase.RemoveObjectFromAsset(existing);
            UnityEngine.Object.DestroyImmediate(existing, true);
        }

        // The named sub-asset sized and formatted for the new pixels: an existing one is reused (keeping its file ID),
        // and one is created and added only when none exists.
        private static Texture2D PrepareMap(TerrainData data, string dataPath, string name, int side, TextureFormat format, FilterMode filter)
        {
            var texture = FindMap(dataPath, name);
            if (texture == null)
            {
                texture = new Texture2D(side, side, format, false, true) { name = name };
                AssetDatabase.AddObjectToAsset(texture, data);
            }
            else if (texture.width != side || texture.height != side || texture.format != format)
                texture.Reinitialize(side, side, format, false);
            texture.filterMode = filter;
            texture.wrapMode = TextureWrapMode.Clamp;
            return texture;
        }

        // 33 x 33 IDs: texel (i, j) covers world (tileMin - 128 + 16 i, tileMin - 128 + 16 j). The tile's own 17 x 17 IDs sit at
        // 8..24; the margin comes from the surrounding bake tiles, or repeats this tile's nearest edge texel where one is missing.
        private float[] BuildIdMap(int tx, int tz, ushort[] own)
        {
            const int S = TerrainRuleBake.ID_SIDE;
            const int OWN_START = ID_MAP_MARGIN_METRES / TerrainRuleBake.ID_SPACING;
            var neighbours = new ushort[9][];
            var read = new bool[9];
            ushort[] Neighbour(int dx, int dz)
            {
                var slot = (dz + 1) * 3 + dx + 1;
                if (dx == 0 && dz == 0) return own;
                if (!read[slot])
                {
                    read[slot] = true;
                    int nx = tx + dx, nz = tz + dz;
                    if (nx >= 0 && nz >= 0 && nx < _paint.Data.TilesX && nz < _paint.Data.TilesZ)
                    {
                        var ids = new ushort[own.Length];
                        if (_paint.Data.TryReadTile(nx, nz, new byte[_paint.Data.FieldSide * _paint.Data.FieldSide * 4], ids)) neighbours[slot] = ids;
                    }
                }
                return neighbours[slot];
            }

            var pixels = new float[ID_MAP_SIDE * ID_MAP_SIDE * 4];
            for (var j = 0; j < ID_MAP_SIDE; j++)
            {
                int cz = j - OWN_START, dz = cz < 0 ? -1 : cz >= S ? 1 : 0;
                for (var i = 0; i < ID_MAP_SIDE; i++)
                {
                    int cx = i - OWN_START, dx = cx < 0 ? -1 : cx >= S ? 1 : 0;
                    var source = Neighbour(dx, dz);
                    int lx, lz;
                    if (source != null) { lx = cx - dx * (S - 1); lz = cz - dz * (S - 1); }
                    else { source = own; lx = Math.Clamp(cx, 0, S - 1); lz = Math.Clamp(cz, 0, S - 1); }
                    var from = (lz * S + lx) * 4;
                    var to = (j * ID_MAP_SIDE + i) * 4;
                    for (var c = 0; c < 4; c++) pixels[to + c] = source[from + c];
                }
            }
            return pixels;
        }

        // Pass two: the scene, once the TerrainData and its sub-assets exist as imported assets.
        private void WriteScene(Pending tile, int layer)
        {
            int x = tile.X, y = tile.Y;
            var dataPath = DataPath(x, y);
            var data = AssetDatabase.LoadAssetAtPath<TerrainData>(dataPath);
            var scenePath = ScenePath(x, y);
            var open = SceneManager.GetSceneByPath(scenePath);
            var wasOpen = open.IsValid() && open.isLoaded;
            var scene = wasOpen ? open
                : File.Exists(scenePath) ? EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive)
                : EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);

            GameObject terrainObject = null;
            foreach (var root in scene.GetRootGameObjects())
                if (root.name == TERRAIN_OBJECT_NAME && root.GetComponent<Terrain>() != null) { terrainObject = root; break; }
            if (terrainObject == null)
            {
                terrainObject = Terrain.CreateTerrainGameObject(data);
                terrainObject.name = TERRAIN_OBJECT_NAME;
                SceneManager.MoveGameObjectToScene(terrainObject, scene);
            }
            terrainObject.layer = layer;
            terrainObject.transform.position = new Vector3((x - 0.5f) * CHUNK_METRES, HeightMin, (y - 0.5f) * CHUNK_METRES);
            var terrain = terrainObject.GetComponent<Terrain>();
            terrain.terrainData = data;
            var terrainCollider = terrainObject.GetComponent<TerrainCollider>();
            if (terrainCollider == null) terrainCollider = terrainObject.AddComponent<TerrainCollider>();
            terrainCollider.terrainData = data;
            terrain.groupingID = GROUPING_ID;
            terrain.allowAutoConnect = true;
            terrain.drawInstanced = true;
            var tileComponent = terrainObject.GetComponent<TerrainTileComponent>();
            if (tileComponent == null) tileComponent = terrainObject.AddComponent<TerrainTileComponent>();
            tileComponent.TileX = x;
            tileComponent.TileZ = y;
            tileComponent.GenerationRevision = _manifest.edenGenerationID;
            var cliffs = ApplyCliffs(terrainObject, tile, dataPath, layer);
            var talus = ApplyTalus(terrainObject, tile, dataPath, layer);
            ApplyPaint(terrainObject, terrain, tile, dataPath, cliffs, talus);

            EditorSceneManager.SaveScene(scene, scenePath);
            if (!wasOpen) EditorSceneManager.CloseScene(scene, true);

            var entry = EntryFor(x, y);
            if (tile.SourceHash != null) entry.sourceHash = tile.SourceHash;
            entry.mapsKey = _paint != null ? _paint.Data.InputKey : "";
        }

        // The terrain's Cliffs child: the cliff mesh with the cliff material (URP's default material on an unpainted tile) and
        // the collision mesh, on the ground layer. Removed when the tile has no cliff mesh. Returns its renderer, or null.
        internal static Renderer ApplyCliffs(GameObject terrainObject, Pending tile, string dataPath, int layer)
        {
            var mesh = FindMesh(dataPath, TerrainTileCliffs.MESH_NAME);
            var collision = FindMesh(dataPath, TerrainTileCliffs.COLLISION_NAME);
            var child = terrainObject.transform.Find(CLIFFS_OBJECT_NAME);
            if (mesh == null || mesh.vertexCount == 0)
            {
                if (child != null) UnityEngine.Object.DestroyImmediate(child.gameObject);
                return null;
            }
            if (child == null)
            {
                child = new GameObject(CLIFFS_OBJECT_NAME).transform;
                child.SetParent(terrainObject.transform, false);
            }
            child.gameObject.layer = layer;
            child.localPosition = Vector3.zero;
            child.localRotation = Quaternion.identity;
            child.localScale = Vector3.one;
            if (!child.TryGetComponent<MeshFilter>(out var filter)) filter = child.gameObject.AddComponent<MeshFilter>();
            filter.sharedMesh = mesh;
            if (!child.TryGetComponent<MeshRenderer>(out var renderer)) renderer = child.gameObject.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = tile.Painted
                ? AssetDatabase.LoadAssetAtPath<Material>(CLIFF_MATERIAL_PATH)
                : GraphicsSettings.currentRenderPipeline.defaultMaterial;
            renderer.shadowCastingMode = ShadowCastingMode.On;
            if (!child.TryGetComponent<MeshCollider>(out var meshCollider)) meshCollider = child.gameObject.AddComponent<MeshCollider>();
            meshCollider.sharedMesh = null;   // assigning again cooks the new triangles
            meshCollider.sharedMesh = collision != null && collision.vertexCount > 0 ? collision : mesh;
            return renderer;
        }

        // The terrain's Talus child: a MeshCollider on the ground layer, so players stand on the rocks instead of walking
        // through them, a TerrainTalusRocks that builds the rocks from the tile's TerrainTalusData when the scene loads, and one
        // child per draw section with a cross-fading LODGroup: full rocks to TALUS_LOD1_METRES, 8-triangle rocks without
        // shadows to TALUS_CULL_METRES, then nothing. The meshes are built here only to size the LODGroups, then rebuilt by
        // TerrainTalusRocks and never saved. The renderers use the talus material (URP's default material on an unpainted
        // tile). The sections are rebuilt on every write. Removed when the tile has no talus. Returns the section renderers.
        internal static Renderer[] ApplyTalus(GameObject terrainObject, Pending tile, string dataPath, int layer)
        {
            TerrainTalusData talus = null;
            foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(dataPath))
                if (asset is TerrainTalusData found)
                {
                    talus = found;
                    break;
                }
            var child = terrainObject.transform.Find(TALUS_OBJECT_NAME);
            if (talus == null || talus.Count == 0)
            {
                if (child != null) UnityEngine.Object.DestroyImmediate(child.gameObject);
                return Array.Empty<Renderer>();
            }
            if (child == null)
            {
                child = new GameObject(TALUS_OBJECT_NAME).transform;
                child.SetParent(terrainObject.transform, false);
            }
            child.gameObject.layer = layer;
            child.localPosition = Vector3.zero;
            child.localRotation = Quaternion.identity;
            child.localScale = Vector3.one;
            if (child.TryGetComponent<MeshRenderer>(out var oldRenderer)) UnityEngine.Object.DestroyImmediate(oldRenderer);
            if (child.TryGetComponent<MeshFilter>(out var oldFilter)) UnityEngine.Object.DestroyImmediate(oldFilter);
            for (var i = child.childCount - 1; i >= 0; i--) UnityEngine.Object.DestroyImmediate(child.GetChild(i).gameObject);
            if (!child.TryGetComponent<MeshCollider>(out var meshCollider)) meshCollider = child.gameObject.AddComponent<MeshCollider>();
            meshCollider.sharedMesh = null;
            if (!child.TryGetComponent<TerrainTalusRocks>(out var rocks)) rocks = child.gameObject.AddComponent<TerrainTalusRocks>();

            var material = tile.Painted
                ? AssetDatabase.LoadAssetAtPath<Material>(TALUS_MATERIAL_PATH)
                : GraphicsSettings.currentRenderPipeline.defaultMaterial;
            var data = AssetDatabase.LoadAssetAtPath<TerrainData>(dataPath);
            var geometry = TerrainTalusRocks.Generate(talus.Rocks, talus.OriginX, talus.OriginZ,
                data.GetHeights(0, 0, HEIGHTMAP_RESOLUTION, HEIGHTMAP_RESOLUTION), data.size.y, true);
            const int S = TerrainTalusRocks.SECTIONS;
            var lod0 = new MeshFilter[S * S];
            var lod1 = new MeshFilter[S * S];
            var sizing = new List<Mesh>();
            var renderers = new List<Renderer>();
            for (var sz = 0; sz < S; sz++)
                for (var sx = 0; sx < S; sx++)
                {
                    var section = geometry.Sections[sz * S + sx];
                    if (section == null) continue;
                    var near = TerrainTalusRocks.ToMesh(section.Lod0, "Talus LOD0");
                    var far = TerrainTalusRocks.ToMesh(section.Lod1, "Talus LOD1");
                    sizing.Add(near);
                    sizing.Add(far);
                    AddRockSection(child, $"Section {sx} {sz}", material, layer, renderers, (near, TALUS_LOD1_METRES), (far, TALUS_CULL_METRES));
                    var sectionObject = child.GetChild(child.childCount - 1);
                    lod0[sz * S + sx] = sectionObject.Find("LOD0").GetComponent<MeshFilter>();
                    lod1[sz * S + sx] = sectionObject.Find("LOD1").GetComponent<MeshFilter>();
                }
            rocks.EditorAssign(talus, lod0, lod1, meshCollider);
            foreach (var mesh in sizing) UnityEngine.Object.DestroyImmediate(mesh);
            return renderers.ToArray();
        }

        // One draw section of rocks (talus or river boulders) with a cross-fading LODGroup: each mesh to its distance, the first with
        // shadows, then nothing. Levels without a mesh are left out. The renderers are added to the list.
        internal static void AddRockSection(Transform parent, string name, Material material, int layer, List<Renderer> renderers, params (Mesh Mesh, float ToMetres)[] levels)
        {
            var section = new GameObject(name) { layer = layer };
            section.transform.SetParent(parent, false);
            var lods = new List<LOD>();
            var reaches = new List<float>();
            foreach (var (mesh, metres) in levels)
            {
                if (mesh == null || mesh.vertexCount == 0) continue;
                var renderer = AddTalusRenderer(section.transform, $"LOD{lods.Count}", mesh, material, lods.Count == 0 ? ShadowCastingMode.On : ShadowCastingMode.Off, layer);
                lods.Add(new LOD(0.5f / (lods.Count + 1), new[] { renderer }) { fadeTransitionWidth = TALUS_FADE_WIDTH });
                reaches.Add(metres);
                renderers.Add(renderer);
            }
            var group = section.AddComponent<LODGroup>();
            group.fadeMode = LODFadeMode.CrossFade;
            group.animateCrossFading = false;
            // Bounds come from the LOD renderers, so set them once, measure, then set the real transition heights.
            group.SetLODs(lods.ToArray());
            group.RecalculateBounds();
            for (var i = 0; i < lods.Count; i++)
            {
                var lod = lods[i];
                // Each must be lower than the one before it.
                lod.screenRelativeTransitionHeight = Mathf.Min(TalusScreenHeight(group.size, reaches[i]), i > 0 ? 0.95f * lods[i - 1].screenRelativeTransitionHeight : 1f);
                lods[i] = lod;
            }
            group.SetLODs(lods.ToArray());
        }

        private static Renderer AddTalusRenderer(Transform section, string name, Mesh mesh, Material material, ShadowCastingMode shadows, int layer)
        {
            var lodObject = new GameObject(name) { layer = layer };
            lodObject.transform.SetParent(section, false);
            lodObject.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = lodObject.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = shadows;
            return renderer;
        }

        // The LODGroup screen height at which a group of this size is the given distance away, at TALUS_REFERENCE_FOV and
        // LOD Bias 1 (a higher LOD Bias in Quality settings draws further).
        private static float TalusScreenHeight(float size, float metres) =>
            Mathf.Min(0.99f, size * 0.5f / (metres * Mathf.Tan(TALUS_REFERENCE_FOV * 0.5f * Mathf.Deg2Rad)));

        // A painted tile gets the array material and its maps; a tile without a bake stays on the default material and draws grey.
        private void ApplyPaint(GameObject terrainObject, Terrain terrain, Pending tile, string dataPath, Renderer cliffs, Renderer[] talus)
        {
            var paintComponent = terrainObject.GetComponent<TerrainTilePaint>();
            if (!tile.Painted)
            {
                if (terrainObject.TryGetComponent<TerrainGrassRenderer>(out var oldGrass)) UnityEngine.Object.DestroyImmediate(oldGrass);
                if (terrainObject.TryGetComponent<TerrainStoneRenderer>(out var oldStones)) UnityEngine.Object.DestroyImmediate(oldStones);
                if (paintComponent != null) UnityEngine.Object.DestroyImmediate(paintComponent);
                terrain.materialTemplate = null;
                return;
            }
            Texture2D fields = null, ids = null, form = null;
            foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(dataPath))
                if (asset is Texture2D texture)
                {
                    if (texture.name == FIELDS_NAME) fields = texture;
                    else if (texture.name == IDS_NAME) ids = texture;
                    else if (texture.name == FORM_NAME) form = texture;
                }
            if (paintComponent == null) paintComponent = terrainObject.AddComponent<TerrainTilePaint>();
            terrain.materialTemplate = AssetDatabase.LoadAssetAtPath<Material>(MATERIAL_PATH);
            terrain.basemapDistance = BASEMAP_DISTANCE;

            var spacing = _paint.Data.Spacing;
            float minX = tile.X * (float)CHUNK_METRES - CHUNK_METRES / 2f, minZ = tile.Y * (float)CHUNK_METRES - CHUNK_METRES / 2f;
            paintComponent.EditorAssign(fields, ids,
                new Vector4(minX, minZ, spacing, _paint.Data.FieldSide),
                new Vector4(minX - ID_MAP_MARGIN_METRES, minZ - ID_MAP_MARGIN_METRES, TerrainRuleBake.ID_SPACING, ID_MAP_SIDE),
                AssetDatabase.LoadAssetAtPath<TerrainPaintTables>(TABLES_PATH));
            var terrainData = AssetDatabase.LoadAssetAtPath<TerrainData>(dataPath);
            TerrainTileMaps.TryGetControl(terrainData, out var control, out var weights);
            TerrainTileMaps.TryGetCover(terrainData, out var cover);
            paintComponent.EditorAssignControl(control, weights, cover);
            paintComponent.EditorAssignForm(form);
            paintComponent.EditorAssignCliffs(cliffs);
            paintComponent.EditorAssignTalus(talus);
            paintComponent.Rebind();

            if (!terrainObject.TryGetComponent<TerrainGrassRenderer>(out var grass)) grass = terrainObject.AddComponent<TerrainGrassRenderer>();
            grass.EditorAssign(AssetDatabase.LoadAssetAtPath<ComputeShader>(GRASS_COMPUTE_PATH),
                AssetDatabase.LoadAssetAtPath<Material>(GRASS_MATERIAL_PATH));

            if (!terrainObject.TryGetComponent<TerrainStoneRenderer>(out var stones)) stones = terrainObject.AddComponent<TerrainStoneRenderer>();
            stones.EditorAssign(AssetDatabase.LoadAssetAtPath<ComputeShader>(STONE_COMPUTE_PATH),
                AssetDatabase.LoadAssetAtPath<Shader>(STONE_SHADER_PATH));
        }

        private void SaveManifest()
        {
            _manifest.version = EXPORT_VERSION;
            _manifest.spacing = _spacing;
            _manifest.heightMin = HeightMin;
            _manifest.heightMax = HeightMax;
            _manifest.hasSeaLevel = true;
            _manifest.seaLevel = _grid.Input.Input.Input.Applied.Sea;
            File.WriteAllText(MANIFEST_PATH, JsonUtility.ToJson(_manifest, true));
        }

        // Runs after the scene batch so every written scene has its GUID; returns the stale entries removed.
        private static int RegisterAddressables(List<Pending> tiles)
        {
            if (tiles.Count == 0) return 0;
            var settings = AddressableAssetSettingsDefaultObject.Settings
                ?? throw new InvalidOperationException("The Addressables settings are not set up.");
            var group = settings.FindGroup(ADDRESSABLE_GROUP)
                ?? throw new InvalidOperationException($"The Addressables group '{ADDRESSABLE_GROUP}' does not exist.");
            var byAddress = new Dictionary<string, List<AddressableAssetEntry>>();
            foreach (var other in settings.groups)
            {
                if (other == null) continue;
                foreach (var existing in other.entries)
                {
                    if (!byAddress.TryGetValue(existing.address, out var list)) byAddress[existing.address] = list = new List<AddressableAssetEntry>();
                    list.Add(existing);
                }
            }
            var removed = 0;
            foreach (var tile in tiles)
            {
                var guid = AssetDatabase.AssetPathToGUID(ScenePath(tile.X, tile.Y));
                if (string.IsNullOrEmpty(guid)) continue;
                var address = $"World_{tile.X}_{tile.Y}";
                settings.CreateOrMoveEntry(guid, group, false, false).SetAddress(address, false);
                if (!byAddress.TryGetValue(address, out var duplicates)) continue;
                foreach (var duplicate in duplicates)
                    if (duplicate.guid != guid && settings.RemoveAssetEntry(duplicate.guid, false)) removed++;
            }
            settings.SetDirty(AddressableAssetSettings.ModificationEvent.BatchModification, null, true, true);
            return removed;
        }

        private static void EnsureFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path)) return;
            var parent = Path.GetDirectoryName(path).Replace('\\', '/');
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
        }
    }
}
