using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// The road mesh for one exported tile: the strip of road laid over the graded ground, with the fine detail the 1 m heightmap
    /// cannot hold: wheel ruts, potholes, washouts, the undulation of paving, and ragged edges. Dirt and gravel are painted on the
    /// ground, not built here (issue 6). The mesh is a ribbon along each road's course, cut into 0.5 m rows (counted from the start
    /// of the road, so neighbouring tiles share every vertex) and 0.25 m columns, and a quad belongs to the tile its centre is in.
    /// Depends only on the roads, the tile and the ground heights, so a re-bake gives the same result.
    /// </summary>
    internal static class TerrainTileRoadMesh
    {
        internal const int VERSION = 3;

        private const float ROW = 0.5f;               // metres along the road between rows
        private const float COLUMN = 0.25f;           // metres across the road between columns
        private const int MAX_COLUMNS = 96;
        private const float MARGIN = 0.4f;            // the mesh reaches this far past the driven surface, over the verge
        private const float LIFT = 0.12f;             // how far the mesh stands above the graded surface mid-road, so ruts and potholes have depth to cut
        private const float LIFT_TAPER = 0.8f;        // metres from the outer edge over which the lift falls to nothing
        private const float SKIRT_BASE = 0.02f;      // metres the mesh's outer edge stands above the ground
        private const float SKIRT_SLOPE = 3f;         // how steeply the mesh may rise from the ground inwards from its edge, metres per metre
        private const float END_FADE = 12f;           // as RoadGrade: metres from either end over which the road runs into the ground
        private const float RUT_WIDTH = 0.18f;        // standard deviation of a wheel track's profile, metres
        private const float RUT_DEPTH = 0.2f;         // metres at Ruts = 1
        private const float POTHOLE_CELL = 3f;        // metres; each cell holds at most one pothole
        private const float POTHOLE_DEPTH = 0.3f;     // metres at Potholes = 1
        private const float WASHOUT_CELL = 14f;       // metres along the road per gully
        private const float WASHOUT_DEPTH = 0.22f;
        private const float UNDULATION = 0.02f;       // metres of height variation between paving stones at Disrepair = 0.5
        private const float MIN_AREA = 1e-6f;         // square metres; smaller quads are dropped
        private const float DECK_THICKNESS = 0.8f;    // a bridge: metres of stone under the surface
        private const float PARAPET_THICKNESS = 0.45f;
        private const float PARAPET_HEIGHT = 0.95f;   // above the deck
        private const float PARAPET_GAP = 0.1f;       // metres from the edge of the surface to the parapet
        private const float DECK_COLUMN = 0.5f;       // metres across a bridge between columns
        private const float ABUTMENT_DEPTH = 0.6f;    // metres the end walls reach below the ground
        private const float WALL_LINE = 0.4f;         // a retaining wall stands this far outside the edge of the surface: where the verge ends
        private const float WALL_PROBE = 3f;          // metres behind the wall where the height of the bank is read
        private const float WALL_MIN = 1.2f;          // no wall where the bank behind it would be lower than this
        private const float WALL_MAX = 3.2f;          // no wall higher than this: a higher cut keeps its sloped bank above the wall
        private const float WALL_SHARE = 0.85f;       // of the bank's height at the probe, so the bank stands above the wall's top
        private const float WALL_COPING = 0.45f;      // metres the flat top of the wall reaches back
        private const float WALL_SUNK = 0.25f;        // metres the wall's foot reaches below the verge
        private const float WALL_FRONT = 0.2f;       // metres the ground in front of a wall may stand above its foot
        private const float WALL_ROW = 0.5f;          // metres along the road between wall rows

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
        /// <paramref name="ground"/> returns the world Y of the (graded) ground at a world X, Z. Returns null when no road touches the tile.
        /// Where <paramref name="bridges"/> (may be null) carry a road over a river the road mesh stops, and a deck with parapets and
        /// abutments is built instead, of the same stone as a flagstone road.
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
                var columns = Mathf.Clamp(Mathf.CeilToInt(2f * (section.MaxHalf + MARGIN) / COLUMN), 2, MAX_COLUMNS);
                var rows = Mathf.CeilToInt(section.Length / ROW);
                var made = new Dictionary<long, int>();

                int Vertex(int k, int j)
                {
                    var key = (long)k * (MAX_COLUMNS + 1) + j;
                    if (made.TryGetValue(key, out var index)) return index;
                    var s = Mathf.Min(k * ROW, section.Length);
                    var half = section.Half(s) + MARGIN;
                    var aside = Mathf.Lerp(-half, half, j / (float)columns);
                    var sample = section.Sample(s, aside, half, ground);
                    var normal = section.Normal(s, aside, half, ground);
                    index = vertices.Count;
                    vertices.Add(new Vector3(sample.Position.x - minX, sample.Y - originY, sample.Position.y - minZ));
                    uvs.Add(new Vector2(aside, s));
                    wear.Add(new Vector2(sample.Loss, sample.Overgrowth));
                    kinds.Add(new Vector2((float)road.Surface, road.ID));
                    colors.Add(new Color(sample.Rut, sample.Pothole, sample.Washout, sample.Edge));
                    normals.Add(normal);
                    made[key] = index;
                    return index;
                }

                for (var k = 0; k < rows; k++)
                {
                    var s0 = k * ROW;
                    var s1 = Mathf.Min((k + 1) * ROW, section.Length);
                    if (s1 - s0 < 1e-4f) continue;
                    if (spans != null && spans.Exists(bridge => s0 >= bridge.From - 1e-3f && s1 <= bridge.To + 1e-3f)) continue;
                    for (var j = 0; j < columns; j++)
                    {
                        var h0 = section.Half(s0) + MARGIN;
                        var h1 = section.Half(s1) + MARGIN;
                        var a0 = Mathf.Lerp(-h0, h0, (j + 0.5f) / columns);
                        var a1 = Mathf.Lerp(-h1, h1, (j + 0.5f) / columns);
                        var c = (section.Place(s0, a0) + section.Place(s1, a1)) * 0.5f;
                        if (c.x < minX || c.x >= maxX || c.y < minZ || c.y >= maxZ) continue;
                        var v00 = Vertex(k, j);
                        var v01 = Vertex(k, j + 1);
                        var v10 = Vertex(k + 1, j);
                        var v11 = Vertex(k + 1, j + 1);
                        AddTriangle(v00, v01, v10);
                        AddTriangle(v01, v11, v10);
                    }
                }
                if (spans != null)
                    foreach (var bridge in spans) AddBridge(section, road, bridge);
                if (road.Kind != RoadKind.DirtPath) AddWalls(section, road, spans);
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

            // A dry-stone retaining wall along the cut side of the road wherever the bank behind the verge is high. It stands at the edge
            // of the verge from its foot to a top that follows the bank, with a flat coping. Worn roads have it slumped in places.
            void AddWalls(Section section, Road road, List<RoadBridge> spans)
            {
                var kind = new Vector2((float)RoadSurface.Flagstone, road.ID);
                var wearUv = new Vector2(road.Wear.SurfaceLoss * 0.5f, road.Wear.Overgrowth * 0.7f);
                var seed = (uint)road.Seed;
                foreach (var side in new[] { -1f, 1f })
                {
                    float Height(float s)
                    {
                        if (spans != null && spans.Exists(bridge => s > bridge.From - 3f && s < bridge.To + 3f)) return 0f;
                        var half = section.Half(s) + WALL_LINE;
                        var edge = ground(section.Place(s, side * half).x, section.Place(s, side * half).y);
                        var behind = section.Place(s, side * (half + WALL_PROBE));
                        var rise = (ground(behind.x, behind.y) - edge) * WALL_SHARE;
                        if (rise < WALL_MIN - 0.4f) return 0f;
                        // Not where the ground in front of the wall stands higher than its foot: another leg of a hairpin, or an unfinished grade.
                        for (var x = 0.5f; x <= 2f; x += 0.5f)
                        {
                            var front = section.Place(s, side * (half - x));
                            if (ground(front.x, front.y) > edge + WALL_FRONT) return 0f;
                        }
                        var h = Mathf.Min(rise, WALL_MAX) * Smooth((rise - (WALL_MIN - 0.4f)) / 0.6f);
                        var slump = road.Wear.Slumping * TerrainTileDetail.Noise(s / 4f, side * 3.1f + 40f, seed + 53u);
                        h *= 1f - 0.7f * slump;
                        return h * Smooth(Mathf.Min(s, section.Length - s) / END_FADE);
                    }
                    for (var s = 0f; s < section.Length - 1e-4f; s += WALL_ROW)
                    {
                        var s1 = Mathf.Min(s + WALL_ROW, section.Length);
                        float h0 = Height(s), h1 = Height(s1);
                        if (h0 < 0.05f && h1 < 0.05f) continue;
                        Vector3 At(float along, float up, float aside)
                        {
                            var place = section.Place(along, side * aside);
                            return new Vector3(place.x, up, place.y);
                        }
                        float w0 = section.Half(s) + WALL_LINE, w1 = section.Half(s1) + WALL_LINE;
                        var p0 = section.Place(s, side * w0);
                        var p1 = section.Place(s1, side * w1);
                        // On the inside of a bend tighter than the wall's distance from the road the offset line folds back: no wall there.
                        var run = section.Place(s1, 0f) - section.Place(s, 0f);
                        if (Vector2.Dot(p1 - p0, run) < 0.35f * run.sqrMagnitude) continue;
                        var foot0 = ground(p0.x, p0.y);
                        var foot1 = ground(p1.x, p1.y);
                        var inward = new Vector3(section.Place(s, 0f).x - p0.x, 0f, section.Place(s, 0f).y - p0.y);
                        // The face, looking at the road; the coping on top, looking up.
                        AddQuad(At(s, foot0 - WALL_SUNK, w0), At(s1, foot1 - WALL_SUNK, w1), At(s1, foot1 + h1, w1), At(s, foot0 + h0, w0), inward,
                            new Vector2(s, 0f), new Vector2(s1, 0f), new Vector2(s1, h1 + WALL_SUNK), new Vector2(s, h0 + WALL_SUNK), kind, wearUv);
                        AddQuad(At(s, foot0 + h0, w0), At(s1, foot1 + h1, w1), At(s1, foot1 + h1, w1 + WALL_COPING), At(s, foot0 + h0, w0 + WALL_COPING), Vector3.up,
                            new Vector2(0f, s), new Vector2(0f, s1), new Vector2(WALL_COPING, s1), new Vector2(WALL_COPING, s), kind, wearUv);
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

        private struct Detail
        {
            internal Vector2 Position;   // world X, Z
            internal float Y;            // world Y
            internal float Rut, Pothole, Washout, Edge, Loss, Overgrowth;
        }

        // One road's course with its distances along, and the height of the mesh at any place along and across it.
        private sealed class Section
        {
            private readonly Road _road;
            private readonly List<RoadPoint> _course;
            private readonly float[] _arc;
            private readonly float[] _hollow;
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
                _hollow = RoadGrade.Hollows(road);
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

            internal Detail Sample(float s, float aside, float width, Func<float, float, float> ground)
            {
                var wear = _road.Wear;
                var i = Find(s);
                var t = Mathf.Clamp01((s - _arc[i]) / Mathf.Max(1e-4f, _arc[i + 1] - _arc[i]));
                RoadPoint p0 = _course[i], p1 = _course[i + 1];
                var point = new RoadPoint
                {
                    Position = Vector2.Lerp(p0.Position, p1.Position, t), Level = Mathf.Lerp(p0.Level, p1.Level, t),
                    HalfWidth = Mathf.Lerp(p0.HalfWidth, p1.HalfWidth, t)
                };
                var hollow = Mathf.Lerp(_hollow[i], _hollow[i + 1], t);
                var place = Place(s, aside);
                var seed = (uint)_road.Seed;
                var half = point.HalfWidth;
                var inside = Mathf.Abs(aside) / width;   // 0 mid-road, 1 at the outer edge
                var share = Smooth(Mathf.Min(s, Length - s) / END_FADE);

                // The graded surface and the lift that gives ruts and potholes depth to cut into.
                var y = RoadGrade.Surface(_road, point, hollow, aside);
                var lift = LIFT * Smooth((width - Mathf.Abs(aside)) / LIFT_TAPER);
                var undulate = _road.Surface == RoadSurface.Flagstone || _road.Surface == RoadSurface.Cobble
                    ? UNDULATION * (0.5f + _road.Disrepair) * (TerrainTileDetail.Noise(s / (_road.Surface == RoadSurface.Flagstone ? 1.2f : 0.35f), aside / (_road.Surface == RoadSurface.Flagstone ? 1.2f : 0.35f), seed) - 0.5f) * 2f
                    : 0f;
                var onRoad = Smooth((half + MARGIN * 0.5f - Mathf.Abs(aside)) / (MARGIN * 0.5f + 0.01f));

                // Wheel ruts: two tracks a gauge apart, deeper and more broken where the road is old.
                var rut = 0f;
                if (_road.Gauge > 0.1f && wear.Ruts > 0.01f)
                {
                    var gap = Mathf.Abs(Mathf.Abs(aside) - _road.Gauge * 0.5f);
                    var along = 0.55f + 0.45f * TerrainTileDetail.Noise(s * 0.08f, (aside > 0f ? 17f : 31f), seed + 7u);
                    rut = Mathf.Exp(-gap * gap / (2f * RUT_WIDTH * RUT_WIDTH)) * wear.Ruts * along * onRoad;
                }

                // Potholes: at most one to a 3 m cell (counted along and across the road), a bowl with a rim of its own noise.
                var pothole = 0f;
                if (wear.Potholes > 0.01f)
                {
                    var cs = Mathf.FloorToInt(s / POTHOLE_CELL);
                    var ca = Mathf.FloorToInt((aside + 8f) / POTHOLE_CELL);
                    var h0 = Hash(cs, ca, seed + 11u);
                    if (h0 < wear.Potholes * 0.45f)
                    {
                        var radius = 0.25f + 0.55f * Hash(cs, ca, seed + 13u);
                        var room = Mathf.Max(0f, POTHOLE_CELL - 2f * radius);
                        var cx = cs * POTHOLE_CELL + radius + room * Hash(cs, ca, seed + 17u);
                        var cz = ca * POTHOLE_CELL - 8f + radius + room * Hash(cs, ca, seed + 19u);
                        var d2 = ((s - cx) * (s - cx) + (aside - cz) * (aside - cz)) / (radius * radius);
                        if (d2 < 1f && Mathf.Abs(cz) < half) pothole = (1f - d2) * (1f - d2) * (0.4f + 0.6f * Hash(cs, ca, seed + 23u)) * (0.5f + 0.5f * wear.Potholes);
                    }
                }

                // Washouts: a gully along the road, one to each 14 m, that fades in and out along its length.
                var washout = 0f;
                if (wear.Washouts > 0.01f)
                {
                    var cell = Mathf.FloorToInt(s / WASHOUT_CELL);
                    if (Hash(cell, 3, seed + 29u) < wear.Washouts)
                    {
                        var u = (s / WASHOUT_CELL - cell);
                        var lane = (Hash(cell, 5, seed + 31u) - 0.5f) * 1.4f * half + 0.3f * Mathf.Sin(s * 0.7f);
                        var gap = aside - lane;
                        washout = Mathf.Exp(-gap * gap / (2f * 0.35f * 0.35f)) * Mathf.Sin(Mathf.PI * u) * wear.Washouts * onRoad;
                    }
                }

                y += lift * share + undulate * share - RUT_DEPTH * rut - POTHOLE_DEPTH * pothole - WASHOUT_DEPTH * washout;
                // Never below the ground, and never hanging far above it near the edge: where the ground drops away steeply beside a
                // fill the edge of the mesh follows it down as a skirt, 3 m of height for each metre in from the edge.
                var floor = ground(place.x, place.y) + 0.01f;
                var ceiling = floor + SKIRT_BASE + SKIRT_SLOPE * Mathf.Max(0f, width - Mathf.Abs(aside));
                y = Mathf.Lerp(floor, Mathf.Clamp(y, floor, ceiling), share);

                // Ragged edge: a is 1 well inside, falling to 0 at the edge, and the more eroded the road the further in it reaches.
                var rag = wear.EdgeErosion * (0.2f + 1.3f * TerrainTileDetail.Noise(s * 0.9f, aside > 0f ? 5.5f : 9.5f, seed + 37u));
                var edge = Mathf.Clamp01((1f - inside) / 0.18f - rag);

                var loss = Mathf.Clamp01(wear.SurfaceLoss * (0.55f + 0.9f * TerrainTileDetail.Noise(s * 0.35f, aside * 0.5f, seed + 41u)) + 0.35f * wear.SurfaceLoss * (1f - inside * 0.5f) * rut);
                var over = Mathf.Clamp01(wear.Overgrowth * (0.3f + 1.1f * (Mathf.Abs(aside) / Mathf.Max(0.1f, half)) * TerrainTileDetail.Noise(s * 0.2f, aside * 0.7f, seed + 43u)));
                return new Detail
                {
                    Position = place, Y = y, Rut = rut, Pothole = pothole, Washout = washout, Edge = edge, Loss = loss, Overgrowth = over
                };
            }

            // The normal at a place, from the heights a hand's width either side of it, so neighbouring tiles agree.
            internal Vector3 Normal(float s, float aside, float width, Func<float, float, float> ground)
            {
                const float H = 0.1f;
                var s0 = Mathf.Max(0f, s - H); var s1 = Mathf.Min(Length, s + H);
                var a = Sample(s0, aside, width, ground); var b = Sample(s1, aside, width, ground);
                var c = Sample(s, aside - H, width, ground); var d = Sample(s, aside + H, width, ground);
                var along = new Vector3(b.Position.x - a.Position.x, b.Y - a.Y, b.Position.y - a.Position.y);
                var across = new Vector3(d.Position.x - c.Position.x, d.Y - c.Y, d.Position.y - c.Position.y);
                var n = Vector3.Cross(across, along);
                if (n.y < 0f) n = -n;
                return n.sqrMagnitude < 1e-12f ? Vector3.up : n.normalized;
            }
        }

        private static float Smooth(float t)
        {
            t = Mathf.Clamp01(t);
            return t * t * (3f - 2f * t);
        }

        // A number 0..1 that is always the same for the same cell and seed.
        private static float Hash(int a, int b, uint seed)
        {
            unchecked
            {
                var h = seed * 2654435761u ^ (uint)a * 374761393u ^ (uint)b * 668265263u;
                h = (h ^ (h >> 13)) * 1274126177u;
                h ^= h >> 16;
                return (h & 0xFFFFFF) / (float)0x1000000;
            }
        }
    }
}
