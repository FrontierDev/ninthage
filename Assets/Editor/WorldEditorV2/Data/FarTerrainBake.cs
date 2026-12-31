using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// Bakes the far height pyramid: for every 1024 m super-tile (4 x 4 chunks) that holds an exported chunk, one file with the
    /// final heights of its TerrainData assets at 4 m, 8 m, ... 512 m cells. Heights are read from the TerrainData assets
    /// themselves, so manual edits, roads and lakes are in them, and chunks with no TerrainData (open sea) read as sea level.
    /// A level's samples are computed from the 4 m samples around them alone, so two super-tiles agree on their shared edge.
    /// </summary>
    internal static class FarTerrainBake
    {
        internal const string FOLDER = "Assets/Generated/FarTerrain";
        internal const string MANIFEST_PATH = FOLDER + "/FarTerrain.manifest.json";
        internal const int VERSION = 1;
        internal const int SUPER_CHUNKS = 4;
        internal const int SUPER_METRES = SUPER_CHUNKS * TerrainChunkExport.CHUNK_METRES;
        internal const int LEVELS = 8;
        internal const int BASE_CELL_METRES = 4;
        private const int MAGIC = 0x31485446;
        private const int CHUNK_CELLS = TerrainChunkExport.CHUNK_METRES / BASE_CELL_METRES;
        private const int HALO_CELLS = SUPER_METRES / BASE_CELL_METRES;
        private const int FIELD_SIDE = 3 * HALO_CELLS;
        private const float PEAK_SHARE = 0.5f;
        private const int CACHE_LIMIT = 1024;
        private const int MANIFEST_SAVE_INTERVAL = 16;
        private const int MAX_SEAM_STEPS = 1;

        [Serializable]
        private sealed class Entry
        {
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

        [MenuItem("Window/Terrain Far/Bake Far Heights")]
        private static void BakeMenu() => Debug.Log(Bake(false));

        [MenuItem("Window/Terrain Far/Rebake All Far Heights")]
        private static void RebakeMenu() => Debug.Log(Bake(true));

        [MenuItem("Window/Terrain Far/Check Far Height Seams")]
        private static void CheckMenu() => Debug.Log(CheckSeams());

        internal static string FilePath(int sx, int sy) => $"{FOLDER}/FarHeights_{sx}_{sy}.bytes";

        /// <summary>Bakes every super-tile whose input chunks changed (or all of them with force). Returns a one-line report.</summary>
        internal static string Bake(bool force)
        {
            if (!TerrainChunkExport.TryReadHeightRange(out var heightMin, out var heightRange))
                return "Far heights: there is no terrain export yet.";
            var seaLevel = TerrainChunkExport.ReadSeaLevel();
            if (float.IsNaN(seaLevel)) seaLevel = heightMin;

            var supers = new List<(int, int)>();
            var seen = new HashSet<(int, int)>();
            foreach (var chunk in TerrainChunkExport.ReadExportedHashes().Keys)
            {
                var super = (FloorDiv(chunk.Item1, SUPER_CHUNKS), FloorDiv(chunk.Item2, SUPER_CHUNKS));
                if (seen.Add(super)) supers.Add(super);
            }
            supers.Sort();
            if (supers.Count == 0) return "Far heights: the export holds no tiles.";

            Directory.CreateDirectory(FOLDER);
            var manifest = File.Exists(MANIFEST_PATH) ? JsonUtility.FromJson<Manifest>(File.ReadAllText(MANIFEST_PATH)) : new Manifest();
            var entries = new Dictionary<(int, int), Entry>();
            foreach (var entry in manifest.tiles) entries[(entry.x, entry.y)] = entry;

            int baked = 0, unchanged = 0;
            var cancelled = false;
            try
            {
                for (var i = 0; i < supers.Count; i++)
                {
                    var (sx, sy) = supers[i];
                    if (EditorUtility.DisplayCancelableProgressBar("Far heights", $"Super-tile {sx}, {sy}  ({i + 1} of {supers.Count})", (float)i / supers.Count))
                    {
                        cancelled = true;
                        break;
                    }
                    var key = InputKey(sx, sy, heightMin, heightRange, seaLevel);
                    if (!entries.TryGetValue((sx, sy), out var recorded))
                    {
                        recorded = new Entry { x = sx, y = sy };
                        entries[(sx, sy)] = recorded;
                        manifest.tiles.Add(recorded);
                    }
                    if (!force && recorded.key == key && File.Exists(FilePath(sx, sy)))
                    {
                        unchanged++;
                        continue;
                    }
                    WriteSuperTile(sx, sy, heightMin, heightRange, seaLevel);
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
                EditorUtility.UnloadUnusedAssetsImmediate();
                AssetDatabase.Refresh();
            }
            return $"Far heights: {baked} super-tile(s) baked, {unchanged} unchanged{(cancelled ? ", cancelled" : string.Empty)}.";
        }

        /// <summary>Compares the samples two neighbouring super-tiles share, at every level. Returns a report.</summary>
        internal static string CheckSeams()
        {
            if (!File.Exists(MANIFEST_PATH)) return "Far heights: nothing is baked yet.";
            var manifest = JsonUtility.FromJson<Manifest>(File.ReadAllText(MANIFEST_PATH));
            var worst = new int[LEVELS];
            var pairs = 0;
            foreach (var entry in manifest.tiles)
            {
                var own = ReadLevels(entry.x, entry.y);
                if (own == null) continue;
                var east = ReadLevels(entry.x + 1, entry.y);
                var north = ReadLevels(entry.x, entry.y + 1);
                if (east != null) pairs++;
                if (north != null) pairs++;
                for (var level = 0; level < LEVELS; level++)
                {
                    var side = SideOf(level);
                    for (var k = 0; k < side; k++)
                    {
                        if (east != null)
                            worst[level] = Mathf.Max(worst[level], Mathf.Abs(own[level][k * side + side - 1] - east[level][k * side]));
                        if (north != null)
                            worst[level] = Mathf.Max(worst[level], Mathf.Abs(own[level][(side - 1) * side + k] - north[level][k]));
                    }
                }
            }
            var report = $"Far heights seams: {pairs} shared edge(s) compared; largest difference per level in 16-bit steps (level 0 = 4 m cells): {string.Join(", ", worst)}.";
            var ok = true;
            foreach (var step in worst) ok &= step <= MAX_SEAM_STEPS;
            return report + (ok ? " All within one step." : " SOME EDGES DISAGREE.");
        }

        private static int SideOf(int level) => SUPER_METRES / (BASE_CELL_METRES << level) + 1;

        private static int FloorDiv(int value, int divisor) => value >= 0 ? value / divisor : -((-value + divisor - 1) / divisor);

        // Everything the super-tile's samples depend on: the 12 x 12 chunks around it (halo of one super-tile) and the shared constants.
        private static string InputKey(int sx, int sy, float heightMin, float heightRange, float seaLevel)
        {
            var hash = new Hash128();
            hash.Append(VERSION);
            hash.Append(heightMin);
            hash.Append(heightRange);
            hash.Append(seaLevel);
            for (var cy = SUPER_CHUNKS * (sy - 1); cy < SUPER_CHUNKS * (sy + 2); cy++)
                for (var cx = SUPER_CHUNKS * (sx - 1); cx < SUPER_CHUNKS * (sx + 2); cx++)
                {
                    var path = TerrainChunkExport.DataPath(cx, cy);
                    hash.Append(File.Exists(path) ? AssetDatabase.GetAssetDependencyHash(path).ToString() : "-");
                }
            return hash.ToString();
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

        // The 3 x 3 super-tiles around (sx, sy) at 4 m spacing: FIELD_SIDE x FIELD_SIDE samples, the super-tile's own corner at HALO_CELLS.
        private static float[] BuildField(int sx, int sy, float heightMin, float heightRange, float seaLevel)
        {
            var field = new float[FIELD_SIDE * FIELD_SIDE];
            Array.Fill(field, seaLevel);
            for (var cy = SUPER_CHUNKS * (sy - 1); cy < SUPER_CHUNKS * (sy + 2); cy++)
                for (var cx = SUPER_CHUNKS * (sx - 1); cx < SUPER_CHUNKS * (sx + 2); cx++)
                {
                    var samples = ReadChunk(cx, cy, heightMin, heightRange);
                    if (samples == null) continue;
                    var baseX = CHUNK_CELLS * (cx - SUPER_CHUNKS * sx) + HALO_CELLS;
                    var baseZ = CHUNK_CELLS * (cy - SUPER_CHUNKS * sy) + HALO_CELLS;
                    for (var v = 0; v < CHUNK_CELLS; v++)
                        Array.Copy(samples, v * CHUNK_CELLS, field, (baseZ + v) * FIELD_SIDE + baseX, CHUNK_CELLS);
                }
            return field;
        }

        // The weighted mean of the 4 m samples within radius (tent weights), lifted toward the highest sample near the centre so a
        // coarse level keeps a summit's height. Valleys take the plain mean. Reads the field alone, so a shared edge is identical.
        private static float Filter(float[] field, int fx, int fz, int radius)
        {
            double sum = 0.0, weights = 0.0;
            for (var dz = 1 - radius; dz < radius; dz++)
            {
                var wz = 1f - Mathf.Abs(dz) / (float)radius;
                var row = (fz + dz) * FIELD_SIDE + fx;
                for (var dx = 1 - radius; dx < radius; dx++)
                {
                    var w = wz * (1f - Mathf.Abs(dx) / (float)radius);
                    sum += field[row + dx] * w;
                    weights += w;
                }
            }
            var mean = (float)(sum / weights);
            var peakRadius = Mathf.Max(1, radius / 4);
            var peak = float.MinValue;
            for (var dz = -peakRadius; dz <= peakRadius; dz++)
            {
                var row = (fz + dz) * FIELD_SIDE + fx;
                for (var dx = -peakRadius; dx <= peakRadius; dx++)
                    peak = Mathf.Max(peak, field[row + dx]);
            }
            return mean + PEAK_SHARE * Mathf.Max(0f, peak - mean);
        }

        private static void WriteSuperTile(int sx, int sy, float heightMin, float heightRange, float seaLevel)
        {
            var field = BuildField(sx, sy, heightMin, heightRange, seaLevel);
            using var stream = new FileStream(FilePath(sx, sy), FileMode.Create, FileAccess.Write);
            using var writer = new BinaryWriter(stream);
            writer.Write(MAGIC);
            writer.Write(VERSION);
            writer.Write(sx);
            writer.Write(sy);
            writer.Write(heightMin);
            writer.Write(heightRange);
            writer.Write(seaLevel);
            writer.Write(LEVELS);
            for (var level = 0; level < LEVELS; level++)
            {
                var side = SideOf(level);
                var step = 1 << level;
                var samples = new ushort[side * side];
                for (var k = 0; k < side; k++)
                    for (var i = 0; i < side; i++)
                    {
                        var fz = HALO_CELLS + k * step;
                        var fx = HALO_CELLS + i * step;
                        var height = level == 0 ? field[fz * FIELD_SIDE + fx] : Filter(field, fx, fz, step);
                        samples[k * side + i] = (ushort)Mathf.Clamp(Mathf.RoundToInt((height - heightMin) / heightRange * ushort.MaxValue), 0, ushort.MaxValue);
                    }
                var bytes = new byte[samples.Length * sizeof(ushort)];
                Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
                writer.Write(side);
                writer.Write(bytes);
            }
        }

        // One super-tile's levels as 16-bit samples (row = Z, side x side), or null when the file is missing or from another version.
        private static ushort[][] ReadLevels(int sx, int sy)
        {
            var path = FilePath(sx, sy);
            if (!File.Exists(path)) return null;
            using var reader = new BinaryReader(new FileStream(path, FileMode.Open, FileAccess.Read));
            if (reader.ReadInt32() != MAGIC || reader.ReadInt32() != VERSION) return null;
            reader.ReadInt32();
            reader.ReadInt32();
            reader.ReadSingle();
            reader.ReadSingle();
            reader.ReadSingle();
            var levels = reader.ReadInt32();
            var result = new ushort[levels][];
            for (var level = 0; level < levels; level++)
            {
                var side = reader.ReadInt32();
                var bytes = reader.ReadBytes(side * side * sizeof(ushort));
                result[level] = new ushort[side * side];
                Buffer.BlockCopy(bytes, 0, result[level], 0, bytes.Length);
            }
            return result;
        }
    }
}
