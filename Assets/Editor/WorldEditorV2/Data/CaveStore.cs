using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// Saves caves as a folder of JSON files: one for the world (the next ID) and one for each cave, so people working on
    /// different caves don't change the same files. A save only writes the caves that changed.
    /// </summary>
    internal static class CaveStore
    {
        internal const string FOLDER = "WorldAuthoring/Caves";
        internal const int FORMAT = 2;
        private const int NODELESS = 1;   // caves saved before nodes: read with no nodes, so they can still be deleted
        private const string WORLD_FILE = "world.json";
        private const long MAX_BYTES = 8L * 1024 * 1024;

        [Serializable]
        private sealed class WorldFile
        {
            public int Format = FORMAT;
            public int NextID = 1;
        }

        [Serializable]
        private sealed class CaveFile
        {
            public int Format = FORMAT;
            public Cave Cave;
        }

        /// <summary>The path of a cave's file.</summary>
        internal static string CavePath(int id, string folder = FOLDER) => $"{folder}/Cave_{id}.json";

        /// <summary>
        /// Whether the cave a bake file is for still exists, from the file's name (Cave_{id}.json). A cave taken away without the
        /// Cave Studio's Delete (its creation undone, or its file removed) leaves its holes and ground files behind; those are no
        /// longer used.
        /// </summary>
        internal static bool Owns(string path) =>
            int.TryParse(Path.GetFileNameWithoutExtension(path).Substring("Cave_".Length), out var id) && File.Exists(CavePath(id));

        /// <summary>Every saved cave. An empty document when nothing is saved yet. Throws <see cref="InvalidDataException"/> for a file it cannot read.</summary>
        internal static CaveDocument Open(string folder = FOLDER)
        {
            var document = new CaveDocument();
            var worldPath = $"{folder}/{WORLD_FILE}";
            if (!File.Exists(worldPath)) return document;
            var world = ReadFile<WorldFile>(worldPath);
            if (world == null || (world.Format != FORMAT && world.Format != NODELESS) || world.NextID < 1) throw new InvalidDataException($"{worldPath} has an unknown format.");
            document.NextID = world.NextID;
            var paths = new List<string>(Directory.GetFiles(folder, "Cave_*.json"));
            paths.Sort(string.CompareOrdinal);
            foreach (var path in paths)
            {
                var file = ReadFile<CaveFile>(path);
                if (file == null || (file.Format != FORMAT && file.Format != NODELESS) || file.Cave == null) throw new InvalidDataException($"{path} has an unknown format.");
                if (document.Find(file.Cave.ID) != null) throw new InvalidDataException($"{path} repeats cave {file.Cave.ID}.");
                document.Caves.Add(file.Cave);
                document.NextID = Mathf.Max(document.NextID, file.Cave.ID + 1);
            }
            document.Caves.Sort((a, b) => a.ID.CompareTo(b.ID));
            return document;
        }

        /// <summary>
        /// Writes each cave whose text differs from its file, deletes the files of caves that are gone, and then writes the world
        /// file. Throws <see cref="InvalidDataException"/> before writing anything when two caves share an ID.
        /// </summary>
        internal static void Save(CaveDocument document, string folder = FOLDER)
        {
            var ids = new HashSet<int>();
            foreach (var cave in document.Caves)
                if (cave == null || !ids.Add(cave.ID) || cave.ID < 1) throw new InvalidDataException("Every cave needs an ID of its own.");
            Directory.CreateDirectory(folder);
            foreach (var cave in document.Caves)
            {
                var path = CavePath(cave.ID, folder);
                var text = JsonUtility.ToJson(new CaveFile { Cave = cave }, true);
                if (File.Exists(path) && File.ReadAllText(path) == text) continue;
                File.WriteAllText(path, text);
            }
            foreach (var path in Directory.GetFiles(folder, "Cave_*.json"))
            {
                var name = Path.GetFileNameWithoutExtension(path);
                if (int.TryParse(name.Substring("Cave_".Length), out var id) && !ids.Contains(id)) File.Delete(path);
            }
            File.WriteAllText($"{folder}/{WORLD_FILE}", JsonUtility.ToJson(new WorldFile { NextID = document.NextID }, true));
        }

        private static T ReadFile<T>(string path) where T : class
        {
            if (new FileInfo(path).Length > MAX_BYTES) throw new InvalidDataException($"{path} is larger than {MAX_BYTES / (1024 * 1024)} MB.");
            try
            {
                return JsonUtility.FromJson<T>(File.ReadAllText(path));
            }
            catch (ArgumentException exception)
            {
                throw new InvalidDataException($"{path} is not valid JSON: {exception.Message}");
            }
        }
    }
}
