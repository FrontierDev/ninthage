using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>Saves and opens the world's <see cref="ZoneLayout"/>: one file, <c>WorldAuthoring/Zones/layout.json</c>.</summary>
    internal static class ZoneLayoutStore
    {
        internal const string PATH = "WorldAuthoring/Zones/layout.json";
        private const long MAX_BYTES = 32L * 1024 * 1024;

        [Serializable]
        private sealed class LayoutFile
        {
            public int Format = ZoneLayout.FORMAT;
            public int NextZoneID = 1;
            public int NextSubzoneID = 1;
            public List<LayoutZone> Zones = new();
        }

        /// <summary>The saved layout, or an empty one when there is no file. Throws <see cref="InvalidDataException"/> for a file that is too large, unreadable or breaks the rules.</summary>
        internal static ZoneLayout Open(string path = PATH)
        {
            var layout = new ZoneLayout();
            if (!File.Exists(path)) return layout;
            if (new FileInfo(path).Length > MAX_BYTES) throw new InvalidDataException($"{path} is larger than {MAX_BYTES / 1024 / 1024} MiB.");
            LayoutFile file;
            try { file = JsonUtility.FromJson<LayoutFile>(File.ReadAllText(path)); }
            catch (ArgumentException e) { throw new InvalidDataException($"{path} is not valid zone data: {e.Message}", e); }
            if (file == null || file.Format != ZoneLayout.FORMAT || file.Zones == null) throw new InvalidDataException($"{path} has an unknown format.");
            layout.NextZoneID = file.NextZoneID;
            layout.NextSubzoneID = file.NextSubzoneID;
            layout.Zones.AddRange(file.Zones);
            foreach (var zone in layout.Zones)
                if (zone?.Subzones != null)
                    foreach (var subzone in zone.Subzones)
                        if (subzone != null)
                        {
                            subzone.Wilderness ??= new WildMix();   // saved before sub-zones had a wilderness
                            subzone.Wilderness.Excluded ??= new List<string>();
                        }
            var problem = layout.Problem();
            if (problem != null) throw new InvalidDataException($"{path}: {problem}");
            return layout;
        }

        /// <summary>Writes the layout through a temporary file. Throws <see cref="InvalidDataException"/> before writing when it breaks the rules.</summary>
        internal static void Save(ZoneLayout layout, string path = PATH)
        {
            var problem = layout.Problem();
            if (problem != null) throw new InvalidDataException(problem);
            var text = JsonUtility.ToJson(new LayoutFile
            {
                NextZoneID = layout.NextZoneID,
                NextSubzoneID = layout.NextSubzoneID,
                Zones = layout.Zones
            }, true);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path + ".tmp", text);
            if (File.Exists(path)) File.Replace(path + ".tmp", path, null);
            else File.Move(path + ".tmp", path);
        }

        /// <summary>The names of all saved zones, sorted. Empty, with a warning in the Console, when the file can't be read.</summary>
        internal static List<string> AllNames()
        {
            try
            {
                var names = new SortedSet<string>();
                foreach (var zone in Open().Zones)
                    if (zone.Name.Length > 0) names.Add(zone.Name);
                return new List<string>(names);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                Debug.LogWarning(e.Message);
                return new List<string>();
            }
        }
    }
}
