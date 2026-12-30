using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// Paints a plant area's outline with a round brush: the outline and the stroke are drawn into a grid of squares, the stroke adds
    /// to the area or rubs it out, and the edge of the largest piece that is left is traced back into an outline with as few corners
    /// as keep it within a square of the painted shape. Holes left inside are filled; pieces apart from the largest are dropped.
    /// </summary>
    internal static class PlantBrush
    {
        internal const float LEAST_RADIUS = 2f, MOST_RADIUS = 150f;
        private const int MOST_SQUARES = 1000000;   // in the grid; past this the squares are made larger
        private const float SQUARES_A_RADIUS = 4f;  // squares across the brush's radius
        private const float TOLERANCE = 0.7f;       // squares the outline may stray from the painted edge

        /// <summary>
        /// The outline after one stroke: the brush's circles of <paramref name="radius"/> metres round each point of
        /// <paramref name="stroke"/> (world X and Z) added to <paramref name="outline"/>, or rubbed out of it with
        /// <paramref name="erase"/>. <paramref name="outline"/> is null for a new area. Returns null when nothing is left, or when
        /// the stroke is empty; otherwise 3 to PlantDocument.MAX_POINTS corners, anticlockwise seen from above.
        /// </summary>
        internal static List<Vector2> Paint(IReadOnlyList<Vector2> outline, IReadOnlyList<Vector2> stroke, float radius, bool erase)
        {
            if (stroke.Count == 0 || erase && outline == null) return null;
            radius = Mathf.Clamp(radius, LEAST_RADIUS, MOST_RADIUS);
            float minX = float.MaxValue, minZ = float.MaxValue, maxX = float.MinValue, maxZ = float.MinValue;
            void Grow(Vector2 p, float by)
            {
                minX = Mathf.Min(minX, p.x - by); maxX = Mathf.Max(maxX, p.x + by);
                minZ = Mathf.Min(minZ, p.y - by); maxZ = Mathf.Max(maxZ, p.y + by);
            }
            foreach (var point in stroke) Grow(point, radius);
            if (outline != null)
                foreach (var point in outline) Grow(point, 0f);
            var square = radius / SQUARES_A_RADIUS;
            while ((maxX - minX) / square * ((maxZ - minZ) / square) > MOST_SQUARES) square *= 1.5f;
            // One empty square all round, so every edge is traced.
            var origin = new Vector2(minX - square, minZ - square);
            var width = Mathf.CeilToInt((maxX - minX) / square) + 2;
            var depth = Mathf.CeilToInt((maxZ - minZ) / square) + 2;
            var filled = new bool[width * depth];

            if (outline != null) Fill(outline, origin, square, width, depth, filled);
            foreach (var point in stroke)
            {
                int i0 = Mathf.FloorToInt((point.x - radius - origin.x) / square), i1 = Mathf.CeilToInt((point.x + radius - origin.x) / square);
                int k0 = Mathf.FloorToInt((point.y - radius - origin.y) / square), k1 = Mathf.CeilToInt((point.y + radius - origin.y) / square);
                for (var k = Math.Max(1, k0); k <= Math.Min(depth - 2, k1); k++)
                    for (var i = Math.Max(1, i0); i <= Math.Min(width - 2, i1); i++)
                    {
                        var middle = origin + new Vector2((i + 0.5f) * square, (k + 0.5f) * square);
                        if ((middle - point).sqrMagnitude <= radius * radius) filled[k * width + i] = !erase;
                    }
            }

            var loop = Largest(filled, width, depth);
            if (loop == null) return null;
            var corners = loop.ConvertAll(corner => origin + new Vector2(corner.x * square, corner.y * square));
            var tolerance = square * TOLERANCE;
            var simple = Simplify(corners, tolerance);
            while (simple.Count > PlantDocument.MAX_POINTS)
            {
                tolerance *= 1.5f;
                simple = Simplify(corners, tolerance);
            }
            return simple.Count >= PlantDocument.MIN_POINTS ? simple : null;
        }

        // Marks the squares whose middle lies inside the outline, row by row.
        private static void Fill(IReadOnlyList<Vector2> outline, Vector2 origin, float square, int width, int depth, bool[] filled)
        {
            var crossings = new List<float>();
            for (var k = 0; k < depth; k++)
            {
                var z = origin.y + (k + 0.5f) * square;
                crossings.Clear();
                for (int i = 0, j = outline.Count - 1; i < outline.Count; j = i++)
                {
                    Vector2 a = outline[j], b = outline[i];
                    if ((a.y > z) != (b.y > z)) crossings.Add(a.x + (z - a.y) / (b.y - a.y) * (b.x - a.x));
                }
                crossings.Sort();
                for (var c = 0; c + 1 < crossings.Count; c += 2)
                {
                    var from = Mathf.Max(0, Mathf.CeilToInt((crossings[c] - origin.x) / square - 0.5f));
                    var to = Mathf.Min(width - 1, Mathf.FloorToInt((crossings[c + 1] - origin.x) / square - 0.5f));
                    for (var i = from; i <= to; i++) filled[k * width + i] = true;
                }
            }
        }

        // The edges between filled and empty squares, joined into loops on the squares' corners; the anticlockwise loop round the
        // most ground, or null when nothing is filled.
        private static List<Vector2Int> Largest(bool[] filled, int width, int depth)
        {
            bool At(int i, int k) => i >= 0 && k >= 0 && i < width && k < depth && filled[k * width + i];
            var edges = new Dictionary<Vector2Int, List<Vector2Int>>();   // from a corner to the corners its edges go to
            void Edge(int ax, int az, int bx, int bz)
            {
                var from = new Vector2Int(ax, az);
                if (!edges.TryGetValue(from, out var to)) edges[from] = to = new List<Vector2Int>(1);
                to.Add(new Vector2Int(bx, bz));
            }
            for (var k = 0; k < depth; k++)
                for (var i = 0; i < width; i++)
                {
                    if (!filled[k * width + i]) continue;
                    // The filled side always lies to the left of an edge.
                    if (!At(i, k - 1)) Edge(i, k, i + 1, k);
                    if (!At(i + 1, k)) Edge(i + 1, k, i + 1, k + 1);
                    if (!At(i, k + 1)) Edge(i + 1, k + 1, i, k + 1);
                    if (!At(i - 1, k)) Edge(i, k + 1, i, k);
                }

            List<Vector2Int> best = null;
            var bestArea = 0L;
            while (edges.Count > 0)
            {
                var start = default(Vector2Int);
                foreach (var key in edges.Keys) { start = key; break; }
                var loop = new List<Vector2Int> { start };
                var at = start;
                var heading = Vector2Int.zero;
                while (true)
                {
                    var choices = edges[at];
                    // Where two loops touch at a corner, turn as far left as possible, so each piece is traced on its own.
                    var pick = 0;
                    for (var c = 1; c < choices.Count; c++)
                        if (Turn(heading, choices[c] - at) > Turn(heading, choices[pick] - at)) pick = c;
                    var next = choices[pick];
                    choices.RemoveAt(pick);
                    if (choices.Count == 0) edges.Remove(at);
                    heading = next - at;
                    at = next;
                    if (at == start) break;
                    loop.Add(at);
                }
                var twice = 0L;
                for (int i = 0, j = loop.Count - 1; i < loop.Count; j = i++)
                    twice += (long)loop[j].x * loop[i].y - (long)loop[i].x * loop[j].y;
                if (twice > bestArea)
                {
                    bestArea = twice;
                    best = loop;
                }
            }
            return best;
        }

        // 2 for a left turn, 1 straight on, 0 a right turn; straight on for the first step.
        private static int Turn(Vector2Int heading, Vector2Int step)
        {
            if (heading == Vector2Int.zero) return 1;
            var cross = heading.x * step.y - heading.y * step.x;
            return cross > 0 ? 2 : cross == 0 ? 1 : 0;
        }

        // Fewer corners for a closed outline (Douglas-Peucker), from its two corners furthest apart.
        private static List<Vector2> Simplify(List<Vector2> loop, float tolerance)
        {
            if (loop.Count <= 3) return new List<Vector2>(loop);
            var far = 0;
            for (var i = 1; i < loop.Count; i++)
                if ((loop[i] - loop[0]).sqrMagnitude > (loop[far] - loop[0]).sqrMagnitude) far = i;
            var keep = new bool[loop.Count];
            keep[0] = keep[far] = true;
            Split(loop, 0, far, tolerance, keep);
            Split(loop, far, loop.Count, tolerance, keep);
            var result = new List<Vector2>();
            for (var i = 0; i < loop.Count; i++)
                if (keep[i]) result.Add(loop[i]);
            return result;
        }

        // Keeps the corner between a and b (b may be loop.Count, meaning corner 0) furthest from the line a-b while it is further than the tolerance.
        private static void Split(List<Vector2> loop, int a, int b, float tolerance, bool[] keep)
        {
            var stack = new Stack<(int, int)>();
            stack.Push((a, b));
            while (stack.Count > 0)
            {
                var (from, to) = stack.Pop();
                if (to - from < 2) continue;
                Vector2 p = loop[from], q = loop[to % loop.Count];
                var along = q - p;
                var length = along.magnitude;
                var worst = -1;
                var most = tolerance;
                for (var i = from + 1; i < to; i++)
                {
                    var off = length > 1e-6f ? Mathf.Abs(along.x * (loop[i].y - p.y) - along.y * (loop[i].x - p.x)) / length : (loop[i] - p).magnitude;
                    if (off <= most) continue;
                    most = off;
                    worst = i;
                }
                if (worst < 0) continue;
                keep[worst] = true;
                stack.Push((from, worst));
                stack.Push((worst, to));
            }
        }
    }
}
