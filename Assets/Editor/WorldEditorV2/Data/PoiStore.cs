using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// Saves and opens the world's points of interest, each in the file of its region (RegionFiles):
    /// <c>WorldAuthoring/POIs/world.json</c> holds the next ID, and <c>WorldAuthoring/POIs/Regions/Region_X_Z.json</c> the points
    /// that lie in that region. A save writes only the regions that changed.
    /// </summary>
    internal static class PoiStore
    {
        internal const string FOLDER = "WorldAuthoring/POIs";
        private const long MAX_BYTES = 32L * 1024 * 1024;

        [Serializable]
        private sealed class WorldFile
        {
            public int Format = PoiDocument.FORMAT;
            public int NextID = 1;
        }

        [Serializable]
        private sealed class RegionFile
        {
            public int Format = PoiDocument.FORMAT;
            public List<PointOfInterest> Points = new();
        }

        /// <summary>Every saved point. Throws <see cref="InvalidDataException"/> for a file that is too large, unreadable or breaks the rules.</summary>
        internal static PoiDocument Open(string folder = FOLDER)
        {
            var document = new PoiDocument();
            var worldPath = RegionFiles.WorldPath(folder);
            if (File.Exists(worldPath))
            {
                var world = ReadFile<WorldFile>(worldPath);
                if (world == null || world.Format != PoiDocument.FORMAT) throw new InvalidDataException($"{worldPath} has an unknown format.");
                document.NextID = world.NextID;
            }
            foreach (var path in RegionFiles.Regions(folder))
            {
                var region = RegionFiles.RegionOf(path);
                var file = ReadFile<RegionFile>(path);
                if (file == null || file.Format != PoiDocument.FORMAT || file.Points == null) throw new InvalidDataException($"{path} has an unknown format.");
                foreach (var point in file.Points)
                {
                    if (point == null) throw new InvalidDataException($"{path} has an empty point.");
                    if (RegionFiles.Of(point.Position) != region) throw new InvalidDataException($"Point {point.ID} is saved in {path}, but lies in another region.");
                    document.Points.Add(point);
                    document.Saved[point.ID] = (region, Hash128.Compute(JsonUtility.ToJson(point)));
                }
            }
            var problem = document.Problem();
            if (problem != null) throw new InvalidDataException($"{folder}: {problem}");
            return document;
        }

        /// <summary>Writes the regions whose points changed since the document was opened or last saved, and then the world file.
        /// Throws <see cref="InvalidDataException"/> before writing when the document breaks the rules.</summary>
        internal static void Save(PoiDocument document, string folder = FOLDER)
        {
            var problem = document.Problem();
            if (problem != null) throw new InvalidDataException(problem);
            var byRegion = new Dictionary<Vector2Int, List<PointOfInterest>>();
            var changed = new HashSet<Vector2Int>();
            var now = new Dictionary<int, (Vector2Int Region, Hash128 Hash)>();
            foreach (var point in document.Points)
            {
                var region = RegionFiles.Of(point.Position);
                var hash = Hash128.Compute(JsonUtility.ToJson(point));
                now[point.ID] = (region, hash);
                if (!byRegion.TryGetValue(region, out var list)) byRegion[region] = list = new List<PointOfInterest>();
                list.Add(point);
                if (document.Saved.TryGetValue(point.ID, out var saved) && saved.Region == region && saved.Hash == hash) continue;
                changed.Add(region);
                if (saved.Hash.isValid) changed.Add(saved.Region);   // the point has moved out of the region it was saved in
            }
            foreach (var (id, saved) in document.Saved)
                if (!now.ContainsKey(id)) changed.Add(saved.Region);   // the point was deleted

            var texts = new Dictionary<Vector2Int, string>();
            foreach (var region in changed)
                texts[region] = byRegion.TryGetValue(region, out var points) ? JsonUtility.ToJson(new RegionFile { Points = points }, true) : null;
            RegionFiles.Write(folder, JsonUtility.ToJson(new WorldFile { NextID = document.NextID }, true), texts);

            document.Saved.Clear();
            foreach (var (id, entry) in now) document.Saved[id] = entry;
        }

        private static T ReadFile<T>(string path) where T : class
        {
            if (new FileInfo(path).Length > MAX_BYTES) throw new InvalidDataException($"{path} is larger than {MAX_BYTES / 1024 / 1024} MiB.");
            try { return JsonUtility.FromJson<T>(File.ReadAllText(path)); }
            catch (ArgumentException e) { throw new InvalidDataException($"{path} is not valid point data: {e.Message}", e); }
        }
    }
}
