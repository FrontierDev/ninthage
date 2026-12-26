using System;
using System.IO;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>The World Editor's saved environmental data, and the prevailing wind in it, for the water on the exported tiles.</summary>
    internal static class WaterWind
    {
        private static AzgaarEnvironmentalFields _fields;
        private static string _stamp;

        /// <summary>
        /// The saved environmental data that holds the prevailing wind, read again only after the file changes; or null, with
        /// the reason in <paramref name="problem"/>.
        /// </summary>
        internal static AzgaarEnvironmentalFields Open(out string problem)
        {
            var fields = Fields(out problem);
            if (fields == null || fields.HasPrevailingWind) return fields;
            problem = "The World Editor's environmental data holds no prevailing wind: import the Azgaar JSON again.";
            return null;
        }

        /// <summary>The same, with or without a wind.</summary>
        internal static AzgaarEnvironmentalFields Fields(out string problem)
        {
            problem = null;
            try
            {
                var key = AzgaarEnvironmentalFields.TerrainKey(Path.Combine(WorldAuthoringDefinition.DATA_PATH, "heightmap.f32"));
                var path = AzgaarEnvironmentalFields.StorePath(key);
                if (!File.Exists(path))
                {
                    problem = "The World Editor has no saved environmental data for this world.";
                    return null;
                }
                var stamp = path + "|" + FileHashCache.StampOf(path);
                if (stamp != _stamp)
                {
                    var world = JsonUtility.FromJson<WorldAuthoringDefinition>(File.ReadAllText(Path.Combine(WorldAuthoringDefinition.DATA_PATH, "world.json")));
                    _fields = AzgaarEnvironmentalFields.Open(path, world, key, out _);
                    _stamp = stamp;
                }
                return _fields;
            }
            catch (Exception e) when (e is IOException || e is InvalidDataException || e is ArgumentException)
            {
                problem = $"The World Editor's environmental data could not be read: {e.Message}";
            }
            return null;
        }

        /// <summary>The unit direction (x = world X, y = world Z) the wind blows towards at a world Z.</summary>
        internal static Vector2 Direction(AzgaarEnvironmentalFields fields, float worldZ)
        {
            var heading = fields.WindHeadingAt(worldZ);
            return new Vector2(Mathf.Sin(heading), Mathf.Cos(heading));
        }
    }
}
