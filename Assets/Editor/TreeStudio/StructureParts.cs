using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>
    /// The shapes buildings are put together from: a footprint raised along a profile (battered bases, string courses, corbelled parapets),
    /// a side profile drawn out along a wall (buttresses, corbels, steps, roof slabs), a beam between two points, and arch outlines.
    /// </summary>
    internal static class StructureParts
    {
        /// <summary>
        /// Raises a closed footprint (points in x-z, running so that the outside is to the right of travel seen from above, i.e. counter-
        /// clockwise in x-z as a tower's ring is) along a profile of (outset, height) pairs. Trace the profile up the outside, across the top
        /// inwards and down the inside: each step faces the way that makes it the surface of the solid. surfaces[k] is for the step from
        /// profile[k] to profile[k + 1]. Outsets are measured square to each side, so the sides stay parallel.
        /// </summary>
        internal static void Ring(StructureMeshData d, IList<Vector2> footprint, IList<Vector2> profile, IList<StructureSurface> surfaces, float open = 1f)
        {
            var n = footprint.Count;
            var rings = new Vector3[profile.Count][];
            for (var k = 0; k < profile.Count; k++)
            {
                rings[k] = new Vector3[n];
                for (var i = 0; i < n; i++)
                {
                    var flat = Offset(footprint, i, profile[k].x);
                    rings[k][i] = new Vector3(flat.x, profile[k].y, flat.y);
                }
            }

            // the length round the footprint up to each corner, so courses carry on round the ring
            var around = new float[n + 1];
            for (var i = 0; i < n; i++) around[i + 1] = around[i] + (footprint[(i + 1) % n] - footprint[i]).magnitude;

            for (var k = 0; k + 1 < profile.Count; k++)
            {
                var s = surfaces[Mathf.Min(k, surfaces.Count - 1)];
                for (var i = 0; i < n; i++)
                {
                    var j = (i + 1) % n;
                    Vector3 a = rings[k][i], b = rings[k][j], c = rings[k + 1][j], e = rings[k + 1][i];
                    var along = (new Vector3(footprint[j].x, 0f, footprint[j].y) - new Vector3(footprint[i].x, 0f, footprint[i].y)).normalized;
                    var step = (e - a) + (c - b);
                    var normal = Vector3.Cross(step, along);
                    if (normal.sqrMagnitude < 1e-10f) continue;
                    normal = normal.normalized;
                    var v = Vector3.Cross(normal, along).normalized;
                    if (Vector3.Dot(v, Vector3.up) < 0f || (Mathf.Abs(v.y) < 1e-4f && Vector3.Dot(v, step) < 0f)) v = -v;
                    var origin = new Vector3(a.x, 0f, a.z) - along * around[i];
                    d.Polygon(new[] { a, b, c, e }, normal, origin, along, v, s, open);
                }
            }
        }

        /// <summary>Closes the top of a ring at the last profile step with a flat, upward face (the footprint must be convex).</summary>
        internal static void RingTop(StructureMeshData d, IList<Vector2> footprint, float outset, float y, StructureSurface s)
        {
            var pts = new List<Vector3>();
            for (var i = 0; i < footprint.Count; i++)
            {
                var flat = Offset(footprint, i, outset);
                pts.Add(new Vector3(flat.x, y, flat.y));
            }

            d.Polygon(pts, Vector3.up, Vector3.zero, Vector3.right, Vector3.forward, s);
        }

        /// <summary>Corner i of a footprint moved out by the given distance square to both its sides.</summary>
        internal static Vector2 Offset(IList<Vector2> footprint, int i, float outset)
        {
            var n = footprint.Count;
            var p = footprint[i];
            var a = (p - footprint[(i - 1 + n) % n]);
            var b = (footprint[(i + 1) % n] - p);
            var na = Out(a);
            var nb = Out(b);
            var miter = na + nb;
            var dot = 1f + na.x * nb.x + na.y * nb.y;
            if (dot < 0.2f) dot = 0.2f;
            return p + miter * (outset / dot);
        }

        // The outward side of a footprint edge: right of travel seen from above, which for x-z is (z, -x).
        private static Vector2 Out(Vector2 edge)
        {
            var m = edge.magnitude;
            return m < 1e-6f ? Vector2.zero : new Vector2(edge.y / m, -edge.x / m);
        }

        /// <summary>
        /// Draws a closed side profile out along a straight line: points are (out, up) from origin, where out is the unit vector outward from
        /// the wall and the line runs from origin for width metres along the unit vector along. Both ends are capped unless told not to.
        /// The caps are fans from the first point, so every other point must be in sight of it (start a notched profile at the notch).
        /// </summary>
        internal static void Prism(StructureMeshData d, Vector3 origin, Vector3 outward, Vector3 along, float width, IList<Vector2> profile, StructureSurface s,
            bool startCap = true, bool endCap = true, float open = 1f)
        {
            var up = Vector3.up;
            // the way round the profile goes decides which side of each edge is outside
            var area = 0f;
            for (var i = 0; i < profile.Count; i++)
            {
                var p = profile[i];
                var q = profile[(i + 1) % profile.Count];
                area += p.x * q.y - q.x * p.y;
            }

            Vector3 At(Vector2 p, float t) => origin + outward * p.x + up * p.y + along * t;
            var uvOrigin = new Vector3(origin.x, 0f, origin.z);
            for (var i = 0; i < profile.Count; i++)
            {
                var p = profile[i];
                var q = profile[(i + 1) % profile.Count];
                var edge = q - p;
                if (edge.magnitude < 1e-5f) continue;
                // outside of a counter-clockwise (out, up) polygon is to the right of travel: (dy, -dx)
                var side = area > 0f ? new Vector2(edge.y, -edge.x) : new Vector2(-edge.y, edge.x);
                var normal = (outward * side.x + up * side.y).normalized;
                var v = (outward * edge.x + up * edge.y).normalized;
                if (Vector3.Dot(v, up) < -1e-4f) v = -v;
                d.Polygon(new[] { At(p, 0f), At(q, 0f), At(q, width), At(p, width) }, normal, uvOrigin, along, v, s, open);
            }

            var cap = new List<Vector3>();
            if (startCap)
            {
                foreach (var p in profile) cap.Add(At(p, 0f));
                d.Polygon(cap, -along, uvOrigin, outward, up, s, open);
            }

            if (endCap)
            {
                cap.Clear();
                foreach (var p in profile) cap.Add(At(p, width));
                d.Polygon(cap, along, uvOrigin, outward, up, s, open);
            }
        }

        /// <summary>A beam of the given width (across, in the plane of facing) and depth (towards facing) from a to b. The face against the wall is left out.</summary>
        internal static void Beam(StructureMeshData d, Vector3 a, Vector3 b, float width, float depth, Vector3 facing, StructureSurface s, bool back = false)
        {
            var along = (b - a).normalized;
            var f = (facing - along * Vector3.Dot(facing, along)).normalized;
            var across = Vector3.Cross(f, along).normalized * (width * 0.5f);
            var front = f * depth;
            Vector3 p0 = a - across, p1 = a + across, p2 = b + across, p3 = b - across;
            var uvOrigin = a;
            d.Polygon(new[] { p0 + front, p1 + front, p2 + front, p3 + front }, f, uvOrigin, along, across.normalized, s);
            d.Polygon(new[] { p1, p2, p2 + front, p1 + front }, across, uvOrigin, along, f, s);
            d.Polygon(new[] { p0, p3, p3 + front, p0 + front }, -across, uvOrigin, along, f, s);
            d.Polygon(new[] { p0, p1, p1 + front, p0 + front }, -along, uvOrigin, across.normalized, f, s);
            d.Polygon(new[] { p3, p2, p2 + front, p3 + front }, along, uvOrigin, across.normalized, f, s);
            if (back) d.Polygon(new[] { p0, p1, p2, p3 }, -f, uvOrigin, along, across.normalized, s);
        }

        /// <summary>
        /// The top of an opening from its left springing point to its right one, in the wall's own (x, y): flat (just the two corners),
        /// pointed (two arcs of radius sharp * width meeting at the apex) or round. rise = how far above the springing line the apex is.
        /// </summary>
        internal static List<Vector2> ArchTop(float x, float spring, float width, int arch, float sharp, int segments, out float rise)
        {
            var pts = new List<Vector2>();
            if (arch == 0)
            {
                rise = 0f;
                pts.Add(new Vector2(x, spring));
                pts.Add(new Vector2(x + width, spring));
                return pts;
            }

            if (arch == 2)
            {
                var r = width * 0.5f;
                rise = r;
                for (var i = 0; i <= 2 * segments; i++)
                {
                    var t = Mathf.PI * (1f - i / (2f * segments));
                    pts.Add(new Vector2(x + r + Mathf.Cos(t) * r, spring + Mathf.Sin(t) * r));
                }

                return pts;
            }

            var radius = Mathf.Max(width * 0.5f + 1e-3f, width * sharp);
            // the left arc is centred radius to the right of the left springing point
            var end = Mathf.Acos(Mathf.Clamp((width * 0.5f - radius) / radius, -1f, 1f));
            rise = radius * Mathf.Sin(end);
            for (var i = 0; i <= segments; i++)
            {
                var t = Mathf.PI + (end - Mathf.PI) * i / segments;
                pts.Add(new Vector2(x + radius + Mathf.Cos(t) * radius, spring + Mathf.Sin(t) * radius));
            }

            for (var i = segments - 1; i >= 0; i--)
            {
                var p = pts[i];
                pts.Add(new Vector2(2f * x + width - p.x, p.y));
            }

            return pts;
        }
    }
}
