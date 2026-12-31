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
    /// <item>Edges: undergrowth round the groups gathers at the edges of the stands, and round each group in one or two clumps.</item>
    /// <item>Rocks: boulders of every size share one field, so they lie in rocky patches, large ones among small ones, not one here
    /// and one there.</item>
    /// <item>Groups: on a staggered grid, each a little larger or smaller than the mix's radius, so they don't stand in rows.</item>
    /// <item>Deadwood: dead and fallen trees stand deep in the stands; logs and stumps lie near them, and now and then a log lies
    /// against a large boulder.</item>
    /// <item>Shores: with <see cref="Area.Shore"/>, bushes and small boulders fringe the water.</item>
    /// <item>Water: with <see cref="Area.Water"/>, water plants grow in beds where their habit, depth and the flow suit them, and
    /// boulders and logs lie sunk on the bed.</item>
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
        private const float MIDDLE_JITTER = 0.3f; // a group's middle lies within this share of the spacing from its cell's middle (odd rows are
                                                  // also shifted half a cell), so groups don't stand in rows
        private const float LEAST_RADIUS = 0.8f, MOST_RADIUS = 1.2f;   // a group's radius, as shares of the mix's
        private const float CLUMP_SPREAD = 0.6f;  // radians either side of a clump's direction that undergrowth round a group spreads over
        private const float NEAR_DEADWOOD = 0.7f; // the chance a log or stump lies near a dead or fallen tree of its group, when there is one
        private const float LOG_BY_BOULDER = 0.2f;   // the chance a log lies against a large boulder on the open ground
        private const float FRINGE_CELL = 4f;     // metres: one place for a fringe thing in each cell of this size along a shore
        private const float WET_WAVE = 28f;       // metres: the wavelength of the beds water plants grow in
        private const float SLOW = 0.15f, FAST = 0.6f;   // metres a second: the least flow that counts as slow, and as fast
        private const float FRINGE_FROM = 0.2f, FRINGE_TO = 0.7f;   // the shore's Edge (0 at the waterline, 1 where the shore ends) of the fringe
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
            internal Func<Vector2, float> Share;         // the share of the spots kept at a place, 0..1 (blends at sub-zone edges), or null for all
            internal Func<Vector2, float> Shore;         // the shore's Edge at a place (WaterShore: 0 at the waterline, 1 where the shore
                                                         // ends, 2 away from water), or null for no shore fringe
            internal Func<Vector2, WaterAt> Water;       // the water at a place, or null: then nothing of PresetSpot.Water is laid
        }

        /// <summary>The water at a place, as the layout needs it.</summary>
        internal readonly struct WaterAt
        {
            internal readonly float Edge;    // the shore's Edge (WaterShore): 0 at the waterline, 1 where the shore ends, below 0 under water, 2 away from water
            internal readonly float Level;   // world Y of the water surface (0 away from water)
            internal readonly float Depth;   // metres of water over the ground; 0 or less on dry ground
            internal readonly float Flow;    // metres a second
            internal readonly Vector2 Down;  // downstream, as a unit vector; zero in still water

            internal WaterAt(float edge, float level, float depth, float flow, Vector2 down)
            {
                (Edge, Level, Depth, Flow, Down) = (edge, level, depth, flow, down);
            }
        }

        private enum Kind { Tree, Undergrowth, Rock, Deadwood, Water }

        // What one call measures once: the clearing threshold of the stand field and the averages that keep the numbers a hectare.
        private sealed class Fields
        {
            internal float Threshold;          // stand field values below this are clearings
            internal float GroupFill;          // the average of Fill over the groups
            internal float EdgeShare;          // the average of EdgeWeight over the groups
            internal float DeepShare;          // the average of DeepWeight over the groups
            internal int[] Order;              // the items in the order a group takes them: trees, dead trees, fallen trees, logs, undergrowth
            internal int Log = -1;             // the first broken or hollow log item, which may lie against a boulder; -1 for none
            internal List<int>[] Mates;        // by item: the items that differ from it only by species, itself included
            internal float RockKeep, LoneKeep; // the share of places the rocky and lone fields keep
            internal float WetKeep;            // the share of places the beds of water plants keep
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
            // One cell more on each side: a middle may lie up to 0.8 of a cell past its own (jitter and the shift of odd rows).
            int cx0 = Mathf.FloorToInt((look.xMin - reach) / spacing) - 1, cx1 = Mathf.FloorToInt((look.xMax + reach) / spacing) + 1;
            int cz0 = Mathf.FloorToInt((look.yMin - reach) / spacing) - 1, cz1 = Mathf.FloorToInt((look.yMax + reach) / spacing) + 1;
            Check((long)(cx1 - cx0 + 1) * (cz1 - cz0 + 1));
            var deadwood = new List<(Vector2 Position, float Room)>();
            for (var cz = cz0; cz <= cz1; cz++)
                for (var cx = cx0; cx <= cx1; cx++)
                {
                    if (!Group(area, fields, cx, cz, out var middle, out var stand, out var radius)) continue;
                    members.Clear();
                    deadwood.Clear();
                    for (var i = 0; i < items.Count; i++) weights[i] = SpeciesWeight(area, fields, i, middle);
                    var fill = Fill(fields, stand) / fields.GroupFill;
                    var edge = EdgeWeight(fields, stand) / fields.EdgeShare;
                    var deep = DeepWeight(fields, stand) / fields.DeepShare;
                    // Undergrowth round a group gathers in one or two clumps on its edge, not in an even ring.
                    var clumps = new TreeRng(Hash(area.Seed, cx, cz, 900));
                    var clumpA = clumps.Range(0f, Mathf.PI * 2f);
                    var clumpB = clumps.Chance(0.6f) ? clumpA + clumps.Range(1.6f, 4.7f) : clumpA;
                    foreach (var i in fields.Order)
                    {
                        var item = items[i];
                        if (item.Species == null || item.Spot == PresetSpot.Between || item.Spot == PresetSpot.Water || groupsPerHectare <= 0f) continue;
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
                        if (fields.Kinds[i] == Kind.Deadwood) expected *= deep;
                        var log = item.Species is LogSpecies;
                        var count = Mathf.FloorToInt(expected) + (random.Chance(expected - Mathf.Floor(expected)) ? 1 : 0);
                        for (var k = 0; k < count; k++)
                        {
                            var found = false;
                            var place = Vector2.zero;
                            var distance = 0f;
                            // A log or stump lies near a dead or fallen tree of the group, when it has one, most of the time.
                            var anchor = log && deadwood.Count > 0 && random.Chance(NEAR_DEADWOOD) ? deadwood[(int)(random.Next() % (uint)deadwood.Count)] : default;
                            for (var t = 0; t < TRIES && !found; t++)
                            {
                                var angle = random.Range(0f, Mathf.PI * 2f);
                                if (anchor.Room > 0f)
                                {
                                    place = anchor.Position + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * (anchor.Room + item.Room + random.Range(0.3f, 3f));
                                    distance = (place - middle).magnitude;
                                }
                                else if (item.Spot == PresetSpot.AroundGroups && fields.Kinds[i] == Kind.Undergrowth)
                                {
                                    angle = (random.Chance(0.5f) ? clumpA : clumpB) + random.Range(-CLUMP_SPREAD, CLUMP_SPREAD);
                                    distance = radius * random.Range(0.8f, RING);
                                    place = middle + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * distance;
                                }
                                else
                                {
                                    distance = item.Spot == PresetSpot.InGroups ? radius * Mathf.Sqrt(random.Value()) : radius * random.Range(1f, RING);
                                    place = middle + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * distance;
                                }
                                found = Free(members, place, item.Room);
                            }
                            var spot = Draw(i, item, place, random, out var keep);
                            var age = random.Range(-0.2f, 0.2f);   // drawn always, so the numbers that follow never depend on the window
                            if (!found) continue;
                            // Taken whether or not it is kept, so a member never depends on the window, the outline or the ground.
                            members.Add((place, item.Room));
                            if (fields.Kinds[i] == Kind.Deadwood && !log) deadwood.Add((place, item.Room));
                            if (!window.Contains(place) || !Keeps(area, place, keep) || !Suits(area, fields.Kinds[i], i, place)) continue;
                            if (item.Spot == PresetSpot.InGroups) spot = Aged(spot, item, distance / Mathf.Max(radius, 0.01f), age);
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
                        if (random.Value() >= Lone(area, rock, place) || InGroup(area, fields, place, item.Room)
                            || !Keeps(area, place, keep) || !Suits(area, fields.Kinds[i], i, place)) continue;
                        if (window.Contains(place)) into.Add(spot);
                        // Now and then a log lies against a large boulder (the log is kept by its own place, so either may be in the window).
                        if (rock && item.Form == LARGE_ROCK && fields.Log >= 0 && random.Chance(LOG_BY_BOULDER)) Against(area, fields, i, place, random, window, into);
                    }
            }

            if (area.Shore != null) Fringe(area, fields, look, window, into);
            if (area.Water != null) Wet(area, fields, look, window, into);
        }

        private const int LARGE_ROCK = 2;   // PlacementPrefabs' rock forms: Small, Medium, Large

        // A log lying against the boulder at `boulder`: just beyond both rooms, its length (forward) along the boulder's side.
        private static void Against(Area area, Fields fields, int rock, Vector2 boulder, TreeRng random, Rect window, List<Spot> into)
        {
            var log = area.Preset.Items[fields.Log];
            var angle = random.Range(0f, Mathf.PI * 2f);
            var out1 = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
            var place = boulder + out1 * (area.Preset.Items[rock].Room + log.Room + 0.1f);
            var spot = Draw(fields.Log, log, place, random, out var keep);
            spot = new Spot(spot.Item, spot.Position, 180f - angle * Mathf.Rad2Deg + random.Range(-15f, 15f), spot.Scale, spot.Variant);
            if (window.Contains(place) && Keeps(area, place, keep) && Suits(area, Kind.Deadwood, fields.Log, place)) into.Add(spot);
        }

        // Bushes and small boulders along the water: one place in each cell of a grid fixed to the world, kept on the dry part of the
        // shore, more often near the waterline and in patches, as many as the mix's undergrowth and rocks allow.
        private static void Fringe(Area area, Fields fields, Rect look, Rect window, List<Spot> into)
        {
            var items = area.Preset.Items;
            var bushes = new List<int>();
            var stones = new List<int>();
            float bushAmount = 0f, stoneAmount = 0f;
            for (var i = 0; i < items.Count; i++)
            {
                if (items[i].Species is BushSpecies) { bushes.Add(i); bushAmount += items[i].PerHectare; }
                if (items[i].Species is RockSpecies && items[i].Form < LARGE_ROCK && items[i].Spot != PresetSpot.Water) { stones.Add(i); stoneAmount += items[i].PerHectare; }
            }
            if (bushes.Count == 0 && stones.Count == 0) return;
            var bushChance = 0.5f * Mathf.Clamp01(bushAmount / 20f) * area.Density;
            var stoneChance = 0.2f * Mathf.Clamp01(stoneAmount / 3f) * area.Density;
            int x0 = Mathf.FloorToInt(look.xMin / FRINGE_CELL), x1 = Mathf.FloorToInt(look.xMax / FRINGE_CELL);
            int z0 = Mathf.FloorToInt(look.yMin / FRINGE_CELL), z1 = Mathf.FloorToInt(look.yMax / FRINGE_CELL);
            Check((long)(x1 - x0 + 1) * (z1 - z0 + 1));
            for (var z = z0; z <= z1; z++)
                for (var x = x0; x <= x1; x++)
                {
                    var random = new TreeRng(Hash(area.Seed, x, z, 8000));
                    var place = new Vector2((x + random.Range(0.15f, 0.85f)) * FRINGE_CELL, (z + random.Range(0.15f, 0.85f)) * FRINGE_CELL);
                    var pick = random.Value();
                    var which = random.Next();
                    if (!window.Contains(place)) continue;
                    var edge = area.Shore(place);
                    if (edge < FRINGE_FROM || edge > FRINGE_TO) continue;
                    var near = (1f - Smooth(0.35f, FRINGE_TO, edge)) * Smooth(0.3f, 0.6f, Noise(area.Seed, 4, place, 30f));
                    int index;
                    if (pick < bushChance * near && bushes.Count > 0) index = bushes[(int)(which % (uint)bushes.Count)];
                    else if (pick < (bushChance + stoneChance) * near && stones.Count > 0) index = stones[(int)(which % (uint)stones.Count)];
                    else continue;
                    var spot = Draw(index, items[index], place, random, out var keep);
                    if (InGroup(area, fields, place, items[index].Room) || !Keeps(area, place, keep) || !Suits(area, fields.Kinds[index], index, place)) continue;
                    into.Add(spot);
                }
        }

        // Water plants, and boulders and logs sunk in the water: one place on each item's own grid, kept in the item's beds (a slow
        // field of its species) where the water suits it. Weed that trails is turned with its local +X downstream.
        private static void Wet(Area area, Fields fields, Rect look, Rect window, List<Spot> into)
        {
            var items = area.Preset.Items;
            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                var perHectare = item.PerHectare * area.Density / Mathf.Max(fields.WetKeep, 0.05f);
                if (item.Species == null || item.Spot != PresetSpot.Water || perHectare <= 0f) continue;
                var cell = 100f / Mathf.Sqrt(perHectare);
                int x0 = Mathf.FloorToInt(look.xMin / cell), x1 = Mathf.FloorToInt(look.xMax / cell);
                int z0 = Mathf.FloorToInt(look.yMin / cell), z1 = Mathf.FloorToInt(look.yMax / cell);
                Check((long)(x1 - x0 + 1) * (z1 - z0 + 1));
                for (var z = z0; z <= z1; z++)
                    for (var x = x0; x <= x1; x++)
                    {
                        var random = new TreeRng(Hash(area.Seed, x, z, 6000 + i));
                        var place = new Vector2((x + random.Value()) * cell, (z + random.Value()) * cell);
                        var spot = Draw(i, item, place, random, out var keep);
                        var bed = random.Value();
                        if (!window.Contains(place) || bed >= Bed(area, fields, i, place)) continue;
                        var water = area.Water(place);
                        if (!Wets(item, water) || !Keeps(area, place, keep)) continue;
                        if (item.Species is WaterSpecies { Trails: true } && water.Down != Vector2.zero)
                            spot = new Spot(i, place, Mathf.Atan2(-water.Down.y, water.Down.x) * Mathf.Rad2Deg + random.Range(-12f, 12f), spot.Scale, spot.Variant);
                        into.Add(spot);
                    }
            }
        }

        // The chance a place is in a bed of an item's species: beds of reeds, lilies and weed, and patches of sunken stones.
        private static float Bed(Area area, Fields fields, int item, Vector2 place) => Smooth(0.4f, 0.7f, Noise(area.Seed, 300 + fields.SpeciesOf[item], place, WET_WAVE));

        // Whether the water at a place suits an item: a water plant by its habit, depth and the flow it bears; a sunken boulder or log
        // lies on the bed under 0.3 to 4 m of water.
        private static bool Wets(PresetItem item, WaterAt water)
        {
            if (item.Species is not WaterSpecies plant) return water.Edge < 0f && water.Depth >= 0.3f && water.Depth <= 4f;
            var flow = water.Flow < SLOW ? WaterFlow.Still : water.Flow < FAST ? WaterFlow.Slow : WaterFlow.Fast;
            if (flow > plant.MostFlow) return false;
            return plant.Habit switch
            {
                WaterHabit.Bank => water.Edge >= 0.2f && water.Edge <= 0.6f,
                WaterHabit.Margin => water.Edge >= -0.1f && water.Edge <= 0.2f && water.Depth <= 0.1f,
                _ => water.Edge < 0f && water.Depth >= plant.LeastDepth && water.Depth <= plant.MostDepth
            };
        }

        /// <summary>The metres beyond its outline's bounds within which an area's spots can change what is laid round them: groups whose middle lies outside still have members inside.</summary>
        internal static float Reach(PlacementPreset preset)
        {
            var reach = preset.GroupRadius * MOST_RADIUS * RING;
            foreach (var item in preset.Items) reach = Mathf.Max(reach, preset.GroupRadius * MOST_RADIUS * RING + item.Room);
            return reach;
        }

        // Whether the cell of the group grid holds a group (the stand field is above the clearing threshold at its middle), where its
        // middle is, and the stand field there.
        private static bool Group(Area area, Fields fields, int cx, int cz, out Vector2 middle, out float stand, out float radius)
        {
            var random = new TreeRng(Hash(area.Seed, cx, cz, 0));
            var spacing = area.Preset.GroupSpacing;
            var shift = (cz & 1) == 0 ? 0f : 0.5f;
            middle = new Vector2(
                (cx + 0.5f + shift + random.Range(-MIDDLE_JITTER, MIDDLE_JITTER)) * spacing,
                (cz + 0.5f + random.Range(-MIDDLE_JITTER, MIDDLE_JITTER)) * spacing);
            radius = area.Preset.GroupRadius * random.Range(LEAST_RADIUS, MOST_RADIUS);
            stand = Stand(area, middle);
            return stand >= fields.Threshold;
        }

        // Whether a place lies within a group's radius, plus the item's room, of the middle of any group near it.
        private static bool InGroup(Area area, Fields fields, Vector2 place, float room)
        {
            var spacing = area.Preset.GroupSpacing;
            int cx = Mathf.FloorToInt(place.x / spacing), cz = Mathf.FloorToInt(place.y / spacing);
            // A middle lies from 0.2 to 1.3 cells past its cell's corner, and a radius reaches up to MOST_RADIUS of the mix's.
            var cells = Mathf.CeilToInt((area.Preset.GroupRadius * MOST_RADIUS + room) / spacing) + 1;
            for (var dz = -cells; dz <= cells; dz++)
                for (var dx = -cells; dx <= cells; dx++)
                {
                    if (!Group(area, fields, cx + dx, cz + dz, out var middle, out _, out var radius)) continue;
                    var limit = radius + room;
                    if ((middle - place).sqrMagnitude < limit * limit) return true;
                }
            return false;
        }

        #region Fields

        // The stand field at a place: 0..1, slow.
        private static float Stand(Area area, Vector2 place) => Noise(area.Seed, 1, place, area.Preset.GroupSpacing * STAND_WAVES);

        // How full a group is for the stand field at its middle: under a third at the edge of a stand, whole inside it.
        private static float Fill(Fields fields, float stand) => 0.3f + 0.7f * Smooth(fields.Threshold, fields.Threshold + EDGE_BAND, stand);

        // How much undergrowth a group has for where it lies in its stand: all of it at the edge, a quarter deep inside.
        private static float EdgeWeight(Fields fields, float stand) => 1f - 0.75f * Smooth(fields.Threshold, fields.Threshold + EDGE_BAND, stand);

        // How much deadwood a group has for where it lies in its stand: under half at the edge, half again as much deep inside.
        private static float DeepWeight(Fields fields, float stand) => 0.4f + 1.1f * Smooth(fields.Threshold, fields.Threshold + EDGE_BAND, stand);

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
            var order = new List<int>();
            for (var i = 0; i < items.Count; i++) order.Add(i);
            order.Sort((a, b) => Rank(items[a]) != Rank(items[b]) ? Rank(items[a]).CompareTo(Rank(items[b])) : a.CompareTo(b));
            fields.Order = order.ToArray();
            for (var i = 0; i < items.Count && fields.Log < 0; i++)
                if (items[i].Species is LogSpecies && (items[i].Form == (int)LogForm.Broken || items[i].Form == (int)LogForm.Hollow)) fields.Log = i;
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
            float fill = 0f, edge = 0f, deep = 0f, rock = 0f, lone = 0f, wet = 0f;
            var kept = 0;
            for (var k = 0; k < SAMPLES; k++)
            {
                rock += Lone(area, true, places[k]);
                lone += Lone(area, false, places[k]);
                wet += Smooth(0.4f, 0.7f, Noise(area.Seed, 300, places[k], WET_WAVE));
                if (stands[k] < fields.Threshold) continue;
                fill += Fill(fields, stands[k]);
                edge += EdgeWeight(fields, stands[k]);
                deep += DeepWeight(fields, stands[k]);
                kept++;
            }
            fields.GroupFill = kept > 0 ? fill / kept : 1f;
            fields.EdgeShare = kept > 0 ? edge / kept : 1f;
            fields.DeepShare = kept > 0 ? deep / kept : 1f;
            fields.RockKeep = rock / SAMPLES;
            fields.LoneKeep = lone / SAMPLES;
            fields.WetKeep = wet / SAMPLES;
            return fields;
        }

        // The order a group takes its items in: those that lead (trees, then deadwood) before those that follow them.
        private static int Rank(PresetItem item) => item.Species switch
        {
            TreeSpecies when item.Form == (int)TreeForm.Grown => 0,
            TreeSpecies when item.Form == (int)TreeForm.Dead => 1,
            TreeSpecies when item.Form == (int)TreeForm.Fallen => 2,
            LogSpecies => 3,
            TreeSpecies or BushSpecies => 4,
            _ => 5
        };

        private static Kind KindOf(PresetItem item) => item.Species switch
        {
            WaterSpecies => Kind.Water,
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
            var kept = area.Share != null ? area.Share(place) : 1f;
            if (area.Feather > 0f)
            {
                var depth = area.Depth(place);
                if (depth < area.Feather) kept *= Smooth(0f, 1f, depth / area.Feather);
            }
            return kept >= 1f || keep < kept;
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
