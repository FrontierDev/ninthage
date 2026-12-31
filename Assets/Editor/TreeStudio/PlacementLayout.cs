using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>
    /// Lays out what a placement preset puts in an area, the way open-world games do it: from smooth fields over the world rather
    /// than one dice roll per place.
    /// <list type="bullet">
    /// <item>Stands: a low, slow noise field decides where the wood is. Groups stand on a grid fixed to the world where the field is
    /// high, so the clearings are whole glades and the woods have shapes, and groups are fuller deep in a stand than at its edge.</item>
    /// <item>Species: each species has its own slow field, so a stretch is mostly pine and the next mostly broadleaf; its saplings
    /// and dead trees follow it.</item>
    /// <item>Age: trees in the middle of a group are the largest, those at its edge the smallest.</item>
    /// <item>Edges: undergrowth round the groups gathers at the edges of the stands, facing the open ground.</item>
    /// <item>Rocks: boulders of every size share one field, so they lie in rocky patches, large ones among small ones, not one here
    /// and one there.</item>
    /// <item>Ground: with <see cref="Area.Height"/>, trees and undergrowth thin out on steep ground and crests, and rocks thin out on
    /// flat ground, so they gather on slopes and ridges.</item>
    /// </list>
    /// Everything comes from the seed and the place, never from what else was laid out first: the same area and seed always give
    /// the same spots, a spot does not depend on the window asked for, and moving one corner of an outline changes only the spots
    /// near the edges that moved. The numbers a hectare hold on average over a large area.
    /// </summary>
    internal static class PlacementLayout
    {
        private const float RING = 1.6f;          // AroundGroups members stand between 1 and this many group radii from the middle
        private const float MIDDLE_JITTER = 0.2f; // a group's middle lies within this share of the spacing from its cell's middle
        private const int TRIES = 6;              // places tried for a member before it is left out
        private const int MOST_CELLS = 250000;    // cells of one item looked at in one call: past this the window is too large
        private const float STAND_WAVES = 6f;     // the stand field's wavelength, in group spacings
        private const float SPECIES_WAVES = 3.5f; // each species' field's wavelength, in group spacings
        private const float SPECIES_STEEP = 9f;   // how strongly the species with the highest field rules a place
        private const float ROCK_WAVE = 90f;      // metres: the wavelength of the rocky patches
        private const float LONE_WAVE = 45f;      // metres: the same for other things on the open ground
        private const float EDGE_BAND = 0.15f;    // how far above the clearing threshold the stand field must rise to be the inside of a stand
        private const int SAMPLES = 2048;         // places the fields are measured at, to keep the numbers a hectare on average
        private const float HEIGHT_STEP = 4f;     // metres either side for the slope and the hollowness of the ground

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
            internal Func<float, float, float> Height;   // world Y of the ground at a world X and Z, or null for flat ground
        }

        private enum Kind { Tree, Undergrowth, Rock, Deadwood }

        // What one call measures once: the clearing threshold of the stand field and the averages that keep the numbers a hectare.
        private sealed class Fields
        {
            internal float Threshold;          // stand field values below this are clearings
            internal float GroupFill;          // the average of Fill over the groups
            internal float EdgeShare;          // the average of EdgeWeight over the groups
            internal List<int>[] Mates;        // by item: the items that differ from it only by species, itself included
            internal float RockKeep, LoneKeep; // the share of places the rocky and lone fields keep
            internal int[] SpeciesOf;          // by item: the first item of the same species
            internal Kind[] Kinds;             // by item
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
            var fields = Measure(area);

            // Groups: one place for a group in every cell of the world's grid where the stand field is high enough.
            var spacing = preset.GroupSpacing;
            var groupsPerHectare = (1f - preset.Clearings) * 10000f / (spacing * spacing);
            var members = new List<(Vector2 Position, float Room)>();
            var weights = new float[items.Count];
            int cx0 = Mathf.FloorToInt((look.xMin - reach) / spacing), cx1 = Mathf.FloorToInt((look.xMax + reach) / spacing);
            int cz0 = Mathf.FloorToInt((look.yMin - reach) / spacing), cz1 = Mathf.FloorToInt((look.yMax + reach) / spacing);
            Check((long)(cx1 - cx0 + 1) * (cz1 - cz0 + 1));
            for (var cz = cz0; cz <= cz1; cz++)
                for (var cx = cx0; cx <= cx1; cx++)
                {
                    if (!Group(area, fields, cx, cz, out var middle, out var stand)) continue;
                    members.Clear();
                    for (var i = 0; i < items.Count; i++) weights[i] = SpeciesWeight(area, fields, i, middle);
                    var fill = Fill(fields, stand) / fields.GroupFill;
                    var edge = EdgeWeight(fields, stand) / fields.EdgeShare;
                    for (var i = 0; i < items.Count; i++)
                    {
                        var item = items[i];
                        if (item.Species == null || item.Spot == PresetSpot.Between || groupsPerHectare <= 0f) continue;
                        var random = new TreeRng(Hash(area.Seed, cx, cz, 1000 + i));
                        // Fuller deep in a stand; of the items that differ only by species, the one whose species rules here takes most of
                        // their share, so the group holds as many as before; undergrowth gathers at the stand's edge.
                        float together = 0f, weight = 0f;
                        foreach (var j in fields.Mates[i])
                        {
                            together += items[j].PerHectare;
                            weight += weights[j];
                        }
                        var expected = together * weights[i] / weight * area.Density / groupsPerHectare * fill;
                        if (item.Spot == PresetSpot.AroundGroups && fields.Kinds[i] == Kind.Undergrowth) expected *= edge;
                        var count = Mathf.FloorToInt(expected) + (random.Chance(expected - Mathf.Floor(expected)) ? 1 : 0);
                        for (var k = 0; k < count; k++)
                        {
                            var found = false;
                            var place = Vector2.zero;
                            var distance = 0f;
                            for (var t = 0; t < TRIES && !found; t++)
                            {
                                var angle = random.Range(0f, Mathf.PI * 2f);
                                distance = item.Spot == PresetSpot.InGroups
                                    ? preset.GroupRadius * Mathf.Sqrt(random.Value())
                                    : preset.GroupRadius * random.Range(1f, RING);
                                place = middle + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * distance;
                                found = Free(members, place, item.Room);
                            }
                            var spot = Draw(i, item, place, random, out var keep);
                            var age = random.Range(-0.2f, 0.2f);   // drawn always, so the numbers that follow never depend on the window
                            if (!found) continue;
                            // Taken whether or not it is kept, so a member never depends on the window, the outline or the ground.
                            members.Add((place, item.Room));
                            if (!window.Contains(place) || !Keeps(area, place, keep) || !Suits(area, fields.Kinds[i], i, place)) continue;
                            if (item.Spot == PresetSpot.InGroups) spot = Aged(spot, item, distance / Mathf.Max(preset.GroupRadius, 0.01f), age);
                            into.Add(spot);
                        }
                    }
                }

            // Single ones on the open ground: one place on each item's own grid, kept where its field is high and no group stands.
            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                var rock = fields.Kinds[i] == Kind.Rock;
                var share = rock ? fields.RockKeep : fields.LoneKeep;
                var perHectare = item.PerHectare * area.Density / Mathf.Max(share, 0.05f);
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
                        if (!window.Contains(place) || random.Value() >= Lone(area, rock, place) || InGroup(area, fields, place, item.Room)
                            || !Keeps(area, place, keep) || !Suits(area, fields.Kinds[i], i, place)) continue;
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

        // Whether the cell of the group grid holds a group (the stand field is above the clearing threshold at its middle), where its
        // middle is, and the stand field there.
        private static bool Group(Area area, Fields fields, int cx, int cz, out Vector2 middle, out float stand)
        {
            var random = new TreeRng(Hash(area.Seed, cx, cz, 0));
            var spacing = area.Preset.GroupSpacing;
            middle = new Vector2(
                (cx + 0.5f + random.Range(-MIDDLE_JITTER, MIDDLE_JITTER)) * spacing,
                (cz + 0.5f + random.Range(-MIDDLE_JITTER, MIDDLE_JITTER)) * spacing);
            stand = Stand(area, middle);
            return stand >= fields.Threshold;
        }

        // Whether a place lies within a group's radius, plus the item's room, of the middle of any group near it.
        private static bool InGroup(Area area, Fields fields, Vector2 place, float room)
        {
            var spacing = area.Preset.GroupSpacing;
            var limit = area.Preset.GroupRadius + room;
            int cx = Mathf.FloorToInt(place.x / spacing), cz = Mathf.FloorToInt(place.y / spacing);
            for (var dz = -1; dz <= 1; dz++)
                for (var dx = -1; dx <= 1; dx++)
                    if (Group(area, fields, cx + dx, cz + dz, out var middle, out _) && (middle - place).sqrMagnitude < limit * limit) return true;
            return false;
        }

        #region Fields

        // The stand field at a place: 0..1, slow.
        private static float Stand(Area area, Vector2 place) => Noise(area.Seed, 1, place, area.Preset.GroupSpacing * STAND_WAVES);

        // How full a group is for the stand field at its middle: under a third at the edge of a stand, whole inside it.
        private static float Fill(Fields fields, float stand) => 0.3f + 0.7f * Smooth(fields.Threshold, fields.Threshold + EDGE_BAND, stand);

        // How much undergrowth a group has for where it lies in its stand: all of it at the edge, a quarter deep inside.
        private static float EdgeWeight(Fields fields, float stand) => 1f - 0.75f * Smooth(fields.Threshold, fields.Threshold + EDGE_BAND, stand);

        // The weight of an item's species at a place: steep in its field, so where one species' field is high it rules and the others
        // are rare (about 30 times fewer from the lowest to the highest values).
        private static float SpeciesWeight(Area area, Fields fields, int item, Vector2 place)
        {
            var value = Noise(area.Seed, 100 + fields.SpeciesOf[item], place, area.Preset.GroupSpacing * SPECIES_WAVES);
            return (float)Math.Exp(SPECIES_STEEP * (value - 0.5f));
        }

        // The chance that a single one on the open ground is kept at a place: rocks in rocky patches, others in looser drifts.
        private static float Lone(Area area, bool rock, Vector2 place) => rock
            ? Smooth(0.55f, 0.85f, Noise(area.Seed, 2, place, ROCK_WAVE))
            : Smooth(0.3f, 0.8f, Noise(area.Seed, 3, place, LONE_WAVE));

        // Measures the fields once at places fixed to the world, never to the window, so every call agrees.
        private static Fields Measure(Area area)
        {
            var items = area.Preset.Items;
            var fields = new Fields { Mates = new List<int>[items.Count], SpeciesOf = new int[items.Count], Kinds = new Kind[items.Count] };
            for (var i = 0; i < items.Count; i++)
            {
                fields.Kinds[i] = KindOf(items[i]);
                fields.SpeciesOf[i] = i;
                for (var j = 0; j < i; j++)
                    if (items[j].Species != null && items[j].Species == items[i].Species)
                    {
                        fields.SpeciesOf[i] = j;
                        break;
                    }
            }
            for (var i = 0; i < items.Count; i++)
            {
                fields.Mates[i] = new List<int>();
                for (var j = 0; j < items.Count; j++)
                    if (items[j].Species != null && items[i].Species != null && items[j].Species.GetType() == items[i].Species.GetType()
                        && items[j].Form == items[i].Form && items[j].Spot == items[i].Spot)
                        fields.Mates[i].Add(j);
            }
            var spacing = area.Preset.GroupSpacing;
            var stands = new float[SAMPLES];
            var places = new Vector2[SAMPLES];
            for (var k = 0; k < SAMPLES; k++)
            {
                // A spread of places over many wavelengths of every field (golden-angle spiral), the same for every call.
                var radius = Mathf.Sqrt(k + 0.5f) * spacing * 1.7f;
                var angle = k * 2.39996323f;
                places[k] = new Vector2(Mathf.Cos(angle) * radius, Mathf.Sin(angle) * radius);
                stands[k] = Stand(area, places[k]);
            }
            var sorted = (float[])stands.Clone();
            Array.Sort(sorted);
            fields.Threshold = sorted[Mathf.Clamp(Mathf.FloorToInt(area.Preset.Clearings * SAMPLES), 0, SAMPLES - 1)];
            float fill = 0f, edge = 0f, rock = 0f, lone = 0f;
            var kept = 0;
            for (var k = 0; k < SAMPLES; k++)
            {
                rock += Lone(area, true, places[k]);
                lone += Lone(area, false, places[k]);
                if (stands[k] < fields.Threshold) continue;
                fill += Fill(fields, stands[k]);
                edge += EdgeWeight(fields, stands[k]);
                kept++;
            }
            fields.GroupFill = kept > 0 ? fill / kept : 1f;
            fields.EdgeShare = kept > 0 ? edge / kept : 1f;
            fields.RockKeep = rock / SAMPLES;
            fields.LoneKeep = lone / SAMPLES;
            return fields;
        }

        private static Kind KindOf(PresetItem item) => item.Species switch
        {
            RockSpecies => Kind.Rock,
            BushSpecies => Kind.Undergrowth,
            LogSpecies => Kind.Deadwood,
            TreeSpecies when item.Form == (int)TreeForm.Sapling => Kind.Undergrowth,
            TreeSpecies when item.Form == (int)TreeForm.Dead || item.Form == (int)TreeForm.Fallen => Kind.Deadwood,
            _ => Kind.Tree
        };

        // Whether the ground suits a spot: trees and undergrowth thin out on steep ground and on crests; rocks thin out on flat ground
        // and in hollows, so they are left mostly on slopes and crests. Flat open ground keeps every tree and bush. Always true without heights. Decided by a number of its own, so
        // it never changes which spots are drawn.
        private static bool Suits(Area area, Kind kind, int item, Vector2 place)
        {
            if (area.Height == null) return true;
            float x = place.x, z = place.y, s = HEIGHT_STEP;
            float h = area.Height(x, z), east = area.Height(x + s, z), west = area.Height(x - s, z), north = area.Height(x, z + s), south = area.Height(x, z - s);
            float gx = (east - west) / (2f * s), gz = (north - south) / (2f * s);
            var slope = Mathf.Sqrt(gx * gx + gz * gz);              // rise over run
            var hollow = (east + west + north + south) * 0.25f - h;    // metres: above 0 in a hollow, below 0 on a crest
            var suit = kind == Kind.Rock
                ? (0.6f + 0.4f * Smooth(0.1f, 0.6f, slope)) * Mathf.Clamp(1f - hollow * 0.5f, 0.3f, 1f)
                : (1f - Smooth(0.5f, 0.9f, slope)) * Mathf.Clamp(1f + hollow * (kind == Kind.Undergrowth ? 0.6f : 0.4f), 0.35f, 1f);
            var chance = new TreeRng(Hash(area.Seed, Mathf.FloorToInt(x * 10f), Mathf.FloorToInt(z * 10f), 9000 + item)).Value();
            return chance < suit;
        }

        // A tree's size by where it stands in its group: the largest in the middle, the smallest at the edge.
        private static Spot Aged(Spot spot, PresetItem item, float out01, float wobble)
        {
            var age = Mathf.Clamp01(1f - out01 * out01 + wobble);
            return new Spot(spot.Item, spot.Position, spot.Yaw, item.LeastScale + (item.MostScale - item.LeastScale) * age, spot.Variant);
        }

        // Smooth value noise in 0..1 with two octaves, from the seed, a number for the field and the place; `wave` is in metres.
        private static float Noise(int seed, int field, Vector2 place, float wave)
        {
            var big = Lattice(seed, field, place.x / wave, place.y / wave);
            var small = Lattice(seed, field + 50000, place.x / (wave * 0.4f) + 17.3f, place.y / (wave * 0.4f) - 5.1f);
            return Mathf.Clamp01(0.7f * big + 0.3f * small);
        }

        private static float Lattice(int seed, int field, float x, float z)
        {
            int ix = Mathf.FloorToInt(x), iz = Mathf.FloorToInt(z);
            float fx = x - ix, fz = z - iz;
            fx = fx * fx * fx * (fx * (fx * 6f - 15f) + 10f);
            fz = fz * fz * fz * (fz * (fz * 6f - 15f) + 10f);
            float a = Corner(seed, field, ix, iz), b = Corner(seed, field, ix + 1, iz), c = Corner(seed, field, ix, iz + 1), d = Corner(seed, field, ix + 1, iz + 1);
            return a + (b - a) * fx + (c - a) * fz + (a - b - c + d) * fx * fz;
        }

        private static float Corner(int seed, int field, int x, int z) => (Hash(seed, x, z, field) & 0xFFFFFF) / 16777216f;

        private static float Smooth(float from, float to, float value)
        {
            var t = Mathf.Clamp01((value - from) / (to - from));
            return t * t * (3f - 2f * t);
        }

        #endregion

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
