using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// Saves and opens the world's plant areas, each in the file of the region its first corner lies in (RegionFiles):
    /// <c>WorldAuthoring/Plants/world.json</c> holds the next ID and the order of all areas, which says which is on top, and
    /// <c>WorldAuthoring/Plants/Regions/Region_X_Z.json</c> the areas filed there. A save writes only the regions that changed.
    /// </summary>
    internal static class PlantStore
    {
        internal const string FOLDER = "WorldAuthoring/Plants";
        private const long MAX_BYTES = 32L * 1024 * 1024;

        [Serializable]
        private sealed class WorldFile
        {
            public int Format = PlantDocument.FORMAT;
            public int NextID = 1;
            public List<int> Order = new();   // every area's ID, the one at the bottom first
        }

        [Serializable]
        private sealed class RegionFile
        {
            public int Format = PlantDocument.FORMAT;
            public List<PlantArea> Areas = new();
        }

        /// <summary>Every saved area, in their order. Throws <see cref="InvalidDataException"/> for a file that is too large, unreadable or breaks the rules.</summary>
        internal static PlantDocument Open(string folder = FOLDER)
        {
            var document = new PlantDocument();
            var order = new List<int>();
            var worldPath = RegionFiles.WorldPath(folder);
            if (File.Exists(worldPath))
            {
                var world = ReadFile<WorldFile>(worldPath);
                if (world == null || world.Format != PlantDocument.FORMAT || world.Order == null) throw new InvalidDataException($"{worldPath} has an unknown format.");
                document.NextID = world.NextID;
                order = world.Order;
            }
            var found = new Dictionary<int, PlantArea>();
            foreach (var path in RegionFiles.Regions(folder))
            {
                var region = RegionFiles.RegionOf(path);
                var file = ReadFile<RegionFile>(path);
                if (file == null || file.Format != PlantDocument.FORMAT || file.Areas == null) throw new InvalidDataException($"{path} has an unknown format.");
                foreach (var area in file.Areas)
                {
                    if (area == null || area.Outline == null || area.Outline.Count == 0) throw new InvalidDataException($"{path} has an empty area.");
                    area.Growth ??= new WildMix();   // saved before painted areas had their own growth
                    area.Growth.Excluded ??= new List<string>();
                    if (area.Region() != region) throw new InvalidDataException($"Area {area.ID} is saved in {path}, but its first corner lies in another region.");
                    if (!found.TryAdd(area.ID, area)) throw new InvalidDataException($"Area {area.ID} is saved twice.");
                    document.Saved[area.ID] = (region, Hash128.Compute(JsonUtility.ToJson(area)));
                }
            }
            // The world file's order first; an area it does not name (saved by an older copy of the world file) goes on top.
            foreach (var id in order)
                if (found.Remove(id, out var area)) document.Areas.Add(area);
            var rest = new List<int>(found.Keys);
            rest.Sort();
            foreach (var id in rest) document.Areas.Add(found[id]);
            var problem = document.Problem();
            if (problem != null) throw new InvalidDataException($"{folder}: {problem}");
            return document;
        }

        /// <summary>Writes the regions whose areas changed since the document was opened or last saved, and then the world file.
        /// Throws <see cref="InvalidDataException"/> before writing when the document breaks the rules.</summary>
        internal static void Save(PlantDocument document, string folder = FOLDER)
        {
            var problem = document.Problem();
            if (problem != null) throw new InvalidDataException(problem);
            var byRegion = new Dictionary<Vector2Int, List<PlantArea>>();
            var changed = new HashSet<Vector2Int>();
            var now = new Dictionary<int, (Vector2Int Region, Hash128 Hash)>();
            var order = new List<int>();
            foreach (var area in document.Areas)
            {
                order.Add(area.ID);
                var region = area.Region();
                var hash = Hash128.Compute(JsonUtility.ToJson(area));
                now[area.ID] = (region, hash);
                if (!byRegion.TryGetValue(region, out var list)) byRegion[region] = list = new List<PlantArea>();
                list.Add(area);
                if (document.Saved.TryGetValue(area.ID, out var saved) && saved.Region == region && saved.Hash == hash) continue;
                changed.Add(region);
                if (saved.Hash.isValid) changed.Add(saved.Region);   // the area's first corner has moved out of the region it was saved in
            }
            foreach (var (id, saved) in document.Saved)
                if (!now.ContainsKey(id)) changed.Add(saved.Region);   // the area was deleted

            var texts = new Dictionary<Vector2Int, string>();
            foreach (var region in changed)
                texts[region] = byRegion.TryGetValue(region, out var areas) ? JsonUtility.ToJson(new RegionFile { Areas = areas }, true) : null;
            RegionFiles.Write(folder, JsonUtility.ToJson(new WorldFile { NextID = document.NextID, Order = order }, true), texts);

            document.Saved.Clear();
            foreach (var (id, entry) in now) document.Saved[id] = entry;
        }

        private static T ReadFile<T>(string path) where T : class
        {
            if (new FileInfo(path).Length > MAX_BYTES) throw new InvalidDataException($"{path} is larger than {MAX_BYTES / 1024 / 1024} MiB.");
            try { return JsonUtility.FromJson<T>(File.ReadAllText(path)); }
            catch (ArgumentException e) { throw new InvalidDataException($"{path} is not valid plant area data: {e.Message}", e); }
        }
    }
}
