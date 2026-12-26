using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// Saves and opens the world's water bodies: <c>WorldAuthoring/Water/lakes.json</c> is what the Water Editor edits, and
    /// APPLIED_FILE, kept beside the exported tiles, is what those tiles hold now.
    /// </summary>
    internal static class WaterStore
    {
        internal const string FILE = "WorldAuthoring/Water/lakes.json";
        internal const string APPLIED_FILE = TerrainChunkExport.SCENE_FOLDER + "/Water.applied.json";
        private const long MAX_BYTES = 8L * 1024 * 1024;

        /// <summary>The saved document, or a new empty one when there is no file. Throws <see cref="InvalidDataException"/> for a file that is too large, unreadable or breaks the document rules.</summary>
        internal static WaterDocument Open(string file = FILE)
        {
            var path = Path.GetFullPath(file);
            if (!File.Exists(path)) return new WaterDocument();
            if (new FileInfo(path).Length > MAX_BYTES) throw new InvalidDataException($"{file} is larger than {MAX_BYTES / 1024 / 1024} MiB.");
            WaterDocument document;
            try { document = JsonUtility.FromJson<WaterDocument>(File.ReadAllText(path)); }
            catch (ArgumentException e) { throw new InvalidDataException($"{file} is not valid water data: {e.Message}", e); }
            Upgrade(document);
            Validate(document, file);
            return document;
        }

        /// <summary>Writes the document to a temporary file, then replaces the saved file. Throws <see cref="InvalidDataException"/> before writing when the document breaks the rules.</summary>
        internal static void Save(WaterDocument document, string file = FILE)
        {
            Validate(document, file);
            var path = Path.GetFullPath(file);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonUtility.ToJson(document, true));
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }

        // Format 1 had no erosion settings. Format 2 had no rivers. Rivers knew nothing of the land around them in format 3, and
        // had their widths set by hand up to format 4. Waterfalls stayed where the ground drops up to format 5. Format 6 had no marshes.
        private static void Upgrade(WaterDocument document)
        {
            if (document == null || document.Format < 1 || document.Format >= WaterDocument.FORMAT || document.Bodies == null) return;
            if (document.Format < 4) document.Stage = WaterDocument.DEFAULT_STAGE;
            document.Climates ??= new List<RiverClimate>();
            foreach (var body in document.Bodies)
            {
                if (body == null) continue;
                body.Pools = 1f;
                if (document.Format < 6) body.CutBack = 1f;
                if (document.Format < 5) body.Water = body.Plain = 1f;
                if (document.Format < 4) body.Boulders = WaterBody.DEFAULT_BOULDERS;
                if (document.Format != 1) continue;
                body.ErosionHeight = WaterBody.DEFAULT_EROSION_HEIGHT;
                body.ErosionRange = WaterBody.DEFAULT_EROSION_RANGE;
            }
            document.Format = WaterDocument.FORMAT;
        }

        private static void Validate(WaterDocument document, string file)
        {
            if (document == null || document.Format != WaterDocument.FORMAT || document.Bodies == null)
                throw new InvalidDataException($"{file} has an unknown format.");
            if (document.Bodies.Count > WaterDocument.MAX_BODIES)
                throw new InvalidDataException($"{file} holds more than {WaterDocument.MAX_BODIES} bodies.");
            if (!(document.Stage >= 0f && document.Stage <= 1f) || document.Climates == null || document.Climates.Count > WaterDocument.MAX_CLIMATES)
                throw new InvalidDataException($"{file} has a time of year or a list of biomes out of bounds.");
            foreach (var climate in document.Climates)
                if (climate == null || !(climate.Flow >= 0f && climate.Flow <= RiverClimate.MAX_FLOW) || !(climate.Season >= 0f && climate.Season <= 1f))
                    throw new InvalidDataException($"{file} has a biome with a flow or season out of bounds.");
            var seen = new HashSet<int>();
            foreach (var body in document.Bodies)
            {
                if (body == null || body.ID < 1 || body.ID >= document.NextID || !seen.Add(body.ID))
                    throw new InvalidDataException($"{file} has a body with a missing, duplicate or unissued ID.");
                if (body.Name == null || body.Name.Length > WaterDocument.MAX_NAME_LENGTH)
                    throw new InvalidDataException($"Water body {body.ID} has an invalid name.");
                if (!Enum.IsDefined(typeof(WaterKind), body.Kind))
                    throw new InvalidDataException($"Water body {body.ID} has an unknown kind.");
                if (!float.IsFinite(body.Level))
                    throw new InvalidDataException($"Water body {body.ID} has a non-finite level.");
                if (!float.IsFinite(body.Wind.x) || !float.IsFinite(body.Wind.y))
                    throw new InvalidDataException($"Water body {body.ID} has a non-finite wind.");
                if (!(body.ErosionHeight >= 0f && body.ErosionHeight <= WaterBody.MAX_EROSION_HEIGHT)
                    || !(body.ErosionRange >= 0f && body.ErosionRange <= WaterBody.MAX_EROSION_RANGE))
                    throw new InvalidDataException($"Water body {body.ID} has an erosion height or range out of bounds.");
                if (body.Kind == WaterKind.River)
                {
                    ValidateRiver(document, body);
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

        private static void ValidateRiver(WaterDocument document, WaterBody river)
        {
            if (river.Nodes == null || river.Nodes.Count < RiverCourse.MIN_NODES || river.Nodes.Count > RiverCourse.MAX_NODES)
                throw new InvalidDataException($"River {river.ID} needs {RiverCourse.MIN_NODES} to {RiverCourse.MAX_NODES} nodes.");
            foreach (var node in river.Nodes)
                if (node == null || !float.IsFinite(node.Position.x) || !float.IsFinite(node.Position.y))
                    throw new InvalidDataException($"River {river.ID} has a node with a bad position.");
            if (!(river.Meander >= 0f && river.Meander <= 1f) || !(river.Plain >= 0f && river.Plain <= WaterBody.MAX_PLAIN))
                throw new InvalidDataException($"River {river.ID} has a meander or flood plain out of bounds.");
            if (!(river.Water >= WaterBody.MIN_WATER && river.Water <= WaterBody.MAX_WATER) || !(river.Boulders >= 0f && river.Boulders <= WaterBody.MAX_BOULDERS)
                || !(river.CutBack >= 0f && river.CutBack <= WaterBody.MAX_CUT_BACK))
                throw new InvalidDataException($"River {river.ID} has a water, cut back or boulders setting out of bounds.");
            if (river.FromID != 0 && (document.Find(river.FromID) == null || river.FromID == river.ID)
                || river.IntoID != 0 && (document.Find(river.IntoID) == null || river.IntoID == river.ID))
                throw new InvalidDataException($"River {river.ID} is joined to water that does not exist.");
            if (river.Course == null || river.Course.Count > 2 * RiverCourse.MAX_POINTS)
                throw new InvalidDataException($"River {river.ID} has no course or too long a one.");
            foreach (var point in river.Course)
                if (!float.IsFinite(point.Position.x) || !float.IsFinite(point.Position.y) || !float.IsFinite(point.Level) || !float.IsFinite(point.Depth)
                    || !float.IsFinite(point.Speed) || !float.IsFinite(point.Bar + point.Rise + point.Braid + point.Hard + point.Blocks + point.Area + point.Gorge) || !(point.HalfWidth >= 0f && point.HalfWidth <= RiverCourse.MAX_WIDTH))
                    throw new InvalidDataException($"River {river.ID} has a bad point in its course.");
        }
    }
}
