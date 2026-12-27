using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    internal static class ZoneStore
    {
        private const int FORMAT = 6;
        private const int MAX_LEGACY_MARKERS = 1024;
        private const int MAX_BYTES = 128 * 1024 * 1024;

        internal static string StorePath(string sourceKey)
        {
            if (!GeologyDocument.ValidSourceKey(sourceKey))
                throw new ArgumentException("Invalid zone source identity.", nameof(sourceKey));
            return Path.GetFullPath(Path.Combine("WorldAuthoring", "Zones", sourceKey + ".bin"));
        }

        internal static string ExportPath(string sourceKey) => Path.ChangeExtension(StorePath(sourceKey), ".png");

        internal static void Save(ZoneDocument document)
        {
            var path = StorePath(document.SourceKey);
            using var payload = new MemoryStream();
            using (var w = new BinaryWriter(payload, Encoding.UTF8, true))
                Write(w, document);
            var bytes = payload.ToArray();
            if (bytes.LongLength + 32 > MAX_BYTES)
                throw new InvalidDataException("Zone document exceeds size limit.");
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

        internal static ZoneDocument Open(WorldAuthoringDefinition world, string sourceKey)
        {
            var path = StorePath(sourceKey);
            if (!File.Exists(path)) return null;
            var length = new FileInfo(path).Length;
            if (length <= 32 || length > MAX_BYTES)
                throw new InvalidDataException("Invalid zone document size.");
            var bytes = File.ReadAllBytes(path);
            if (bytes.LongLength != length)
                throw new IOException("Zone document changed while opening.");
            using var sha = SHA256.Create();
            var digest = sha.ComputeHash(bytes, 0, bytes.Length - 32);
            for (var i = 0; i < 32; i++)
                if (digest[i] != bytes[bytes.Length - 32 + i])
                    throw new InvalidDataException("Zone checksum mismatch.");
            using var stream = new MemoryStream(bytes, 0, bytes.Length - 32, false);
            using var r = new BinaryReader(stream, Encoding.UTF8);
            try
            {
                var result = Read(r, world, sourceKey);
                if (stream.Position != stream.Length)
                    throw new InvalidDataException("Unexpected zone document suffix.");
                return result;
            }
            catch (EndOfStreamException e)
            {
                throw new InvalidDataException("Truncated zone document.", e);
            }
            catch (ArgumentException e)
            {
                throw new InvalidDataException("Invalid saved zone document.", e);
            }
        }

        /// <summary>The names of all zones in every saved zone document, sorted. A document that can't be read is left out.</summary>
        internal static List<string> AllNames()
        {
            var names = new SortedSet<string>();
            var folder = Path.GetFullPath(Path.Combine("WorldAuthoring", "Zones"));
            if (Directory.Exists(folder))
                foreach (var path in Directory.GetFiles(folder, "*.bin"))
                    try { ReadNames(path, names); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { Debug.LogWarning(e.Message); }
            return new List<string>(names);
        }

        // The start of a document only: the names come before the raster.
        private static void ReadNames(string path, SortedSet<string> names)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var r = new BinaryReader(stream, Encoding.UTF8);
            var format = r.ReadInt32();
            if (format < 1 || format > FORMAT) throw new InvalidDataException($"Zone document {Path.GetFileName(path)} has an unknown format.");
            _ = r.ReadString();                               // source
            for (var i = 0; i < 4; i++) _ = r.ReadDouble();   // footprint
            for (var i = 0; i < 2; i++) _ = r.ReadInt32();    // raster size
            var count = r.ReadInt32();
            if (count < 0 || count > ZoneDocument.MAX_ID) throw new InvalidDataException($"Zone document {Path.GetFileName(path)} has an invalid zone count.");
            for (var i = 0; i < count; i++)
            {
                _ = r.ReadByte();
                names.Add(r.ReadString());
                if (format >= 3 && r.ReadBoolean())
                {
                    _ = r.ReadDouble(); _ = r.ReadDouble();
                    if (format == 3) _ = r.ReadSingle();
                }
                if (format == 4) _ = r.ReadSingle();
            }
        }

        private static bool InFootprint(WorldAuthoringDefinition world, double x, double z)
            => x >= world.MinX && x <= world.MinX + world.Width && z >= world.MinZ && z <= world.MinZ + world.Depth;

        private static void Write(BinaryWriter w, ZoneDocument d)
        {
            w.Write(FORMAT); w.Write(d.SourceKey);
            w.Write(d.MinX); w.Write(d.MinZ); w.Write(d.WorldWidth); w.Write(d.WorldDepth);
            w.Write(d.Width); w.Write(d.Depth);
            w.Write(d.Zones.Count);
            foreach (var zone in d.Zones)
            {
                w.Write(zone.ID); w.Write(zone.Name); w.Write(zone.Placed);
                if (zone.Placed) { w.Write(zone.MarkerX); w.Write(zone.MarkerZ); }
            }
            w.Write(d.Subzones.Count);
            foreach (var s in d.Subzones)
            {
                w.Write(s.ZoneID); w.Write(s.ID); w.Write(s.Name); w.Write(s.MusicID); w.Write(s.EnvironmentID);
            }
            var nodes = d.Nodes;
            for (var i = 0; i < nodes.Length;)
            {
                var node = nodes[i];
                var end = i + 1;
                while (end < nodes.Length && nodes[end].r == node.r && nodes[end].g == node.g
                    && nodes[end].b == node.b && nodes[end].a == node.a) end++;
                w.Write(end - i); w.Write(node.r); w.Write(node.g); w.Write(node.b); w.Write(node.a);
                i = end;
            }
        }

        private static ZoneDocument Read(BinaryReader r, WorldAuthoringDefinition world, string sourceKey)
        {
            var format = r.ReadInt32();
            if (format < 1 || format > FORMAT || r.ReadString() != sourceKey
                || r.ReadDouble() != world.MinX || r.ReadDouble() != world.MinZ
                || r.ReadDouble() != world.Width || r.ReadDouble() != world.Depth)
                throw new InvalidDataException("Zone source, footprint or format differs.");
            var width = ZoneDocument.NodeCount(world.Width);
            var depth = ZoneDocument.NodeCount(world.Depth);
            if (r.ReadInt32() != width || r.ReadInt32() != depth)
                throw new InvalidDataException("Zone raster dimensions differ.");
            var zones = new List<ZoneDocument.Zone>();
            var zoneCount = r.ReadInt32();
            if (zoneCount < 0 || zoneCount > ZoneDocument.MAX_ID)
                throw new InvalidDataException("Invalid zone count.");
            var seenZones = new bool[ZoneDocument.MAX_ID + 1];
            for (var i = 0; i < zoneCount; i++)
            {
                var id = r.ReadByte();
                var name = r.ReadString();
                if (id == 0 || seenZones[id] || name.Length > ZoneDocument.MAX_NAME_LENGTH)
                    throw new InvalidDataException("Invalid zone.");
                seenZones[id] = true;
                double markerX = double.NaN, markerZ = double.NaN;
                if (format >= 3 && r.ReadBoolean())
                {
                    markerX = r.ReadDouble(); markerZ = r.ReadDouble();
                    if (format == 3) _ = r.ReadSingle();   // the retired per-zone reach
                    if (!InFootprint(world, markerX, markerZ))
                        throw new InvalidDataException("Invalid zone marker.");
                }
                if (format == 4) _ = r.ReadSingle();   // the retired per-zone priority; any value loads
                zones.Add(new ZoneDocument.Zone(id, name, markerX, markerZ));
            }
            var subzones = new List<ZoneDocument.Subzone>();
            var subzoneCount = r.ReadInt32();
            if (subzoneCount < 0 || subzoneCount > ZoneDocument.MAX_ID * ZoneDocument.MAX_ID)
                throw new InvalidDataException("Invalid subzone count.");
            var seenSubzones = new HashSet<int>();
            for (var i = 0; i < subzoneCount; i++)
            {
                var zoneID = r.ReadByte();
                var id = r.ReadByte();
                var name = r.ReadString();
                var music = r.ReadByte();
                var environment = r.ReadByte();
                if (id == 0 || !seenZones[zoneID] || !seenSubzones.Add(zoneID * 256 + id)
                    || name.Length > ZoneDocument.MAX_NAME_LENGTH)
                    throw new InvalidDataException("Invalid subzone.");
                subzones.Add(new ZoneDocument.Subzone((byte)zoneID, id, name, music, environment));
            }
            var nodes = new Color32[width * depth];
            for (var i = 0; i < nodes.Length;)
            {
                var run = r.ReadInt32();
                var colour = new Color32(r.ReadByte(), r.ReadByte(), r.ReadByte(), r.ReadByte());
                if (run <= 0 || run > nodes.Length - i)
                    throw new InvalidDataException("Invalid zone raster run.");
                if ((colour.r == 0 && colour.g != 0) || (colour.r != 0 && !seenZones[colour.r])
                    || (colour.g != 0 && !seenSubzones.Contains(colour.r * 256 + colour.g)))
                    throw new InvalidDataException("Zone raster names an unknown zone or subzone.");
                for (var end = i + run; i < end; i++) nodes[i] = colour;
            }
            if (format == 2)
            {
                var markerCount = r.ReadInt32();
                if (markerCount < 0 || markerCount > MAX_LEGACY_MARKERS)
                    throw new InvalidDataException("Invalid zone marker count.");
                var dropped = 0;
                for (var i = 0; i < markerCount; i++)
                {
                    var zoneID = r.ReadByte();
                    var x = r.ReadDouble(); var z = r.ReadDouble(); _ = r.ReadSingle();
                    if (!seenZones[zoneID] || !InFootprint(world, x, z))
                        throw new InvalidDataException("Invalid zone marker.");
                    var zone = zones.Find(candidate => candidate.ID == zoneID);
                    if (zone.Placed) { dropped++; continue; }
                    zone.MarkerX = x; zone.MarkerZ = z;
                }
                if (dropped > 0) Debug.LogWarning($"Zone document dropped {dropped} extra markers; each zone keeps its first.");
            }
            if (format >= 2 && format <= 5)
            {
                // The retired hand-edit lock runs: validated, then discarded.
                for (var i = 0; i < nodes.Length;)
                {
                    var run = r.ReadInt32();
                    var value = r.ReadByte();
                    if (run <= 0 || run > nodes.Length - i || value > 1)
                        throw new InvalidDataException("Invalid zone lock run.");
                    i += run;
                }
            }
            var document = new ZoneDocument(sourceKey, world.MinX, world.MinZ, world.Width, world.Depth, nodes);
            document.Restore(zones, subzones);
            return document;
        }
    }
}
