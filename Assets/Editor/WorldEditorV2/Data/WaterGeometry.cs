using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>Outline geometry for water bodies: simple-polygon test, triangulation and clipping to a tile rectangle.</summary>
    internal static class WaterGeometry
    {
        /// <summary>Twice the signed area: positive when the points run counter-clockwise.</summary>
        internal static float SignedArea(IReadOnlyList<Vector2> points)
        {
            var sum = 0f;
            for (var i = 0; i < points.Count; i++)
            {
                var a = points[i];
                var b = points[(i + 1) % points.Count];
                sum += a.x * b.y - b.x * a.y;
            }
            return sum * 0.5f;
        }

        /// <summary>True when the outline has at least three vertices, no repeated neighbours and no edges that cross or touch except where neighbours meet.</summary>
        internal static bool IsSimple(IReadOnlyList<Vector2> points)
        {
            var n = points.Count;
            if (n < 3) return false;
            for (var i = 0; i < n; i++)
                if (points[i] == points[(i + 1) % n]) return false;
            for (var i = 0; i < n; i++)
            {
                Vector2 a = points[i], b = points[(i + 1) % n];
                for (var j = i + 1; j < n; j++)
                {
                    if (j == i + 1 || (i == 0 && j == n - 1)) continue;   // neighbouring edges share a vertex
                    if (SegmentsMeet(a, b, points[j], points[(j + 1) % n])) return false;
                }
            }
            return true;
        }

        /// <summary>
        /// Splits a simple outline into triangles by ear clipping. Returns indices into <paramref name="points"/>, three per triangle,
        /// every triangle counter-clockwise. Returns null when the outline is not simple or cannot be split.
        /// </summary>
        internal static List<int> Triangulate(IReadOnlyList<Vector2> points)
        {
            if (!IsSimple(points)) return null;
            var order = new List<int>(points.Count);
            for (var i = 0; i < points.Count; i++) order.Add(i);
            if (SignedArea(points) < 0f) order.Reverse();

            var triangles = new List<int>((points.Count - 2) * 3);
            while (order.Count > 3)
            {
                var clipped = false;
                for (var i = 0; i < order.Count; i++)
                {
                    int ia = order[(i + order.Count - 1) % order.Count], ib = order[i], ic = order[(i + 1) % order.Count];
                    Vector2 a = points[ia], b = points[ib], c = points[ic];
                    if (Cross(a, b, c) <= 0f) continue;   // reflex or flat corner
                    var blocked = false;
                    for (var k = 0; k < order.Count && !blocked; k++)
                    {
                        var other = order[k];
                        if (other == ia || other == ib || other == ic) continue;
                        blocked = InTriangle(points[other], a, b, c);
                    }
                    if (blocked) continue;
                    triangles.Add(ia); triangles.Add(ib); triangles.Add(ic);
                    order.RemoveAt(i);
                    clipped = true;
                    break;
                }
                if (clipped) continue;
                // No ear: drop one flat corner (three points on a line) and try again.
                var flat = -1;
                for (var i = 0; i < order.Count && flat < 0; i++)
                    if (Cross(points[order[(i + order.Count - 1) % order.Count]], points[order[i]], points[order[(i + 1) % order.Count]]) == 0f) flat = i;
                if (flat < 0) return null;
                order.RemoveAt(flat);
            }
            if (Cross(points[order[0]], points[order[1]], points[order[2]]) <= 0f) return triangles.Count > 0 ? triangles : null;
            triangles.Add(order[0]); triangles.Add(order[1]); triangles.Add(order[2]);
            return triangles;
        }

        /// <summary>
        /// Cuts a convex polygon to the rectangle [minX, maxX] x [minZ, maxZ] (Sutherland-Hodgman). Every vertex made by a cut has its
        /// cut coordinate set exactly to the rectangle edge, so neighbouring tiles agree on their shared edge. The result keeps the input's
        /// winding and has fewer than three points when nothing is left.
        /// </summary>
        internal static List<Vector2> ClipToRect(IReadOnlyList<Vector2> polygon, float minX, float minZ, float maxX, float maxZ)
        {
            var result = new List<Vector2>(polygon);
            result = ClipAxis(result, 0, minX, true);
            result = ClipAxis(result, 0, maxX, false);
            result = ClipAxis(result, 1, minZ, true);
            result = ClipAxis(result, 1, maxZ, false);
            return result;
        }

        /// <summary>True when the point is inside the polygon (even-odd rule).</summary>
        internal static bool Contains(IReadOnlyList<Vector2> polygon, Vector2 point)
        {
            var inside = false;
            for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
            {
                Vector2 a = polygon[i], b = polygon[j];
                if ((a.y > point.y) != (b.y > point.y) && point.x < (b.x - a.x) * (point.y - a.y) / (b.y - a.y) + a.x)
                    inside = !inside;
            }
            return inside;
        }

        private static List<Vector2> ClipAxis(List<Vector2> input, int axis, float edge, bool keepAbove)
        {
            var output = new List<Vector2>(input.Count + 2);
            for (var i = 0; i < input.Count; i++)
            {
                var current = input[i];
                var previous = input[(i + input.Count - 1) % input.Count];
                var currentIn = keepAbove ? Get(current, axis) >= edge : Get(current, axis) <= edge;
                var previousIn = keepAbove ? Get(previous, axis) >= edge : Get(previous, axis) <= edge;
                if (currentIn != previousIn)
                {
                    var t = (edge - Get(previous, axis)) / (Get(current, axis) - Get(previous, axis));
                    var cut = previous + (current - previous) * t;
                    if (axis == 0) cut.x = edge; else cut.y = edge;
                    output.Add(cut);
                }
                if (currentIn) output.Add(current);
            }
            return output;
        }

        private static float Get(Vector2 point, int axis) => axis == 0 ? point.x : point.y;

        private static float Cross(Vector2 o, Vector2 a, Vector2 b) => (a.x - o.x) * (b.y - o.y) - (a.y - o.y) * (b.x - o.x);

        private static bool InTriangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c) =>
            Cross(a, b, p) >= 0f && Cross(b, c, p) >= 0f && Cross(c, a, p) >= 0f;

        private static bool SegmentsMeet(Vector2 a, Vector2 b, Vector2 c, Vector2 d)
        {
            float d1 = Cross(c, d, a), d2 = Cross(c, d, b), d3 = Cross(a, b, c), d4 = Cross(a, b, d);
            if (((d1 > 0f && d2 < 0f) || (d1 < 0f && d2 > 0f)) && ((d3 > 0f && d4 < 0f) || (d3 < 0f && d4 > 0f))) return true;
            return (d1 == 0f && OnSegment(c, d, a)) || (d2 == 0f && OnSegment(c, d, b))
                || (d3 == 0f && OnSegment(a, b, c)) || (d4 == 0f && OnSegment(a, b, d));
        }

        private static bool OnSegment(Vector2 p, Vector2 q, Vector2 r) =>
            r.x >= Mathf.Min(p.x, q.x) && r.x <= Mathf.Max(p.x, q.x) && r.y >= Mathf.Min(p.y, q.y) && r.y <= Mathf.Max(p.y, q.y);
    }
}
