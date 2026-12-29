using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// Brings the roads of the world together. Every road finds its course by itself, over the bare land; this then lays copies of
    /// them that meet: an end that lies on or beside another road turns into it, and where two roads cross, the lesser one rises or
    /// falls to the greater one. Where a road fords a river it goes down into the water. What is previewed and what goes on the tiles are these copies. The saved roads are not
    /// changed, so moving one road only bends the ends of those that join it. The same roads always give the same copies.
    /// </summary>
    internal static class RoadLayout
    {
        /// <summary>An end this close to the edge of another road, in metres, joins it.</summary>
        internal const float JOIN_REACH = 8f;
        internal const float MIN_TURN = 4f, MAX_TURN = 60f, MIN_CORNER = 0.5f, MAX_CORNER = 12f;
        private const float MEET_HEIGHT = 6f;       // metres: roads further apart in height do not meet
        private const float MOST_TURN = 0.45f;      // share of a road that may turn at each end
        private const float SPACING = 1.5f;         // metres between the points of a turn
        private const float LEAST_ACROSS = 0.7f;    // sine of the smallest angle at which a road drawn slantwise comes in
        private const float MERGE_ACROSS = 0.34f;   // and of the one at which a merging road does
        private const float AT_END = 3f;            // metres from the other road's own end that count as its end
        private const float RAMP = 12f;             // metres at least over which a road comes to the level of another,
        private const float RAMP_SHARE = 0.6f;      // and the share of its steepest climb that this may add
        private const float CORNER_BLEND = 1.17f;   // Blend's width for each metre of a corner's radius
        private const int ROUNDS = 3;               // a road's level and how deep it has sunk depend on each other

        // A road that is being laid, and the roads its ends join.
        private sealed class Plan
        {
            internal Road Road;
            internal Rect Box;
            internal Plan Start, End;
            internal bool Begun;
        }

        // A place on a course: a share T of the way from point Index to the next, and its distance from what was asked for.
        private struct Place
        {
            internal int Index;
            internal float T, Distance;
        }

        // The world Y that a road's surface must have at a place, metres from its start.
        private struct Pin
        {
            internal float At, Level;
        }

        /// <summary>
        /// Copies of those <paramref name="roads"/> that have a course, in the same order, brought together where they meet.
        /// <paramref name="rivers"/> (may be null) are those on the tiles, for the fords.
        /// <paramref name="notes"/> (may be null) gets a sentence for each road that passes another too high up or too far down.
        /// </summary>
        internal static List<Road> Lay(IReadOnlyList<Road> roads, IReadOnlyList<WaterBody> rivers, List<(int ID, string Text)> notes = null)
        {
            var plans = new List<Plan>();
            foreach (var road in roads)
            {
                if (road.Course == null || road.Course.Count < 2) continue;
                var box = road.Bounds();
                var beside = 0.5f * road.Width + JOIN_REACH;
                plans.Add(new Plan { Road = road.Copy(), Box = Rect.MinMaxRect(box.xMin - beside, box.yMin - beside, box.xMax + beside, box.yMax + beside) });
            }
            var laid = plans.ConvertAll(plan => plan.Road);
            foreach (var plan in plans)
            {
                plan.Start = Target(plan, true, plans);
                plan.End = Target(plan, false, plans);
            }
            // Of two ends that meet, the lesser road's joins the other.
            foreach (var plan in plans)
            {
                if (plan.Start != null && Outranks(plan.Road, plan.Start.Road) && Faces(plan, true, plan.Start)) plan.Start = null;
                if (plan.End != null && Outranks(plan.Road, plan.End.Road) && Faces(plan, false, plan.End)) plan.End = null;
            }
            foreach (var plan in plans) LayOut(plan, plans, rivers, notes);
            return laid;
        }

        /// <summary>Whether two laid copies of a road are alike in all that <see cref="Lay"/> decides.</summary>
        internal static bool Same(Road a, Road b)
        {
            if (a.StartAt != b.StartAt || a.EndAt != b.EndAt || a.Course.Count != b.Course.Count || a.Meets.Count != b.Meets.Count) return false;
            for (var i = 0; i < a.Meets.Count; i++)
                if (a.Meets[i].ID != b.Meets[i].ID || a.Meets[i].Corner != b.Meets[i].Corner) return false;
            for (var i = 0; i < a.Course.Count; i++)
                if (a.Course[i].Position != b.Course[i].Position || a.Course[i].Level != b.Course[i].Level || a.Course[i].HalfWidth != b.Course[i].HalfWidth) return false;
            return true;
        }

        /// <summary>Whether road <paramref name="a"/> runs on through <paramref name="b"/> where they meet: the better kind does, then the wider road, then the older one.</summary>
        internal static bool Outranks(Road a, Road b)
            => a.Kind != b.Kind ? a.Kind > b.Kind : a.Width != b.Width ? a.Width > b.Width : a.ID < b.ID;

        /// <summary>Metres over which an end turns into the road it joins, when that is not set by hand.</summary>
        internal static float NormalTurn(Road road) => Mathf.Clamp(2.5f * road.MinRadius, 8f, 30f);

        /// <summary>Radius of the corners where a road meets another, when that is not set by hand.</summary>
        internal static float NormalCorner(Road road) => Mathf.Clamp(0.8f * road.Width, 1f, 8f);

        /// <summary>Radius of the corners between two laid roads; 0 when they do not meet.</summary>
        internal static float Corner(Road a, Road b)
        {
            foreach (var meet in a.Meets)
                if (meet.ID == b.ID) return meet.Corner;
            return 0f;
        }

        /// <summary>Metres beyond a laid road's edge that corners can reach.</summary>
        internal static float Broad(Road road)
        {
            var widest = 0f;
            foreach (var meet in road.Meets) widest = Mathf.Max(widest, meet.Corner);
            return CORNER_BLEND * widest;
        }

        /// <summary>Metres to the edge of two roads together, from the metres to the edge of each (negative on a road): their corners are rounded to <paramref name="radius"/>.</summary>
        internal static float Blend(float a, float b, float radius)
        {
            var width = CORNER_BLEND * radius;
            if (width <= 0f) return Mathf.Min(a, b);
            var near = Mathf.Max(0f, width - Mathf.Abs(a - b)) / width;
            return Mathf.Min(a, b) - 0.25f * width * near * near;
        }

        /// <summary>
        /// Whether a stone of <paramref name="road"/> would lie in another road that it meets. <paramref name="place"/> is its middle and
        /// <paramref name="over"/> the metres from there to its own road's edge, above 0 for a kerb beside it. A kerb gives way to every
        /// road, a slab only to a greater one.
        /// </summary>
        internal static bool Covered(IReadOnlyList<Road> roads, Road road, Vector2 place, float over)
        {
            const float SLAB = 0.2f;    // metres to another road's edge at which a slab still reaches into it
            foreach (var meet in road.Meets)
                foreach (var other in roads)
                {
                    if (other.ID != meet.ID || over <= 0f && !Outranks(other, road)) continue;
                    var beyond = Over(other, place);
                    if (over > 0f ? Blend(over, beyond, meet.Corner) < 0f : beyond < SLAB) return true;
                }
            return false;
        }

        /// <summary>
        /// Whether <paramref name="position"/>, whose nearest place on the course is a share <paramref name="t"/> of the way from point
        /// <paramref name="index"/> to the next, lies past an end that runs into the middle of another road. There is nothing of this
        /// road there, so that it does not bulge out on that road's far side.
        /// </summary>
        internal static bool Past(Road road, int index, float t, Vector2 position)
        {
            var course = road.Course;
            if (road.StartInto && index == 0 && t <= 0f && Vector2.Dot(position - course[0].Position, course[1].Position - course[0].Position) < 0f) return true;
            return road.EndInto && index == course.Count - 2 && t >= 1f && Vector2.Dot(position - course[^1].Position, course[^1].Position - course[^2].Position) > 0f;
        }

        // Metres from a road's edge; negative on the road.
        private static float Over(Road road, Vector2 position)
        {
            var place = Nearest(road.Course, position);
            return Past(road, place.Index, place.T, position) ? float.PositiveInfinity : place.Distance - Half(road.Course, place);
        }

        // The road that an end joins: the nearest one within JOIN_REACH, or null.
        private static Plan Target(Plan plan, bool atStart, List<Plan> plans)
        {
            var road = plan.Road;
            if ((atStart ? road.Start : road.End).Apart) return null;
            var end = atStart ? road.Course[0] : road.Course[^1];
            Plan best = null;
            var least = JOIN_REACH;
            foreach (var other in plans)
            {
                if (other == plan || !other.Box.Contains(end.Position)) continue;
                var place = Nearest(other.Road.Course, end.Position);
                var gap = place.Distance - Half(other.Road.Course, place);
                if (gap >= least || Mathf.Abs(Level(other.Road.Course, place) - end.Level) > MEET_HEIGHT) continue;
                (best, least) = (other, gap);
            }
            return best;
        }

        // Whether an end of a road is met there by an end of the road it would join.
        private static bool Faces(Plan plan, bool atStart, Plan other)
        {
            var here = atStart ? plan.Road.Course[0].Position : plan.Road.Course[^1].Position;
            var reach = 2f * JOIN_REACH + 0.5f * (plan.Road.Width + other.Road.Width);
            return other.Start == plan && Vector2.Distance(other.Road.Course[0].Position, here) < reach
                || other.End == plan && Vector2.Distance(other.Road.Course[^1].Position, here) < reach;
        }

        // Lays one road, after those that it depends on.
        private static void LayOut(Plan plan, List<Plan> plans, IReadOnlyList<WaterBody> rivers, List<(int ID, string Text)> notes)
        {
            if (plan.Begun) return;
            plan.Begun = true;
            var road = plan.Road;
            if (plan.Start != null) LayOut(plan.Start, plans, rivers, notes);
            if (plan.End != null) LayOut(plan.End, plans, rivers, notes);
            foreach (var other in plans)
                if (!other.Begun && Outranks(other.Road, road) && other.Box.Overlaps(plan.Box)) LayOut(other, plans, rivers, notes);

            if (plan.Start != null) Turn(road, true, plan.Start.Road);
            if (plan.End != null) Turn(road, false, plan.End.Road);
            var pins = new List<Pin>();
            foreach (var other in plans)
            {
                if (other == plan || !other.Box.Overlaps(plan.Box)) continue;
                var joined = plan.Start == other || plan.End == other;
                if (!joined && (other.Start == plan || other.End == plan || !Outranks(other.Road, road))) continue;
                var corner = NormalCorner(road);
                if (joined)
                {
                    corner = 0f;
                    if (plan.Start == other) corner = CornerOf(road, road.Start);
                    if (plan.End == other) corner = Mathf.Max(corner, CornerOf(road, road.End));
                }
                Meet(road, other.Road, corner, pins, notes);
            }
            foreach (var ford in RoadCrossings.Fords(new[] { road }, rivers)) Wade(road, ford, pins, notes);
            Settle(road, pins);
        }

        // Takes a road down through a ford: level under the water, from where that and its gravel begin to where they end.
        private static void Wade(Road road, RoadBridge ford, List<Pin> pins, List<(int ID, string Text)> notes)
        {
            const float STEP = 2f, DEEP = 1.5f;
            // Where a greater road is met in the water too, that one has the say.
            pins.RemoveAll(pin => pin.At > ford.WetFrom - STEP && pin.At < ford.WetTo + STEP);
            var steps = Mathf.Max(1, Mathf.CeilToInt((ford.WetTo - ford.WetFrom) / STEP));
            for (var i = 0; i <= steps; i++) pins.Add(new Pin { At = Mathf.Max(0f, Mathf.Lerp(ford.WetFrom, ford.WetTo, (float)i / steps)), Level = ford.Water - RoadCrossings.FORD_DEPTH });
            if (ford.Depth > DEEP) notes?.Add((road.ID, $"{ford.RiverName} is {ford.Depth:0.0} m deep where it fords it, so the ford is built up from the bed like a low dam. A shallower place, or a bridge, would look better."));
        }

        private static float CornerOf(Road road, RoadEnd end) => end.Corner > 0f ? end.Corner : NormalCorner(road);

        // Bends the end of a road into the middle of another.
        private static void Turn(Road road, bool atStart, Road into)
        {
            var options = atStart ? road.Start : road.End;
            var course = road.Course;
            if (atStart) course.Reverse();
            var arc = Arcs(course);
            var turn = Mathf.Min(options.Length > 0f ? options.Length : NormalTurn(road), MOST_TURN * arc[^1]);

            // Where it first comes to the middle of the other road, or else is nearest to it.
            var end = arc[^1];
            var to = Nearest(into.Course, course[^1].Position);
            var look = end - 2f * JOIN_REACH - road.Width - into.Width;
            for (var i = 0; i + 1 < course.Count; i++)
            {
                if (arc[i + 1] < look || !Crosses(course[i].Position, course[i + 1].Position, into.Course, out var share, out var there)) continue;
                end = Mathf.Lerp(arc[i], arc[i + 1], share);
                to = there;
                break;
            }
            var k = 0;
            while (k + 2 < course.Count && arc[k + 1] <= end - turn) k++;
            var from = course[k];
            var last = course[^1];
            var first = k > 0 ? (from.Position - course[k - 1].Position).normalized : Vector2.zero;

            var target = Position(into.Course, to);
            var along = Way(into.Course, to);
            var theirs = Arcs(into.Course);
            var at = Mathf.Lerp(theirs[to.Index], theirs[to.Index + 1], to.T);
            var atTheirStart = at < AT_END;
            var atTheirEnd = !atTheirStart && at > theirs[^1] - AT_END;
            var outward = atTheirStart ? -along : along;
            Vector2 heading;
            if ((atTheirStart || atTheirEnd) && Vector2.Dot(from.Position - target, outward) > Mathf.Abs(Vector2.Dot(from.Position - target, new Vector2(-along.y, along.x))))
                heading = -outward;     // the two run on into each other
            else
            {
                var side = Vector2.Dot(from.Position - target, new Vector2(-along.y, along.x)) > 0f ? -1f : 1f;
                var ahead = Vector2.Dot((target - from.Position).normalized, along);
                if (options.Meeting == RoadMeeting.Merging)
                {
                    // It comes in further on, nearly the way the other road runs.
                    var way = ahead < 0f ? -1f : 1f;
                    to = At(theirs, at + way * 0.5f * turn);
                    target = Position(into.Course, to);
                    along = Way(into.Course, to);
                    ahead = way * Mathf.Sqrt(1f - MERGE_ACROSS * MERGE_ACROSS);
                }
                else if (options.Meeting == RoadMeeting.Square) ahead = 0f;
                else ahead = Mathf.Clamp(ahead, -Mathf.Sqrt(1f - LEAST_ACROSS * LEAST_ACROSS), Mathf.Sqrt(1f - LEAST_ACROSS * LEAST_ACROSS));
                heading = along * ahead + new Vector2(-along.y, along.x) * (side * Mathf.Sqrt(1f - ahead * ahead));
            }
            var distance = Vector2.Distance(from.Position, target);
            if (distance > 1f)
            {
                if (first == Vector2.zero) first = (target - from.Position) / distance;
                course.RemoveRange(k + 1, course.Count - k - 1);
                var steps = Mathf.Max(3, Mathf.CeilToInt(distance / SPACING));
                for (var i = 1; i <= steps; i++)
                {
                    float t = (float)i / steps, t2 = t * t, t3 = t2 * t;
                    course.Add(new RoadPoint
                    {
                        Position = (2f * t3 - 3f * t2 + 1f) * from.Position + (t3 - 2f * t2 + t) * distance * first + (3f * t2 - 2f * t3) * target + (t3 - t2) * distance * heading,
                        Level = Mathf.Lerp(from.Level, last.Level, t),
                        HalfWidth = Mathf.Lerp(from.HalfWidth, last.HalfWidth, t),
                        Hairpin = from.Hairpin * (1f - t)
                    });
                }
            }
            if (atStart) course.Reverse();
            if (atStart) Curve(course, 0, course.Count - k);
            else Curve(course, k, course.Count);
            Grades(course, Arcs(course));
            if (atStart) (road.StartAt, road.StartInto) = (into.ID, true);
            else (road.EndAt, road.EndInto) = (into.ID, true);
            if (atTheirStart && into.StartAt == 0) into.StartAt = road.ID;
            if (atTheirEnd && into.EndAt == 0) into.EndAt = road.ID;
        }

        // Where a road lies on another, its surface has to be at that one's level.
        private static void Meet(Road road, Road other, float corner, List<Pin> pins, List<(int ID, string Text)> notes)
        {
            const float STEP = 2.5f;    // more than the metres between two points of a course
            var arc = Arcs(road.Course);
            var hollow = RoadGrade.Hollows(other);
            var shoulder = RoadGrade.Shoulder(other);
            var met = false;
            var past = 0f;
            for (var i = 0; i < road.Course.Count; i++)
            {
                var place = Nearest(other.Course, road.Course[i].Position);
                var beyond = place.Distance - Half(other.Course, place) - shoulder;
                if (beyond > 0f)
                {
                    i += (int)(beyond / STEP);   // no point before that can be on it
                    continue;
                }
                var level = Surface(other, hollow, place);
                var apart = road.Course[i].Level - level;
                if (Mathf.Abs(apart) > MEET_HEIGHT)
                {
                    if (Mathf.Abs(apart) > Mathf.Abs(past)) past = apart;
                    continue;
                }
                pins.Add(new Pin { At = arc[i], Level = level });
                met = true;
            }
            if (met)
            {
                road.Meets.Add(new RoadMeet { ID = other.ID, Corner = corner });
                other.Meets.Add(new RoadMeet { ID = road.ID, Corner = corner });
            }
            else if (past != 0f)
                notes?.Add((road.ID, $"It passes {Mathf.Abs(past):0} m {(past > 0f ? "above" : "below")} {(string.IsNullOrEmpty(other.Name) ? $"road {other.ID}" : other.Name)}, too far apart to meet. Move a node so that they cross at one height."));
        }

        // Raises or lowers a road so that its surface is where the pins want it, and eases it back to its own level between them.
        private static void Settle(Road road, List<Pin> pins)
        {
            var course = road.Course;
            if (pins.Count > 0)
            {
                pins.Sort((a, b) => a.At.CompareTo(b.At));
                var arc = Arcs(course);
                for (var round = 0; round < ROUNDS; round++)
                {
                    Grades(course, arc);
                    var hollow = RoadGrade.Hollows(road);
                    var rises = pins.ConvertAll(pin =>
                    {
                        var place = At(arc, pin.At);
                        return pin.Level - Mathf.Lerp(course[place.Index].Level - hollow[place.Index], course[place.Index + 1].Level - hollow[place.Index + 1], place.T);
                    });
                    var next = 0;   // the first pin past the point
                    for (var i = 0; i < course.Count; i++)
                    {
                        while (next < pins.Count && pins[next].At <= arc[i]) next++;
                        float rise = 0f, whole = 0f;
                        var gap = next > 0 && next < pins.Count ? pins[next].At - pins[next - 1].At : float.PositiveInfinity;
                        if (next > 0) Add(rises[next - 1], arc[i] - pins[next - 1].At);
                        if (next < pins.Count) Add(rises[next], pins[next].At - arc[i]);
                        var point = course[i];
                        point.Level += rise / Mathf.Max(1f, whole);
                        course[i] = point;

                        void Add(float metres, float away)
                        {
                            var ramp = Mathf.Min(gap, Mathf.Max(RAMP, 1.5f * Mathf.Abs(metres) / (RAMP_SHARE * road.MaxGrade)));
                            var share = 1f - RiverCourse.SmoothStep(0f, Mathf.Max(ramp, 0.01f), away);
                            rise += share * metres;
                            whole += share;
                        }
                    }
                }
                Grades(course, arc);
            }
        }

        private static float[] Arcs(List<RoadPoint> course)
        {
            var arc = new float[course.Count];
            for (var i = 1; i < arc.Length; i++) arc[i] = arc[i - 1] + Vector2.Distance(course[i].Position, course[i - 1].Position);
            return arc;
        }

        private static void Grades(List<RoadPoint> course, float[] arc)
        {
            for (var i = 0; i < course.Count; i++)
            {
                int a = Mathf.Max(0, i - 1), b = Mathf.Min(course.Count - 1, i + 1);
                var point = course[i];
                point.Grade = (course[b].Level - course[a].Level) / Mathf.Max(0.01f, arc[b] - arc[a]);
                course[i] = point;
            }
        }

        // Works out how sharply a course turns at its points from `from` up to `to`.
        private static void Curve(List<RoadPoint> course, int from, int to)
        {
            for (var i = Mathf.Max(1, from); i < Mathf.Min(course.Count - 1, to); i++)
            {
                Vector2 a = course[i].Position - course[i - 1].Position, b = course[i + 1].Position - course[i].Position;
                var point = course[i];
                point.Curve = Mathf.Atan2(a.x * b.y - a.y * b.x, Vector2.Dot(a, b)) / Mathf.Max(0.01f, 0.5f * (a.magnitude + b.magnitude));
                course[i] = point;
            }
        }

        private static Place Nearest(List<RoadPoint> course, Vector2 position)
        {
            var best = new Place { Distance = float.PositiveInfinity };
            for (var i = 0; i + 1 < course.Count; i++)
            {
                var run = course[i + 1].Position - course[i].Position;
                var from = position - course[i].Position;
                var t = Mathf.Clamp01(Vector2.Dot(from, run) / Mathf.Max(1e-6f, run.sqrMagnitude));
                var distance = (from - run * t).sqrMagnitude;
                if (distance < best.Distance) best = new Place { Index = i, T = t, Distance = distance };
            }
            best.Distance = Mathf.Sqrt(best.Distance);
            return best;
        }

        private static Place At(float[] arc, float metres)
        {
            var i = 0;
            while (i + 2 < arc.Length && arc[i + 1] < metres) i++;
            return new Place { Index = i, T = Mathf.Clamp01((metres - arc[i]) / Mathf.Max(1e-4f, arc[i + 1] - arc[i])) };
        }

        // Where the way from a to b first crosses a course.
        private static bool Crosses(Vector2 a, Vector2 b, List<RoadPoint> course, out float share, out Place place)
        {
            share = float.PositiveInfinity;
            place = default;
            var run = b - a;
            for (var i = 0; i + 1 < course.Count; i++)
            {
                var other = course[i + 1].Position - course[i].Position;
                var from = course[i].Position - a;
                var turn = run.x * other.y - run.y * other.x;
                if (Mathf.Abs(turn) < 1e-6f) continue;
                var t = (from.x * other.y - from.y * other.x) / turn;
                var u = (from.x * run.y - from.y * run.x) / turn;
                if (t < 0f || t > 1f || u < 0f || u > 1f || t >= share) continue;
                share = t;
                place = new Place { Index = i, T = u };
            }
            return share <= 1f;
        }

        private static Vector2 Position(List<RoadPoint> course, Place place) => Vector2.Lerp(course[place.Index].Position, course[place.Index + 1].Position, place.T);
        private static Vector2 Way(List<RoadPoint> course, Place place) => (course[place.Index + 1].Position - course[place.Index].Position).normalized;
        private static float Half(List<RoadPoint> course, Place place) => Mathf.Lerp(course[place.Index].HalfWidth, course[place.Index + 1].HalfWidth, place.T);
        private static float Level(List<RoadPoint> course, Place place) => Mathf.Lerp(course[place.Index].Level, course[place.Index + 1].Level, place.T);

        private static float Surface(Road road, float[] hollow, Place place)
            => RoadGrade.Surface(road, new RoadPoint { Level = Level(road.Course, place), HalfWidth = Half(road.Course, place) },
                Mathf.Lerp(hollow[place.Index], hollow[place.Index + 1], place.T), place.Distance);
    }
}
