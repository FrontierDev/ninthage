using System;
using System.Collections.Generic;
using Game.Editor.TreeStudio;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// Something put in place by hand in a tile scene, which Apply takes in before it builds the tile again
    /// (TerrainTilePlantApply): a prefab added under an area's object there, or one the area placed that was moved, turned or
    /// scaled. Apply puts it back in the same tile exactly so, whatever the area places.
    /// </summary>
    [Serializable]
    internal sealed class PlacedPlant
    {
        /// <summary>Unique within its area, never reused.</summary>
        public int ID;
        /// <summary>The GUID of the prefab asset.</summary>
        public string Prefab = "";
        /// <summary>The tile whose scene holds it, which need not be the tile under it.</summary>
        public Vector2Int Tile;
        /// <summary>x = world X, y = world Z.</summary>
        public Vector2 Position;
        /// <summary>Metres above the ground, so it stays on the ground when the terrain is edited.</summary>
        public float Lift;
        public Quaternion Rotation = Quaternion.identity;
        public Vector3 Scale = Vector3.one;
    }

    /// <summary>
    /// What grows on one stretch of ground, with its hand edits. Either the fill of a sub-zone (<see cref="FillsSubzone"/>), made
    /// and kept in step with the zone layout by <see cref="PlantDocument.Sync"/>, which grows the sub-zone's mix
    /// (LayoutSubzone.Wilderness) wherever that sub-zone is the one on top; or a wilderness area painted in the Environment Editor's
    /// Wilderness tab, which grows its own <see cref="Growth"/> where it lies outside every sub-zone. Where painted areas overlap,
    /// the one listed later is on top: inside it, the painted areas below place nothing.
    /// </summary>
    [Serializable]
    internal sealed class PlantArea
    {
        public int ID;
        public string Name = "";
        /// <summary>The ID of the sub-zone it fills; 0 for a painted wilderness area. Its outline is then a copy of the sub-zone's.</summary>
        public int FillsSubzone;
        /// <summary>What a painted area grows; unused by a sub-zone's fill, which grows the sub-zone's mix.</summary>
        public WildMix Growth = new();
        /// <summary>Times every amount of the mix.</summary>
        public float Density = 1f;
        /// <summary>Metres inside the outline over which fewer and fewer stand towards the edge; 0 for a hard edge.</summary>
        public float Feather = PlantDocument.USUAL_FEATHER;
        /// <summary>Another seed gives another layout with the same settings.</summary>
        public int Seed = 1;
        /// <summary>Corners of the outline in order (x = world X, y = world Z). The last joins the first.</summary>
        public List<Vector2> Outline = new();
        /// <summary>Spots (<see cref="Spot"/>) where something it placed was deleted or moved by hand: it places nothing there again.</summary>
        public List<Vector2Int> Removed = new();
        /// <summary>What was put in place by hand under its object.</summary>
        public List<PlacedPlant> Placed = new();
        public int NextPlacedID = 1;
        /// <summary>Raised by "Forget hand edits": the tiles are built again without taking in what their scenes hold.</summary>
        public int Forgotten;

        /// <summary>A spot's key: the world X and Z in whole centimetres.</summary>
        internal static Vector2Int Spot(Vector2 place) => new(Mathf.RoundToInt(place.x * 100f), Mathf.RoundToInt(place.y * 100f));

        /// <summary>Whether it holds any hand edits.</summary>
        internal bool Edited => Removed.Count > 0 || Placed.Count > 0;

        /// <summary>The bounds its spots can fall in: a sub-zone's fill reaches half the blend band past its outline.</summary>
        internal Rect LayBounds()
        {
            var bounds = Bounds();
            if (FillsSubzone == 0) return bounds;
            const float HALF = PlantDocument.BLEND * 0.5f;
            return Rect.MinMaxRect(bounds.xMin - HALF, bounds.yMin - HALF, bounds.xMax + HALF, bounds.yMax + HALF);
        }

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

        /// <summary>Metres from a place to the nearest edge of the outline.</summary>
        internal float Depth(Vector2 place)
        {
            var nearest = float.MaxValue;
            for (int i = 0, j = Outline.Count - 1; i < Outline.Count; j = i++)
            {
                var a = Outline[j];
                var along = Outline[i] - a;
                var length = along.sqrMagnitude;
                var t = length > 0f ? Mathf.Clamp01(Vector2.Dot(place - a, along) / length) : 0f;
                nearest = Mathf.Min(nearest, (a + along * t - place).sqrMagnitude);
            }
            return Mathf.Sqrt(nearest);
        }

        /// <summary>Area inside the outline in square metres.</summary>
        internal float Area()
        {
            var twice = 0d;
            for (int i = 0, j = Outline.Count - 1; i < Outline.Count; j = i++)
                twice += (double)Outline[j].x * Outline[i].y - (double)Outline[i].x * Outline[j].y;
            return (float)Math.Abs(twice * 0.5d);
        }

        /// <summary>The region file it is saved in: that of its first corner.</summary>
        internal Vector2Int Region() => RegionFiles.Of(Outline[0]);
    }

    /// <summary>The world's wilderness areas. PlantStore saves each in the file of the region its first corner lies in.</summary>
    internal sealed class PlantDocument
    {
        internal const int FORMAT = 1;
        internal const int MAX_NAME_LENGTH = 48;
        internal const int MIN_POINTS = 3;
        internal const int MAX_POINTS = 1024;
        internal const float MAX_SPAN = RegionFiles.METRES;   // metres: the widest an outline may be, so an area's tiles are always found near it
        internal const float MIN_DENSITY = 0.1f, MAX_DENSITY = 3f;
        internal const float MAX_FEATHER = 50f, USUAL_FEATHER = 8f;
        internal const int MAX_HAND_EDITS = 10000;   // removed spots, and placed things, in one area
        internal const float MAX_LIFT = 100f;
        internal const float BLEND = 60f;           // metres: the band where two sub-zones' wilderness hands over, half on each side of the edge
        private const float SPREAD_PAD = 12f;       // metres round a window also laid out, so things just outside it can stop things inside

        internal int NextID = 1;
        // The sub-zone fills: their outlines may be as wide as the sub-zones'.
        private const float MAX_FILL_SPAN = 64f * 1024f;
        internal readonly List<PlantArea> Areas = new();
        /// <summary>Where and how each area was last read or saved, so a save writes only the regions that changed.</summary>
        internal readonly Dictionary<int, (Vector2Int Region, Hash128 Hash)> Saved = new();

        internal PlantArea Find(int id) => Areas.Find(area => area.ID == id);

        /// <summary>Adds an area on top of all others.</summary>
        internal PlantArea Add(IReadOnlyList<Vector2> outline)
        {
            var area = new PlantArea { ID = NextID++, Seed = NextID * 7919, Outline = new List<Vector2>(outline) };
            area.Name = $"Wilderness {area.ID}";
            Areas.Add(area);
            return area;
        }

        /// <summary>The reason the document breaks the rules, or null when it keeps them.</summary>
        internal string Problem()
        {
            if (NextID < 1) return "The next area ID is below 1.";
            var seen = new HashSet<int>();
            var fills = new HashSet<int>();
            foreach (var area in Areas)
            {
                if (area == null || area.ID < 1 || area.ID >= NextID || !seen.Add(area.ID)) return "An area has a missing, duplicate or unissued ID.";
                var name = $"Area {area.ID}";
                if (area.Name == null || area.Name.Length > MAX_NAME_LENGTH) return $"{name} has an invalid name.";
                if (!(area.Density >= MIN_DENSITY && area.Density <= MAX_DENSITY) || !(area.Feather >= 0f && area.Feather <= MAX_FEATHER))
                    return $"{name} has a density or feather out of bounds.";
                if (area.Outline == null || area.Outline.Count < MIN_POINTS || area.Outline.Count > MAX_POINTS)
                    return $"{name} needs {MIN_POINTS} to {MAX_POINTS} corners.";
                foreach (var point in area.Outline)
                    if (!float.IsFinite(point.x) || !float.IsFinite(point.y)) return $"{name} has a corner that is not a number.";
                var bounds = area.Bounds();
                var span = area.FillsSubzone > 0 ? MAX_FILL_SPAN : MAX_SPAN;
                if (bounds.width > span || bounds.height > span) return $"{name} is wider than {span:0} m.";
                if (area.FillsSubzone < 0 || area.FillsSubzone > 0 && !fills.Add(area.FillsSubzone)) return $"{name} fills a sub-zone another area fills.";
                if (area.Growth == null) return $"{name} has no growth.";
                var growth = area.Growth.Problem();
                if (growth != null) return $"{name}: {growth}";
                if (area.Removed == null || area.Placed == null || area.Removed.Count > MAX_HAND_EDITS || area.Placed.Count > MAX_HAND_EDITS)
                    return $"{name} has more than {MAX_HAND_EDITS} hand edits of one kind.";
                if (area.Forgotten < 0) return $"{name} has a negative Forgotten count.";
                var placedIDs = new HashSet<int>();
                foreach (var placed in area.Placed)
                {
                    if (placed == null || placed.ID < 1 || placed.ID >= area.NextPlacedID || !placedIDs.Add(placed.ID)) return $"{name} has a hand-placed thing with a missing, duplicate or unissued ID.";
                    if (string.IsNullOrEmpty(placed.Prefab)) return $"{name} has a hand-placed thing without a prefab.";
                    var q = placed.Rotation;
                    if (!float.IsFinite(placed.Position.x) || !float.IsFinite(placed.Position.y) || !(Mathf.Abs(placed.Lift) <= MAX_LIFT)
                        || !float.IsFinite(q.x) || !float.IsFinite(q.y) || !float.IsFinite(q.z) || !float.IsFinite(q.w) || q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w < 0.5f
                        || !(placed.Scale.x > 0f && placed.Scale.y > 0f && placed.Scale.z > 0f) || !float.IsFinite(placed.Scale.x + placed.Scale.y + placed.Scale.z))
                        return $"{name} has a hand-placed thing with a position, rotation or scale out of bounds.";
                }
            }
            return null;
        }

        /// <summary>
        /// Keeps one fill area for every sub-zone of the layout, at the bottom of the list: adds those missing, drops those whose
        /// sub-zone is gone (with their hand edits), and copies each sub-zone's name and outline. Returns whether anything changed.
        /// </summary>
        internal bool Sync(ZoneLayout layout)
        {
            if (layout == null) return false;
            var changed = false;
            var subzones = new Dictionary<int, LayoutSubzone>();
            foreach (var zone in layout.Zones)
                foreach (var subzone in zone.Subzones)
                    if (subzone.Outline.Count >= MIN_POINTS && subzone.Outline.Count <= MAX_POINTS) subzones[subzone.ID] = subzone;
            changed |= Areas.RemoveAll(area => area.FillsSubzone > 0 && !subzones.ContainsKey(area.FillsSubzone)) > 0;
            var at = 0;
            foreach (var (id, subzone) in subzones)
            {
                var fill = Areas.Find(area => area.FillsSubzone == id);
                if (fill == null)
                {
                    fill = new PlantArea { ID = NextID++, FillsSubzone = id, Seed = NextID * 7919, Feather = 0f };
                    Areas.Insert(at, fill);
                    changed = true;
                }
                at++;
                var name = subzone.Name.Length > 0 ? subzone.Name : $"Sub-zone {id}";
                if (fill.Name != name)
                {
                    fill.Name = name;
                    changed = true;
                }
                if (!Same(fill.Outline, subzone.Outline))
                {
                    fill.Outline = new List<Vector2>(subzone.Outline);
                    changed = true;
                }
            }
            return changed;
        }

        private static bool Same(List<Vector2> a, List<Vector2> b)
        {
            if (a.Count != b.Count) return false;
            for (var i = 0; i < a.Count; i++)
                if (a[i] != b[i]) return false;
            return true;
        }

        /// <summary>
        /// Adds to <paramref name="into"/> everything the areas place inside <paramref name="window"/>, each with its mix as a preset
        /// from <paramref name="mix"/> (null when nothing grows there): a sub-zone's fill where its sub-zone is the one on top, handing
        /// over to the neighbouring sub-zone's fill across a band of <see cref="BLEND"/> metres, and a painted area where it lies
        /// outside every sub-zone and no painted area listed after it covers it. Nothing stands inside another thing's room: where two
        /// would, the one with the larger room stays. Removed spots are left out. With <paramref name="height"/> (world Y of the ground
        /// at a world X and Z), <paramref name="shore"/> (the shore's Edge at a place) and <paramref name="water"/> the layout answers
        /// the ground and the water (PlacementLayout.Area); without water nothing of PresetSpot.Water is laid. Hand-placed things (<see cref="PlantArea.Placed"/>) are not spots: Bake places them itself. Throws
        /// ArgumentException when an area has too many group cells in the window (PlacementLayout).
        /// </summary>
        internal void Lay(Rect window, ZoneLayout layout, Func<PlantArea, PlacementPreset> mix, List<(PlantArea Area, PlacementLayout.Spot Spot)> into,
            Func<float, float, float> height = null, Func<Vector2, float> shore = null, Func<Vector2, PlacementLayout.WaterAt> water = null)
        {
            if (layout == null) return;
            var padded = Rect.MinMaxRect(window.xMin - SPREAD_PAD, window.yMin - SPREAD_PAD, window.xMax + SPREAD_PAD, window.yMax + SPREAD_PAD);
            var spots = new List<PlacementLayout.Spot>();
            var laid = new List<(PlantArea Area, PlacementLayout.Spot Spot, float Room, int Order)>();
            var boxes = Areas.ConvertAll(area => area.Bounds());
            var reaches = Areas.ConvertAll(area => area.LayBounds());
            var presets = Areas.ConvertAll(area => mix(area));
            var grows = new bool[Areas.Count];
            for (var i = 0; i < Areas.Count; i++)
                grows[i] = presets[i] != null && presets[i].Items.Count > 0 && (Areas[i].FillsSubzone == 0 || layout.FindSubzone(Areas[i].FillsSubzone, out _) != null);
            for (var i = 0; i < Areas.Count; i++)
            {
                var area = Areas[i];
                if (!grows[i] || !reaches[i].Overlaps(padded)) continue;
                var subzone = area.FillsSubzone > 0 ? layout.FindSubzone(area.FillsSubzone, out _) : null;
                spots.Clear();
                var laying = Layout(area, subzone, presets[i], layout);
                laying.Height = height;
                laying.Shore = shore;
                laying.Water = water;
                if (subzone != null)
                {
                    var index = i;
                    laying.Inside = _ => true;
                    laying.Share = place => Blend(index, place, layout, grows, reaches);
                }
                PlacementLayout.Lay(laying, padded, spots);
                var removed = new HashSet<Vector2Int>(area.Removed);
                foreach (var spot in spots)
                    if ((subzone != null || !Covered(i, spot.Position, boxes)) && !removed.Contains(PlantArea.Spot(spot.Position)))
                        laid.Add((area, spot, presets[i].Items[spot.Item].Room, i));
            }
            foreach (var (area, spot, _, _) in Spread(laid))
                if (window.Contains(spot.Position)) into.Add((area, spot));
        }

        // The share of the spots of the fill Areas[index] kept at a place: all of them deep inside its sub-zone where it is the one on
        // top, none outside, and across the band where it meets another sub-zone whose fill grows something, a smooth hand-over:
        // each fill near the place weighs by how far inside its own outline the place lies, and takes that share of the whole.
        private float Blend(int index, Vector2 place, ZoneLayout layout, bool[] grows, List<Rect> reaches)
        {
            const float HALF = BLEND * 0.5f;
            var top = layout.Locate(place, out _);
            var topFill = top != null ? Areas.FindIndex(area => area.FillsSubzone == top.ID) : -1;
            var mine = Areas[index].FillsSubzone == top?.ID;
            // Outside every sub-zone, in one whose fill grows nothing, or deep inside the one on top: no hand-over.
            if (topFill < 0 || !grows[topFill] || Areas[topFill].Depth(place) >= HALF) return mine ? 1f : 0f;
            float own = 0f, all = 0f;
            for (var k = 0; k < Areas.Count; k++)
            {
                var other = Areas[k];
                if (other.FillsSubzone == 0 || !grows[k] || !reaches[k].Contains(place)) continue;
                var depth = other.Depth(place);
                var signed = other.Contains(place) ? depth : -depth;
                if (signed <= -HALF) continue;
                var t = Mathf.Clamp01((signed + HALF) / BLEND);
                var weight = t * t * (3f - 2f * t);
                all += weight;
                if (k == index) own = weight;
            }
            return all > 0f ? own / all : 0f;
        }

        // The spots with nothing inside another's room: the larger rooms first, then in the areas' order, then by place, so the same
        // spots always win whatever window they were laid out in.
        private static List<(PlantArea Area, PlacementLayout.Spot Spot, float Room, int Order)> Spread(List<(PlantArea Area, PlacementLayout.Spot Spot, float Room, int Order)> laid)
        {
            const float CELL = 4f;
            laid.Sort((a, b) =>
            {
                if (a.Room != b.Room) return b.Room.CompareTo(a.Room);
                if (a.Order != b.Order) return a.Order.CompareTo(b.Order);
                return a.Spot.Position.x != b.Spot.Position.x ? a.Spot.Position.x.CompareTo(b.Spot.Position.x) : a.Spot.Position.y.CompareTo(b.Spot.Position.y);
            });
            var most = 0f;
            foreach (var entry in laid) most = Mathf.Max(most, entry.Room);
            var kept = new List<(PlantArea Area, PlacementLayout.Spot Spot, float Room, int Order)>();
            var cells = new Dictionary<Vector2Int, List<int>>();
            foreach (var entry in laid)
            {
                var place = entry.Spot.Position;
                var reach = Mathf.CeilToInt((entry.Room + most) / CELL);
                int cx = Mathf.FloorToInt(place.x / CELL), cz = Mathf.FloorToInt(place.y / CELL);
                var free = true;
                for (var dz = -reach; dz <= reach && free; dz++)
                    for (var dx = -reach; dx <= reach && free; dx++)
                    {
                        if (!cells.TryGetValue(new Vector2Int(cx + dx, cz + dz), out var near)) continue;
                        foreach (var k in near)
                        {
                            var limit = entry.Room + kept[k].Room;
                            if ((kept[k].Spot.Position - place).sqrMagnitude < limit * limit * 0.98f)
                            {
                                free = false;
                                break;
                            }
                        }
                    }
                if (!free) continue;
                var key = new Vector2Int(cx, cz);
                if (!cells.TryGetValue(key, out var list)) cells[key] = list = new List<int>();
                list.Add(kept.Count);
                kept.Add(entry);
            }
            return kept;
        }

        /// <summary>The sub-zones whose outlines' bounds overlap the bounds an area's spots can fall in (<see cref="PlantArea.LayBounds"/>),
        /// in the layout's order (the one on top last).</summary>
        internal static List<LayoutSubzone> SubzonesUnder(PlantArea area, ZoneLayout layout)
        {
            var under = new List<LayoutSubzone>();
            if (layout == null) return under;
            var bounds = area.LayBounds();
            foreach (var zone in layout.Zones)
                foreach (var subzone in zone.Subzones)
                    if (subzone.Outline.Count >= ZoneLayout.MIN_POINTS && subzone.Bounds().Overlaps(bounds)) under.Add(subzone);
            return under;
        }

        /// <summary>What PlacementLayout needs of an area: a sub-zone's fill has no feather, so neighbouring sub-zones meet without a gap.</summary>
        internal static PlacementLayout.Area Layout(PlantArea area, LayoutSubzone subzone, PlacementPreset preset, ZoneLayout layout) => new()
        {
            Preset = preset, Seed = area.Seed, Density = area.Density, Feather = subzone != null ? 0f : area.Feather, Bounds = area.LayBounds(),
            Inside = subzone != null ? place => layout.Locate(place, out _) == subzone : place => area.Contains(place) && layout.Locate(place, out _) == null,
            Depth = area.Depth
        };

        // Whether a painted area listed after the given one covers a place.
        private bool Covered(int below, Vector2 place, List<Rect> boxes)
        {
            for (var k = below + 1; k < Areas.Count; k++)
                if (Areas[k].FillsSubzone == 0 && boxes[k].Contains(place) && Areas[k].Contains(place)) return true;
            return false;
        }
    }
}
