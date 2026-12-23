using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    internal static class TerrainTextureStore
    {
        private const int FORMAT = 4;
        private const int LEGACY_FORMAT = 3, LEGACY_GROUND_COVERS = 6;   // format 3 has no Snow or Ice slots, main covers or rules
        private const int MAX_BYTES = 128 * 1024 * 1024;

        internal static string StorePath(string sourceKey)
        {
            if (!GeologyDocument.ValidSourceKey(sourceKey))
                throw new ArgumentException("Invalid terrain texture source identity.", nameof(sourceKey));
            return Path.GetFullPath(Path.Combine("WorldAuthoring", "TerrainTextures", sourceKey + ".bin"));
        }

        internal static void Save(TerrainTextureDocument document)
        {
            var path = StorePath(document.SourceKey);
            using var payload = new MemoryStream();
            using (var w = new BinaryWriter(payload, Encoding.UTF8, true))
                Write(w, document);
            var bytes = payload.ToArray();
            if (bytes.LongLength + 32 > MAX_BYTES)
                throw new InvalidDataException("Terrain texture document exceeds size limit.");
            using var sha = SHA256.Create();
            var digest = sha.ComputeHash(bytes);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            using var lease = new FileStream(path + ".lock", FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Write(digest, 0, digest.Length);
                    stream.Flush(true);
                }
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally
            {
                if (File.Exists(temp))
                    try { File.Delete(temp); }
                    catch (IOException e) { Debug.LogWarning(e.Message); }
                    catch (UnauthorizedAccessException e) { Debug.LogWarning(e.Message); }
            }
        }

        internal static TerrainTextureDocument Open(string sourceKey)
        {
            var path = StorePath(sourceKey);
            if (!File.Exists(path)) return null;
            var length = new FileInfo(path).Length;
            if (length <= 32 || length > MAX_BYTES)
                throw new InvalidDataException("Invalid terrain texture document size.");
            var bytes = File.ReadAllBytes(path);
            if (bytes.LongLength != length)
                throw new IOException("Terrain texture document changed while opening.");
            using var sha = SHA256.Create();
            var digest = sha.ComputeHash(bytes, 0, bytes.Length - 32);
            for (var i = 0; i < 32; i++)
                if (digest[i] != bytes[bytes.Length - 32 + i])
                    throw new InvalidDataException("Terrain texture checksum mismatch.");
            using var stream = new MemoryStream(bytes, 0, bytes.Length - 32, false);
            using var r = new BinaryReader(stream, Encoding.UTF8);
            try
            {
                var result = Read(r, sourceKey);
                if (stream.Position != stream.Length)
                    throw new InvalidDataException("Unexpected terrain texture document suffix.");
                return result;
            }
            catch (EndOfStreamException e)
            {
                throw new InvalidDataException("Truncated terrain texture document.", e);
            }
            catch (ArgumentException e)
            {
                throw new InvalidDataException("Invalid saved terrain texture document.", e);
            }
        }

        internal static void Write(BinaryWriter w, TerrainTextureDocument d)
        {
            w.Write(FORMAT); w.Write(d.SourceKey);
            w.Write(d.RockSlots.Count);
            foreach (var pair in d.RockSlots.OrderBy(p => p.Key, StringComparer.Ordinal)) { w.Write(pair.Key); WriteSlots(w, pair.Value); }
            w.Write(d.ProvinceGeologyHash ?? "");
            w.Write(d.ProvinceSlots.Count);
            foreach (var pair in d.ProvinceSlots.OrderBy(p => p.Key.Province).ThenBy(p => p.Key.Rock, StringComparer.Ordinal))
            { w.Write(pair.Key.Province); w.Write(pair.Key.Rock); WriteSlots(w, pair.Value); }
            w.Write(d.BiomeSlots.Count);
            foreach (var pair in d.BiomeSlots.OrderBy(p => p.Key)) { w.Write(pair.Key); WriteSlots(w, pair.Value); }
            w.Write(d.MainCovers.Count);
            foreach (var pair in d.MainCovers.OrderBy(p => p.Key)) { w.Write(pair.Key); w.Write((byte)pair.Value); }
            var grid = d.Regions;
            w.Write(grid != null);
            if (grid != null) WriteRegions(w, d, grid);
            foreach (var value in d.Rules.ToArray()) w.Write(value);
        }

        private static void WriteRegions(BinaryWriter w, TerrainTextureDocument d, BiomeRegionGrid grid)
        {
            w.Write(grid.MinX); w.Write(grid.MinZ); w.Write(grid.WorldWidth); w.Write(grid.WorldDepth);
            w.Write(grid.Width); w.Write(grid.Depth); w.Write(grid.MinRegionKm2);
            var labels = grid.CopyLabels();
            var raw = new byte[labels.Length * 2];
            for (var i = 0; i < labels.Length; i++) { raw[2 * i] = (byte)labels[i]; raw[2 * i + 1] = (byte)(labels[i] >> 8); }
            w.Write(raw);
            w.Write(grid.RegionCount);
            for (ushort id = 1; id <= grid.RegionCount; id++)
            {
                var region = grid.GetRegion(id);
                w.Write(region.ID); w.Write(region.BiomeID); w.Write(region.Cells);
                w.Write(region.CentroidX); w.Write(region.CentroidZ);
            }
            w.Write(d.RegionEnvironmentHash);
            w.Write(d.RegionSlots.Count);
            foreach (var pair in d.RegionSlots.OrderBy(p => p.Key)) { w.Write(pair.Key); WriteSlots(w, pair.Value); }
        }

        private static void WriteSlots(BinaryWriter w, TerrainTextureDocument.SlotVariant[][] slots)
        {
            foreach (var slot in slots)
            {
                w.Write((byte)slot.Length);
                foreach (var variant in slot) { w.Write(variant.MaterialGuid); w.Write(variant.Weight); }
            }
        }

        private static TerrainTextureDocument.SlotVariant[][] ReadSlots(BinaryReader r, int count)
        {
            var slots = new TerrainTextureDocument.SlotVariant[count][];
            for (var i = 0; i < count; i++)
            {
                var variants = new TerrainTextureDocument.SlotVariant[r.ReadByte()];
                for (var v = 0; v < variants.Length; v++) variants[v] = new TerrainTextureDocument.SlotVariant(r.ReadString(), r.ReadByte());
                slots[i] = variants;
            }
            return slots;
        }

        private static TerrainTextureDocument Read(BinaryReader r, string sourceKey)
        {
            var format = r.ReadInt32();
            if (format == 1 || format == 2)
                throw new InvalidDataException("These texture assignments use TerrainLayers, which terrain materials replace. Discard them and assign terrain materials.");
            if (format != LEGACY_FORMAT && format != FORMAT || r.ReadString() != sourceKey)
                throw new InvalidDataException("Terrain texture source or format differs.");
            var coverSlots = format == LEGACY_FORMAT ? LEGACY_GROUND_COVERS : TerrainTextureDocument.GROUND_COVERS;
            var document = new TerrainTextureDocument(sourceKey);
            var rockCount = r.ReadInt32();
            if (rockCount < 0) throw new InvalidDataException("Invalid rock assignment count.");
            for (var i = 0; i < rockCount; i++)
            {
                var rock = r.ReadString();
                var slots = ReadSlots(r, TerrainTextureDocument.ROCK_SURFACES);
                if (!SetAll(slots, (slot, variants) => document.SetRockSlot(rock, (TerrainTextureDocument.RockSurface)slot, variants)))
                    throw new InvalidDataException("Invalid rock assignment.");
            }
            var hash = r.ReadString();
            var overrideCount = r.ReadInt32();
            if (overrideCount < 0 || overrideCount > 0 && hash.Length == 0 || overrideCount == 0 && hash.Length != 0)
                throw new InvalidDataException("Invalid province override header.");
            for (var i = 0; i < overrideCount; i++)
            {
                var province = r.ReadInt32(); var rock = r.ReadString();
                var slots = ReadSlots(r, TerrainTextureDocument.ROCK_SURFACES);
                if (!SetAll(slots, (slot, variants) => document.SetProvinceSlot(hash, province, rock, (TerrainTextureDocument.RockSurface)slot, variants)))
                    throw new InvalidDataException("Invalid province override.");
            }
            var biomeCount = r.ReadInt32();
            if (biomeCount < 0) throw new InvalidDataException("Invalid biome assignment count.");
            for (var i = 0; i < biomeCount; i++)
            {
                var biome = r.ReadUInt16();
                var slots = ReadSlots(r, coverSlots);
                if (!SetAll(slots, (slot, variants) => document.SetBiomeSlot(biome, (TerrainTextureDocument.GroundCover)slot, variants))) throw new InvalidDataException("Invalid biome assignment.");
            }
            if (format == FORMAT)
            {
                var mainCoverCount = r.ReadInt32();
                if (mainCoverCount < 0) throw new InvalidDataException("Invalid main cover count.");
                for (var i = 0; i < mainCoverCount; i++)
                {
                    var biome = r.ReadUInt16();
                    if (document.MainCovers.ContainsKey(biome)) throw new InvalidDataException("Duplicate main cover.");
                    document.RestoreMainCover(biome, (TerrainTextureDocument.GroundCover)r.ReadByte());
                }
            }
            if (r.ReadBoolean())
            {
                double minX = r.ReadDouble(), minZ = r.ReadDouble(), worldWidth = r.ReadDouble(), worldDepth = r.ReadDouble();
                int width = r.ReadInt32(), depth = r.ReadInt32();
                var minArea = r.ReadSingle();
                if (width < 2 || width > 4096 || depth < 2 || depth > 4096) throw new InvalidDataException("Invalid biome region grid size.");
                var raw = r.ReadBytes(width * depth * 2);
                if (raw.Length != width * depth * 2) throw new EndOfStreamException();
                var labels = new ushort[width * depth];
                for (var i = 0; i < labels.Length; i++) labels[i] = (ushort)(raw[2 * i] | raw[2 * i + 1] << 8);
                var regionCount = r.ReadInt32();
                if (regionCount < 0 || regionCount > ushort.MaxValue) throw new InvalidDataException("Invalid biome region count.");
                var regions = new BiomeRegionGrid.Region[regionCount];
                for (var i = 0; i < regionCount; i++)
                    regions[i] = new BiomeRegionGrid.Region(r.ReadUInt16(), r.ReadUInt16(), r.ReadInt32(), r.ReadDouble(), r.ReadDouble());
                document.ReplaceRegions(new BiomeRegionGrid(minX, minZ, worldWidth, worldDepth, width, depth, minArea, labels, regions), r.ReadString());
                var regionSetCount = r.ReadInt32();
                if (regionSetCount < 0) throw new InvalidDataException("Invalid region assignment count.");
                for (var i = 0; i < regionSetCount; i++)
                {
                    var region = r.ReadUInt16();
                    var slots = ReadSlots(r, coverSlots);
                    if (!SetAll(slots, (slot, variants) => document.SetRegionSlot(region, (TerrainTextureDocument.GroundCover)slot, variants))) throw new InvalidDataException("Invalid region assignment.");
                }
            }
            if (format == FORMAT)
            {
                var values = new float[TerrainTextureDocument.PaintRules.COUNT];
                for (var i = 0; i < values.Length; i++) values[i] = r.ReadSingle();
                document.SetRules(new TerrainTextureDocument.PaintRules(values));
            }
            document.ResetVersion();
            return document;
        }

        // Applies every non-empty slot; false when the entry is empty or an assignment changed nothing.
        private static bool SetAll(TerrainTextureDocument.SlotVariant[][] slots, Func<int, TerrainTextureDocument.SlotVariant[], bool> set)
        {
            var any = false;
            for (var slot = 0; slot < slots.Length; slot++)
            {
                if (slots[slot].Length == 0) continue;
                if (!set(slot, slots[slot])) return false;
                any = true;
            }
            return any;
        }
    }
}
