using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// What roads build above the ground of one exported tile: bridges. The surface of a road is not here: the terrain draws earth,
    /// gravel and cobbles itself (RoadPaint), slabs and kerbs are stones of their own (RoadStones), and RoadCutting builds hewn rock.
    /// Everything is counted from the start of the road, so neighbouring tiles share every vertex, and a quad belongs to the tile
    /// its centre is in. Depends only on the roads, the tile and the ground heights, so a re-bake gives the same result.
    /// </summary>
    internal static class TerrainTileRoadMesh
    {
        internal const int VERSION = 6;

        private const float ROW = 0.5f;               // metres along the road between the rows of a bridge
        private const float END_FADE = 12f;           // as RoadGrade: metres from either end over which the road runs into the ground
        private const float MIN_AREA = 1e-6f;         // square metres; smaller quads are dropped
        private const float DECK_THICKNESS = 0.8f;    // a bridge: metres of stone under the surface
        private const float PARAPET_THICKNESS = 0.45f;
        private const float PARAPET_HEIGHT = 0.95f;   // above the deck
        private const float PARAPET_GAP = 0.1f;       // metres from the edge of the surface to the parapet
        private const float DECK_COLUMN = 0.5f;       // metres across a bridge between columns
        private const float ABUTMENT_DEPTH = 0.6f;    // metres the end walls reach below the ground


        internal sealed class Result
        {
            internal Vector3[] Vertices;   // terrain-local metres
            internal Vector2[] Uvs;        // metres across the road (left positive) and metres along it from its start
            internal Vector2[] Wear;       // how much of the surface is gone here 0..1, how overgrown 0..1
            internal Vector2[] Kinds;      // RoadSurface as a number, the road's ID
            internal Color[] Colors;       // R rut depth, G pothole depth, B washout depth (each 0..1 of its largest), A 1 on the road and 0 beyond its ragged edge
            internal Vector3[] Normals;
            internal int[] Triangles;      // clockwise seen from above (front faces up)
        }

        /// <summary>
        /// Bakes tile (<paramref name="chunkX"/>, <paramref name="chunkZ"/>). <paramref name="originY"/> is the Terrain object's world Y;
        /// <paramref name="ground"/> returns the world Y of the (graded) ground at a world X, Z. Returns null when there is nothing to build.
        /// Where <paramref name="bridges"/> (may be null) carry a road over a river, a deck with parapets and abutments is built.
        /// </summary>
        internal static Result Build(IReadOnlyList<Road> roads, int chunkX, int chunkZ, float originY, Func<float, float, float> ground, IReadOnlyList<RoadBridge> bridges = null)
        {
            const float SIZE = TerrainChunkExport.CHUNK_METRES;
            float minX = (chunkX - 0.5f) * SIZE, minZ = (chunkZ - 0.5f) * SIZE, maxX = minX + SIZE, maxZ = minZ + SIZE;

            var vertices = new List<Vector3>();
            var uvs = new List<Vector2>();
            var wear = new List<Vector2>();
            var kinds = new List<Vector2>();
            var colors = new List<Color>();
            var normals = new List<Vector3>();
            var triangles = new List<int>();

            foreach (var road in roads)
            {
                if (road.Course == null || road.Course.Count < 2) continue;
                var box = road.Bounds();
                if (box.xMax < minX || box.xMin >= maxX || box.yMax < minZ || box.yMin >= maxZ) continue;
                var section = new Section(road);
                var spans = bridges == null ? null : new List<RoadBridge>(bridges).FindAll(bridge => bridge.RoadID == road.ID);

                if (spans != null)
                    foreach (var bridge in spans) AddBridge(section, road, bridge);

            }

            // One flat quad of a bridge, a-b-c-d going round it, facing the way of `outward`. Belongs to this tile if its centre does.
            void AddQuad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 outward, Vector2 uvA, Vector2 uvB, Vector2 uvC, Vector2 uvD, Vector2 kind, Vector2 wearUv)
            {
                var centre = (a + b + c + d) * 0.25f;
                if (centre.x < minX || centre.x >= maxX || centre.z < minZ || centre.z >= maxZ) return;
                var n = Vector3.Cross(b - a, c - a);
                if (n.sqrMagnitude < 1e-10f) n = Vector3.Cross(c - a, d - a);
                if (n.sqrMagnitude < 1e-10f) return;
                if (Vector3.Dot(n, outward) < 0f)
                {
                    (a, b, c, d) = (d, c, b, a);
                    (uvA, uvB, uvC, uvD) = (uvD, uvC, uvB, uvA);
                }
                var normal = Vector3.Cross(b - a, c - a).normalized;   // front faces are the ones this points out of
                var first = vertices.Count;
                var corners = new[] { a, b, c, d };
                var corner = new[] { uvA, uvB, uvC, uvD };
                for (var i = 0; i < 4; i++)
                {
                    vertices.Add(new Vector3(corners[i].x - minX, corners[i].y - originY, corners[i].z - minZ));
                    uvs.Add(corner[i]);
                    wear.Add(wearUv);
                    kinds.Add(kind);
                    colors.Add(new Color(0f, 0f, 0f, 1f));
                    normals.Add(normal);
                }
                AddTriangle(first, first + 1, first + 2);
                AddTriangle(first, first + 2, first + 3);
            }

            void AddBridge(Section section, Road road, RoadBridge bridge)
            {
                var kind = new Vector2((float)RoadSurface.Flagstone, road.ID);
                var wearUv = new Vector2(road.Wear.SurfaceLoss * 0.3f, road.Wear.Overgrowth * 0.6f);
                for (var s = bridge.From; s < bridge.To - 1e-4f; s += ROW)
                {
                    var s1 = Mathf.Min(s + ROW, bridge.To);
                    // Both ends of this row: the centre line, the way across, the surface level.
                    var half0 = section.Half(s) + PARAPET_GAP;
                    var half1 = section.Half(s1) + PARAPET_GAP;
                    Vector3 At(float along, float aside, float up)
                    {
                        var place = section.Place(along, aside);
                        return new Vector3(place.x, section.Level(along) + up, place.y);
                    }
                    Vector3 Surface(float along, float aside)
                    {
                        var place = section.Place(along, aside);
                        return new Vector3(place.x, section.SurfaceY(along, aside), place.y);
                    }
                    var columns = Mathf.Max(2, Mathf.CeilToInt(2f * half0 / DECK_COLUMN));
                    for (var j = 0; j < columns; j++)
                    {
                        float a0 = Mathf.Lerp(-half0, half0, j / (float)columns), a1 = Mathf.Lerp(-half0, half0, (j + 1) / (float)columns);
                        float b0 = Mathf.Lerp(-half1, half1, j / (float)columns), b1 = Mathf.Lerp(-half1, half1, (j + 1) / (float)columns);
                        AddQuad(Surface(s, a0), Surface(s, a1), Surface(s1, b1), Surface(s1, b0), Vector3.up, new Vector2(a0, s), new Vector2(a1, s), new Vector2(b1, s1), new Vector2(b0, s1), kind, wearUv);
                    }
                    // Underside and, on each side, the parapet and the face of the deck.
                    var bottom0 = section.Level(s) - DECK_THICKNESS;
                    var bottom1 = section.Level(s1) - DECK_THICKNESS;
                    var outer0 = half0 + PARAPET_THICKNESS;
                    var outer1 = half1 + PARAPET_THICKNESS;
                    AddQuad(At(s, -outer0, -DECK_THICKNESS), At(s, outer0, -DECK_THICKNESS), At(s1, outer1, -DECK_THICKNESS), At(s1, -outer1, -DECK_THICKNESS), Vector3.down,
                        new Vector2(-outer0, s), new Vector2(outer0, s), new Vector2(outer1, s1), new Vector2(-outer1, s1), kind, wearUv);
                    foreach (var side in new[] { -1f, 1f })
                    {
                        var inner = side > 0f ? 1f : -1f;
                        var top0 = section.Level(s) + PARAPET_HEIGHT;
                        var top1 = section.Level(s1) + PARAPET_HEIGHT;
                        Vector3 P(float along, float aside, float y) { var place = section.Place(along, aside); return new Vector3(place.x, y, place.y); }
                        var edge0 = section.SurfaceY(s, side * half0);
                        var edge1 = section.SurfaceY(s1, side * half1);
                        // The way a face looks out, across the road: inwards on the parapet's inner face, outwards on its outer face.
                        var across = (section.Place(s, side) - section.Place(s, 0f));
                        var outwardSide = new Vector3(across.x, 0f, across.y);
                        AddQuad(P(s, side * half0, top0), P(s, side * outer0, top0), P(s1, side * outer1, top1), P(s1, side * half1, top1), Vector3.up,
                            new Vector2(0f, s), new Vector2(PARAPET_THICKNESS, s), new Vector2(PARAPET_THICKNESS, s1), new Vector2(0f, s1), kind, wearUv);
                        AddQuad(P(s, side * half0, edge0), P(s1, side * half1, edge1), P(s1, side * half1, top1), P(s, side * half0, top0), -outwardSide,
                            new Vector2(s, 0f), new Vector2(s1, 0f), new Vector2(s1, PARAPET_HEIGHT), new Vector2(s, PARAPET_HEIGHT), kind, wearUv);
                        AddQuad(P(s, side * outer0, bottom0), P(s1, side * outer1, bottom1), P(s1, side * outer1, top1), P(s, side * outer0, top0), outwardSide,
                            new Vector2(s, 0f), new Vector2(s1, 0f), new Vector2(s1, top1 - bottom1), new Vector2(s, top0 - bottom0), kind, wearUv);
                    }
                }

                // The abutments: a wall across each end, down to the ground, facing the span.
                for (var end = 0; end < 2; end++)
                {
                    var s = end == 0 ? bridge.From : bridge.To;
                    var half = section.Half(s) + PARAPET_GAP + PARAPET_THICKNESS;
                    var columns = Mathf.Max(2, Mathf.CeilToInt(2f * half / DECK_COLUMN));
                    var tangent = section.Place(s + 0.1f, 0f) - section.Place(s - 0.1f, 0f);
                    var facing = new Vector3(tangent.x, 0f, tangent.y).normalized * (end == 0 ? 1f : -1f);
                    for (var j = 0; j < columns; j++)
                    {
                        float a0 = Mathf.Lerp(-half, half, j / (float)columns), a1 = Mathf.Lerp(-half, half, (j + 1) / (float)columns);
                        var p0 = section.Place(s, a0);
                        var p1 = section.Place(s, a1);
                        var top = section.Level(s) - DECK_THICKNESS;
                        var low0 = Mathf.Min(top - 0.1f, ground(p0.x, p0.y) - ABUTMENT_DEPTH);
                        var low1 = Mathf.Min(top - 0.1f, ground(p1.x, p1.y) - ABUTMENT_DEPTH);
                        AddQuad(new Vector3(p0.x, low0, p0.y), new Vector3(p1.x, low1, p1.y), new Vector3(p1.x, top, p1.y), new Vector3(p0.x, top, p0.y), facing,
                            new Vector2(a0, 0f), new Vector2(a1, 0f), new Vector2(a1, top - low1), new Vector2(a0, top - low0), kind, wearUv);
                    }
                }
            }


            void AddTriangle(int a, int b, int c)
            {
                var n = Vector3.Cross(vertices[b] - vertices[a], vertices[c] - vertices[a]);
                if (n.magnitude * 0.5f < MIN_AREA) return;
                triangles.Add(a);
                triangles.Add(b);
                triangles.Add(c);
            }

            if (triangles.Count == 0) return null;
            return new Result
            {
                Vertices = vertices.ToArray(), Uvs = uvs.ToArray(), Wear = wear.ToArray(), Kinds = kinds.ToArray(),
                Colors = colors.ToArray(), Normals = normals.ToArray(), Triangles = triangles.ToArray()
            };
        }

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

        private static float Smooth(float t)
        {
            t = Mathf.Clamp01(t);
            return t * t * (3f - 2f * t);
        }

    }
}
