using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// How much land drains into a river, which with the biome and the altitude says how much water it carries. The World Editor
    /// has worked that out for the whole world and the exported tiles hold it. Where they don't, and for a river drawn where the
    /// World Editor has none, it follows from the river's length (Hack 1957).
    /// </summary>
    internal static partial class RiverCourse
    {
        /// <summary>Square kilometres that drain through a place, or NaN where that is not known.</summary>
        internal delegate float Drainage(Vector2 place);

        private const float SOURCE_KM = 2f;             // a river has already come at least this far before its first node
        private const float HACK_KM = 1.4f, HACK_POWER = 0.6f;   // length = 1.4 km times the drained area in square km to the power 0.6
        private const float MOST_READ = 97f;            // square km from which the export's map no longer tells sizes apart
        private const float MOUTH_METRES = 120f;        // before its end, a reading may be of the water the river runs into
        private const int READ_RADIUS = 30;             // points either way in which the largest reading counts: a course wanders off the map's

        // Square kilometres that drain into the river at every point of a line, never fewer than at the point before.
        private static float[] Drained(Line line, WaterBody river, Drainage drainage, out bool known)
        {
            var n = line.Count;
            var read = new float[n];
            Array.Fill(read, float.NaN);
            var end = river.IntoID != 0 ? n - Math.Min(Mathf.RoundToInt(MOUTH_METRES / SPACING), n / 2) : n;
            for (var i = 0; i < end && drainage != null; i++) read[i] = drainage(line[i]);

            // The nearest rising curve to the logarithms of the readings: runs that would fall are averaged.
            var runs = new List<(float Sum, int Count, int End)>();
            for (var i = 0; i < end; i++)
            {
                var most = float.NaN;
                for (var k = Math.Max(i - READ_RADIUS, 0); k <= Math.Min(i + READ_RADIUS, end - 1); k++)
                    if (!(read[k] <= most) && !float.IsNaN(read[k])) most = read[k];
                if (float.IsNaN(most)) continue;
                (float Sum, int Count, int End) run = (Mathf.Log(Mathf.Max(most, 1e-6f)), 1, i);
                while (runs.Count > 0 && runs[^1].Sum / runs[^1].Count >= run.Sum / run.Count)
                {
                    run = (run.Sum + runs[^1].Sum, run.Count + runs[^1].Count, i);
                    runs.RemoveAt(runs.Count - 1);
                }
                runs.Add(run);
            }

            known = runs.Count > 0;
            var areas = new float[n];
            var next = 0;
            for (var i = 0; i < n; i++)
            {
                while (next + 1 < runs.Count && runs[next].End < i) next++;
                var area = Mathf.Pow((SOURCE_KM + i * SPACING / 1000f) / HACK_KM, 1f / HACK_POWER);
                if (runs.Count > 0) area = Mathf.Max(area, Mathf.Exp(runs[next].Sum / runs[next].Count));
                if (i > 0)
                {
                    area = Mathf.Max(area, areas[i - 1]);
                    if (areas[i - 1] >= MOST_READ) area = Mathf.Max(area, Mathf.Pow(Mathf.Pow(areas[i - 1], HACK_POWER) + SPACING / 1000f / HACK_KM, 1f / HACK_POWER));
                }
                areas[i] = area;
            }
            return areas;
        }

        // The rivers' routes between their nodes, and the water that rivers bring to the ones they run into. Both are needed
        // before any course is worked out, because a course follows the level of the river it joins.
        private sealed class Upstream
        {
            private readonly Dictionary<int, List<WaterBody>> _into;   // rivers by the body they run into
            private readonly Ground _ground;
            private readonly Drainage _drainage;
            private readonly Dictionary<int, List<Vector2>[]> _ways = new();
            private readonly HashSet<int> _asked = new();

            internal Site Site { get; }

            internal Upstream(Dictionary<int, List<WaterBody>> into, Ground ground, Drainage drainage, Site site)
            {
                _into = into;
                _ground = ground;
                _drainage = drainage;
                Site = site;
            }

            internal bool Height(Vector2 place, out float height) => _ground(place.x, place.y, out height);

            internal float[] Drained(Line line, WaterBody river, out bool known) => RiverCourse.Drained(line, river, _drainage, out known);

            /// <summary>For every node but the last, the way from it to the next.</summary>
            internal List<Vector2>[] Ways(WaterBody river)
            {
                if (_ways.TryGetValue(river.ID, out var ways)) return ways;
                ways = new List<Vector2>[river.Nodes.Count - 1];
                for (var i = 0; i < ways.Length; i++) ways[i] = Route(river.Nodes[i].Position, river.Nodes[i + 1].Position, _ground);
                return _ways[river.ID] = ways;
            }

            /// <summary>The water other rivers bring, by the point of the line where they do: square kilometres of average land.</summary>
            internal Dictionary<int, float> Joining(Line line, WaterBody river)
            {
                var joining = new Dictionary<int, float>();
                void Join(WaterBody other, int at)
                {
                    if (other.ID != river.ID && other.Nodes.Count >= MIN_NODES) joining[at] = joining.GetValueOrDefault(at) + Bring(other);
                }
                foreach (var other in Listed(_into, river.ID)) Join(other, other.ID != river.ID && other.Nodes.Count >= MIN_NODES ? line.Nearest(other.Nodes[^1].Position) : 0);
                // What runs into the lake this one comes from.
                if (river.FromID != 0)
                    foreach (var other in Listed(_into, river.FromID)) Join(other, 0);
                return joining;
            }

            /// <summary>The water a river has at its end. It is only worked out for rivers that don't know theirs.</summary>
            internal float Bring(WaterBody river)
            {
                if (river.Brings >= 0f) return river.Brings;
                if (!_asked.Add(river.ID) || river.Nodes.Count < MIN_NODES) return 0f;   // it runs in a circle, or nowhere yet
                var stops = new List<Vector2>();
                foreach (var node in river.Nodes) stops.Add(node.Position);
                var line = Line.Through(stops, Ways(river));
                return river.Brings = line.Count > MAX_POINTS ? 0f : new Land(line, river, this, 1f).Brings;
            }
        }
    }
}
