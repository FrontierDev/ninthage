using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// The roads of the world as a graph, for systems that travel along them (paths for non-player characters, maps, caravans):
    /// nodes where roads end, meet or cross, and edges between them that follow a road's course. Built from the saved roads' courses
    /// alone, in plan and height, so it needs no tiles. Where a road ends within <see cref="JOIN_DISTANCE"/> of another road at about
    /// the same height the two are joined there (the other road is split); where two roads cross at about the same height they are
    /// joined at the crossing; a road that passes over or under another (heights differing by more than <see cref="JOIN_HEIGHT"/>) is
    /// not joined. The same roads always give the same graph.
    /// </summary>
    internal static class RoadGraph
    {
        internal const int FORMAT = 1;
        internal const float JOIN_DISTANCE = 6f;     // metres: a road end this close to another road joins it
        internal const float JOIN_HEIGHT = 3f;       // metres: roads further apart in height than this are not joined
        internal const float MERGE_ALONG = 1f;       // metres: joins closer together along a road are one join
        internal const float SIMPLIFY = 0.5f;        // metres: how far an edge's saved line may stray from the course
        internal const float STRAIGHT_RADIUS = 1000f; // metres: the tightest radius reported for an edge with no real turn

        [Serializable]
        internal sealed class Node
        {
            public int ID;
            /// <summary>World X, height of the road surface, world Z.</summary>
            public Vector3 Position;
            /// <summary>How many edges end here (an edge that starts and ends here counts twice). 1 is a dead end.</summary>
            public int Degree;
        }

        [Serializable]
        internal sealed class Edge
        {
            public int ID;
            public int RoadID;
            public RoadKind Kind;
            public RoadSurface Surface;
            public int From;
            public int To;
            /// <summary>Metres along the road's surface, following its slope.</summary>
            public float Length;
            /// <summary>Width of the driven surface, metres, at its narrowest on this edge.</summary>
            public float Width;
            /// <summary>The road's Disrepair, 0 new .. 1 as bad as it gets.</summary>
            public float Disrepair;
            /// <summary>Steepest slope as a fraction (0.1 is 10%), either way.</summary>
            public float MaxGrade;
            /// <summary>Metres climbed and descended going From to To.</summary>
            public float Ascent;
            public float Descent;
            /// <summary>Tightest turn on this edge in metres of radius; <see cref="STRAIGHT_RADIUS"/> when nothing is tighter.</summary>
            public float MinRadius;
            /// <summary>How many hairpin bends it has.</summary>
            public int Hairpins;
            /// <summary>The line of the edge, From to To, as x, y, z of each point in turn (so three numbers a point): the first point is the From node and the last the To node.</summary>
            public float[] Points;
        }

        [Serializable]
        internal sealed class Data
        {
            public int Format = FORMAT;
            public List<Node> Nodes = new();
            public List<Edge> Edges = new();
            /// <summary>Roads left out, and why. Not saved.</summary>
            [NonSerialized] public List<string> Notes = new();
        }

        private struct Cut
        {
            internal float S;
            internal int Node;
        }

        private sealed class Line
        {
            internal Road Road;
            internal float[] Arc;
            internal Rect Box;
            internal List<Cut> Cuts = new();
            internal float Length => Arc[Arc.Length - 1];
        }

        /// <summary>Builds the graph of <paramref name="roads"/>. Roads with no course are left out and named in <see cref="Data.Notes"/>.</summary>
        internal static Data Build(IReadOnlyList<Road> roads)
        {
            var data = new Data();
            var lines = new List<Line>();
            foreach (var road in roads)
            {
                if (road.Course == null || road.Course.Count < 2)
                {
                    data.Notes.Add($"Road {road.ID} has no course, so it is not in the graph.");
                    continue;
                }
                var line = new Line { Road = road, Arc = new float[road.Course.Count] };
                for (var i = 1; i < road.Course.Count; i++)
                    line.Arc[i] = line.Arc[i - 1] + Vector2.Distance(road.Course[i].Position, road.Course[i - 1].Position);
                var box = road.Bounds();
                line.Box = Rect.MinMaxRect(box.xMin - JOIN_DISTANCE, box.yMin - JOIN_DISTANCE, box.xMax + JOIN_DISTANCE, box.yMax + JOIN_DISTANCE);
                lines.Add(line);
            }
            lines.Sort((a, b) => a.Road.ID.CompareTo(b.Road.ID));

            // Nodes are made in any number and joined together: parent[] says which node each stands for.
            var parent = new List<int>();
            var place = new List<Vector3>();
            int NewNode(Vector3 position)
            {
                parent.Add(parent.Count);
                place.Add(position);
                return parent.Count - 1;
            }
            int Root(int node)
            {
                while (parent[node] != node)
                {
                    parent[node] = parent[parent[node]];
                    node = parent[node];
                }
                return node;
            }
            void Join(int a, int b)
            {
                a = Root(a);
                b = Root(b);
                if (a == b) return;
                if (a > b) (a, b) = (b, a);
                parent[b] = a;
            }

            foreach (var line in lines)
            {
                line.Cuts.Add(new Cut { S = 0f, Node = NewNode(PointAt(line, 0f)) });
                line.Cuts.Add(new Cut { S = line.Length, Node = NewNode(PointAt(line, line.Length)) });
            }

            // A road that ends on another road joins it there.
            for (var a = 0; a < lines.Count; a++)
            {
                for (var end = 0; end < 2; end++)
                {
                    var own = lines[a];
                    var endNode = own.Cuts[end].Node;
                    var at = place[endNode];
                    var found = false;
                    var bestDistance = JOIN_DISTANCE;
                    var bestLine = -1;
                    var bestS = 0f;
                    for (var b = 0; b < lines.Count; b++)
                    {
                        if (b == a || !lines[b].Box.Contains(new Vector2(at.x, at.z))) continue;
                        if (Nearest(lines[b], new Vector2(at.x, at.z), at.y, out var s, out var distance) && distance < bestDistance)
                        {
                            bestDistance = distance;
                            bestLine = b;
                            bestS = s;
                            found = true;
                        }
                    }
                    if (!found) continue;
                    var other = lines[bestLine];
                    if (bestS < MERGE_ALONG) Join(endNode, other.Cuts[0].Node);
                    else if (other.Length - bestS < MERGE_ALONG) Join(endNode, other.Cuts[1].Node);
                    else
                    {
                        var node = NewNode(PointAt(other, bestS));
                        other.Cuts.Add(new Cut { S = bestS, Node = node });
                        Join(endNode, node);
                    }
                }
            }

            // Two roads that cross at about the same height join where they cross.
            for (var a = 0; a < lines.Count; a++)
            {
                for (var b = a + 1; b < lines.Count; b++)
                {
                    if (!lines[a].Box.Overlaps(lines[b].Box)) continue;
                    Cross(lines[a], lines[b], (sa, sb, point) =>
                    {
                        var node = NewNode(point);
                        lines[a].Cuts.Add(new Cut { S = sa, Node = node });
                        lines[b].Cuts.Add(new Cut { S = sb, Node = node });
                    });
                }
            }

            // Edges: each road between its joins, in order along it.
            var ids = new Dictionary<int, int>();
            int Number(int node)
            {
                node = Root(node);
                if (ids.TryGetValue(node, out var id)) return id;
                id = data.Nodes.Count + 1;
                ids[node] = id;
                data.Nodes.Add(new Node { ID = id, Position = place[node] });
                return id;
            }
            foreach (var line in lines)
            {
                var cuts = line.Cuts;
                cuts.Sort((x, y) => x.S != y.S ? x.S.CompareTo(y.S) : x.Node.CompareTo(y.Node));
                var kept = new List<Cut> { cuts[0] };
                for (var i = 1; i < cuts.Count; i++)
                {
                    var last = kept[kept.Count - 1];
                    if (cuts[i].S - last.S < MERGE_ALONG && i < cuts.Count - 1)
                    {
                        Join(last.Node, cuts[i].Node);
                        continue;
                    }
                    if (cuts[i].S - last.S < MERGE_ALONG)   // the last cut is the road's end: it wins
                    {
                        Join(last.Node, cuts[i].Node);
                        kept[kept.Count - 1] = new Cut { S = cuts[i].S, Node = last.Node };
                        continue;
                    }
                    kept.Add(cuts[i]);
                }
                for (var i = 0; i + 1 < kept.Count; i++)
                    data.Edges.Add(MakeEdge(line, kept[i], kept[i + 1], data.Edges.Count + 1, Number));
            }
            // Nodes of edges are numbered as they are first used; make the end points of every line exactly the node's.
            foreach (var edge in data.Edges)
            {
                var from = data.Nodes[edge.From - 1].Position;
                var to = data.Nodes[edge.To - 1].Position;
                edge.Points[0] = from.x; edge.Points[1] = from.y; edge.Points[2] = from.z;
                var n = edge.Points.Length;
                edge.Points[n - 3] = to.x; edge.Points[n - 2] = to.y; edge.Points[n - 1] = to.z;
                data.Nodes[edge.From - 1].Degree++;
                data.Nodes[edge.To - 1].Degree++;
            }
            return data;
        }

        /// <summary>The graph as JSON text.</summary>
        internal static string ToJson(Data data) => JsonUtility.ToJson(data, true);

        private static Vector3 PointAt(Line line, float s)
        {
            var course = line.Road.Course;
            var i = Segment(line, s);
            var t = Mathf.Clamp01((s - line.Arc[i]) / Mathf.Max(1e-4f, line.Arc[i + 1] - line.Arc[i]));
            var p = Vector2.Lerp(course[i].Position, course[i + 1].Position, t);
            return new Vector3(p.x, Mathf.Lerp(course[i].Level, course[i + 1].Level, t), p.y);
        }

        private static int Segment(Line line, float s)
        {
            int lo = 0, hi = line.Arc.Length - 2;
            while (lo < hi)
            {
                var mid = (lo + hi + 1) >> 1;
                if (line.Arc[mid] <= s) lo = mid; else hi = mid - 1;
            }
            return lo;
        }

        // The place on the line nearest to a point in plan whose height is within JOIN_HEIGHT of the point's.
        private static bool Nearest(Line line, Vector2 point, float level, out float s, out float distance)
        {
            var course = line.Road.Course;
            s = 0f;
            distance = float.MaxValue;
            for (var i = 0; i + 1 < course.Count; i++)
            {
                var a = course[i].Position;
                var d = course[i + 1].Position - a;
                var length2 = d.sqrMagnitude;
                var t = length2 < 1e-8f ? 0f : Mathf.Clamp01(Vector2.Dot(point - a, d) / length2);
                var at = a + d * t;
                var gap = Vector2.Distance(at, point);
                if (gap >= distance) continue;
                if (Mathf.Abs(Mathf.Lerp(course[i].Level, course[i + 1].Level, t) - level) > JOIN_HEIGHT) continue;
                distance = gap;
                s = line.Arc[i] + t * (line.Arc[i + 1] - line.Arc[i]);
            }
            return distance < float.MaxValue;
        }

        // Calls found for every place two lines cross in plan at about the same height and not near either one's ends.
        private static void Cross(Line a, Line b, Action<float, float, Vector3> found)
        {
            var ca = a.Road.Course;
            var cb = b.Road.Course;
            for (var i = 0; i + 1 < ca.Count; i++)
            {
                Vector2 p = ca[i].Position, r = ca[i + 1].Position - p;
                float minX = Mathf.Min(p.x, p.x + r.x), maxX = Mathf.Max(p.x, p.x + r.x), minY = Mathf.Min(p.y, p.y + r.y), maxY = Mathf.Max(p.y, p.y + r.y);
                for (var j = 0; j + 1 < cb.Count; j++)
                {
                    Vector2 q = cb[j].Position, s = cb[j + 1].Position - q;
                    if (Mathf.Max(q.x, q.x + s.x) < minX || Mathf.Min(q.x, q.x + s.x) > maxX || Mathf.Max(q.y, q.y + s.y) < minY || Mathf.Min(q.y, q.y + s.y) > maxY) continue;
                    var denominator = r.x * s.y - r.y * s.x;
                    if (Mathf.Abs(denominator) < 1e-9f) continue;
                    var t = ((q.x - p.x) * s.y - (q.y - p.y) * s.x) / denominator;
                    var u = ((q.x - p.x) * r.y - (q.y - p.y) * r.x) / denominator;
                    if (t < 0f || t >= 1f || u < 0f || u >= 1f) continue;
                    var sa = a.Arc[i] + t * (a.Arc[i + 1] - a.Arc[i]);
                    var sb = b.Arc[j] + u * (b.Arc[j + 1] - b.Arc[j]);
                    if (sa < JOIN_DISTANCE || a.Length - sa < JOIN_DISTANCE || sb < JOIN_DISTANCE || b.Length - sb < JOIN_DISTANCE) continue;
                    var levelA = Mathf.Lerp(ca[i].Level, ca[i + 1].Level, t);
                    var levelB = Mathf.Lerp(cb[j].Level, cb[j + 1].Level, u);
                    if (Mathf.Abs(levelA - levelB) > JOIN_HEIGHT) continue;
                    var at = p + r * t;
                    found(sa, sb, new Vector3(at.x, (levelA + levelB) * 0.5f, at.y));
                }
            }
        }

        private static Edge MakeEdge(Line line, Cut from, Cut to, int id, Func<int, int> number)
        {
            var road = line.Road;
            var course = road.Course;
            var edge = new Edge
            {
                ID = id, RoadID = road.ID, Kind = road.Kind, Surface = road.Surface, From = number(from.Node), To = number(to.Node),
                Disrepair = road.Disrepair, Width = float.MaxValue, MinRadius = STRAIGHT_RADIUS
            };
            // The unsimplified line from one cut to the next.
            var points = new List<Vector3> { PointAt(line, from.S) };
            var i0 = Segment(line, from.S) + 1;
            for (var i = i0; i < course.Count && line.Arc[i] < to.S; i++)
                if (line.Arc[i] > from.S) points.Add(new Vector3(course[i].Position.x, course[i].Level, course[i].Position.y));
            points.Add(PointAt(line, to.S));
            for (var i = 1; i < points.Count; i++)
            {
                var step = points[i] - points[i - 1];
                edge.Length += step.magnitude;
                if (step.y > 0f) edge.Ascent += step.y; else edge.Descent -= step.y;
            }
            var inside = false;
            for (var i = 0; i < course.Count; i++)
            {
                if (line.Arc[i] < from.S - 1e-3f || line.Arc[i] > to.S + 1e-3f) continue;
                edge.Width = Mathf.Min(edge.Width, course[i].HalfWidth * 2f);
                edge.MaxGrade = Mathf.Max(edge.MaxGrade, Mathf.Abs(course[i].Grade));
                if (Mathf.Abs(course[i].Curve) > 1f / STRAIGHT_RADIUS) edge.MinRadius = Mathf.Min(edge.MinRadius, 1f / Mathf.Abs(course[i].Curve));
                var hairpin = course[i].Hairpin > 0.5f;
                if (hairpin && !inside) edge.Hairpins++;
                inside = hairpin;
            }
            if (edge.Width == float.MaxValue) edge.Width = road.Width;
            var kept = Simplify(points);
            edge.Points = new float[kept.Count * 3];
            for (var i = 0; i < kept.Count; i++)
            {
                edge.Points[i * 3] = kept[i].x;
                edge.Points[i * 3 + 1] = kept[i].y;
                edge.Points[i * 3 + 2] = kept[i].z;
            }
            return edge;
        }

        // Douglas-Peucker: the points that keep the line within SIMPLIFY metres of the original, done with a stack so a long road cannot overflow.
        private static List<Vector3> Simplify(List<Vector3> points)
        {
            var keep = new bool[points.Count];
            keep[0] = true;
            keep[points.Count - 1] = true;
            var work = new Stack<(int, int)>();
            work.Push((0, points.Count - 1));
            while (work.Count > 0)
            {
                var (first, last) = work.Pop();
                var worst = -1;
                var most = SIMPLIFY;
                for (var i = first + 1; i < last; i++)
                {
                    var gap = Gap(points[i], points[first], points[last]);
                    if (gap > most) { most = gap; worst = i; }
                }
                if (worst < 0) continue;
                keep[worst] = true;
                work.Push((first, worst));
                work.Push((worst, last));
            }
            var result = new List<Vector3>();
            for (var i = 0; i < points.Count; i++) if (keep[i]) result.Add(points[i]);
            return result;
        }

        private static float Gap(Vector3 p, Vector3 a, Vector3 b)
        {
            var d = b - a;
            var length2 = d.sqrMagnitude;
            var t = length2 < 1e-10f ? 0f : Mathf.Clamp01(Vector3.Dot(p - a, d) / length2);
            return (p - (a + d * t)).magnitude;
        }
    }
}
