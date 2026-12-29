using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// The floors of a baked cave as a graph: one point in each grid column at each level where rock has open air above it, joined to
    /// the points of the columns round it that a player could step to. Streams and paths find their way over it.
    /// </summary>
    internal sealed class CaveFloor
    {
        private const float HEADROOM = 2.5f;     // metres of open air a floor needs above it
        private const float STEP = 1.2f;         // the highest step between neighbouring points
        private const float SLOPE = 0.7f;        // the steepest slope between them, as rise over run (35 degrees)

        internal readonly List<Vector3> Points = new();
        /// <summary>Metres of open air over each point.</summary>
        internal readonly List<float> Headroom = new();
        private readonly List<List<int>> _links = new();

        internal IReadOnlyList<int> Links(int point) => _links[point];

        /// <summary>The floor graph of a field, leaving out the places <paramref name="skip"/> says are not the cave's (the land).</summary>
        internal static CaveFloor Build(CaveField field, Func<Vector3, bool> skip = null)
        {
            var floor = new CaveFloor();
            var columns = new List<int>[field.X * field.Z];
            for (var z = 0; z < field.Z; z++)
                for (var x = 0; x < field.X; x++)
                    for (var y = 1; y < field.Y; y++)
                    {
                        float below = field.Values[field.Index(x, y - 1, z)], here = field.Values[field.Index(x, y, z)];
                        if (below < 0f || here >= 0f) continue;
                        var top = y;
                        while (top < field.Y && field.Values[field.Index(x, top, z)] < 0f) top++;
                        var place = field.At(x, y - 1, z) + Vector3.up * (field.Cell * below / (below - here));
                        var headroom = field.At(x, top, z).y - place.y;
                        if (headroom < HEADROOM || (skip != null && skip(place))) continue;
                        columns[z * field.X + x] ??= new List<int>();
                        columns[z * field.X + x].Add(floor.Points.Count);
                        floor.Points.Add(place);
                        floor.Headroom.Add(headroom);
                        floor._links.Add(new List<int>());
                    }
            for (var z = 0; z < field.Z; z++)
                for (var x = 0; x < field.X; x++)
                {
                    var here = columns[z * field.X + x];
                    if (here == null) continue;
                    for (var dz = 0; dz <= 1; dz++)
                        for (var dx = -1; dx <= 1; dx++)
                        {
                            if (dz == 0 && dx <= 0) continue;   // each pair of columns once
                            int nx = x + dx, nz = z + dz;
                            if (nx < 0 || nx >= field.X || nz >= field.Z) continue;
                            var there = columns[nz * field.X + nx];
                            if (there == null) continue;
                            var run = field.Cell * Mathf.Sqrt(dx * dx + dz * dz);
                            foreach (var a in here)
                                foreach (var b in there)
                                {
                                    var rise = Mathf.Abs(floor.Points[a].y - floor.Points[b].y);
                                    if (rise > STEP || rise > SLOPE * run + 0.3f) continue;
                                    floor._links[a].Add(b);
                                    floor._links[b].Add(a);
                                }
                        }
                }
            return floor;
        }

        /// <summary>The floor point nearest a place, or -1 when there is none within <paramref name="reach"/> metres.</summary>
        internal int Nearest(Vector3 place, float reach = 6f)
        {
            var best = -1;
            var bestDistance = reach * reach;
            for (var i = 0; i < Points.Count; i++)
            {
                var distance = (Points[i] - place).sqrMagnitude;
                if (distance >= bestDistance) continue;
                bestDistance = distance;
                best = i;
            }
            return best;
        }

        /// <summary>
        /// The cheapest way from one point to another, as the points in order, or null when there is none. <paramref name="cost"/> gives
        /// the cost of the step from a point to a linked one.
        /// </summary>
        internal List<int> Route(int from, int to, Func<int, int, float> cost)
        {
            if (from < 0 || to < 0) return null;
            var best = new float[Points.Count];
            var previous = new int[Points.Count];
            Array.Fill(best, float.MaxValue);
            best[from] = 0f;
            previous[from] = -1;
            var open = new Heap();
            open.Push(from, 0f);
            while (open.Count > 0)
            {
                var (point, spent) = open.Pop();
                if (spent > best[point]) continue;
                if (point == to) break;
                foreach (var next in _links[point])
                {
                    var total = spent + cost(point, next);
                    if (total >= best[next]) continue;
                    best[next] = total;
                    previous[next] = point;
                    open.Push(next, total);
                }
            }
            if (best[to] == float.MaxValue) return null;
            var route = new List<int>();
            for (var point = to; point >= 0; point = previous[point]) route.Add(point);
            route.Reverse();
            return route;
        }

        /// <summary>The length of a step between linked points.</summary>
        internal float Length(int a, int b) => (Points[a] - Points[b]).magnitude;

        // A binary heap of points by cost, smallest first.
        private sealed class Heap
        {
            private readonly List<(int Point, float Cost)> _items = new();
            internal int Count => _items.Count;

            internal void Push(int point, float cost)
            {
                _items.Add((point, cost));
                var i = _items.Count - 1;
                while (i > 0)
                {
                    var parent = (i - 1) / 2;
                    if (_items[parent].Cost <= _items[i].Cost) break;
                    (_items[parent], _items[i]) = (_items[i], _items[parent]);
                    i = parent;
                }
            }

            internal (int Point, float Cost) Pop()
            {
                var top = _items[0];
                var last = _items.Count - 1;
                _items[0] = _items[last];
                _items.RemoveAt(last);
                var i = 0;
                while (true)
                {
                    int left = 2 * i + 1, right = left + 1, least = i;
                    if (left < _items.Count && _items[left].Cost < _items[least].Cost) least = left;
                    if (right < _items.Count && _items[right].Cost < _items[least].Cost) least = right;
                    if (least == i) break;
                    (_items[least], _items[i]) = (_items[i], _items[least]);
                    i = least;
                }
                return top;
            }
        }
    }
}
