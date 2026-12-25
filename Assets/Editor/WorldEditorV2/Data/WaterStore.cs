using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>Saves and opens the world's water bodies as <c>WorldAuthoring/Water/lakes.json</c>.</summary>
    internal static class WaterStore
    {
        internal const string FILE = "WorldAuthoring/Water/lakes.json";
        private const long MAX_BYTES = 8L * 1024 * 1024;

        internal static string StorePath() => Path.GetFullPath(FILE);

        /// <summary>The saved document, or a new empty one when there is no file. Throws <see cref="InvalidDataException"/> for a file that is too large, unreadable or breaks the document rules.</summary>
        internal static WaterDocument Open()
        {
            var path = StorePath();
            if (!File.Exists(path)) return new WaterDocument();
            if (new FileInfo(path).Length > MAX_BYTES) throw new InvalidDataException($"{FILE} is larger than {MAX_BYTES / 1024 / 1024} MiB.");
            WaterDocument document;
            try { document = JsonUtility.FromJson<WaterDocument>(File.ReadAllText(path)); }
            catch (ArgumentException e) { throw new InvalidDataException($"{FILE} is not valid water data: {e.Message}", e); }
            Validate(document);
            return document;
        }

        /// <summary>Writes the document to a temporary file, then replaces the saved file. Throws <see cref="InvalidDataException"/> before writing when the document breaks the rules.</summary>
        internal static void Save(WaterDocument document)
        {
            Validate(document);
            var path = StorePath();
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonUtility.ToJson(document, true));
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }

        private static void Validate(WaterDocument document)
        {
            if (document == null || document.Format != WaterDocument.FORMAT || document.Bodies == null)
                throw new InvalidDataException($"{FILE} has an unknown format.");
            if (document.Bodies.Count > WaterDocument.MAX_BODIES)
                throw new InvalidDataException($"{FILE} holds more than {WaterDocument.MAX_BODIES} bodies.");
            var seen = new HashSet<int>();
            foreach (var body in document.Bodies)
            {
                if (body == null || body.ID < 1 || body.ID >= document.NextID || !seen.Add(body.ID))
                    throw new InvalidDataException($"{FILE} has a body with a missing, duplicate or unissued ID.");
                if (body.Name == null || body.Name.Length > WaterDocument.MAX_NAME_LENGTH)
                    throw new InvalidDataException($"Water body {body.ID} has an invalid name.");
                if (!Enum.IsDefined(typeof(WaterKind), body.Kind))
                    throw new InvalidDataException($"Water body {body.ID} has an unknown kind.");
                if (!float.IsFinite(body.Level))
                    throw new InvalidDataException($"Water body {body.ID} has a non-finite level.");
                if (body.Outline == null || body.Outline.Count < WaterDocument.MIN_VERTICES || body.Outline.Count > WaterDocument.MAX_VERTICES)
                    throw new InvalidDataException($"Water body {body.ID} needs {WaterDocument.MIN_VERTICES} to {WaterDocument.MAX_VERTICES} outline vertices.");
                foreach (var point in body.Outline)
                    if (!float.IsFinite(point.x) || !float.IsFinite(point.y))
                        throw new InvalidDataException($"Water body {body.ID} has a non-finite outline vertex.");
            }
        }
    }
}
