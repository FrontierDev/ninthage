using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// A stretch of a road that crosses a river: on a bridge, where the ground is left alone under it and the mesh builds a deck, or
    /// through a ford, where the road itself goes down into the water.
    /// </summary>
    internal sealed class RoadBridge
    {
        public int RoadID;
        /// <summary>Metres along the road, from its start, where the deck begins and ends (multiples of <see cref="RoadCrossings.GRID"/>).</summary>
        public float From, To;
        /// <summary>Metres the road's surface stands above the river's water here. Under <see cref="RoadCrossings.LOW_CLEARANCE"/> floods reach the deck.</summary>
        public float Clearance;
        /// <summary>Metres along the road, in its middle, between which the river and its gravel lie.</summary>
        public float WetFrom, WetTo;
        /// <summary>World Y of the river's water, and metres from there to its bed.</summary>
        public float Water, Depth;
        /// <summary>Metres further along the road that the river runs for each metre to the left of the road; 0 where it crosses at a right angle.</summary>
        public float Skew;
        /// <summary>Where the road crosses the river, world X and Z.</summary>
        public Vector2 Place;
        public string RiverName;
        public int RiverID;
        /// <summary>The road wades through, and <see cref="From"/> and <see cref="To"/> are where it leaves the water and its gravel.</summary>
        public bool Ford;
        /// <summary>The river is too narrow for a bridge, so there is no choice.</summary>
        public bool Narrow;
    }

    /// <summary>Where roads cross rivers.</summary>
    internal static class RoadCrossings
    {
        /// <summary>Bridges begin and end on multiples of this, the road mesh's row length, so that the road meets the deck exactly.</summary>
        internal const float GRID = 0.5f;
        internal const float LOW_CLEARANCE = 0.8f;
        private const float MIN_WIDTH = 2f;         // narrower rivers are not bridged but forded
        /// <summary>Metres of water over the middle of a road in a ford.</summary>
        internal const float FORD_DEPTH = 0.25f;
        private const float ABUTMENT = 2.8f;        // metres of bank each end of the deck stands on, past the water and its bar of gravel
        private const float MIN_ANGLE = 0.35f;      // sine of the smallest angle across which a span is lengthened
        private const float MAX_SKEW = 0.7f;        // a bridge follows the river no further than this
        private const float MAX_HALF_SPAN = 40f;
        /// <summary>Metres that the road and its banks run on under each end of a deck, so that no gap opens where it begins.</summary>
        internal const float BEARING = 1.6f;
        /// <summary>Metres from the edge of the road to the middle of a bridge's walls, which hide where the ground falls away.</summary>
        internal const float WALL = 0.5f;
        private const float MIN_FADE = 0.5f;        // where a river has become the lake or sea it runs into there is nothing to bridge

        /// <summary>The bridges of <paramref name="roads"/> over <paramref name="rivers"/> (water bodies of kind river with a course), in the order of the roads and along each.</summary>
        internal static List<RoadBridge> Find(IReadOnlyList<Road> roads, IReadOnlyList<WaterBody> rivers) => All(roads, rivers).FindAll(crossing => !crossing.Ford);

        /// <summary>The same for the fords: rivers in <see cref="Road.Fords"/>, and those too narrow for a bridge.</summary>
        internal static List<RoadBridge> Fords(IReadOnlyList<Road> roads, IReadOnlyList<WaterBody> rivers) => All(roads, rivers).FindAll(crossing => crossing.Ford);

        private static List<RoadBridge> All(IReadOnlyList<Road> roads, IReadOnlyList<WaterBody> rivers)
        {
            var bridges = new List<RoadBridge>();
            if (rivers == null || rivers.Count == 0) return bridges;
            foreach (var road in roads)
            {
                var course = road.Course;
                if (course == null || course.Count < 2 || road.Shape != RoadShape.Line) continue;   // junctions don't cross rivers
                var length = 0f;
                var arc = new float[course.Count];
                for (var i = 1; i < course.Count; i++) arc[i] = length += Vector2.Distance(course[i].Position, course[i - 1].Position);
                var box = road.Bounds();
                var found = new List<RoadBridge>();
                foreach (var river in rivers)
                {
                    if (river.Kind != WaterKind.River || river.Course.Count < 2) continue;
                    var water = river.Course;
                    for (var j = 0; j + 1 < water.Count; j++)
                    {
                        Vector2 c = water[j].Position, d = water[j + 1].Position;
                        if (Mathf.Max(c.x, d.x) < box.xMin - 20f || Mathf.Min(c.x, d.x) > box.xMax + 20f || Mathf.Max(c.y, d.y) < box.yMin - 20f || Mathf.Min(c.y, d.y) > box.yMax + 20f) continue;
                        for (var i = 0; i + 1 < course.Count; i++)
                        {
                            Vector2 a = course[i].Position, b = course[i + 1].Position;
                            if (!Cross(a, b, c, d, out var t, out var u, out var sine)) continue;
                            var point = u;
                            var fade = Mathf.Lerp(water[j].Fade, water[j + 1].Fade, point);
                            var half = Mathf.Lerp(water[j].HalfWidth, water[j + 1].HalfWidth, point);
                            if (fade < MIN_FADE) continue;
                            var narrow = half * 2f < MIN_WIDTH;
                            var ford = narrow || road.Fords.Contains(river.ID);
                            var bar = Mathf.Lerp(water[j].Bar, water[j + 1].Bar, point);
                            var wet = (half + bar) / Mathf.Max(MIN_ANGLE, sine);
                            Vector2 way = (b - a).normalized, flow = (d - c).normalized;
                            var beside = flow.y * way.x - flow.x * way.y;   // how far the river runs to the left of the road
                            var skew = Mathf.Abs(beside) < 1e-3f ? 0f : Mathf.Clamp(Vector2.Dot(flow, way) / beside, -MAX_SKEW, MAX_SKEW);
                            var reach = Mathf.Min(wet + Mathf.Abs(skew) * (course[i].HalfWidth + 0.6f) + (ford ? 0f : ABUTMENT), MAX_HALF_SPAN);
                            var at = Mathf.Lerp(arc[i], arc[i + 1], t);
                            var level = Mathf.Lerp(course[i].Level, course[i + 1].Level, t);
                            found.Add(new RoadBridge
                            {
                                RoadID = road.ID,
                                From = Mathf.Max(0f, Mathf.Floor((at - reach) / GRID) * GRID),
                                To = Mathf.Min(Mathf.Floor(length / GRID) * GRID, Mathf.Ceil((at + reach) / GRID) * GRID),
                                WetFrom = at - Mathf.Min(wet, ford ? reach : reach - ABUTMENT),
                                WetTo = at + Mathf.Min(wet, ford ? reach : reach - ABUTMENT),
                                Water = Mathf.Lerp(water[j].Level, water[j + 1].Level, point),
                                Depth = Mathf.Lerp(water[j].Depth, water[j + 1].Depth, point),
                                Skew = skew,
                                Clearance = level - Mathf.Lerp(water[j].Level, water[j + 1].Level, point),
                                Place = Vector2.Lerp(a, b, t),
                                RiverName = RiverCourse.Name(river),
                                RiverID = river.ID,
                                Ford = ford,
                                Narrow = narrow
                            });
                        }
                    }
                }
                found.Sort((x, y) => x.From.CompareTo(y.From));
                // Bridges that touch are one, and so are fords of one river.
                foreach (var bridge in found)
                {
                    if (bridge.To - bridge.From < GRID) continue;
                    var last = bridges.Count > 0 && bridges[^1].RoadID == road.ID ? bridges[^1] : null;
                    if (last != null && last.Ford == bridge.Ford && (!bridge.Ford || last.RiverID == bridge.RiverID) && bridge.From <= last.To + 2f)
                    {
                        last.To = Mathf.Max(last.To, bridge.To);
                        last.WetFrom = Mathf.Min(last.WetFrom, bridge.WetFrom);
                        last.WetTo = Mathf.Max(last.WetTo, bridge.WetTo);
                        last.Water = Mathf.Max(last.Water, bridge.Water);
                        last.Depth = Mathf.Max(last.Depth, bridge.Depth);
                        last.Skew = 0.5f * (last.Skew + bridge.Skew);
                        last.Clearance = Mathf.Min(last.Clearance, bridge.Clearance);
                        last.Narrow &= bridge.Narrow;
                    }
                    else bridges.Add(bridge);
                }
            }
            return bridges;
        }

        /// <summary>Whether the place <paramref name="s"/> metres along road <paramref name="roadID"/> is on a bridge.</summary>
        internal static bool On(IReadOnlyList<RoadBridge> bridges, int roadID, float s) => Past(bridges, roadID, s, 0f) > 0f;

        /// <summary>
        /// How many metres from its nearer end, less <paramref name="bearing"/>, the place <paramref name="s"/> metres along road
        /// <paramref name="roadID"/> is out on a bridge; 0 where it is on none.
        /// </summary>
        internal static float Past(IReadOnlyList<RoadBridge> bridges, int roadID, float s, float bearing)
        {
            if (bridges == null) return 0f;
            for (var i = 0; i < bridges.Count; i++)
                if (bridges[i].RoadID == roadID && s >= bridges[i].From && s <= bridges[i].To) return Mathf.Max(0f, Mathf.Min(s - bridges[i].From, bridges[i].To - s) - bearing + 1e-4f);
            return 0f;
        }

        /// <summary>1 at and on a bridge of road <paramref name="roadID"/>, falling to 0 at <paramref name="metres"/> from its ends.</summary>
        internal static float Near(IReadOnlyList<RoadBridge> bridges, int roadID, float s, float metres)
        {
            var near = 0f;
            if (bridges == null) return near;
            for (var i = 0; i < bridges.Count; i++)
                if (bridges[i].RoadID == roadID) near = Mathf.Max(near, 1f - Mathf.Max(0f, Mathf.Max(bridges[i].From - s, s - bridges[i].To)) / metres);
            return near;
        }

        /// <summary>Whether a place, world X and Z, lies on or close beside the road in one of its <paramref name="fords"/>.</summary>
        internal static bool InFord(IReadOnlyList<Road> roads, IReadOnlyList<RoadBridge> fords, Vector2 place)
        {
            const float BESIDE = 1.5f;
            foreach (var ford in fords)
            {
                var reach = ford.To - ford.From + 6f;
                if (Vector2.Distance(place, ford.Place) > reach) continue;
                foreach (var road in roads)
                {
                    if (road.ID != ford.RoadID) continue;
                    foreach (var point in road.Course)
                        if (Vector2.Distance(point.Position, place) < point.HalfWidth + BESIDE && Vector2.Distance(point.Position, ford.Place) < reach) return true;
                }
            }
            return false;
        }

        /// <summary>The bridges of one road as text, so that a road whose bridges change counts as changed.</summary>
        internal static string Text(IReadOnlyList<RoadBridge> bridges, int roadID)
        {
            var text = new StringBuilder();
            if (bridges != null)
                foreach (var bridge in bridges)
                    if (bridge.RoadID == roadID) text.Append(bridge.From.ToString("0.##", CultureInfo.InvariantCulture)).Append('-').Append(bridge.To.ToString("0.##", CultureInfo.InvariantCulture))
                        .Append('~').Append(bridge.Water.ToString("0.##", CultureInfo.InvariantCulture)).Append('~').Append(bridge.Skew.ToString("0.##", CultureInfo.InvariantCulture)).Append(';');
            return text.ToString();
        }

        // Where segment a-b crosses segment c-d: the share along each, and the sine of the angle between them.
        private static bool Cross(Vector2 a, Vector2 b, Vector2 c, Vector2 d, out float t, out float u, out float sine)
        {
            t = u = sine = 0f;
            var r = b - a;
            var s = d - c;
            var denominator = r.x * s.y - r.y * s.x;
            var lengths = r.magnitude * s.magnitude;
            if (lengths < 1e-6f || Mathf.Abs(denominator) < 1e-6f * lengths) return false;
            var q = c - a;
            t = (q.x * s.y - q.y * s.x) / denominator;
            u = (q.x * r.y - q.y * r.x) / denominator;
            sine = Mathf.Abs(denominator) / lengths;
            return t >= 0f && t < 1f && u >= 0f && u < 1f;
        }
    }
}
