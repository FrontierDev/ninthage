using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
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
    /// terrain needs only about 3 x 3 tiles per level at once (about 10 MB), however far it draws. The files, an index of
    /// them and the far terrain material go in the Addressables group World_Far, packed in bundles of 8 x 8 tiles.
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
        internal const int VERSION = 2;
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

        [MenuItem("Window/Terrain Far/Bake Far Heights")]
        private static void BakeMenu() => Debug.Log(Bake(false));

        [MenuItem("Window/Terrain Far/Rebake All Far Heights")]
        private static void RebakeMenu() => Debug.Log(Bake(true));

        [MenuItem("Window/Terrain Far/Check Far Height Seams")]
        private static void CheckMenu() => Debug.Log(CheckSeams());

        internal static string FilePath(int level, int tx, int ty) => $"{FOLDER}/FarHeights_{level}_{tx}_{ty}.bytes";

        /// <summary>Bakes every tile whose inputs changed (or all of them with force), then the index and the Addressables
        /// entries. Returns a one-line report.</summary>
        internal static string Bake(bool force)
        {
            if (!TerrainChunkExport.TryReadHeightRange(out var heightMin, out var heightRange))
                return "Far heights: there is no terrain export yet.";
            var seaLevel = TerrainChunkExport.ReadSeaLevel();
            if (float.IsNaN(seaLevel)) seaLevel = heightMin;
            var sea = Quantise(seaLevel, heightMin, heightRange);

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
                        var key = InputKey(level, tx, ty, heightMin, heightRange, seaLevel, entries);
                        if (!entries.TryGetValue((level, tx, ty), out var recorded))
                        {
                            recorded = new Entry { level = level, x = tx, y = ty };
                            entries[(level, tx, ty)] = recorded;
                            manifest.tiles.Add(recorded);
                        }
                        if (!force && recorded.key == key && File.Exists(FilePath(level, tx, ty)))
                        {
                            unchanged++;
                            continue;
                        }
                        var samples = level == 0 ? BakeBase(tx, ty, heightMin, heightRange, sea) : BakeUp(level, tx, ty, sea);
                        WriteTile(level, tx, ty, samples);
                        _tiles[(level, tx, ty)] = samples;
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
                EditorUtility.UnloadUnusedAssetsImmediate();
            }
            if (cancelled) return $"Far heights: {baked} tile(s) baked, {unchanged} unchanged, cancelled (index and Addressables not updated).";

            WriteIndex(levels, heightMin, heightRange, seaLevel);
            AssetDatabase.Refresh();
            var material = EnsureMaterial();
            var registered = Register(levels);
            return $"Far heights: {baked} tile(s) baked, {unchanged} unchanged, {registered} in Addressables group {GROUP}"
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
        private static string InputKey(int level, int tx, int ty, float heightMin, float heightRange, float seaLevel, Dictionary<(int, int, int), Entry> entries)
        {
            var hash = new Hash128();
            hash.Append(VERSION);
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

        // A chunk's heights in metres at 4 m spacing (64 x 64, row = Z), or null when the chunk has no TerrainData.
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
            }
            _chunks[(x, y)] = samples;
            return samples;
        }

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

        // The far terrain material, made once from the far terrain shader. False when the shader is not in the project.
        private static bool EnsureMaterial()
        {
            if (AssetDatabase.LoadAssetAtPath<Material>(MATERIAL_PATH) != null) return true;
            var shader = Shader.Find(SHADER_NAME);
            if (shader == null) return false;
            AssetDatabase.CreateAsset(new Material(shader) { name = "FarTerrain" }, MATERIAL_PATH);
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
                    Add(FilePath(level, x, y), string.Format(TILE_ADDRESS, level, x, y),
                        $"Far_{level}_{FloorDiv(x, REGION_TILES)}_{FloorDiv(y, REGION_TILES)}");
            settings.SetDirty(AddressableAssetSettings.ModificationEvent.BatchModification, null, true, true);
            AssetDatabase.SaveAssets();
            return count;
        }
    }
}
