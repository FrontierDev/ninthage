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

        /// <summary>Raise this with every change to how courses are worked out: the Roads tab then works out the saved ones again.</summary>
        internal const int VERSION = 1;
        internal const float SPACING = 1f;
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

            private readonly Dictionary<(Vector2, Vector2, int, int, float, float, float, float), (List<Vector3> Path, bool Crossed)> _found = new();

            internal void Clear() => _found.Clear();

            internal bool TryGet(Road road, Vector2 a, Vector2 b, int from, int to, out (List<Vector3> Path, bool Crossed) leg) => _found.TryGetValue(Key(road, a, b, from, to), out leg);

            internal void Add(Road road, Vector2 a, Vector2 b, int from, int to, List<Vector3> path, bool crossed)
            {
                if (_found.Count >= MAX) _found.Clear();
                _found[Key(road, a, b, from, to)] = (path, crossed);
            }

            // Everything of a road that the search looks at.
            private static (Vector2, Vector2, int, int, float, float, float, float) Key(Road road, Vector2 a, Vector2 b, int from, int to)
                => (a, b, from, to, road.Width, road.MaxGrade, road.PreferredGrade, road.MinRadius);
        }

        private const int HEADINGS = 16;
        private const float OFFSET_STEP = 0.2f;     // metres between the road heights tried at one place
        private const int OFFSET_LEVELS = 25;         // either side of the ground: 5 m
        private const float MAX_CUT = 7f;             // deepest cut face or fill face the search accepts, in metres
        private const float GRADE_COST = 0.5f, TURN_COST = 10f, BATTER_COST = 0.357f, DEEP_COST = 6f;
        private const int MAX_RETRIES = 4;
        private const float HEURISTIC_WEIGHT = 3f;   // above 1 the search is much faster and the road a little dearer than the cheapest
        private const float RADIUS_SLACK = 0.9f;
        private const float CELL_SHARE = 0.375f;
        private const float SEA_MARGIN = 1f;          // ground this near the sea is water
        private const float MIN_CORRIDOR = 150f;
        private const float FOLLOW_METRES = 8f;      // the line leaves out bends of the search's that are shorter than about this, or than the turn radius
        private const float NODE_METRES = 1.5f;       // how closely it keeps to a node, where the turn radius allows
        private const float PROFILE_METRES = 12f;     // the same as FOLLOW_METRES for the road's height
        private const float POLISH_METRES = 2.5f;     // and for the last evening out
        private const int OPEN_ROUNDS = 40, OPEN_STEPS = 12;   // rounds of opening bends that are too tight, and steps in each
        private const float OPEN_RADIUS = 1.25f;     // of the turn radius: what they are opened to, since evening out tightens them a little
        private const float WANDER_CLEAR = 12f;       // metres from a node over which wandering fades in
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
                // The road goes through a node the way a line drawn through it and its neighbours would, so it leaves as it arrived.
                int from = Through(road, i), to = Through(road, i + 1);
                if (legs == null || !legs.TryGet(road, a, b, from, to, out var leg))
                {
                    leg.Path = new List<Vector3>();
                    if (!Segment(road, a, b, from, to, ground, sea, blocked, leg.Path, out problem, out leg.Crossed)) return false;
                    legs?.Add(road, a, b, from, to, leg.Path, leg.Crossed);
                }
                for (var k = raw.Count > 0 ? 1 : 0; k < leg.Path.Count; k++) raw.Add(leg.Path[k]);   // the first point is already there
                crossed |= leg.Crossed;
            }
            road.Course = Fit(road, raw, ground, out problem);
            road.Solver = VERSION;
            if (crossed && problem == null) problem = "The road passes over itself where it climbs. Add a node to steer it, or allow a steeper grade; a bridge would be needed.";
            return true;
        }

        // The heading (an index of ANGLE) in which the road goes through a node, or -1 at its ends, where it is free.
        private static int Through(Road road, int node)
        {
            if (node == 0 || node == road.Nodes.Count - 1) return -1;
            Vector2 before = road.Nodes[node].Position - road.Nodes[node - 1].Position, after = road.Nodes[node + 1].Position - road.Nodes[node].Position;
            // The nearer neighbour counts for more.
            var way = before.normalized * after.magnitude + after.normalized * before.magnitude;
            if (way.sqrMagnitude < 1e-4f * before.magnitude * after.magnitude) way = new Vector2(-before.y, before.x);   // straight back: turn left
            var angle = Mathf.Atan2(way.y, way.x);
            var best = 0;
            for (var h = 1; h < HEADINGS; h++)
                if (Mathf.Abs(Wrap(ANGLE[h] - angle)) < Mathf.Abs(Wrap(ANGLE[best] - angle))) best = h;
            return best;
        }

        // What it costs to go through a node in another heading than the one wanted.
        private static float Askew(int heading, int wanted, float cell)
        {
            if (wanted < 0) return 0f;
            var turn = Mathf.Abs(heading - wanted);
            turn = Mathf.Min(turn, HEADINGS - turn);
            return TURN_COST * turn * turn * cell;
        }

        private enum Result { Found, NoRoad, TooLarge, Unusable, Stopped }

        // What moving earth costs, and the depth of cut or fill beyond which it costs far more. Nobody dug a path: it goes up and down with the
        // land. A lord's or an empire's road was worth a cutting.
        private static (float Cost, float Deep) Digging(RoadKind kind) => kind switch
        {
            RoadKind.DirtPath => (1f, 1.6f),
            RoadKind.RuralRoad => (0.3f, 3f),
            _ => (0.12f, 5f)
        };

        // Puts the road from a to b into raw. The search starts in a narrow strip
        // along the straight line and widens it, since a steep face needs long legs to the side.
        private static bool Segment(Road road, Vector2 a, Vector2 b, int from, int to, GroundHeight ground, float sea, Func<Vector2, bool> blocked, List<Vector3> raw, out string problem, out bool crossed)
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
                    result = Search(road, a, b, from, to, cell, Mathf.Max(MIN_CORRIDOR, share * length), ground, sea, blocked, avoid, out path, out crossings, out problem);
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
        private static Result Search(Road road, Vector2 a, Vector2 b, int from, int to, float cell, float corridor, GroundHeight ground, float sea, Func<Vector2, bool> blocked,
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
            var (digging, deep) = Digging(road.Kind);
            var goalX = goal % nx; var goalZ = goal / nx;
            float Heuristic(int x, int z) => HEURISTIC_WEIGHT * Mathf.Sqrt((x - goalX) * (x - goalX) + (z - goalZ) * (z - goalZ)) * cell;
            var heap = new Heap();
            int Id(int c, int h, int o) => (c * HEADINGS + h) * LEVELS + o + OFFSET_LEVELS;
            int sx = start % nx, sz = start / nx;
            for (var h = 0; h < HEADINGS; h++)
            {
                var s = Id(compact[start], h, 0);
                dist[s] = Askew(h, from, cell);
                heap.Push(dist[s] + Heuristic(sx, sz), s);
            }

            var end = -1;
            var popped = 0;
            while (heap.Count > 0)
            {
                heap.Pop(out var key, out var s);
                if (s < 0) { end = ~s; break; }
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
                if (z * nx + x == goal)
                {
                    // Arrived, but another way in may suit the node better: it is taken when nothing cheaper is left.
                    heap.Push(d + Askew(h, to, cell), ~s);
                    continue;
                }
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
                        if (face > deep) earth += DEEP_COST * (face - deep) * (face - deep) * width;
                        var cost = metres * (1f + GRADE_COST * (grade / road.PreferredGrade) * (grade / road.PreferredGrade))
                            + digging * earth * run + TURN_COST * turn * turn * cell;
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
            // 1. The search's line as points SPACING apart, and the road's height over the ground at each.
            var wanted = new List<Vector2>();
            var above = new List<float>();
            var at = 0f;
            for (var i = 0; i + 1 < raw.Count; i++)
            {
                var segment = Distance(raw[i], raw[i + 1]);
                for (; at < segment; at += SPACING)
                {
                    var place = Vector3.Lerp(raw[i], raw[i + 1], at / segment);
                    wanted.Add(new Vector2(place.x, place.z));
                    above.Add(ground(place.x, place.z, out var under) ? place.y - under : 0f);
                }
                at -= segment;
            }
            var last = raw[raw.Count - 1];
            if (wanted.Count > 1 && Vector2.Distance(wanted[wanted.Count - 1], new Vector2(last.x, last.z)) < 0.5f * SPACING)
            {
                // The last whole step ends right before the end of the road.
                wanted.RemoveAt(wanted.Count - 1);
                above.RemoveAt(above.Count - 1);
            }
            wanted.Add(new Vector2(last.x, last.z));
            above.Add(0f);

            // Which of those points are the nodes, in order.
            var nodes = road.Nodes.Count;
            var nodeAt = new int[nodes];
            for (var k = 1; k + 1 < nodes; k++)
            {
                var best = float.MaxValue;
                for (var i = nodeAt[k - 1] + 1; i < wanted.Count - 1; i++)
                {
                    var d = (wanted[i] - road.Nodes[k].Position).sqrMagnitude;
                    if (d >= best) continue;
                    best = d;
                    nodeAt[k] = i;
                    if (d < 0.3f * SPACING * SPACING) break;   // the first pass, should the road come by twice
                }
            }
            nodeAt[nodes - 1] = wanted.Count - 1;

            // 2. The line that bends least while it keeps near those points and through the nodes: like a strip of wood held by pins,
            // it has no corners anywhere.
            var follow = Mathf.Max(FOLLOW_METRES, 1.5f * road.MinRadius) / SPACING;
            var count = wanted.Count;
            float[] x = new float[count], z = new float[count], hold = new float[count], source = new float[count];
            for (var i = 0; i < count; i++)
            {
                (x[i], z[i]) = (wanted[i].x, wanted[i].y);
                hold[i] = 1f / (follow * follow * follow * follow);
                source[i] = i;   // which wanted point each point of the line stands for
            }
            for (var k = 1; k + 1 < nodes; k++)
            {
                (x[nodeAt[k]], z[nodeAt[k]]) = (road.Nodes[k].Position.x, road.Nodes[k].Position.y);
                hold[nodeAt[k]] = Mathf.Pow(SPACING / NODE_METRES, 4f);
            }
            hold[0] = hold[count - 1] = 1e4f;
            (x, z, source) = Spread(Bend(x, hold), Bend(z, hold), source);
            // Where it still bends more tightly than the road may, it is opened up, and then evened out once more.
            Open(ref x, ref z, ref source, road, nodeAt);
            hold = new float[x.Length];
            Array.Fill(hold, Mathf.Pow(SPACING / POLISH_METRES, 4f));
            hold[0] = hold[x.Length - 1] = 1e4f;
            (x, z, source) = Spread(Bend(x, hold), Bend(z, hold), source);
            var n = x.Length;
            // Where the line passes the nodes.
            nodeAt = Passes(source, nodeAt);

            // 3. Nobody walked or built these roads with a ruler: a path wanders a little from side to side.
            var wander = Wander(road.Kind);
            if (wander > 0f)
            {
                float phase = TerrainTileDetail.Noise(3.7f, 9.1f, (uint)road.Seed) * 6.28f, other = TerrainTileDetail.Noise(11.3f, 5.9f, (uint)road.Seed) * 6.28f;
                float[] straightX = x, straightZ = z;
                x = (float[])x.Clone();
                z = (float[])z.Clone();
                var node = 0;
                for (var i = 1; i + 1 < n; i++)
                {
                    while (node + 1 < nodeAt.Length && nodeAt[node + 1] <= i) node++;
                    var clear = Mathf.Min(i - nodeAt[node], nodeAt[Mathf.Min(node + 1, nodeAt.Length - 1)] - i) * SPACING / WANDER_CLEAR;
                    var bend = Mathf.Abs(Curvature(straightX[i - 1], straightZ[i - 1], straightX[i], straightZ[i], straightX[i + 1], straightZ[i + 1])) * road.MinRadius;
                    var amount = wander * Smooth(clear) * (1f - Smooth(1.5f * bend));
                    var side = amount * (0.62f * Mathf.Sin(i * SPACING * 6.2832f / 41f + phase) + 0.38f * Mathf.Sin(i * SPACING * 6.2832f / 23f + other));
                    float ax = straightX[i + 1] - straightX[i - 1], az = straightZ[i + 1] - straightZ[i - 1], length = Mathf.Max(1e-5f, Mathf.Sqrt(ax * ax + az * az));
                    x[i] -= az / length * side;
                    z[i] += ax / length * side;
                }
            }

            (x, z, source) = Spread(x, z, source);
            n = x.Length;

            // 4. The profile. The road stands over the ground as the search had it, evened out in the same way, and then every step is
            // brought within the grade limit, from both ends in turn. The ends stay on the ground.
            var y = new float[n];
            for (var i = 0; i < n; i++) y[i] = (ground(x[i], z[i], out var under) ? under : raw[0].y) + Mathf.Lerp(above[(int)source[i]], above[Mathf.Min((int)source[i] + 1, above.Count - 1)], source[i] - (int)source[i]);
            ground(x[0], z[0], out y[0]);
            ground(x[n - 1], z[n - 1], out y[n - 1]);
            var level = new float[n];
            var profile = PROFILE_METRES / SPACING;
            Array.Fill(level, 1f / (profile * profile * profile * profile));
            level[0] = level[n - 1] = 1e4f;
            y = Bend(y, level);
            var rise = road.MaxGrade * SPACING * 0.98f;
            for (var round = 0; round < 8; round++)
            {
                for (var i = 1; i < n; i++) y[i] = Mathf.Clamp(y[i], y[i - 1] - rise, y[i - 1] + rise);
                for (var i = n - 2; i >= 0; i--) y[i] = Mathf.Clamp(y[i], y[i + 1] - rise, y[i + 1] + rise);
                if (round == 7) break;
                for (var pass = 0; pass < 12; pass++)
                {
                    Array.Copy(y, level, n);
                    for (var i = 1; i + 1 < n; i++) y[i] = level[i] + 0.5f * ((level[i - 1] + level[i + 1]) * 0.5f - level[i]);
                }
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
            const int WINDOW = 20;   // 20 m either side of a point
            for (var i = 0; i < n; i++)
            {
                float curve = 0f, total = 0f;
                if (i > 0 && i + 1 < n)
                {
                    curve = Curvature(x[i - 1], z[i - 1], x[i], z[i], x[i + 1], z[i + 1]);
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

        /// <summary>How far a road of this kind strays from the line that bends least, in metres to either side.</summary>
        private static float Wander(RoadKind kind) => kind switch { RoadKind.DirtPath => 0.8f, RoadKind.RuralRoad => 0.4f, RoadKind.AncientRoad => 0.3f, _ => 0f };

        // The values that stay near `target`, each as strongly as its `hold`, while the sum of their squared second differences is
        // least. A hold of 1 / m^4 leaves out waves shorter than about 6 m points. Solves (H + D'D) v = H t, which has five diagonals.
        private static float[] Bend(float[] target, float[] hold)
        {
            var n = target.Length;
            if (n < 4) return (float[])target.Clone();
            double[] d = new double[n], e = new double[n], f = new double[n], v = new double[n];   // the diagonal, the one next to it, the one after
            for (var i = 0; i < n; i++)
            {
                d[i] = hold[i];
                v[i] = (double)hold[i] * (target[i] - target[0]);
            }
            for (var i = 0; i + 2 < n; i++)
            {
                d[i] += 1d; d[i + 1] += 4d; d[i + 2] += 1d;
                e[i] -= 2d; e[i + 1] -= 2d;
                f[i] += 1d;
            }
            // L D L', then forwards and backwards.
            for (var i = 0; i < n; i++)
            {
                double one = i + 1 < n ? e[i] / d[i] : 0d, two = i + 2 < n ? f[i] / d[i] : 0d;
                if (i + 1 < n)
                {
                    d[i + 1] -= one * e[i];
                    if (i + 2 < n) e[i + 1] -= one * f[i];
                    v[i + 1] -= one * v[i];
                }
                if (i + 2 < n)
                {
                    d[i + 2] -= two * f[i];
                    v[i + 2] -= two * v[i];
                }
                e[i] = one;
                f[i] = two;
            }
            var result = new float[n];
            for (var i = n - 1; i >= 0; i--)
            {
                v[i] /= d[i];
                if (i + 1 < n) v[i] -= e[i] * v[i + 1];
                if (i + 2 < n) v[i] -= f[i] * v[i + 2];
                result[i] = (float)(v[i] + target[0]);
            }
            return result;
        }

        // The points of a line that pass the nodes, given which wanted point each node and each point of the line stands for.
        private static int[] Passes(float[] source, int[] nodeAt)
        {
            var passes = new int[nodeAt.Length];
            for (int k = 1, i = 1; k + 1 < nodeAt.Length; k++)
            {
                while (i + 1 < source.Length - 1 && source[i] < nodeAt[k]) i++;
                passes[k] = i;
            }
            passes[nodeAt.Length - 1] = source.Length - 1;
            return passes;
        }

        // Opens bends that are tighter than the road's turn radius, like a stiff rope pushed into a bend: points a little way apart
        // along the line are pushed apart until they are as far from each other as they would be on a circle of that radius, while
        // neighbours keep their distance. A turn between two legs that lie close together so becomes a loop wider than the legs, as
        // hairpins on mountain roads are. The line stays near where it was and near its nodes as far as that allows.
        private static void Open(ref float[] x, ref float[] z, ref float[] source, Road road, int[] nodeAt)
        {
            var radius = OPEN_RADIUS * road.MinRadius;
            var widest = Mathf.Max(1, Mathf.FloorToInt(1.5f * radius / SPACING));
            var spans = new List<(int Half, float Least)>();
            for (var half = 1; ; half = Mathf.Min(widest, half * 2))
            {
                spans.Add((half, 2f * radius * Mathf.Sin(half * SPACING / radius)));
                if (half == widest) break;
            }
            for (var round = 0; round < OPEN_ROUNDS; round++)
            {
                var n = x.Length;
                var passes = Passes(source, nodeAt);
                var opened = false;
                for (var step = 0; step < OPEN_STEPS; step++)
                {
                    foreach (var (half, least) in spans)
                        for (var i = half; i + half < n; i++)
                        {
                            int a = i - half, b = i + half;
                            float dx = x[b] - x[a], dz = z[b] - z[a], d = Mathf.Sqrt(dx * dx + dz * dz);
                            if (d >= least * 0.995f) continue;
                            opened |= d < least * 0.97f;
                            // The outer points move apart and the middle one moves the other way, so the bend opens without drifting.
                            var push = 0.2f * (least - d) / Mathf.Max(d, 0.1f);
                            if (a > 0) { x[a] -= dx * push; z[a] -= dz * push; }
                            if (b < n - 1) { x[b] += dx * push; z[b] += dz * push; }
                        }
                    for (var i = 0; i + 1 < n; i++)
                    {
                        float dx = x[i + 1] - x[i], dz = z[i + 1] - z[i], d = Mathf.Max(1e-4f, Mathf.Sqrt(dx * dx + dz * dz));
                        var pull = 0.5f * (d - SPACING) / d;
                        if (i > 0) { x[i] += dx * pull; z[i] += dz * pull; }
                        if (i + 1 < n - 1) { x[i + 1] -= dx * pull; z[i + 1] -= dz * pull; }
                    }
                }
                if (!opened) return;
                for (var k = 1; k + 1 < passes.Length; k++)
                {
                    // Back towards the node, together with the points beside it.
                    var node = road.Nodes[k].Position;
                    float dx = node.x - x[passes[k]], dz = node.y - z[passes[k]];
                    for (var j = -widest; j <= widest; j++)
                    {
                        var i = passes[k] + j;
                        if (i <= 0 || i >= n - 1) continue;
                        var share = 0.15f * (1f - Mathf.Abs(j) / (widest + 1f));
                        x[i] += dx * share;
                        z[i] += dz * share;
                    }
                }
                (x, z, source) = Spread(x, z, source);
            }
        }

        // The same line with its points SPACING apart (stretched a little so that they come out even), and what they stand for.
        private static (float[] X, float[] Z, float[] Source) Spread(float[] x, float[] z, float[] source)
        {
            var arc = new float[x.Length];
            for (var i = 1; i < x.Length; i++) arc[i] = arc[i - 1] + Mathf.Sqrt((x[i] - x[i - 1]) * (x[i] - x[i - 1]) + (z[i] - z[i - 1]) * (z[i] - z[i - 1]));
            var count = Mathf.Max(3, Mathf.RoundToInt(arc[arc.Length - 1] / SPACING) + 1);
            float[] evenX = new float[count], evenZ = new float[count], stands = new float[count];
            for (int i = 0, k = 0; i < count; i++)
            {
                var along = arc[arc.Length - 1] * i / (count - 1);
                while (k + 2 < x.Length && arc[k + 1] < along) k++;
                var t = Mathf.Clamp01((along - arc[k]) / Mathf.Max(1e-6f, arc[k + 1] - arc[k]));
                // A curve through the points before and after, so that the line keeps its roundness.
                evenX[i] = Through(x, k, t);
                evenZ[i] = Through(z, k, t);
                stands[i] = Mathf.Lerp(source[k], source[k + 1], t);
            }
            return (evenX, evenZ, stands);
        }

        private static float Through(float[] v, int k, float t)
        {
            float a = v[Mathf.Max(0, k - 1)], b = v[k], c = v[k + 1], d = v[Mathf.Min(v.Length - 1, k + 2)];
            return b + 0.5f * t * (c - a + t * (2f * a - 5f * b + 4f * c - d + t * (3f * (b - c) + d - a)));
        }

        private static float Smooth(float t)
        {
            t = Mathf.Clamp01(t);
            return t * t * (3f - 2f * t);
        }

        // Signed curvature of the circle through three points (positive turns left, seen from above).
        private static float Curvature(float ax, float az, float bx, float bz, float cx, float cz)
        {
            float abx = bx - ax, abz = bz - az, bcx = cx - bx, bcz = cz - bz, acx = cx - ax, acz = cz - az;
            var cross = abx * bcz - abz * bcx;
            var lengths = Mathf.Sqrt(abx * abx + abz * abz) * Mathf.Sqrt(bcx * bcx + bcz * bcz) * Mathf.Sqrt(acx * acx + acz * acz);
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
