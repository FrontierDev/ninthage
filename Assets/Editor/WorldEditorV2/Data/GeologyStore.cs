using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    internal static class GeologyStore
    {
        private const int FORMAT = 3;
        private const int MAX_BYTES = 1024 * 1024;

        internal static string StorePath(string sourceKey)
        {
            if (!GeologyDocument.ValidSourceKey(sourceKey))
                throw new ArgumentException("Invalid geology source identity.", nameof(sourceKey));
            return Path.GetFullPath(Path.Combine("WorldAuthoring", "Geology", sourceKey + ".bin"));
        }

        internal static string Save(GeologyDocument document, string expectedHash)
        {
            if (!document.HasRegions)
                throw new InvalidOperationException("Regenerate terrain-constrained geological regions before saving.");
            var path = StorePath(document.SourceKey);
            using var payload = new MemoryStream();
            using (var w = new BinaryWriter(payload, Encoding.UTF8, true))
                Write(w, document);
            var bytes = payload.ToArray();
            if (bytes.Length + 32 > MAX_BYTES)
                throw new InvalidDataException("Geology document exceeds size limit.");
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
                var next = WorldPipelineCheckpoints.HashFile(temp);
                var actual = File.Exists(path) ? WorldPipelineCheckpoints.HashFile(path) : null;
                if (actual != expectedHash)
                    throw new IOException("Geology document changed on disk. Reload before saving.");
                if (actual == null) File.Move(temp, path);
                else File.Replace(temp, path, null);
                return next;
            }
            finally
            {
                if (File.Exists(temp))
                    try { File.Delete(temp); }
                    catch (IOException e) { Debug.LogWarning(e.Message); }
                    catch (UnauthorizedAccessException e) { Debug.LogWarning(e.Message); }
            }
        }

        internal static GeologyDocument Open(WorldAuthoringDefinition world, string sourceKey,
            out string fileHash)
        {
            fileHash = null;
            var path = StorePath(sourceKey);
            if (!File.Exists(path)) return null;
            var length = new FileInfo(path).Length;
            if (length <= 32 || length > MAX_BYTES)
                throw new InvalidDataException("Invalid geology document size.");
            var bytes = File.ReadAllBytes(path);
            if (bytes.LongLength != length)
                throw new IOException("Geology document changed while opening.");
            using var sha = SHA256.Create();
            var digest = sha.ComputeHash(bytes, 0, bytes.Length - 32);
            for (var i = 0; i < 32; i++)
                if (digest[i] != bytes[bytes.Length - 32 + i])
                    throw new InvalidDataException("Geology checksum mismatch.");
            using var stream = new MemoryStream(bytes, 0, bytes.Length - 32, false);
            using var r = new BinaryReader(stream, Encoding.UTF8);
            try
            {
                var result = Read(r, world, sourceKey);
                if (stream.Position != stream.Length)
                    throw new InvalidDataException("Unexpected geology document suffix.");
                fileHash = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
                return result;
            }
            catch (ArgumentException e)
            {
                throw new InvalidDataException("Invalid saved geology document.", e);
            }
        }

        private static void Write(BinaryWriter w, GeologyDocument d)
        {
            w.Write(FORMAT); w.Write(d.SourceKey);
            w.Write(d.MinX); w.Write(d.MinZ); w.Write(d.Width); w.Write(d.Depth);
            var s = d.Applied;
            w.Write(s.Seed); w.Write(s.ProvinceSpacing); w.Write(s.Elongation); w.Write(s.Azimuth);
            w.Write(s.TransitionWidth);
            w.Write(d.RockCount);
            for (var i = 0; i < d.RockCount; i++)
            {
                var rock = d.GetRock(i);
                w.Write(rock.Name); w.Write(rock.Colour); w.Write(rock.Hydraulic);
                w.Write(rock.Wind); w.Write(rock.Weathering); w.Write(rock.Competence); w.Write(rock.Fracture);
            }
            w.Write(d.FormationCount);
            for (var i = 0; i < d.FormationCount; i++)
            {
                var f = d.GetFormation(i);
                w.Write(f.Name); w.Write(f.BeddingIntensity); w.Write(f.LayerCount);
                for (var j = 0; j < f.LayerCount; j++)
                {
                    var layer = f.GetLayer(j);
                    w.Write(layer.RockID); w.Write(layer.Thickness);
                }
            }
            w.Write(d.ProvinceCount);
            for (var i = 0; i < d.ProvinceCount; i++)
            {
                var p = d.GetProvince(i);
                w.Write(p.FormationID); w.Write(p.X); w.Write(p.Y); w.Write(p.Z);
                w.Write(p.DipAzimuth); w.Write(p.Dip); w.Write(p.FoldAmplitude);
                w.Write(p.FoldWavelength); w.Write(p.Phase);
            }
            w.Write(d.Regions.Width); w.Write(d.Regions.Depth);
            for (var z=0;z<d.Regions.Depth;z++)
            for (var x=0;x<d.Regions.Width;x++)
                w.Write(d.Regions.IDAt(x,z));
        }

        private static int Count(BinaryReader r, int maximum)
        {
            var count = r.ReadInt32();
            if (count < 1 || count > maximum)
                throw new InvalidDataException("Invalid geology element count.");
            return count;
        }

        private static GeologyDocument Read(BinaryReader r, WorldAuthoringDefinition world, string sourceKey)
        {
            var version = r.ReadInt32();
            if ((version != 1 && version != 2 && version != FORMAT) || r.ReadString() != sourceKey
                || r.ReadDouble() != world.MinX || r.ReadDouble() != world.MinZ
                || r.ReadDouble() != world.Width || r.ReadDouble() != world.Depth)
                throw new InvalidDataException("Geology source, footprint or format differs.");
            var seed = r.ReadInt32();
            var spacing = r.ReadSingle(); var elongation = r.ReadSingle(); var azimuth = r.ReadSingle();
            if (version < 3) { _ = r.ReadSingle(); _ = r.ReadSingle(); }
            var settings = new GeologyDocument.Settings(seed, spacing, elongation, azimuth, r.ReadSingle());
            if (version == 2) _ = r.ReadSingle();
            var rocks = new GeologyDocument.Rock[Count(r, GeologyDocument.MAX_ROCKS)];
            for (var i = 0; i < rocks.Length; i++)
                rocks[i] = new GeologyDocument.Rock(r.ReadString(), r.ReadUInt32(), r.ReadSingle(),
                    r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            var formations = new GeologyDocument.Formation[Count(r, GeologyDocument.MAX_FORMATIONS)];
            for (var i = 0; i < formations.Length; i++)
            {
                var name = r.ReadString();
                var bedding = r.ReadSingle();
                var layers = new GeologyDocument.Layer[Count(r, GeologyDocument.MAX_LAYERS)];
                for (var j = 0; j < layers.Length; j++)
                    layers[j] = new GeologyDocument.Layer(r.ReadInt32(), r.ReadSingle());
                formations[i] = new GeologyDocument.Formation(name, bedding, layers);
            }
            var provinces = new GeologyDocument.Province[Count(r, GeologyDocument.MAX_PROVINCES)];
            for (var i = 0; i < provinces.Length; i++)
            {
                var formation = r.ReadInt32();
                var x = r.ReadDouble(); var y = r.ReadDouble(); var z = r.ReadDouble();
                var dipAzimuth = r.ReadSingle(); var dip = r.ReadSingle();
                var amplitude = r.ReadSingle(); var wavelength = r.ReadSingle(); var phase = r.ReadSingle();
                if (version == 2) { _ = r.ReadSingle(); _ = r.ReadSingle(); }
                provinces[i] = new GeologyDocument.Province(formation, x, y, z, dipAzimuth, dip,
                    amplitude, wavelength, phase);
            }
            GeologyRegionGrid regions = null;
            if (version == 3)
            {
                var width = r.ReadInt32(); var depth = r.ReadInt32();
                if (width < 2 || width > GeologyStructuralField.MAX_AXIS
                    || depth < 2 || depth > GeologyStructuralField.MAX_AXIS)
                    throw new InvalidDataException("Invalid geological region dimensions.");
                var labels = r.ReadBytes(checked(width * depth));
                if (labels.Length != width * depth) throw new InvalidDataException("Incomplete geological region lattice.");
                regions = new GeologyRegionGrid(width, depth, labels);
            }
            return new GeologyDocument(world, sourceKey, settings, rocks, formations, provinces, regions);
        }
    }
}
