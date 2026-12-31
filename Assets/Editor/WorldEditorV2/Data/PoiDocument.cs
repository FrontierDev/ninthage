using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>What a point of interest is for. Kinds get their own settings in later issues; for now they differ only in name and colour.</summary>
    internal enum PoiKind { Marker = 0, SpawnPoint = 1, ResurrectionPoint = 2, StartingPoint = 3 }

    /// <summary>A place in the world that gameplay refers to, set on the exported ground in the Gameplay Editor's POI tab.</summary>
    [Serializable]
    internal sealed class PointOfInterest
    {
        public int ID;
        public string Name = "";
        public PoiKind Kind;
        /// <summary>x = world X, y = world Z. The height comes from the ground, so the point stays on it when the terrain is edited.</summary>
        public Vector2 Position;
        /// <summary>Metres above the ground.</summary>
        public float Lift;
        /// <summary>The way it faces, in degrees clockwise from north (+Z).</summary>
        public float Yaw;
        /// <summary>Metres; 0 for a point with no area.</summary>
        public float Radius;
        public string Notes = "";
    }

    /// <summary>The world's points of interest. PoiStore saves each in the file of the region it lies in.</summary>
    internal sealed class PoiDocument
    {
        internal const int FORMAT = 1;
        internal const int MAX_NAME_LENGTH = 48;
        internal const int MAX_NOTES_LENGTH = 512;
        internal const float MAX_LIFT = 50f;
        internal const float MAX_RADIUS = 500f;

        internal int NextID = 1;
        internal readonly List<PointOfInterest> Points = new();
        /// <summary>Where and how each point was last read or saved, so a save writes only the regions that changed.</summary>
        internal readonly Dictionary<int, (Vector2Int Region, Hash128 Hash)> Saved = new();

        internal PointOfInterest Find(int id) => Points.Find(point => point.ID == id);

        internal PointOfInterest Add(PoiKind kind, Vector2 position)
        {
            var point = new PointOfInterest { ID = NextID++, Kind = kind, Position = position };
            point.Name = $"{KindName(kind)} {point.ID}";
            Points.Add(point);
            return point;
        }

        internal static string KindName(PoiKind kind) => kind switch
        {
            PoiKind.SpawnPoint => "Spawn point",
            PoiKind.ResurrectionPoint => "Resurrection point",
            PoiKind.StartingPoint => "Starting point",
            _ => "Marker"
        };

        /// <summary>The reason the document breaks the rules, or null when it keeps them.</summary>
        internal string Problem()
        {
            if (NextID < 1) return "The next point ID is below 1.";
            var seen = new HashSet<int>();
            foreach (var point in Points)
            {
                if (point == null || point.ID < 1 || point.ID >= NextID || !seen.Add(point.ID)) return "A point has a missing, duplicate or unissued ID.";
                var name = $"Point {point.ID}";
                if (point.Name == null || point.Name.Length > MAX_NAME_LENGTH) return $"{name} has an invalid name.";
                if (!Enum.IsDefined(typeof(PoiKind), point.Kind)) return $"{name} has an unknown kind.";
                if (!float.IsFinite(point.Position.x) || !float.IsFinite(point.Position.y)) return $"{name} has a position that is not a number.";
                if (!(point.Lift >= 0f && point.Lift <= MAX_LIFT) || !(point.Yaw >= 0f && point.Yaw < 360f) || !(point.Radius >= 0f && point.Radius <= MAX_RADIUS))
                    return $"{name} has a lift, facing or radius out of bounds.";
                if (point.Notes == null || point.Notes.Length > MAX_NOTES_LENGTH) return $"{name} has notes longer than {MAX_NOTES_LENGTH} characters.";
            }
            return null;
        }
    }
}
