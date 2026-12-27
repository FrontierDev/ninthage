using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// Works out a river from its nodes: a route that follows the valleys between them, bends where the ground is flat enough to
    /// allow them, a water surface that only ever falls, and the riffles, rapids, cascades and waterfalls the slope calls for.
    /// The slopes that divide them are those measured on real mountain streams by Montgomery and Buffington (1997): pools and
    /// riffles below 1.5%, plane beds to 3%, step pools to 6.5%, cascades above.
    /// The result depends only on the nodes, the ground before water and the water the river joins, and is stored with the
    /// river, so every tile it crosses is built from the same numbers.
    /// </summary>
    internal static partial class RiverCourse
    {
        /// <summary>World Y of the ground before water, or false where no tile is exported.</summary>
        internal delegate bool Ground(float x, float z, out float height);

        /// <summary>What the land makes of a river at a place whose ground is at a height.</summary>
        internal delegate RiverSite Site(Vector2 place, float height);

        private const float SPACING = 2f;               // metres between points, except on waterfalls
        private const int ROUTE_CELLS = 120;            // route search cells along the straight line between two nodes
        private const float ROUTE_MIN_CELL = 4f;
        private const float ROUTE_CLIMB = 45f;          // metres of detour worth taking to avoid climbing one
        private const float ROUTE_SIDE = 7f;            // the same for running across a slope instead of down it
        private const float ROUTE_WANDER = 0.6f;        // how much noise adds to the cost, so open ground isn't crossed in a straight line
        private const float MEANDER_WIDTHS = 11f;       // length of one meander in channel widths (Leopold and Wolman)
        private const float MEANDER_REACH = 4f;         // how far one swings to each side at full Meander, in widths
        private const float MEANDER_FLAT = 0.006f, MEANDER_STEEP = 0.035f;   // slopes between which meanders die out
        private const float WANDER_WIDTHS = 1.3f;       // how far any river strays from a smooth line, steep or not
        private const float MEANDER_RISE = 1.5f;        // metres of higher ground a meander may cut into
        private const float ROUTE_SMOOTH = 8f;          // metres over which its corners are rounded
        private const float RIFFLE_SLOPE = 0.015f, RAPIDS_SLOPE = 0.03f, CASCADE_SLOPE = 0.065f;
        private const float FALL_SLOPE = 0.5f;          // steeper than this over FALL_MIN metres of height is a waterfall
        private const float FALL_MIN = 2.5f;
        private const float FALL_NOTCH = 9f;            // metres, about, a fall may cut back into the hill; a longer slope gets several falls
        private const float LIP_SPEED = 1.8f;           // metres per second at which water leaves the lip
        private const float GRAVITY = 9.81f;
        private const float ROUGHNESS = 0.045f;         // Manning's n for a stony mountain stream
        private const float JOIN_REACH = 8f;            // metres from another river's water at which an end joins it
        private const float JOIN_HOLD = 40f;
        private const string THROUGH = "It runs through ";
        private const int SETTLE_ROUNDS = 3;            // times rivers are joined and worked out, at most, until no join changes
        private const float DEPTH_CALM = 0.42f;         // metres of water in a channel 1 m wide, on gentle ground and on steep,
        private const float DEPTH_STEEP = 0.26f;        // growing with the width to the power 0.62
        private const float LIP_REACH = 6f;          // metres above a fall in which the river keeps its width up to the lip
        private const float NARROWING = 0.12f;       // metres of half width a river may lose per metre below a fall
        private const float FLARE = 0.6f;            // share by which a river is wider where it meets a lake or the sea
        private const float FLARE_IN_WATER = 1.6f;   // and by which it spreads further inside it, until it has faded out
        private const float MOUTH_WIDTHS = 4f;       // river widths over which it fades out inside it where it runs in as white water, and where calm.
        private const float MOUTH_WIDTHS_CALM = 0.75f;   // Calm water is as good as a lake's already
        private const float FLARE_WIDTHS = 2.5f;     // river widths before the shore over which it opens out
        private const float CARRY_WIDTHS = 2f;       // river widths over which its rush and foam die away in still water
        private const float MOUTH_ROOM = 6f;            // metres, besides 4 widths, a river runs on into open water to fade out
        private const float BAR_CUT = 0.8f;             // share of what floods add to its depth by which a river lies lower in the ground
        private const float RETREAT = 120f;             // metres a waterfall wears its way back where 2 square km drain into it and the rock is average,
        private const float RETREAT_AREA = 0.5f;        // growing with the land drained to this power (waterfalls of the Roan Plateau: 0.54)
        private const float RETREAT_HARD = 0.9f;        // and falling by e^-this in the hardest rock (Baynes and others, 2018: rock strength decides most)
        private const float RETREAT_MIN = 8f, RETREAT_MAX = 600f;
        private const float RETREAT_CATCH = 0.35f;      // share of its way within which it catches up with the next waterfall upstream, and the two become one
        private const float GORGE_GRADE = 0.018f;       // how steeply the river runs in the gorge below it
        private const float GORGE_DEEPEST = 30f;        // metres; a waterfall never grows taller, and one that is taller stays where it is
        private const float GORGE_FROM = 1f, GORGE_FULL = 6f;   // metres cut down between which a valley becomes a gorge
        private const float GORGE_AGED = 0.5f;          // how sheer its walls still are at its old end, where they have had longest to fall back
        private const float GATHER_REACH = 400f;        // metres below a waterfall node whose drops it gathers
        private const float DEEP_CUT = 12f;             // metres; deeper cuts are reported

        /// <summary>
        /// Brings the document up to date after changes to <paramref name="changed"/>: joins rivers to the water their ends lie in, and
        /// works out again the changed rivers and marshes, the rivers their water runs on into, and those that run into a river which
        /// now has another course where they do. All others are left as they are. The result is the same as when everything is worked
        /// out again. What needs the user's attention is left in each body's Notes. Returns the bodies that were worked out.
        /// <paramref name="sea"/> is the world Y of the sea, or NaN; <paramref name="drainage"/> is null where nothing is known about
        /// the land upstream, and <paramref name="site"/> is null where nothing is known about the land.
        /// <paramref name="progress"/> is told how many are done, of how many.
        /// </summary>
        internal static HashSet<WaterBody> Settle(WaterDocument document, IEnumerable<WaterBody> changed, Ground ground, float sea, Drainage drainage, Site site, Action<int, int> progress = null)
        {
            var all = new HashSet<WaterBody>();
            var next = new HashSet<WaterBody>(changed);
            // A river that has moved can catch the end of another one, so rivers are joined again after the first time.
            for (var round = 0; round < SETTLE_ROUNDS && next.Count > 0; round++)
            {
                var joined = Link(document, next);
                if (round == 0) next.UnionWith(joined);
                else next = joined;
                if (next.Count == 0) break;
                next = Solve(document, next, ground, sea, drainage, site, progress);
                all.UnionWith(next);
            }
            return all;
        }

        /// <summary>Works out the changed bodies and what follows from them, as <see cref="Settle"/> does, with the rivers joined as they are.</summary>
        internal static HashSet<WaterBody> Solve(WaterDocument document, IEnumerable<WaterBody> changed, Ground ground, float sea, Drainage drainage, Site site, Action<int, int> progress = null)
        {
            var into = new Dictionary<int, List<WaterBody>>();   // rivers by the body they run into,
            var from = new Dictionary<int, List<WaterBody>>();   // and by the one they come from
            var lakes = new List<(WaterBody Lake, Rect Bounds)>();
            var crossed = new List<(WaterBody River, Rect Bounds)>();
            foreach (var body in document.Bodies)
            {
                if (body.Kind == WaterKind.Lake) lakes.Add((body, body.Bounds()));
                if (body.Kind != WaterKind.River) continue;
                if (body.IntoID != 0) Listed(into, body.IntoID).Add(body);
                if (body.FromID != 0) Listed(from, body.FromID).Add(body);
                if (body.Nodes.Count > 0) crossed.Add((body, body.Bounds()));
            }

            // Changed rivers, those at changed lakes and marshes, and every river their water runs on into.
            var solved = new HashSet<WaterBody>();
            var rivers = new List<WaterBody>();
            var wanted = new HashSet<WaterBody>();
            var open = new Queue<WaterBody>();
            void Want(WaterBody river)
            {
                if (!wanted.Add(river)) return;
                river.Brings = -1f;
                rivers.Add(river);
                open.Enqueue(river);
            }
            foreach (var body in changed)
            {
                if (body.Kind == WaterKind.River)
                {
                    Want(body);
                    continue;
                }
                if (body.Kind == WaterKind.Marsh) MarshBed.Survey(body, ground, site);
                else
                {
                    // A river has a note about every lake in its way.
                    var area = body.Bounds();
                    foreach (var (river, bounds) in crossed)
                        if (bounds.Overlaps(area) || river.Notes.Exists(note => note.StartsWith(THROUGH))) Want(river);
                }
                body.Stale = false;
                solved.Add(body);
                foreach (var river in Listed(into, body.ID)) Want(river);
                foreach (var river in Listed(from, body.ID)) Want(river);
            }
            while (open.Count > 0)
            {
                var river = open.Dequeue();
                if (river.IntoID == 0) continue;
                if (document.Find(river.IntoID) is { Kind: WaterKind.River } main) Want(main);
                foreach (var next in Listed(from, river.IntoID)) Want(next);
            }

            var upstream = new Upstream(into, ground, drainage, site);
            var started = new HashSet<WaterBody>();
            void Work(WaterBody river)
            {
                if (!started.Add(river)) return;
                var main = document.Find(river.IntoID);
                var loop = false;
                // A course follows the level of the river it joins, so that one comes first.
                if (main is { Kind: WaterKind.River } && wanted.Contains(main))
                {
                    Work(main);
                    loop = !solved.Contains(main);
                }
                var notes = new List<string>();
                if (loop) notes.Add("It runs into a river that runs back into it, so the join is left out.");
                var before = river.Course;
                river.Course = Solve(river, document.Find(river.FromID), loop ? null : main, upstream, ground, sea, document.Stage, notes);
                upstream.Bring(river);
                foreach (var (lake, bounds) in lakes)
                    if (lake.ID != river.FromID && lake.ID != river.IntoID && Runs(river.Course, lake, bounds, ground))
                        notes.Add($"{THROUGH}{Name(lake)}: end it there, and start another river where the water leaves.");
                river.Notes = notes;
                river.Stale = false;
                solved.Add(river);
                progress?.Invoke(solved.Count, wanted.Count);

                var moved = Moved(before, river.Course);
                if (moved.Count == 0) return;
                foreach (var side in Listed(into, river.ID))
                    if (!wanted.Contains(side) && Reaches(side, moved))
                    {
                        wanted.Add(side);
                        rivers.Add(side);
                    }
            }
            for (var i = 0; i < rivers.Count; i++) Work(rivers[i]);
            return solved;
        }

        private static List<WaterBody> Listed(Dictionary<int, List<WaterBody>> lists, int id)
        {
            if (!lists.TryGetValue(id, out var list)) lists[id] = list = new List<WaterBody>();
            return list;
        }

        private static bool Runs(List<RiverPoint> course, WaterBody lake, Rect bounds, Ground ground)
        {
            foreach (var point in course)
                if (bounds.Contains(point.Position) && ground(point.Position.x, point.Position.y, out var bed) && Within(lake, point.Position, bed)) return true;
            return false;
        }

        // The places where one of two courses of a river has a point and the other has none like it.
        private static List<Vector2> Moved(List<RiverPoint> before, List<RiverPoint> now)
        {
            var moved = new List<Vector2>();
            var old = new Dictionary<(float, float), RiverPoint>(before.Count);
            foreach (var point in before) old[(point.Position.x, point.Position.y)] = point;
            foreach (var point in now)
                if (!old.Remove((point.Position.x, point.Position.y), out var was) || was.Level != point.Level || was.HalfWidth != point.HalfWidth) moved.Add(point.Position);
            foreach (var point in old.Values) moved.Add(point.Position);
            return moved;
        }

        // Whether a river comes so close to one of these places that its course may depend on what the river it joins does there.
        private static bool Reaches(WaterBody river, List<Vector2> places)
        {
            var bounds = river.Bounds();
            const float NEAR = 6f * MAX_WIDTH;
            foreach (var place in places)
                if (place.x > bounds.xMin - NEAR && place.x < bounds.xMax + NEAR && place.y > bounds.yMin - NEAR && place.y < bounds.yMax + NEAR) return true;
            return false;
        }

        // Joins rivers to the water their ends lie in: the lake or marsh the first node is in, and the lake, other river or marsh the
        // last node is in or beside. Looks at the changed bodies, the rivers joined to them, and those with an end close to them.
        // Returns the bodies whose joins, or the water that comes to them, are different now.
        private static HashSet<WaterBody> Link(WaterDocument document, HashSet<WaterBody> changed)
        {
            const float NEAR = MAX_WIDTH + JOIN_HOLD;
            var ids = new HashSet<int>();
            var areas = new List<Rect>();
            foreach (var body in changed)
            {
                ids.Add(body.ID);
                var bounds = body.Kind != WaterKind.River || body.Nodes.Count > 0 ? body.Bounds() : default;
                areas.Add(Rect.MinMaxRect(bounds.xMin - NEAR, bounds.yMin - NEAR, bounds.xMax + NEAR, bounds.yMax + NEAR));
            }
            var others = new List<(WaterBody Body, Rect Bounds)>();
            var ends = new List<WaterBody>();
            foreach (var body in document.Bodies)
            {
                if (body.Kind != WaterKind.River) others.Add((body, body.Bounds()));
                else if (body.Course.Count > 1)
                {
                    var bounds = body.Bounds();
                    others.Add((body, Rect.MinMaxRect(bounds.xMin - NEAR, bounds.yMin - NEAR, bounds.xMax + NEAR, bounds.yMax + NEAR)));
                }
                if (body.Kind == WaterKind.River
                    && (ids.Contains(body.ID) || ids.Contains(body.FromID) || ids.Contains(body.IntoID)
                        || body.Nodes.Count >= MIN_NODES && areas.Exists(area => area.Contains(body.Nodes[0].Position) || area.Contains(body.Nodes[^1].Position)))) ends.Add(body);
            }

            int LakeAt(Vector2 place)
            {
                WaterBody highest = null, marsh = null;
                foreach (var (body, bounds) in others)
                {
                    if (body.Kind == WaterKind.River || !bounds.Contains(place) || !WaterGeometry.Contains(body.Outline, place)) continue;
                    if (body.Kind == WaterKind.Marsh) marsh ??= body;
                    else if (highest == null || body.Level > highest.Level) highest = body;
                }
                // A marsh drains into the lake or river that lies in it, so those come first.
                return (highest ?? marsh)?.ID ?? 0;
            }
            bool RunsInto(WaterBody river, int id)
            {
                for (var steps = 0; river != null && steps <= document.Bodies.Count; steps++)
                {
                    if (river.ID == id) return true;
                    river = river.IntoID != 0 ? document.Find(river.IntoID) : null;
                }
                return false;
            }
            var different = new HashSet<WaterBody>();
            foreach (var river in ends)
            {
                int source = river.FromID, before = river.IntoID;
                river.FromID = river.IntoID = 0;
                if (river.Nodes.Count >= MIN_NODES)
                {
                    river.FromID = LakeAt(river.Nodes[0].Position);
                    var end = river.Nodes[^1].Position;
                    var lake = LakeAt(end);
                    if (lake != river.FromID) river.IntoID = lake;
                    if (lake == 0 || document.Find(lake).Kind != WaterKind.Lake)
                    {
                        var nearest = float.PositiveInfinity;
                        foreach (var (other, bounds) in others)
                        {
                            if (other.Kind != WaterKind.River || !bounds.Contains(end) || RunsInto(other, river.ID)) continue;
                            var point = other.Course[Nearest(other.Course, end)];
                            // A join holds on a little when the other river's course shifts.
                            var gap = Vector2.Distance(point.Position, end) - point.HalfWidth - (other.ID == before ? JOIN_HOLD : JOIN_REACH);
                            if (gap > 0f || gap >= nearest) continue;
                            nearest = gap;
                            river.IntoID = other.ID;
                        }
                    }
                }
                if (river.FromID == source && river.IntoID == before) continue;
                different.Add(river);
                // What it ran into has less water now. Where its water goes now is found from the river itself.
                if (before == river.IntoID || before == 0) continue;
                if (document.Find(before) is { Kind: WaterKind.River } main) different.Add(main);
                else
                    foreach (var body in document.Bodies)
                        if (body.Kind == WaterKind.River && body.FromID == before) different.Add(body);
            }
            return different;
        }

        private static List<RiverPoint> Solve(WaterBody river, WaterBody from, WaterBody into, Upstream upstream, Ground ground, float sea, float stage, List<string> problems)
        {
            if (river.Nodes.Count < MIN_NODES) return new List<RiverPoint>();
            var stops = new List<Vector2>();
            foreach (var node in river.Nodes) stops.Add(node.Position);
            var ways = upstream.Ways(river);
            // A river gathers in a marsh, or loses itself in one, on the marsh's own ground: there is no surface to meet.
            bool rises = from != null && from.Kind == WaterKind.Marsh, seeps = into != null && into.Kind == WaterKind.Marsh;
            if (rises) from = null;
            var joins = into != null && into.Kind == WaterKind.River && into.Course.Count > 1;
            if (joins)
            {
                // Aim a little downstream of the node, so the two rivers meet at an angle and not head on.
                var at = Nearest(into.Course, stops[^1]);
                var ahead = at;
                for (var length = 0f; ahead + 1 < into.Course.Count && length < 2.5f * into.Course[at].HalfWidth; ahead++)
                    length += Vector2.Distance(into.Course[ahead].Position, into.Course[ahead + 1].Position);
                stops[^1] = into.Course[ahead].Position;
                ways = (List<Vector2>[])ways.Clone();
                ways[^1] = Route(stops[^2], stops[^1], ground);
            }

            // The line on the map.
            var course = Line.Through(stops, ways);
            if (course.Count > MAX_POINTS)
            {
                problems.Add($"It is longer than {MAX_POINTS * SPACING / 1000f:0} km: split it into several rivers.");
                return new List<RiverPoint>();
            }
            // Bigger rivers swing wider, so its size at the nodes comes first, and at every point once it has its bends.
            var land = new Land(course, river, upstream, stage);
            var sizes = course.Anchors.ConvertAll(anchor => land.Width[anchor]);
            course = Bends(course, river, sizes, stops, ground);
            // Carry on into open water, so the river has room to fade out however near the shore its end node is.
            var room = 4f * sizes[^1] + MOUTH_ROOM;
            if (into != null && into.Kind == WaterKind.Lake) course.Extend(room, place => ground(place.x, place.y, out var height) && Within(into, place, height));
            else if (into == null && !float.IsNaN(sea)) course.Extend(room, place => !ground(place.x, place.y, out var height) || height < sea);

            land = new Land(course, river, upstream, stage);
            if (!land.Known) problems.Add("The tiles it crosses were exported without painting, so they don't say how much land drains into it. Its size is worked out from its length instead.");
            var widths = land.Width;
            var n = course.Count;
            var bed = Lowest(course, widths, ground, out var middle, out var missing);
            if (missing == n)
            {
                problems.Add("None of the tiles it crosses are exported.");
                return new List<RiverPoint>();
            }
            if (missing > 0) problems.Add($"{missing * SPACING:N0} m of it cross tiles that are not exported. The water level there is a guess between the ground on either side.");

            // Where it leaves and meets other water. Points before first and after last lie inside that water.
            int first = 0, last = n - 1;
            float startLevel = float.PositiveInfinity, endLevel = float.NegativeInfinity;
            if (from != null && from.Kind != WaterKind.River)
            {
                startLevel = from.Level;
                while (first + 1 < n && Within(from, course[first], middle[first])) first++;
                if (first == 0) problems.Add($"Its first node is not in {Name(from)}.");
            }
            bool meets = false, sinks = false;
            if (joins)
            {
                for (var i = first; i < n && !meets; i++)
                {
                    var at = Nearest(into.Course, course[i]);
                    if (Vector2.Distance(into.Course[at].Position, course[i]) > into.Course[at].HalfWidth) continue;
                    (last, endLevel, meets) = (i, into.Course[at].Level, true);
                }
            }
            else if (into != null && into.Kind == WaterKind.Lake)
            {
                for (var i = first; i < n && !meets; i++)
                    if (Within(into, course[i], middle[i])) (last, endLevel, meets) = (i, into.Level, true);
                if (!meets) problems.Add($"Its last node is not in {Name(into)}.");
            }
            else if (!float.IsNaN(sea))
                for (var i = first; i < n && !meets; i++)
                    if (middle[i] < sea) (last, endLevel, meets) = (i, sea, true);
            if (!meets) sinks = true;
            if (sinks && into == null) problems.Add("Its last node is on dry land: end it in a lake, a marsh, a river or the sea.");
            if (meets && startLevel < endLevel) problems.Add($"It would run uphill: it starts at {startLevel:0.0} m and ends at {endLevel:0.0} m. Reverse it.");
            else if (bed[last] > bed[first] + 1f && from == null) problems.Add($"It would run uphill: the ground at its end is {bed[last] - bed[first]:0} m higher than at its start. Reverse it.");

            var sunk = Sunk(course, land, widths, bed, first, last, from != null, meets && !joins);
            // The water surface: a little below the lowest ground across the channel, lower where it has cut into the land, and never rising.
            var level = new float[n];
            var running = startLevel;
            var flooded = 0f;
            for (var i = 0; i < n; i++)
            {
                if (i < first || i == first && first > 0) level[i] = startLevel;
                // Inside another river it falls along with it.
                else if (i > last && joins && meets) level[i] = Mathf.Min(level[i - 1], into.Course[Nearest(into.Course, course[i])].Level);
                else if (i >= last && meets) level[i] = endLevel;
                else
                {
                    running = Mathf.Min(running, bed[i] - Freeboard(widths[i]) - BAR_CUT * DEPTH_CALM * Mathf.Pow(widths[i], 0.62f) * (1f - land.Deep[i]) * (1f - sunk[i]) - sunk[i] * SunkDepth(widths[i]));
                    level[i] = Mathf.Max(running, endLevel);
                    flooded = Mathf.Max(flooded, level[i] - bed[i]);
                }
            }
            if (flooded > 0.5f) problems.Add($"The ground beside it is up to {flooded:0.0} m lower than the water it runs into.");
            var deepest = 0;
            for (var i = first; i < last; i++)
                if (middle[i] - level[i] > middle[deepest] - level[deepest]) deepest = i;
            if (middle[deepest] - level[deepest] > DEEP_CUT)
                problems.Add($"It cuts {middle[deepest] - level[deepest]:0} m deep between node {course.NodeAt(deepest)} and node {course.NodeAt(deepest) + 1}: add a node to lead it around the high ground.");

            var gorge = CutBack(river, course, land, level, first, last, meets, problems);
            return Shape(river, course, land, Room(course, widths, level, ground), widths, sunk, level, gorge, first, last, from != null, meets, joins);
        }

        // Finds the cheapest way downhill between two places on a grid: climbing costs most, then running across a slope.
        // Returns the places after a, ending at b.
        private static List<Vector2> Route(Vector2 a, Vector2 b, Ground ground)
        {
            var distance = Vector2.Distance(a, b);
            var cell = Mathf.Max(ROUTE_MIN_CELL, distance / ROUTE_CELLS);
            if (distance < 3f * cell) return new List<Vector2> { b };
            var margin = Mathf.Max(0.35f * distance, 12f * cell);
            var corner = Vector2.Min(a, b) - new Vector2(margin, margin);
            var size = Vector2.Max(a, b) + new Vector2(margin, margin) - corner;
            int width = Mathf.CeilToInt(size.x / cell) + 1, depth = Mathf.CeilToInt(size.y / cell) + 1;
            Vector2 At(int i) => corner + new Vector2(i % width, i / width) * cell;
            int CellOf(Vector2 p) => Mathf.RoundToInt((p.y - corner.y) / cell) * width + Mathf.RoundToInt((p.x - corner.x) / cell);

            var heights = new float[width * depth];
            for (var i = 0; i < heights.Length; i++)
            {
                var at = At(i);
                float sum = 0f, spread = 0.35f * cell;
                var samples = 0;
                for (var s = 0; s < 4; s++)
                {
                    if (!ground(at.x + ((s & 1) == 0 ? -spread : spread), at.y + (s < 2 ? -spread : spread), out var height)) continue;
                    sum += height;
                    samples++;
                }
                heights[i] = samples > 0 ? sum / samples : float.NaN;
            }

            int[] stepX = { 1, 1, 0, -1, -1, -1, 0, 1, 2, 1, -1, -2, -2, -1, 1, 2 }, stepZ = { 0, 1, 1, 1, 0, -1, -1, -1, 1, 2, 2, 1, -1, -2, -2, -1 };
            var cost = new float[heights.Length];
            var previous = new int[heights.Length];
            Array.Fill(cost, float.PositiveInfinity);
            int start = CellOf(a), goal = CellOf(b);
            var queue = new Heap();
            cost[start] = 0f;
            previous[start] = -1;
            queue.Push(0f, start);
            while (queue.Pop(out var key, out var i) && i != goal)
            {
                int x = i % width, z = i / width;
                if (key > cost[i] + Vector2.Distance(At(i), b) * 1.0001f + 0.01f) continue;   // reached more cheaply since
                for (var s = 0; s < stepX.Length; s++)
                {
                    int nx = x + stepX[s], nz = z + stepZ[s];
                    if (nx < 1 || nz < 1 || nx >= width - 1 || nz >= depth - 1) continue;
                    var other = nz * width + nx;
                    var length = Mathf.Sqrt(stepX[s] * stepX[s] + stepZ[s] * stepZ[s]) * cell;
                    var place = At(other);
                    var each = 1f + ROUTE_WANDER * TerrainTileDetail.Noise(place.x / 70f, place.y / 70f, 611u);
                    var climb = 0f;
                    if (!float.IsNaN(heights[i]) && !float.IsNaN(heights[other]))
                    {
                        climb = Mathf.Max(0f, heights[other] - heights[i]);
                        float gx = (heights[other + 1] - heights[other - 1]) / (2f * cell), gz = (heights[other + width] - heights[other - width]) / (2f * cell);
                        if (!float.IsNaN(gx) && !float.IsNaN(gz)) each += ROUTE_SIDE * Mathf.Abs(gx * stepZ[s] - gz * stepX[s]) * cell / length;
                    }
                    var total = cost[i] + length * each + climb * ROUTE_CLIMB;
                    if (total >= cost[other]) continue;
                    cost[other] = total;
                    previous[other] = i;
                    queue.Push(total + Vector2.Distance(place, b), other);
                }
            }
            var route = new List<Vector2> { b };
            for (var i = previous[goal]; i > 0 && i != start; i = previous[i]) route.Add(At(i));
            route.Reverse();
            return route;
        }

        // Swings the line from side to side where the ground is flat enough, less where there is higher ground to cut into, and
        // not at the nodes. Tried again with smaller swings until no loop comes back to touch the river.
        private static Line Bends(Line line, WaterBody river, List<float> sizes, List<Vector2> stops, Ground ground)
        {
            var n = line.Count;
            var widths = line.Spread(sizes);
            var slopes = new float[n];
            for (var i = 0; i < n; i++)
            {
                int a = Math.Max(i - 30, 0), b = Math.Min(i + 30, n - 1);
                Vector2 p = line[a], q = line[b];
                slopes[i] = ground(p.x, p.y, out var high) && ground(q.x, q.y, out var low) ? Mathf.Abs(high - low) / Mathf.Max((b - a) * SPACING, 1f) : 0.01f;
            }
            for (var amount = river.Meander; amount > 0.05f; amount *= 0.6f)
            {
                var reach = new float[n];
                for (var i = 0; i < n; i++)
                {
                    var width = widths[i];
                    var swing = amount * MEANDER_REACH * width * (1f - SmoothStep(MEANDER_FLAT, MEANDER_STEEP, slopes[i]));
                    swing *= SmoothStep(0f, 4f * width, line.FromNode(i) * SPACING);
                    // Higher ground within the swing holds it in.
                    Vector2 at = line[i], side = Left(line.Direction(i));
                    if (ground(at.x, at.y, out var here))
                        for (var s = -1; s <= 1; s += 2)
                            for (var tries = 0; tries < 4 && swing > 0.5f; tries++)
                            {
                                var there = at + side * (s * swing);
                                if (!ground(there.x, there.y, out var height) || height - here < MEANDER_RISE) break;
                                swing *= 0.6f;
                            }
                    reach[i] = swing;
                }
                for (var pass = 0; pass < 3; pass++) reach = Mean(reach, 6);

                var bent = new List<Vector2>(n);
                var phase = 6.2831853f * TerrainTileDetail.Noise(river.ID * 7.3f, 0.5f, 621u);
                for (var i = 0; i < n; i++)
                {
                    var place = i * SPACING / 90f;
                    var length = MEANDER_WIDTHS * widths[i] * Mathf.Lerp(0.7f, 1.35f, TerrainTileDetail.Noise(place, river.ID, 622u));
                    phase += 6.2831853f * SPACING / length;
                    // The second wave leans each bend downstream, as real ones do.
                    var direction = line.Direction(i);
                    var free = widths[i] * WANDER_WIDTHS * amount * 2f * SmoothStep(0f, 4f * widths[i], line.FromNode(i) * SPACING);
                    var stray = free * (2f * TerrainTileDetail.Noise(i * SPACING / (4.5f * widths[i] + 6f), river.ID, 623u) - 1f);
                    bent.Add(line[i] + Left(direction) * (reach[i] * Mathf.Sin(phase) + stray) + direction * (0.22f * reach[i] * Mathf.Sin(2f * phase)));
                }
                var result = Line.Along(bent, line.Anchors, SPACING);
                result.Smooth(3f, stops);
                if (!result.Touches(1.3f * Mathf.Max(sizes.ToArray()))) return result.Open(sizes, stops);
            }
            return line.Open(sizes, stops);
        }

        // The lowest ground across the channel at every point, and the ground in the middle averaged along the river. Ground
        // that is missing is filled in evenly between the ground on either side of the gap.
        private static float[] Lowest(Line line, float[] widths, Ground ground, out float[] middle, out int missing)
        {
            var n = line.Count;
            var lowest = new float[n];
            middle = new float[n];
            missing = 0;
            for (var i = 0; i < n; i++)
            {
                var side = Left(line.Direction(i));
                var half = 0.5f * widths[i] + 1f;
                lowest[i] = float.PositiveInfinity;
                for (var s = -2; s <= 2; s++)
                {
                    var p = line[i] + side * (0.5f * s * half);
                    if (!ground(p.x, p.y, out var height)) { lowest[i] = float.NaN; break; }
                    lowest[i] = Mathf.Min(lowest[i], height);
                    if (s == 0) middle[i] = height;
                }
                if (!float.IsNaN(lowest[i])) continue;
                middle[i] = float.NaN;
                missing++;
            }
            if (missing == n) return lowest;
            foreach (var field in new[] { lowest, middle })
                for (var i = 0; i < n; i++)
                {
                    if (!float.IsNaN(field[i])) continue;
                    var end = i;
                    while (end < n && float.IsNaN(field[end])) end++;
                    float a = i > 0 ? field[i - 1] : field[end], b = end < n ? field[end] : a;
                    for (var k = i; k < end; k++) field[k] = Mathf.Lerp(a, b, (k - i + 1f) / (end - i + 1f));
                    i = end;
                }
            return lowest;
        }

        // Turns the falling water surface into pools, riffles, rapids, cascades and falls, and gives every point its width,
        // depth and speed.
        private static List<RiverPoint> Shape(WaterBody river, Line line, Land land, float[] room, float[] widths, float[] sunk, float[] level, float[] gorge, int first, int last, bool leaves, bool meets, bool joins)
        {
            var n = line.Count;
            var falls = Falls(level, first, last);
            Ease(level, falls, first, last);

            var slopes = new float[n];
            for (var i = 0; i < n; i++)
            {
                // Not across a fall: the water above and below one is as calm as its own slope.
                int reach = Mathf.Clamp(Mathf.RoundToInt(widths[i] / SPACING), 3, 12), a = i, b = i;
                while (a > 0 && i - a < reach && !falls.Exists(fall => fall.Bottom == a)) a--;
                while (b < n - 1 && b - i < reach && !falls.Exists(fall => fall.Top == b)) b++;
                slopes[i] = b > a ? (level[a] - level[b]) / ((b - a) * SPACING) : 0f;
            }
            slopes = Mean(slopes, 2);
            var braids = Braids(line, land, room, widths, sunk, slopes);
            var stepped = Steps(level, slopes, widths, falls, first, last, out var drops);

            var points = new List<RiverPoint>(n + falls.Count * 8);
            float foam = 0f, plunge = 0f, foamLength = 1f;
            for (var i = 0; i < n; i++)
            {
                var slope = slopes[i];
                // full is the channel a flood fills, width the water in it now.
                var full = Mathf.Max(widths[i] * Mathf.Lerp(1f, 0.72f, SmoothStep(RIFFLE_SLOPE, 0.2f, slope)) * (1f - SUNK_NARROWER * sunk[i])
                    * Mathf.Lerp(0.88f, 1.12f, TerrainTileDetail.Noise(i * SPACING / (3f * widths[i]), river.ID, 631u)), LEAST_WIDTH);
                var width = full * land.Wet[i] * (1f + BRAID_WIDER * braids[i]);
                var bend = line.Bend(i, 0.5f * width);
                // Pools and shallows take turns every six widths or so; bends are deeper.
                var depth = Mathf.Lerp(DEPTH_CALM, DEPTH_STEEP, SmoothStep(RIFFLE_SLOPE, CASCADE_SLOPE, slope)) * Mathf.Pow(full, 0.62f) * (1f + HARD_WIDTHS * land.Hard[i]) * (1f + 0.35f * Mathf.Abs(bend)
                    + 0.3f * (1f - SmoothStep(RIFFLE_SLOPE, RAPIDS_SLOPE, slope)) * Mathf.Sin(6.2831853f * i * SPACING / (6f * widths[i])));
                var rise = depth * (1f - land.Deep[i]);
                depth = (depth - rise) * Mathf.Lerp(1f, BRAID_SHALLOWER, braids[i]);
                var white = Mathf.Max(0.85f * SmoothStep(0.012f, 0.09f, slope), drops[i]);
                white = Mathf.Max(white, foam);
                foam *= Mathf.Exp(-SPACING / foamLength);
                plunge *= Mathf.Exp(-SPACING / (0.8f * width));
                var point = new RiverPoint
                {
                    Position = line[i], Level = stepped[i], HalfWidth = 0.5f * width, Depth = depth + plunge, Bend = bend, White = white, Fade = 1f,
                    Speed = Speed(depth, slope),
                    Plain = Mathf.Min(river.Plain * PLAIN_WIDTHS * full * Mathf.Exp(-HARD_PLAIN * land.Hard[i]), RiverBed.MAX_PLAIN) * (1f - SmoothStep(0.02f, 0.08f, slope)) * (1f - gorge[i]) * (1f - sunk[i]) * Mathf.Lerp(0.6f, 1f, TerrainTileDetail.Noise(i * SPACING / 45f, river.ID, 632u)),
                    Reach = slope < RIFFLE_SLOPE ? RiverReach.Calm : slope < RAPIDS_SLOPE ? RiverReach.Riffle : slope < CASCADE_SLOPE ? RiverReach.Rapids : RiverReach.Cascade,
                    Bar = 0.5f * full * (1f - land.Wet[i]) * (1f - braids[i]) * (1f - sunk[i]), Gorge = gorge[i], Rise = rise * (1f - sunk[i]), Sunk = sunk[i], Braid = braids[i], Hard = land.Hard[i], Blocks = land.Blocks[i], Ledge = land.Ledge[i], Area = land.Area[i]
                };

                var fall = falls.Find(candidate => candidate.Top == i);
                if (fall == null)
                {
                    points.Add(point);
                    continue;
                }
                var tallest = 0f;
                for (var tier = 0; tier + 1 < fall.Lips.Length; tier++)
                {
                    // The water leaves the lip level and drops in an arc into a pool that runs to the next lip.
                    float from = fall.Lips[tier], to = fall.Lips[tier + 1];
                    float lip = At(level, from), drop = lip - At(level, to), length = (to - from) * SPACING;
                    var arc = Mathf.Min(LIP_SPEED * Mathf.Sqrt(2f * drop / GRAVITY), 0.6f * length);
                    point.Reach = RiverReach.Fall;
                    point.Plain = point.Bar = point.Braid = 0f;
                    foreach (var share in new[] { 0f, 0.08f, 0.17f, 0.3f, 0.5f, 0.7f, 0.85f, 1f })
                    {
                        point.Position = line.At(from + share * arc / SPACING);
                        point.Level = lip - share * share * drop;
                        point.Speed = Mathf.Sqrt(LIP_SPEED * LIP_SPEED + 2f * GRAVITY * share * share * drop);
                        point.White = Mathf.Lerp(0.55f, 1f, SmoothStep(0f, 0.5f, share));
                        point.Depth = 0.35f;
                        points.Add(point);
                    }
                    tallest = Mathf.Max(tallest, drop);
                    point.Depth = depth + Mathf.Min(0.3f * drop, 3f);
                    point.Speed = LIP_SPEED;
                    point.White = 0.95f;
                    point.Gorge = gorge[Math.Min(fall.Bottom, n - 1)];
                    for (var at = arc / SPACING + 0.75f; from + at < to - 0.5f; at += 1f)
                    {
                        point.Position = line.At(from + at);
                        points.Add(point);
                    }
                }
                foam = 0.95f;
                foamLength = 1.5f * width + 1.2f * tallest;
                plunge = Mathf.Min(0.3f * tallest, 3f);
                i = fall.Bottom;
            }
            MatchFalls(points);
            Finish(points, line, first, last, leaves, meets, joins);
            Narrow(points);
            LeaveCliffs(points);
            return points;
        }

        // At a waterfall high enough to have a cliff the banks are that cliff's rock, not the low turf of an upland stream.
        private static void LeaveCliffs(List<RiverPoint> points)
        {
            const float FROM = 1.2f, FULL = 2.2f;     // metres of fall between which that begins (RiverBed.CLIFF_FROM)
            const float NEAR = 3f, FAR = 9f;          // metres along the river from its lip and its foot over which that turf ends
            const float KEPT = 0.3f;                  // Sunk up to which a river has no upright banks (RiverBed.Cut)
            var sunk = points.ConvertAll(point => point.Sunk);
            for (var i = 1; i < points.Count; i++)
            {
                if (points[i].Reach != RiverReach.Fall || points[i - 1].Reach == RiverReach.Fall) continue;
                var foot = i;
                while (foot + 1 < points.Count && points[foot + 1].Reach == RiverReach.Fall) foot++;
                var cliff = SmoothStep(FROM, FULL, points[i - 1].Level - points[foot].Level);
                if (cliff <= 0f) continue;
                for (var k = i; k <= foot; k++) Leave(k, 0f);
                var away = 0f;
                for (var k = i - 1; k >= 0 && away < FAR; k--) Leave(k, away += Vector2.Distance(points[k].Position, points[k + 1].Position));
                away = 0f;
                for (var k = foot + 1; k < points.Count && away < FAR; k++) Leave(k, away += Vector2.Distance(points[k].Position, points[k - 1].Position));

                void Leave(int k, float metres) => sunk[k] = Mathf.Min(sunk[k], Mathf.Lerp(1f, Mathf.Lerp(KEPT, 1f, SmoothStep(NEAR, FAR, metres)), cliff));
            }
            for (var i = 0; i < points.Count; i++)
            {
                var point = points[i];
                point.Sunk = sunk[i];
                points[i] = point;
            }
        }

        // A fall is as wide as the river that runs over it: the water does not draw in just before the lip, and below the fall it
        // narrows only bit by bit.
        private static void MatchFalls(List<RiverPoint> points)
        {
            for (var i = 1; i < points.Count; i++)
            {
                if (points[i].Reach != RiverReach.Fall || points[i - 1].Reach == RiverReach.Fall) continue;
                var widest = i;
                var back = 0f;
                for (var k = i - 1; k >= 0; k--)
                {
                    back += Vector2.Distance(points[k].Position, points[k + 1].Position);
                    if (back > LIP_REACH || points[k].Reach == RiverReach.Fall) break;
                    if (points[k].HalfWidth > points[widest].HalfWidth) widest = k;
                }
                var half = points[widest].HalfWidth;
                for (var k = widest; k < points.Count; k++)
                {
                    if (k > i && points[k].Reach != RiverReach.Fall) half -= NARROWING * Vector2.Distance(points[k].Position, points[k - 1].Position);
                    if (k > i && half <= points[k].HalfWidth) break;
                    var point = points[k];
                    point.HalfWidth = Mathf.Max(point.HalfWidth, half);
                    points[k] = point;
                }
            }
        }

        // Moves waterfalls upstream, as they do in the real world: the water undercuts the foot of a fall and its lip breaks away, so
        // a gorge that is nearly level grows below it while the river above it stays where it was. A short fall that comes up
        // against another one joins it, so many short ones end up as a few tall ones with calm water between them. The node nearest
        // to a fall says how far it goes. Lowers level and returns how much of a gorge each point is in, 0..1.
        private static float[] CutBack(WaterBody river, Line line, Land land, float[] level, int first, int last, bool meets, List<string> problems)
        {
            var before = (float[])level.Clone();
            var gorge = new float[level.Length];
            var free = last;   // no fall reaches below this point any more; falls are worked from the river's end up
            var lips = new List<int>();
            for (var a = 1; a + 1 < river.Nodes.Count; a++)
                if (river.Nodes[a].Waterfall && line.Anchors[a] > first && line.Anchors[a] < last) lips.Add(line.Anchors[a]);

            // Cuts from the foot up to the lip, the last point that keeps its height.
            void Cut(int foot, int lip, float grade)
            {
                for (var i = foot - 1; i > lip; i--) level[i] = Mathf.Min(level[i], level[i + 1] + grade * SPACING);
                for (var i = foot; i > lip; i--)
                    gorge[i] = SmoothStep(GORGE_FROM, GORGE_FULL, before[i] - level[i]) * Mathf.Lerp(1f, GORGE_AGED, (float)(i - lip) / Math.Max(foot - lip, 1));
            }
            // The grade of the gorge's floor: always gentler than the river it was cut from, so the fall never dies out.
            float Grade(int foot, int lip) => Mathf.Clamp(0.7f * (before[lip] - before[foot]) / Mathf.Max((foot - lip) * SPACING, 1f), 0.001f, GORGE_GRADE);

            var falls = Falls(before, first, last);

            // Moves one fall upstream as far as its node says, but not past limit.
            void Retreat(Fall fall, int limit)
            {
                free = fall.Top;
                var cut = river.Nodes[line.Nearest(fall.Top)].CutBack;
                if (cut <= 0f) return;
                var way = cut * Mathf.Clamp(RETREAT * Mathf.Pow(Mathf.Max(land.Area[fall.Top], 0.05f) / 2f, RETREAT_AREA) * Mathf.Exp(-RETREAT_HARD * land.Hard[fall.Top]), RETREAT_MIN, RETREAT_MAX);
                int bottom = fall.Bottom, end = Math.Max(fall.Top - Mathf.RoundToInt(way / SPACING), limit), top = fall.Top;
                // Every other fall it reaches, or nearly reaches, becomes part of it.
                foreach (var other in falls)
                    if (other.Top < end && other.Top >= limit && other.Bottom >= end - RETREAT_CATCH * way / SPACING) end = other.Top;
                // As far as it can go without growing too tall, and never to a place halfway up another fall.
                for (var i = fall.Top - 1; i >= end; i--)
                {
                    if (before[i] - before[bottom] - Grade(bottom, i) * (bottom - i) * SPACING > GORGE_DEEPEST) break;
                    if (!falls.Exists(other => other.Top < i && other.Bottom > i)) top = i;
                }
                Cut(bottom, top, Grade(bottom, top));
                free = top;
            }

            // Where steep water runs straight into a lake, the sea or another river, a fall starts at the shore.
            var shore = last - Mathf.RoundToInt(20f / SPACING);
            if (meets && shore > first && before[shore] - before[last] > FALL_MIN && !falls.Exists(fall => fall.Bottom > shore)) falls.Add(new Fall { Top = last - 1, Bottom = last });
            for (var next = lips.Count - 1; next >= -1; next--)
            {
                // First the falls between the last gathered one and this node's reach, then the node itself.
                int lip = next >= 0 ? lips[next] : first, foot = lip;
                if (next >= 0)
                {
                    while (foot < free && (foot - lip) * SPACING < GATHER_REACH && before[lip] - before[foot + 1] - Grade(foot + 1, lip) * (foot + 1 - lip) * SPACING <= GORGE_DEEPEST) foot++;
                    if (foot > lip && before[lip] - before[foot] - Grade(foot, lip) * (foot - lip) * SPACING < FALL_MIN)
                    {
                        problems.Add($"The ground below node {line.NodeAt(lip)} drops too little for a waterfall there.");
                        foot = lip;
                    }
                }
                for (var f = falls.Count - 1; f >= 0; f--)
                {
                    var fall = falls[f];
                    if (fall.Bottom > free || fall.Top < foot) continue;
                    if (before[fall.Top] - before[fall.Bottom] <= GORGE_DEEPEST)
                    {
                        Retreat(fall, foot);
                        continue;
                    }
                    free = fall.Top;
                    if (river.Nodes[line.Nearest(fall.Top)].CutBack > 0f)
                        problems.Add($"The waterfall near node {line.Nearest(fall.Top) + 1} is taller than {GORGE_DEEPEST:0} m, so it does not cut back.");
                }
                if (foot > lip)
                {
                    Cut(foot, lip, Grade(foot, lip));
                    // From there it goes on upstream if its node says so, but leaves the next one its place.
                    Retreat(new Fall { Top = lip, Bottom = foot }, next > 0 ? (lips[next - 1] + lip) / 2 : first);
                }
                free = Math.Min(free, lip);
            }
            for (var a = 0; a < river.Nodes.Count; a++)
                if (river.Nodes[a].CutBack > 0f && !lips.Contains(line.Anchors[a]) && !falls.Exists(fall => line.Nearest(fall.Top) == a))
                    problems.Add($"Cut back does nothing at node {a + 1}: no waterfall is nearest to it.");
            // A gorge opens out over a few metres rather than at once.
            return Mean(gorge, 2);
        }

        // A stretch steep and tall enough to be a waterfall: the points it starts and ends at, and where between them each of its
        // falls leaves its lip, ending with Bottom.
        private sealed class Fall
        {
            internal int Top, Bottom;
            internal float[] Lips;
        }

        private static List<Fall> Falls(float[] level, int first, int last)
        {
            var falls = new List<Fall>();
            for (var i = first; i < last; i++)
            {
                if (level[i] - level[i + 1] < FALL_SLOPE * SPACING) continue;
                var end = i + 1;
                for (var k = end; k < last && k - end <= 2; k++)
                    if (level[k] - level[k + 1] >= FALL_SLOPE * SPACING) end = k + 1;
                var drop = level[i] - level[end];
                if (drop >= FALL_MIN)
                {
                    var tiers = Mathf.Clamp(Mathf.RoundToInt((end - i) * SPACING / FALL_NOTCH), 1, Mathf.FloorToInt(drop / FALL_MIN));
                    var lips = new float[tiers + 1];
                    for (var tier = 1; tier <= tiers; tier++) lips[tier] = lips[tier - 1] + Mathf.Lerp(0.6f, 1.6f, TerrainTileDetail.Noise(i + tier * 5.3f, 0.5f, 642u));
                    for (var tier = 0; tier <= tiers; tier++) lips[tier] = i + (end - i) * lips[tier] / lips[tiers];
                    lips[tiers] = end;
                    falls.Add(new Fall { Top = i, Bottom = end, Lips = lips });
                }
                i = end;
            }
            return falls;
        }

        // Smooths the surface between falls, so it follows the valley and not every bump in it, and keeps it falling.
        private static void Ease(float[] level, List<Fall> falls, int first, int last)
        {
            var from = first;
            for (var f = 0; f <= falls.Count; f++)
            {
                var to = f < falls.Count ? falls[f].Top : last;
                var count = to - from + 1;
                if (count > 4)
                {
                    var part = new float[count];
                    Array.Copy(level, from, part, 0, count);
                    var eased = part;
                    for (var pass = 0; pass < 3; pass++) eased = Mean(eased, 5);
                    for (var i = 1; i < count - 1; i++)
                        level[from + i] = Mathf.Clamp(Mathf.Min(eased[i], part[i]), part[count - 1], level[from + i - 1]);
                }
                if (f < falls.Count) from = falls[f].Bottom;
            }
        }

        // Breaks steep water into steps: each drops over its first third and is nearly level for the rest. Water falling faster than the
        // ground only ever lowers the surface.
        private static float[] Steps(float[] level, float[] slopes, float[] widths, List<Fall> falls, int first, int last, out float[] drops)
        {
            var stepped = (float[])level.Clone();
            drops = new float[level.Length];
            for (var i = first; i < last;)
            {
                if (falls.Find(fall => fall.Top <= i && fall.Bottom > i) is { } inside) { i = inside.Bottom; continue; }
                if (slopes[i] < 0.75f * RAPIDS_SLOPE) { i++; continue; }
                var spacing = widths[i] * Mathf.Lerp(3.5f, 1.2f, SmoothStep(RAPIDS_SLOPE, 0.35f, slopes[i])) * Mathf.Lerp(0.7f, 1.35f, TerrainTileDetail.Noise(i * 0.77f, 0.5f, 641u));
                var end = Math.Min(i + Mathf.Clamp(Mathf.RoundToInt(spacing / SPACING), 3, 9), last);
                foreach (var fall in falls)
                    if (fall.Top > i) end = Math.Min(end, fall.Top);
                float top = level[i], bottom = level[end];
                for (var k = i + 1; k < end; k++)
                {
                    var u = (float)(k - i) / (end - i);
                    stepped[k] = Mathf.Min(stepped[k], Mathf.Lerp(bottom + 0.12f * (top - bottom) * (1f - u), top, 1f - SmoothStep(0f, 0.4f, u)));
                    drops[k] = SmoothStep(0.05f, 0.5f, top - bottom) * Mathf.Lerp(0.9f, 0.3f, SmoothStep(0.25f, 0.8f, u));
                }
                i = Math.Max(end, i + 1);
            }
            return stepped;
        }

        // Fades the river into the water at its ends and tapers it where it rises from or sinks into the ground.
        private static void Finish(List<RiverPoint> points, Line line, int first, int last, bool leaves, bool meets, bool joins)
        {
            Vector2 leave = line[first], meet = line[last];
            int start = 0, end = points.Count - 1;
            for (var i = 0; i < points.Count; i++)
            {
                if (points[i].Position == leave) start = i;
                if (points[i].Position == meet) { end = i; break; }
            }
            // Water only draws together where it leaves a lake, and any white water begins further down, so its strip hardly reaches in.
            var before = 0f;
            for (var i = start - 1; i >= 0 && leaves; i--)
            {
                var point = points[i];
                before += Vector2.Distance(point.Position, points[i + 1].Position);
                var share = Mathf.Clamp01(before / Mathf.Max(2f * MOUTH_WIDTHS_CALM * points[start].HalfWidth, 3f));
                point.Fade = 1f - SmoothStep(0f, 1f, share);
                point.HalfWidth = Mathf.Min(point.HalfWidth * (1f + 0.5f * FLARE + share), MAX_WIDTH);
                point.White = point.Bar = point.Rise = point.Braid = 0f;
                points[i] = point;
            }
            var after = 0f;
            var along = 0f;
            for (var i = end + 1; i < points.Count && meets; i++) along += Vector2.Distance(points[i].Position, points[i - 1].Position);
            var widths = Mathf.Lerp(MOUTH_WIDTHS_CALM, MOUTH_WIDTHS, SmoothStep(0.05f, 0.4f, points[end].White));
            var mouth = Mathf.Max(Mathf.Min(along, 2f * (joins ? 1f : widths) * points[end].HalfWidth), 2f);
            for (var i = end + 1; i < points.Count && meets; i++)
            {
                var point = points[i];
                after += Vector2.Distance(point.Position, points[i - 1].Position);
                var share = Mathf.Clamp01(after / mouth);
                point.Fade = 1f - SmoothStep(0f, 1f, share);
                if (!joins) point.HalfWidth = Mathf.Min(point.HalfWidth * (1f + FLARE + FLARE_IN_WATER * share), MAX_WIDTH);
                point.White *= 1f - share;
                point.Bar = point.Rise = point.Braid = 0f;
                points[i] = point;
            }
            if (meets && !joins) Carry(points, end);
            // Its banks open out towards a lake or the sea, and a little where it leaves a lake, so they turn into the shore without a corner.
            if (meets && !joins) Flare(points, end, -1, FLARE);
            if (leaves) Flare(points, start, 1, 0.5f * FLARE);
            float source = 0f, sink = 0f;
            for (var i = 0; i < points.Count && !leaves; i++)
            {
                if (i > 0) source += Vector2.Distance(points[i].Position, points[i - 1].Position);
                Taper(points, i, source);
            }
            for (var i = points.Count - 1; i >= 0 && !meets; i--)
            {
                if (i < points.Count - 1) sink += Vector2.Distance(points[i].Position, points[i + 1].Position);
                Taper(points, i, sink);
            }
            // Keep nothing past the first point that is all lake, sea or other river.
            var gone = points.FindIndex(end, point => point.Fade <= 0f);
            if (meets && gone >= 0) points.RemoveRange(gone + 1, points.Count - gone - 1);
            var born = leaves ? points.FindLastIndex(start, point => point.Fade <= 0f) : -1;
            if (born > 0) points.RemoveRange(0, born);
        }

        // The river's rush and its foam carry on into still water and die away there, rather than stop at the shore.
        private static void Carry(List<RiverPoint> points, int shore)
        {
            var width = 2f * points[shore].HalfWidth;
            var first = shore;
            for (var back = 0f; first > 0 && back < CARRY_WIDTHS * width; first--) back += Vector2.Distance(points[first].Position, points[first - 1].Position);
            float white = 0f, speed = 0f;
            for (var i = first; i < points.Count; i++)
            {
                var point = points[i];
                var kept = i > first ? Mathf.Exp(-Vector2.Distance(point.Position, points[i - 1].Position) / (CARRY_WIDTHS * width)) : 0f;
                if (point.Reach != RiverReach.Fall)
                {
                    point.White = Mathf.Max(point.White, white * kept);
                    point.Speed = Mathf.Max(point.Speed, speed * kept);
                }
                (white, speed) = (point.White, point.Reach == RiverReach.Fall ? LIP_SPEED : point.Speed);
                points[i] = point;
            }
        }

        // Widens the points from the shore back along the river, most at the shore itself.
        private static void Flare(List<RiverPoint> points, int shore, int step, float most)
        {
            var length = FLARE_WIDTHS * 2f * points[shore].HalfWidth;
            var back = 0f;
            for (var i = shore; i >= 0 && i < points.Count && back < length; i += step)
            {
                var point = points[i];
                var share = 1f - back / length;
                var wider = 1f + most * share * share;
                point.HalfWidth = Mathf.Min(point.HalfWidth * wider, MAX_WIDTH);
                point.Bend *= wider;   // half the width over the same radius
                points[i] = point;
                if (i + step >= 0 && i + step < points.Count) back += Vector2.Distance(points[i].Position, points[i + step].Position);
            }
        }

        private static void Taper(List<RiverPoint> points, int i, float distance)
        {
            var point = points[i];
            var share = Mathf.Clamp01(distance / (10f * point.HalfWidth));
            if (share >= 1f) return;
            point.HalfWidth *= Mathf.Lerp(0.25f, 1f, share);
            point.Depth *= Mathf.Lerp(0.35f, 1f, share);
            point.Plain *= share;
            point.Bar *= share;
            point.Rise *= share;
            point.Braid *= share;
            point.Fade = Mathf.Min(point.Fade, SmoothStep(0f, 0.15f, share));
            points[i] = point;
        }

        private static bool Within(WaterBody lake, Vector2 place, float ground) => ground < lake.Level && WaterGeometry.Contains(lake.Outline, place);

        // How far the water runs below the lowest ground across the channel.
        private static float Freeboard(float width) => Mathf.Clamp(0.25f + 0.03f * width, 0.3f, 1f);

        private static float Speed(float depth, float slope)
            => Mathf.Clamp(Mathf.Pow(Mathf.Max(0.6f * depth, 0.05f), 2f / 3f) * Mathf.Sqrt(Mathf.Max(slope, 0.0004f)) / ROUGHNESS, 0.35f, 4.5f);

        private static float At(float[] field, float index)
        {
            var i = Mathf.Clamp(Mathf.FloorToInt(index), 0, field.Length - 2);
            return Mathf.Lerp(field[i], field[i + 1], index - i);
        }

        private static float[] Mean(float[] field, int radius)
        {
            var mean = new float[field.Length];
            for (var i = 0; i < field.Length; i++)
            {
                var sum = 0f;
                for (var d = -radius; d <= radius; d++) sum += field[Math.Clamp(i + d, 0, field.Length - 1)];
                mean[i] = sum / (2 * radius + 1);
            }
            return mean;
        }

        // A line of points an even distance apart that remembers which of them are the river's nodes.
        private sealed class Line
        {
            private readonly List<Vector2> _points = new();

            internal List<int> Anchors { get; } = new();
            internal int Count => _points.Count;
            internal Vector2 this[int i] => _points[i];

            internal static Line Along(List<Vector2> points, List<int> anchors, float spacing)
            {
                var line = new Line();
                line._points.Add(points[0]);
                line.Anchors.Add(0);
                for (var a = 0; a + 1 < anchors.Count; a++)
                {
                    var length = 0f;
                    for (var i = anchors[a]; i < anchors[a + 1]; i++) length += Vector2.Distance(points[i], points[i + 1]);
                    var steps = Mathf.Max(1, Mathf.RoundToInt(length / spacing));
                    var at = anchors[a];
                    var passed = 0f;
                    for (var s = 1; s <= steps; s++)
                    {
                        var wanted = length * s / steps;
                        float part;
                        while (passed + (part = Vector2.Distance(points[at], points[at + 1])) < wanted && at + 1 < anchors[a + 1])
                        {
                            passed += part;
                            at++;
                        }
                        line._points.Add(s == steps ? points[anchors[a + 1]] : Vector2.Lerp(points[at], points[at + 1], part > 0f ? (wanted - passed) / part : 0f));
                    }
                    line.Anchors.Add(line._points.Count - 1);
                }
                return line;
            }

            /// <summary>The routes from each stop to the next as one smooth line.</summary>
            internal static Line Through(List<Vector2> stops, List<Vector2>[] ways)
            {
                var points = new List<Vector2> { stops[0] };
                var anchors = new List<int> { 0 };
                foreach (var way in ways)
                {
                    points.AddRange(way);
                    anchors.Add(points.Count - 1);
                }
                var line = Along(points, anchors, SPACING);
                line.Smooth(ROUTE_SMOOTH, stops);
                return line;
            }

            /// <summary>Runs straight on from the last point for up to this many metres, while the places it comes to are allowed.</summary>
            internal void Extend(float metres, Predicate<Vector2> allowed)
            {
                var direction = Direction(_points.Count - 1);
                for (var length = SPACING; length <= metres && allowed(_points[^1] + direction * SPACING); length += SPACING) _points.Add(_points[^1] + direction * SPACING);
                Anchors[^1] = _points.Count - 1;
            }

            internal Vector2 At(float index)
            {
                var i = Mathf.Clamp(Mathf.FloorToInt(index), 0, _points.Count - 2);
                return Vector2.Lerp(_points[i], _points[i + 1], index - i);
            }

            internal Vector2 Direction(int i)
            {
                var along = _points[Math.Min(i + 1, _points.Count - 1)] - _points[Math.Max(i - 1, 0)];
                return along.sqrMagnitude > 0f ? along.normalized : Vector2.right;
            }

            internal int Nearest(Vector2 place)
            {
                var nearest = 0;
                for (var i = 1; i < _points.Count; i++)
                    if ((_points[i] - place).sqrMagnitude < (_points[nearest] - place).sqrMagnitude) nearest = i;
                return nearest;
            }

            /// <summary>Points to the nearest node, along the line.</summary>
            internal int FromNode(int i)
            {
                var nearest = int.MaxValue;
                foreach (var anchor in Anchors) nearest = Math.Min(nearest, Math.Abs(anchor - i));
                return nearest;
            }

            /// <summary>The number, from 1, of the last node at or before a point.</summary>
            internal int NodeAt(int i)
            {
                var node = 1;
                while (node < Anchors.Count - 1 && Anchors[node] <= i) node++;
                return node;
            }

            /// <summary>Index of the node nearest to a point along the line.</summary>
            internal int Nearest(int i)
            {
                var node = 0;
                while (node < Anchors.Count - 1 && Anchors[node + 1] - i < i - Anchors[node]) node++;
                return node;
            }

            /// <summary>The widths at the nodes spread evenly along the line between them.</summary>
            internal float[] Spread(List<float> sizes)
            {
                var widths = new float[Count];
                for (var a = 0; a + 1 < Anchors.Count; a++)
                    for (var i = Anchors[a]; i <= Anchors[a + 1]; i++)
                        widths[i] = Mathf.Lerp(sizes[a], sizes[a + 1], SmoothStep(0f, 1f, (float)(i - Anchors[a]) / Math.Max(Anchors[a + 1] - Anchors[a], 1)));
                return widths;
            }

            /// <summary>Rounds the line over about this many metres, still passing through every stop, or only the first and last.</summary>
            internal void Smooth(float metres, List<Vector2> stops, bool all = true)
            {
                var radius = Math.Max(1, Mathf.RoundToInt(metres / SPACING));
                for (var pass = 0; pass < 2; pass++)
                {
                    var old = _points.ToArray();
                    for (var i = 0; i < old.Length; i++)
                    {
                        // Narrower near the ends, so they stay where they are.
                        var reach = Math.Min(radius, Math.Min(i, old.Length - 1 - i));
                        var sum = Vector2.zero;
                        for (var d = -reach; d <= reach; d++) sum += old[i + d] - old[i];
                        _points[i] = old[i] + sum / (2 * reach + 1);
                    }
                }
                var missed = new Vector2[Anchors.Count];
                for (var a = 0; a < missed.Length; a++) missed[a] = all || a == 0 || a == missed.Length - 1 ? stops[a] - _points[Anchors[a]] : Vector2.zero;
                for (var a = 0; a + 1 < Anchors.Count; a++)
                    for (var i = Anchors[a]; i <= Anchors[a + 1] && (i < Anchors[a + 1] || a + 2 == Anchors.Count); i++)
                        _points[i] += Vector2.Lerp(missed[a], missed[a + 1], SmoothStep(0f, 1f, (float)(i - Anchors[a]) / Math.Max(Anchors[a + 1] - Anchors[a], 1)));
            }

            /// <summary>Opens bends tighter than the channel can turn, then spaces the points evenly again.</summary>
            internal Line Open(List<float> sizes, List<Vector2> stops)
            {
                var line = Along(_points, Anchors, SPACING);
                for (var pass = 0; pass < 24; pass++)
                {
                    var widths = line.Spread(sizes);
                    var tight = false;
                    for (var i = 0; i < line.Count && !tight; i++) tight = Mathf.Abs(line.Bend(i, 1f)) * (0.5f * widths[i] + 2f) > 0.8f;
                    if (!tight) break;
                    // A bend that stays tight has a node at its tip: cut the corner instead of turning on the spot.
                    line.Smooth(4f + pass, stops, pass < 4);
                    line = Along(line._points, line.Anchors, SPACING);
                }
                return line;
            }

            /// <summary>Half the width over the radius of the bend, above 0 to the left, held to -1..1.</summary>
            internal float Bend(int i, float halfWidth)
            {
                int a = Math.Max(i - 3, 0), b = Math.Min(i + 3, _points.Count - 1);
                if (i - a < 1 || b - i < 1) return 0f;
                Vector2 before = _points[i] - _points[a], after = _points[b] - _points[i];
                var turn = Mathf.Atan2(before.x * after.y - before.y * after.x, Vector2.Dot(before, after));
                return Mathf.Clamp(turn / Mathf.Max(0.5f * (before.magnitude + after.magnitude), 0.1f) * halfWidth, -1f, 1f);
            }

            /// <summary>True when the line comes back within this many metres of itself.</summary>
            internal bool Touches(float metres)
            {
                var skip = Mathf.CeilToInt(2.5f * metres / SPACING);
                for (var i = 0; i < Count; i++)
                    for (var k = i + skip; k < Count; k++)
                    {
                        var apart = (_points[i] - _points[k]).magnitude;
                        if (apart < metres) return true;
                        k += Math.Max(0, Mathf.FloorToInt((apart - metres) / SPACING) - 1);   // nothing nearer than that many points on
                    }
                return false;
            }
        }

        // The cheapest entry first.
        private sealed class Heap
        {
            private readonly List<(float Key, int Value)> _items = new();

            internal void Push(float key, int value)
            {
                _items.Add((key, value));
                for (var i = _items.Count - 1; i > 0 && _items[i].Key < _items[(i - 1) / 2].Key; i = (i - 1) / 2)
                    (_items[i], _items[(i - 1) / 2]) = (_items[(i - 1) / 2], _items[i]);
            }

            internal bool Pop(out float key, out int value)
            {
                key = 0f;
                value = 0;
                if (_items.Count == 0) return false;
                (key, value) = _items[0];
                _items[0] = _items[^1];
                _items.RemoveAt(_items.Count - 1);
                for (var i = 0; ;)
                {
                    int left = 2 * i + 1, right = left + 1, least = i;
                    if (left < _items.Count && _items[left].Key < _items[least].Key) least = left;
                    if (right < _items.Count && _items[right].Key < _items[least].Key) least = right;
                    if (least == i) return true;
                    (_items[i], _items[least]) = (_items[least], _items[i]);
                    i = least;
                }
            }
        }
    }
}
