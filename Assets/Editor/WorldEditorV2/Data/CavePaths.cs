using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// The worn paths of a cave, as the surface roads are laid: from the mouth to every chamber and every passage end, keeping to the middle of the way, off
    /// steep ground and out of the water, and joining into one branching network. Paths never cut the rock: they are only paint,
    /// the floor worn darker and smoother, which the cliff shader draws from the shell's texture coordinates.
    /// </summary>
    internal sealed class CavePaths
    {
        private const float GRADE_COST = 6f;       // how much every metre of climb or fall costs, in metres of going on
        private const float WATER_KEEP = 2.5f;     // metres from the water's edge that paths keep where they can
        private const float WATER_COST = 25f;      // the cost of a step inside that, in metres
        private const float WALL_COST = 4f;        // the cost of a step where the roof is low, in metres
        private const float SHARED = 0.35f;        // the share of the cost a step along a path already laid costs
        private const float BUCKET = 4f;           // metres across the buckets the path points are sorted into

        /// <summary>The points every path passes, about every 1.5 m.</summary>
        internal readonly List<Vector3> Points = new();
        private readonly Dictionary<Vector2Int, List<int>> _buckets = new();
        private float _half;

        /// <summary>Lays the paths, or returns null when the cave has none or the mouth has no floor.</summary>
        internal static CavePaths Plan(Cave cave, CaveFloor floor, CaveWater water, Vector3 start, float width = 0f)
        {
            if (!cave.Paths) return null;
            var from = floor.Nearest(start, 8f);
            if (from < 0) return null;
            var paths = new CavePaths { _half = Mathf.Max(0.5f, (width > 0f ? width : cave.PathWidth) * 0.5f) };
            var laid = new HashSet<int>();
            float Cost(int a, int b)
            {
                var cost = floor.Length(a, b) + GRADE_COST * Mathf.Abs(floor.Points[b].y - floor.Points[a].y);
                if (water != null && water.Distance(floor.Points[b]) < WATER_KEEP) cost += WATER_COST;
                if (floor.Headroom[b] < CaveDocument.MIN_PASSAGE_HEIGHT - 1f) cost += WALL_COST;
                return laid.Contains(b) ? cost * SHARED : cost;
            }

            // Every chamber and the far end of every passage that goes no further, furthest first, so the nearer ones branch off its path.
            var targets = new List<Vector3>();
            foreach (var chamber in cave.Chambers) targets.Add(chamber.Floor);
            for (var i = 1; i < cave.Nodes.Count; i++)
                if (!cave.Nodes[i].Chamber && CaveGraph.Children(cave, i).Count == 0) targets.Add(cave.Nodes[i].Floor);
            targets.Sort((a, b) => (b - start).sqrMagnitude.CompareTo((a - start).sqrMagnitude));
            foreach (var target in targets)
            {
                var route = floor.Route(from, floor.Nearest(target, 8f), Cost);
                if (route == null) continue;
                foreach (var point in route)
                    if (laid.Add(point)) paths.Add(floor.Points[point]);
            }
            return paths.Points.Count > 0 ? paths : null;
        }

        private void Add(Vector3 point)
        {
            var key = Key(point);
            if (!_buckets.TryGetValue(key, out var bucket)) _buckets[key] = bucket = new List<int>();
            bucket.Add(Points.Count);
            Points.Add(point);
        }

        private static Vector2Int Key(Vector3 point) => new(Mathf.FloorToInt(point.x / BUCKET), Mathf.FloorToInt(point.z / BUCKET));

        /// <summary>
        /// How worn the floor is at a place on the shell, 0..1: full on the path, fading out over a metre at its edges. Only floors
        /// that face up and lie within a metre and a half of the path's height wear.
        /// </summary>
        internal float Worn(Vector3 place, Vector3 normal)
        {
            if (normal.y < 0.5f) return 0f;
            var key = Key(place);
            var best = float.MaxValue;
            for (var dz = -1; dz <= 1; dz++)
                for (var dx = -1; dx <= 1; dx++)
                {
                    if (!_buckets.TryGetValue(new Vector2Int(key.x + dx, key.y + dz), out var bucket)) continue;
                    foreach (var i in bucket)
                    {
                        var point = Points[i];
                        if (Mathf.Abs(point.y - place.y) > 1.5f) continue;
                        best = Mathf.Min(best, new Vector2(place.x - point.x, place.z - point.z).sqrMagnitude);
                    }
                }
            if (best == float.MaxValue) return 0f;
            var t = Mathf.Clamp01((Mathf.Sqrt(best) - (_half - 0.5f)) / 1f);
            return (1f - t * t * (3f - 2f * t)) * Mathf.Clamp01((normal.y - 0.5f) / 0.3f);
        }
    }
}
