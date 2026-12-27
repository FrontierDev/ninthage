using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// Saves and opens the world's water bodies, each in the file of its region (RegionFiles). FOLDER is what the Local Terrain
    /// Editor edits, and APPLIED_FOLDER, kept beside the exported tiles, is what those tiles hold now.
    /// </summary>
    internal static class WaterStore
    {
        internal const string FOLDER = "WorldAuthoring/Water";
        // Unity leaves folders whose names end in ~ alone.
        internal const string APPLIED_FOLDER = TerrainChunkExport.SCENE_FOLDER + "/Water.applied~";
        // Up to format 7 all bodies were in one file.
        internal const string OLD_FILE = FOLDER + "/lakes.json";
        internal const string OLD_APPLIED_FILE = TerrainChunkExport.SCENE_FOLDER + "/Water.applied.json";
        private const string OLD_KEPT_FILE = OLD_FILE + ".legacy-v7.bak";
        private static readonly List<RiverPoint> NO_COURSE = new();
        private const int FIRST_BY_REGION = 8;   // the format that began to save by region
        private const int FIRST_LEDGES = 9;      // the format that added RiverPoint.Ledge to the end of every point of a course,
        private const int FIRST_SUNK = 10;       // and the one that added RiverPoint.Sunk after it

        /// <summary>One region's file.</summary>
        [Serializable]
        private sealed class Region
        {
            public int Format = WaterDocument.FORMAT;
            public List<WaterBody> Bodies = new();
        }

        /// <summary>What a document was like when it was last read or written, so a save knows which regions changed.</summary>
        internal sealed class Snapshot
        {
            internal readonly string Folder;
            internal readonly Dictionary<int, (Vector2Int Region, Hash128 Print, List<RiverPoint> Course)> Bodies = new();

            internal Snapshot(string folder) => Folder = folder;

            // A course is never changed, only replaced, so its reference is enough.
            internal void Add(WaterBody body)
            {
                var course = body.Course;
                body.Course = NO_COURSE;
                try { Bodies[body.ID] = (RegionFiles.Of(body.Anchor), Hash128.Compute(JsonUtility.ToJson(body)), course); }
                finally { body.Course = course; }
            }
        }

        /// <summary>Whether there is any saved water in a folder, in this format or as the one file it was before.</summary>
        internal static bool Exists(string folder = FOLDER) => File.Exists(RegionFiles.WorldPath(folder)) || File.Exists(OldFile(folder));

        /// <summary>When a folder was last saved.</summary>
        internal static DateTime Saved(string folder)
        {
            var path = RegionFiles.WorldPath(folder);
            return File.GetLastWriteTimeUtc(File.Exists(path) ? path : OldFile(folder));
        }

        /// <summary>The saved document, or a new empty one when there is none. Throws <see cref="InvalidDataException"/> for a file that is unreadable or breaks the document rules.</summary>
        internal static WaterDocument Open(string folder = FOLDER)
        {
            var world = RegionFiles.WorldPath(folder);
            WaterDocument document;
            if (!File.Exists(world))
            {
                var old = OldFile(folder);
                if (!File.Exists(old)) return new WaterDocument();
                document = Read<WaterDocument>(old);
                Upgrade(document);
                Validate(document, document?.Bodies, old, true);
                document.Bodies.Sort(WaterDocument.BY_ID);
                return document;
            }
            document = Read<WaterDocument>(world);
            if (document == null || document.Bodies == null) throw new InvalidDataException($"{world} has an unknown format.");
            if (document.Format >= FIRST_BY_REGION && document.Format < WaterDocument.FORMAT) document.Format = WaterDocument.FORMAT;   // the regions say what is older
            var seen = new HashSet<int>();
            foreach (var path in RegionFiles.Regions(folder))
            {
                var region = Read<Region>(path);
                if (region == null || region.Format < FIRST_BY_REGION || region.Format > WaterDocument.FORMAT || region.Bodies == null) throw new InvalidDataException($"{path} has an unknown format.");
                foreach (var body in region.Bodies)
                {
                    if (body == null) throw new InvalidDataException($"{path} has an empty body.");
                    // A save that was cut off can leave a body in the file of the region it came from too: the newer file counts.
                    if (!seen.Add(body.ID)) continue;
                    Unpack(body, path, region.Format);
                    document.Bodies.Add(body);
                    document.NextID = Math.Max(document.NextID, body.ID + 1);
                }
            }
            document.Bodies.Sort(WaterDocument.BY_ID);
            document.Saved = new Snapshot(folder);
            foreach (var body in document.Bodies)
            {
                document.Saved.Add(body);
                if (body.FromID != 0 && !seen.Contains(body.FromID)) body.FromID = 0;
                if (body.IntoID != 0 && !seen.Contains(body.IntoID)) body.IntoID = 0;
            }
            Validate(document, document.Bodies, folder, true);
            return document;
        }

        /// <summary>
        /// Writes the regions that changed since the document was read from or written to this folder. Throws
        /// <see cref="InvalidDataException"/> before writing when the document breaks the rules.
        /// </summary>
        internal static void Save(WaterDocument document, string folder = FOLDER)
        {
            var before = document.Saved != null && document.Saved.Folder == folder && File.Exists(RegionFiles.WorldPath(folder)) ? document.Saved : null;
            var now = new Snapshot(folder);
            foreach (var body in document.Bodies) now.Add(body);

            var changed = new HashSet<Vector2Int>();
            var kept = new HashSet<Vector2Int>();
            foreach (var (id, body) in now.Bodies)
            {
                if (before != null && before.Bodies.TryGetValue(id, out var was))
                {
                    if (was.Region == body.Region && was.Print == body.Print && was.Course == body.Course)
                    {
                        kept.Add(body.Region);
                        continue;
                    }
                    changed.Add(was.Region);
                }
                changed.Add(body.Region);
            }
            foreach (var region in kept)
                if (!File.Exists(RegionFiles.RegionPath(folder, region))) changed.Add(region);
            if (before == null)
                foreach (var path in RegionFiles.Regions(folder)) changed.Add(RegionFiles.RegionOf(path));
            else
                foreach (var (id, body) in before.Bodies)
                    if (!now.Bodies.ContainsKey(id)) changed.Add(body.Region);

            var written = document.Bodies.FindAll(body => changed.Contains(now.Bodies[body.ID].Region));
            Validate(document, written, folder, folder == FOLDER);
            var regions = new Dictionary<Vector2Int, Region>();
            foreach (var body in written)
            {
                var place = now.Bodies[body.ID].Region;
                if (!regions.TryGetValue(place, out var region)) region = regions[place] = new Region();
                region.Bodies.Add(body);
            }
            var texts = new Dictionary<Vector2Int, string>();
            foreach (var place in changed) texts[place] = regions.TryGetValue(place, out var region) ? Write(region) : null;
            var world = new WaterDocument { NextID = document.NextID, Stage = document.Stage, Climates = document.Climates, Unfinished = document.Unfinished, Build = document.Build };
            RegionFiles.Write(folder, JsonUtility.ToJson(world, true), texts);
            document.Saved = now;
            if (folder == FOLDER && File.Exists(OLD_FILE))
            {
                File.Delete(OLD_KEPT_FILE);
                File.Move(OLD_FILE, OLD_KEPT_FILE);
            }
            if (folder == APPLIED_FOLDER && File.Exists(OLD_APPLIED_FILE)) AssetDatabase.DeleteAsset(OLD_APPLIED_FILE);
        }

        private static string OldFile(string folder) => folder == APPLIED_FOLDER ? OLD_APPLIED_FILE : OLD_FILE;

        private static T Read<T>(string path) where T : class
        {
            try { return JsonUtility.FromJson<T>(File.ReadAllText(path)); }
            catch (ArgumentException e) { throw new InvalidDataException($"{path} is not valid water data: {e.Message}", e); }
        }

        // A course has a point every 2 m, so they are written as one block and not as text: a tenth of the size.
        private static string Write(Region region)
        {
            var courses = region.Bodies.ConvertAll(body => body.Course);
            try
            {
                foreach (var body in region.Bodies)
                {
                    body.CourseData = body.Course.Count > 0 ? Convert.ToBase64String(MemoryMarshal.AsBytes<RiverPoint>(body.Course.ToArray())) : "";
                    body.Course = NO_COURSE;
                }
                return JsonUtility.ToJson(region, true);
            }
            finally
            {
                for (var i = 0; i < courses.Count; i++) (region.Bodies[i].Course, region.Bodies[i].CourseData) = (courses[i], "");
            }
        }

        private static void Unpack(WaterBody body, string path, int format)
        {
            if (string.IsNullOrEmpty(body.CourseData)) return;
            byte[] data;
            try { data = Convert.FromBase64String(body.CourseData); }
            catch (FormatException e) { throw new InvalidDataException($"{path} has a river with an unreadable course: {body.ID}.", e); }
            if (format < FIRST_SUNK)
            {
                // The same course with nothing in the fields it did not have, until it is worked out again.
                var added = format < FIRST_LEDGES ? 2 : 1;
                int size = MemoryMarshal.AsBytes<RiverPoint>(new RiverPoint[1]).Length, old = size - added * sizeof(float);
                var longer = new byte[data.Length / old * size];
                for (var i = 0; i < data.Length / old; i++) Array.Copy(data, i * old, longer, i * size, old);
                if (data.Length % old == 0) data = longer;
                body.Stale = true;
            }
            var points = MemoryMarshal.Cast<byte, RiverPoint>(data).ToArray();
            if (MemoryMarshal.AsBytes<RiverPoint>(points).Length != data.Length) throw new InvalidDataException($"{path} has a river with an unreadable course: {body.ID}.");
            body.Course = new List<RiverPoint>(points);
            body.CourseData = "";
        }

        // Format 1 had no erosion settings. Format 2 had no rivers. Rivers knew nothing of the land around them in format 3, and
        // had their widths set by hand up to format 4. Formats 5 and 6 had no marshes. Up to format 7 everything was worked out again at every change.
        private static void Upgrade(WaterDocument document)
        {
            if (document == null || document.Format < 1 || document.Format >= WaterDocument.FORMAT || document.Bodies == null) return;
            if (document.Format < 4) document.Stage = WaterDocument.DEFAULT_STAGE;
            document.Climates ??= new List<RiverClimate>();
            document.Unfinished ??= new List<Vector2Int>();
            foreach (var body in document.Bodies)
            {
                if (body == null) continue;
                if (document.Format < 7) body.Pools = 1f;
                body.Brings = -1f;
                body.Stale = true;
                body.Notes ??= new List<string>();
                body.CourseData = "";
                if (document.Format < 5) body.Water = body.Plain = 1f;
                if (document.Format < 4) body.Boulders = WaterBody.DEFAULT_BOULDERS;
                if (document.Format != 1) continue;
                body.ErosionHeight = WaterBody.DEFAULT_EROSION_HEIGHT;
                body.ErosionRange = WaterBody.DEFAULT_EROSION_RANGE;
            }
            document.Format = WaterDocument.FORMAT;
        }

        // Checks the document as a whole, and these of its bodies. While water is being applied, a river can be there before what it is
        // joined to: without `links` that is fine.
        private static void Validate(WaterDocument document, List<WaterBody> bodies, string file, bool links)
        {
            if (document == null || document.Format != WaterDocument.FORMAT || bodies == null || document.Unfinished == null)
                throw new InvalidDataException($"{file} has an unknown format.");
            if (!(document.Stage >= 0f && document.Stage <= 1f) || document.Climates == null || document.Climates.Count > WaterDocument.MAX_CLIMATES)
                throw new InvalidDataException($"{file} has a time of year or a list of biomes out of bounds.");
            foreach (var climate in document.Climates)
                if (climate == null || !(climate.Flow >= 0f && climate.Flow <= RiverClimate.MAX_FLOW) || !(climate.Season >= 0f && climate.Season <= 1f))
                    throw new InvalidDataException($"{file} has a biome with a flow or season out of bounds.");
            var seen = new HashSet<int>();
            foreach (var body in bodies)
            {
                if (body == null || body.ID < 1 || body.ID >= document.NextID || !seen.Add(body.ID))
                    throw new InvalidDataException($"{file} has a body with a missing, duplicate or unissued ID.");
                if (body.Name == null || body.Name.Length > WaterDocument.MAX_NAME_LENGTH)
                    throw new InvalidDataException($"Water body {body.ID} has an invalid name.");
                if (!Enum.IsDefined(typeof(WaterKind), body.Kind))
                    throw new InvalidDataException($"Water body {body.ID} has an unknown kind.");
                if (!float.IsFinite(body.Level))
                    throw new InvalidDataException($"Water body {body.ID} has a non-finite level.");
                if (body.Notes == null || !float.IsFinite(body.Brings))
                    throw new InvalidDataException($"Water body {body.ID} has bad notes or a bad amount of water.");
                if (!float.IsFinite(body.Wind.x) || !float.IsFinite(body.Wind.y))
                    throw new InvalidDataException($"Water body {body.ID} has a non-finite wind.");
                if (!(body.ErosionHeight >= 0f && body.ErosionHeight <= WaterBody.MAX_EROSION_HEIGHT)
                    || !(body.ErosionRange >= 0f && body.ErosionRange <= WaterBody.MAX_EROSION_RANGE))
                    throw new InvalidDataException($"Water body {body.ID} has an erosion height or range out of bounds.");
                if (body.Kind == WaterKind.River)
                {
                    ValidateRiver(document, body, links);
                    continue;
                }
                if (!(body.Pools >= 0f && body.Pools <= WaterBody.MAX_POOLS) || !float.IsFinite(body.Step) || !(body.Open >= 0f && body.Open <= 1f))
                    throw new InvalidDataException($"Water body {body.ID} has a pools setting out of bounds.");
                if (body.Outline == null || body.Outline.Count < WaterDocument.MIN_VERTICES || body.Outline.Count > WaterDocument.MAX_VERTICES)
                    throw new InvalidDataException($"Water body {body.ID} needs {WaterDocument.MIN_VERTICES} to {WaterDocument.MAX_VERTICES} outline vertices.");
                foreach (var point in body.Outline)
                    if (!float.IsFinite(point.x) || !float.IsFinite(point.y))
                        throw new InvalidDataException($"Water body {body.ID} has a non-finite outline vertex.");
            }
        }

        private static void ValidateRiver(WaterDocument document, WaterBody river, bool links)
        {
            if (river.Nodes == null || river.Nodes.Count < RiverCourse.MIN_NODES || river.Nodes.Count > RiverCourse.MAX_NODES)
                throw new InvalidDataException($"River {river.ID} needs {RiverCourse.MIN_NODES} to {RiverCourse.MAX_NODES} nodes.");
            foreach (var node in river.Nodes)
                if (node == null || !float.IsFinite(node.Position.x) || !float.IsFinite(node.Position.y) || !(node.CutBack >= 0f && node.CutBack <= WaterBody.MAX_CUT_BACK))
                    throw new InvalidDataException($"River {river.ID} has a node with a bad position or cut back.");
            if (!(river.Meander >= 0f && river.Meander <= 1f) || !(river.Plain >= 0f && river.Plain <= WaterBody.MAX_PLAIN))
                throw new InvalidDataException($"River {river.ID} has a meander or flood plain out of bounds.");
            if (!(river.Water >= WaterBody.MIN_WATER && river.Water <= WaterBody.MAX_WATER) || !(river.Boulders >= 0f && river.Boulders <= WaterBody.MAX_BOULDERS))
                throw new InvalidDataException($"River {river.ID} has a water or boulders setting out of bounds.");
            if (links && (river.FromID != 0 && (document.Find(river.FromID) == null || river.FromID == river.ID)
                || river.IntoID != 0 && (document.Find(river.IntoID) == null || river.IntoID == river.ID)))
                throw new InvalidDataException($"River {river.ID} is joined to water that does not exist.");
            if (river.Course == null || river.Course.Count > 2 * RiverCourse.MAX_POINTS)
                throw new InvalidDataException($"River {river.ID} has no course or too long a one.");
            foreach (var point in river.Course)
                if (!float.IsFinite(point.Position.x) || !float.IsFinite(point.Position.y) || !float.IsFinite(point.Level) || !float.IsFinite(point.Depth)
                    || !float.IsFinite(point.Speed) || !float.IsFinite(point.Bar + point.Rise + point.Braid + point.Hard + point.Blocks + point.Area + point.Gorge + point.Ledge + point.Sunk) || !(point.HalfWidth >= 0f && point.HalfWidth <= RiverCourse.MAX_WIDTH))
                    throw new InvalidDataException($"River {river.ID} has a bad point in its course.");
        }
    }
}
