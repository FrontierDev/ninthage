using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// Saves and opens the world's roads, each in the file of its region (RegionFiles): <c>WorldAuthoring/Roads/world.json</c> holds
    /// the next ID, and <c>WorldAuthoring/Roads/Regions/Region_X_Z.json</c> holds the roads whose first node, and
    /// the junctions whose middle, lies in that region.
    /// A save writes only the regions that changed.
    /// </summary>
    internal static class RoadStore
    {
        internal const string FOLDER = "WorldAuthoring/Roads";
        private const long MAX_BYTES = 32L * 1024 * 1024;

        [Serializable]
        private sealed class WorldFile
        {
            public int Format = RoadDocument.FORMAT;
            public int NextID = 1;
        }

        [Serializable]
        private sealed class RegionFile
        {
            public int Format = RoadDocument.FORMAT;
            public List<Road> Roads = new();
            public List<RoadJunction> Junctions = new();
        }

        /// <summary>
        /// A document holding the roads of every region. Throws <see cref="InvalidDataException"/> for a file that is too large,
        /// unreadable or breaks the document rules.
        /// </summary>
        internal static RoadDocument Open(string folder = FOLDER)
        {
            var document = OpenWorld(folder);
            foreach (var path in RegionFiles.Regions(folder)) Read(document, folder, RegionFiles.RegionOf(path));
            return document;
        }

        /// <summary>
        /// A document holding the roads of every region within <see cref="RoadDocument.MAX_SPAN"/> of <paramref name="view"/> (x = X,
        /// y = Z, world metres), so every road that touches the view is in it. Regions with no file count as open and empty.
        /// </summary>
        internal static RoadDocument OpenNear(Rect view, string folder = FOLDER)
        {
            var document = OpenWorld(folder);
            var low = RegionFiles.Of(new Vector2(view.xMin - RoadDocument.MAX_SPAN, view.yMin - RoadDocument.MAX_SPAN));
            var high = RegionFiles.Of(new Vector2(view.xMax + RoadDocument.MAX_SPAN, view.yMax + RoadDocument.MAX_SPAN));
            for (var z = low.y; z <= high.y; z++)
                for (var x = low.x; x <= high.x; x++) Load(document, new Vector2Int(x, z), folder);
            return document;
        }

        /// <summary>Adds the roads of one region to the document, or marks the region open and empty when it has no file. Does nothing for a region already open.</summary>
        internal static void Load(RoadDocument document, Vector2Int region, string folder = FOLDER)
        {
            if (document.Loaded.Contains(region)) return;
            if (File.Exists(RegionFiles.RegionPath(folder, region))) Read(document, folder, region);
            else document.Loaded.Add(region);
        }

        /// <summary>
        /// Writes the regions whose roads changed since the document was opened or last saved, and then the world file. Throws
        /// <see cref="InvalidDataException"/> before writing when the document breaks the rules, and
        /// <see cref="InvalidOperationException"/> when a change lies in a region that is not open.
        /// </summary>
        internal static void Save(RoadDocument document, string folder = FOLDER)
        {
            Validate(document);
            var byRegion = new Dictionary<Vector2Int, RegionFile>();
            var changed = new HashSet<Vector2Int>();
            var now = new Dictionary<int, (Vector2Int Region, Hash128 Hash)>();
            foreach (var road in document.Roads)
            {
                road.Pack();
                FileOf(road.ID, RegionFiles.Of(road.Anchor), JsonUtility.ToJson(road)).Roads.Add(road);
            }
            foreach (var junction in document.Junctions) FileOf(junction.ID, RegionFiles.Of(junction.Position), JsonUtility.ToJson(junction)).Junctions.Add(junction);

            // The file a road or junction belongs in, which has to be written when its text is not what was saved.
            RegionFile FileOf(int id, Vector2Int region, string text)
            {
                var hash = Hash128.Compute(text);
                now[id] = (region, hash);
                if (!byRegion.TryGetValue(region, out var file)) byRegion[region] = file = new RegionFile();
                if (document.Saved.TryGetValue(id, out var saved) && saved.Region == region && saved.Hash == hash) return file;
                changed.Add(region);
                if (saved.Hash.isValid) changed.Add(saved.Region);   // it has moved out of the region it was saved in
                return file;
            }
            foreach (var (id, saved) in document.Saved)
                if (!now.ContainsKey(id)) changed.Add(saved.Region);   // it was removed
            foreach (var region in changed)
                if (!document.Loaded.Contains(region)) throw new InvalidOperationException($"Region {region.x}, {region.y} is not open, so it cannot be saved.");

            var texts = new Dictionary<Vector2Int, string>();
            foreach (var region in changed)
                texts[region] = byRegion.TryGetValue(region, out var file) ? JsonUtility.ToJson(file, true) : null;
            RegionFiles.Write(folder, JsonUtility.ToJson(new WorldFile { NextID = document.NextID }, true), texts);

            document.Saved.Clear();
            foreach (var (id, entry) in now) document.Saved[id] = entry;
        }

        private static RoadDocument OpenWorld(string folder)
        {
            var document = new RoadDocument();
            var path = RegionFiles.WorldPath(folder);
            if (!File.Exists(path)) return document;
            var world = ReadFile<WorldFile>(path);
            if (world == null || world.Format != RoadDocument.FORMAT || world.NextID < 1) throw new InvalidDataException($"{path} has an unknown format.");
            document.NextID = world.NextID;
            return document;
        }

        private static void Read(RoadDocument document, string folder, Vector2Int region)
        {
            var path = RegionFiles.RegionPath(folder, region);
            var file = ReadFile<RegionFile>(path);
            if (file == null || file.Format != RoadDocument.FORMAT || file.Roads == null) throw new InvalidDataException($"{path} has an unknown format.");
            foreach (var road in file.Roads)
            {
                if (road == null || road.Nodes == null || road.Nodes.Count < RoadDocument.MIN_NODES || road.Nodes[0] == null)
                    throw new InvalidDataException($"{path} has a road with no nodes.");
                if (RegionFiles.Of(road.Anchor) != region) throw new InvalidDataException($"Road {road.ID} is saved in {path}, but its first node lies in another region.");
                if (document.Find(road.ID) != null) throw new InvalidDataException($"Road {road.ID} is saved twice.");
                road.Unpack();
                var hash = Hash128.Compute(JsonUtility.ToJson(road));
                document.Roads.Add(road);
                document.Saved[road.ID] = (region, hash);
            }
            foreach (var junction in file.Junctions ?? new List<RoadJunction>())
            {
                if (junction == null || RegionFiles.Of(junction.Position) != region) throw new InvalidDataException($"{path} has a junction that lies in another region.");
                if (document.Find(junction.ID) != null || document.FindJunction(junction.ID) != null) throw new InvalidDataException($"Junction {junction.ID} is saved twice.");
                document.Junctions.Add(junction);
                document.Saved[junction.ID] = (region, Hash128.Compute(JsonUtility.ToJson(junction)));
            }
            document.Loaded.Add(region);
        }

        private static T ReadFile<T>(string path) where T : class
        {
            if (new FileInfo(path).Length > MAX_BYTES) throw new InvalidDataException($"{path} is larger than {MAX_BYTES / 1024 / 1024} MiB.");
            try { return JsonUtility.FromJson<T>(File.ReadAllText(path)); }
            catch (ArgumentException e) { throw new InvalidDataException($"{path} is not valid road data: {e.Message}", e); }
        }

        private static void Validate(RoadDocument document)
        {
            if (document.NextID < 1) throw new InvalidDataException("The next road ID is below 1.");
            var seen = new HashSet<int>();
            foreach (var road in document.Roads)
            {
                if (road == null || road.ID < 1 || road.ID >= document.NextID || !seen.Add(road.ID))
                    throw new InvalidDataException("A road has a missing, duplicate or unissued ID.");
                var name = $"Road {road.ID}";
                if (road.Name == null || road.Name.Length > RoadDocument.MAX_NAME_LENGTH) throw new InvalidDataException($"{name} has an invalid name.");
                if (!Enum.IsDefined(typeof(RoadKind), road.Kind) || !Enum.IsDefined(typeof(RoadSurface), road.Surface))
                    throw new InvalidDataException($"{name} has an unknown kind or surface.");
                if (road.Nodes == null || road.Nodes.Count < RoadDocument.MIN_NODES || road.Nodes.Count > RoadDocument.MAX_NODES)
                    throw new InvalidDataException($"{name} needs {RoadDocument.MIN_NODES} to {RoadDocument.MAX_NODES} nodes.");
                foreach (var node in road.Nodes)
                    if (node == null || !float.IsFinite(node.Position.x) || !float.IsFinite(node.Position.y)
                        || Mathf.Abs(node.Position.x - road.Anchor.x) > RoadDocument.MAX_SPAN || Mathf.Abs(node.Position.y - road.Anchor.y) > RoadDocument.MAX_SPAN)
                        throw new InvalidDataException($"{name} has a node that is not a number or is more than {RoadDocument.MAX_SPAN:0} m from the first.");
                if (!(road.Width >= RoadDocument.MIN_WIDTH && road.Width <= RoadDocument.MAX_WIDTH)
                    || !(road.MaxGrade >= RoadDocument.MIN_GRADE && road.MaxGrade <= RoadDocument.MAX_GRADE)
                    || !(road.PreferredGrade >= RoadDocument.MIN_GRADE && road.PreferredGrade <= road.MaxGrade)
                    || !(road.MinRadius >= RoadDocument.MIN_RADIUS && road.MinRadius <= RoadDocument.MAX_RADIUS)
                    || !(road.Gauge >= 0f && road.Gauge <= RoadDocument.MAX_GAUGE))
                    throw new InvalidDataException($"{name} has a width, grade, radius or gauge out of bounds.");
                if (!(road.Disrepair >= 0f && road.Disrepair <= 1f) || road.Wear == null || !road.Wear.IsValid())
                    throw new InvalidDataException($"{name} has a wear value out of bounds.");
                foreach (var end in new[] { road.Start, road.End })
                    if (end == null || !Enum.IsDefined(typeof(RoadMeeting), end.Meeting) || !(end.Length >= 0f && end.Length <= RoadLayout.MAX_TURN) || !(end.Corner >= 0f && end.Corner <= RoadLayout.MAX_CORNER))
                        throw new InvalidDataException($"{name} has an end that joins other roads in an unknown way.");
                if (road.Fords == null || road.Fords.Count != new HashSet<int>(road.Fords).Count) throw new InvalidDataException($"{name} fords the same river twice.");
                if (road.Course == null || road.Course.Count > RoadDocument.MAX_POINTS) throw new InvalidDataException($"{name} has too long a course.");
                foreach (var point in road.Course)
                    if (!float.IsFinite(point.Position.x) || !float.IsFinite(point.Position.y) || !float.IsFinite(point.Level + point.Curve + point.Hairpin + point.Grade)
                        || !(point.HalfWidth >= 0f && point.HalfWidth <= RoadDocument.MAX_WIDTH))
                        throw new InvalidDataException($"{name} has a bad point in its course.");
            }
            foreach (var junction in document.Junctions)
            {
                if (junction == null || junction.ID < 1 || junction.ID >= document.NextID || !seen.Add(junction.ID))
                    throw new InvalidDataException("A junction has a missing, duplicate or unissued ID.");
                var name = $"Junction {junction.ID}";
                if (junction.Name == null || junction.Name.Length > RoadDocument.MAX_NAME_LENGTH) throw new InvalidDataException($"{name} has an invalid name.");
                if (!Enum.IsDefined(typeof(RoadJunctionKind), junction.Kind) || !Enum.IsDefined(typeof(RoadSurface), junction.Surface))
                    throw new InvalidDataException($"{name} has an unknown kind or surface.");
                var most = junction.Kind == RoadJunctionKind.Square ? RoadDocument.MAX_SQUARE : RoadDocument.MAX_ROUND_JUNCTION;
                if (!float.IsFinite(junction.Position.x + junction.Position.y + junction.Level + junction.Turn)
                    || !(junction.Width >= RoadDocument.MIN_JUNCTION && junction.Width <= most) || !(junction.Length >= RoadDocument.MIN_JUNCTION && junction.Length <= RoadDocument.MAX_SQUARE)
                    || !(junction.Round >= 0f && junction.Round <= RoadDocument.MAX_SQUARE) || !(junction.Lane >= RoadDocument.MIN_LANE && junction.Lane <= RoadDocument.MAX_LANE)
                    || !(junction.Disrepair >= 0f && junction.Disrepair <= 1f) || !(Mathf.Abs(junction.Raise) <= RoadDocument.MAX_RAISE))
                    throw new InvalidDataException($"{name} has a place or a size out of bounds.");
            }
        }
    }
}
