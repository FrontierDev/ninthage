using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// Works out a road's course from its nodes and the ground. Between two nodes it searches for the cheapest road in which the
    /// road's height is chosen apart from the ground's and every metre pays for its length, its grade, its turns and the earth to be
    /// cut and filled to meet the ground. A hairpin therefore appears on its own where the road must climb faster than its grade
    /// allows: a turn can only be made on a level platform cut into the slope. The line found is then rounded, given a profile whose
    /// grade stays within the road's limit, and written to <see cref="Road.Course"/> as points <see cref="SPACING"/> apart.
    /// </summary>
    internal static class RoadRouter
    {
        /// <summary>The ground's world Y at a world X and Z; false where there is none. <see cref="WaterGround.Height"/> fits.</summary>
        internal delegate bool GroundHeight(float x, float z, out float height);

        internal const float SPACING = 2f;
        /// <summary>Most states one search may hold: 9 bytes each. A longer stretch between two nodes needs another node.</summary>
        internal const int MAX_STATES = 24_000_000;

        /// <summary>
        /// Set by a caller that wants to follow or stop a solve: called about every 4,000 steps of the search with a rough share 0..1 of
        /// the work, and returns true to stop. Solve then returns false with the problem "Stopped.". Reset it to null afterwards.
        /// </summary>
        internal static Func<float, bool> Progress;

        /// <summary>The problem of a solve that <see cref="Progress"/> stopped.</summary>
        internal const string STOPPED = "Stopped.";

        /// <summary>
        /// The ways found from node to node, so that a road whose one node moved only searches beside that node. They hold for one
        /// ground and one set of blocked places: clear them when either changes.
        /// </summary>
        internal sealed class Legs
        {
            private const int MAX = 2048;

            private readonly Dictionary<(Vector2, Vector2, float, float, float, float), (List<Vector3> Path, bool Crossed)> _found = new();

            internal void Clear() => _found.Clear();

            internal bool TryGet(Road road, Vector2 a, Vector2 b, out (List<Vector3> Path, bool Crossed) leg) => _found.TryGetValue(Key(road, a, b), out leg);

            internal void Add(Road road, Vector2 a, Vector2 b, List<Vector3> path, bool crossed)
            {
                if (_found.Count >= MAX) _found.Clear();
                _found[Key(road, a, b)] = (path, crossed);
            }

            // Everything of a road that the search looks at.
            private static (Vector2, Vector2, float, float, float, float) Key(Road road, Vector2 a, Vector2 b) => (a, b, road.Width, road.MaxGrade, road.PreferredGrade, road.MinRadius);
        }

        private const int HEADINGS = 16;
        private const float OFFSET_STEP = 0.2f;     // metres between the road heights tried at one place
        private const int OFFSET_LEVELS = 25;         // either side of the ground: 5 m
        private const float MAX_CUT = 7f;             // deepest cut face or fill face the search accepts, in metres
        private const float GRADE_COST = 0.5f, TURN_COST = 10f, EARTH_COST = 0.1f, BATTER_COST = 0.357f;
        private const int MAX_RETRIES = 4;
        private const float HEURISTIC_WEIGHT = 3f;   // above 1 the search is much faster and the road a little dearer than the cheapest
        private const float RADIUS_SLACK = 0.9f;
        private const float CELL_SHARE = 0.375f;
        private const float SEA_MARGIN = 1f;          // ground this near the sea is water
        private const float MIN_CORRIDOR = 150f;
        private const int SMOOTH_PASSES = 40;        // pairs of passes that even out the line
        private const float SMOOTH_METRES = 3f;       // the search sees the ground blurred over about this far

        private static readonly int[] DX = { 1, 2, 1, 1, 0, -1, -1, -2, -1, -2, -1, -1, 0, 1, 1, 2 };
        private static readonly int[] DZ = { 0, 1, 1, 2, 1, 2, 1, 1, 0, -1, -1, -2, -1, -2, -1, -1 };

        private static readonly float[] ANGLE = MakeAngles();

        private static float[] MakeAngles()
        {
            var angles = new float[HEADINGS];
            for (var i = 0; i < HEADINGS; i++) angles[i] = Mathf.Atan2(DZ[i], DX[i]);
            return angles;
        }

        private static float Wrap(float angle)
        {
            while (angle > Mathf.PI) angle -= 2f * Mathf.PI;
            while (angle < -Mathf.PI) angle += 2f * Mathf.PI;
            return angle;
        }

        /// <summary>
        /// Works out <see cref="Road.Course"/> from <see cref="Road.Nodes"/>. <paramref name="sea"/> is the world Y of the sea, or NaN;
        /// <paramref name="blocked"/> (may be null) says where a road cannot go, given x = X and y = Z. Returns false with a
        /// sentence in <paramref name="problem"/>, and leaves the course as it was, when no road can be found; a true result may
        /// still carry a sentence about a grade that could not be kept. <paramref name="legs"/> (may be null) gives the ways already found and takes the new ones.
        /// </summary>
        internal static bool Solve(Road road, GroundHeight ground, float sea, Func<Vector2, bool> blocked, out string problem, Legs legs = null)
        {
            problem = null;
            var raw = new List<Vector3>();   // x, road height, z
            var crossed = false;
            for (var i = 0; i + 1 < road.Nodes.Count; i++)
            {
                Vector2 a = road.Nodes[i].Position, b = road.Nodes[i + 1].Position;
                if (legs == null || !legs.TryGet(road, a, b, out var leg))
                {
                    leg.Path = new List<Vector3>();
                    if (!Segment(road, a, b, ground, sea, blocked, leg.Path, out problem, out leg.Crossed)) return false;
                    legs?.Add(road, a, b, leg.Path, leg.Crossed);
                }
                for (var k = raw.Count > 0 ? 1 : 0; k < leg.Path.Count; k++) raw.Add(leg.Path[k]);   // the first point is already there
                crossed |= leg.Crossed;
            }
            road.Course = Fit(road, raw, ground, out problem);
            if (crossed && problem == null) problem = "The road passes over itself where it climbs. Add a node to steer it, or allow a steeper grade; a bridge would be needed.";
            return true;
        }

        private enum Result { Found, NoRoad, TooLarge, Unusable, Stopped }

        // Puts the road from a to b into raw. The search starts in a narrow strip
        // along the straight line and widens it, since a steep face needs long legs to the side.
        private static bool Segment(Road road, Vector2 a, Vector2 b, GroundHeight ground, float sea, Func<Vector2, bool> blocked, List<Vector3> raw, out string problem, out bool crossed)
        {
            crossed = false;
            var length = Vector2.Distance(a, b);
            // Cells are half the turn radius, and wider for long stretches so that the window stays searchable: turns come out no tighter, only wider.
            var cell = Mathf.Clamp(Mathf.Max(road.MinRadius * CELL_SHARE, length / 200f), 3f, 8f);
            var widest = false;
            for (var share = 0.25f; share <= 1f; share *= 2f)
            {
                // A road that climbs by hairpins can find it cheap to pass over its own lower leg. Where it does, the cells of the later pass
                // are ruled out and it searches again.
                var avoid = new HashSet<int>();
                Result result;
                List<Vector3> path;
                HashSet<int> crossings;
                for (var retry = 0; ; retry++)
                {
                    result = Search(road, a, b, cell, Mathf.Max(MIN_CORRIDOR, share * length), ground, sea, blocked, avoid, out path, out crossings, out problem);
                    if (result != Result.Found || crossings.Count == 0 || retry == MAX_RETRIES) break;
                    avoid.UnionWith(crossings);
                }
                if (result == Result.Found)
                {
                    crossed = crossings.Count > 0;
                    raw.AddRange(path);
                    return true;
                }
                if (result == Result.Unusable || result == Result.Stopped) return false;
                if (result == Result.TooLarge)
                {
                    if (share > 0.25f) break;
                    return false;   // not even the narrowest strip fits
                }
                widest = share >= 1f;
            }
            problem = $"No road within the grade limit of {road.MaxGrade * 100f:0}% and the turn radius of {road.MinRadius:0} m could be found from ({a.x:0}, {a.y:0}) to ({b.x:0}, {b.y:0})"
                + (widest ? "" : ", in the widest strip that can be searched") + ". Move a node, add one between them, or allow a steeper grade.";
            return false;
        }

        // The cheapest road from a to b within a strip of this half-width around the straight line.
        private static Result Search(Road road, Vector2 a, Vector2 b, float cell, float corridor, GroundHeight ground, float sea, Func<Vector2, bool> blocked,
            HashSet<int> avoid, out List<Vector3> path, out HashSet<int> crossings, out string problem)
        {
            path = null;
            crossings = null;
            problem = null;
            var low = new Vector2(Mathf.Min(a.x, b.x) - corridor, Mathf.Min(a.y, b.y) - corridor);
            var high = new Vector2(Mathf.Max(a.x, b.x) + corridor, Mathf.Max(a.y, b.y) + corridor);
            int nx = Mathf.CeilToInt((high.x - low.x) / cell), nz = Mathf.CeilToInt((high.y - low.y) / cell);

            // The ground at every cell centre, and which cells the road may use: those within the corridor, on land, clear of what is blocked.
            var height = new float[nx * nz];
            var usable = new bool[nx * nz];
            var ab = b - a;
            var abLength = Mathf.Max(ab.sqrMagnitude, 1e-6f);
            for (var z = 0; z < nz; z++)
                for (var x = 0; x < nx; x++)
                {
                    var p = new Vector2(low.x + (x + 0.5f) * cell, low.y + (z + 0.5f) * cell);
                    var t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / abLength);
                    if (Vector2.Distance(p, a + ab * t) > corridor) continue;
                    if (!ground(p.x, p.y, out var h)) continue;
                    height[z * nx + x] = h;
                    usable[z * nx + x] = !(h <= sea + SEA_MARGIN) && (blocked == null || !blocked(p));
                }
            Blur(height, usable, nx, nz, Mathf.Max(1, Mathf.RoundToInt(SMOOTH_METRES / cell)));

            int Cell(Vector2 p) => Mathf.Clamp(Mathf.FloorToInt((p.y - low.y) / cell), 0, nz - 1) * nx + Mathf.Clamp(Mathf.FloorToInt((p.x - low.x) / cell), 0, nx - 1);
            int start = Cell(a), goal = Cell(b);
            if (!usable[start] || !usable[goal])
            {
                problem = $"A node at ({(usable[start] ? b : a).x:0}, {(usable[start] ? b : a).y:0}) is in water, blocked, or off the exported ground.";
                return Result.Unusable;
            }

            foreach (var ruledOut in avoid)
                if (ruledOut != start && ruledOut != goal) usable[ruledOut] = false;

            var compact = new int[nx * nz];
            var cellX = new List<int>();
            var cellZ = new List<int>();
            for (var i = 0; i < compact.Length; i++)
            {
                compact[i] = usable[i] ? cellX.Count : -1;
                if (!usable[i]) continue;
                cellX.Add(i % nx);
                cellZ.Add(i / nx);
            }
            const int LEVELS = 2 * OFFSET_LEVELS + 1;
            var states = (long)cellX.Count * HEADINGS * LEVELS;
            if (states > MAX_STATES)
            {
                problem = $"Nodes at ({a.x:0}, {a.y:0}) and ({b.x:0}, {b.y:0}) are too far apart to search in one go. Add a node between them.";
                return Result.TooLarge;
            }
            var dist = new float[states];
            var prev = new int[states];
            var closed = new bool[states];
            Array.Fill(dist, float.PositiveInfinity);
            Array.Fill(prev, -1);

            var width = road.Width;
            var goalX = goal % nx; var goalZ = goal / nx;
            float Heuristic(int x, int z) => HEURISTIC_WEIGHT * Mathf.Sqrt((x - goalX) * (x - goalX) + (z - goalZ) * (z - goalZ)) * cell;
            var heap = new Heap();
            int Id(int c, int h, int o) => (c * HEADINGS + h) * LEVELS + o + OFFSET_LEVELS;
            int sx = start % nx, sz = start / nx;
            for (var h = 0; h < HEADINGS; h++)
            {
                var s = Id(compact[start], h, 0);
                dist[s] = 0f;
                heap.Push(Heuristic(sx, sz), s);
            }

            var end = -1;
            var popped = 0;
            while (heap.Count > 0)
            {
                heap.Pop(out var key, out var s);
                if ((++popped & 4095) == 0 && Progress != null && Progress(Mathf.Min(1f, popped / 8_000_000f)))
                {
                    problem = STOPPED;
                    return Result.Stopped;
                }
                var o = s % LEVELS - OFFSET_LEVELS;
                var r = s / LEVELS;
                var h = r % HEADINGS;
                var c = r / HEADINGS;
                int x = cellX[c], z = cellZ[c];
                var d = dist[s];
                if (closed[s]) continue;   // an older, dearer entry: each state is expanded once
                closed[s] = true;
                if (z * nx + x == goal && Mathf.Abs(o) <= OFFSET_LEVELS) { end = s; break; }
                for (var turn = -2; turn <= 2; turn++)
                {
                    var nh = (h + turn + HEADINGS) % HEADINGS;
                    int tx = x + DX[nh], tz = z + DZ[nh];
                    if (tx < 1 || tz < 1 || tx >= nx - 1 || tz >= nz - 1) continue;
                    var target = compact[tz * nx + tx];
                    if (target < 0) continue;
                    var run = Mathf.Sqrt(DX[nh] * DX[nh] + DZ[nh] * DZ[nh]);
                    var metres = run * cell;
                    // A turn must not be tighter than the road's radius: a step of this length that turns by this angle has this radius.
                    if (turn != 0 && metres < 2f * RADIUS_SLACK * road.MinRadius * Mathf.Sin(0.5f * Mathf.Abs(Wrap(ANGLE[nh] - ANGLE[h])))) continue;
                    float ux = DX[nh] / run, uz = DZ[nh] / run;
                    var g0 = height[z * nx + x];
                    var g1 = height[tz * nx + tx];
                    // How steeply the ground falls across the road at the middle of the step.
                    int mx = (x + tx) / 2, mz = (z + tz) / 2;
                    var slopeX = (height[mz * nx + mx + 1] - height[mz * nx + mx - 1]) / (2f * cell);
                    var slopeZ = (height[(mz + 1) * nx + mx] - height[(mz - 1) * nx + mx]) / (2f * cell);
                    var across = Mathf.Abs(-slopeX * uz + slopeZ * ux);
                    var most = (int)Mathf.Floor(road.MaxGrade * metres / OFFSET_STEP);
                    for (var climb = -most; climb <= most; climb++)
                    {
                        // The road rises by climb steps; so does the ground by g1 - g0, which changes how far the road is above it.
                        var offset = Mathf.RoundToInt((o * OFFSET_STEP + climb * OFFSET_STEP - (g1 - g0)) / OFFSET_STEP);
                        if (offset < -OFFSET_LEVELS || offset > OFFSET_LEVELS) continue;
                        var above = offset * OFFSET_STEP;
                        var face = Mathf.Abs(above) + across * width * 0.5f;   // height of the cut face or fill face at the edge of the road
                        if (face > MAX_CUT) continue;
                        var grade = Mathf.Abs(climb * OFFSET_STEP) / metres;
                        var earth = width * Mathf.Abs(above) + across * width * width * 0.25f + BATTER_COST * face * face;
                        var cost = metres * (1f + GRADE_COST * (grade / road.PreferredGrade) * (grade / road.PreferredGrade))
                            + EARTH_COST * earth * run + TURN_COST * turn * turn * cell;
                        var next = Id(target, nh, offset);
                        var total = d + cost;
                        if (total >= dist[next]) continue;
                        dist[next] = total;
                        prev[next] = s;
                        heap.Push(total + Heuristic(tx, tz), next);
                    }
                }
            }
            if (end < 0) return Result.NoRoad;

            path = new List<Vector3>();
            for (var s = end; s >= 0; s = prev[s])
            {
                var o = s % LEVELS - OFFSET_LEVELS;
                var c = s / LEVELS / HEADINGS;
                int x = cellX[c], z = cellZ[c];
                path.Add(new Vector3(low.x + (x + 0.5f) * cell, height[z * nx + x] + o * OFFSET_STEP, low.y + (z + 0.5f) * cell));
            }
            path.Reverse();
            crossings = Crossings(path, cell, Mathf.Max(road.Width * 1.5f, cell * 1.5f), low, nx, nz);
            // The road starts and ends exactly on its nodes, at the true ground.
            ground(a.x, a.y, out var ha);
            ground(b.x, b.y, out var hb);
            path[0] = new Vector3(a.x, ha, a.y);
            path[path.Count - 1] = new Vector3(b.x, hb, b.y);
            return Result.Found;
        }

        // The cells (as indices into the window) of every pass of the road that comes within `clear` metres, in plan, of an earlier
        // part of it more than a few cells back along it, and the cells around them. Empty when the road never crosses itself.
        private static HashSet<int> Crossings(List<Vector3> path, float cell, float clear, Vector2 low, int nx, int nz)
        {
            var found = new HashSet<int>();
            var arc = new float[path.Count];
            for (var i = 1; i < path.Count; i++) arc[i] = arc[i - 1] + Distance(path[i], path[i - 1]);
            for (var j = 1; j < path.Count; j++)
                for (var i = 0; i < j && arc[j] - arc[i] > 8f * cell; i++)
                {
                    if (Distance(path[i], path[j]) >= clear) continue;
                    int cx = Mathf.FloorToInt((path[j].x - low.x) / cell), cz = Mathf.FloorToInt((path[j].z - low.y) / cell);
                    for (var dz = -1; dz <= 1; dz++)
                        for (var dx = -1; dx <= 1; dx++)
                            if (cx + dx >= 0 && cz + dz >= 0 && cx + dx < nx && cz + dz < nz) found.Add((cz + dz) * nx + cx + dx);
                    break;
                }
            return found;
        }

        // Smooths the heights of usable cells by `rounds` passes of a 3 x 3 average over usable neighbours.
        private static void Blur(float[] height, bool[] usable, int nx, int nz, int rounds)
        {
            var copy = new float[height.Length];
            for (var round = 0; round < rounds; round++)
            {
                Array.Copy(height, copy, height.Length);
                for (var z = 1; z < nz - 1; z++)
                    for (var x = 1; x < nx - 1; x++)
                    {
                        var i = z * nx + x;
                        if (!usable[i]) continue;
                        float sum = 0f; var count = 0;
                        for (var dz = -1; dz <= 1; dz++)
                            for (var dx = -1; dx <= 1; dx++)
                            {
                                var j = i + dz * nx + dx;
                                if (!usable[j]) continue;
                                sum += copy[j];
                                count++;
                            }
                        height[i] = sum / count;
                    }
            }
        }

        // Rounds the line found, gives it a profile within the grade limit and cuts it into points SPACING apart.
        private static List<RoadPoint> Fit(Road road, List<Vector3> raw, GroundHeight ground, out string problem)
        {
            problem = null;
            // 1. Cut the corners twice, keeping the ends and the height of each point.
            var line = raw;
            for (var pass = 0; pass < 2; pass++)
            {
                var cut = new List<Vector3> { line[0] };
                for (var i = 0; i + 1 < line.Count; i++)
                {
                    cut.Add(Vector3.Lerp(line[i], line[i + 1], 0.25f));
                    cut.Add(Vector3.Lerp(line[i], line[i + 1], 0.75f));
                }
                cut.Add(line[line.Count - 1]);
                line = cut;
            }
            // 2. Points SPACING apart along it.
            var points = new List<Vector3> { line[0] };
            var carried = 0f;
            for (var i = 0; i + 1 < line.Count; i++)
            {
                var segment = Distance(line[i], line[i + 1]);
                while (carried + SPACING <= segment)
                {
                    carried += SPACING;
                    points.Add(Vector3.Lerp(line[i], line[i + 1], carried / segment));
                }
                carried -= segment;
            }
            points.Add(line[line.Count - 1]);
            var n = points.Count;
            var x = new float[n]; var z = new float[n]; var y = new float[n];
            for (var i = 0; i < n; i++) { x[i] = points[i].x; y[i] = points[i].y; z[i] = points[i].z; }

            // Nodes are held where the author put them.
            var held = new bool[n];
            held[0] = held[n - 1] = true;
            foreach (var node in road.Nodes)
            {
                var near = 0; var best = float.MaxValue;
                for (var i = 0; i < n; i++)
                {
                    var d = (x[i] - node.Position.x) * (x[i] - node.Position.x) + (z[i] - node.Position.y) * (z[i] - node.Position.y);
                    if (d < best) { best = d; near = i; }
                }
                held[near] = true;
                x[near] = node.Position.x;
                z[near] = node.Position.y;
            }

            // 3. Even out the line. Alternating a pull towards the neighbours with a smaller push back (Taubin smoothing) removes kinks
            // without shrinking the turns, so a hairpin keeps the radius the search gave it.
            var nextX = new float[n]; var nextZ = new float[n];
            for (var pass = 0; pass < 2 * SMOOTH_PASSES; pass++)
            {
                var pull = pass % 2 == 0 ? 0.5f : -0.53f;
                Array.Copy(x, nextX, n);
                Array.Copy(z, nextZ, n);
                for (var i = 1; i + 1 < n; i++)
                {
                    if (held[i]) continue;
                    nextX[i] = x[i] + pull * ((x[i - 1] + x[i + 1]) * 0.5f - x[i]);
                    nextZ[i] = z[i] + pull * ((z[i - 1] + z[i + 1]) * 0.5f - z[i]);
                }
                Array.Copy(nextX, x, n);
                Array.Copy(nextZ, z, n);
            }

            // 4. The profile: smooth it, then keep every step within the grade limit, from both ends in turn. The ends stay on the ground.
            ground(x[0], z[0], out y[0]);
            ground(x[n - 1], z[n - 1], out y[n - 1]);
            for (var i = 0; i < n; i++)
                if (held[i] && i != 0 && i != n - 1 && ground(x[i], z[i], out var at)) y[i] = at;
            var rise = road.MaxGrade * SPACING * 0.98f;
            var level = new float[n];
            for (var round = 0; round < 8; round++)
            {
                for (var pass = 0; pass < 10; pass++)
                {
                    Array.Copy(y, level, n);
                    for (var i = 1; i + 1 < n; i++)
                        if (!held[i]) y[i] = level[i] + 0.25f * ((level[i - 1] + level[i + 1]) * 0.5f - level[i]);
                }
                for (var i = 1; i < n; i++) y[i] = Mathf.Clamp(y[i], y[i - 1] - rise, y[i - 1] + rise);
                for (var i = n - 2; i >= 0; i--) y[i] = Mathf.Clamp(y[i], y[i + 1] - rise, y[i + 1] + rise);
            }
            ground(x[0], z[0], out var start);
            if (Mathf.Abs(y[0] - start) > 0.5f) problem = "The grade limit could not be kept at the start of the road. Add a node, or allow a steeper grade.";
            for (var i = 1; i < n; i++)
                if (Mathf.Abs(y[i] - y[i - 1]) > road.MaxGrade * SPACING * 1.05f) { problem = "The grade limit could not be kept along the whole road. Add a node, or allow a steeper grade."; break; }

            // 5. The course.
            var course = new List<RoadPoint>(n);
            var turned = new float[n];   // signed: positive turns left
            for (var i = 1; i + 1 < n; i++)
            {
                float ax = x[i] - x[i - 1], az = z[i] - z[i - 1], bx = x[i + 1] - x[i], bz = z[i + 1] - z[i];
                turned[i] = Mathf.Atan2(ax * bz - az * bx, ax * bx + az * bz);
            }
            const int WINDOW = 10;   // 20 m either side of a point
            for (var i = 0; i < n; i++)
            {
                float curve = 0f, total = 0f;
                if (i > 0 && i + 1 < n)
                {
                    curve = Curvature(x[i - 1], z[i - 1], x[i], z[i], x[i + 1], z[i + 1], out _, out _);
                    for (var k = Mathf.Max(1, i - WINDOW); k <= Mathf.Min(n - 2, i + WINDOW); k++) total += turned[k];
                    total = Mathf.Abs(total);   // the turning that is left once an S-bend has cancelled itself
                }
                var grade = i + 1 < n ? (y[i + 1] - y[i]) / SPACING : (y[i] - y[i - 1]) / SPACING;
                course.Add(new RoadPoint
                {
                    Position = new Vector2(x[i], z[i]), Level = y[i], HalfWidth = road.Width * 0.5f, Curve = curve, Grade = grade,
                    Hairpin = Mathf.Clamp01((total - Mathf.PI / 3f) / (Mathf.PI / 3f))   // 60 degrees of net turning in 40 m is a bend, 120 a hairpin
                });
            }
            return course;
        }

        // Signed curvature of the circle through three points (positive turns left, seen from above), and the vector from the middle point to the circle's centre.
        private static float Curvature(float ax, float az, float bx, float bz, float cx, float cz, out float towardsX, out float towardsZ)
        {
            float abx = bx - ax, abz = bz - az, bcx = cx - bx, bcz = cz - bz, acx = cx - ax, acz = cz - az;
            var cross = abx * bcz - abz * bcx;
            var lengths = Mathf.Sqrt(abx * abx + abz * abz) * Mathf.Sqrt(bcx * bcx + bcz * bcz) * Mathf.Sqrt(acx * acx + acz * acz);
            // Towards the centre: the sum of the two unit directions from b to its neighbours, which points inside the bend.
            var toAX = -abx / Mathf.Max(1e-6f, Mathf.Sqrt(abx * abx + abz * abz));
            var toAZ = -abz / Mathf.Max(1e-6f, Mathf.Sqrt(abx * abx + abz * abz));
            var toCX = bcx / Mathf.Max(1e-6f, Mathf.Sqrt(bcx * bcx + bcz * bcz));
            var toCZ = bcz / Mathf.Max(1e-6f, Mathf.Sqrt(bcx * bcx + bcz * bcz));
            towardsX = toAX + toCX;
            towardsZ = toAZ + toCZ;
            return lengths < 1e-9f ? 0f : 2f * cross / lengths;
        }

        private static float Distance(Vector3 a, Vector3 b) => Mathf.Sqrt((a.x - b.x) * (a.x - b.x) + (a.z - b.z) * (a.z - b.z));

        // A binary min-heap of (key, state).
        private sealed class Heap
        {
            private float[] _keys = new float[1024];
            private int[] _values = new int[1024];
            internal int Count { get; private set; }

            internal void Push(float key, int value)
            {
                if (Count == _keys.Length)
                {
                    Array.Resize(ref _keys, Count * 2);
                    Array.Resize(ref _values, Count * 2);
                }
                var i = Count++;
                while (i > 0)
                {
                    var parent = (i - 1) / 2;
                    if (_keys[parent] <= key) break;
                    _keys[i] = _keys[parent];
                    _values[i] = _values[parent];
                    i = parent;
                }
                _keys[i] = key;
                _values[i] = value;
            }

            internal void Pop(out float key, out int value)
            {
                key = _keys[0];
                value = _values[0];
                var lastKey = _keys[--Count];
                var lastValue = _values[Count];
                var i = 0;
                while (true)
                {
                    var child = 2 * i + 1;
                    if (child >= Count) break;
                    if (child + 1 < Count && _keys[child + 1] < _keys[child]) child++;
                    if (_keys[child] >= lastKey) break;
                    _keys[i] = _keys[child];
                    _values[i] = _values[child];
                    i = child;
                }
                _keys[i] = lastKey;
                _values[i] = lastValue;
            }
        }
    }
}
