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
        private const int FORMAT = 1;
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

        private static void Write(BinaryWriter w, TerrainTextureDocument d)
        {
            w.Write(FORMAT); w.Write(d.SourceKey);
            w.Write(d.Sets.Count);
            foreach (var set in d.Sets)
            {
                w.Write(set.ID); w.Write(set.Name); w.Write(set.Slots.Count);
                foreach (var slot in set.Slots) { w.Write(slot.Name); w.Write(slot.LayerGuid); }
            }
            w.Write(d.RockSets.Count);
            foreach (var pair in d.RockSets.OrderBy(p => p.Key, StringComparer.Ordinal)) { w.Write(pair.Key); w.Write(pair.Value); }
            w.Write(d.ProvinceGeologyHash ?? "");
            w.Write(d.ProvinceRockSets.Count);
            foreach (var pair in d.ProvinceRockSets.OrderBy(p => p.Key.Province).ThenBy(p => p.Key.Rock, StringComparer.Ordinal))
            { w.Write(pair.Key.Province); w.Write(pair.Key.Rock); w.Write(pair.Value); }
            w.Write(d.BiomeSets.Count);
            foreach (var pair in d.BiomeSets.OrderBy(p => p.Key)) { w.Write(pair.Key); w.Write(pair.Value); }
            var grid = d.Regions;
            w.Write(grid != null);
            if (grid == null) return;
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
            w.Write(d.RegionSets.Count);
            foreach (var pair in d.RegionSets.OrderBy(p => p.Key)) { w.Write(pair.Key); w.Write(pair.Value); }
        }

        private static TerrainTextureDocument Read(BinaryReader r, string sourceKey)
        {
            if (r.ReadInt32() != FORMAT || r.ReadString() != sourceKey)
                throw new InvalidDataException("Terrain texture source or format differs.");
            var document = new TerrainTextureDocument(sourceKey);
            var setCount = r.ReadInt32();
            if (setCount < 0 || setCount > TerrainTextureDocument.MAX_SETS) throw new InvalidDataException("Invalid texture set count.");
            var previous = 0;
            for (var i = 0; i < setCount; i++)
            {
                var id = r.ReadByte();
                if (id <= previous) throw new InvalidDataException("Texture sets are not in ascending order.");
                previous = id;
                document.AddSet(id, r.ReadString());
                var slotCount = r.ReadInt32();
                if (slotCount < 0 || slotCount > TerrainTextureDocument.MAX_SLOTS) throw new InvalidDataException("Invalid texture slot count.");
                for (var s = 0; s < slotCount; s++)
                {
                    var slotName = r.ReadString();
                    var guid = r.ReadString();
                    document.AddSlot(id, slotName);
                    document.SetSlotLayer(id, s, guid);
                }
            }
            var rockCount = r.ReadInt32();
            if (rockCount < 0) throw new InvalidDataException("Invalid rock assignment count.");
            for (var i = 0; i < rockCount; i++)
            {
                var rock = r.ReadString(); var set = r.ReadByte();
                if (set == 0 || !document.SetRockSet(rock, set)) throw new InvalidDataException("Invalid rock assignment.");
            }
            var hash = r.ReadString();
            var overrideCount = r.ReadInt32();
            if (overrideCount < 0 || overrideCount > 0 && hash.Length == 0 || overrideCount == 0 && hash.Length != 0)
                throw new InvalidDataException("Invalid province override header.");
            for (var i = 0; i < overrideCount; i++)
            {
                var province = r.ReadInt32(); var rock = r.ReadString(); var set = r.ReadByte();
                if (set == 0 || !document.SetProvinceRockSet(hash, province, rock, set))
                    throw new InvalidDataException("Invalid province override.");
            }
            var biomeCount = r.ReadInt32();
            if (biomeCount < 0) throw new InvalidDataException("Invalid biome assignment count.");
            for (var i = 0; i < biomeCount; i++)
            {
                var biome = r.ReadUInt16(); var set = r.ReadByte();
                if (set == 0 || !document.SetBiomeSet(biome, set)) throw new InvalidDataException("Invalid biome assignment.");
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
                    var region = r.ReadUInt16(); var set = r.ReadByte();
                    if (set == 0 || !document.SetRegionSet(region, set)) throw new InvalidDataException("Invalid region assignment.");
                }
            }
            document.ResetVersion();
            return document;
        }
    }
}
