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
        private const int FORMAT = 1;
        private const int MAX_BYTES = 128 * 1024 * 1024;

        internal static string StorePath(string sourceKey)
        {
            if (!GeologyDocument.ValidSourceKey(sourceKey))
                throw new ArgumentException("Invalid zone source identity.", nameof(sourceKey));
            return Path.GetFullPath(Path.Combine("WorldAuthoring", "Zones", sourceKey + ".bin"));
        }

        /// <summary>Gets the path of the exported RGBA raster beside the saved document.</summary>
        internal static string ExportPath(string sourceKey) => Path.ChangeExtension(StorePath(sourceKey), ".png");

        internal static void Save(ZoneDocument document)
        {
            var path = StorePath(document.SourceKey);
            using var payload = new MemoryStream();
            using (var w = new BinaryWriter(payload, Encoding.UTF8, true))
                Write(w, document);
            var bytes = payload.ToArray();
            if (bytes.Length + 32 > MAX_BYTES)
                throw new InvalidDataException("Zone document exceeds size limit.");
            using var sha = SHA256.Create();
            var digest = sha.ComputeHash(bytes);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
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

        /// <summary>Opens the saved document for this world, or returns null when none has been saved.</summary>
        internal static ZoneDocument Open(WorldAuthoringDefinition world, string sourceKey)
        {
            var path = StorePath(sourceKey);
            if (!File.Exists(path)) return null;
            var length = new FileInfo(path).Length;
            if (length <= 32 || length > MAX_BYTES)
                throw new InvalidDataException("Invalid zone document size.");
            var bytes = File.ReadAllBytes(path);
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
            catch (Exception e) when (e is ArgumentException || e is EndOfStreamException)
            {
                throw new InvalidDataException("Invalid saved zone document.", e);
            }
        }

        private static void Write(BinaryWriter w, ZoneDocument d)
        {
            w.Write(FORMAT); w.Write(d.SourceKey);
            w.Write(d.MinX); w.Write(d.MinZ); w.Write(d.WorldWidth); w.Write(d.WorldDepth);
            w.Write(d.Width); w.Write(d.Depth);
            w.Write(d.Zones.Count);
            foreach (var zone in d.Zones) { w.Write(zone.ID); w.Write(zone.Name); }
            w.Write(d.Subzones.Count);
            foreach (var s in d.Subzones)
            {
                w.Write(s.ZoneID); w.Write(s.ID); w.Write(s.Name); w.Write(s.MusicID); w.Write(s.EnvironmentID);
            }
            var nodes = d.Nodes;
            var start = 0;
            while (start < nodes.Length)
            {
                var end = start + 1;
                while (end < nodes.Length && Same(nodes[end], nodes[start])) end++;
                w.Write(end - start);
                w.Write(nodes[start].r); w.Write(nodes[start].g); w.Write(nodes[start].b); w.Write(nodes[start].a);
                start = end;
            }
        }

        private static ZoneDocument Read(BinaryReader r, WorldAuthoringDefinition world, string sourceKey)
        {
            if (r.ReadInt32() != FORMAT || r.ReadString() != sourceKey)
                throw new InvalidDataException("Unsupported zone document.");
            var minX = r.ReadDouble(); var minZ = r.ReadDouble();
            var worldWidth = r.ReadDouble(); var worldDepth = r.ReadDouble();
            var width = r.ReadInt32(); var depth = r.ReadInt32();
            if (minX != world.MinX || minZ != world.MinZ || worldWidth != world.Width || worldDepth != world.Depth
                || width != ZoneDocument.NodeCount(worldWidth) || depth != ZoneDocument.NodeCount(worldDepth))
                throw new InvalidDataException("Saved zones do not match the current world footprint.");
            var nodes = new Color32[checked(width * depth)];
            var document = new ZoneDocument(sourceKey, minX, minZ, worldWidth, worldDepth, nodes);

            var zones = new List<ZoneDocument.Zone>();
            var zoneCount = r.ReadInt32();
            if (zoneCount < 0 || zoneCount > ZoneDocument.MAX_ID) throw new InvalidDataException("Invalid zone count.");
            for (var i = 0; i < zoneCount; i++)
            {
                var id = r.ReadByte(); var name = r.ReadString();
                if (id == 0 || name.Length > ZoneDocument.MAX_NAME_LENGTH || zones.Exists(z => z.ID == id))
                    throw new InvalidDataException("Invalid zone.");
                zones.Add(new ZoneDocument.Zone(id, name));
            }
            var subzones = new List<ZoneDocument.Subzone>();
            var subzoneCount = r.ReadInt32();
            if (subzoneCount < 0 || subzoneCount > ZoneDocument.MAX_ID * ZoneDocument.MAX_ID)
                throw new InvalidDataException("Invalid subzone count.");
            for (var i = 0; i < subzoneCount; i++)
            {
                var zoneID = r.ReadByte(); var id = r.ReadByte(); var name = r.ReadString();
                var music = r.ReadByte(); var environment = r.ReadByte();
                if (id == 0 || name.Length > ZoneDocument.MAX_NAME_LENGTH || !zones.Exists(z => z.ID == zoneID)
                    || subzones.Exists(s => s.ZoneID == zoneID && s.ID == id))
                    throw new InvalidDataException("Invalid subzone.");
                subzones.Add(new ZoneDocument.Subzone(zoneID, id, name, music, environment));
            }
            document.Restore(zones, subzones);

            var position = 0;
            while (position < nodes.Length)
            {
                var run = r.ReadInt32();
                var node = new Color32(r.ReadByte(), r.ReadByte(), r.ReadByte(), r.ReadByte());
                if (run <= 0 || run > nodes.Length - position
                    || node.r == 0 && node.g != 0
                    || node.g != 0 && document.FindSubzone(node.r, node.g) == null
                    || node.r != 0 && document.FindZone(node.r) == null)
                    throw new InvalidDataException("Invalid zone raster.");
                for (var i = 0; i < run; i++) nodes[position + i] = node;
                position += run;
            }
            return document;
        }

        private static bool Same(Color32 a, Color32 b) => a.r == b.r && a.g == b.g && a.b == b.b && a.a == b.a;
    }
}
