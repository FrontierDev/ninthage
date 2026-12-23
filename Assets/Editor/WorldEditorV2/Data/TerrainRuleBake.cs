using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Game.Client.Rendering;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>Bakes the small per-tile inputs (field map, ID map) and the two global tables the terrain painting rules read.</summary>
    internal static class TerrainRuleBake
    {
        internal const int FORMAT = 1;
        internal const int TILE_METRES = 256, ID_SPACING = 16, ID_SIDE = TILE_METRES / ID_SPACING + 1;    // 17
        internal const int VARIANTS = TerrainTextureDocument.MAX_VARIANTS;                                // 8
        internal const int REGION_STRIDE = 1 + TerrainTextureDocument.GROUND_COVERS * VARIANTS;           // 65 uints
        internal const int ROCK_STRIDE = TerrainTextureDocument.ROCK_SURFACES * VARIANTS;                 // 16 uints
        internal const int MAX_ENTRIES = ushort.MaxValue;

        private const int MAX_FILE_BYTES = 256 * 1024 * 1024;
        private const int RIDGE_RADIUS_METRES = 64, ID_WINDOW_METRES = 8, BISECTIONS = 12;
        private const float RIDGE_RANGE_METRES = 16f;
        private const byte LAND = CoastlineConditionedFields.LAND;

        internal enum BakeStatus { NotBaked, UpToDate, TablesOutOfDate, InputsOutOfDate }

        internal sealed class BakeResult
        {
            internal bool Cancelled, TilesBuilt, TablesBuilt;
            internal int LandTiles, MissingVariants;
            internal double Seconds;
        }

        private sealed class Manifest
        {
            internal int TilesX, TilesZ, FieldSide, Spacing;
            internal string InputKey, TablesKey;
            internal List<(int Province, string Rock)> Entries;
        }

        internal static string Folder(string sourceKey)
        {
            if (!GeologyDocument.ValidSourceKey(sourceKey))
                throw new ArgumentException("Invalid terrain texture source identity.", nameof(sourceKey));
            return Path.GetFullPath(Path.Combine("WorldAuthoring", "TerrainPaint", sourceKey));
        }

        // ---- keys and status ----

        internal static string InputKey(WorldEdenErosion eden, DrainageFields drainage, string geologyHash, TerrainTextureDocument document)
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using var head = new MemoryStream();
            using (var w = new BinaryWriter(head, Encoding.UTF8, true))
            {
                w.Write(eden.GenerationID); w.Write(geologyHash);
                w.Write(drainage.Input.Width); w.Write(drainage.Input.Depth); w.Write(drainage.Input.Spacing);
                // Which (province, rock) pairs carry a province slot decides the rock entries, so they belong to the inputs.
                w.Write(document.ProvinceGeologyHash ?? "");
                foreach (var key in document.ProvinceSlots.Keys.OrderBy(k => k.Province).ThenBy(k => k.Rock, StringComparer.Ordinal))
                { w.Write(key.Province); w.Write(key.Rock); }
            }
            hash.AppendData(head.ToArray());
            var labels = document.Regions.CopyLabels();
            var raw = new byte[labels.Length * 2];
            Buffer.BlockCopy(labels, 0, raw, 0, raw.Length);
            hash.AppendData(raw);
            return Hex(hash.GetHashAndReset());
        }

        internal static string TablesKey(TerrainTextureDocument document, string paletteHash)
        {
            using var payload = new MemoryStream();
            using (var w = new BinaryWriter(payload, Encoding.UTF8, true))
                TerrainTextureStore.Write(w, document);
            // The paint rules come last in the file and are shader constants, not table inputs, so editing them never stales the tables.
            var length = (int)payload.Length - TerrainTextureDocument.PaintRules.COUNT * sizeof(float);
            var palette = Encoding.UTF8.GetBytes(paletteHash);
            using var sha = SHA256.Create();
            sha.TransformBlock(payload.GetBuffer(), 0, length, null, 0);
            sha.TransformFinalBlock(palette, 0, palette.Length);
            return Hex(sha.Hash);
        }

        internal static BakeStatus GetStatus(string sourceKey, string inputKey, string tablesKey)
        {
            var manifest = ReadManifest(sourceKey);
            if (manifest == null) return BakeStatus.NotBaked;
            if (manifest.InputKey != inputKey) return BakeStatus.InputsOutOfDate;
            return manifest.TablesKey == tablesKey ? BakeStatus.UpToDate : BakeStatus.TablesOutOfDate;
        }

        internal static void Describe(string sourceKey, out int landTiles, out long diskBytes)
        {
            landTiles = 0; diskBytes = 0;
            var folder = Folder(sourceKey);
            if (!Directory.Exists(folder)) return;
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles())
            {
                diskBytes += file.Length;
                if (file.Name.StartsWith("tile_", StringComparison.Ordinal)) landTiles++;
            }
        }

        private static string Hex(byte[] hash) => BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();

        // ---- files ----

        private static void WriteFile(string path, byte[] payload, bool durable)
        {
            using var sha = SHA256.Create();
            var digest = sha.ComputeHash(payload);
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(payload, 0, payload.Length);
                    stream.Write(digest, 0, digest.Length);
                    stream.Flush(durable);
                }
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally
            {
                if (File.Exists(temp))
                    try { File.Delete(temp); }
                    catch (IOException e) { UnityEngine.Debug.LogWarning(e.Message); }
                    catch (UnauthorizedAccessException e) { UnityEngine.Debug.LogWarning(e.Message); }
            }
        }

        // Returns the payload without its SHA-256 trailer.
        internal static byte[] ReadFile(string path)
        {
            var length = new FileInfo(path).Length;
            if (length <= 32 || length > MAX_FILE_BYTES) throw new InvalidDataException("Invalid terrain rule file size.");
            var bytes = File.ReadAllBytes(path);
            if (bytes.LongLength != length) throw new IOException("Terrain rule file changed while opening.");
            using var sha = SHA256.Create();
            var digest = sha.ComputeHash(bytes, 0, bytes.Length - 32);
            for (var i = 0; i < 32; i++)
                if (digest[i] != bytes[bytes.Length - 32 + i]) throw new InvalidDataException("Terrain rule file checksum mismatch.");
            var payload = new byte[bytes.Length - 32];
            Buffer.BlockCopy(bytes, 0, payload, 0, payload.Length);
            return payload;
        }

        private static byte[] WriteManifest(string sourceKey, int tilesX, int tilesZ, int fieldSide, int spacing,
            string inputKey, string tablesKey, IReadOnlyList<(int Province, string Rock)> entries)
        {
            using var payload = new MemoryStream();
            using (var w = new BinaryWriter(payload, Encoding.UTF8, true))
            {
                w.Write(FORMAT); w.Write(sourceKey);
                w.Write(tilesX); w.Write(tilesZ); w.Write(fieldSide); w.Write(spacing);
                w.Write(inputKey); w.Write(tablesKey);
                w.Write(entries.Count);
                foreach (var entry in entries) { w.Write(entry.Province); w.Write(entry.Rock); }
            }
            return payload.ToArray();
        }

        private static Manifest ReadManifest(string sourceKey)
        {
            var path = Path.Combine(Folder(sourceKey), "manifest.bin");
            if (!File.Exists(path)) return null;
            try
            {
                using var r = new BinaryReader(new MemoryStream(ReadFile(path)), Encoding.UTF8);
                if (r.ReadInt32() != FORMAT || r.ReadString() != sourceKey)
                    throw new InvalidDataException("Terrain rule manifest format or source differs.");
                var manifest = new Manifest
                {
                    TilesX = r.ReadInt32(), TilesZ = r.ReadInt32(), FieldSide = r.ReadInt32(), Spacing = r.ReadInt32(),
                    InputKey = r.ReadString(), TablesKey = r.ReadString(), Entries = new List<(int, string)>()
                };
                var count = r.ReadInt32();
                if (manifest.TilesX < 1 || manifest.TilesZ < 1 || count < 0 || count > MAX_ENTRIES)
                    throw new InvalidDataException("Invalid terrain rule manifest.");
                for (var i = 0; i < count; i++) manifest.Entries.Add((r.ReadInt32(), r.ReadString()));
                return manifest;
            }
            catch (EndOfStreamException e) { throw new InvalidDataException("Truncated terrain rule manifest.", e); }
        }

        internal static TerrainRuleData Open(string sourceKey)
        {
            var manifest = ReadManifest(sourceKey);
            if (manifest == null) return null;
            var folder = Folder(sourceKey);
            try
            {
                using var r = new BinaryReader(new MemoryStream(ReadFile(Path.Combine(folder, "tables.bin"))), Encoding.UTF8);
                if (r.ReadInt32() != FORMAT) throw new InvalidDataException("Terrain rule tables format differs.");
                var paletteHash = r.ReadString();
                var missing = r.ReadInt32();
                var regionTable = ReadUInts(r, REGION_STRIDE);
                var rockTable = ReadUInts(r, ROCK_STRIDE);
                if (missing < 0 || rockTable.Length != (manifest.Entries.Count + 1) * ROCK_STRIDE)
                    throw new InvalidDataException("Invalid terrain rule tables.");
                return new TerrainRuleData(folder, manifest.TilesX, manifest.TilesZ, manifest.FieldSide, manifest.Spacing,
                    manifest.InputKey, manifest.TablesKey, paletteHash, regionTable, rockTable, missing, manifest.Entries);
            }
            catch (EndOfStreamException e) { throw new InvalidDataException("Truncated terrain rule tables.", e); }
        }

        private static void WriteUInts(BinaryWriter w, uint[] values)
        {
            var bytes = new byte[values.Length * 4];
            Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length);
            w.Write(values.Length); w.Write(bytes);
        }

        private static uint[] ReadUInts(BinaryReader r, int stride)
        {
            var count = r.ReadInt32();
            if (count < stride || count % stride != 0 || count > MAX_FILE_BYTES / 4) throw new InvalidDataException("Invalid terrain rule table size.");
            var bytes = r.ReadBytes(count * 4);
            if (bytes.Length != count * 4) throw new EndOfStreamException();
            var values = new uint[count];
            Buffer.BlockCopy(bytes, 0, values, 0, bytes.Length);
            return values;
        }

        // ---- tables ----

        private static byte[] BuildTables(TerrainTextureDocument document, string geologyHash, AzgaarEnvironmentalFields environment,
            TerrainMaterialPalette palette, IReadOnlyList<(int Province, string Rock)> entries, out int missing)
        {
            var regions = document.Regions;
            missing = 0;
            var regionTable = new uint[(regions.RegionCount + 1) * REGION_STRIDE];
            for (ushort id = 1; id <= regions.RegionCount; id++)
            {
                var region = regions.GetRegion(id);
                var row = id * REGION_STRIDE;
                var cover = (byte)document.MainCover(region.BiomeID, environment.BiomeName(region.BiomeID));
                var temperature = (int)Math.Round(environment.SampleAt(region.CentroidX, region.CentroidZ).TemperatureC) + 128;
                regionTable[row] = cover | (uint)Math.Clamp(temperature, 0, 255) << 8;
                for (var c = 0; c < TerrainTextureDocument.GROUND_COVERS; c++)
                    missing += Pack(document.EffectiveRegionSlot(id, (TerrainTextureDocument.GroundCover)c, out _), palette,
                        regionTable, row + 1 + c * VARIANTS);
            }
            var rockTable = new uint[(entries.Count + 1) * ROCK_STRIDE];
            for (var e = 0; e < entries.Count; e++)
            {
                var (province, rock) = entries[e];
                for (var s = 0; s < TerrainTextureDocument.ROCK_SURFACES; s++)
                {
                    var surface = (TerrainTextureDocument.RockSurface)s;
                    var slot = province >= 0
                        ? document.EffectiveRockSlot(geologyHash, province, rock, surface, out _)
                        : document.RockSlot(rock, surface);
                    missing += Pack(slot, palette, rockTable, (e + 1) * ROCK_STRIDE + s * VARIANTS);
                }
            }
            using var payload = new MemoryStream();
            using (var w = new BinaryWriter(payload, Encoding.UTF8, true))
            {
                w.Write(FORMAT); w.Write(palette.ContentHash); w.Write(missing);
                WriteUInts(w, regionTable); WriteUInts(w, rockTable);
            }
            return payload.ToArray();
        }

        // Variants missing from the palette are left out and counted; the rest are packed from the start of the slot.
        private static int Pack(IReadOnlyList<TerrainTextureDocument.SlotVariant> variants, TerrainMaterialPalette palette, uint[] table, int offset)
        {
            var missing = 0;
            var count = 0;
            foreach (var variant in variants)
            {
                var id = palette.FindID(variant.MaterialGuid);
                if (id < 0) { missing++; continue; }
                table[offset + count++] = (uint)id | (uint)variant.Weight << 8;
            }
            return missing;
        }

        // ---- bake ----

        /// <summary>Rebuilds the tiles only when the input key changed and the tables when the tables key changed.
        /// <paramref name="cancel"/> receives the progress (0..1) and text and returns true to cancel.</summary>
        internal static BakeResult Bake(WorldEdenErosion eden, DrainageFields drainage, GeologyField geology, GeologyDocument geologyDocument,
            string geologyHash, AzgaarEnvironmentalFields environment, TerrainTextureDocument document, TerrainMaterialPalette palette,
            Func<float, string, bool> cancel)
        {
            var clock = Stopwatch.StartNew();
            var grid = eden.Grid;
            var spacing = grid.Spacing;
            if (TILE_METRES % spacing != 0) throw new InvalidOperationException("The heightfield spacing must divide 256 m.");
            var input = drainage.Input;
            if (input.Width != grid.Width || input.Depth != grid.Depth || input.Spacing != spacing)
                throw new InvalidOperationException("Drainage was built on a different grid. Run Hydrology again.");

            var sourceKey = document.SourceKey;
            var folder = Folder(sourceKey);
            var inputKey = InputKey(eden, drainage, geologyHash, document);
            var tablesKey = TablesKey(document, palette.ContentHash);
            var manifest = ReadManifest(sourceKey);
            var tiles = manifest == null || manifest.InputKey != inputKey;
            var tables = tiles || manifest.TablesKey != tablesKey;
            var result = new BakeResult { TilesBuilt = tiles, TablesBuilt = tables };
            if (!tables) { result.Seconds = clock.Elapsed.TotalSeconds; return result; }

            var tilesX = (int)Math.Ceiling(grid.Definition.Width / TILE_METRES);
            var tilesZ = (int)Math.Ceiling(grid.Definition.Depth / TILE_METRES);
            var fieldSide = TILE_METRES / spacing + 1;
            var newFolder = folder + ".new";
            var target = folder;
            var entries = manifest?.Entries;
            Directory.CreateDirectory(Path.GetDirectoryName(folder));
            if (Directory.Exists(newFolder)) Directory.Delete(newFolder, true);
            try
            {
                if (tiles)
                {
                    Directory.CreateDirectory(newFolder);
                    target = newFolder;
                    var baker = new TileBaker(eden, drainage, geology, geologyDocument, geologyHash, document);
                    for (var tz = 0; tz < tilesZ; tz++)
                    {
                        if (cancel((float)tz / tilesZ, $"Tile row {tz + 1}/{tilesZ}")) { result.Cancelled = true; result.Seconds = clock.Elapsed.TotalSeconds; return result; }
                        baker.BeginRow(tz);
                        for (var tx = 0; tx < tilesX; tx++)
                            if (baker.Bake(tx, tz, Path.Combine(newFolder, $"tile_{tx}_{tz}.bin"))) result.LandTiles++;
                    }
                    entries = baker.Entries;
                }
                WriteFile(Path.Combine(target, "tables.bin"),
                    BuildTables(document, geologyHash, environment, palette, entries, out result.MissingVariants), true);
                WriteFile(Path.Combine(target, "manifest.bin"),
                    WriteManifest(sourceKey, tilesX, tilesZ, fieldSide, spacing, inputKey, tablesKey, entries), true);
                if (tiles)
                {
                    var old = folder + ".old";
                    if (Directory.Exists(old)) Directory.Delete(old, true);
                    if (Directory.Exists(folder)) Directory.Move(folder, old);
                    Directory.Move(newFolder, folder);
                    if (Directory.Exists(old)) Directory.Delete(old, true);
                }
            }
            finally
            {
                if (Directory.Exists(newFolder)) Directory.Delete(newFolder, true);
            }
            result.Seconds = clock.Elapsed.TotalSeconds;
            return result;
        }

        private sealed class TileBaker
        {
            private const int BLOCK = ResampledHeightfields.BLOCK_SIZE;
            private readonly ResampledHeightfields _eroded, _pre;
            private readonly DrainageFields _drainage;
            private readonly GeologyField _geology;
            private readonly string _geologyHash;
            private readonly TerrainTextureDocument _document;
            private readonly BiomeRegionGrid _regions;
            private readonly string[] _rockNames;
            private readonly int _spacing, _side, _margin, _ridgeRadius;
            private readonly float[] _elevation, _preElevation, _distance;
            private readonly byte[] _types, _preTypes, _scratch = new byte[BLOCK * 4];
            private readonly double[] _prefix;
            private readonly byte[] _fields;
            private readonly ushort[] _ids = new ushort[ID_SIDE * ID_SIDE * 4];
            private readonly Dictionary<(int Bx, int Bz), uint[]> _areaBlocks = new();
            private readonly Dictionary<(int Province, string Rock), int> _entryIndex = new();

            internal List<(int Province, string Rock)> Entries { get; } = new();

            internal TileBaker(WorldEdenErosion eden, DrainageFields drainage, GeologyField geology, GeologyDocument geologyDocument,
                string geologyHash, TerrainTextureDocument document)
            {
                _eroded = eden.Grid; _pre = eden.Input.Grid; _drainage = drainage; _geology = geology;
                _geologyHash = geologyHash; _document = document; _regions = document.Regions;
                _spacing = _eroded.Spacing;
                _side = TILE_METRES / _spacing + 1;
                _margin = TILE_METRES / _spacing;
                _ridgeRadius = RIDGE_RADIUS_METRES / _spacing;
                var region = (_side + 2 * _margin) * (_side + 2 * _margin);
                _elevation = new float[region]; _types = new byte[region]; _distance = new float[region];
                _prefix = new double[(_side + 2 * _margin) * (_side + 2 * _margin + 1)];
                _preElevation = new float[_side * _side]; _preTypes = new byte[_side * _side];
                _fields = new byte[_side * _side * 4];
                _rockNames = new string[geologyDocument.RockCount];
                for (var i = 0; i < _rockNames.Length; i++) _rockNames[i] = geologyDocument.GetRock(i).Name;
            }

            // Drainage blocks of earlier block rows are no longer needed once the tile rows move past them.
            internal void BeginRow(int tz)
            {
                var minBlock = tz * TILE_METRES / _spacing / BLOCK;
                foreach (var key in _areaBlocks.Keys.Where(k => k.Bz < minBlock).ToList()) _areaBlocks.Remove(key);
            }

            private uint AreaAt(int x, int z)
            {
                int bx = x / BLOCK, bz = z / BLOCK;
                var width = Math.Min(BLOCK, _drainage.Input.Width - bx * BLOCK);
                if (!_areaBlocks.TryGetValue((bx, bz), out var plane))
                {
                    var n = width * Math.Min(BLOCK, _drainage.Input.Depth - bz * BLOCK);
                    plane = new uint[n];
                    _drainage.ReadValleyBlock(bx, bz, new byte[n], plane);
                    _areaBlocks[(bx, bz)] = plane;
                }
                return plane[(z - bz * BLOCK) * width + (x - bx * BLOCK)];
            }

            // Returns false, writing nothing, when the tile has no land sample.
            internal bool Bake(int tx, int tz, string path)
            {
                int width = _eroded.Width, depth = _eroded.Depth;
                int sx0 = tx * TILE_METRES / _spacing, sz0 = tz * TILE_METRES / _spacing;
                int rx0 = Math.Max(0, sx0 - _margin), rz0 = Math.Max(0, sz0 - _margin);
                int rw = Math.Min(width, sx0 + _side + _margin) - rx0, rd = Math.Min(depth, sz0 + _side + _margin) - rz0;
                _eroded.ReadRegionInto(rx0, rz0, rw, rd, _elevation, _types, _scratch);
                var land = false;
                for (var j = 0; j < _side && !land; j++)
                    for (var i = 0; i < _side && !land; i++)
                        land = _types[(Math.Min(sz0 + j, depth - 1) - rz0) * rw + Math.Min(sx0 + i, width - 1) - rx0] == LAND;
                if (!land) return false;

                int pw = Math.Min(width, sx0 + _side) - sx0, pd = Math.Min(depth, sz0 + _side) - sz0;
                _pre.ReadRegionInto(sx0, sz0, pw, pd, _preElevation, _preTypes, _scratch);
                ComputeDistance(rw, rd);
                ComputeRowSums(rw, rd);
                for (var j = 0; j < _side; j++)
                    for (var i = 0; i < _side; i++)
                    {
                        int gx = Math.Min(sx0 + i, width - 1), gz = Math.Min(sz0 + j, depth - 1);
                        int local = (gz - rz0) * rw + gx - rx0;
                        var texel = (j * _side + i) * 4;
                        var area = _drainage.AreaSquareMetres(AreaAt(gx, gz));
                        _fields[texel] = (byte)Math.Round(255d * Saturate(Math.Log10(Math.Max(area, 1d)) / 8d));
                        var deposition = Math.Clamp(_elevation[local] - _preElevation[(gz - sz0) * pw + gx - sx0], -4f, 4f);
                        _fields[texel + 1] = (byte)Math.Round(128f + deposition * 31.75f);
                        _fields[texel + 2] = (byte)Math.Round(Math.Clamp(_distance[local], 0f, 255f));
                        _fields[texel + 3] = (byte)Math.Round(255d * Saturate((_elevation[local] - RingMean(gx - rx0, gz - rz0, rw, rd)) / RIDGE_RANGE_METRES));
                    }
                BuildIds(sx0, sz0, rx0, rz0, rw, rd);

                using var payload = new MemoryStream(4 + _fields.Length + _ids.Length * 2);
                using (var w = new BinaryWriter(payload, Encoding.UTF8, true))
                {
                    var raw = new byte[_ids.Length * 2];
                    Buffer.BlockCopy(_ids, 0, raw, 0, raw.Length);
                    w.Write(FORMAT); w.Write(_fields); w.Write(raw);
                }
                WriteFile(path, payload.ToArray(), false);
                return true;
            }

            private static double Saturate(double value) => value < 0d ? 0d : value > 1d ? 1d : value;

            // Two-pass 8-neighbour chamfer over the tile plus its margin; ocean and lake samples are the sources.
            private void ComputeDistance(int rw, int rd)
            {
                float straight = _spacing, diagonal = _spacing * 1.41421356f;
                var d = _distance;
                for (var i = 0; i < rw * rd; i++) d[i] = _types[i] != LAND ? 0f : float.MaxValue / 4f;
                for (var z = 0; z < rd; z++)
                    for (var x = 0; x < rw; x++)
                    {
                        var i = z * rw + x;
                        var best = d[i];
                        if (x > 0) best = Math.Min(best, d[i - 1] + straight);
                        if (z > 0)
                        {
                            best = Math.Min(best, d[i - rw] + straight);
                            if (x > 0) best = Math.Min(best, d[i - rw - 1] + diagonal);
                            if (x < rw - 1) best = Math.Min(best, d[i - rw + 1] + diagonal);
                        }
                        d[i] = best;
                    }
                for (var z = rd - 1; z >= 0; z--)
                    for (var x = rw - 1; x >= 0; x--)
                    {
                        var i = z * rw + x;
                        var best = d[i];
                        if (x < rw - 1) best = Math.Min(best, d[i + 1] + straight);
                        if (z < rd - 1)
                        {
                            best = Math.Min(best, d[i + rw] + straight);
                            if (x < rw - 1) best = Math.Min(best, d[i + rw + 1] + diagonal);
                            if (x > 0) best = Math.Min(best, d[i + rw - 1] + diagonal);
                        }
                        d[i] = best;
                    }
            }

            private void ComputeRowSums(int rw, int rd)
            {
                for (var z = 0; z < rd; z++)
                {
                    var row = z * (rw + 1);
                    _prefix[row] = 0d;
                    for (var x = 0; x < rw; x++) _prefix[row + x + 1] = _prefix[row + x] + _elevation[z * rw + x];
                }
            }

            // Mean eroded height of the samples inside the ridge radius (a disc, in whole rows).
            private double RingMean(int cx, int cz, int rw, int rd)
            {
                double sum = 0d; var count = 0;
                for (var dz = -_ridgeRadius; dz <= _ridgeRadius; dz++)
                {
                    var z = cz + dz;
                    if (z < 0 || z >= rd) continue;
                    var half = (int)Math.Floor(Math.Sqrt(_ridgeRadius * _ridgeRadius - dz * dz));
                    int lo = Math.Max(0, cx - half), hi = Math.Min(rw - 1, cx + half);
                    var row = z * (rw + 1);
                    sum += _prefix[row + hi + 1] - _prefix[row + lo];
                    count += hi - lo + 1;
                }
                return sum / count;
            }

            private void BuildIds(int sx0, int sz0, int rx0, int rz0, int rw, int rd)
            {
                double minX = _eroded.MinX, minZ = _eroded.MinZ;
                double maxX = minX + (_eroded.Width - 1) * (double)_spacing, maxZ = minZ + (_eroded.Depth - 1) * (double)_spacing;
                int rLastX = rx0 + rw - 1, rLastZ = rz0 + rd - 1;
                for (var j = 0; j < ID_SIDE; j++)
                    for (var i = 0; i < ID_SIDE; i++)
                    {
                        var x = Math.Clamp(minX + sx0 * (double)_spacing + ID_SPACING * i, minX, maxX);
                        var z = Math.Clamp(minZ + sz0 * (double)_spacing + ID_SPACING * j, minZ, maxZ);
                        int x0 = Math.Clamp((int)Math.Ceiling((x - ID_WINDOW_METRES - minX) / _spacing), rx0, rLastX);
                        int x1 = Math.Max(x0, Math.Clamp((int)Math.Floor((x + ID_WINDOW_METRES - minX) / _spacing), rx0, rLastX));
                        int z0 = Math.Clamp((int)Math.Ceiling((z - ID_WINDOW_METRES - minZ) / _spacing), rz0, rLastZ);
                        int z1 = Math.Max(z0, Math.Clamp((int)Math.Floor((z + ID_WINDOW_METRES - minZ) / _spacing), rz0, rLastZ));
                        float hmin = float.MaxValue, hmax = float.MinValue;
                        for (var gz = z0; gz <= z1; gz++)
                            for (var gx = x0; gx <= x1; gx++)
                            {
                                var h = _elevation[(gz - rz0) * rw + gx - rx0];
                                if (h < hmin) hmin = h;
                                if (h > hmax) hmax = h;
                            }

                        var province = _geology.ProvinceAt(x, z);
                        var lowOk = _geology.TrySampleAt(x, hmin, z, out var low);
                        var highOk = _geology.TrySampleAt(x, hmax, z, out var high);
                        int lowEntry, highEntry, boundary = 0;
                        if (!lowOk && !highOk) lowEntry = highEntry = 0;
                        else if (!lowOk || !highOk) lowEntry = highEntry = Entry(province, (lowOk ? low : high).RockID);
                        else
                        {
                            lowEntry = Entry(province, low.RockID); highEntry = Entry(province, high.RockID);
                            if (low.RockID != high.RockID && lowEntry != highEntry)
                            {
                                double lo = hmin, hi = hmax;
                                for (var step = 0; step < BISECTIONS; step++)
                                {
                                    var mid = 0.5d * (lo + hi);
                                    if (_geology.TrySampleAt(x, mid, z, out var sample) && sample.RockID == low.RockID) lo = mid;
                                    else hi = mid;
                                }
                                boundary = Math.Clamp((int)Math.Round((0.5d * (lo + hi) + 1000d) * 10d), 1, ushort.MaxValue);
                            }
                        }
                        var texel = (j * ID_SIDE + i) * 4;
                        _ids[texel] = _regions.RegionAt(x, z);
                        _ids[texel + 1] = (ushort)lowEntry;
                        _ids[texel + 2] = (ushort)highEntry;
                        _ids[texel + 3] = (ushort)boundary;
                    }
            }

            // Province -1 means the province has no slot of its own for the rock under the current geology hash.
            private int Entry(int province, int rockID)
            {
                var rock = _rockNames[rockID];
                var key = (_document.ProvinceGeologyHash == _geologyHash && _document.ProvinceSlots.ContainsKey((province, rock)) ? province : -1, rock);
                if (_entryIndex.TryGetValue(key, out var id)) return id;
                if (Entries.Count >= MAX_ENTRIES) throw new InvalidOperationException("Too many rock entries.");
                Entries.Add(key);
                return _entryIndex[key] = Entries.Count;
            }
        }
    }

    /// <summary>The baked rule inputs of one world: the tables in memory and the tiles on demand.</summary>
    internal sealed class TerrainRuleData
    {
        private readonly string _folder;

        internal int TilesX { get; }
        internal int TilesZ { get; }
        internal int FieldSide { get; }
        internal int Spacing { get; }
        internal string InputKey { get; }
        internal string TablesKey { get; }
        internal string PaletteHash { get; }
        internal uint[] RegionTable { get; }
        internal uint[] RockTable { get; }
        internal int MissingVariants { get; }
        internal IReadOnlyList<(int Province, string Rock)> RockEntries { get; }   // entry e (1-based) is row e of RockTable; province -1 means no province override

        internal TerrainRuleData(string folder, int tilesX, int tilesZ, int fieldSide, int spacing, string inputKey, string tablesKey,
            string paletteHash, uint[] regionTable, uint[] rockTable, int missingVariants,
            IReadOnlyList<(int Province, string Rock)> rockEntries)
        {
            _folder = folder; TilesX = tilesX; TilesZ = tilesZ; FieldSide = fieldSide; Spacing = spacing;
            InputKey = inputKey; TablesKey = tablesKey; PaletteHash = paletteHash;
            RegionTable = regionTable; RockTable = rockTable; MissingVariants = missingVariants;
            RockEntries = rockEntries;
        }

        /// <summary>Copies the tile's RGBA8 field map and RGBA16 ID map; false when the tile has no file (no land).</summary>
        internal bool TryReadTile(int tx, int tz, byte[] fields, ushort[] ids)
        {
            if ((uint)tx >= (uint)TilesX || (uint)tz >= (uint)TilesZ) throw new ArgumentOutOfRangeException(nameof(tx));
            var path = Path.Combine(_folder, $"tile_{tx}_{tz}.bin");
            if (!File.Exists(path)) return false;
            var payload = TerrainRuleBake.ReadFile(path);
            if (payload.Length != 4 + fields.Length + ids.Length * 2 || BitConverter.ToInt32(payload, 0) != TerrainRuleBake.FORMAT)
                throw new InvalidDataException("Invalid terrain rule tile.");
            Buffer.BlockCopy(payload, 4, fields, 0, fields.Length);
            Buffer.BlockCopy(payload, 4 + fields.Length, ids, 0, ids.Length * 2);
            return true;
        }
    }
}
