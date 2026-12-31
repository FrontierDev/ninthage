using System;
using System.Collections.Generic;
using Game.Shared.Utility;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// One sub-zone: an area drawn as an outline on the ground, with the level range of the creatures in it and the music and
    /// environment profile used there. Its zone is the <see cref="LayoutZone"/> whose <see cref="LayoutZone.Subzones"/> hold it.
    /// </summary>
    [Serializable]
    internal sealed class LayoutSubzone
    {
        /// <summary>Unique among all sub-zones of the world, never reused.</summary>
        public int ID;
        public string Name = "";
        public int MinLevel = ExperienceCalculator.MIN_LEVEL;
        public int MaxLevel = ExperienceCalculator.MIN_LEVEL;
        /// <summary>0..255; 0 uses the zone's.</summary>
        public int MusicID;
        /// <summary>0..255; 0 uses the zone's.</summary>
        public int EnvironmentID;
        /// <summary>Corners of the outline in order (x = world X, y = world Z). The last joins the first.</summary>
        public List<Vector2> Outline = new();
        /// <summary>What grows where wilderness is painted inside it (Environment Editor, Wilderness tab).</summary>
        public WildMix Wilderness = new();

        internal Rect Bounds()
        {
            float minX = float.MaxValue, minZ = float.MaxValue, maxX = float.MinValue, maxZ = float.MinValue;
            foreach (var point in Outline)
            {
                minX = Mathf.Min(minX, point.x); maxX = Mathf.Max(maxX, point.x);
                minZ = Mathf.Min(minZ, point.y); maxZ = Mathf.Max(maxZ, point.y);
            }
            return Rect.MinMaxRect(minX, minZ, maxX, maxZ);
        }

        /// <summary>Whether the place lies inside the outline (even-odd rule).</summary>
        internal bool Contains(Vector2 place)
        {
            var inside = false;
            for (int i = 0, j = Outline.Count - 1; i < Outline.Count; j = i++)
            {
                var a = Outline[i];
                var b = Outline[j];
                if ((a.y > place.y) != (b.y > place.y) && place.x < (b.x - a.x) * (place.y - a.y) / (b.y - a.y) + a.x) inside = !inside;
            }
            return inside;
        }

        /// <summary>Area inside the outline in square metres.</summary>
        internal float Area()
        {
            var twice = 0d;
            for (int i = 0, j = Outline.Count - 1; i < Outline.Count; j = i++)
                twice += (double)Outline[j].x * Outline[i].y - (double)Outline[i].x * Outline[j].y;
            return (float)Math.Abs(twice * 0.5d);
        }
    }

    /// <summary>One zone: a name, the music and environment profile its sub-zones use by default, and the sub-zones themselves.
    /// The zone covers exactly the ground its sub-zones cover.</summary>
    [Serializable]
    internal sealed class LayoutZone
    {
        public int ID;
        public string Name = "";
        /// <summary>0..255.</summary>
        public int MusicID;
        /// <summary>0..255.</summary>
        public int EnvironmentID;
        public List<LayoutSubzone> Subzones = new();

        /// <summary>Smallest rectangle round every sub-zone; an empty rectangle at the origin when there are none.</summary>
        internal Rect Bounds()
        {
            if (Subzones.Count == 0) return Rect.zero;
            var bounds = Subzones[0].Bounds();
            for (var i = 1; i < Subzones.Count; i++)
            {
                var next = Subzones[i].Bounds();
                bounds = Rect.MinMaxRect(Mathf.Min(bounds.xMin, next.xMin), Mathf.Min(bounds.yMin, next.yMin),
                    Mathf.Max(bounds.xMax, next.xMax), Mathf.Max(bounds.yMax, next.yMax));
            }
            return bounds;
        }
    }

    /// <summary>
    /// The world's zones and sub-zones, drawn as outlines in the Gameplay Editor's Zones tab. Where outlines overlap, the sub-zone
    /// that comes later (zones in order, then sub-zones in order) is on top. ZoneLayoutStore saves it.
    /// </summary>
    internal sealed class ZoneLayout
    {
        internal const int FORMAT = 1;
        internal const int MAX_NAME_LENGTH = 48;
        internal const int MAX_ZONES = 255;
        internal const int MAX_SUBZONES = 255;   // in one zone
        internal const int MIN_POINTS = 3;
        internal const int MAX_POINTS = 1024;
        internal const int MAX_PROFILE_ID = 255;   // music and environment IDs

        internal int NextZoneID = 1;
        internal int NextSubzoneID = 1;
        internal readonly List<LayoutZone> Zones = new();

        internal LayoutZone Find(int zoneID) => Zones.Find(zone => zone.ID == zoneID);

        internal LayoutSubzone FindSubzone(int subzoneID, out LayoutZone zone)
        {
            foreach (var candidate in Zones)
            {
                var subzone = candidate.Subzones.Find(s => s.ID == subzoneID);
                if (subzone == null) continue;
                zone = candidate;
                return subzone;
            }
            zone = null;
            return null;
        }

        /// <summary>A new zone at the end of the list; null when there are <see cref="MAX_ZONES"/> already.</summary>
        internal LayoutZone AddZone(string name)
        {
            if (Zones.Count >= MAX_ZONES) return null;
            var zone = new LayoutZone { ID = NextZoneID++, Name = name };
            Zones.Add(zone);
            return zone;
        }

        /// <summary>A new sub-zone at the end of the zone's list, with a copy of the outline; null when the zone has <see cref="MAX_SUBZONES"/> already.</summary>
        internal LayoutSubzone AddSubzone(LayoutZone zone, string name, IReadOnlyList<Vector2> outline)
        {
            if (zone.Subzones.Count >= MAX_SUBZONES) return null;
            var subzone = new LayoutSubzone { ID = NextSubzoneID++, Name = name, Outline = new List<Vector2>(outline) };
            zone.Subzones.Add(subzone);
            return subzone;
        }

        /// <summary>The sub-zone on top at the place, and its zone; null when the place lies in none.</summary>
        internal LayoutSubzone Locate(Vector2 place, out LayoutZone zone)
        {
            for (var z = Zones.Count - 1; z >= 0; z--)
            {
                var subzones = Zones[z].Subzones;
                for (var s = subzones.Count - 1; s >= 0; s--)
                {
                    if (!subzones[s].Bounds().Contains(place) || !subzones[s].Contains(place)) continue;
                    zone = Zones[z];
                    return subzones[s];
                }
            }
            zone = null;
            return null;
        }

        /// <summary>The reason the layout breaks the rules, or null when it keeps them.</summary>
        internal string Problem()
        {
            if (NextZoneID < 1 || NextSubzoneID < 1) return "The next zone or sub-zone ID is below 1.";
            if (Zones.Count > MAX_ZONES) return $"There are more than {MAX_ZONES} zones.";
            var zoneIDs = new HashSet<int>();
            var subzoneIDs = new HashSet<int>();
            foreach (var zone in Zones)
            {
                if (zone == null || zone.ID < 1 || zone.ID >= NextZoneID || !zoneIDs.Add(zone.ID)) return "A zone has a missing, duplicate or unissued ID.";
                if (zone.Name == null || zone.Name.Length > MAX_NAME_LENGTH) return $"Zone {zone.ID} has an invalid name.";
                if (!ProfileID(zone.MusicID) || !ProfileID(zone.EnvironmentID)) return $"Zone {zone.ID} has a music or environment ID out of 0..{MAX_PROFILE_ID}.";
                if (zone.Subzones == null || zone.Subzones.Count > MAX_SUBZONES) return $"Zone {zone.ID} has more than {MAX_SUBZONES} sub-zones.";
                foreach (var subzone in zone.Subzones)
                {
                    if (subzone == null || subzone.ID < 1 || subzone.ID >= NextSubzoneID || !subzoneIDs.Add(subzone.ID)) return "A sub-zone has a missing, duplicate or unissued ID.";
                    var name = $"Sub-zone {subzone.ID}";
                    if (subzone.Name == null || subzone.Name.Length > MAX_NAME_LENGTH) return $"{name} has an invalid name.";
                    if (subzone.MinLevel < ExperienceCalculator.MIN_LEVEL || subzone.MaxLevel > ExperienceCalculator.MAX_LEVEL || subzone.MinLevel > subzone.MaxLevel)
                        return $"{name} has a level range outside {ExperienceCalculator.MIN_LEVEL}..{ExperienceCalculator.MAX_LEVEL}.";
                    if (!ProfileID(subzone.MusicID) || !ProfileID(subzone.EnvironmentID)) return $"{name} has a music or environment ID out of 0..{MAX_PROFILE_ID}.";
                    if (subzone.Outline == null || subzone.Outline.Count < MIN_POINTS || subzone.Outline.Count > MAX_POINTS)
                        return $"{name} needs {MIN_POINTS} to {MAX_POINTS} corners.";
                    foreach (var point in subzone.Outline)
                        if (!float.IsFinite(point.x) || !float.IsFinite(point.y)) return $"{name} has a corner that is not a number.";
                    if (subzone.Wilderness == null) return $"{name} has no wilderness.";
                    var wild = subzone.Wilderness.Problem();
                    if (wild != null) return $"{name}: {wild}";
                }
            }
            return null;
        }

        private static bool ProfileID(int id) => id >= 0 && id <= MAX_PROFILE_ID;
    }
}
