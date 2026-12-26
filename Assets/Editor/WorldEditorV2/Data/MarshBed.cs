using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// The ground of a marsh: peat evens the hill out, then holds water back in pools. On a slope the pools lie in steps across it,
    /// each behind a low ridge, as in the string bogs of the north (Couwenberg, 2005); on flat ground they are wider and deeper, and
    /// where it is too steep to hold water there is only wet, hummocky ground. Every pool is level. Marshes are printed before rivers
    /// and lakes are, and stay clear of both. Every value depends only on world position, the bodies and the heights within REACH
    /// metres, so neighbouring tiles agree at their shared edges.
    /// </summary>
    internal static class MarshBed
    {
        internal const int REACH = 2 * SMOOTH_RADIUS + SLOPE_RADIUS;   // metres of ground needed around the result
        internal const float NO_POOL = float.NegativeInfinity;
        private const int SMOOTH_RADIUS = 9;           // metres: the ground is averaged twice over this to lay the peat on
        private const int LAKE_RADIUS = 5;             // metres, twice, over which a marsh gives way to a lake
        private const int SLOPE_RADIUS = 5;            // metres either side for the slope of the peat
        private const float EDGE = 16f;                // metres inside the outline over which the marsh sets in,
        private const float EDGE_RAGGED = 10f;         // unevenly by this much
        private const float POOL_SPACING = 14f;        // metres from one ridge down the slope to the next
        private const float STEP_LEAST = 0.1f, STEP_MOST = 0.4f;   // metres from one pool down to the next
        private const float STEP_RAGGED = 0.9f;        // how far the ridges wander, in steps
        private const float POOL_SLOPE_FULL = 0.035f, POOL_SLOPE_NONE = 0.065f;     // slopes between which pools die out,
        private const float PEAT_SLOPE_FULL = 0.08f, PEAT_SLOPE_NONE = 0.16f;     // and the peat itself
        private const float OPEN = 0.5f;               // share of flat marsh that is open water in a temperate forest
        private const float OPEN_MOST = 0.8f;
        private const float RIDGE = 0.17f;             // share of a step over which its ridge rises from the pools below,
        private const float POOL_FROM = 0.33f, POOL_TO = 0.5f;   // and where in the step its own pools set in
        private const float LAWN = 0.09f;              // metres wet ground stands above the pools beside it
        private const float HUMMOCK = 0.38f;           // metres the tallest hummocks stand above that
        private const float SHALLOW = 0.22f, DEEP = 1.1f;   // metres of water in the shallowest pool and in the deepest
        private const float RIVER_FROM = 1.5f, RIVER_TO = 11f;   // metres from a river's water between which the marsh sets in

        internal sealed class Result
        {
            internal float[] Ground;   // world metres
            internal float[] Level;    // the water in the ground, world metres; open water where the ground is lower. NO_POOL outside marshes
            internal float[] Share;    // 0 no marsh .. 1 all marsh
        }

        /// <summary>
        /// Works out what the whole of a marsh decides: how far one pool lies below the next, from its mean slope, and how much of it is
        /// open water, from the biome. Kept with the marsh, so tiles built at different times still match.
        /// </summary>
        internal static void Survey(WaterBody marsh, RiverCourse.Ground ground, RiverCourse.Site site)
        {
            const float SAMPLES = 40f, SPAN = 8f;
            var bounds = marsh.Bounds();
            var spacing = Mathf.Max(4f, Mathf.Max(bounds.width, bounds.height) / SAMPLES);
            float slopes = 0f, heights = 0f;
            var count = 0;
            for (var z = bounds.yMin; z <= bounds.yMax; z += spacing)
                for (var x = bounds.xMin; x <= bounds.xMax; x += spacing)
                {
                    if (!WaterGeometry.Contains(marsh.Outline, new Vector2(x, z))) continue;
                    if (!ground(x - SPAN, z, out var a) || !ground(x + SPAN, z, out var b) || !ground(x, z - SPAN, out var c) || !ground(x, z + SPAN, out var d)) continue;
                    slopes += Mathf.Sqrt((b - a) * (b - a) + (d - c) * (d - c)) / (2f * SPAN);
                    heights += 0.25f * (a + b + c + d);
                    count++;
                }
            var slope = count > 0 ? slopes / count : 0.02f;
            var land = site != null && count > 0 ? site(marsh.Centre(), heights / count) : RiverSite.Average;
            marsh.Step = Mathf.Clamp(POOL_SPACING * slope, STEP_LEAST, STEP_MOST);
            marsh.Open = Mathf.Clamp(OPEN * marsh.Pools * Mathf.Sqrt(land.Flow), 0f, OPEN_MOST);
        }

        /// <summary>Whether any marsh lies near a side x side field whose sample (0, 0) is at world (originX, originZ).</summary>
        internal static bool Near(IReadOnlyList<WaterBody> bodies, int side, int originX, int originZ)
        {
            foreach (var body in bodies)
                if (body.Kind == WaterKind.Marsh && Overlaps(body.Bounds(), side, originX, originZ)) return true;
            return false;
        }

        /// <summary>
        /// Prints every marsh of <paramref name="bodies"/> into a side x side field of world-metre heights whose sample (j, k) is at world
        /// (originX + j, originZ + k). The result covers the field less REACH samples on every side. Null when no marsh is near.
        /// </summary>
        internal static Result Print(float[] ground, int side, int originX, int originZ, IReadOnlyList<WaterBody> bodies)
        {
            if (!Near(bodies, side, originX, originZ)) return null;
            int inner = side - 2 * REACH, innerX = originX + REACH, innerZ = originZ + REACH;
            var result = new Result { Ground = new float[inner * inner], Level = new float[inner * inner], Share = new float[inner * inner] };
            for (var k = 0; k < inner; k++) Array.Copy(ground, (k + REACH) * side + REACH, result.Ground, k * inner, inner);
            Array.Fill(result.Level, NO_POOL);
            var peat = Average(Average(ground, side, SMOOTH_RADIUS), side, SMOOTH_RADIUS);
            var free = Free(ground, side, originX, originZ, bodies);
            foreach (var marsh in bodies)
            {
                if (marsh.Kind != WaterKind.Marsh) continue;
                var bounds = marsh.Bounds();
                if (!Overlaps(bounds, inner, innerX, innerZ)) continue;
                int x0 = Math.Max(0, Mathf.FloorToInt(bounds.xMin) - innerX), x1 = Math.Min(inner - 1, Mathf.CeilToInt(bounds.xMax) - innerX);
                int z0 = Math.Max(0, Mathf.FloorToInt(bounds.yMin) - innerZ), z1 = Math.Min(inner - 1, Mathf.CeilToInt(bounds.yMax) - innerZ);
                for (var z = z0; z <= z1; z++)
                    for (var x = x0; x <= x1; x++)
                    {
                        int o = z * inner + x, i = (z + REACH) * side + x + REACH, wx = innerX + x, wz = innerZ + z;
                        var place = new Vector2(wx, wz);
                        if (!WaterGeometry.Contains(marsh.Outline, place)) continue;
                        var inside = Distance(marsh.Outline, place) - EDGE_RAGGED * Noise(wx / 15f, wz / 15f, 701u);
                        float gx = (peat[i + SLOPE_RADIUS] - peat[i - SLOPE_RADIUS]) / (2f * SLOPE_RADIUS), gz = (peat[i + SLOPE_RADIUS * side] - peat[i - SLOPE_RADIUS * side]) / (2f * SLOPE_RADIUS);
                        var slope = Mathf.Sqrt(gx * gx + gz * gz);
                        var share = SmoothStep(0f, EDGE, inside) * (1f - SmoothStep(PEAT_SLOPE_FULL, PEAT_SLOPE_NONE, slope));
                        if (share <= result.Share[o]) continue;   // where two marshes overlap, the stronger one
                        result.Share[o] = share;
                        // The ground takes over before the pools set in, so nothing they hold can run out over old ground.
                        var laid = SmoothStep(0f, 0.65f, share * free[i]);
                        var height = Peat(marsh, peat[i], slope, SmoothStep(0.7f, 0.95f, share * free[i]), wx, wz, out var level);
                        result.Ground[o] = Mathf.Lerp(ground[i], height, laid);
                        // Water only stands where a pool was dug for it.
                        result.Level[o] = float.IsNegativeInfinity(level) ? result.Ground[o] - 0.25f : level;
                    }
            }
            return result;
        }

        // The height of a marsh's ground where the peat's even surface is at a height, and the level of the pool there or
        // NO_POOL on dry ground. wet is 0..1: how far pools may form.
        private static float Peat(WaterBody marsh, float surface, float slope, float wet, int wx, int wz, out float level)
        {
            // Hummocks: rounded tussocks a few metres across, with hollows between them.
            var tussock = Mathf.Lerp(Noise(wx / 3.1f, wz / 3.1f, 702u), Noise(wx / 6.7f, wz / 6.7f, 703u), 0.4f);
            var lawn = LAWN + HUMMOCK * SmoothStep(0.45f, 0.85f, tussock) + 0.05f * Noise(wx / 1.7f, wz / 1.7f, 704u);
            level = NO_POOL;

            // Steps down the slope. The ridge that holds a pool back lies along the lower side of its step.
            var step = Mathf.Max(marsh.Step, STEP_LEAST);
            var at = surface / step + STEP_RAGGED * (0.7f * Noise(wx / 19f, wz / 19f, 705u) + 0.3f * Noise(wx / 7f, wz / 7f, 706u));
            var number = Mathf.Floor(at);
            float up = at - number, pool = (number + 0.5f - 0.5f * STEP_RAGGED) * step;
            var stepped = 1f - SmoothStep(POOL_SLOPE_NONE, PEAT_SLOPE_FULL, slope);
            var ridge = LAWN * SmoothStep(0f, RIDGE, up) * SmoothStep(POOL_TO, RIDGE, up);
            var height = Mathf.Lerp(surface, pool - step * SmoothStep(RIDGE, 0f, up), stepped) + lawn + ridge;

            // Pools take the lowest ground of a pattern longer across the slope than down it, because the ridges cut it up.
            var pattern = 0.6f * Noise(wx / 15f, wz / 15f, 707u) + 0.4f * Noise(wx / 6f, wz / 6f, 708u);
            var from = Mathf.Lerp(0.7f, 0.2f, marsh.Open);
            var dug = SmoothStep(from, from + 0.13f, pattern) * SmoothStep(POOL_FROM, POOL_TO, up) * SmoothStep(1f, 0.85f, up)
                * wet * (1f - SmoothStep(POOL_SLOPE_FULL, POOL_SLOPE_NONE, slope));
            if (dug <= 0f || marsh.Open <= 0f) return height;
            var flat = 1f - SmoothStep(0.004f, 0.02f, slope);
            var depth = Mathf.Lerp(SHALLOW, DEEP, Noise(wx / 27f, wz / 27f, 709u) * Mathf.Lerp(0.35f, 1f, flat));
            level = pool;
            return Mathf.Lerp(height, pool - depth, dug);
        }

        // 1 where a marsh may lie, falling to 0 at the lakes and rivers.
        private static float[] Free(float[] ground, int side, int originX, int originZ, IReadOnlyList<WaterBody> bodies)
        {
            var free = new float[side * side];
            Array.Fill(free, 1f);
            float[] lakes = null;
            foreach (var body in bodies)
                if (body.Kind == WaterKind.River)
                {
                    var lanes = RiverBed.Place(body.Course, RiverCourse.MAX_WIDTH + RIVER_TO, side, originX, originZ);
                    if (lanes == null) continue;
                    for (var s = 0; s < free.Length; s++)
                    {
                        var i = lanes.Point[s];
                        if (i < 0) continue;
                        RiverPoint a = body.Course[i], b = body.Course[i + 1];
                        var from = Mathf.Abs(lanes.Aside[s]) - Mathf.Lerp(a.HalfWidth, b.HalfWidth, lanes.Along[s]);
                        free[s] = Mathf.Min(free[s], Mathf.Lerp(1f, SmoothStep(RIVER_FROM, RIVER_TO, from), Mathf.Lerp(a.Fade, b.Fade, lanes.Along[s])));
                    }
                }
                else if (body.Kind == WaterKind.Lake && Overlaps(body.Bounds(), side, originX, originZ))
                {
                    lakes ??= new float[side * side];
                    for (var z = 0; z < side; z++)
                        for (var x = 0; x < side; x++)
                            if (ground[z * side + x] < body.Level + 0.4f && WaterGeometry.Contains(body.Outline, new Vector2(originX + x, originZ + z))) lakes[z * side + x] = 1f;
                }
            if (lakes == null) return free;
            lakes = Average(Average(lakes, side, LAKE_RADIUS), side, LAKE_RADIUS);
            for (var s = 0; s < free.Length; s++) free[s] *= 1f - Mathf.Clamp01(4f * lakes[s]);
            return free;
        }

        /// <summary>
        /// A ragged outline around a place, over the gentle ground a marsh could spread to from there, no further than
        /// <paramref name="most"/> metres.
        /// </summary>
        internal static List<Vector2> Spread(Vector2 centre, float most, RiverCourse.Ground ground)
        {
            const int RAYS = 20;
            const float STEP = 4f, LEAST = 18f, STEEPEST = 0.11f, DROP = 5f;
            var far = new float[RAYS];
            ground(centre.x, centre.y, out var middle);
            for (var r = 0; r < RAYS; r++)
            {
                var way = Way(r);
                var before = middle;
                for (far[r] = LEAST; far[r] < most; far[r] += STEP)
                {
                    var place = centre + way * (far[r] + 2f * STEP);
                    if (!ground(place.x, place.y, out var height)) break;
                    if (Mathf.Abs(height - before) > STEEPEST * 3f * STEP || Mathf.Abs(height - middle) > DROP) break;
                    if (ground(centre.x + way.x * (far[r] + STEP), centre.y + way.y * (far[r] + STEP), out var next)) before = Mathf.Lerp(before, next, 0.7f);
                }
            }
            var outline = new List<Vector2>(RAYS);
            for (var r = 0; r < RAYS; r++)
            {
                var length = 0.25f * far[(r + RAYS - 1) % RAYS] + 0.5f * far[r] + 0.25f * far[(r + 1) % RAYS];
                outline.Add(centre + Way(r) * (length * Mathf.Lerp(0.85f, 1.1f, Noise(centre.x / 9f + r * 1.7f, centre.y / 9f, 710u))));
            }
            return outline;

            static Vector2 Way(int ray) => new(Mathf.Cos(ray * 6.2831853f / RAYS), Mathf.Sin(ray * 6.2831853f / RAYS));
        }

        private static bool Overlaps(Rect bounds, int side, int originX, int originZ)
            => bounds.xMax >= originX && bounds.xMin <= originX + side - 1 && bounds.yMax >= originZ && bounds.yMin <= originZ + side - 1;

        // Metres from a place to the nearest edge of an outline.
        private static float Distance(List<Vector2> outline, Vector2 place)
        {
            var nearest = float.PositiveInfinity;
            for (int i = 0, j = outline.Count - 1; i < outline.Count; j = i++)
            {
                Vector2 along = outline[i] - outline[j], from = place - outline[j];
                nearest = Mathf.Min(nearest, (from - along * Mathf.Clamp01(Vector2.Dot(from, along) / Mathf.Max(along.sqrMagnitude, 1e-6f))).sqrMagnitude);
            }
            return Mathf.Sqrt(nearest);
        }

        // Mean over the square of radius metres around each sample. Samples nearer to the field's edge than that are worthless.
        // Every mean adds the same samples in the same order wherever the tile sits, so neighbouring tiles get identical values.
        private static float[] Average(float[] field, int side, int radius)
        {
            var rows = new float[field.Length];
            var mean = new float[field.Length];
            var width = 2 * radius + 1;
            for (var z = 0; z < side; z++)
                for (var x = radius; x < side - radius; x++)
                {
                    var sum = 0f;
                    for (var d = -radius; d <= radius; d++) sum += field[z * side + x + d];
                    rows[z * side + x] = sum / width;
                }
            for (var z = radius; z < side - radius; z++)
                for (var x = radius; x < side - radius; x++)
                {
                    var sum = 0f;
                    for (var d = -radius; d <= radius; d++) sum += rows[(z + d) * side + x];
                    mean[z * side + x] = sum / width;
                }
            return mean;
        }

        private static float SmoothStep(float a, float b, float x) => RiverCourse.SmoothStep(a, b, x);

        private static float Noise(float x, float z, uint seed) => TerrainTileDetail.Noise(x, z, seed);
    }
}
