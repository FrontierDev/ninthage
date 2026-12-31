using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// How a road sits in the ground: the surface across it, the shoulders and ditches beside it, and the cut and fill banks that
    /// meet the old ground. A deep cut depends on who made it: paths and rural roads have worn and slumped into the hillside, so
    /// their banks are uneven, with rock standing out of them; paved roads were hewn into it, in benches that RoadCutting faces with rock. <see cref="Apply"/> grades a field of ground heights for every road near it; <see cref="Surface"/> gives
    /// the height of the road itself, for the mesh that is laid over it.
    /// </summary>
    internal static class RoadGrade
    {
        /// <summary>How far the ground under the road lies below the road's surface, so that the mesh never sinks into it, in metres.</summary>
        internal const float SINK = 0.04f;
        private const float BRIDGE_RAMP = 9f;      // metres before a bridge over which a sunken road rises to it
        private const float UNDER_BRIDGE = 0.8f;   // metres the ground under a bridge lies below its deck at least,
        private const float BESIDE_BRIDGE = 2.2f;  // and beside it to this many metres from the edge of the road

        private const float SHOULDER = 0.4f;            // flat verge beside the surface, in metres
        private const float PAVED_SHOULDER = 1.4f;      // the same beside a paved road, whose outer stones must stand on level ground though the heights are 1 m apart
        internal const float DITCH_WIDTH = 1.6f;
        private const float DITCH_DEPTH = 0.45f;
        internal const float MAX_RUN = 20f;             // furthest a bank runs out from the verge or ditch
        private const float CUT_SLOPE = 1f, BANK_SLOPE = 2f, FILL_SLOPE = 0.7f;   // rise per metre out: 1 in 1, 1 in 0.5, 1 in 1.4
        private const float BANK_EASE = 1.2f;           // metres over which a bank steepens to its slope
        private const float BANK_ROUND = 0.8f;          // metres of height over which the top of a bank is rounded into the old ground
        private const float LOW_BANK = 0.4f, HIGH_BANK = 3f;   // share of its slope that the lowest bank has, and the height from which it has all
        private const float DEEP_FROM = 0.8f, DEEP_RANGE = 2f;       // depth of a cut from which it looks worn or hewn instead of a plain bank, and metres over which it changes
        private const float EARTH_FACE = 1.15f, ROCK_FACE = 2f;       // slope of the foot of a worn cut, where it is earth and where rock stands out
        private const float FACE_LOW = 1.5f, FACE_HIGH = 5f;         // metres above the road where that foot ends and the bank lies back
        private const float LAID_BACK = 0.95f, OVER_HILL = 0.5f;     // slope of the bank above it: the first, or this much more than the hillside's, so that it soon meets the old ground
        private const float BAY = 3f;                 // metres by which the foot of a worn cut stands further back in some places than in others
        private const float LEDGE = 2.6f, LEDGE_SHARE = 0.7f;         // height of the ledges between rock and earth, and how much of the slope they take up
        private const float GULLY = 1.9f, FAN = 0.9f;   // depth of the gullies rain has cut in it, and height of the earth that has slid to its foot, in metres
        internal const float HEWN_SLOPE = 3.2f;         // slope of the ground behind the hewn faces of a paved road
        internal const float HEWN_BACK = 1f;            // metres it begins behind their foot, so that it stays hidden behind them
        private const float MAX_STEP = 2f;             // steepest change of height between two samples 1 m apart that grading leaves, in metres
        private const float MAX_HEWN_STEP = 3.6f;      // the same on hewn slopes, whose rock faces hide them
        private const float END_FADE = 12f;             // metres from either end of a road over which grading fades in
        private const float HOLLOW_TAPER = 20f;         // metres from either end over which a sunken lane rises to the ground
        private const float ISLAND = 0.4f, ISLAND_EASE = 4f;          // metres by which the middle of a roundabout stands above its road, and over which it rises
        private const float CROWN_SHARE = 0.03f;        // how much higher the middle is than the edge, as a share of half the width

        /// <summary>How deep each point of the road's course has sunk (<see cref="Hollow"/>), tapering to nothing over the last <see cref="HOLLOW_TAPER"/> metres at each end.</summary>
        internal static float[] Hollows(Road road)
        {
            var course = road.Course;
            var n = course.Count;
            var arc = new float[n];
            for (var i = 1; i < n; i++) arc[i] = arc[i - 1] + Vector2.Distance(course[i].Position, course[i - 1].Position);
            var hollow = new float[n];
            for (var i = 0; i < n; i++)
                hollow[i] = Hollow(road, course[i].Grade) * Smooth(Mathf.Min(arc[i], arc[n - 1] - arc[i]) / HOLLOW_TAPER);
            return hollow;
        }

        /// <summary>Metres from a place <paramref name="s"/> metres along a road, <paramref name="length"/> long, to the nearer end at which it just ends. An end that runs into another road does not count.</summary>
        internal static float ToEnd(Road road, float s, float length)
            => Mathf.Min(road.StartAt != 0 ? float.PositiveInfinity : s, road.EndAt != 0 ? float.PositiveInfinity : length - s);

        /// <summary>How wide the flat verge beside a road's surface is, in metres.</summary>
        internal static float Shoulder(Road road) => RoadPaint.IsPaved(road) ? PAVED_SHOULDER : SHOULDER;

        /// <summary>The distance from a road's centre line beyond which it does not change the ground.</summary>
        internal static float Reach(Road road) => road.Width * 0.5f + Shoulder(road) + DITCH_WIDTH + MAX_RUN;

        /// <summary>
        /// How far a worn road has sunk below the ground it was laid in, in metres, where it climbs at <paramref name="grade"/>
        /// (a fraction). Traffic and rain wear steep stretches of old roads into sunken lanes; a maintained road does not sink.
        /// </summary>
        internal static float Hollow(Road road, float grade)
        {
            if (road.Shape != RoadShape.Line) return 0f;
            float start, perGrade, cap;
            switch (road.Kind)
            {
                case RoadKind.DirtPath: start = 0.10f; perGrade = 6f; cap = 0.6f; break;
                case RoadKind.AncientRoad: start = 0.25f; perGrade = 10f; cap = 1.5f; break;
                case RoadKind.RuralRoad: start = 0.05f; perGrade = 4f; cap = 0.5f; break;
                default: return 0f;
            }
            return Mathf.Min(cap, start + perGrade * Mathf.Abs(grade)) * (0.5f + 0.5f * road.Disrepair);
        }

        /// <summary>
        /// The world Y of a road's surface at <paramref name="aside"/> metres from its centre line (either side), at a point of its
        /// course whose sunken depth is <paramref name="hollow"/>. The surface is crowned: the middle stands higher than the edge by
        /// 3% of half the width, less as the crown wears flat. Beyond the edge it is the edge's height.
        /// </summary>
        internal static float Surface(Road road, in RoadPoint point, float hollow, float aside)
        {
            var u = Mathf.Min(1f, Mathf.Abs(aside) / Mathf.Max(0.01f, point.HalfWidth));
            return point.Level - hollow - Crown(road, point.HalfWidth) * u * u;
        }

        private static float Crown(Road road, float halfWidth)
            => halfWidth * (road.Kind == RoadKind.DirtPath ? CROWN_SHARE * 0.5f : CROWN_SHARE) * (1f - 0.7f * road.Wear.CamberLoss);

        /// <summary>
        /// The ground of a square field (heights in world metres, row = Z, column = X, the first sample at world
        /// <paramref name="originX"/>, <paramref name="originZ"/>, 1 m apart) graded for every road in <paramref name="roads"/>.
        /// Within a road's surface and verge the ground is the road's; beside it the ground drops into a ditch where the land
        /// is higher, and then a cut bank or a fill bank runs out to meet the old ground. Grading fades in over the first
        /// <see cref="END_FADE"/> metres from either end of a road that just ends. Under a bridge (<paramref name="bridges"/>, may be null) the ground is left alone. Where roads meet,
        /// their surfaces pass gradually into each other, also in the rounded corners between them (RoadLayout.Blend); beside them the higher fill or the deeper cut wins, and a cut wins from a fill. Returns <paramref name="ground"/> itself when no road is near.
        /// </summary>
        internal static float[] Apply(float[] ground, int side, int originX, int originZ, IReadOnlyList<Road> roads, IReadOnlyList<RoadBridge> bridges = null)
        {
            float[] result = null;
            bool[] forced = null, hewn = null, graded = null;   // graded: samples within a road's reach, the only ones Limit may move
            // Of the surfaces at each sample: metres to the edge of all of them together and to that of the nearest, which road that is
            // and its verge; the sum of their heights and of what each counts for; and how far grading has faded in.
            float[] edge = null, own = null, verge = null, heights = null, weights = null, faded = null;
            int[] nearest = null;
            var rings = RoadLayout.Rings(roads);
            for (var index = 0; index < roads.Count; index++)
            {
                var road = roads[index];
                var course = road.Course;
                if (course.Count < 2) continue;
                var reach = Reach(road);
                var box = road.Bounds();
                if (box.xMax + reach < originX || box.xMin - reach > originX + side - 1 || box.yMax + reach < originZ || box.yMin - reach > originZ + side - 1) continue;
                if (result == null)
                {
                    result = (float[])ground.Clone();
                    forced = new bool[side * side];
                    hewn = new bool[side * side];
                    graded = new bool[side * side];
                    edge = new float[side * side];
                    own = new float[side * side];
                    verge = new float[side * side];
                    heights = new float[side * side];
                    weights = new float[side * side];
                    faded = new float[side * side];
                    nearest = new int[side * side];
                    Array.Fill(nearest, -1);
                }

                // Each point's distance along the road and how deep it has sunk.
                var n = course.Count;
                var arc = new float[n];
                for (var i = 1; i < n; i++) arc[i] = arc[i - 1] + Vector2.Distance(course[i].Position, course[i - 1].Position);
                var hollow = Hollows(road);
                var shoulder = Shoulder(road);
                var broad = shoulder + RoadLayout.Broad(road);

                // The nearest place on the course to every sample within reach.
                var near = new float[side * side];
                Array.Fill(near, float.PositiveInfinity);
                var segment = new int[side * side];
                var along = new float[side * side];
                var aside = new float[side * side];
                for (var i = 0; i + 1 < n; i++)
                {
                    Vector2 a = course[i].Position, b = course[i + 1].Position;
                    var ab = b - a;
                    var length2 = Mathf.Max(1e-6f, ab.sqrMagnitude);
                    var length = Mathf.Sqrt(length2);
                    int x0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(a.x, b.x) - reach) - originX), x1 = Mathf.Min(side - 1, Mathf.CeilToInt(Mathf.Max(a.x, b.x) + reach) - originX);
                    int z0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(a.y, b.y) - reach) - originZ), z1 = Mathf.Min(side - 1, Mathf.CeilToInt(Mathf.Max(a.y, b.y) + reach) - originZ);
                    for (var z = z0; z <= z1; z++)
                        for (var x = x0; x <= x1; x++)
                        {
                            var p = new Vector2(originX + x - a.x, originZ + z - a.y);
                            var t = Mathf.Clamp01((p.x * ab.x + p.y * ab.y) / length2);
                            var off = (ab.x * p.y - ab.y * p.x) / length;   // positive to the left of the direction of travel
                            var distance = Mathf.Sqrt((p.x - ab.x * t) * (p.x - ab.x * t) + (p.y - ab.y * t) * (p.y - ab.y * t));
                            var s = z * side + x;
                            if (distance >= near[s]) continue;
                            near[s] = distance;
                            segment[s] = i;
                            along[s] = t;
                            aside[s] = distance > 1e-4f ? Mathf.Sign(off) * distance : 0f;
                        }
                }

                for (var s = 0; s < side * side; s++)
                {
                    var d = near[s];
                    if (d > reach) continue;
                    int i = segment[s];
                    float t = along[s];
                    var here = new Vector2(originX + s % side, originZ + s / side);
                    if (RoadLayout.Past(road, i, t, here) || rings.Count > 0 && RoadLayout.InRing(rings, road, here)) continue;
                    graded[s] = true;
                    RoadPoint p0 = course[i], p1 = course[i + 1];
                    var level = Mathf.Lerp(p0.Level, p1.Level, t);
                    var half = Mathf.Lerp(p0.HalfWidth, p1.HalfWidth, t);
                    if (road.Shape == RoadShape.Area) d = Mathf.Max(0f, half + RoadLayout.Box(road, here));
                    var distance = Mathf.Lerp(arc[i], arc[i + 1], t);
                    // A worn road rises again to the deck of a bridge, which does not sink.
                    var sunk = Mathf.Lerp(hollow[i], hollow[i + 1], t) * (1f - Smooth(RoadCrossings.Near(bridges, road.ID, distance, BRIDGE_RAMP)));
                    if (RoadCrossings.Past(bridges, road.ID, distance, d > half + RoadCrossings.WALL ? 0f : RoadCrossings.BEARING) > 0f)
                    {
                        // A bridge: the ground under it is left as it is, but for what would come through the deck.
                        result[s] = Mathf.Min(result[s], level - UNDER_BRIDGE + Mathf.Max(0f, d - half - BESIDE_BRIDGE));
                        continue;
                    }
                    var share = Smooth(ToEnd(road, distance, arc[n - 1]) / END_FADE);
                    var wear = road.Wear;
                    var crown = Crown(road, half);
                    var lip = level - sunk - crown - SINK;
                    var old = ground[s];
                    var over = d - half;   // metres beyond its edge
                    if (over > 0f && road.Shape == RoadShape.Ring && RoadLayout.InRing(road, here))
                    {
                        // The island of a roundabout.
                        (nearest[s], own[s], edge[s], verge[s], faded[s]) = (index, 0f, 0f, shoulder, 1f);
                        heights[s] = lip + ISLAND * Smooth(over / ISLAND_EASE);
                        weights[s] = 1f;
                        continue;
                    }
                    if (over < broad)
                    {
                        // What it counts for in the surface here falls to nothing where its verge and its corners end.
                        var u = Mathf.Min(1f, d / half);
                        var weight = 1f - Mathf.Max(0f, over) / broad;
                        weight *= weight * Mathf.Max(share, 1e-3f);
                        heights[s] += weight * (level - sunk - crown * u * u - SINK);
                        weights[s] += weight;
                        faded[s] = Mathf.Max(faded[s], share);
                        edge[s] = nearest[s] < 0 ? over : RoadLayout.Blend(edge[s], over, RoadLayout.Corner(roads[nearest[s]], road));
                        if (nearest[s] < 0 || over < own[s]) (nearest[s], own[s], verge[s]) = (index, over, shoulder);
                    }
                    if (over >= shoulder)
                    {
                        float h;
                        var run = d - half - shoulder;
                        var cut = old >= lip - 0.1f;
                        var ditch = cut && road.Kind != RoadKind.DirtPath;
                        if (ditch && run <= DITCH_WIDTH)
                        {
                            var shape = Mathf.Sin(Mathf.PI * run / DITCH_WIDTH);
                            h = Mathf.Min(old, lip - DITCH_DEPTH * (1f - 0.8f * wear.CamberLoss) * shape * shape);
                        }
                        else
                        {
                            if (ditch) run -= DITCH_WIDTH;
                            if (cut && old - lip > DEEP_FROM && !RoadPaint.IsPaved(road))
                                h = Worn(ground, side, s, old, lip, run, sunk, distance, originX, originZ, road);
                            else if (cut)
                            {
                                var wobble = 0.85f + 0.3f * TerrainTileDetail.Noise((originX + s % side) * 0.12f, (originZ + s / side) * 0.12f, (uint)road.Seed);
                                var bare = run;
                                run = Ease(run);
                                var slope = Mathf.Lerp(CUT_SLOPE, BANK_SLOPE, Mathf.Clamp01(sunk)) * (1f - 0.35f * wear.Slumping) * wobble * Low(old - lip);
                                h = Rounded(old, lip + slope * run, run, -1f);
                                // Hewn: a plain steep slope, hidden behind the faces that RoadCutting builds.
                                if (RoadPaint.IsPaved(road) && road.Shape != RoadShape.Area)
                                {
                                    hewn[s] |= old - lip > DEEP_FROM;
                                    h = Mathf.Min(old, Mathf.Lerp(h, lip + HEWN_SLOPE * Mathf.Max(0f, bare - HEWN_BACK), Smooth((old - lip - DEEP_FROM) / DEEP_RANGE * 2f)));
                                }
                            }
                            else h = Rounded(old, lip - FILL_SLOPE * (1f - 0.2f * wear.Slumping) * Low(lip - old) * Ease(run), run, 1f);
                        }
                        var value = old + share * (h - old);
                        // Between two banks the higher fill or the deeper cut wins, and a cut wins from a fill, so neither road is buried.
                        result[s] = value >= old && result[s] >= old ? Mathf.Max(result[s], value) : Mathf.Min(result[s], value);
                    }
                }
            }
            if (result == null) return ground;
            for (var s = 0; s < side * side; s++)
            {
                if (nearest[s] < 0 || edge[s] > verge[s] || weights[s] <= 0f) continue;
                forced[s] = true;
                result[s] = ground[s] + faded[s] * (heights[s] / weights[s] - ground[s]);
            }
            Limit(result, forced, hewn, graded, side);
            return result;
        }

        /// <summary>How much rock there is at a place in the bank of a cut that nobody dressed: 0 earth .. 1 rock.</summary>
        internal static float Rock(Road road, float x, float z) => Smooth((TerrainTileDetail.Noise(x / 13f, z / 13f, (uint)road.Seed + 62u) - 0.3f) / 0.35f);

        // The bank of a deep cut that nobody dressed: rain, frost and feet have made it. Its foot is steep, more so where rock stands
        // out, and stands further back in some places than in others; above it the bank lies back until it meets the hillside.
        // Rock breaks in ledges, rain has cut gullies down the earth, and what came down them lies at the foot.
        private static float Worn(float[] ground, int side, int s, float old, float edge, float run, float sunk, float along, int originX, int originZ, Road road)
        {
            int x = s % side, z = s / side;
            float wx = originX + x, wz = originZ + z;
            var seed = (uint)road.Seed;
            var deep = Smooth((old - edge - DEEP_FROM) / DEEP_RANGE);

            // How steep the hillside is here.
            int x0 = Mathf.Max(0, x - 3), x1 = Mathf.Min(side - 1, x + 3), z0 = Mathf.Max(0, z - 3), z1 = Mathf.Min(side - 1, z + 3);
            float gx = (ground[z * side + x1] - ground[z * side + x0]) / (x1 - x0), gz = (ground[z1 * side + x] - ground[z0 * side + x]) / (z1 - z0);
            var hill = Mathf.Sqrt(gx * gx + gz * gz);

            var from = Mathf.Max(0f, run - BAY * deep * TerrainTileDetail.Noise(wx / 7f, wz / 7f, seed + 61u));
            var rock = Rock(road, wx, wz);
            var foot = Mathf.Lerp(EARTH_FACE, ROCK_FACE, Mathf.Max(rock, Mathf.Clamp01(sunk) * 0.6f)) * (1f - 0.25f * road.Wear.Slumping * (1f - rock));
            // Rock stands nearly the whole height of the cut.
            var top = Mathf.Lerp(FACE_LOW, FACE_HIGH, TerrainTileDetail.Noise(wx / 10f, wz / 10f, seed + 63u)) + 20f * rock * rock;
            var rise = foot * Ease(from);
            if (rise > top) rise = top + (rise - top) / foot * Mathf.Max(LAID_BACK, hill + OVER_HILL);

            // Ledges: the beds of the rock dip a little along the road.
            var bed = rise / LEDGE + 1.6f * TerrainTileDetail.Noise(wx / 19f, wz / 19f, seed + 64u);
            var whole = Mathf.Floor(bed);
            rise += (whole + Smooth((bed - whole - 0.45f) / 0.55f) - bed) * LEDGE * LEDGE_SHARE * 4f * rock * (1f - rock) * deep * Smooth(from / 1.5f);

            var ridge = 1f - Mathf.Abs(2f * TerrainTileDetail.Noise(along / 4.6f, run / 12f, seed + 65u) - 1f);
            rise -= GULLY * ridge * ridge * ridge * deep * (1f - 0.6f * rock) * Smooth(run / 4f);
            rise += FAN * Smooth((TerrainTileDetail.Noise(along / 5.3f, 7.5f, seed + 66u) - 0.45f) / 0.3f) * deep * Smooth(run / 1.2f) * Mathf.Exp(-from / 1.4f);

            // Shallow banks beside it are plain ones, so it changes into them without a step.
            var plain = Mathf.Lerp(CUT_SLOPE, BANK_SLOPE, Mathf.Clamp01(sunk)) * (1f - 0.35f * road.Wear.Slumping) * Low(old - edge) * Ease(run);
            return Rounded(old, edge + Mathf.Lerp(plain, rise, deep), run * (1f + TerrainTileDetail.Noise(wx / 5f, wz / 5f, seed + 67u)), -1f);
        }

        // Where banks of different roads or a road and a tall old slope meet, the grade can step by several metres between two samples.
        // Sweeps over the field keep the change from one sample to the next within MAX_STEP, moving only samples that are not under
        // a road's surface: the bank becomes a steep slope instead of a wall. Hewn slopes may be steeper.
        // Only samples the grading reached are moved: the ground beyond keeps its own cliffs, so a tile with a road in reach and its
        // neighbour without one still hold the same ground along their shared edge.
        private static void Limit(float[] height, bool[] forced, bool[] hewn, bool[] graded, int side)
        {
            for (var round = 0; round < 6; round++)
            {
                for (var z = 0; z < side; z++)
                    for (var x = 0; x < side; x++) Pull(height, forced, hewn, graded, z * side + x, x > 0 ? z * side + x - 1 : -1, z > 0 ? (z - 1) * side + x : -1);
                for (var z = side - 1; z >= 0; z--)
                    for (var x = side - 1; x >= 0; x--) Pull(height, forced, hewn, graded, z * side + x, x < side - 1 ? z * side + x + 1 : -1, z < side - 1 ? (z + 1) * side + x : -1);
            }
        }

        private static void Pull(float[] height, bool[] forced, bool[] hewn, bool[] graded, int at, int a, int b)
        {
            if (forced[at] || !graded[at]) return;
            var step = hewn[at] ? MAX_HEWN_STEP : MAX_STEP;
            if (a >= 0) height[at] = Mathf.Clamp(height[at], height[a] - step, height[a] + step);
            if (b >= 0) height[at] = Mathf.Clamp(height[at], height[b] - step, height[b] + step);
        }

        // A bank leaves the road's level gently, over the first metres, rather than at an angle.
        private static float Ease(float run) => run * run / (run + BANK_EASE);

        // A low bank is a gentle slope, as grass and rain leave it; only a high one is as steep as the earth holds.
        private static float Low(float height) => Mathf.Lerp(LOW_BANK, 1f, height / HIGH_BANK);

        // The lower (side -1) or higher (side 1) of the old ground and the bank, with the edge where the two meet rounded off.
        private static float Rounded(float old, float bank, float run, float side)
        {
            var round = Mathf.Min(BANK_ROUND, 0.5f * run);
            var near = Mathf.Max(0f, round - Mathf.Abs(old - bank)) / Mathf.Max(1e-4f, round);
            return (side < 0f ? Mathf.Min(old, bank) : Mathf.Max(old, bank)) + side * near * near * round * 0.25f;
        }

        private static float Smooth(float t)
        {
            t = Mathf.Clamp01(t);
            return t * t * (3f - 2f * t);
        }
    }
}
