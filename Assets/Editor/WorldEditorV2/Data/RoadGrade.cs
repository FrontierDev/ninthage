using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// How a road sits in the ground: the surface across it, the shoulders and ditches beside it, and the cut and fill banks that
    /// meet the old ground. <see cref="Apply"/> grades a field of ground heights for every road near it; <see cref="Surface"/> gives
    /// the height of the road itself, for the mesh that is laid over it.
    /// </summary>
    internal static class RoadGrade
    {
        /// <summary>How far the ground under the road lies below the road's surface, so that the mesh never sinks into it, in metres.</summary>
        internal const float SINK = 0.04f;

        private const float SHOULDER = 0.4f;            // flat verge beside the surface, in metres
        private const float PAVED_SHOULDER = 1.4f;      // the same beside a paved road, whose outer stones must stand on level ground though the heights are 1 m apart
        private const float DITCH_WIDTH = 1.6f, DITCH_DEPTH = 0.45f;
        private const float MAX_RUN = 20f;              // furthest a bank runs out from the verge or ditch
        private const float CUT_SLOPE = 1f, BANK_SLOPE = 2f, FILL_SLOPE = 0.7f;   // rise per metre out: 1 in 1, 1 in 0.5, 1 in 1.4
        private const float BANK_EASE = 1.2f;           // metres over which a bank steepens to its slope
        private const float BANK_ROUND = 0.8f;          // metres of height over which the top of a bank is rounded into the old ground
        private const float LOW_BANK = 0.4f, HIGH_BANK = 3f;   // share of its slope that the lowest bank has, and the height from which it has all
        private const float MAX_STEP = 2f;             // steepest change of height between two samples 1 m apart that grading leaves, in metres
        private const float END_FADE = 12f;             // metres from either end of a road over which grading fades in
        private const float HOLLOW_TAPER = 20f;         // metres from either end over which a sunken lane rises to the ground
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
        /// <see cref="END_FADE"/> metres from either end of a road. Under a bridge (<paramref name="bridges"/>, may be null) the ground is left alone. Where roads overlap, the one the sample is nearest to
        /// (as a share of its half width) sets the surface; beside them the higher fill or the deeper cut wins, and a cut wins from a fill. Returns <paramref name="ground"/> itself when no road is near.
        /// </summary>
        internal static float[] Apply(float[] ground, int side, int originX, int originZ, IReadOnlyList<Road> roads, IReadOnlyList<RoadBridge> bridges = null)
        {
            float[] result = null;
            bool[] forced = null;
            float[] key = null;
            foreach (var road in roads)
            {
                var course = road.Course;
                if (course.Count < 2) continue;
                var reach = Reach(road);
                var box = road.Bounds();
                if (box.xMax + reach < originX || box.xMin - reach > originX + side - 1 || box.yMax + reach < originZ || box.yMin - reach > originZ + side - 1) continue;
                if (result == null)
                {
                    result = (float[])ground.Clone();
                    forced = new bool[side * side];
                    key = new float[side * side];
                }

                // Each point's distance along the road and how deep it has sunk.
                var n = course.Count;
                var arc = new float[n];
                for (var i = 1; i < n; i++) arc[i] = arc[i - 1] + Vector2.Distance(course[i].Position, course[i - 1].Position);
                var hollow = Hollows(road);
                var shoulder = Shoulder(road);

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
                    RoadPoint p0 = course[i], p1 = course[i + 1];
                    var level = Mathf.Lerp(p0.Level, p1.Level, t);
                    var half = Mathf.Lerp(p0.HalfWidth, p1.HalfWidth, t);
                    var sunk = Mathf.Lerp(hollow[i], hollow[i + 1], t);
                    var distance = Mathf.Lerp(arc[i], arc[i + 1], t);
                    if (RoadCrossings.On(bridges, road.ID, distance)) continue;   // a bridge: the ground under it is left as it is
                    var share = Smooth(Mathf.Min(distance, arc[n - 1] - distance) / END_FADE);
                    var wear = road.Wear;
                    var crown = Crown(road, half);
                    var edge = level - sunk - crown - SINK;
                    var old = ground[s];
                    bool surface;
                    float h;
                    if (d <= half)
                    {
                        var u = d / half;
                        h = level - sunk - crown * u * u - SINK;
                        surface = true;
                    }
                    else if (d <= half + shoulder)
                    {
                        h = edge;
                        surface = true;
                    }
                    else
                    {
                        surface = false;
                        var run = d - half - shoulder;
                        var cut = old >= edge - 0.1f;
                        var ditch = cut && road.Kind != RoadKind.DirtPath;
                        if (ditch && run <= DITCH_WIDTH)
                        {
                            var shape = Mathf.Sin(Mathf.PI * run / DITCH_WIDTH);
                            h = Mathf.Min(old, edge - DITCH_DEPTH * (1f - 0.8f * wear.CamberLoss) * shape * shape);
                        }
                        else
                        {
                            if (ditch) run -= DITCH_WIDTH;
                            if (cut)
                            {
                                var wobble = 0.85f + 0.3f * TerrainTileDetail.Noise((originX + s % side) * 0.12f, (originZ + s / side) * 0.12f, (uint)road.Seed);
                                run = Ease(run);
                                var slope = Mathf.Lerp(CUT_SLOPE, BANK_SLOPE, Mathf.Clamp01(sunk)) * (1f - 0.35f * wear.Slumping) * wobble * Low(old - edge);
                                h = Rounded(old, edge + slope * run, run, -1f);
                            }
                            else h = Rounded(old, edge - FILL_SLOPE * (1f - 0.2f * wear.Slumping) * Low(edge - old) * Ease(run), run, 1f);
                        }
                    }
                    var value = old + share * (h - old);
                    var ratio = d / half;
                    if (surface)
                    {
                        if (forced[s] && ratio >= key[s]) continue;
                        forced[s] = true;
                        key[s] = ratio;
                        result[s] = value;
                    }
                    // Between two banks the higher fill or the deeper cut wins, and a cut wins from a fill, so neither road is buried.
                    else if (!forced[s]) result[s] = value >= old && result[s] >= old ? Mathf.Max(result[s], value) : Mathf.Min(result[s], value);
                }
            }
            if (result == null) return ground;
            Limit(result, forced, side);
            return result;
        }

        // Where banks of different roads or a road and a tall old slope meet, the grade can step by several metres between two samples.
        // Sweeps over the field keep the change from one sample to the next within MAX_STEP, moving only samples that are not under
        // a road's surface: the bank becomes a steep slope instead of a wall. A bank that steep wants a retaining wall (a later issue).
        private static void Limit(float[] height, bool[] forced, int side)
        {
            for (var round = 0; round < 6; round++)
            {
                for (var z = 0; z < side; z++)
                    for (var x = 0; x < side; x++) Pull(height, forced, side, z * side + x, x > 0 ? z * side + x - 1 : -1, z > 0 ? (z - 1) * side + x : -1);
                for (var z = side - 1; z >= 0; z--)
                    for (var x = side - 1; x >= 0; x--) Pull(height, forced, side, z * side + x, x < side - 1 ? z * side + x + 1 : -1, z < side - 1 ? (z + 1) * side + x : -1);
            }
        }

        private static void Pull(float[] height, bool[] forced, int side, int at, int a, int b)
        {
            if (forced[at]) return;
            if (a >= 0) height[at] = Mathf.Clamp(height[at], height[a] - MAX_STEP, height[a] + MAX_STEP);
            if (b >= 0) height[at] = Mathf.Clamp(height[at], height[b] - MAX_STEP, height[b] + MAX_STEP);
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
