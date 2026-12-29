using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>The ground's world Y at a world X and Z; false where there is none.</summary>
    internal delegate bool GroundAt(float x, float z, out float height);

    /// <summary>
    /// The land a cave's mouth shapes: the approach cut into it and the crag raised out of it (CaveMouth.Ground). The new heights go
    /// into the tiles' smooth field, the field the export's detail pass works from, and the tiles are written again with that pass
    /// (TerrainTileReapply.Reshape), so the cut and the crag are eroded, given cliff and talus meshes and painted like the land round
    /// them. One file for each baked cave keeps the heights the land had before, so baking again starts from them and deleting the
    /// cave gives them back, and the samples whose detail is held off: the approach's floor and the ground under the portal. The
    /// export and Apply Export Detail keep holding those (<see cref="Hold"/>).
    /// </summary>
    internal static class CaveGround
    {
        internal const string FOLDER = CaveStore.FOLDER + "/Ground";
        private const int FORMAT = 1;
        private const float SAME = 0.005f;   // metres: a sample the mouth moves less than this, and does not hold, is the land's own again

        [Serializable]
        private sealed class Sample
        {
            public int X, Z;          // world metres
            public float Smooth;      // the smooth field before the cave
            public float Written;     // the height the terrain held before the cave
        }

        [Serializable]
        private sealed class Held
        {
            public int X, Z;
            public float Hold;        // 0 to 1: how much of the detail pass is kept off
        }

        [Serializable]
        private sealed class GroundFile
        {
            public int Format = FORMAT;
            public List<Sample> Samples = new();
            public List<Held> Holds = new();
        }

        private static readonly Dictionary<string, (DateTime Stamp, GroundFile File)> Cache = new();

        private static string PathOf(int id) => $"{FOLDER}/Cave_{id}.json";

        private static GroundFile Read(string path)
        {
            if (!File.Exists(path)) return new GroundFile();
            var stamp = File.GetLastWriteTimeUtc(path);
            if (Cache.TryGetValue(path, out var cached) && cached.Stamp == stamp) return cached.File;
            var file = JsonUtility.FromJson<GroundFile>(File.ReadAllText(path));
            if (file == null || file.Format != FORMAT) file = new GroundFile();
            file.Samples ??= new List<Sample>();
            file.Holds ??= new List<Held>();
            Cache[path] = (stamp, file);
            return file;
        }

        private static void Save(int id, GroundFile file)
        {
            Directory.CreateDirectory(FOLDER);
            File.WriteAllText(PathOf(id), JsonUtility.ToJson(file));
            Cache.Remove(PathOf(id));
        }

        /// <summary>The ground as it was before a cave shaped it, where it did; the ground as it is everywhere else. Null without ground.</summary>
        internal static GroundAt Before(int id, WaterGround ground)
        {
            if (ground == null) return null;
            var file = Read(PathOf(id));
            if (file.Samples.Count == 0) return ground.Height;
            var written = new Dictionary<(int, int), float>();
            foreach (var sample in file.Samples) written[(sample.X, sample.Z)] = sample.Written;
            bool At(int x, int z, out float height) => written.TryGetValue((x, z), out height) || ground.Height(x, z, out height);
            bool Height(float x, float z, out float height) => Bilinear(At, x, z, out height);
            return Height;
        }

        /// <summary>
        /// The land as baking a mouth leaves it, before the detail pass: the mouth's heights at every sample, between them as the
        /// terrain draws them. Where the detail is held (the approach's floor and the ground under the portal) it is what the terrain
        /// will hold.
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
        /// Shapes the land at a cave's mouth and writes the tiles under it again with the export's detail, starting from the land as
        /// it was before the cave, so a bake can be repeated. Adds what it did to notes. False when it could not run (the open scenes
        /// were not saved), and then nothing has changed.
        /// </summary>
        internal static bool Write(Cave cave, CaveMouths mouth, List<string> notes)
        {
            var path = PathOf(cave.ID);
            var old = Read(path);
            var originals = new Dictionary<(int, int), Sample>();
            foreach (var sample in old.Samples) originals[(sample.X, sample.Z)] = sample;

            // The samples to hold go into the file first: the tiles are written with them.
            var region = mouth.Region;
            int x0 = Mathf.FloorToInt(region.xMin), x1 = Mathf.CeilToInt(region.xMax), z0 = Mathf.FloorToInt(region.yMin), z1 = Mathf.CeilToInt(region.yMax);
            var file = new GroundFile();
            for (var z = z0; z <= z1; z++)
                for (var x = x0; x <= x1; x++)
                {
                    mouth.Ground(x, z, 0f, out var hold);
                    if (hold > 0f) file.Holds.Add(new Held { X = x, Z = z, Hold = hold });
                }
            foreach (var sample in old.Samples)
            {
                x0 = Mathf.Min(x0, sample.X);
                x1 = Mathf.Max(x1, sample.X);
                z0 = Mathf.Min(z0, sample.Z);
                z1 = Mathf.Max(z1, sample.Z);
            }
            file.Samples = old.Samples;
            Save(cave.ID, file);

            var shaped = new Dictionary<(int, int), Sample>();
            float Shape(int x, int z, float smooth, float written)
            {
                if (!originals.TryGetValue((x, z), out var original))
                {
                    original = new Sample { X = x, Z = z, Smooth = smooth, Written = written };
                    originals[(x, z)] = original;
                }
                var target = mouth.Ground(x, z, original.Written, out var hold);
                if (Mathf.Abs(target - original.Written) < SAME && hold <= 0f)
                {
                    shaped.Remove((x, z));
                    return original.Smooth;   // the land's own: as it was before the cave
                }
                shaped[(x, z)] = original;
                // Moved by as much as the land's surface is; where the detail is held, exactly the height wanted.
                return Mathf.Lerp(original.Smooth + (target - original.Written), target, hold);
            }
            var report = TerrainTileReapply.Reshape(new RectInt(x0, z0, x1 - x0, z1 - z0), Shape);
            if (report.Cancelled)
            {
                Save(cave.ID, old);
                return false;
            }
            file.Samples = new List<Sample>(shaped.Values);
            Save(cave.ID, file);
            notes.Add($"Shaped the land at the mouth and ran the export's detail over it again: {report.Rewritten} tile(s) written.");
            if (report.NoSource > 0)
                notes.Add($"{report.NoSource} tile(s) at the mouth were exported before terrain edits could be applied, so their land was not shaped. Export them again, then bake.");
            return true;
        }

        /// <summary>
        /// Gives the land at a cave's mouth back the heights it had before the cave, writes the tiles again with the export's detail,
        /// and forgets the cave's file. Returns what it did, one sentence each.
        /// </summary>
        internal static List<string> Remove(Cave cave)
        {
            var notes = new List<string>();
            var path = PathOf(cave.ID);
            var old = Read(path);
            if (!File.Exists(path)) return notes;
            File.Delete(path);   // first, so the tiles are written without its holds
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
            float Shape(int x, int z, float smooth, float written) => originals.TryGetValue((x, z), out var original) ? original.Smooth : smooth;
            var report = TerrainTileReapply.Reshape(new RectInt(x0, z0, x1 - x0, z1 - z0), Shape);
            if (report.Cancelled)
            {
                Save(cave.ID, old);
                notes.Add("The land at the mouth was not given back its old shape, because the open scenes were not saved. Delete the cave again to do it.");
            }
            else notes.Add($"Gave the land at the mouth back its old shape and ran the export's detail over it again: {report.Rewritten} tile(s) written.");
            return notes;
        }

        /// <summary>
        /// Keeps the detail pass off the samples the caves hold: detailed and smooth are side x side fields (world metres, row = Z)
        /// whose sample (0, 0) is at world (originX, originZ); detailed becomes smooth where a cave holds all of it.
        /// </summary>
        internal static void Hold(float[] detailed, float[] smooth, int side, int originX, int originZ)
        {
            if (detailed == smooth || !Directory.Exists(FOLDER)) return;
            foreach (var path in Directory.GetFiles(FOLDER, "Cave_*.json"))
                foreach (var held in Read(path).Holds)
                {
                    int j = held.X - originX, k = held.Z - originZ;
                    if (j < 0 || k < 0 || j >= side || k >= side) continue;
                    var i = k * side + j;
                    detailed[i] = Mathf.Lerp(detailed[i], smooth[i], held.Hold);
                }
        }
    }
}
