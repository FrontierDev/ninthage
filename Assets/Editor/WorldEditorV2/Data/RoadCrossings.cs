using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>A stretch of a road that crosses a river on a bridge: the ground is left alone under it and the mesh builds a deck there.</summary>
    internal sealed class RoadBridge
    {
        public int RoadID;
        /// <summary>Metres along the road, from its start, where the deck begins and ends (multiples of <see cref="RoadCrossings.GRID"/>).</summary>
        public float From, To;
        /// <summary>Metres the road's surface stands above the river's water here. Under <see cref="RoadCrossings.LOW_CLEARANCE"/> floods reach the deck.</summary>
        public float Clearance;
        /// <summary>Where the road crosses the river, world X and Z.</summary>
        public Vector2 Place;
        public string RiverName;
    }

    /// <summary>Where roads cross rivers.</summary>
    internal static class RoadCrossings
    {
        /// <summary>Bridges begin and end on multiples of this, the road mesh's row length, so that the road meets the deck exactly.</summary>
        internal const float GRID = 0.5f;
        internal const float LOW_CLEARANCE = 0.8f;
        private const float MIN_WIDTH = 2f;         // narrower rivers are not bridged: the river layer cuts a gap in the road's bank
        private const float ABUTMENT = 2f;          // metres of bank each end of the deck stands on, past the water and its bar of gravel
        private const float MIN_ANGLE = 0.35f;      // sine of the smallest angle across which a span is lengthened
        private const float MAX_HALF_SPAN = 40f;
        private const float MIN_FADE = 0.5f;        // where a river has become the lake or sea it runs into there is nothing to bridge

        /// <summary>The bridges of <paramref name="roads"/> over <paramref name="rivers"/> (water bodies of kind river with a course), in the order of the roads and along each.</summary>
        internal static List<RoadBridge> Find(IReadOnlyList<Road> roads, IReadOnlyList<WaterBody> rivers)
        {
            var bridges = new List<RoadBridge>();
            if (rivers == null || rivers.Count == 0) return bridges;
            foreach (var road in roads)
            {
                var course = road.Course;
                if (course == null || course.Count < 2) continue;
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
                            if (fade < MIN_FADE || half * 2f < MIN_WIDTH) continue;
                            var bar = Mathf.Lerp(water[j].Bar, water[j + 1].Bar, point);
                            var reach = (half + bar + ABUTMENT) / Mathf.Max(MIN_ANGLE, sine);
                            reach = Mathf.Min(reach, MAX_HALF_SPAN);
                            var at = Mathf.Lerp(arc[i], arc[i + 1], t);
                            var level = Mathf.Lerp(course[i].Level, course[i + 1].Level, t);
                            found.Add(new RoadBridge
                            {
                                RoadID = road.ID,
                                From = Mathf.Max(0f, Mathf.Floor((at - reach) / GRID) * GRID),
                                To = Mathf.Min(Mathf.Floor(length / GRID) * GRID, Mathf.Ceil((at + reach) / GRID) * GRID),
                                Clearance = level - Mathf.Lerp(water[j].Level, water[j + 1].Level, point),
                                Place = Vector2.Lerp(a, b, t),
                                RiverName = RiverCourse.Name(river)
                            });
                        }
                    }
                }
                found.Sort((x, y) => x.From.CompareTo(y.From));
                // Bridges that touch are one.
                foreach (var bridge in found)
                {
                    if (bridge.To - bridge.From < GRID) continue;
                    var last = bridges.Count > 0 && bridges[^1].RoadID == road.ID ? bridges[^1] : null;
                    if (last != null && bridge.From <= last.To + 2f)
                    {
                        last.To = Mathf.Max(last.To, bridge.To);
                        last.Clearance = Mathf.Min(last.Clearance, bridge.Clearance);
                    }
                    else bridges.Add(bridge);
                }
            }
            return bridges;
        }

        /// <summary>Whether the place <paramref name="s"/> metres along road <paramref name="roadID"/> is on a bridge.</summary>
        internal static bool On(IReadOnlyList<RoadBridge> bridges, int roadID, float s)
        {
            if (bridges == null) return false;
            for (var i = 0; i < bridges.Count; i++)
                if (bridges[i].RoadID == roadID && s >= bridges[i].From && s <= bridges[i].To) return true;
            return false;
        }

        /// <summary>The bridges of one road as text, so that a road whose bridges change counts as changed.</summary>
        internal static string Text(IReadOnlyList<RoadBridge> bridges, int roadID)
        {
            var text = new StringBuilder();
            if (bridges != null)
                foreach (var bridge in bridges)
                    if (bridge.RoadID == roadID) text.Append(bridge.From.ToString("0.##", CultureInfo.InvariantCulture)).Append('-').Append(bridge.To.ToString("0.##", CultureInfo.InvariantCulture)).Append(';');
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
