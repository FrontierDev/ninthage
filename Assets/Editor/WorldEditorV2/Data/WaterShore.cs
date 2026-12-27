using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// The ground along any water: finds the waterline, then cuts a beach and a bank into the land above it and lays a shallow
    /// shelf on the bed below it. Works on a square field of 1 m heights and on nothing else about a body than the surface
    /// WaterBody.Fill writes, so lakes, streams, rivers and seas all use it. The waterline is where the ground crosses the
    /// water surface, not the drawn outline, and it never moves. New banks are held to a slope loose ground could stand at
    /// (BANK_DEGREES_SOIL, BANK_DEGREES_ROCK): where the hill behind is steeper, the beach narrows and the hill stays as it
    /// was. Every value depends only on world position, the bodies and heights within REACH metres, so neighbouring tiles agree
    /// at their shared edges.
    /// </summary>
    internal static class WaterShore
    {
        internal const int REACH = BANK_REACH + SHORE_REACH;   // metres of ground needed around the result
        internal const float NO_SHORE = 2f;             // Edge value away from any water
        private const int BANK_REACH = 48;              // metres over which the tallest bank can hold back the ground below it
        private const int SHORE_REACH = (int)WaterBody.MAX_EROSION_RANGE + EXPOSURE_RADIUS + 2 * SMOOTH_RADIUS + 2;
        private const int EXPOSURE_RADIUS = 12;         // metres around a waterline point whose water counts as open to it
        private const int SMOOTH_RADIUS = 2;            // metres: distances to the waterline are averaged twice over this, so beaches have no creases
        private const float SMOOTH_SLACK = 6f;          // metres the average may differ from the distance itself
        private const int BROAD_RADIUS = 4;             // metres: the height that ends the shore is averaged twice over this, so gullies and ledges don't break the bank up
        private const int ROUND_RADIUS = 2;             // metres: new banks are averaged twice over this, so they have no creases
        private const float SHELTERED = 0.35f;          // share of water around the point: coves and narrow streams,
        private const float EXPOSED = 0.65f;            // and headlands (a straight shore has a half)
        private const float RUSH_FROM = 0.25f;          // white water (0..1) from which a river stops laying beaches,
        private const float RUSH_TO = 0.6f;             // and where it has none
        private const float BEACH_SHARE = 0.5f;         // the beach takes this share of the reach; the bank rises over the rest
        private const float BEACH_DEGREES_SHELTERED = 4f;
        private const float BEACH_DEGREES_EXPOSED = 9f;
        private const float BANK_DEGREES_SOIL = 32f;    // the steepest new bank, in soil and in rock (cliff meshes start well above both),
        private const float BANK_DEGREES_ROCK = 40f;
        private const float BANK_RIPPLE = 0.18f;        // varied by this share of its slope
        private const float SHELF_STEEPER = 1.4f;       // the shelf under water falls this much faster than the beach
        private const float RIPPLE = 0.35f;             // how unevenly the beach climbs, as a share of its slope
        private const float WANDER_MIN = 0.55f;         // noise shrinks the reach down to this share, so banks wander
        private const float WANDER_METRES = 19f, WANDER_FINE_METRES = 6f;
        private const float MIN_PAINT_HEIGHT = 0.5f;    // metres: with erosion off, painting still covers this much
        private const float MIN_PAINT_RANGE = 2f;
        private const float GRASSED = 0.5f;             // a shore worn less high than this share of ErosionHeight has grass closer to the water than that
        private const float LOW_GROUND = 0.3f;          // metres: on a river's gravel, dry ground this little below the water,
        private const int LOW_NEAR = 4;                 // and this near it, is still painted as its shore
        private const float LOW_REACH = 0.5f;           // the share of ErosionRange from which a river has such gravel
        private const float BARE_ROCK_FROM = 0.75f, BARE_ROCK_FULL = 0.35f;   // the share of GRASSED at which a river's bed begins to be stones and bare rock, and where all of it is
        private const float CUT_PAINT_HEIGHT = 1.6f;    // metres above the water up to which that is so: what is higher is a cliff
        private const float CUT_PAINT = 4f;             // metres beside such a river painted as its banks: grass up to the edge, however steep the samples behind it are
        private const int SLOPE_RADIUS = 3;             // metres either side for the slope that tells rock from soil
        private const float SOIL_DEGREES = 30f;         // ground up to this steep before erosion has soil banks,
        private const float ROCK_DEGREES = 42f;         // from this steep, rock

        /// <summary>The shore over an inner side x inner side square, row = Z.</summary>
        internal sealed class Result
        {
            internal float[] Ground;     // shaped heights, world metres
            internal float[] Level;      // height of the nearest water surface, world metres (0 where Edge is NO_SHORE)
            internal float[] Edge;       // 0 at the waterline, 1 where the shore ends on land, below 0 under water, NO_SHORE elsewhere
            internal float[] Exposure;   // 0 sheltered cove or narrow stream .. 1 headland
            internal float[] Soil;       // 1 = banks are soil, 0 = rock, down to -1 where the bed is stones and bare rock between low, upright banks
        }

        /// <summary>The result for a field, sized as for <see cref="Shape"/>, that no water stands in.</summary>
        internal static Result None(float[] ground, int side)
        {
            var inner = side - 2 * REACH;
            var result = new Result
            {
                Ground = new float[inner * inner], Level = new float[inner * inner], Edge = new float[inner * inner],
                Exposure = new float[inner * inner], Soil = new float[inner * inner]
            };
            for (var k = 0; k < inner; k++) Array.Copy(ground, (k + REACH) * side + REACH, result.Ground, k * inner, inner);
            Array.Fill(result.Edge, NO_SHORE);
            return result;
        }

        /// <summary>
        /// Shapes the shore in a side x side field of world-metre heights whose sample (j, k) is at world (originX + j, originZ + k).
        /// The result covers the field less REACH samples on every side. Returns null when no water stands in the field.
        /// </summary>
        internal static Result Shape(float[] ground, int side, int originX, int originZ, IReadOnlyList<WaterBody> bodies)
        {
            var count = side * side;
            var level = new float[count];
            var owner = new int[count];
            var rush = new float[count];
            var reach = new float[count];
            var high = new float[count];
            Array.Fill(level, float.NegativeInfinity);
            for (var b = 0; b < bodies.Count; b++) bodies[b].Fill(level, owner, rush, reach, high, b, side, originX, originZ, bodies);
            var wet = new bool[count];
            var any = false;
            for (var i = 0; i < count; i++) any |= wet[i] = level[i] > ground[i];
            if (!any) return null;

            var line = new Waterline(ground, level, owner, wet, side);
            // Ground below the surface but outside the outline is dry, yet it is shaped like the bed beside it.
            var under = new bool[count];
            for (var z = 0; z < side; z++)
                for (var x = 0; x < side; x++)
                {
                    var i = z * side + x;
                    under[i] = wet[i] || line.Nearest(x, z, out var surface, out _) && ground[i] < surface;
                }
            var beside = Near(wet, side, LOW_NEAR);
            // Fast water washes sand and mud away as an open shore does.
            var open = OpenWater(wet, side);
            for (var i = 0; i < count; i++) open[i] = Mathf.Max(open[i], Mathf.Lerp(0f, EXPOSED + 0.1f, rush[i] * 1.6f));
            var openness = line.AtShore(open, 0.5f);
            var rushing = line.AtShore(rush, 0f, true);
            var reaches = line.AtShore(reach, 1f, true);
            var heights = line.AtShore(high, 1f, true);
            var away = line.SignedDistances(under);
            var broad = Average(Average(ground, side, BROAD_RADIUS), side, BROAD_RADIUS);

            // Everything is worked in metres from the water surface, up on land and down under water, so both are one case.
            var rise = new float[count];     // of the ground as it was, or -1 where no water is near
            var shaped = new float[count];   // of the shaped ground, never more than rise
            var fall = new float[count];     // the steepest new bank here, metres per metre
            Array.Fill(rise, -1f);
            var inner = side - 2 * REACH;
            var result = new Result
            {
                Ground = new float[inner * inner], Level = new float[inner * inner], Edge = new float[inner * inner],
                Exposure = new float[inner * inner], Soil = new float[inner * inner]
            };
            var cut = false;
            for (var z = SHORE_REACH; z < side - SHORE_REACH; z++)
                for (var x = SHORE_REACH; x < side - SHORE_REACH; x++)
                {
                    int i = z * side + x, j = x - REACH, k = z - REACH;
                    var o = j >= 0 && j < inner && k >= 0 && k < inner ? k * inner + j : -1;
                    if (o >= 0)
                    {
                        result.Ground[o] = ground[i];
                        result.Edge[o] = NO_SHORE;
                    }
                    var found = line.Nearest(x, z, out var surface, out var bodyIndex);
                    if (wet[i])
                    {
                        surface = level[i];
                        bodyIndex = owner[i];
                    }
                    else if (!found) continue;

                    var body = bodies[bodyIndex];
                    rise[i] = shaped[i] = Mathf.Abs(ground[i] - surface);
                    if (!found)
                    {
                        // Open water further from land than the search reaches.
                        if (o < 0) continue;
                        result.Level[o] = surface;
                        result.Edge[o] = -1f;
                        result.Exposure[o] = 1f;
                        result.Soil[o] = Soil(ground, side, x, z);
                        continue;
                    }

                    int wx = originX + x, wz = originZ + z;
                    // Where a hillside beside a river passes the height of the water, no waterline is near and the average means nothing.
                    var distance = Mathf.Max(under[i] ? -away[i] : away[i], line.Metres(x, z) - SMOOTH_SLACK, 0f);
                    var wander = Wander(wx, wz, WANDER_METRES, WANDER_FINE_METRES, 301u);
                    var least = Mathf.Min(heights[i] / GRASSED, 1f);
                    var bare = body.Kind == WaterKind.River ? 1f - SmoothStep(BARE_ROCK_FULL, BARE_ROCK_FROM, least) : 0f;
                    var alongRange = distance / Mathf.Lerp(Mathf.Max(body.ErosionRange * Mathf.Min(reaches[i], 1f), MIN_PAINT_RANGE * least) * wander, CUT_PAINT, bare);
                    // The lie of the land, not the sample's own height: a bump or a gully gets the same shore as the ground around it.
                    var height = Mathf.Max(under[i] ? surface - broad[i] : broad[i] - surface, 0f);
                    var alongHeight = height / Mathf.Lerp(Mathf.Max(body.ErosionHeight * heights[i], MIN_PAINT_HEIGHT * least) * wander, CUT_PAINT_HEIGHT, bare);
                    var edge = Mathf.Sqrt(Mathf.Sqrt(alongRange * alongRange * alongRange * alongRange + alongHeight * alongHeight * alongHeight * alongHeight));
                    var exposure = SmoothStep(SHELTERED, EXPOSED, openness[i]);
                    var soil = Mathf.Lerp(Soil(ground, side, x, z), -1f, bare);
                    if (o >= 0 && (wet[i] || edge < 1f && (!under[i] || beside[i] && rise[i] < LOW_GROUND && reaches[i] > LOW_REACH && body.Kind == WaterKind.River)))
                    {
                        result.Level[o] = surface;
                        result.Edge[o] = wet[i] ? -edge : edge;
                        result.Exposure[o] = exposure;
                        result.Soil[o] = soil;
                    }
                    if (edge >= 1f || body.ErosionHeight <= 0f || body.ErosionRange <= 0f) continue;
                    // RiverBed has laid a river's bed already. A shelf as wide as the river would fill a small one up.
                    if (body.Kind == WaterKind.River && under[i]) continue;

                    // A gentle slope away from the waterline, handing back to the ground as it was over the outer part of the
                    // reach: a beach and a bank on land, a shelf and a drop-off under water. Ground gentler than that is kept.
                    var degrees = Mathf.Lerp(BEACH_DEGREES_SHELTERED, BEACH_DEGREES_EXPOSED, exposure) * Mathf.Lerp(1f - RIPPLE, 1f + RIPPLE,
                        0.6f * Noise(wx / 40f, wz / 40f, 321u) + 0.4f * Noise(wx / 9f, wz / 9f, 322u));
                    var profile = distance * Mathf.Tan(degrees * Mathf.Deg2Rad) * (under[i] ? SHELF_STEEPER : 1f);
                    // Rapids and falls have rock for banks, and others grass, as RiverBed cut them.
                    shaped[i] = Mathf.Lerp(SoftMin(rise[i], profile), rise[i], Mathf.Max(SmoothStep(BEACH_SHARE, 1f, edge), SmoothStep(RUSH_FROM, RUSH_TO, rushing[i]), Mathf.Min(2f * (1f - least), 1f)));
                    fall[i] = Mathf.Tan(Mathf.Lerp(BANK_DEGREES_ROCK, BANK_DEGREES_SOIL, Mathf.Clamp01(soil)) * Mathf.Deg2Rad)
                        * Mathf.Lerp(1f - BANK_RIPPLE, 1f + BANK_RIPPLE, 0.6f * Noise(wx / 17f, wz / 17f, 331u) + 0.4f * Noise(wx / 5f, wz / 5f, 332u));
                    cut = true;
                }
            if (!cut) return result;

            HoldBanks(rise, shaped, fall, under, side);
            for (var pass = 0; pass < 2; pass++) shaped = RoundOff(rise, shaped, under, side);
            for (var k = 0; k < inner; k++)
                for (var j = 0; j < inner; j++)
                {
                    var i = (k + REACH) * side + j + REACH;
                    if (shaped[i] < rise[i]) result.Ground[k * inner + j] += under[i] ? rise[i] - shaped[i] : shaped[i] - rise[i];
                }
            return result;
        }

        // Marks every sample with a marked one no more than radius away along X and along Z.
        private static bool[] Near(bool[] marked, int side, int radius)
        {
            var rows = new bool[marked.Length];
            var near = new bool[marked.Length];
            for (var pass = 0; pass < 2; pass++)
            {
                bool[] from = pass == 0 ? marked : rows, to = pass == 0 ? rows : near;
                int step = pass == 0 ? 1 : side, next = pass == 0 ? side : 1;
                for (var line = 0; line < side; line++)
                    for (var direction = 1; direction >= -1; direction -= 2)
                    {
                        var since = radius + 1;
                        for (var n = 0; n < side; n++)
                        {
                            var i = line * next + (direction > 0 ? n : side - 1 - n) * step;
                            since = from[i] ? 0 : since + 1;
                            to[i] |= since <= radius;
                        }
                    }
            }
            return near;
        }

        // Puts back ground wherever the cut left a bank steeper than fall: every sample is at least as high (under water, as
        // deep) as any neighbour less the bank's fall over the distance between them, but never past the ground as it was. The
        // sweeps repeat until nothing changes, so the result does not depend on where the field starts.
        private static void HoldBanks(float[] rise, float[] shaped, float[] fall, bool[] under, int side)
        {
            const float DIAGONAL = 1.4142135f, KNIGHT = 2.2360680f;
            int[] dx = { -1, 0, -1, 1, -1, 1, -2, 2 }, dz = { 0, -1, -1, -1, -2, -2, -1, -1 };
            float[] length = { 1f, 1f, DIAGONAL, DIAGONAL, KNIGHT, KNIGHT, KNIGHT, KNIGHT };
            for (var changed = true; changed;)
            {
                changed = false;
                for (var direction = 1; direction >= -1; direction -= 2)
                    for (var n = 0; n < side * side; n++)
                    {
                        var i = direction > 0 ? n : side * side - 1 - n;
                        if (shaped[i] >= rise[i]) continue;
                        // Samples that were cut are SHORE_REACH or more inside the field, so every neighbour exists.
                        var held = shaped[i];
                        for (var d = 0; d < length.Length; d++)
                        {
                            var other = i + direction * (dz[d] * side + dx[d]);
                            if (under[other] == under[i]) held = Mathf.Max(held, shaped[other] - fall[i] * length[d]);
                        }
                        held = Mathf.Min(held, rise[i]);
                        if (held <= shaped[i]) continue;
                        shaped[i] = held;
                        changed = true;
                    }
            }
        }

        // For every sample near water, the nearest point where the ground crosses the water surface. Water that ends at the
        // outline over lower ground has no waterline there. Points sit between two
        // neighbouring samples, found from their heights, so distances don't step with the grid. They are kept as a sample and a
        // fraction, so every tile that sees a point measures exactly the same distance to it.
        private sealed class Waterline
        {
            private const float FAR = WaterBody.MAX_EROSION_RANGE + 1f;   // distances past this are all the same
            private readonly int _side;
            private readonly int[] _seed;           // per sample: the crossing it is nearest to, or -1
            private readonly List<int> _x = new(), _z = new(), _body = new(), _wet = new();   // _wet: the sample on the water side
            private readonly List<float> _fx = new(), _fz = new(), _level = new();

            internal Waterline(float[] ground, float[] level, int[] owner, bool[] wet, int side)
            {
                _side = side;
                _seed = new int[side * side];
                Array.Fill(_seed, -1);
                for (var z = 0; z < side; z++)
                    for (var x = 0; x < side; x++)
                    {
                        var i = z * side + x;
                        if (x + 1 < side && wet[i] != wet[i + 1]) Cross(ground, level, owner, wet, x, z, i, i + 1, true);
                        if (z + 1 < side && wet[i] != wet[i + side]) Cross(ground, level, owner, wet, x, z, i, i + side, false);
                    }
                // Two rounds of a forward and a backward sweep, each sample taking a neighbour's crossing when it is nearer.
                for (var round = 0; round < 2; round++)
                {
                    for (var z = 0; z < side; z++)
                    {
                        for (var x = 0; x < side; x++) { Take(x, z, -1, 0); Take(x, z, -1, -1); Take(x, z, 0, -1); Take(x, z, 1, -1); }
                        for (var x = side - 1; x >= 0; x--) Take(x, z, 1, 0);
                    }
                    for (var z = side - 1; z >= 0; z--)
                    {
                        for (var x = side - 1; x >= 0; x--) { Take(x, z, 1, 0); Take(x, z, 1, 1); Take(x, z, 0, 1); Take(x, z, -1, 1); }
                        for (var x = 0; x < side; x++) Take(x, z, -1, 0);
                    }
                }
            }

            /// <summary>The nearest crossing to a sample within MAX_EROSION_RANGE: its water surface and body.</summary>
            internal bool Nearest(int x, int z, out float level, out int body)
            {
                var seed = _seed[z * _side + x];
                level = 0f;
                body = 0;
                if (seed < 0 || Distance(x, z, seed) > WaterBody.MAX_EROSION_RANGE) return false;
                level = _level[seed];
                body = _body[seed];
                return true;
            }

            /// <summary>Metres from a sample to its nearest crossing; only for samples Nearest finds one for.</summary>
            internal float Metres(int x, int z) => Distance(x, z, _seed[z * _side + x]);

            /// <summary>Metres to the waterline at every sample, below 0 below the surface, averaged twice over SMOOTH_RADIUS.</summary>
            internal float[] SignedDistances(bool[] under)
            {
                var distances = new float[_side * _side];
                for (var z = 0; z < _side; z++)
                    for (var x = 0; x < _side; x++)
                    {
                        var i = z * _side + x;
                        var distance = _seed[i] < 0 ? FAR : Mathf.Min(Distance(x, z, _seed[i]), FAR);
                        distances[i] = under[i] ? -distance : distance;
                    }
                return Average(Average(distances, _side, SMOOTH_RADIUS), _side, SMOOTH_RADIUS);
            }

            /// <summary>
            /// A field's value at the waterline nearest to every sample, or none where that is far, averaged like the distances.
            /// <paramref name="inWater"/> is for fields that only mean something under water: it reads them on that side of the line.
            /// </summary>
            internal float[] AtShore(float[] field, float none, bool inWater = false)
            {
                var nearest = new float[_side * _side];
                for (var z = 0; z < _side; z++)
                    for (var x = 0; x < _side; x++)
                    {
                        var seed = _seed[z * _side + x];
                        nearest[z * _side + x] = seed < 0 || Distance(x, z, seed) > FAR ? none : field[inWater ? _wet[seed] : _z[seed] * _side + _x[seed]];
                    }
                return Average(Average(nearest, _side, SMOOTH_RADIUS), _side, SMOOTH_RADIUS);
            }

            private float Distance(int x, int z, int seed) => Mathf.Sqrt(SquaredDistance(x, z, seed));

            private void Cross(float[] ground, float[] level, int[] owner, bool[] wet, int x, int z, int a, int b, bool alongX)
            {
                int inWater = wet[a] ? a : b, onLand = wet[a] ? b : a;
                var surface = level[inWater];
                if (ground[onLand] < surface) return;
                var share = (surface - ground[inWater]) / (ground[onLand] - ground[inWater]);
                var fraction = wet[a] ? share : 1f - share;   // from a to b
                var seed = _x.Count;
                _x.Add(x);
                _z.Add(z);
                _fx.Add(alongX ? fraction : 0f);
                _fz.Add(alongX ? 0f : fraction);
                _level.Add(surface);
                _body.Add(owner[inWater]);
                _wet.Add(inWater);
                Offer(a, x, z, seed);
                Offer(b, alongX ? x + 1 : x, alongX ? z : z + 1, seed);
            }

            private void Take(int x, int z, int dx, int dz)
            {
                int nx = x + dx, nz = z + dz;
                if (nx < 0 || nz < 0 || nx >= _side || nz >= _side) return;
                var seed = _seed[nz * _side + nx];
                if (seed >= 0) Offer(z * _side + x, x, z, seed);
            }

            private void Offer(int i, int x, int z, int seed)
            {
                var current = _seed[i];
                if (current == seed) return;
                if (current < 0 || SquaredDistance(x, z, seed) < SquaredDistance(x, z, current)) _seed[i] = seed;
            }

            private float SquaredDistance(int x, int z, int seed)
            {
                float dx = _x[seed] - x + _fx[seed], dz = _z[seed] - z + _fz[seed];
                return dx * dx + dz * dz;
            }
        }

        // Averages every cut sample with the ground within ROUND_RADIUS, so banks meet the beach and the hill
        // in curves instead of creases. Uncut samples keep their height.
        private static float[] RoundOff(float[] rise, float[] shaped, bool[] under, int side)
        {
            var rounded = (float[])shaped.Clone();
            for (var i = 0; i < shaped.Length; i++)
            {
                if (shaped[i] >= rise[i]) continue;
                var sum = 0f;
                var samples = 0;
                for (var dz = -ROUND_RADIUS; dz <= ROUND_RADIUS; dz++)
                    for (var dx = -ROUND_RADIUS; dx <= ROUND_RADIUS; dx++)
                    {
                        var other = i + dz * side + dx;
                        if (rise[other] < 0f) continue;   // too far from the water to have been measured
                        sum += under[other] == under[i] ? shaped[other] : -shaped[other];
                        samples++;
                    }
                // Never past the ground as it was, nor through the water surface.
                rounded[i] = Mathf.Clamp(sum / samples, 0.5f * shaped[i], rise[i]);
            }
            return rounded;
        }

        // Mean over the square of radius metres around each sample. Each mean adds the same samples in the same order wherever
        // the tile sits, so neighbouring tiles get identical values.
        private static float[] Average(float[] field, int side, int radius)
        {
            var rows = new float[field.Length];
            var mean = new float[field.Length];
            for (var z = 0; z < side; z++)
                for (var x = 0; x < side; x++)
                {
                    var sum = 0f;
                    for (var d = -radius; d <= radius; d++) sum += field[z * side + Math.Clamp(x + d, 0, side - 1)];
                    rows[z * side + x] = sum;
                }
            var width = 2 * radius + 1;
            for (var z = 0; z < side; z++)
                for (var x = 0; x < side; x++)
                {
                    var sum = 0f;
                    for (var d = -radius; d <= radius; d++) sum += rows[Math.Clamp(z + d, 0, side - 1) * side + x];
                    mean[z * side + x] = sum / (width * width);
                }
            return mean;
        }

        // The share of water in the square of EXPOSURE_RADIUS metres around each sample.
        private static float[] OpenWater(bool[] wet, int side)
        {
            var sums = new int[(side + 1) * (side + 1)];
            for (var z = 0; z < side; z++)
            {
                var row = 0;
                for (var x = 0; x < side; x++)
                {
                    if (wet[z * side + x]) row++;
                    sums[(z + 1) * (side + 1) + x + 1] = sums[z * (side + 1) + x + 1] + row;
                }
            }
            var open = new float[side * side];
            const float AREA = (2 * EXPOSURE_RADIUS + 1) * (2 * EXPOSURE_RADIUS + 1);
            for (var z = 0; z < side; z++)
                for (var x = 0; x < side; x++)
                {
                    int x0 = Math.Max(x - EXPOSURE_RADIUS, 0), x1 = Math.Min(x + EXPOSURE_RADIUS + 1, side);
                    int z0 = Math.Max(z - EXPOSURE_RADIUS, 0), z1 = Math.Min(z + EXPOSURE_RADIUS + 1, side);
                    open[z * side + x] = (sums[z1 * (side + 1) + x1] - sums[z0 * (side + 1) + x1] - sums[z1 * (side + 1) + x0] + sums[z0 * (side + 1) + x0]) / AREA;
                }
            return open;
        }

        private static float Soil(float[] ground, int side, int x, int z)
        {
            var i = z * side + x;
            var gx = (ground[i + SLOPE_RADIUS] - ground[i - SLOPE_RADIUS]) / (2f * SLOPE_RADIUS);
            var gz = (ground[i + SLOPE_RADIUS * side] - ground[i - SLOPE_RADIUS * side]) / (2f * SLOPE_RADIUS);
            return 1f - SmoothStep(SOIL_DEGREES, ROCK_DEGREES, Mathf.Atan(Mathf.Sqrt(gx * gx + gz * gz)) * Mathf.Rad2Deg);
        }

        // WANDER_MIN .. 1, from two sizes of noise.
        private static float Wander(int x, int z, float metres, float fineMetres, uint seed)
            => Mathf.Lerp(WANDER_MIN, 1f, 0.7f * Noise(x / metres, z / metres, seed) + 0.3f * Noise(x / fineMetres, z / fineMetres, seed + 1u));

        // The smaller of two lengths, rounded off where they are close.
        private static float SoftMin(float a, float b)
        {
            if (a <= 0f || b <= 0f) return 0f;
            float a2 = a * a, b2 = b * b;
            return a * b / Mathf.Sqrt(Mathf.Sqrt(a2 * a2 + b2 * b2));
        }

        private static float SmoothStep(float a, float b, float x)
        {
            var t = Mathf.Clamp01((x - a) / (b - a));
            return t * t * (3f - 2f * t);
        }

        private static float Noise(float x, float z, uint seed) => TerrainTileDetail.Noise(x, z, seed);
    }
}
