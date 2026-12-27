using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// How to find a place on or beside a road, counted from its start, for everything that is built along roads: slabs and kerbs
    /// (RoadStones), the rock of cuts (RoadCutting) and bridges (RoadBridges). Neighbouring tiles get the same places.
    /// </summary>
    internal static class TerrainTileRoadMesh
    {
        /// <summary>One road's course with its distances along, and the place of anything along and beside it.</summary>
        internal sealed class Section
        {
            private readonly Road _road;
            private readonly List<RoadPoint> _course;
            private readonly float[] _arc;
            private readonly Vector2[] _left;   // at each course point: the unit vector to the left, turning smoothly round bends
            internal readonly float Length;
            internal readonly float MaxHalf;

            internal Section(Road road)
            {
                _road = road;
                _course = road.Course;
                var n = _course.Count;
                _arc = new float[n];
                for (var i = 1; i < n; i++) _arc[i] = _arc[i - 1] + Vector2.Distance(_course[i].Position, _course[i - 1].Position);
                Length = _arc[n - 1];

                _left = new Vector2[n];
                for (var i = 0; i < n; i++)
                {
                    var d = _course[Mathf.Min(n - 1, i + 1)].Position - _course[Mathf.Max(0, i - 1)].Position;
                    var m = Mathf.Max(1e-5f, d.magnitude);
                    _left[i] = new Vector2(-d.y / m, d.x / m);
                }
                for (var i = 0; i < n; i++) MaxHalf = Mathf.Max(MaxHalf, _course[i].HalfWidth);
            }

            private int Find(float s)
            {
                int lo = 0, hi = _arc.Length - 2;
                while (lo < hi)
                {
                    var mid = (lo + hi + 1) >> 1;
                    if (_arc[mid] <= s) lo = mid; else hi = mid - 1;
                }
                return lo;
            }

            internal float Half(float s)
            {
                var i = Find(s);
                var t = Mathf.Clamp01((s - _arc[i]) / Mathf.Max(1e-4f, _arc[i + 1] - _arc[i]));
                return Mathf.Lerp(_course[i].HalfWidth, _course[i + 1].HalfWidth, t);
            }

            // The world X, Z of the place s metres along the course and aside metres to its left.
            internal Vector2 Place(float s, float aside)
            {
                var i = Find(s);
                var t = Mathf.Clamp01((s - _arc[i]) / Mathf.Max(1e-4f, _arc[i + 1] - _arc[i]));
                var p = Vector2.Lerp(_course[i].Position, _course[i + 1].Position, t);
                var left = Vector2.Lerp(_left[i], _left[i + 1], t);
                var m = Mathf.Max(1e-5f, left.magnitude);
                return new Vector2(p.x + left.x / m * aside, p.y + left.y / m * aside);
            }

            // The road's surface level on its centre line, s metres along.
            internal float Level(float s)
            {
                var i = Find(s);
                var t = Mathf.Clamp01((s - _arc[i]) / Mathf.Max(1e-4f, _arc[i + 1] - _arc[i]));
                return Mathf.Lerp(_course[i].Level, _course[i + 1].Level, t);
            }

            // The height of the crowned surface at a place, with no sinking, rut or lift: a bridge does not sink.
            internal float SurfaceY(float s, float aside)
            {
                var i = Find(s);
                var t = Mathf.Clamp01((s - _arc[i]) / Mathf.Max(1e-4f, _arc[i + 1] - _arc[i]));
                var point = new RoadPoint { Level = Mathf.Lerp(_course[i].Level, _course[i + 1].Level, t), HalfWidth = Mathf.Lerp(_course[i].HalfWidth, _course[i + 1].HalfWidth, t) };
                return RoadGrade.Surface(_road, point, 0f, aside);
            }
        }
    }
}
