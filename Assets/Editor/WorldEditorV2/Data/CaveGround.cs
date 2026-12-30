using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>The ground's world Y at a world X and Z; false where there is none.</summary>
    internal delegate bool GroundAt(float x, float z, out float height);

    /// <summary>
    /// The land a cave's mouth shapes: the approach cut into it and the crag raised out of it (CaveMouth.Ground). The shape is laid
    /// on the land AFTER the export's detail pass, never put into the smooth field the pass works from, so the pass never takes the
    /// cut's floor for the foot of a new cliff (it would throw scree cones out over the land below) and never erodes the cut again.
    /// The tiles under the mouth are written again (TerrainTileReapply.Reshape), so their cliff and talus meshes, form map, roads
    /// and paint are made from the shaped land. One file for each baked cave keeps, for each sample the mouth moves, the smooth
    /// field and the height the land had before, so baking again starts from them and deleting the cave gives them back, and the
    /// height the mouth gives it, which the export and Apply Export Detail lay over their detail (<see cref="Lay"/>).
    /// </summary>
    internal static class CaveGround
    {
        internal const string FOLDER = CaveStore.FOLDER + "/Ground";
        private const int FORMAT = 3;        // 1: the shape went into the smooth field and the detail was held off it; 2: a hold round
                                             // the way kept the heights from the bake, stale after a re-export (straight-edged plates).
                                             // Such a cave is laid no longer and is put right by baking it again
        private const float SAME = 0.005f;   // metres: a sample the mouth moves less than this, and does not hold, is the land's own

        [Serializable]
        private sealed class Sample
        {
            public int X, Z;          // world metres
            public float Smooth;      // the smooth field before the cave
            public float Written;     // the height the terrain held before the cave
            public float Height;      // the height the mouth gives it (format 2)
        }

        [Serializable]
        private sealed class GroundFile
        {
            public int Format = FORMAT;
            public List<Sample> Samples = new();
        }

        private static readonly Dictionary<string, (DateTime Stamp, GroundFile File)> Cache = new();
        private static int _writing = -1;                          // the cave being written: its heights come from _laying, not its file
        private static Dictionary<(int, int), float> _laying;

        private static string PathOf(int id) => $"{FOLDER}/Cave_{id}.json";

        private static GroundFile Read(string path)
        {
            if (!File.Exists(path)) return new GroundFile();
            var stamp = File.GetLastWriteTimeUtc(path);
            if (Cache.TryGetValue(path, out var cached) && cached.Stamp == stamp) return cached.File;
            var file = JsonUtility.FromJson<GroundFile>(File.ReadAllText(path));
            if (file == null || file.Format < 1 || file.Format > FORMAT) file = new GroundFile();
            file.Samples ??= new List<Sample>();
            Cache[path] = (stamp, file);
            return file;
        }

        private static void Save(int id, GroundFile file)
        {
            Directory.CreateDirectory(FOLDER);
            File.WriteAllText(PathOf(id), JsonUtility.ToJson(file));
            Cache.Remove(PathOf(id));
        }

        /// <summary>Whether a cave's ground file is from an older format with samples, which the land must be given back from before baking.</summary>
        internal static bool Stale(int id)
        {
            var file = Read(PathOf(id));
            return file.Format < FORMAT && file.Samples.Count > 0;
        }

        /// <summary>The ground as it was before a cave shaped it, where it did; the ground as it is everywhere else. Null without ground.</summary>
        internal static GroundAt Before(int id, WaterGround ground)
        {
            if (ground == null) return null;
            var file = Read(PathOf(id));
            if (file.Samples.Count == 0 || file.Format < FORMAT) return ground.Height;   // an older file's heights may be stale
            var written = new Dictionary<(int, int), float>();
            foreach (var sample in file.Samples) written[(sample.X, sample.Z)] = sample.Written;
            bool At(int x, int z, out float height) => written.TryGetValue((x, z), out height) || ground.Height(x, z, out height);
            bool Height(float x, float z, out float height) => Bilinear(At, x, z, out height);
            return Height;
        }

        /// <summary>
        /// The land as baking a mouth leaves it: the mouth's heights at every sample, between them as the terrain draws them. It is
        /// what the terrain will hold, since the shape is laid after the detail pass.
        /// </summary>
        internal static GroundAt Predicted(CaveMouths mouth, GroundAt before)
        {
            var heights = new Dictionary<(int, int), float>();
            bool At(int x, int z, out float height)
            {
                if (heights.TryGetValue((x, z), out height)) return true;
                if (!before(x, z, out var was)) return false;
                height = mouth.Ground(x, z, was, out _);
                heights[(x, z)] = height;
                return true;
            }
            bool Height(float x, float z, out float height) => Bilinear(At, x, z, out height);
            return Height;
        }

        private delegate bool SampleAt(int x, int z, out float height);

        private static bool Bilinear(SampleAt at, float x, float z, out float height)
        {
            height = 0f;
            int x0 = Mathf.FloorToInt(x), z0 = Mathf.FloorToInt(z);
            float u = x - x0, v = z - z0;
            if (!at(x0, z0, out var a) || !at(x0 + 1, z0, out var b) || !at(x0, z0 + 1, out var c) || !at(x0 + 1, z0 + 1, out var d)) return false;
            height = Mathf.Lerp(Mathf.Lerp(a, b, u), Mathf.Lerp(c, d, u), v);
            return true;
        }

        /// <summary>
        /// Shapes the land at a cave's mouth and writes the tiles under it again, starting from the land as it was before the cave,
        /// so a bake can be repeated. A cave baked the old way (format 1) is first removed, so its land is given back whole. Adds
        /// what it did to notes. False when it could not run (the open scenes were not saved), and then nothing has changed.
        /// </summary>
        internal static bool Write(Cave cave, CaveMouths mouth, List<string> notes)
        {
            var old = Read(PathOf(cave.ID));
            if (old.Format < FORMAT && old.Samples.Count > 0)
            {
                // Baked the old way: the detail pass also moved land the file does not know (scree thrown out from the cut), so the
                // land is first given back whole, then shaped from there.
                notes.AddRange(Remove(cave));
                if (File.Exists(PathOf(cave.ID))) return false;   // the open scenes were not saved
                old = new GroundFile();
            }
            var originals = new Dictionary<(int, int), Sample>();
            foreach (var sample in old.Samples) originals[(sample.X, sample.Z)] = sample;
            var before = new HashSet<(int, int)>(originals.Keys);   // samples the cave shaped last time: written again, to be given back

            var region = mouth.Region;
            int x0 = Mathf.FloorToInt(region.xMin), x1 = Mathf.CeilToInt(region.xMax), z0 = Mathf.FloorToInt(region.yMin), z1 = Mathf.CeilToInt(region.yMax);
            foreach (var sample in old.Samples)
            {
                x0 = Mathf.Min(x0, sample.X);
                x1 = Mathf.Max(x1, sample.X);
                z0 = Mathf.Min(z0, sample.Z);
                z1 = Mathf.Max(z1, sample.Z);
            }

            var shaped = new Dictionary<(int, int), Sample>();
            float Shape(int x, int z, float smooth, float written)
            {
                if (!originals.TryGetValue((x, z), out var original))
                {
                    original = new Sample { X = x, Z = z, Smooth = smooth, Written = written };
                    originals[(x, z)] = original;
                }
                var target = mouth.Ground(x, z, original.Written, out var hold);
                if (Mathf.Abs(target - original.Written) >= SAME || hold > 0f)
                {
                    original.Height = target;
                    shaped[(x, z)] = original;
                    _laying[(x, z)] = target;
                }
                else
                {
                    shaped.Remove((x, z));
                    _laying.Remove((x, z));
                }
                return smooth;   // the land's own, as the tile holds it now: the shape is laid on its detail, never put into it
            }
            // Every sample round a mouth is written again, though the land there keeps its height: the tiles' cliff and talus
            // meshes, form map and paint are rebuilt with the new holes (without this a bake changed none of them).
            bool Mark(int x, int z) => shaped.ContainsKey((x, z)) || before.Contains((x, z)) || mouth.At(x, z) != null;

            TerrainTileReapply.Report report;
            _writing = cave.ID;
            _laying = new Dictionary<(int, int), float>();
            try
            {
                report = TerrainTileReapply.Reshape(new RectInt(x0, z0, x1 - x0, z1 - z0), Shape, Mark);
            }
            finally
            {
                _writing = -1;
                _laying = null;
            }
            if (report.Cancelled) return false;
            Save(cave.ID, new GroundFile { Samples = new List<Sample>(shaped.Values) });
            notes.Add($"Shaped the land at the mouth over the export's detail and rebuilt the tiles' meshes and paint: {report.Rewritten} tile(s) written.");
            if (report.NoSource > 0)
                notes.Add($"{report.NoSource} tile(s) at the mouth were exported before terrain edits could be applied, so their land was not shaped. Export them again, then bake.");
            return true;
        }

        /// <summary>
        /// Gives the land at a cave's mouth back the heights it had before the cave, writes the tiles again, and forgets the cave's
        /// file. Returns what it did, one sentence each.
        /// </summary>
        internal static List<string> Remove(Cave cave)
        {
            var notes = new List<string>();
            var path = PathOf(cave.ID);
            if (!File.Exists(path)) return notes;
            var old = Read(path);
            File.Delete(path);   // first, so the tiles are written without its heights
            Cache.Remove(path);
            if (old.Samples.Count == 0) return notes;
            var originals = new Dictionary<(int, int), Sample>();
            int x0 = int.MaxValue, x1 = int.MinValue, z0 = int.MaxValue, z1 = int.MinValue;
            foreach (var sample in old.Samples)
            {
                originals[(sample.X, sample.Z)] = sample;
                x0 = Mathf.Min(x0, sample.X);
                x1 = Mathf.Max(x1, sample.X);
                z0 = Mathf.Min(z0, sample.Z);
                z1 = Mathf.Max(z1, sample.Z);
            }
            // Format 1 put the shape into the smooth field, so only its stored smooth field gives the land back; since then the
            // tile's own smooth field is the land's, and the stored one may be older than a re-export.
            float Shape(int x, int z, float smooth, float written) =>
                old.Format == 1 && originals.TryGetValue((x, z), out var original) ? original.Smooth : smooth;
            bool Mark(int x, int z) => originals.ContainsKey((x, z));
            var report = TerrainTileReapply.Reshape(new RectInt(x0, z0, x1 - x0, z1 - z0), Shape, Mark);
            if (report.Cancelled)
            {
                Save(cave.ID, old);
                notes.Add("The land at the mouth was not given back its old shape, because the open scenes were not saved. Delete the cave again to do it.");
            }
            else notes.Add($"Gave the land at the mouth back its old shape and rebuilt the tiles' meshes and paint: {report.Rewritten} tile(s) written.");
            return notes;
        }

        /// <summary>
        /// Lays the caves' mouths on detailed heights: a side x side field (world metres, row = Z) whose sample (0, 0) is at world
        /// (originX, originZ), straight after the detail pass. Each sample a mouth shapes takes the height it gives it.
        /// </summary>
        internal static void Lay(float[] heights, int side, int originX, int originZ)
        {
            void Set(int x, int z, float height)
            {
                int j = x - originX, k = z - originZ;
                if (j >= 0 && k >= 0 && j < side && k < side) heights[k * side + j] = height;
            }
            if (Directory.Exists(FOLDER))
                foreach (var path in Directory.GetFiles(FOLDER, "Cave_*.json"))
                {
                    if (_laying != null && Path.GetFileName(path) == $"Cave_{_writing}.json") continue;
                    if (!CaveStore.Owns(path)) continue;   // a cave that is gone shapes nothing
                    var file = Read(path);
                    if (file.Format < FORMAT) continue;   // baked the old way: put right by baking it again
                    foreach (var sample in file.Samples) Set(sample.X, sample.Z, sample.Height);
                }
            if (_laying != null)
                foreach (var pair in _laying) Set(pair.Key.Item1, pair.Key.Item2, pair.Value);
        }
    }
}
