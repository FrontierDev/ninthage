using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// A cave's stream, as the surface rivers are made: it finds its way down the floor from where it rises to where it ends, and its
    /// level only ever falls. Like an upland brook it is carved down into the floor: a channel with upright rock edges a little
    /// above the water and a bed that is deepest in the middle, so a player wades across and steps out. The shell is made finer
    /// round the channel and the lake's edge and laid on <see cref="Shape"/>, so the cut is sharp and its lip is rounded. Where the way climbs, the floor round it is first cut down to the stream's level, with
    /// banks that can be walked up. It ends in a lake. Falls are where the level drops steeply. The water is a mesh for the Ninth
    /// Age/Water shader, like a tile's rivers and lakes.
    /// </summary>
    internal sealed class CaveWater
    {
        internal const float DEPTH = 0.5f;          // metres of water in the middle of the channel: a player wades across
        internal const int REFINE = 2;              // times the shell's triangles are halved round the channel: 1.5 m down to 0.375 m
        private const float REFINE_REACH = 1.6f;    // metres beyond the channel's and the lake's edge that the shell is made finer
        private const float LIP_ROUND = 0.3f;       // metres over which the lip of the cut is rounded
        private static readonly float[] PROBES = { -2.4f, -1.4f, 1.4f, 2.4f };   // metres either side of the middle that the floor is measured
        private const float RIM_PROBE = 0.8f;       // metres beyond the lake's edge that the floor round it is measured
        private const int RIM_PROBES = 16;
        private const float MOST_TOP = 3f;          // the most the highest floor beside the water is taken to rise over it
        private const float PROBE_DROP = 0.8f;      // the most a side may lower that measure under the floor in the middle (a ledge)
        private const float PROBE_STEP = 0.1f;      // metres between the samples down a column when the floor is measured
        private const int SMOOTH_POINTS = 3;        // course points either side over which the measured floor is averaged
        private const float BUCKET = 4f;            // metres along a side of the squares the course is sorted into for lookups
        internal const float OPEN = 1.6f;           // metres from the middle within which the channel is open, at the most
        private const float SUNK = 0.3f;            // metres the water lies under the floor beside it: the channel's edge
        private const float EDGE_DEPTH = 0.2f;      // metres of water at the channel's sides
        private const float HALF = 1.1f;            // half the channel's width at the water
        private const float LEAN = 0.25f;           // how far its edges lean back, in metres out for each metre up
        private const float MEANDER = 0.25f;        // metres its edges wander in and out
        private const float BANK_SLOPE = 0.45f;     // rise over run of the banks where the floor is cut down, so they can be walked up
        private const float BANK_FROM = 1.7f;       // metres from the middle where those banks begin
        private const float OVER = 1f;              // metres above the floor that a cut reaches, so it opens into the passage
        private const float SPEED = 0.6f;           // metres a second the stream runs
        private const float FALL_DROP = 1.2f;       // a drop of more than this within FALL_RUN metres is a fall
        private const float FALL_RUN = 3f;
        private const float LAKE_DEPTH = 1.3f;      // metres of water in the middle of the lake
        private const float LAKE_MOST = 12f;        // the largest lake's radius
        private const int LAKE_SIDES = 32;
        private const int DEPTH_SIDE = 128;         // texels along each side of the depth map
        private const float STEP = 1f;              // metres between points of the course
        private const float MOST_REACH = 10f;       // the furthest the banks reach from the middle
        private const float MOST_HELD = 1.5f;       // the deepest the floor may be cut down where the way climbs
        private const float BELOW = 3f;             // metres under and over a point's level in which it shapes the rock,
        private const float ABOVE = 2.5f;           // so a stream on one level never cuts through to its course on another
        private const float CENTRE_HEIGHT = 1f;     // metres over the floor at which the walls either side are found, to keep the course
        private const float CENTRE_REACH = 14f;     // in the middle of the way: no further than this either side,
        private const float CENTRE_STEP = 0.25f;    // looked for in steps of this
        private const int CENTRE_SMOOTH = 4;        // passes that even out the moves along the course
        private const float WALL_RISE = 0.8f;       // a side measure that rises more than this for each metre out is a wall, not the floor
        private static readonly float[] OVERHEAD = { 1f, 2f, 3.5f };   // metres over a place where the rock before the water is looked at:
        private const float OVERHEAD_FADE = 0.5f;   // the water only cuts rock that has open air over it, so it never undercuts a wall
        private const float OVERHEAD_PUSH = 3f;     // metres a cut is pushed back where rock stands over it
        private const float JOINS = 2.7f;           // metres from the stream within which a second stream from another spring joins it

        /// <summary>The course, about every metre: where the channel's middle is, and the level of the floor beside it (the water lies SUNK under it).</summary>
        internal readonly List<Vector3> Course = new();
        /// <summary>The floor's height under each point of the course before the bed was cut: where the level is held below it, the banks reach further.</summary>
        internal readonly List<float> Ground = new();
        /// <summary>The streams from the cave's other springs (Cave.Springs), each ending where it joins this one.</summary>
        internal readonly List<CaveWater> Tributaries = new();
        /// <summary>What could not be done for those, one sentence each.</summary>
        internal readonly List<string> Notes = new();
        private CaveField _field;                               // the field before any water cut it, from Settle,
        private float[] _before;                                // and its values then
        private uint _seed;
        private float[] _run;                                   // metres along the course to each point, from Settle
        private float[] _top;                                   // the highest floor beside each course point, from Settle
        private float[] _rim;                                   // the floor round the lake, every 360/RIM_PROBES degrees, from Settle
        private Dictionary<Vector2Int, List<int>> _buckets;     // the stretches of course near each square, from Settle
        /// <summary>The middle of the lake at the end, and its radius (0 for none). Its floor level is the course's last.</summary>
        internal Vector3 Lake;
        internal float LakeRadius;

        /// <summary>
        /// Works out the stream of a cave over its floor, or returns null with the reason when the cave has none or no way down was
        /// found. It rises in the chamber the cave names, or the highest one, or at the mouth where a river runs in from outside; it
        /// ends in a lake in the chamber the cave names, or the lowest one roomy enough, or runs out of the mouth.
        /// </summary>
        internal static CaveWater Plan(Cave cave, CaveFloor floor, CaveMouth mouth, out string problem)
        {
            problem = null;
            if (!cave.Stream || cave.Chambers.Count == 0) return null;
            int from = cave.StreamFrom, to = cave.StreamTo;
            var fromMouth = from == CaveDocument.MOUTH && mouth != null;
            var toMouth = to == CaveDocument.MOUTH && mouth != null && !fromMouth;
            if (!fromMouth && (from < 0 || from >= cave.Chambers.Count)) from = Highest(cave);
            // The chamber it was told to end in, or else the roomy ones from the lowest up, until one can be reached.
            var ends = new List<int>();
            if (!toMouth && to >= 0 && to < cave.Chambers.Count && to != from) ends.Add(to);
            else if (!toMouth) ends = Lowest(cave, fromMouth ? -1 : from);
            if (!toMouth && ends.Count == 0)
            {
                problem = "No chamber is roomy enough for the stream's lake (16 m across).";
                return null;
            }
            var source = fromMouth ? mouth.Inside : cave.Chambers[from].Floor;
            var start = floor.Nearest(source, 8f);
            CaveWater water = null;
            problem = "No way down was found for the stream.";
            foreach (var end in toMouth ? new List<int> { -1 } : ends)
            {
                var sink = end < 0 ? mouth.Inside : cave.Chambers[end].Floor;
                if (sink.y > source.y + 0.5f)
                {
                    problem = toMouth ? "The stream can only run out of the mouth from a chamber above the mouth." : "The stream would have to run uphill to where it ends.";
                    continue;
                }
                // Downhill is cheap; every metre of climb costs as much as eight of going on, so it climbs only where it must.
                var route = floor.Route(start, floor.Nearest(sink, 8f), (a, b) => floor.Length(a, b) + 8f * Mathf.Max(0f, floor.Points[b].y - floor.Points[a].y));
                if (route == null || route.Count < 4) continue;
                water = Follow(floor, route);
                if (water != null)
                {
                    to = end;
                    break;
                }
                problem = "The only ways down climb too far: the stream would cut a trench. Choose other chambers for it.";
            }
            if (water == null) return null;
            problem = null;
            water.Tribute(cave, floor, mouth, start, toMouth ? -1 : to);
            Smooth(water.Course);
            water.Lake = water.Course[water.Course.Count - 1];
            if (!toMouth) water.LakeRadius = Mathf.Min(LAKE_MOST, 0.3f * Mathf.Min(cave.Chambers[to].Size.x, cave.Chambers[to].Size.z));
            else
            {
                // On out of the portal, where the river on the land takes it up.
                water.Course.Add(new Vector3(mouth.Outside.x, Mathf.Min(water.Course[water.Course.Count - 1].y, mouth.Outside.y), mouth.Outside.z));
                water.Ground.Add(mouth.Outside.y);
            }
            return water;
        }

        // A stream from each of the cave's other springs, down the floor to where it meets this one's course (or its lake): the same
        // way down as this one's, cut short where it comes within JOINS of it.
        private void Tribute(Cave cave, CaveFloor floor, CaveMouth mouth, int mainStart, int end)
        {
            if (cave.Springs == null) return;
            var sink = end < 0 ? mouth?.Inside ?? Course[Course.Count - 1] : cave.Chambers[end].Floor;
            var to = floor.Nearest(sink, 8f);
            var done = new HashSet<int> { cave.StreamFrom };
            foreach (var spring in cave.Springs)
            {
                if (!done.Add(spring)) continue;
                var fromMouth = spring == CaveDocument.MOUTH && mouth != null;
                if (!fromMouth && (spring < 0 || spring >= cave.Chambers.Count)) continue;
                var name = fromMouth ? "the first mouth" : $"the chamber at node {cave.Chambers[spring].Node + 1}";
                var source = fromMouth ? mouth.Inside : cave.Chambers[spring].Floor;
                var start = floor.Nearest(source, 8f);
                if (start == mainStart) continue;
                var route = floor.Route(start, to, (a, b) => floor.Length(a, b) + 8f * Mathf.Max(0f, floor.Points[b].y - floor.Points[a].y));
                var tributary = route != null && route.Count >= 4 ? Follow(floor, route) : null;
                if (tributary == null)
                {
                    Notes.Add($"No way down was found for the stream from {name}.");
                    continue;
                }
                // Cut short where it meets this course, and ended on it.
                for (var i = 0; i < tributary.Course.Count; i++)
                {
                    var point = tributary.Course[i];
                    var meets = -1;
                    for (var j = 0; j < Course.Count && meets < 0; j++)
                        if (Mathf.Abs(Course[j].y - point.y) < BELOW && new Vector2(Course[j].x - point.x, Course[j].z - point.z).magnitude < JOINS) meets = j;
                    if (meets < 0) continue;
                    if (i < 2)
                    {
                        tributary.Course.Clear();
                        break;
                    }
                    tributary.Course.RemoveRange(i, tributary.Course.Count - i);
                    tributary.Ground.RemoveRange(i, tributary.Ground.Count - i);
                    tributary.Course.Add(Course[meets]);
                    tributary.Ground.Add(Ground[meets]);
                    break;
                }
                if (tributary.Course.Count < 3)
                {
                    Notes.Add($"The stream from {name} would join the main one at once, so it was left out.");
                    continue;
                }
                Smooth(tributary.Course);
                Tributaries.Add(tributary);
            }
        }

        // The course along a route, about every metre, its level only ever falling; null where that would cut the bed more than
        // MOST_HELD below the floor, as it must where the way climbs.
        private static CaveWater Follow(CaveFloor floor, List<int> route)
        {
            var water = new CaveWater();
            var last = floor.Points[route[0]];
            water.Course.Add(last);
            water.Ground.Add(last.y);
            var level = last.y;
            for (var i = 1; i < route.Count; i++)
            {
                var point = floor.Points[route[i]];
                level = Mathf.Min(level, point.y);
                if (point.y - level > MOST_HELD) return null;
                if ((point - last).magnitude < STEP && i < route.Count - 1) continue;
                water.Course.Add(new Vector3(point.x, level, point.z));
                water.Ground.Add(point.y);
                last = point;
            }
            return water;
        }

        // Rounds the course's corners from side to side; the level is left as it is (only ever falling).
        private static void Smooth(List<Vector3> course)
        {
            for (var pass = 0; pass < 3; pass++)
                for (var i = 1; i + 1 < course.Count; i++)
                {
                    var middle = (course[i - 1] + course[i + 1]) * 0.5f;
                    course[i] = new Vector3(Mathf.Lerp(course[i].x, middle.x, 0.5f), course[i].y, Mathf.Lerp(course[i].z, middle.z, 0.5f));
                }
        }

        private static int Highest(Cave cave)
        {
            var best = 0;
            for (var i = 1; i < cave.Chambers.Count; i++)
                if (cave.Chambers[i].Floor.y > cave.Chambers[best].Floor.y) best = i;
            return best;
        }

        // The chambers other than the source whose floors are wide enough for a lake, lowest first.
        private static List<int> Lowest(Cave cave, int from)
        {
            var found = new List<int>();
            for (var i = 0; i < cave.Chambers.Count; i++)
                if (i != from && Mathf.Min(cave.Chambers[i].Size.x, cave.Chambers[i].Size.z) >= 16f) found.Add(i);
            found.Sort((a, b) => cave.Chambers[a].Floor.y.CompareTo(cave.Chambers[b].Floor.y));
            return found;
        }

        // The point of the course a place is nearest, seen from above, among those within BELOW and ABOVE of it: how far it is
        // from the middle, and the floor level there. False where no point is.
        private bool Nearest(Vector3 place, float reach, out float aside, out float level, out float along) => Nearest(place, reach, out aside, out level, out along, out _);

        private bool Nearest(Vector3 place, float reach, out float aside, out float level, out float along, out float top)
        {
            aside = float.MaxValue;
            level = 0f;
            along = 0f;
            top = 0f;
            if (_buckets != null && reach <= HALF + REFINE_REACH + 2f)
            {
                if (!_buckets.TryGetValue(Bucket(place), out var near)) return false;
                foreach (var i in near) Segment(i, place, reach, ref aside, ref level, ref along, ref top);
                return aside < float.MaxValue;
            }
            for (var i = 0; i + 1 < Course.Count; i++) Segment(i, place, reach, ref aside, ref level, ref along, ref top);
            return aside < float.MaxValue;
        }

        // One stretch of the course, from point i to the next, against the nearest found so far.
        private void Segment(int i, Vector3 place, float reach, ref float aside, ref float level, ref float along, ref float top)
        {
            Vector3 a = Course[i], b = Course[i + 1];
            if (place.y < Mathf.Min(a.y, b.y) - BELOW || place.y > Mathf.Max(a.y, b.y) + ABOVE) return;
            var ab = new Vector2(b.x - a.x, b.z - a.z);
            var ap = new Vector2(place.x - a.x, place.z - a.z);
            var t = ab.sqrMagnitude > 1e-6f ? Mathf.Clamp01(Vector2.Dot(ap, ab) / ab.sqrMagnitude) : 0f;
            var distance = (ap - ab * t).magnitude;
            if (distance >= aside || distance > reach) return;
            aside = distance;
            level = Mathf.Lerp(a.y, b.y, t);
            along = (_run != null ? _run[i] : i * STEP) + ab.magnitude * t;
            top = _top != null ? Mathf.Lerp(_top[i], _top[i + 1], t) : level;
        }

        /// <summary>
        /// How far a place is from the channel's middle, seen from above, and the floor level beside the channel there, among the
        /// course near the place's height. False when it is further than <paramref name="reach"/>.
        /// </summary>
        internal bool Near(Vector3 place, out float aside, out float level)
        {
            if (Nearest(place, HALF + REFINE_REACH + 1f, out aside, out level, out _)) return true;
            foreach (var tributary in Tributaries)
                if (tributary.Near(place, out aside, out level)) return true;
            return false;
        }

        /// <summary>
        /// Cuts the coarse shell for the water: the lake's basin, and where the way climbs and the stream's level is held under the
        /// floor, the floor down to it with banks that can be walked up. The channel and the lake's edge are cut where the shell is
        /// laid (<see cref="Shape"/>). Water cuts the rock; paths never do.
        /// </summary>
        internal void Carve(CaveField field)
        {
            var low = float.MaxValue;
            var high = float.MinValue;
            for (var i = 0; i < Course.Count; i++)
            {
                low = Mathf.Min(low, Course[i].y - LAKE_DEPTH - BELOW);
                high = Mathf.Max(high, Mathf.Max(Course[i].y, Ground[i]) + MOST_TOP + OVER + ABOVE);
            }
            for (var z = 0; z < field.Z; z++)
                for (var x = 0; x < field.X; x++)
                    for (var y = 0; y < field.Y; y++)
                    {
                        var place = field.At(x, y, z);
                        if (place.y < low || place.y > high) continue;
                        var i = field.Index(x, y, z);
                        field.Cut(i, Open(place, Mathf.Min(Held(place), Basin(place))));
                    }
            foreach (var tributary in Tributaries) tributary.Carve(field);
        }

        // The cut where the level is held under the floor: open above the stream's floor level beside it, out to banks that rise at
        // BANK_SLOPE until they meet the old floor.
        private float Held(Vector3 place)
        {
            var best = float.MaxValue;
            for (var i = 0; i < Course.Count; i++)
            {
                var held = Ground[i] - Course[i].y;
                if (held < 0.1f) continue;
                var point = Course[i];
                var top = _top != null ? _top[i] : Ground[i];
                if (place.y < point.y - BELOW || place.y > top + OVER + ABOVE) continue;
                var reach = Mathf.Min(MOST_REACH, BANK_FROM + (held + 0.3f) / BANK_SLOPE);
                var dx = place.x - point.x;
                var dz = place.z - point.z;
                if (dx * dx + dz * dz > reach * reach) continue;
                var aside = Mathf.Sqrt(dx * dx + dz * dz);
                var floor = point.y + Mathf.Max(0f, aside - BANK_FROM) * BANK_SLOPE;
                best = Mathf.Min(best, Mathf.Max(floor - place.y, place.y - (top + OVER)));
            }
            return best;
        }

        // The lake's basin: open above a bowl LAKE_DEPTH deep under the water and, beyond its edge, above the lake's floor level,
        // with banks that rise from there at BANK_SLOPE where the floor was higher. The edge itself is cut by Shape.
        private float Basin(Vector3 place)
        {
            if (LakeRadius <= 0f || place.y < Lake.y - SUNK - LAKE_DEPTH - BELOW || place.y > Lake.y + MOST_TOP + OVER + ABOVE) return float.MaxValue;
            var away = new Vector2(place.x - Lake.x, place.z - Lake.z);
            var aside = away.magnitude;
            if (aside > LakeRadius + BANK_FROM + 2f) return float.MaxValue;
            return Mathf.Max(CoarseLakeBed(aside) - place.y, place.y - (Rim(away) + OVER));
        }

        private float LakeBed(float aside)
        {
            if (aside > LakeRadius) return Lake.y + (aside - LakeRadius) * BANK_SLOPE;
            var t = aside / LakeRadius;
            return Lake.y - SUNK - EDGE_DEPTH - (LAKE_DEPTH - EDGE_DEPTH) * (1f - t * t);
        }

        // The coarse grid's bowl: the lake's bed, but rising at 45 degrees to the floor at the edge, so its 1.5 m cells do not
        // smear the bowl out past the edge. Shape cuts the edge itself.
        private float CoarseLakeBed(float aside) => aside > LakeRadius ? LakeBed(aside) : Mathf.Max(LakeBed(aside), Lake.y - (LakeRadius - aside));

        // The channel's bed under a place this far from the middle, below a floor at this level: deepest in the middle.
        private static float ChannelBed(float aside, float level)
        {
            var t = Mathf.Clamp01(aside / HALF);
            return level - SUNK - DEPTH + (DEPTH - EDGE_DEPTH) * t * t;
        }

        /// <summary>
        /// Sets the levels from the floor the shell really has, before the water cuts it (<see cref="Carve"/>). The lake lies at
        /// the lowest floor just round its edge. Each course point's floor (<see cref="Ground"/>) is the lowest of the floor in the
        /// middle and at PROBES either side (a side no more than PROBE_DROP under the middle, so a ledge beside the stream does
        /// not count); its level is that averaged over SMOOTH_POINTS either side, never over the floor there, only ever falling
        /// and never under the lake. So the water always lies SUNK under the floor beside it, and where the floor rises the level
        /// is held under it. Also keeps the seed the channel's edges wander by, and sorts the course into squares for
        /// <see cref="Shape"/> and <see cref="Levels"/>.
        /// </summary>
        internal void Settle(CaveField field, uint seed)
        {
            _seed = seed;
            _field = field;
            _before ??= (float[])field.Values.Clone();
            if (Course.Count < 2) return;
            Centre(field);
            if (LakeRadius > 0f)
            {
                var rim = float.MaxValue;
                _rim = new float[RIM_PROBES];
                for (var k = 0; k < RIM_PROBES; k++)
                {
                    var angle = k * Mathf.PI * 2f / RIM_PROBES;
                    _rim[k] = Floor(field, Lake + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * (LakeRadius + RIM_PROBE), Lake.y);
                    if (!float.IsNaN(_rim[k])) rim = Mathf.Min(rim, _rim[k]);
                }
                if (rim < float.MaxValue) Lake = new Vector3(Lake.x, rim, Lake.z);
                for (var k = 0; k < RIM_PROBES; k++) _rim[k] = float.IsNaN(_rim[k]) ? Lake.y : Mathf.Clamp(_rim[k], Lake.y, Lake.y + MOST_TOP);
            }
            var measured = new float[Course.Count];
            var highest = new float[Course.Count];
            for (var i = 0; i < Course.Count; i++)
            {
                var point = Course[i];
                var ahead = Course[Mathf.Min(i + 1, Course.Count - 1)] - Course[Mathf.Max(i - 1, 0)];
                var side = new Vector3(-ahead.z, 0f, ahead.x);
                side = side.sqrMagnitude > 1e-6f ? side.normalized : Vector3.right;
                var middle = Floor(field, point, point.y);
                if (float.IsNaN(middle)) { measured[i] = highest[i] = point.y; continue; }
                var lowest = middle;
                highest[i] = middle;
                foreach (var probe in PROBES)
                {
                    var floor = Floor(field, point + side * probe, point.y);
                    if (float.IsNaN(floor) || floor - middle > Mathf.Abs(probe) * WALL_RISE) continue;   // a wall, not the floor beside the water
                    lowest = Mathf.Min(lowest, Mathf.Max(floor, middle - PROBE_DROP));
                    highest[i] = Mathf.Max(highest[i], floor);
                }
                measured[i] = lowest;
            }
            var level = float.MaxValue;
            _top = new float[Course.Count];
            for (var i = 0; i < Course.Count; i++)
            {
                var sum = 0f;
                var count = 0;
                for (var j = Mathf.Max(0, i - SMOOTH_POINTS); j <= Mathf.Min(Course.Count - 1, i + SMOOTH_POINTS); j++)
                {
                    sum += measured[j];
                    count++;
                }
                level = Mathf.Min(level, Mathf.Min(sum / count, measured[i]));
                if (LakeRadius > 0f) level = Mathf.Max(level, Lake.y);
                var point = Course[i];
                point.y = level;
                Course[i] = point;
                Ground[i] = Mathf.Max(measured[i], level);
                _top[i] = Mathf.Clamp(highest[i], level, level + MOST_TOP);
            }
            _run = new float[Course.Count];
            _buckets = new Dictionary<Vector2Int, List<int>>();
            var reach = HALF + REFINE_REACH + 2f;
            for (var i = 0; i + 1 < Course.Count; i++)
            {
                Vector3 a = Course[i], b = Course[i + 1];
                _run[i + 1] = _run[i] + new Vector2(b.x - a.x, b.z - a.z).magnitude;
                var from = Bucket(Vector3.Min(a, b) - new Vector3(reach, 0f, reach));
                var to = Bucket(Vector3.Max(a, b) + new Vector3(reach, 0f, reach));
                for (var z = from.y; z <= to.y; z++)
                    for (var x = from.x; x <= to.x; x++)
                    {
                        var key = new Vector2Int(x, z);
                        if (!_buckets.TryGetValue(key, out var list)) _buckets[key] = list = new List<int>();
                        list.Add(i);
                    }
            }

            // The other springs' streams, from the same floor, each kept no lower than this one where it joins it.
            for (var k = 0; k < Tributaries.Count; k++)
            {
                var tributary = Tributaries[k];
                tributary._before = _before;
                tributary.Settle(field, seed + 7919u * (uint)(k + 1));
                var end = tributary.Course[tributary.Course.Count - 1];
                var joins = Nearest(end, JOINS + 1f, out _, out var joinLevel, out _) ? joinLevel : end.y;
                for (var i = 0; i < tributary.Course.Count; i++)
                {
                    var point = tributary.Course[i];
                    if (point.y >= joins) continue;
                    point.y = joins;
                    tributary.Course[i] = point;
                    tributary.Ground[i] = Mathf.Max(tributary.Ground[i], joins);
                }
            }
        }

        // Moves the course into the middle of the way, level, between the walls found CENTRE_HEIGHT over the floor either side:
        // the way down the floor hugs the inside of every bend, and a channel cut there would undercut that wall. The moves are
        // evened out along the course; its two ends stay where they are (the spring, and the lake or the mouth).
        private void Centre(CaveField field)
        {
            var moves = new Vector3[Course.Count];
            for (var i = 1; i + 1 < Course.Count; i++)
            {
                var ahead = Course[i + 1] - Course[i - 1];
                var side = new Vector3(-ahead.z, 0f, ahead.x);
                if (side.sqrMagnitude < 1e-6f) continue;
                side.Normalize();
                var height = Ground[i] + CENTRE_HEIGHT;
                float Clear(Vector3 direction)
                {
                    for (var d = CENTRE_STEP; d <= CENTRE_REACH; d += CENTRE_STEP)
                    {
                        var place = Course[i] + direction * d;
                        if (field.Sample(new Vector3(place.x, height, place.z)) >= 0f) return d;
                    }
                    return CENTRE_REACH;
                }
                float left = Clear(-side), right = Clear(side);
                moves[i] = side * ((right - left) * 0.5f);
            }
            for (var pass = 0; pass < CENTRE_SMOOTH; pass++)
                for (var i = 1; i + 1 < Course.Count; i++) moves[i] = Vector3.Lerp(moves[i], (moves[i - 1] + moves[i + 1]) * 0.5f, 0.5f);
            for (var i = 1; i + 1 < Course.Count; i++) Course[i] += moves[i];
        }

        // Pushes a cut back where the rock before the water stood over it, so the water only takes rock with open air over it:
        // it cuts down into floors, never sideways into a wall.
        private float Open(Vector3 place, float cut)
        {
            if (_before == null || cut > OVERHEAD_FADE) return cut;
            var above = float.MaxValue;
            foreach (var up in OVERHEAD) above = Mathf.Min(above, _field.Sample(_before, place + Vector3.up * up));
            return cut + (1f - Mathf.Clamp01(-above / OVERHEAD_FADE)) * OVERHEAD_PUSH;
        }

        // The floor under a place: where the field turns from open air to rock going down from ABOVE over a level to BELOW under
        // it; NaN where there is none.
        private static float Floor(CaveField field, Vector3 place, float level)
        {
            var before = field.Sample(new Vector3(place.x, level + ABOVE, place.z));
            for (var y = level + ABOVE - PROBE_STEP; y >= level - BELOW; y -= PROBE_STEP)
            {
                var value = field.Sample(new Vector3(place.x, y, place.z));
                if (before < 0f && value >= 0f) return y + PROBE_STEP * (value / (value - before));
                before = value;
            }
            return float.NaN;
        }

        private static Vector2Int Bucket(Vector3 place) => new(Mathf.FloorToInt(place.x / BUCKET), Mathf.FloorToInt(place.z / BUCKET));

        // The floor round the lake in a direction from its middle (x and z), between the measured ones.
        private float Rim(Vector2 away)
        {
            if (_rim == null) return Lake.y;
            var at = Mathf.Repeat(Mathf.Atan2(away.y, away.x) / (Mathf.PI * 2f) * RIM_PROBES, RIM_PROBES);
            var k = Mathf.FloorToInt(at) % RIM_PROBES;
            return Mathf.Lerp(_rim[k], _rim[(k + 1) % RIM_PROBES], at - Mathf.Floor(at));
        }

        /// <summary>How many times the shell's triangles are halved round a place: <see cref="REFINE"/> near the channel or the lake's edge, else 0.</summary>
        internal int Levels(Vector3 place)
        {
            foreach (var tributary in Tributaries)
                if (tributary.Levels(place) > 0) return REFINE;
            if (Nearest(place, HALF + REFINE_REACH, out _, out var level, out _, out var top) && place.y > level - SUNK - DEPTH - 1f && place.y < top + OVER + 0.5f)
                return REFINE;
            if (LakeRadius <= 0f || place.y < Lake.y - SUNK - LAKE_DEPTH - 1f || place.y > Lake.y + MOST_TOP + OVER + 0.5f) return 0;
            var away = new Vector2(place.x - Lake.x, place.z - Lake.z);
            if (Mathf.Abs(away.magnitude - LakeRadius) >= REFINE_REACH + 0.5f) return 0;
            return place.y < Rim(away) + OVER + 0.5f ? REFINE : 0;
        }

        /// <summary>
        /// The shell's final shape near the water, from the coarse field's value at a place: the channel and the lake's edge cut
        /// into it, joined with a lip rounded over LIP_ROUND. The channel's edges are upright rock that lean back a little and
        /// wander, the water lies SUNK under the floor beside it and its bed is deepest in the middle; the lake's edge is the same,
        /// round its bowl. Below 0 in the open air.
        /// </summary>
        internal float Shape(Vector3 place, float coarse)
        {
            var cut = float.MaxValue;
            if (Nearest(place, HALF + REFINE_REACH + 1f, out var aside, out var level, out var along, out var top))
            {
                var wander = MEANDER * CaveField.Noise(new Vector3(along / 6f, 0.5f, 0.5f), _seed);
                var side = HALF + wander + LEAN * Mathf.Max(0f, place.y - (level - SUNK - EDGE_DEPTH));
                cut = Mathf.Max(ChannelBed(aside, level) - place.y, Mathf.Max(aside - side, place.y - (top + OVER)));
            }
            if (LakeRadius > 0f && place.y > Lake.y - SUNK - LAKE_DEPTH - BELOW && place.y < Lake.y + MOST_TOP + OVER + ABOVE)
            {
                var away = new Vector2(place.x - Lake.x, place.z - Lake.z);
                var lakeAside = away.magnitude;
                if (lakeAside < LakeRadius + REFINE_REACH + 1f)
                {
                    var angle = Mathf.Atan2(away.y, away.x);
                    var wander = MEANDER * CaveField.Noise(new Vector3(angle * LakeRadius / 6f, 3.5f, 0.5f), _seed);
                    var edge = LakeRadius + wander + LEAN * Mathf.Max(0f, place.y - (Lake.y - SUNK - EDGE_DEPTH));
                    var bed = LakeBed(Mathf.Min(lakeAside, LakeRadius));
                    cut = Mathf.Min(cut, Mathf.Max(bed - place.y, Mathf.Max(lakeAside - edge, place.y - (Rim(away) + OVER))));
                }
            }
            var shaped = cut == float.MaxValue ? coarse : CaveShape.SmoothUnion(coarse, Open(place, cut), LIP_ROUND);
            foreach (var tributary in Tributaries) shaped = tributary.Shape(place, shaped);
            return shaped;
        }

        /// <summary>How near a place is to the water's edge: below 0 in the water, in metres. Paths keep away from it.</summary>
        internal float Distance(Vector3 place)
        {
            var best = float.MaxValue;
            foreach (var point in Course) best = Mathf.Min(best, new Vector2(place.x - point.x, place.z - point.z).magnitude - HALF);
            if (LakeRadius > 0f) best = Mathf.Min(best, new Vector2(place.x - Lake.x, place.z - Lake.z).magnitude - LakeRadius);
            foreach (var tributary in Tributaries) best = Mathf.Min(best, tributary.Distance(place));
            return best;
        }

        /// <summary>The water's surface for the Ninth Age/Water shader, with its depth map; null when it has none.</summary>
        internal (Mesh Mesh, Texture2D Depth) Surface(string name)
        {
            if (Course.Count < 2) return (null, null);
            var low = new Vector2(float.MaxValue, float.MaxValue);
            var high = new Vector2(float.MinValue, float.MinValue);
            void Grow(Vector3 p, float reach)
            {
                low = Vector2.Min(low, new Vector2(p.x - reach, p.z - reach));
                high = Vector2.Max(high, new Vector2(p.x + reach, p.z + reach));
            }
            var half = HALF + 0.1f;   // a little into the channel's edges, so the water's own edge never shows
            foreach (var point in Course) Grow(point, half + 1f);
            if (LakeRadius > 0f) Grow(Lake, LakeRadius + 1f);
            var size = high - low;

            var vertices = new List<Vector3>();
            var uvs = new List<Vector2>();
            var winds = new List<Vector2>();
            var flows = new List<Vector4>();
            var currents = new List<Vector4>();
            var normals = new List<Vector3>();
            var triangles = new List<int>();
            void Add(Vector3 place, Vector4 flow, Vector4 current, Vector3 normal)
            {
                vertices.Add(place);
                uvs.Add(new Vector2((place.x - low.x) / size.x, (place.z - low.y) / size.y));
                winds.Add(Vector2.zero);
                flows.Add(flow);
                currents.Add(current);
                normals.Add(normal);
            }

            // The stream: a strip, three vertices across, white where it falls.
            var seconds = 0f;
            for (var i = 0; i < Course.Count; i++)
            {
                var back = Course[Mathf.Max(i - 1, 0)];
                var ahead = Course[Mathf.Min(i + 1, Course.Count - 1)];
                var way = new Vector2(ahead.x - back.x, ahead.z - back.z);
                var run = way.magnitude;
                var direction = run > 1e-4f ? way / run : Vector2.up;
                var side = new Vector3(direction.y, 0f, -direction.x);
                var drop = 0f;
                for (var j = i; j < Course.Count && (Course[j] - Course[i]).magnitude < FALL_RUN; j++) drop = Course[i].y - Course[j].y;
                var white = Mathf.Clamp01(drop / FALL_DROP);
                if (i > 0) seconds += (Course[i] - Course[i - 1]).magnitude / SPEED;
                var fall = run > 1e-4f ? (back.y - ahead.y) / run : 0f;
                var normal = new Vector3(direction.x * fall, 1f, direction.y * fall).normalized;
                for (var k = -1; k <= 1; k++)
                    Add(Course[i] + side * (k * half) + Vector3.down * SUNK, new Vector4(seconds, k * half, white, 0f), new Vector4(direction.x * SPEED, direction.y * SPEED, half, 0f), normal);
                if (i == 0) continue;
                var row = vertices.Count - 3;
                var before = row - 3;
                for (var k = 0; k < 2; k++)
                {
                    triangles.Add(before + k); triangles.Add(row + k); triangles.Add(row + k + 1);
                    triangles.Add(before + k); triangles.Add(row + k + 1); triangles.Add(before + k + 1);
                }
            }

            // The lake: a flat fan at the stream's last level, still.
            if (LakeRadius > 0f)
            {
                var middle = vertices.Count;
                var surface = Lake + Vector3.down * SUNK;
                Add(surface, Vector4.zero, Vector4.zero, Vector3.up);
                for (var k = 0; k <= LAKE_SIDES; k++)
                {
                    var angle = k * Mathf.PI * 2f / LAKE_SIDES;
                    Add(surface + new Vector3(Mathf.Sin(angle), 0f, Mathf.Cos(angle)) * (LakeRadius + 0.3f), Vector4.zero, Vector4.zero, Vector3.up);
                    if (k == 0) continue;
                    triangles.Add(middle); triangles.Add(middle + k); triangles.Add(middle + k + 1);
                }
            }

            var mesh = new Mesh { name = name, indexFormat = vertices.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            mesh.SetVertices(vertices);
            mesh.SetUVs(0, uvs);
            mesh.SetUVs(1, winds);
            mesh.SetUVs(2, flows);
            mesh.SetUVs(3, currents);
            mesh.SetNormals(normals);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateBounds();

            // The depth map the shader reads: metres of water over 16, over the strip's square.
            var depths = new byte[DEPTH_SIDE * DEPTH_SIDE];
            for (var j = 0; j < DEPTH_SIDE; j++)
                for (var i = 0; i < DEPTH_SIDE; i++)
                {
                    var place = new Vector3(low.x + (i + 0.5f) / DEPTH_SIDE * size.x, 0f, low.y + (j + 0.5f) / DEPTH_SIDE * size.y);
                    var surface = Level(place, out var bed);
                    depths[j * DEPTH_SIDE + i] = float.IsNaN(surface) ? (byte)0 : (byte)Mathf.Clamp(Mathf.RoundToInt((surface - bed) / 16f * 255f), 0, 255);
                }
            var depth = new Texture2D(DEPTH_SIDE, DEPTH_SIDE, TextureFormat.R8, false, true) { name = "WaterDepth", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
            depth.SetPixelData(depths, 0);
            depth.Apply(false, false);
            return (mesh, depth);
        }

        // The water's level at a place, and the bed under it: the lake's, or the nearest course point's; NaN where there is no water.
        private float Level(Vector3 place, out float bed)
        {
            bed = 0f;
            var aside = LakeRadius > 0f ? new Vector2(place.x - Lake.x, place.z - Lake.z).magnitude : float.MaxValue;
            if (aside <= LakeRadius)
            {
                bed = LakeBed(aside);
                return Lake.y - SUNK;
            }
            var best = float.MaxValue;
            var level = float.NaN;
            foreach (var point in Course)
            {
                var distance = new Vector2(place.x - point.x, place.z - point.z).sqrMagnitude;
                if (distance >= best || distance > HALF * HALF) continue;
                best = distance;
                level = point.y;
            }
            if (float.IsNaN(level)) return level;
            bed = ChannelBed(Mathf.Sqrt(best), level);
            return level - SUNK;
        }
    }
}
