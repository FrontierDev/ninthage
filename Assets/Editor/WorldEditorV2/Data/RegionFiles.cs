using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// What is laid onto the terrain, saved as a folder: one file for the world as a whole, and one for each square region that has
    /// anything in it. A save only writes the regions that changed, however large the world is, and people working in different
    /// places don't change the same files.
    /// </summary>
    internal static class RegionFiles
    {
        internal const float METRES = 4096f;   // side of a region
        private const string WORLD_FILE = "world.json";
        private const string REGION_FOLDER = "Regions";

        private static readonly Regex FileName = new(@"^Region_(-?\d+)_(-?\d+)\.json$", RegexOptions.Compiled);

        /// <summary>The region a world X and Z lies in.</summary>
        internal static Vector2Int Of(Vector2 place) => new(Mathf.FloorToInt(place.x / METRES), Mathf.FloorToInt(place.y / METRES));

        internal static string WorldPath(string folder) => $"{folder}/{WORLD_FILE}";

        internal static string RegionPath(string folder, Vector2Int region) => $"{folder}/{REGION_FOLDER}/Region_{region.x}_{region.y}.json";

        /// <summary>The region of a region file's path.</summary>
        internal static Vector2Int RegionOf(string path)
        {
            var name = FileName.Match(Path.GetFileName(path));
            return new Vector2Int(int.Parse(name.Groups[1].Value), int.Parse(name.Groups[2].Value));
        }

        /// <summary>The paths of all region files, the one changed last first.</summary>
        internal static List<string> Regions(string folder)
        {
            var found = new List<(DateTime Written, string Path)>();
            var regions = $"{folder}/{REGION_FOLDER}";
            if (Directory.Exists(regions))
                foreach (var file in Directory.GetFiles(regions, "Region_*.json"))
                    if (FileName.IsMatch(Path.GetFileName(file))) found.Add((File.GetLastWriteTimeUtc(file), $"{regions}/{Path.GetFileName(file)}"));
            found.Sort((a, b) => a.Written != b.Written ? b.Written.CompareTo(a.Written) : string.CompareOrdinal(a.Path, b.Path));
            return found.ConvertAll(file => file.Path);
        }

        /// <summary>
        /// Writes these regions, or deletes the file of one whose text is null, and then the world's file, which is written last and
        /// always: its time tells when the folder last changed. Regions whose text is already in their file are left alone.
        /// </summary>
        internal static void Write(string folder, string world, IReadOnlyDictionary<Vector2Int, string> regions)
        {
            Directory.CreateDirectory($"{folder}/{REGION_FOLDER}");
            var gone = new List<string>();
            var written = new List<string>();
            foreach (var (region, text) in regions)
            {
                var path = RegionPath(folder, region);
                if (text == null)
                {
                    gone.Add(path);
                    continue;
                }
                if (File.Exists(path) && File.ReadAllText(path) == text) continue;
                File.WriteAllText(path + ".tmp", text);
                written.Add(path);
            }
            File.WriteAllText(WorldPath(folder) + ".tmp", world);
            written.Add(WorldPath(folder));
            // Everything is on the disk by now, so little can go wrong between the first file that is replaced and the last.
            foreach (var path in written)
                if (File.Exists(path)) File.Replace(path + ".tmp", path, null);
                else File.Move(path + ".tmp", path);
            foreach (var path in gone) File.Delete(path);
        }
    }
}
