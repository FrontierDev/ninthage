using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>
    /// Lays out what a placement preset puts in an area: loose groups on a grid that is fixed to the world, members round each group's
    /// middle, and single ones on the open ground between. Everything comes from the seed and the place, never from what else was
    /// laid out first: the same area and seed always give the same spots, a spot does not depend on the window asked for, and
    /// moving one corner of an outline changes only the spots near the edges that moved.
    /// </summary>
    internal static class PlacementLayout
    {
        private const float RING = 1.6f;          // AroundGroups members stand between 1 and this many group radii from the middle
        private const float MIDDLE_JITTER = 0.2f; // a group's middle lies within this share of the spacing from its cell's middle
        private const int TRIES = 6;              // places tried for a member before it is left out
        private const int MOST_CELLS = 250000;    // cells of one item looked at in one call: past this the window is too large

        /// <summary>One thing to place: the item of the preset, where it stands (x = world X, y = world Z), and how it is turned and scaled.</summary>
        internal readonly struct Spot
        {
            internal readonly int Item;        // index into the preset's Items
            internal readonly Vector2 Position;
            internal readonly float Yaw;       // degrees
            internal readonly float Scale;
            internal readonly int Variant;     // never negative; the caller picks prefab Variant % count

            internal Spot(int item, Vector2 position, float yaw, float scale, int variant)
            {
                Item = item;
                Position = position;
                Yaw = yaw;
                Scale = scale;
                Variant = variant;
            }
        }

        /// <summary>What the layout needs of one area: its preset and settings, and its outline as tests.</summary>
        internal sealed class Area
        {
            internal PlacementPreset Preset;
            internal int Seed;
            internal float Density = 1f;            // times every item's PerHectare
            internal float Feather;                 // metres inside the outline over which fewer and fewer stand towards the edge
            internal Rect Bounds;                   // round the outline
            internal Func<Vector2, bool> Inside;    // whether a place lies inside the outline
            internal Func<Vector2, float> Depth;    // metres from a place inside to the nearest edge of the outline
        }

        /// <summary>
        /// Adds to <paramref name="into"/> every spot of the area whose middle lies inside <paramref name="window"/>. The preset must
        /// keep the rules (PlacementPreset.Problem() is null). Items without a species are skipped. Throws
        /// <see cref="ArgumentException"/> when an item is so dense, or the window so large, that one item would look at more than
        /// <see cref="MOST_CELLS"/> cells.
        /// </summary>
        internal static void Lay(Area area, Rect window, List<Spot> into)
        {
            var preset = area.Preset;
            var items = preset.Items;
            var reach = Reach(preset);
            var look = Overlap(window, area.Bounds);
            if (look.width <= 0f || look.height <= 0f) return;

            // Groups: one place for a group in every cell of the world's grid, some of them left as clearings.
            var spacing = preset.GroupSpacing;
            var groupsPerHectare = (1f - preset.Clearings) * 10000f / (spacing * spacing);
            var members = new List<(Vector2 Position, float Room)>();
            int cx0 = Mathf.FloorToInt((look.xMin - reach) / spacing), cx1 = Mathf.FloorToInt((look.xMax + reach) / spacing);
            int cz0 = Mathf.FloorToInt((look.yMin - reach) / spacing), cz1 = Mathf.FloorToInt((look.yMax + reach) / spacing);
            Check((long)(cx1 - cx0 + 1) * (cz1 - cz0 + 1));
            for (var cz = cz0; cz <= cz1; cz++)
                for (var cx = cx0; cx <= cx1; cx++)
                {
                    if (!Group(area, cx, cz, out var middle)) continue;
                    members.Clear();
                    for (var i = 0; i < items.Count; i++)
                    {
                        var item = items[i];
                        if (item.Species == null || item.Spot == PresetSpot.Between || groupsPerHectare <= 0f) continue;
                        var random = new TreeRng(Hash(area.Seed, cx, cz, 1000 + i));
                        var expected = item.PerHectare * area.Density / groupsPerHectare;
                        var count = Mathf.FloorToInt(expected) + (random.Chance(expected - Mathf.Floor(expected)) ? 1 : 0);
                        for (var k = 0; k < count; k++)
                        {
                            var found = false;
                            var place = Vector2.zero;
                            for (var t = 0; t < TRIES && !found; t++)
                            {
                                var angle = random.Range(0f, Mathf.PI * 2f);
                                var distance = item.Spot == PresetSpot.InGroups
                                    ? preset.GroupRadius * Mathf.Sqrt(random.Value())
                                    : preset.GroupRadius * random.Range(1f, RING);
                                place = middle + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * distance;
                                found = Free(members, place, item.Room);
                            }
                            var spot = Draw(i, item, place, random, out var keep);
                            if (!found) continue;
                            // Taken whether or not it is kept, so a member never depends on the window or the outline.
                            members.Add((place, item.Room));
                            if (window.Contains(place) && Keeps(area, place, keep)) into.Add(spot);
                        }
                    }
                }

            // Single ones on the open ground: one place on each item's own grid, kept where no group stands.
            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                var perHectare = item.PerHectare * area.Density;
                if (item.Species == null || item.Spot != PresetSpot.Between || perHectare <= 0f) continue;
                var cell = 100f / Mathf.Sqrt(perHectare);
                int x0 = Mathf.FloorToInt(look.xMin / cell), x1 = Mathf.FloorToInt(look.xMax / cell);
                int z0 = Mathf.FloorToInt(look.yMin / cell), z1 = Mathf.FloorToInt(look.yMax / cell);
                Check((long)(x1 - x0 + 1) * (z1 - z0 + 1));
                for (var z = z0; z <= z1; z++)
                    for (var x = x0; x <= x1; x++)
                    {
                        var random = new TreeRng(Hash(area.Seed, x, z, 5000 + i));
                        var place = new Vector2((x + random.Value()) * cell, (z + random.Value()) * cell);
                        var spot = Draw(i, item, place, random, out var keep);
                        if (!window.Contains(place) || InGroup(area, place, item.Room) || !Keeps(area, place, keep)) continue;
                        into.Add(spot);
                    }
            }
        }

        /// <summary>The metres beyond its outline's bounds within which an area's spots can change what is laid round them: groups whose middle lies outside still have members inside.</summary>
        internal static float Reach(PlacementPreset preset)
        {
            var reach = preset.GroupRadius * RING;
            foreach (var item in preset.Items) reach = Mathf.Max(reach, preset.GroupRadius * RING + item.Room);
            return reach;
        }

        // Whether the cell of the group grid holds a group, and where its middle is.
        private static bool Group(Area area, int cx, int cz, out Vector2 middle)
        {
            var random = new TreeRng(Hash(area.Seed, cx, cz, 0));
            var spacing = area.Preset.GroupSpacing;
            middle = new Vector2(
                (cx + 0.5f + random.Range(-MIDDLE_JITTER, MIDDLE_JITTER)) * spacing,
                (cz + 0.5f + random.Range(-MIDDLE_JITTER, MIDDLE_JITTER)) * spacing);
            return !random.Chance(area.Preset.Clearings);
        }

        // Whether a place lies within a group's radius, plus the item's room, of the middle of any group near it.
        private static bool InGroup(Area area, Vector2 place, float room)
        {
            var spacing = area.Preset.GroupSpacing;
            var limit = area.Preset.GroupRadius + room;
            int cx = Mathf.FloorToInt(place.x / spacing), cz = Mathf.FloorToInt(place.y / spacing);
            for (var dz = -1; dz <= 1; dz++)
                for (var dx = -1; dx <= 1; dx++)
                    if (Group(area, cx + dx, cz + dz, out var middle) && (middle - place).sqrMagnitude < limit * limit) return true;
            return false;
        }

        private static bool Free(List<(Vector2 Position, float Room)> members, Vector2 place, float room)
        {
            foreach (var (position, other) in members)
                if ((position - place).sqrMagnitude < (room + other) * (room + other)) return false;
            return true;
        }

        // The turn, scale and model of a spot, and the number its keeping is decided by. Always the same four draws, in this order.
        private static Spot Draw(int index, PresetItem item, Vector2 place, TreeRng random, out float keep)
        {
            var yaw = random.Range(0f, 360f);
            var scale = random.Range(item.LeastScale, item.MostScale);
            var variant = (int)(random.Next() & 0x7FFFFFFF);
            keep = random.Value();
            return new Spot(index, place, yaw, scale, variant);
        }

        // Whether a spot is inside the outline and, within the feather, whether it is one of those that are kept there.
        private static bool Keeps(Area area, Vector2 place, float keep)
        {
            if (!area.Bounds.Contains(place) || !area.Inside(place)) return false;
            if (area.Feather <= 0f) return true;
            var depth = area.Depth(place);
            if (depth >= area.Feather) return true;
            var share = depth / area.Feather;
            return keep < share * share * (3f - 2f * share);
        }

        private static Rect Overlap(Rect a, Rect b) => Rect.MinMaxRect(Mathf.Max(a.xMin, b.xMin), Mathf.Max(a.yMin, b.yMin), Mathf.Min(a.xMax, b.xMax), Mathf.Min(a.yMax, b.yMax));

        private static void Check(long cells)
        {
            if (cells > MOST_CELLS) throw new ArgumentException($"A placement would look at {cells:N0} cells; the most is {MOST_CELLS:N0}. Lay out a smaller window.");
        }

        /// <summary>A seed for TreeRng from the area's seed and three numbers. Neighbouring numbers give unrelated seeds.</summary>
        private static int Hash(int seed, int a, int b, int c)
        {
            unchecked
            {
                var h = (uint)seed * 0x9E3779B1u;
                h = Mix(h ^ (uint)a * 0x85EBCA77u);
                h = Mix(h ^ (uint)b * 0xC2B2AE3Du);
                h = Mix(h ^ (uint)c * 0x27D4EB2Fu);
                return (int)(h & 0x7FFFFFFF);
            }
        }

        private static uint Mix(uint h)
        {
            unchecked
            {
                h ^= h >> 16;
                h *= 0x7FEB352Du;
                h ^= h >> 15;
                h *= 0x846CA68Bu;
                h ^= h >> 16;
                return h;
            }
        }
    }
}
