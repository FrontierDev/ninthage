using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Unity.Collections;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using Game.Client.Rendering;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// Bakes the far height pyramid the far terrain (Game.Client.Rendering.FarTerrain) draws: LEVELS levels of square tiles,
    /// each 257 x 257 16-bit samples. A level 0 tile is 1024 m (4 x 4 chunks) at 4 m spacing; each level up doubles the tile
    /// and the spacing, to 131 km at 512 m. Level 0 samples are the heights of the chunks' TerrainData assets themselves, so
    /// manual edits, roads and lakes are in them, and chunks with no TerrainData (open sea) read as sea level. Each sample of
    /// a higher level is a tent mean of the 3 x 3 samples of the level below round it, lifted halfway toward their highest,
    /// so coarse levels keep summits; two tiles compute a shared edge from the same samples, so they agree exactly. The far
    /// terrain needs only about 3 x 3 tiles per level at once (about 10 MB), however far it draws. Beside each height tile
    /// is a colour tile, FarColour_*.png (256 x 256, one texel per cell, BC1 so 32 KB): at level 0 each texel is the mean
    /// over its 4 x 4 metres of the tile's painted colour (every paint material's mean albedo, weighted as the Control and
    /// Weights maps weigh it, shaded by the form map as the terrain shader shades it); each level up averages 2 x 2 texels.
    /// For far mountain shadows, every tile of levels 3 (32 m) and 5 (128 m) also has a horizon tile, FarHorizon_*.bytes:
    /// for each cell, the angle above the horizontal of the highest ground seen in each of 16 compass directions, searched
    /// out to 10 km (level 3) and 40 km (level 5) over the height pyramid. The far terrain shader compares the sun's
    /// elevation with it, one lookup per pixel. The files, an index of them and the far terrain material go in the
    /// Addressables group World_Far, packed in bundles of 8 x 8 tiles.
    /// </summary>
    internal static class FarTerrainBake
    {
        internal const string FOLDER = "Assets/Generated/FarTerrain";
        internal const string MANIFEST_PATH = FOLDER + "/FarTerrain.manifest.json";
        internal const string INDEX_PATH = FOLDER + "/FarTerrain.index.bytes";
        internal const string MATERIAL_PATH = FOLDER + "/FarTerrain.mat";
        internal const string SHADER_NAME = "Ninth Age/Far Terrain";
        internal const string GROUP = "World_Far";
        internal const string INDEX_ADDRESS = "FarTerrain/Index";        // Game.Client.Rendering.FarTerrain reads these three
        internal const string MATERIAL_ADDRESS = "FarTerrain/Material";
        internal const string TILE_ADDRESS = "FarTerrain/H_{0}_{1}_{2}"; // level, tile x, tile y
        internal const string COLOUR_ADDRESS = "FarTerrain/C_{0}_{1}_{2}";
        internal const string COLOUR_PREFIX = "FarColour_";
        internal const string HORIZON_ADDRESS = "FarTerrain/S_{0}_{1}_{2}";
        internal const int HORIZON_MAGIC = 0x524F4846;  // "FHOR"
        internal const int DIRECTIONS = 16;             // compass directions, 22.5 degrees apart, clockwise from +Z
        internal static readonly int[] HORIZON_LEVELS = { 3, 5 };
        private static readonly float[] HORIZON_REACH = { 10000f, 40000f };   // metres searched, per horizon level
        private const float HORIZON_STEP_GROWTH = 0.04f;   // each step is this share of the distance so far, at least one cell
        private const float HORIZON_EYE = 2f;              // metres above the ground the angle is measured from
        private const string AVERAGE_SHADER_PATH = "Assets/Shaders/WorldEditorV2TerrainPaintPreview.compute";   // its AverageColours kernel
        internal const int VERSION = 4;
        internal const int LEVELS = 8;
        internal const int BASE_CELL_METRES = 4;
        internal const int TILE_CELLS = 256;
        internal const int SAMPLES = TILE_CELLS + 1;
        internal const int TILE_CHUNKS = TILE_CELLS * BASE_CELL_METRES / TerrainChunkExport.CHUNK_METRES;   // 4
        internal const int TILE_MAGIC = 0x54524146;   // "FART"
        internal const int INDEX_MAGIC = 0x58444946;  // "FIDX"
        private const int HEADER_BYTES = 5 * sizeof(int);
        private const int CHUNK_CELLS = TerrainChunkExport.CHUNK_METRES / BASE_CELL_METRES;   // 64
        private const float PEAK_SHARE = 0.5f;
        private const int REGION_TILES = 8;           // tiles per bundle side
        private const int CACHE_LIMIT = 256;
        private const int MANIFEST_SAVE_INTERVAL = 16;
        private const int COLOUR_CACHE_LIMIT = 64;
        // The terrain shader's form shading (NAApplyForm in TerrainArraySurface.hlsl), without the streaks and strata.
        private const float FORM_CAVITY_DARK = 0.70f, FORM_EDGE_LIGHT = 0.12f, FORM_GULLY_DARK = 0.80f, FORM_SPUR_LIGHT = 0.08f;
        private static readonly Vector3 SEA_COLOUR = new Vector3(0.020f, 0.045f, 0.060f);       // linear; where there is no chunk
        private static readonly Vector3 UNPAINTED_COLOUR = new Vector3(0.11f, 0.14f, 0.06f);    // linear; a chunk with no Control map
        // Cliff rock (CliffArray.shader): under the cliff mesh, ground steeper than NA_CLIFF_ROCK_NONE_COS wears the local
        // Rock face material instead of the painted ground beneath the mesh, all of it at NA_CLIFF_ROCK_FULL_COS.
        private const string COLOUR_RULES = "cliff rock 1";   // changes every colour tile's key when the colour rules change
        // Changes every tile's key when the height rules change: the cliff meshes stand proud of the terrain (their buttresses
        // are pushed out up to Relief metres), so the far heights take the higher of the two.
        private const string HEIGHT_RULES = "cliff heights 1";
        private const float CLIFF_ROCK_FULL_COS = 0.55f, CLIFF_ROCK_NONE_COS = 0.8f;
        private const float CLIFF_ROCK_TONE = 0.92f;          // the rock path's mean mottling and self-shadow (RockSurface.hlsl)
        private static readonly int RELIEF_ID = Shader.PropertyToID("_RockRelief");
        private const string IDS_MAP_NAME = "IDs";            // TerrainChunkExport's per-tile id map: RGBAFloat, side 33
        private const int IDS_SIDE = 33, IDS_MARGIN_METRES = 128;

        [Serializable]
        private sealed class Entry
        {
            public int level;
            public int x;
            public int y;
            public string key;
        }

        [Serializable]
        private sealed class Manifest
        {
            public List<Entry> tiles = new List<Entry>();
        }

        private static readonly Dictionary<(int, int), float[]> _chunks = new Dictionary<(int, int), float[]>();
        private static readonly Dictionary<(int, int, int), ushort[]> _tiles = new Dictionary<(int, int, int), ushort[]>();
        private static readonly Dictionary<(int, int, int), Vector3[]> _colours = new Dictionary<(int, int, int), Vector3[]>();
        private static readonly Dictionary<(int, int), Vector3[]> _paints = new Dictionary<(int, int), Vector3[]>();
        private static float _heightMin, _heightRange = 1f;
        private static uint[] _rockTable;
        private static Vector3[] _materialColours = Array.Empty<Vector3>();

        private sealed class ColourImport : AssetPostprocessor
        {
            // Colour tiles import as 256 x 256 BC1 without mipmaps, sRGB, not readable: the far terrain copies them
            // block for block into its colour textures.
            private void OnPreprocessTexture()
            {
                if (!assetPath.StartsWith(FOLDER + "/" + COLOUR_PREFIX, StringComparison.Ordinal)) return;
                var importer = (TextureImporter)assetImporter;
                importer.textureType = TextureImporterType.Default;
                importer.sRGBTexture = true;
                importer.mipmapEnabled = false;
                importer.isReadable = false;
                importer.npotScale = TextureImporterNPOTScale.None;
                importer.wrapMode = TextureWrapMode.Clamp;
                importer.filterMode = FilterMode.Bilinear;
                importer.alphaSource = TextureImporterAlphaSource.None;
                importer.maxTextureSize = TILE_CELLS;
                importer.textureCompression = TextureImporterCompression.Compressed;
                importer.crunchedCompression = false;
                importer.SetPlatformTextureSettings(new TextureImporterPlatformSettings
                {
                    name = "Standalone",
                    overridden = true,
                    maxTextureSize = TILE_CELLS,
                    format = TextureImporterFormat.DXT1,
                    textureCompression = TextureImporterCompression.Compressed
                });
            }
        }

        [MenuItem("Window/Terrain Far/Bake Far Heights")]
        private static void BakeMenu() => Debug.Log(Bake(false));

        [MenuItem("Window/Terrain Far/Rebake All Far Heights")]
        private static void RebakeMenu() => Debug.Log(Bake(true));

        [MenuItem("Window/Terrain Far/Check Far Height Seams")]
        private static void CheckMenu() => Debug.Log(CheckSeams());

        internal static string FilePath(int level, int tx, int ty) => $"{FOLDER}/FarHeights_{level}_{tx}_{ty}.bytes";
        internal static string ColourPath(int level, int tx, int ty) => $"{FOLDER}/{COLOUR_PREFIX}{level}_{tx}_{ty}.png";
        internal static string HorizonPath(int level, int tx, int ty) => $"{FOLDER}/FarHorizon_{level}_{tx}_{ty}.bytes";

        /// <summary>Bakes every tile whose inputs changed (or all of them with force), then the index and the Addressables
        /// entries. Returns a one-line report.</summary>
        internal static string Bake(bool force)
        {
            if (!TerrainChunkExport.TryReadHeightRange(out var heightMin, out var heightRange))
                return "Far heights: there is no terrain export yet.";
            var seaLevel = TerrainChunkExport.ReadSeaLevel();
            if (float.IsNaN(seaLevel)) seaLevel = heightMin;
            var sea = Quantise(seaLevel, heightMin, heightRange);
            var paletteKey = ReadMaterialColours() + "/" + COLOUR_RULES + "/" + HEIGHT_RULES;
            _heightMin = heightMin;
            _heightRange = heightRange;
            var tables = AssetDatabase.LoadAssetAtPath<TerrainPaintTables>(TerrainChunkExport.TABLES_PATH);
            _rockTable = tables != null ? tables.RockTable : null;

            // Level 0 tiles hold an exported chunk; each level above holds the parents of the level below.
            var levels = new List<(int, int)>[LEVELS];
            levels[0] = new List<(int, int)>();
            var seen = new HashSet<(int, int)>();
            foreach (var chunk in TerrainChunkExport.ReadExportedHashes().Keys)
            {
                var tile = (FloorDiv(chunk.Item1, TILE_CHUNKS), FloorDiv(chunk.Item2, TILE_CHUNKS));
                if (seen.Add(tile)) levels[0].Add(tile);
            }
            if (levels[0].Count == 0) return "Far heights: the export holds no tiles.";
            for (var level = 1; level < LEVELS; level++)
            {
                seen.Clear();
                levels[level] = new List<(int, int)>();
                foreach (var (x, y) in levels[level - 1])
                {
                    var parent = (FloorDiv(x, 2), FloorDiv(y, 2));
                    if (seen.Add(parent)) levels[level].Add(parent);
                }
            }
            foreach (var list in levels) list.Sort();

            Directory.CreateDirectory(FOLDER);
            RemoveVersionOneFiles();
            var manifest = File.Exists(MANIFEST_PATH) ? JsonUtility.FromJson<Manifest>(File.ReadAllText(MANIFEST_PATH)) : new Manifest();
            var entries = new Dictionary<(int, int, int), Entry>();
            foreach (var entry in manifest.tiles) entries[(entry.level, entry.x, entry.y)] = entry;

            int baked = 0, unchanged = 0, total = 0, done = 0;
            foreach (var list in levels) total += list.Count;
            var cancelled = false;
            try
            {
                for (var level = 0; level < LEVELS && !cancelled; level++)
                    foreach (var (tx, ty) in levels[level])
                    {
                        if (EditorUtility.DisplayCancelableProgressBar("Far heights", $"Level {level} tile {tx}, {ty}  ({done + 1} of {total})", (float)done / total))
                        {
                            cancelled = true;
                            break;
                        }
                        done++;
                        var key = InputKey(level, tx, ty, heightMin, heightRange, seaLevel, paletteKey, entries);
                        if (!entries.TryGetValue((level, tx, ty), out var recorded))
                        {
                            recorded = new Entry { level = level, x = tx, y = ty };
                            entries[(level, tx, ty)] = recorded;
                            manifest.tiles.Add(recorded);
                        }
                        if (!force && recorded.key == key && File.Exists(FilePath(level, tx, ty)) && File.Exists(ColourPath(level, tx, ty)))
                        {
                            unchanged++;
                            continue;
                        }
                        var samples = level == 0 ? BakeBase(tx, ty, heightMin, heightRange, sea) : BakeUp(level, tx, ty, sea);
                        WriteTile(level, tx, ty, samples);
                        _tiles[(level, tx, ty)] = samples;
                        var colours = level == 0 ? ColourBase(tx, ty) : ColourUp(level, tx, ty);
                        WriteColour(level, tx, ty, colours);
                        if (_colours.Count >= COLOUR_CACHE_LIMIT) _colours.Clear();
                        _colours[(level, tx, ty)] = colours;
                        recorded.key = key;
                        baked++;
                        if (baked % MANIFEST_SAVE_INTERVAL == 0) File.WriteAllText(MANIFEST_PATH, JsonUtility.ToJson(manifest));
                    }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
                File.WriteAllText(MANIFEST_PATH, JsonUtility.ToJson(manifest));
                _chunks.Clear();
                _tiles.Clear();
                _colours.Clear();
                _paints.Clear();
            }
            var horizons = 0;
            if (!cancelled) horizons = BakeHorizons(levels, entries, force, ref cancelled);
            if (cancelled) return $"Far heights: {baked} tile(s) baked, {unchanged} unchanged, cancelled (index and Addressables not updated).";

            WriteIndex(levels, heightMin, heightRange, seaLevel);
            AssetDatabase.Refresh();
            var material = EnsureMaterial();
            var registered = Register(levels);
            return $"Far heights: {baked} tile(s) baked, {unchanged} unchanged, {horizons} horizon tile(s) baked, {registered} in Addressables group {GROUP}"
                + (material ? "." : $". The shader '{SHADER_NAME}' is missing, so there is no far terrain material yet.");
        }

        /// <summary>Compares the samples two neighbouring tiles share (the last column or row of one, the first of the
        /// other), at every level. Returns a report.</summary>
        internal static string CheckSeams()
        {
            if (!File.Exists(MANIFEST_PATH)) return "Far heights: nothing is baked yet.";
            var manifest = JsonUtility.FromJson<Manifest>(File.ReadAllText(MANIFEST_PATH));
            var worst = new int[LEVELS];
            var pairs = 0;
            foreach (var entry in manifest.tiles)
            {
                var own = ReadTile(entry.level, entry.x, entry.y);
                if (own == null) continue;
                var east = ReadTile(entry.level, entry.x + 1, entry.y);
                var north = ReadTile(entry.level, entry.x, entry.y + 1);
                if (east != null) pairs++;
                if (north != null) pairs++;
                for (var k = 0; k < SAMPLES; k++)
                {
                    if (east != null)
                        worst[entry.level] = Mathf.Max(worst[entry.level], Mathf.Abs(own[k * SAMPLES + TILE_CELLS] - east[k * SAMPLES]));
                    if (north != null)
                        worst[entry.level] = Mathf.Max(worst[entry.level], Mathf.Abs(own[TILE_CELLS * SAMPLES + k] - north[k]));
                }
            }
            var report = $"Far heights seams: {pairs} shared edge(s) compared; largest difference per level in 16-bit steps (level 0 = 4 m cells): {string.Join(", ", worst)}.";
            var ok = true;
            foreach (var step in worst) ok &= step == 0;
            return report + (ok ? " All edges match." : " SOME EDGES DISAGREE.");
        }

        // VERSION 1 wrote one file per super-tile, FarHeights_<sx>_<sy>.bytes, holding every level; those are deleted.
        private static void RemoveVersionOneFiles()
        {
            foreach (var path in Directory.GetFiles(FOLDER, "FarHeights_*.bytes"))
                if (Path.GetFileNameWithoutExtension(path).Split('_').Length == 3)
                    AssetDatabase.DeleteAsset(path.Replace('\\', '/'));
        }

        private static ushort Quantise(float height, float heightMin, float heightRange) =>
            (ushort)Mathf.Clamp(Mathf.RoundToInt((height - heightMin) / heightRange * ushort.MaxValue), 0, ushort.MaxValue);

        private static int FloorDiv(int value, int divisor) => value >= 0 ? value / divisor : -((-value + divisor - 1) / divisor);

        // Everything a tile's samples depend on. Level 0: the 5 x 5 chunks it reads (its own 4 x 4 and the next row and
        // column, for its last samples). Higher levels: the keys of the 4 x 4 tiles below it whose samples its filter reads.
        private static string InputKey(int level, int tx, int ty, float heightMin, float heightRange, float seaLevel, string paletteKey,
            Dictionary<(int, int, int), Entry> entries)
        {
            var hash = new Hash128();
            hash.Append(VERSION);
            hash.Append(paletteKey);
            hash.Append(level);
            hash.Append(heightMin);
            hash.Append(heightRange);
            hash.Append(seaLevel);
            if (level == 0)
            {
                for (var cy = TILE_CHUNKS * ty; cy <= TILE_CHUNKS * (ty + 1); cy++)
                    for (var cx = TILE_CHUNKS * tx; cx <= TILE_CHUNKS * (tx + 1); cx++)
                    {
                        var path = TerrainChunkExport.DataPath(cx, cy);
                        hash.Append(File.Exists(path) ? AssetDatabase.GetAssetDependencyHash(path).ToString() : "-");
                    }
                return hash.ToString();
            }
            for (var y = 2 * ty - 1; y <= 2 * ty + 2; y++)
                for (var x = 2 * tx - 1; x <= 2 * tx + 2; x++)
                    hash.Append(entries.TryGetValue((level - 1, x, y), out var below) && below.key != null ? below.key : "-");
            return hash.ToString();
        }

        // A level 0 tile from the chunks' heights: sample (i, k) is world (1024 tx - 128 + 4 i, 1024 ty - 128 + 4 k).
        private static ushort[] BakeBase(int tx, int ty, float heightMin, float heightRange, ushort sea)
        {
            var samples = new ushort[SAMPLES * SAMPLES];
            for (var k = 0; k < SAMPLES; k++)
                for (var i = 0; i < SAMPLES; i++)
                {
                    int gx = tx * TILE_CELLS + i, gz = ty * TILE_CELLS + k;
                    int cx = FloorDiv(gx, CHUNK_CELLS), cz = FloorDiv(gz, CHUNK_CELLS);
                    var chunk = ReadChunk(cx, cz, heightMin, heightRange);
                    samples[k * SAMPLES + i] = chunk == null
                        ? sea
                        : Quantise(chunk[(gz - cz * CHUNK_CELLS) * CHUNK_CELLS + gx - cx * CHUNK_CELLS], heightMin, heightRange);
                }
            return samples;
        }

        // A tile of level >= 1 from the level below: sample (i, k) filters the 3 x 3 samples below round global sample
        // (2 (256 tx + i), 2 (256 ty + k)), reading neighbouring tiles where it crosses an edge (sea where there is none).
        private static ushort[] BakeUp(int level, int tx, int ty, ushort sea)
        {
            var samples = new ushort[SAMPLES * SAMPLES];
            for (var k = 0; k < SAMPLES; k++)
                for (var i = 0; i < SAMPLES; i++)
                {
                    int gx = 2 * (tx * TILE_CELLS + i), gz = 2 * (ty * TILE_CELLS + k);
                    float sum = 0f, peak = 0f;
                    for (var dz = -1; dz <= 1; dz++)
                        for (var dx = -1; dx <= 1; dx++)
                        {
                            float value = Below(level - 1, gx + dx, gz + dz, sea);
                            sum += value * (2 - Mathf.Abs(dx)) * (2 - Mathf.Abs(dz));
                            peak = Mathf.Max(peak, value);
                        }
                    var mean = sum / 16f;
                    samples[k * SAMPLES + i] = (ushort)Mathf.Clamp(Mathf.RoundToInt(mean + PEAK_SHARE * Mathf.Max(0f, peak - mean)), 0, ushort.MaxValue);
                }
            return samples;
        }

        // Global sample (gx, gz) of a level: from the tile that owns it (samples 0..255 of each tile), or sea.
        private static ushort Below(int level, int gx, int gz, ushort sea)
        {
            int tx = FloorDiv(gx, TILE_CELLS), tz = FloorDiv(gz, TILE_CELLS);
            var tile = Tile(level, tx, tz);
            return tile == null ? sea : tile[(gz - tz * TILE_CELLS) * SAMPLES + gx - tx * TILE_CELLS];
        }

        private static ushort[] Tile(int level, int tx, int ty)
        {
            if (_tiles.TryGetValue((level, tx, ty), out var cached)) return cached;
            if (_tiles.Count >= CACHE_LIMIT) _tiles.Clear();
            var tile = ReadTile(level, tx, ty);
            _tiles[(level, tx, ty)] = tile;
            return tile;
        }

        // A chunk's heights in metres at 4 m spacing (64 x 64, row = Z), or null when the chunk has no TerrainData. Where the
        // chunk's cliff mesh stands over a sample, the sample is the mesh's top there (RaiseToCliffs).
        private static float[] ReadChunk(int x, int y, float heightMin, float heightRange)
        {
            if (_chunks.TryGetValue((x, y), out var cached)) return cached;
            if (_chunks.Count >= CACHE_LIMIT)
            {
                _chunks.Clear();
                EditorUtility.UnloadUnusedAssetsImmediate();
            }
            float[] samples = null;
            var data = AssetDatabase.LoadAssetAtPath<TerrainData>(TerrainChunkExport.DataPath(x, y));
            if (data != null)
            {
                const int R = TerrainChunkExport.HEIGHTMAP_RESOLUTION;
                var heights = data.GetHeights(0, 0, R, R);
                samples = new float[CHUNK_CELLS * CHUNK_CELLS];
                for (var v = 0; v < CHUNK_CELLS; v++)
                    for (var u = 0; u < CHUNK_CELLS; u++)
                        samples[v * CHUNK_CELLS + u] = heightMin + heights[v * BASE_CELL_METRES, u * BASE_CELL_METRES] * heightRange;
                RaiseToCliffs(samples, TerrainChunkExport.DataPath(x, y), heightMin);
            }
            _chunks[(x, y)] = samples;
            return samples;
        }

        // Raises each 4 m sample under the chunk's cliff mesh to the mesh's highest surface over it. The mesh is in the terrain
        // root's space: x, z from the chunk's corner, y above heightMin (TerrainChunkExport places the root at HeightMin).
        private static void RaiseToCliffs(float[] samples, string dataPath, float heightMin)
        {
            Mesh mesh = null;
            foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(dataPath))
                if (asset is Mesh found && found.name == TerrainTileCliffs.MESH_NAME) mesh = found;
            if (mesh == null || mesh.vertexCount == 0) return;
            using var meshes = Mesh.AcquireReadOnlyMeshData(mesh);
            var meshData = meshes[0];
            var vertices = new NativeArray<Vector3>(meshData.vertexCount, Allocator.Temp);
            meshData.GetVertices(vertices);
            for (var sub = 0; sub < meshData.subMeshCount; sub++)
            {
                var indices = new NativeArray<int>(meshData.GetSubMesh(sub).indexCount, Allocator.Temp);
                meshData.GetIndices(indices, sub);
                for (var t = 0; t + 2 < indices.Length; t += 3)
                    RaiseUnder(samples, vertices[indices[t]], vertices[indices[t + 1]], vertices[indices[t + 2]], heightMin);
                indices.Dispose();
            }
            vertices.Dispose();
        }

        // Raises the samples a triangle covers in plan to its height there (barycentric). Triangles seen edge-on from above
        // (skirts, vertical faces) cover no sample and are skipped.
        private static void RaiseUnder(float[] samples, Vector3 a, Vector3 b, Vector3 c, float heightMin)
        {
            var area = (b.x - a.x) * (c.z - a.z) - (c.x - a.x) * (b.z - a.z);
            if (Mathf.Abs(area) < 1e-6f) return;
            int u0 = Mathf.Max(0, Mathf.CeilToInt(Mathf.Min(a.x, Mathf.Min(b.x, c.x)) / BASE_CELL_METRES));
            int u1 = Mathf.Min(CHUNK_CELLS - 1, Mathf.FloorToInt(Mathf.Max(a.x, Mathf.Max(b.x, c.x)) / BASE_CELL_METRES));
            int v0 = Mathf.Max(0, Mathf.CeilToInt(Mathf.Min(a.z, Mathf.Min(b.z, c.z)) / BASE_CELL_METRES));
            int v1 = Mathf.Min(CHUNK_CELLS - 1, Mathf.FloorToInt(Mathf.Max(a.z, Mathf.Max(b.z, c.z)) / BASE_CELL_METRES));
            for (var v = v0; v <= v1; v++)
                for (var u = u0; u <= u1; u++)
                {
                    float px = u * BASE_CELL_METRES, pz = v * BASE_CELL_METRES;
                    var wa = ((b.x - px) * (c.z - pz) - (c.x - px) * (b.z - pz)) / area;
                    var wb = ((c.x - px) * (a.z - pz) - (a.x - px) * (c.z - pz)) / area;
                    var wc = 1f - wa - wb;
                    if (wa < -1e-4f || wb < -1e-4f || wc < -1e-4f) continue;
                    var y = heightMin + wa * a.y + wb * b.y + wc * c.y;
                    var i = v * CHUNK_CELLS + u;
                    if (y > samples[i]) samples[i] = y;
                }
        }

        // The horizon tiles whose height tiles (theirs and the 5 x 5 round them, which their search reaches) changed, or
        // all of them with force. Returns how many were baked.
        private static int BakeHorizons(List<(int, int)>[] levels, Dictionary<(int, int, int), Entry> entries, bool force, ref bool cancelled)
        {
            var baked = 0;
            var horizonKeys = File.Exists(HorizonKeysPath) ? JsonUtility.FromJson<Manifest>(File.ReadAllText(HorizonKeysPath)) : new Manifest();
            var recorded = new Dictionary<(int, int, int), Entry>();
            foreach (var entry in horizonKeys.tiles) recorded[(entry.level, entry.x, entry.y)] = entry;
            try
            {
                for (var h = 0; h < HORIZON_LEVELS.Length && !cancelled; h++)
                {
                    var level = HORIZON_LEVELS[h];
                    var list = levels[level];
                    for (var n = 0; n < list.Count; n++)
                    {
                        var (tx, ty) = list[n];
                        if (EditorUtility.DisplayCancelableProgressBar("Far horizons", $"Level {level} tile {tx}, {ty}  ({n + 1} of {list.Count})", (float)n / list.Count))
                        {
                            cancelled = true;
                            break;
                        }
                        var hash = new Hash128();
                        hash.Append(VERSION);
                        hash.Append(HORIZON_REACH[h]);
                        for (var y = ty - 2; y <= ty + 2; y++)
                            for (var x = tx - 2; x <= tx + 2; x++)
                                hash.Append(entries.TryGetValue((level, x, y), out var below) && below.key != null ? below.key : "-");
                        var key = hash.ToString();
                        if (!recorded.TryGetValue((level, tx, ty), out var entry))
                        {
                            entry = new Entry { level = level, x = tx, y = ty };
                            recorded[(level, tx, ty)] = entry;
                            horizonKeys.tiles.Add(entry);
                        }
                        if (!force && entry.key == key && File.Exists(HorizonPath(level, tx, ty))) continue;
                        WriteHorizon(level, tx, ty, HORIZON_REACH[h]);
                        entry.key = key;
                        baked++;
                    }
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
                File.WriteAllText(HorizonKeysPath, JsonUtility.ToJson(horizonKeys));
                _tiles.Clear();
            }
            return baked;
        }

        private static string HorizonKeysPath => FOLDER + "/FarHorizon.manifest.json";

        // One horizon tile: for the centre of each of its 256 x 256 cells, the highest angle (degrees above the horizontal,
        // at least 0) at which ground is seen in each of DIRECTIONS directions, out to reach metres, marching the same
        // level's heights with steps that grow with distance. Stored as sqrt(angle / 90) in a byte, so low angles, where
        // the sun sets, keep the finest steps. Layout: header (HORIZON_MAGIC, VERSION, level, tx, ty), then 4 slices of
        // 256 x 256 RGBA bytes, slice s holding directions 4s..4s+3, row = Z.
        private static void WriteHorizon(int level, int tx, int ty, float reach)
        {
            // Every height tile the search can reach, read before the threads start (they only read the dictionary).
            float cell = BASE_CELL_METRES << level, tileMetres = cell * TILE_CELLS;
            var span = Mathf.CeilToInt(reach / tileMetres);
            var heights = new Dictionary<(int, int), ushort[]>();
            for (var y = ty - span; y <= ty + span; y++)
                for (var x = tx - span; x <= tx + span; x++)
                {
                    var tile = ReadTile(level, x, y);
                    if (tile != null) heights[(x, y)] = tile;
                }
            TerrainChunkExport.TryReadHeightRange(out var heightMin, out var heightRange);
            var seaLevel = TerrainChunkExport.ReadSeaLevel();
            if (float.IsNaN(seaLevel)) seaLevel = heightMin;
            var scale = heightRange / ushort.MaxValue;

            float Height(float wx, float wz)
            {
                float gx = (wx + 128f) / cell, gz = (wz + 128f) / cell;
                int ix = Mathf.FloorToInt(gx), iz = Mathf.FloorToInt(gz);
                int cx = FloorDiv(ix, TILE_CELLS), cz = FloorDiv(iz, TILE_CELLS);
                if (!heights.TryGetValue((cx, cz), out var tile)) return seaLevel;
                int i = ix - cx * TILE_CELLS, k = iz - cz * TILE_CELLS;
                float fx = gx - ix, fz = gz - iz;
                var a = Mathf.Lerp(tile[k * SAMPLES + i], tile[k * SAMPLES + i + 1], fx);
                var b = Mathf.Lerp(tile[(k + 1) * SAMPLES + i], tile[(k + 1) * SAMPLES + i + 1], fx);
                return heightMin + Mathf.Lerp(a, b, fz) * scale;
            }

            var directions = new Vector2[DIRECTIONS];
            for (var d = 0; d < DIRECTIONS; d++)
            {
                var angle = d * (2f * Mathf.PI / DIRECTIONS);
                directions[d] = new Vector2(Mathf.Sin(angle), Mathf.Cos(angle));
            }
            const int TEXELS = TILE_CELLS * TILE_CELLS;
            var bytes = new byte[HEADER_BYTES + 4 * TEXELS * 4];
            Buffer.BlockCopy(new[] { HORIZON_MAGIC, VERSION, level, tx, ty }, 0, bytes, 0, HEADER_BYTES);
            float originX = tx * tileMetres - 128f, originZ = ty * tileMetres - 128f;
            Parallel.For(0, TILE_CELLS, k =>
            {
                for (var i = 0; i < TILE_CELLS; i++)
                {
                    float px = originX + (i + 0.5f) * cell, pz = originZ + (k + 0.5f) * cell;
                    var eye = Height(px, pz) + HORIZON_EYE;
                    for (var d = 0; d < DIRECTIONS; d++)
                    {
                        var best = 0f;   // tangent of the highest angle
                        var distance = cell;
                        while (distance <= reach)
                        {
                            var rise = Height(px + directions[d].x * distance, pz + directions[d].y * distance) - eye;
                            best = Mathf.Max(best, rise / distance);
                            distance += Mathf.Max(cell, distance * HORIZON_STEP_GROWTH);
                        }
                        var degrees = Mathf.Atan(best) * Mathf.Rad2Deg;
                        bytes[HEADER_BYTES + ((d >> 2) * TEXELS + k * TILE_CELLS + i) * 4 + (d & 3)] =
                            (byte)Mathf.Clamp(Mathf.RoundToInt(Mathf.Sqrt(degrees / 90f) * 255f), 0, 255);
                    }
                }
            });
            File.WriteAllBytes(HorizonPath(level, tx, ty), bytes);
        }

        // Every paint material's mean albedo (linear), from the palette's albedo arrays at their smallest mip (the
        // AverageColours kernel the Texture Paint preview uses). Returns a key that changes when the palette does.
        private static string ReadMaterialColours()
        {
            _materialColours = Array.Empty<Vector3>();
            var tables = AssetDatabase.LoadAssetAtPath<TerrainPaintTables>(TerrainChunkExport.TABLES_PATH);
            var palette = tables != null ? tables.Palette : null;
            var shader = AssetDatabase.LoadAssetAtPath<ComputeShader>(AVERAGE_SHADER_PATH);
            if (palette == null || palette.AlbedoHeight == null || palette.MaterialCount == 0 || shader == null) return "no palette";
            var kernel = shader.FindKernel("AverageColours");
            using var buffer = new ComputeBuffer(palette.MaterialCount, 4 * sizeof(float));
            shader.SetTexture(kernel, "_AlbedoHeight", palette.AlbedoHeight);
            shader.SetBuffer(kernel, "_MaterialColoursOut", buffer);
            shader.SetInt("_MaterialCount", palette.MaterialCount);
            shader.Dispatch(kernel, (palette.MaterialCount + 63) / 64, 1, 1);
            var values = new Vector4[palette.MaterialCount];
            buffer.GetData(values);
            _materialColours = new Vector3[values.Length];
            for (var i = 0; i < values.Length; i++) _materialColours[i] = values[i];
            return palette.ContentHash;
        }

        // A chunk's painted colour at 1 m (256 x 256, row = Z, linear), or null when the chunk has no TerrainData. A chunk
        // without a Control map is UNPAINTED_COLOUR.
        private static Vector3[] ReadPaint(int x, int y)
        {
            if (_paints.TryGetValue((x, y), out var cached)) return cached;
            if (_paints.Count >= CACHE_LIMIT)
            {
                _paints.Clear();
                EditorUtility.UnloadUnusedAssetsImmediate();
            }
            Vector3[] colours = null;
            var data = AssetDatabase.LoadAssetAtPath<TerrainData>(TerrainChunkExport.DataPath(x, y));
            if (data != null)
            {
                const int R = TerrainChunkExport.HEIGHTMAP_RESOLUTION, S = TerrainChunkExport.CHUNK_METRES;
                colours = new Vector3[S * S];
                Texture2D form = null;
                foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(TerrainChunkExport.DataPath(x, y)))
                    if (asset is Texture2D texture && texture.name == TerrainChunkExport.FORM_NAME) form = texture;
                var formTexels = form != null && form.isReadable && form.width == R ? form.GetPixels32() : null;
                var rock = CliffRock(data, TerrainChunkExport.DataPath(x, y), out var rockColours);
                if (TerrainTileMaps.TryGetControl(data, out var control, out var weights) && control.isReadable && weights.isReadable
                    && control.width == R && weights.width == R)
                {
                    var ids = control.GetPixels32();
                    var shares = weights.GetPixels32();
                    for (var v = 0; v < S; v++)
                        for (var u = 0; u < S; u++)
                        {
                            var t = v * R + u;
                            var colour = Vector3.zero;
                            var total = 0f;
                            for (var c = 0; c < 3; c++)
                            {
                                int id = ids[t][c];
                                float share = shares[t][c];
                                if (id >= _materialColours.Length || share <= 0f) continue;
                                colour += _materialColours[id] * share;
                                total += share;
                            }
                            colour = total > 0f ? colour / total : UNPAINTED_COLOUR;
                            if (formTexels != null) colour *= FormShade(formTexels[t]);
                            if (rock != null && rock[v * S + u] > 0f) colour = Vector3.Lerp(colour, rockColours[v * S + u], rock[v * S + u]);
                            colours[v * S + u] = colour;
                        }
                }
                else
                    for (var i = 0; i < colours.Length; i++) colours[i] = UNPAINTED_COLOUR;
            }
            _paints[(x, y)] = colours;
            return colours;
        }

        // How much of each 1 m cell of a chunk the cliff shader draws as rock (0..1, row = Z), and that rock's colour, or null
        // when the chunk has no cliff mesh. A cell counts as under the mesh when a triangle's plan overlaps it: the mesh is cut
        // at 1 m, so its triangles are about a cell wide. How much is rock follows the ground's slope there, as in the shader.
        private static float[] CliffRock(TerrainData data, string dataPath, out Vector3[] colours)
        {
            colours = null;
            Mesh mesh = null;
            Texture2D ids = null;
            foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(dataPath))
            {
                if (asset is Mesh found && found.name == TerrainTileCliffs.MESH_NAME) mesh = found;
                else if (asset is Texture2D texture && texture.name == IDS_MAP_NAME) ids = texture;
            }
            if (mesh == null || mesh.vertexCount == 0 || ids == null || !ids.isReadable || ids.width != IDS_SIDE || _rockTable == null
                || _materialColours.Length == 0) return null;

            const int S = TerrainChunkExport.CHUNK_METRES;
            var covered = new bool[S * S];
            var any = false;
            using (var meshes = Mesh.AcquireReadOnlyMeshData(mesh))
            {
                var meshData = meshes[0];
                var vertices = new NativeArray<Vector3>(meshData.vertexCount, Allocator.Temp);
                meshData.GetVertices(vertices);
                for (var sub = 0; sub < meshData.subMeshCount; sub++)
                {
                    var indices = new NativeArray<int>(meshData.GetSubMesh(sub).indexCount, Allocator.Temp);
                    meshData.GetIndices(indices, sub);
                    for (var t = 0; t + 2 < indices.Length; t += 3)
                    {
                        Vector3 a = vertices[indices[t]], b = vertices[indices[t + 1]], c = vertices[indices[t + 2]];
                        int u0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(a.x, Mathf.Min(b.x, c.x))));
                        int u1 = Mathf.Min(S - 1, Mathf.FloorToInt(Mathf.Max(a.x, Mathf.Max(b.x, c.x))));
                        int v0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(a.z, Mathf.Min(b.z, c.z))));
                        int v1 = Mathf.Min(S - 1, Mathf.FloorToInt(Mathf.Max(a.z, Mathf.Max(b.z, c.z))));
                        for (var v = v0; v <= v1; v++)
                            for (var u = u0; u <= u1; u++)
                            {
                                covered[v * S + u] = true;
                                any = true;
                            }
                    }
                    indices.Dispose();
                }
                vertices.Dispose();
            }
            if (!any) return null;

            var idTexels = ids.GetPixels();
            var shares = new float[S * S];
            colours = new Vector3[S * S];
            for (var v = 0; v < S; v++)
                for (var u = 0; u < S; u++)
                {
                    var i = v * S + u;
                    if (!covered[i]) continue;
                    float nu = (u + 0.5f) / S, nv = (v + 0.5f) / S;
                    var up = Mathf.Cos(data.GetSteepness(nu, nv) * Mathf.Deg2Rad);
                    var share = 1f - Smooth(CLIFF_ROCK_FULL_COS, CLIFF_ROCK_NONE_COS, up);
                    if (share <= 0f) continue;
                    // The id map starts IDS_MARGIN_METRES before the chunk's corner, one texel every ID_SPACING metres.
                    int ix = Mathf.Clamp(Mathf.RoundToInt((u + 0.5f + IDS_MARGIN_METRES) / TerrainRuleBake.ID_SPACING), 0, IDS_SIDE - 1);
                    int iz = Mathf.Clamp(Mathf.RoundToInt((v + 0.5f + IDS_MARGIN_METRES) / TerrainRuleBake.ID_SPACING), 0, IDS_SIDE - 1);
                    var id = StoneMaterial(idTexels[iz * IDS_SIDE + ix], _heightMin + data.GetInterpolatedHeight(nu, nv) / data.size.y * _heightRange);
                    if (id < 0 || id >= _materialColours.Length) continue;
                    shares[i] = share;
                    colours[i] = _materialColours[id] * CLIFF_ROCK_TONE;
                }
            return shares;
        }

        // The palette id of the Rock face material at a place (NARuleStoneMaterial in TerrainRules.hlsl), or -1. texel is the
        // id map's: G rock below the boundary, B rock above it, A the boundary height * 10 + 10000 (0 when there is none).
        private static int StoneMaterial(Color texel, float height)
        {
            var boundary = texel.a / 10f - 1000f;
            var entry = texel.a != 0f && height >= boundary ? Mathf.RoundToInt(texel.b) : Mathf.RoundToInt(texel.g);
            var row = entry * TerrainRuleBake.ROCK_STRIDE;
            if (row < 0 || row + TerrainRuleBake.ROCK_STRIDE > _rockTable.Length) return -1;
            var word = _rockTable[row] != 0 ? _rockTable[row] : _rockTable[row + TerrainRuleBake.ROCK_STRIDE / 2];
            return word == 0 ? -1 : (int)(word & 0xFFu);
        }

        private static float Smooth(float from, float to, float value)
        {
            var t = Mathf.Clamp01((value - from) / (to - from));
            return t * t * (3f - 2f * t);
        }

        private static float FormShade(Color32 form)
        {
            var fine = form.r / 255f * 2f - 1f;
            var broad = form.g / 255f * 2f - 1f;
            return Mathf.Lerp(1f, FORM_CAVITY_DARK, Mathf.Clamp01(-fine)) * (1f + FORM_EDGE_LIGHT * Mathf.Clamp01(fine))
                * Mathf.Lerp(1f, FORM_GULLY_DARK, Mathf.Clamp01(-broad)) * (1f + FORM_SPUR_LIGHT * Mathf.Clamp01(broad));
        }

        // A level 0 colour tile: texel (i, k) is the mean of the 4 x 4 one-metre colours of cell (i, k).
        private static Vector3[] ColourBase(int tx, int ty)
        {
            var colours = new Vector3[TILE_CELLS * TILE_CELLS];
            const int S = TerrainChunkExport.CHUNK_METRES;
            for (var k = 0; k < TILE_CELLS; k++)
                for (var i = 0; i < TILE_CELLS; i++)
                {
                    int cx = tx * TILE_CHUNKS + i / CHUNK_CELLS, cz = ty * TILE_CHUNKS + k / CHUNK_CELLS;
                    var paint = ReadPaint(cx, cz);
                    if (paint == null)
                    {
                        colours[k * TILE_CELLS + i] = SEA_COLOUR;
                        continue;
                    }
                    int u0 = i % CHUNK_CELLS * BASE_CELL_METRES, v0 = k % CHUNK_CELLS * BASE_CELL_METRES;
                    var sum = Vector3.zero;
                    for (var v = 0; v < BASE_CELL_METRES; v++)
                        for (var u = 0; u < BASE_CELL_METRES; u++)
                            sum += paint[(v0 + v) * S + u0 + u];
                    colours[k * TILE_CELLS + i] = sum / (BASE_CELL_METRES * BASE_CELL_METRES);
                }
            return colours;
        }

        // A colour tile of level >= 1: texel (i, k) is the mean of the 2 x 2 texels of the level below it covers.
        private static Vector3[] ColourUp(int level, int tx, int ty)
        {
            var colours = new Vector3[TILE_CELLS * TILE_CELLS];
            const int HALF = TILE_CELLS / 2;
            for (var k = 0; k < TILE_CELLS; k++)
                for (var i = 0; i < TILE_CELLS; i++)
                {
                    var below = Colours(level - 1, 2 * tx + i / HALF, 2 * ty + k / HALF);
                    if (below == null)
                    {
                        colours[k * TILE_CELLS + i] = SEA_COLOUR;
                        continue;
                    }
                    int u = i % HALF * 2, v = k % HALF * 2;
                    colours[k * TILE_CELLS + i] = 0.25f * (below[v * TILE_CELLS + u] + below[v * TILE_CELLS + u + 1]
                        + below[(v + 1) * TILE_CELLS + u] + below[(v + 1) * TILE_CELLS + u + 1]);
                }
            return colours;
        }

        private static Vector3[] Colours(int level, int tx, int ty)
        {
            if (_colours.TryGetValue((level, tx, ty), out var cached)) return cached;
            if (_colours.Count >= COLOUR_CACHE_LIMIT) _colours.Clear();
            Vector3[] colours = null;
            var path = ColourPath(level, tx, ty);
            if (File.Exists(path))
            {
                var texture = new Texture2D(2, 2, TextureFormat.RGB24, false, false);
                if (texture.LoadImage(File.ReadAllBytes(path)) && texture.width == TILE_CELLS && texture.height == TILE_CELLS)
                {
                    var texels = texture.GetPixels32();
                    colours = new Vector3[texels.Length];
                    for (var i = 0; i < texels.Length; i++)
                        colours[i] = new Vector3(Mathf.GammaToLinearSpace(texels[i].r / 255f), Mathf.GammaToLinearSpace(texels[i].g / 255f),
                            Mathf.GammaToLinearSpace(texels[i].b / 255f));
                }
                UnityEngine.Object.DestroyImmediate(texture);
            }
            _colours[(level, tx, ty)] = colours;
            return colours;
        }

        // 256 x 256 sRGB PNG, row 0 at the tile's min Z (as Unity loads it).
        private static void WriteColour(int level, int tx, int ty, Vector3[] colours)
        {
            var texels = new Color32[colours.Length];
            for (var i = 0; i < colours.Length; i++)
                texels[i] = new Color32(Gamma(colours[i].x), Gamma(colours[i].y), Gamma(colours[i].z), 255);
            var texture = new Texture2D(TILE_CELLS, TILE_CELLS, TextureFormat.RGB24, false, false);
            texture.SetPixels32(texels);
            File.WriteAllBytes(ColourPath(level, tx, ty), texture.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(texture);
        }

        private static byte Gamma(float linear) => (byte)Mathf.Clamp(Mathf.RoundToInt(Mathf.LinearToGammaSpace(Mathf.Clamp01(linear)) * 255f), 0, 255);

        // Header: TILE_MAGIC, VERSION, level, tx, ty (ints); then SAMPLES x SAMPLES ushorts, row = Z. Little endian.
        private static void WriteTile(int level, int tx, int ty, ushort[] samples)
        {
            var bytes = new byte[HEADER_BYTES + samples.Length * sizeof(ushort)];
            Buffer.BlockCopy(new[] { TILE_MAGIC, VERSION, level, tx, ty }, 0, bytes, 0, HEADER_BYTES);
            Buffer.BlockCopy(samples, 0, bytes, HEADER_BYTES, samples.Length * sizeof(ushort));
            File.WriteAllBytes(FilePath(level, tx, ty), bytes);
        }

        private static ushort[] ReadTile(int level, int tx, int ty)
        {
            var path = FilePath(level, tx, ty);
            if (!File.Exists(path)) return null;
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length != HEADER_BYTES + SAMPLES * SAMPLES * sizeof(ushort)
                || BitConverter.ToInt32(bytes, 0) != TILE_MAGIC || BitConverter.ToInt32(bytes, 4) != VERSION) return null;
            var samples = new ushort[SAMPLES * SAMPLES];
            Buffer.BlockCopy(bytes, HEADER_BYTES, samples, 0, samples.Length * sizeof(ushort));
            return samples;
        }

        // INDEX_MAGIC, VERSION (ints), heightMin, heightRange, seaLevel (floats), LEVELS; then per level a count and that
        // many (tx, ty) int pairs. Tiles not listed are open sea.
        private static void WriteIndex(List<(int, int)>[] levels, float heightMin, float heightRange, float seaLevel)
        {
            using var stream = new FileStream(INDEX_PATH, FileMode.Create, FileAccess.Write);
            using var writer = new BinaryWriter(stream);
            writer.Write(INDEX_MAGIC);
            writer.Write(VERSION);
            writer.Write(heightMin);
            writer.Write(heightRange);
            writer.Write(seaLevel);
            writer.Write(LEVELS);
            foreach (var list in levels)
            {
                writer.Write(list.Count);
                foreach (var (x, y) in list)
                {
                    writer.Write(x);
                    writer.Write(y);
                }
            }
        }

        // The far ground draws the near terrain's rock beds from the same relief pictures: the cliff material's.
        private static void BindRelief(Material material)
        {
            if (!material.HasProperty(RELIEF_ID)) return;
            var cliffs = AssetDatabase.LoadAssetAtPath<Material>(TerrainChunkExport.CLIFF_MATERIAL_PATH);
            var relief = cliffs != null && cliffs.HasProperty(RELIEF_ID) ? cliffs.GetTexture(RELIEF_ID) : null;
            if (relief == null || material.GetTexture(RELIEF_ID) == relief) return;
            material.SetTexture(RELIEF_ID, relief);
            EditorUtility.SetDirty(material);
        }

        // The far terrain material, made once from the far terrain shader, with the cliff material's relief pictures (bound
        // again on every bake). False when the shader is not in the project.
        private static bool EnsureMaterial()
        {
            var existing = AssetDatabase.LoadAssetAtPath<Material>(MATERIAL_PATH);
            if (existing != null)
            {
                BindRelief(existing);
                return true;
            }
            var shader = Shader.Find(SHADER_NAME);
            if (shader == null) return false;
            var created = new Material(shader) { name = "FarTerrain" };
            BindRelief(created);
            AssetDatabase.CreateAsset(created, MATERIAL_PATH);
            return true;
        }

        // Puts the index, the material and every tile in the World_Far group (made from World_Scenes' settings the first
        // time, packed by label, LZ4 so one tile loads without the rest of its bundle). Returns the number of entries.
        private static int Register(List<(int, int)>[] levels)
        {
            var settings = AddressableAssetSettingsDefaultObject.Settings
                ?? throw new InvalidOperationException("The Addressables settings are not set up.");
            var group = settings.FindGroup(GROUP);
            if (group == null)
            {
                var scenes = settings.FindGroup(TerrainChunkExport.ADDRESSABLE_GROUP)
                    ?? throw new InvalidOperationException($"The Addressables group '{TerrainChunkExport.ADDRESSABLE_GROUP}' does not exist.");
                group = settings.CreateGroup(GROUP, false, false, true, scenes.Schemas);
            }
            var bundled = group.GetSchema<BundledAssetGroupSchema>();
            if (bundled != null)
            {
                bundled.BundleMode = BundledAssetGroupSchema.BundlePackingMode.PackTogetherByLabel;
                bundled.Compression = BundledAssetGroupSchema.BundleCompressionMode.LZ4;
            }

            var count = 0;
            void Add(string path, string address, string label)
            {
                var guid = AssetDatabase.AssetPathToGUID(path);
                if (string.IsNullOrEmpty(guid)) return;
                var entry = settings.CreateOrMoveEntry(guid, group, false, false);
                entry.SetAddress(address, false);
                entry.labels.Clear();
                settings.AddLabel(label, false);
                entry.SetLabel(label, true, false, false);
                count++;
            }

            Add(INDEX_PATH, INDEX_ADDRESS, "FarIndex");
            Add(MATERIAL_PATH, MATERIAL_ADDRESS, "FarIndex");
            for (var level = 0; level < LEVELS; level++)
                foreach (var (x, y) in levels[level])
                {
                    var label = $"Far_{level}_{FloorDiv(x, REGION_TILES)}_{FloorDiv(y, REGION_TILES)}";
                    Add(FilePath(level, x, y), string.Format(TILE_ADDRESS, level, x, y), label);
                    Add(ColourPath(level, x, y), string.Format(COLOUR_ADDRESS, level, x, y), label);
                    if (Array.IndexOf(HORIZON_LEVELS, level) >= 0) Add(HorizonPath(level, x, y), string.Format(HORIZON_ADDRESS, level, x, y), label);
                }
            settings.SetDirty(AddressableAssetSettings.ModificationEvent.BatchModification, null, true, true);
            AssetDatabase.SaveAssets();
            return count;
        }
    }
}
