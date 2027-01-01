using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// The ground a river makes: a channel, deeper on the outside of its bends and in the pool under a waterfall, bare gravel
    /// that only floods cover, a low bank, a flood plain, and valley sides no steeper than ground can stand. It only ever takes ground away. WaterShore then works
    /// on the banks as it does for any water. Every value depends only on the river's course and the sample's own height, so
    /// neighbouring tiles agree at their shared edges.
    /// </summary>
    internal static class RiverBed
    {
        internal const float REACH = 72f;               // metres either side of the middle a river may change
        internal const float MAX_PLAIN = 30f;
        internal const float EDGE = 1.5f;               // metres the water surface runs on into the banks, so no gap shows between them
        private const float FADE = 10f;                 // metres over which the last of REACH hands back to the ground as it was
        private const float SIDE_DEGREES = 33f;         // valley sides of a calm river, and of a cascade
        private const float SIDE_DEGREES_STEEP = 44f;
        private const float BARE_WIDTH = 25f;           // metres of width from which a river's banks are shaped and bared as far as a lake's
        private const float PLAIN_GRADE = 0.015f;       // how much a flood plain climbs away from its river
        private const float PLAIN_RIPPLE = 0.35f;       // metres of unevenness on it
        private const float SIDE_LENGTH = 24f;          // metres of river either way whose fall the valley sides follow
        private const float BANK_HOLD = EDGE + 0.9f;    // metres beside the water where the bank keeps to its own step of the river, so it always holds the water in
        private const float SIDE_BLEND = 5f;            // metres past that by which the ground follows the general fall
        internal const float JOIN = 5f;                 // metres from another river's water over which one that runs into it takes on its surface
        private const float SHORE_SLOPE = 0.4f;         // metres of height per metre on both sides of the waterline, in calm water and in white water.
        private const float SHORE_SLOPE_WHITE = 0.8f;   // One even slope across it is what lets 1 m ground samples draw a smooth waterline
        private const float SHORE_SLOPE_SUNK = 0.62f;   // and beside a river that has cut into the land: as steep as grass still covers
        private const float SUNK_BANK = 1.3f;           // metres that bank goes up before the valley side takes over
        private const float SUNK_BANK_LEAST = 0.2f;     // the land leans in towards the river, but leaves it this much where it had it
        private const float CUT_BANK = 0.32f;           // metres an upright bank goes up at most. Higher land slopes down to its edge,
        private const float CUT_SIDE_DEGREES = 21f;     // this steeply
        internal const float CUT_ROOM = 0.5f;           // metres past the water's edge that the bed runs on, behind the upright banks TerrainTileStreamBanks builds
        private const float CUT_SHALLOW = 0.5f;         // share of its depth that the water between them has: their bed is wide, flat and full of stones
        private const float CUT_SLOPE = 20f;            // how steep the ground behind them is: a step, as far as 1 m samples can show one
        private const float CUT_CLEAR = 1f;             // more metres beside them kept free of cliff meshes
        private const float EVEN_REACH = 5f;            // metres of white water either way before its bed runs on under that bank
        private const float SUNK_HIGH = 0.12f;          // share of its shore's height that is bare,
        private const float SUNK_RANGE = 0.1f;          // and of how far
        private const float DELL = 0.32f;               // metres by which the land leans in towards such a river,
        private const float DELL_REACH = 10f;           // over this many metres
        private const float SPREAD = 0.9f;              // metres the bed runs on under the banks of white water, whose edge the shader draws; less than EDGE
        private const float CLIFF_CLEAR = 2f;           // metres past another river's banks that a waterfall's cliff leaves standing (Held)
        private const float LIP = 1.6f;                 // metres inside the waterline over which the bed comes up to it
        private const float HARD_SIDES = 6f;            // degrees by which the hardest rock stands steeper than average, and the weakest lies flatter
        private const float HARD_BANK = 0.3f;           // the same for the height of the banks, as a share,
        private const float HARD_RANGE = 0.45f;         // for how far the shore is worn back,
        private const float HARD_HEIGHT = 0.4f;         // and for how high
        private const int THREADS = 3;                  // channels a braided river winds in
        private const float THREAD_WIDTH = 0.21f;       // half of one, as a share of half the river
        private const float THREAD_SWING = 0.7f;        // how far each strays from the middle, as a share of half the river
        private const float ISLAND_RISE = 0.3f;         // metres, besides Rise, by which gravel islands stand out of the water
        private const float ROUND = 1.2f;               // metres of height over which a valley side curves into the hill
        private const float GORGE_DEGREES_SOFT = 60f;   // walls of a fresh gorge, in the weakest rock and in the hardest. Older ones lean back towards
        private const float GORGE_DEGREES_HARD = 76f;   // the slope of an ordinary valley side
        private const float GORGE_SCREE = 7f;           // metres of fallen rock at the foot of old walls; fresh ones have next to none
        private const float GORGE_SCREE_DEGREES = 34f;
        private const float GORGE_SHORE = 0.25f;        // share of its shore a river keeps between gorge walls
        private const float GORGE_HEAD = 0.45f;         // metres the wall beside a waterfall stands forward of its lip per metre away from it, so the head of a
        private const float GORGE_HEAD_WIDTH = 14f;     // gorge is a horseshoe; over this many metres
        private const float GORGE_MOUTH = 0.5f;         // how much of a gorge there still is where its walls end,
        private const float GORGE_MOUTH_HEIGHT = 9f;    // and metres of cliff to both sides there
        private const float GORGE_HEAD_RAGGED = 5f;     // metres it is uneven by
        private const float CLIFF_FROM = 1.2f, CLIFF_FULL = 3f;   // metres a fall drops between which the hillside beside it becomes a cliff
        private const float CLIFF_WIDTHS = 2.5f;        // how far a cliff runs out to either side of its waterfall, over its height, in rock that makes no
        private const float CLIFF_WIDTHS_LEDGE = 3f;    // ledges, and how much further in rock that makes the broadest
        private const float CLIFF_LEAST = 9f, CLIFF_MOST = 50f;   // metres
        private const float CLIFF_TALLEST = 20f;        // metres of hillside taken away in front of one, at most
        private const float CLIFF_ENOUGH = 0.8f;        // how steep a hillside is that begins to do without
        private const float CLIFF_FOOT = 0.3f;          // how much the ground at its foot climbs away from the river, below a waterfall
        private const float CLIFF_FOOT_MOUTH = 0.1f;    // and at the mouth of a gorge
        private const float CLIFF_LONGEST = 80f;        // metres down the river, at most, over which that ground meets the hillside again
        private const float CLIFF_BOW = 0.2f;           // metres it stands forward per metre away from the water, for the first few
        private const float CLIFF_RAGGED = 4f;          // metres it is uneven by
        private const float HELD_FADE = 6f;             // metres past another river's banks by which it is cut in full
        private const float LEDGE = 3.5f;               // metres from one ledge to the next on a cliff of level beds, on average
        private const float BED_VARY = 0.8f;            // how much beds differ in thickness: steps gained or lost over BED_SPAN steps of
        private const float BED_SPAN = 2.5f;            // height. Beds are 0.6 to 2.5 of LEDGE thick, and the warp always climbs
        private const float TREAD_LEAST = 0.35f, TREAD_MOST = 0.75f;   // share of a bed that is its top, different for every bed
        private const float FLIGHT_GAP = 16f;           // metres from one waterfall's foot to the next one's lip within which they are one flight
        private const float GILL = 0.85f;               // how much of a gorge a flight of waterfalls stands in: nearly sheer walls, a little scree
        private const float GILL_LEAD = 3f;             // metres above its first lip over which that ravine begins,
        private const float GILL_RUN = 8f;              // and below its last foot over which it opens out (within the 9 m that keep upland turf away)
        private const float MESH_CLEAR = 0.75f;         // metres beside a river's water kept free of cliff meshes. They tuck into the ground at
                                                        // the edge of their region and come out of it about 2 m further in, so the water never meets one
        private const float FALL_BACK = 1.2f;           // metres the rock stands behind the falling water

        // Where a river comes over a waterfall, or out of its gorge, and the hillside on both sides ends in a cliff.
        private struct Cliff
        {
            internal float At;       // metres along the river
            internal float Drop;     // metres the river falls there, 0 at the mouth of a gorge
            internal float Height;   // of its face beside the water, in metres
            internal float Width;    // metres it runs out to either side
            internal float Length;   // metres below it over which its foot meets the hillside again
            internal float Beds;     // 0 one sheer face .. 1 set back in steps
        }

        /// <summary>For every sample of a field near a river: where along its course it lies and how far to the side.</summary>
        internal sealed class Lanes
        {
            internal int[] Point;       // the course point before it, or -1 when the river is further than the reach asked for
            internal float[] Along;     // 0..1 from that point to the next
            internal float[] Aside;     // metres from the middle, above 0 to the left
        }

        /// <summary>Places every sample of a side x side field, sample (j, k) at world (originX + j, originZ + k), along the river. Null when none is near.</summary>
        internal static Lanes Place(List<RiverPoint> course, float reach, int side, int originX, int originZ)
        {
            Lanes lanes = null;
            float[] nearest = null;
            for (var i = 0; i + 1 < course.Count; i++)
            {
                Vector2 a = course[i].Position, b = course[i + 1].Position, along = b - a;
                int x0 = Math.Max(0, Mathf.CeilToInt(Mathf.Min(a.x, b.x) - reach - originX)), x1 = Math.Min(side - 1, Mathf.FloorToInt(Mathf.Max(a.x, b.x) + reach - originX));
                int z0 = Math.Max(0, Mathf.CeilToInt(Mathf.Min(a.y, b.y) - reach - originZ)), z1 = Math.Min(side - 1, Mathf.FloorToInt(Mathf.Max(a.y, b.y) + reach - originZ));
                if (x0 > x1 || z0 > z1) continue;
                if (lanes == null)
                {
                    lanes = new Lanes { Point = new int[side * side], Along = new float[side * side], Aside = new float[side * side] };
                    nearest = new float[side * side];
                    Array.Fill(lanes.Point, -1);
                    Array.Fill(nearest, reach * reach);
                }
                var length = Mathf.Max(along.sqrMagnitude, 1e-6f);
                for (var z = z0; z <= z1; z++)
                    for (var x = x0; x <= x1; x++)
                    {
                        float px = originX + x - a.x, pz = originZ + z - a.y;
                        var t = Mathf.Clamp01((px * along.x + pz * along.y) / length);
                        float dx = px - along.x * t, dz = pz - along.y * t, squared = dx * dx + dz * dz;
                        var s = z * side + x;
                        if (squared >= nearest[s]) continue;
                        nearest[s] = squared;
                        lanes.Point[s] = i;
                        lanes.Along[s] = t;
                        lanes.Aside[s] = Mathf.Sqrt(squared) * (along.x * pz - along.y * px >= 0f ? 1f : -1f);
                    }
            }
            return lanes;
        }

        /// <summary>The river another one runs into, or null.</summary>
        internal static WaterBody Joined(WaterBody river, IReadOnlyList<WaterBody> bodies)
        {
            if (river.IntoID == 0) return null;
            foreach (var body in bodies)
                if (body != river && body.ID == river.IntoID && body.Kind == WaterKind.River && body.Course.Count > 1) return body;
            return null;
        }

        // How far a river's surface at a sample moves to meet the one it runs into, whose lanes are given.
        private static float Lift(WaterBody into, Lanes lanes, int s, float surface)
        {
            if (lanes == null || lanes.Point[s] < 0) return 0f;
            RiverPoint a = into.Course[lanes.Point[s]], b = into.Course[lanes.Point[s] + 1];
            float t = lanes.Along[s], half = Mathf.Lerp(a.HalfWidth, b.HalfWidth, t);
            return (Mathf.Lerp(a.Level, b.Level, t) - surface) * RiverCourse.SmoothStep(half + JOIN, half, Mathf.Abs(lanes.Aside[s]));
        }

        /// <summary>
        /// Cuts every river of <paramref name="bodies"/> into a field of world-metre heights, laid out as in <see cref="Place"/>.
        /// Returns the same array when no river is near, else a new one.
        /// </summary>
        internal static float[] Carve(float[] ground, int side, int originX, int originZ, IReadOnlyList<WaterBody> bodies)
        {
            var carved = ground;
            foreach (var body in bodies)
            {
                if (body.Kind != WaterKind.River) continue;
                var lanes = Place(body.Course, REACH, side, originX, originZ);
                if (lanes == null) continue;
                if (carved == ground) carved = (float[])ground.Clone();
                var into = Joined(body, bodies);
                var main = into != null ? Place(into.Course, RiverCourse.MAX_WIDTH + JOIN, side, originX, originZ) : null;
                var rock = Rock(body.Course);
                var metres = Metres(body.Course);
                var even = Even(body.Course, metres);
                var walls = Gorges(body.Course, metres);
                var cliffs = Cliffs(body.Course, metres, walls);
                var sides = Sides(body.Course, metres, cliffs);
                var held = cliffs.Count > 0 ? Held(body, bodies, side, originX, originZ) : null;
                var heads = Heads(walls, metres);
                for (var z = 0; z < side; z++)
                    for (var x = 0; x < side; x++)
                    {
                        var s = z * side + x;
                        var i = lanes.Point[s];
                        if (i < 0) continue;
                        var t = lanes.Along[s];
                        var lift = Lift(into, main, s, Mathf.Lerp(body.Course[i].Level, body.Course[i + 1].Level, t));
                        if (heads[i] > 0f || heads[i + 1] > 0f) Bow(body.Course, metres, Mathf.Lerp(heads[i], heads[i + 1], t), Mathf.Abs(lanes.Aside[s]), originX + x, originZ + z, ref i, ref t);
                        var height = Height(body.Course[i], body.Course[i + 1], rock[i], rock[i + 1], Mathf.Lerp(even[i], even[i + 1], t), sides[i], sides[i + 1], t, lanes.Aside[s], Mathf.Lerp(metres[i], metres[i + 1], t), cliffs, held != null ? 1f - held[s] : 1f, lift, originX + x, originZ + z, ground[s], Mathf.Lerp(walls[i], walls[i + 1], t), out var share);
                        // Two rivers may share ground where they meet: the lower one wins.
                        carved[s] = Mathf.Min(carved[s], Mathf.Lerp(ground[s], height, share));
                    }
            }
            return carved;
        }

        /// <summary>Writes the river's surface into the samples under it, as <see cref="WaterBody.Fill"/> asks.</summary>
        internal static void Fill(WaterBody body, float[] level, int[] owner, float[] rush, float[] reach, float[] high, int index, int side, int originX, int originZ, IReadOnlyList<WaterBody> bodies)
        {
            var lanes = Place(body.Course, RiverCourse.MAX_WIDTH + EDGE, side, originX, originZ);
            if (lanes == null) return;
            var into = Joined(body, bodies);
            var main = into != null ? Place(into.Course, RiverCourse.MAX_WIDTH + JOIN, side, originX, originZ) : null;
            for (var s = 0; s < lanes.Point.Length; s++)
            {
                var i = lanes.Point[s];
                if (i < 0) continue;
                RiverPoint a = body.Course[i], b = body.Course[i + 1];
                var t = lanes.Along[s];
                if (Mathf.Abs(lanes.Aside[s]) > Mathf.Lerp(a.HalfWidth, b.HalfWidth, t) + EDGE) continue;
                var surface = Mathf.Lerp(a.Level, b.Level, t);
                surface += Lift(into, main, s, surface);
                if (surface <= level[s]) continue;
                level[s] = surface;
                owner[s] = index;
                rush[s] = Mathf.Lerp(a.White, b.White, t);
                // A river's bare banks go with its width: wide bars inside its bends, hardly any outside them, narrow ones beside white water.
                var inside = Mathf.Lerp(a.Bend, b.Bend, t) * Mathf.Sign(lanes.Aside[s]);
                reach[s] = Mathf.Clamp(0.1f + (a.HalfWidth + b.HalfWidth) / BARE_WIDTH, 0.15f, 1f) * (inside > 0f ? 1f + 1.2f * inside : 1f + 0.5f * inside) * (1f - 0.35f * rush[s]);
                // Weak rock is worn back further and higher.
                var hard = Mathf.Lerp(a.Hard, b.Hard, t);
                reach[s] *= 1f - HARD_RANGE * hard;
                // Grass comes down to the water of one that has cut into the land.
                var sunk = Mathf.Lerp(a.Sunk, b.Sunk, t);
                high[s] = (1f - HARD_HEIGHT * hard) * Mathf.Lerp(1f, SUNK_HIGH, sunk);
                reach[s] *= Mathf.Lerp(1f, SUNK_RANGE, sunk);
                // What floods cover stays bare.
                reach[s] = Mathf.Lerp(reach[s], 1f, Mathf.Lerp(a.Braid, b.Braid, t));
                reach[s] *= Mathf.Lerp(1f, GORGE_SHORE, Mathf.Lerp(a.Gorge, b.Gorge, t));
                var bare = Gravel(Mathf.Lerp(a.Bar, b.Bar, t), -inside);
                if (bare > 0.3f && body.ErosionRange > 0f) reach[s] = Mathf.Clamp01(Mathf.Max(reach[s], (1.5f * bare + 1f) / body.ErosionRange));
            }
        }

        /// <summary>
        /// The samples of a side x side field, laid out as in <see cref="Place"/>, that a river's water crosses or passes close to,
        /// or null when there are none. Cliff meshes stay off them.
        /// </summary>
        internal static bool[] Corridor(IReadOnlyList<WaterBody> bodies, int side, int originX, int originZ)
        {
            bool[] corridor = null;
            foreach (var body in bodies)
            {
                if (body.Kind != WaterKind.River) continue;
                var lanes = Place(body.Course, RiverCourse.MAX_WIDTH + MESH_CLEAR + CUT_CLEAR, side, originX, originZ);
                if (lanes == null) continue;
                corridor ??= new bool[side * side];
                for (var s = 0; s < corridor.Length; s++)
                {
                    var i = lanes.Point[s];
                    if (i >= 0 && Mathf.Abs(lanes.Aside[s]) <= Mathf.Lerp(body.Course[i].HalfWidth, body.Course[i + 1].HalfWidth, lanes.Along[s]) + MESH_CLEAR + CUT_CLEAR * Cut(body.Course[i], body.Course[i + 1], lanes.Along[s])) corridor[s] = true;
                }
            }
            return corridor;
        }

        /// <summary>
        /// How much of a river between two points runs between low, upright banks, 0..1: where it has cut into the peat of the uplands.
        /// </summary>
        internal static float Cut(in RiverPoint a, in RiverPoint b, float t)
            => RiverCourse.SmoothStep(0.3f, 0.7f, Mathf.Lerp(a.Sunk, b.Sunk, t)) * (1f - RiverCourse.SmoothStep(0f, 0.3f, Mathf.Lerp(a.Gorge, b.Gorge, t)));

        // The height of the river's ground at a place aside metres from its middle, and in share how much of it to use.
        private static float Height(in RiverPoint a, in RiverPoint b, float rockA, float rockB, float even, Vector3 sideA, Vector3 sideB, float t, float aside, float metres, List<Cliff> cliffs, float free, float lift, int wx, int wz, float ground, float gorge, out float share)
        {
            float half = Mathf.Lerp(a.HalfWidth, b.HalfWidth, t), white = Mathf.Lerp(a.White, b.White, t), bend = Mathf.Lerp(a.Bend, b.Bend, t);
            float level = Mathf.Lerp(a.Level, b.Level, t) + lift, distance = Mathf.Abs(aside);
            // White water's edge is drawn by the shader, so there the ground meets the surface a little further out, under it.
            // Between grassy banks that is so only where the white water goes on for a while, or they would jump in and out with every step.
            var sunk = Mathf.Lerp(a.Sunk, b.Sunk, t);
            var rough = Mathf.Lerp(RiverCourse.SmoothStep(0.2f, 0.6f, white), even, sunk);
            var slope = Mathf.Lerp(Mathf.Lerp(SHORE_SLOPE, SHORE_SLOPE_SUNK, sunk), SHORE_SLOPE_WHITE, rough);
            // Between upright banks the bed is flat from one to the other, and the ground steps up behind them.
            var upright = Cut(a, b, t);
            slope = Mathf.Lerp(slope, CUT_SLOPE, upright * upright);
            var beyond = distance - half - Mathf.Lerp(SPREAD * rough, CUT_ROOM, upright);
            // At its edges the bed meets the waterline itself. A step there would leave a saw-tooth edge along steep water.
            var surface = Mathf.Lerp(Mathf.Min(level, Mathf.Lerp(rockA, rockB, t) + lift), level, RiverCourse.SmoothStep(-Mathf.Min(LIP, 0.5f * half), 0f, beyond) * (1f - upright));
            share = Mathf.Lerp(a.Fade, b.Fade, t) * (1f - RiverCourse.SmoothStep(REACH - FADE, REACH, distance));

            // Above 0 on the outside of a bend, below 0 on the inside. A bend to the left has its outside on the right.
            var outside = -bend * Mathf.Sign(aside);
            if (beyond <= 0f)
            {
                var across = Mathf.Min(distance / Mathf.Max(half, 0.1f), 1f);
                // The bed is flat in the middle and rises to the waterline; bends push the deep part outwards.
                // One that has cut into the land has a flat bed between steep sides.
                var shape = (1f - 0.5f * (1f - sunk) * across * across) * (1f + 0.6f * (1f - upright) * outside * across);
                var stones = white * Mathf.Pow(Noise(wx / 2.7f, wz / 2.7f, 651u), 2f) * 1.1f + (0.15f + 0.2f * white) * Noise(wx / 7f, wz / 7f, 652u);
                stones *= 1f - 0.5f * upright;
                // Never quite up to the surface, where the two would flicker, and one even slope out of the water.
                var deep = Mathf.Lerp(a.Depth, b.Depth, t) * Mathf.Lerp(1f, CUT_SHALLOW, upright) * Mathf.Max(shape * (1f - Mathf.Min(stones, 0.8f)), 0.15f);
                deep = Mathf.Min(deep, -slope * beyond);
                var braid = RiverCourse.SmoothStep(0f, 0.6f, Mathf.Lerp(a.Braid, b.Braid, t));
                if (braid > 0f) deep = Mathf.Lerp(deep, Threads(aside / Mathf.Max(half, 0.1f), metres / Mathf.Max(half, 0.1f), Mathf.Lerp(a.Depth, b.Depth, t), Mathf.Lerp(a.Rise, b.Rise, t) + ISLAND_RISE, -slope * beyond, wx, wz), braid);
                return Mathf.Min(ground, surface - deep);
            }
            if (sunk > 0f) ground = Mathf.Max(ground - sunk * DELL * (1f - RiverCourse.SmoothStep(0f, DELL_REACH * Mathf.Lerp(0.7f, 1.3f, Noise(wx / 19f, wz / 19f, 657u)), beyond)), Mathf.Min(ground, level + Mathf.Lerp(0.3f, SUNK_BANK_LEAST, upright)));
            // Away from the water the ground follows the river's general fall, not its every step, but drops with it at a cliff.
            var side = Vector3.Lerp(sideA, sideB, t);
            float cut = 0f, open = 0f, worn = 0f;
            foreach (var cliff in cliffs)
            {
                if (metres < cliff.At) break;
                side.x -= cliff.Drop;
                var past = metres - cliff.At;
                if (past > cliff.Length + CLIFF_RAGGED + CLIFF_BOW * GORGE_HEAD_WIDTH) continue;
                past -= CLIFF_BOW * Mathf.Min(beyond, GORGE_HEAD_WIDTH) + CLIFF_RAGGED * Mathf.Clamp01(beyond / 3f) * (0.7f * Noise(wx / 9f, wz / 9f, 671u) + 0.3f * Noise(wx / 3.5f, wz / 3.5f, 673u));
                side.x += cliff.Drop * (1f - Mathf.Clamp01(past));
                // The hillside in front of it is taken away, as much as the cliff is high: less and less to the sides and down the river.
                var width = cliff.Width * Mathf.Lerp(0.5f, 1.3f, Noise(cliff.At / 7f, aside > 0f ? 5.3f : 9.7f, 675u)) * Mathf.Lerp(0.8f, 1.2f, Noise(wx / 15f, wz / 15f, 674u));
                var face = Mathf.Lerp(1.2f, 0.5f * cliff.Height, cliff.Beds);
                var high = 1f - RiverCourse.SmoothStep(0.1f * width, width, beyond);
                var taken = cliff.Height * high * Mathf.Clamp01(past / face) * (1f - RiverCourse.SmoothStep(0f, cliff.Length, past)) * free;
                cut += taken;
                if (cliff.Drop <= 0f) open += taken;
                if (past > 0f && past < face + 1f) worn = Mathf.Max(worn, cliff.Beds * high);
            }
            // Between gorge walls it follows the river itself: the ground above the next fall says nothing about the ground below it.
            side.x = Mathf.Lerp(side.x, level - lift, RiverCourse.SmoothStep(0f, 0.3f, gorge));
            float hard = Mathf.Lerp(a.Hard, b.Hard, t), rise = Mathf.Lerp(a.Rise, b.Rise, t), gravel = Gravel(Mathf.Lerp(a.Bar, b.Bar, t), outside);
            float plain = side.y, bank = Mathf.Clamp(0.45f + 0.03f * half, 0.45f, 1.2f) * (1f + HARD_BANK * hard);
            // Gravel comes up out of the water and runs on nearly level to the bank.
            var dry = Mathf.Max(beyond - gravel, 0f);
            var bar = rise > 0.01f ? rise * (1f - Mathf.Exp(-slope * beyond / rise)) : 0f;
            var sunkBank = Mathf.Lerp(SUNK_BANK, CUT_BANK, upright);
            var bankWidth = Mathf.Lerp(Mathf.Lerp(1.5f, outside > 0f ? 0.7f : 5f, Mathf.Clamp01(2f * Mathf.Abs(outside))), sunkBank / slope, sunk);
            var bankUp = Mathf.Lerp(bank * (1f - Mathf.Exp(-slope * dry / bank)), slope * Mathf.Min(dry, sunkBank / slope), sunk);
            var height = Mathf.Lerp(level, side.x + lift, RiverCourse.SmoothStep(BANK_HOLD, BANK_HOLD + SIDE_BLEND * Mathf.Lerp(0.6f, 1.4f, Noise(wx / 5f, wz / 5f, 656u)), dry)) + bar + bankUp + PLAIN_GRADE * beyond
                + PLAIN_RIPPLE * RiverCourse.SmoothStep(1f, 8f, beyond) * RiverCourse.SmoothStep(0f, 6f, plain) * (Noise(wx / 13f, wz / 13f, 653u) - 0.3f);
            var steep = Mathf.Lerp(SIDE_DEGREES, SIDE_DEGREES_STEEP, RiverCourse.SmoothStep(0.35f, 0.85f, side.z)) + HARD_SIDES * hard;
            steep = Mathf.Lerp(steep, CUT_SIDE_DEGREES, upright);
            steep *= Mathf.Lerp(0.88f, 1.12f, Noise(wx / 17f, wz / 17f, 654u));
            var climb = Mathf.Max(0f, dry - bankWidth - plain * Mathf.Lerp(0.6f, 1.2f, Noise(wx / 23f, wz / 23f, 655u)));
            if (gorge > 0f)
            {
                // Fallen rock at the foot, then the wall, which buttresses and clefts bring forward and set back.
                var wall = Mathf.Lerp(GORGE_DEGREES_SOFT, GORGE_DEGREES_HARD, 0.5f + 0.5f * hard) * Mathf.Lerp(0.94f, 1.04f, Noise(wx / 11f, wz / 11f, 661u));
                steep = Mathf.Lerp(steep, wall, gorge);
                climb = Mathf.Max(0f, climb - gorge * (3f * Noise(wx / 9f, wz / 9f, 662u) + 1.2f * Noise(wx / 3.5f, wz / 3.5f, 663u) - 1f));
                var scree = Mathf.Min(climb, GORGE_SCREE * (1f - gorge) * gorge * 2f * Mathf.Lerp(0.5f, 1.5f, Noise(wx / 14f, wz / 14f, 664u)));
                height += Mathf.Tan(GORGE_SCREE_DEGREES * Mathf.Deg2Rad) * scree;
                climb -= scree;
            }
            height += Mathf.Tan(steep * Mathf.Deg2Rad) * climb;
            if (cut > 0f) ground = Mathf.Min(ground, Mathf.Max(ground - cut, side.x + lift + bank + Mathf.Lerp(CLIFF_FOOT, CLIFF_FOOT_MOUTH, open / cut) * dry));
            // The lower of the two, rounded where they are close.
            var close = Mathf.Max(ROUND - Mathf.Abs(ground - height), 0f) / ROUND;
            height = Mathf.Min(ground, height) - 0.25f * ROUND * close * close * Mathf.Clamp01(beyond);

            // Level beds of rock stand back in steps up the face of a cliff.
            if (worn <= 0f) return height;
            // The bank still holds the water in.
            return Mathf.Lerp(height, Mathf.Max(Tread(height, LEDGE, wx, wz), Mathf.Min(height, level + 0.3f)), worn);
        }

        // A height brought down to the top of the bed of rock it is on. Beds lie at the same heights on both banks, as beds of rock do,
        // and only waver a little, but no two are alike: each is its own thickness, and its top its own share of it, so a stepped cliff
        // is never an even staircase.
        private static float Tread(float height, float step, int wx, int wz)
        {
            var steps = height / step + BED_VARY * (Noise(height / (BED_SPAN * step), 0f, 678u) - 0.5f) + 0.35f * (Noise(wx / 12f, wz / 12f, 672u) - 0.5f);
            var whole = Mathf.Floor(steps);
            var tread = Mathf.Lerp(TREAD_LEAST, TREAD_MOST, Noise(whole, 0f, 679u));   // at a whole number Noise is that bed's own value
            return height + (whole + RiverCourse.SmoothStep(tread, 1f, steps - whole) - steps) * step;
        }

        // How much of the ground at each sample holds other rivers in, 0..1, or null when there are none near. A cliff leaves that standing.
        private static float[] Held(WaterBody river, IReadOnlyList<WaterBody> bodies, int side, int originX, int originZ)
        {
            float[] held = null;
            foreach (var body in bodies)
            {
                if (body == river || body.Kind != WaterKind.River) continue;
                var lanes = Place(body.Course, RiverCourse.MAX_WIDTH + BANK_HOLD + CLIFF_CLEAR + HELD_FADE, side, originX, originZ);
                if (lanes == null) continue;
                held ??= new float[side * side];
                for (var s = 0; s < held.Length; s++)
                {
                    var i = lanes.Point[s];
                    if (i < 0) continue;
                    var bank = Mathf.Lerp(body.Course[i].HalfWidth, body.Course[i + 1].HalfWidth, lanes.Along[s]) + BANK_HOLD + CLIFF_CLEAR;
                    held[s] = Mathf.Max(held[s], RiverCourse.SmoothStep(bank + HELD_FADE, bank, Mathf.Abs(lanes.Aside[s])));
                }
            }
            return held;
        }

        // How much of a gorge or gill every point of a course is in or close above, 0..1.
        private static float[] Heads(float[] walls, float[] metres)
        {
            var heads = new float[walls.Length];
            for (var i = heads.Length - 1; i >= 0; i--)
                heads[i] = i + 1 < heads.Length ? Mathf.Max(walls[i], heads[i + 1] - (metres[i + 1] - metres[i]) / GORGE_HEAD_WIDTH) : walls[i];
            return heads;
        }

        // How much of a gorge every point stands in, 0..1: the one its falls cut back (RiverPoint.Gorge), and the gill that a flight of
        // waterfalls wears into the hillside wherever two or more come one close below the other. A gill's walls are nearly as sheer
        // as a gorge's; they go up from every pool to meet the hillside, bow round every fall (Bow), and leave the hillside to both
        // sides as it was. One cliff across the hillside at every fall of a flight made a staircase of cliffs.
        private static float[] Gorges(List<RiverPoint> course, float[] metres)
        {
            var walls = new float[course.Count];
            for (var i = 0; i < walls.Length; i++) walls[i] = course[i].Gorge;
            // Every fall high enough for a cliff (as Cliffs finds them), from the top down: metres to its lip and to its foot.
            var lips = new List<float>();
            var feet = new List<float>();
            for (var i = 0; i + 1 < course.Count; i++)
            {
                RiverPoint lip = course[i], next = course[i + 1];
                if (next.Reach != RiverReach.Fall || lip.Level <= next.Level || (i > 0 && course[i - 1].Reach == RiverReach.Fall && course[i - 1].Level > lip.Level)) continue;
                var foot = i + 1;
                while (foot + 1 < course.Count && course[foot + 1].Reach == RiverReach.Fall && course[foot + 1].Level < course[foot].Level) foot++;
                if (lip.Level - course[foot].Level < CLIFF_FROM) continue;
                lips.Add(metres[i]);
                feet.Add(metres[foot]);
            }
            for (var first = 0; first < lips.Count;)
            {
                var last = first;
                while (last + 1 < lips.Count && lips[last + 1] - feet[last] < FLIGHT_GAP) last++;
                if (last > first)
                    for (var k = 0; k < walls.Length; k++)
                        walls[k] = Mathf.Max(walls[k], GILL * RiverCourse.SmoothStep(lips[first] - GILL_LEAD, lips[first], metres[k]) * (1f - RiverCourse.SmoothStep(feet[last], feet[last] + GILL_RUN, metres[k])));
                first = last + 1;
            }
            return walls;
        }

        // Makes a place beside a river take after the river a little further up it, the further from the water the more, which bows the
        // wall a waterfall comes over into a ragged horseshoe around the pool.
        private static void Bow(List<RiverPoint> course, float[] metres, float head, float distance, int wx, int wz, ref int i, ref float t)
        {
            var beside = Mathf.Clamp(distance - Mathf.Lerp(course[i].HalfWidth, course[i + 1].HalfWidth, t) - EDGE, 0f, GORGE_HEAD_WIDTH);
            if (beside <= 0f) return;
            var at = Mathf.Lerp(metres[i], metres[i + 1], t) + head * (GORGE_HEAD_RAGGED * Mathf.Clamp01(beside / 3f) * (Noise(wx / 6f, wz / 6f, 665u) - 0.4f) - GORGE_HEAD * beside);
            while (i > 0 && at < metres[i]) i--;
            while (i + 2 < metres.Length && at > metres[i + 1]) i++;
            t = Mathf.Clamp01((at - metres[i]) / Mathf.Max(metres[i + 1] - metres[i], 1e-4f));
        }

        // Metres of gravel between the water and one bank: most of it lies inside a bend, hardly any outside.
        private static float Gravel(float bar, float outside) => 2f * bar * Mathf.Clamp(0.5f - outside, 0.1f, 0.9f);

        // The bed of a braided river, in metres below the water, less than 0 on its islands. Channels swing across it, each to its
        // own beat, so they part and meet again around the gravel between them. across is -1..1 and along the metres from the
        // river's start, both in half widths. Neither way does it go past edge, so it meets the river's own banks evenly.
        private static float Threads(float across, float along, float depth, float island, float edge, int wx, int wz)
        {
            var deepest = float.NegativeInfinity;
            for (var i = 0; i < THREADS; i++)
            {
                // Noise along the river bends the beat, so no two loops are the same.
                var beat = along / (6.5f + 2.3f * i) + 2.1f * i + 1.6f * Noise(along / 9f, i * 3.7f, 657u);
                var middle = THREAD_SWING * Mathf.Sin(beat);
                var width = THREAD_WIDTH * Mathf.Lerp(0.6f, 1.25f, Noise(along / 4f, i * 5.3f, 658u));
                var off = (across - middle) / width;
                deepest = Mathf.Max(deepest, (1f - off * off) * (i == 0 ? 1f : Mathf.Lerp(0.45f, 1f, Noise(along / 11f, i * 7.9f, 659u))));
            }
            var height = island * Mathf.Lerp(0.45f, 1f, Noise(wx / 5f, wz / 5f, 660u));
            var below = deepest > 0f ? depth * deepest : -height * (1f - Mathf.Exp(1.3f * deepest));
            return Mathf.Clamp(below, -edge, edge);
        }

        // Metres from the start of a course to every point of it.
        private static float[] Metres(List<RiverPoint> course)
        {
            var metres = new float[course.Count];
            for (var i = 1; i < metres.Length; i++) metres[i] = metres[i - 1] + Vector2.Distance(course[i].Position, course[i - 1].Position);
            return metres;
        }

        // 0..1 for every point: how far it is in white water that goes on for EVEN_REACH metres either way.
        private static float[] Even(List<RiverPoint> course, float[] metres)
        {
            var least = new float[course.Count];
            var even = new float[course.Count];
            for (var pass = 0; pass < 2; pass++)
                for (int i = 0, from = 0, to = 0; i < even.Length; i++)
                {
                    while (metres[i] - metres[from] > EVEN_REACH) from++;
                    while (to + 1 < even.Length && metres[to + 1] - metres[i] <= EVEN_REACH) to++;
                    float lowest = 1f, sum = 0f;
                    for (var k = from; k <= to; k++)
                    {
                        lowest = Mathf.Min(lowest, RiverCourse.SmoothStep(0.2f, 0.6f, course[k].White));
                        sum += least[k];
                    }
                    if (pass == 0) least[i] = lowest;
                    else even[i] = sum / (to - from + 1);
                }
            return even;
        }

        // The cliffs along a course, from its start down: one at every waterfall in rock that holds an edge, and one where a gorge ends.
        // The rock decides how broad they are and whether they stand sheer or in steps. A fall in a gorge or in the gill of a flight
        // (from Gorges) has none: its walls are the gorge's.
        private static List<Cliff> Cliffs(List<RiverPoint> course, float[] metres, float[] walls)
        {
            var cliffs = new List<Cliff>();
            // The most of a gorge there is within a few metres of a point, up the river or down it.
            float Walls(int from, int step)
            {
                var most = 0f;
                for (var k = from; k >= 0 && k < course.Count && Mathf.Abs(metres[k] - metres[from]) < GORGE_HEAD_WIDTH; k += step) most = Mathf.Max(most, course[k].Gorge);
                return most;
            }
            for (var i = 0; i + 1 < course.Count; i++)
            {
                RiverPoint lip = course[i], next = course[i + 1];
                float drop = 0f, height = 0f;
                if (next.Reach == RiverReach.Fall && lip.Level > next.Level && (i == 0 || course[i - 1].Reach != RiverReach.Fall || course[i - 1].Level <= lip.Level))
                {
                    var foot = i + 1;
                    while (foot + 1 < course.Count && course[foot + 1].Reach == RiverReach.Fall && course[foot + 1].Level < course[foot].Level) foot++;
                    var fall = lip.Level - course[foot].Level;
                    // Between the walls of a gorge there is no hillside to cut.
                    drop = height = fall * RiverCourse.SmoothStep(CLIFF_FROM, CLIFF_FULL, fall) * (1f - RiverCourse.SmoothStep(0f, 0.5f, Mathf.Max(Walls(foot, 1), walls[foot])));
                }
                // A gorge that runs straight on into the next one has no mouth.
                else if (lip.Gorge >= GORGE_MOUTH && next.Gorge < GORGE_MOUTH && Walls(i + 1, 1) < GORGE_MOUTH) height = GORGE_MOUTH_HEIGHT * Mathf.Clamp01(2f * Walls(i, -1));
                if (height <= 0f) continue;
                int above = i, below = i + 1;
                while (above > 0 && metres[i] - metres[above] < SIDE_LENGTH) above--;
                while (below + 1 < course.Count && metres[below] - metres[i] < SIDE_LENGTH) below++;
                var hill = (course[above].Level - course[below].Level) / Mathf.Max(metres[below] - metres[above], 1f);
                var onward = below;
                while (onward + 1 < course.Count && metres[onward] - metres[below] < SIDE_LENGTH) onward++;
                // The gentler the hillside further down, the longer the ground at the foot takes to meet it again, or it would lie in a pit.
                var gentle = Mathf.Min(hill, (course[below].Level - course[onward].Level) / Mathf.Max(metres[onward] - metres[below], 1f));
                // A hillside that is as steep as a cliff already stays as it is.
                var share = RiverCourse.SmoothStep(0.1f, 0.4f, lip.Ledge) * (1f - RiverCourse.SmoothStep(CLIFF_ENOUGH, CLIFF_ENOUGH + 0.4f, hill));
                height = Mathf.Min(height * share, CLIFF_TALLEST);
                drop *= share;
                if (height < 0.5f) continue;
                cliffs.Add(new Cliff
                {
                    At = metres[i], Drop = drop, Height = height, Beds = RiverCourse.SmoothStep(0.6f, 0.9f, lip.Ledge),
                    Width = Mathf.Clamp((CLIFF_WIDTHS + CLIFF_WIDTHS_LEDGE * lip.Ledge) * height, CLIFF_LEAST, CLIFF_MOST),
                    Length = Mathf.Min(1.9f * height / Mathf.Clamp(gentle, 0.1f, 0.6f), CLIFF_LONGEST)
                });
            }
            return cliffs;
        }

        // The water level, flood plain and white water the valley sides follow: averages over SIDE_LENGTH along the river. The level is
        // the one the river would have if it did not drop at its cliffs.
        private static Vector3[] Sides(List<RiverPoint> course, float[] along, List<Cliff> cliffs)
        {
            var sides = new Vector3[course.Count];
            var levels = new float[course.Count];
            for (var i = 0; i < levels.Length; i++)
            {
                levels[i] = course[i].Level;
                foreach (var cliff in cliffs)
                    if (along[i] > cliff.At) levels[i] += cliff.Drop;
            }
            for (var i = 0; i < sides.Length; i++)
            {
                var sum = Vector3.zero;
                var weights = 0f;
                // Even on both sides, so an even fall is left as it is.
                var reach = Mathf.Min(SIDE_LENGTH, Mathf.Min(along[i], along[^1] - along[i])) + 0.01f;
                for (int step = -1; step <= 1; step += 2)
                    for (var k = step < 0 ? i : i + 1; k >= 0 && k < sides.Length && Mathf.Abs(along[k] - along[i]) <= reach; k += step)
                    {
                        var weight = (along[Math.Min(k + 1, sides.Length - 1)] - along[Math.Max(k - 1, 0)]) * (1.02f - Mathf.Abs(along[k] - along[i]) / reach) + 1e-4f;
                        sum += new Vector3(levels[k], course[k].Plain, course[k].White) * weight;
                        weights += weight;
                    }
                sides[i] = sum / weights;
            }
            return sides;
        }

        // The surface the bed hangs from: the river's own a little further down. It cuts the rock back behind a waterfall, and keeps
        // 1 m ground samples from standing up through the steps of a rapid.
        private static float[] Rock(List<RiverPoint> course)
        {
            var rock = new float[course.Count];
            for (var i = 0; i < rock.Length; i++)
            {
                rock[i] = course[i].Level;
                var left = FALL_BACK;
                for (var k = i + 1; k < rock.Length && left > 0f; k++)
                {
                    var step = Vector2.Distance(course[k].Position, course[k - 1].Position);
                    rock[i] = step <= left ? course[k].Level : Mathf.Lerp(rock[i], course[k].Level, left / step);
                    left -= step;
                }
            }
            return rock;
        }

        private static float Noise(float x, float z, uint seed) => TerrainTileDetail.Noise(x, z, seed);
    }
}
