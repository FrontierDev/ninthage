using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// The boulders in and beside the rivers of one exported tile. They lie thickest where water drops: in the steps of rapids
    /// and cascades, on both sides of a waterfall's lip, and around the pool at its foot. Calm water has a few along its banks. The rock
    /// decides how many there are and how large: strong, cracked rock falls in blocks, shale has hardly any. Placement depends
    /// only on world position, the rivers' stored courses and the tile's final ground, so building again gives the same rocks.
    /// Like talus, they are flat-faced, drawn in SECTION-metre sections with levels of detail, and collide as one mesh. A large
    /// boulder has at most 36 triangles close by, then 20, then 8; a small one has 20, then 8, then none.
    /// </summary>
    internal static class TerrainTileBoulders
    {
        internal const int SECTION = 32;                // metres per draw section side
        internal const int SECTIONS = TerrainChunkExport.CHUNK_METRES / SECTION;
        private const int SIDE = TerrainChunkExport.HEIGHTMAP_RESOLUTION;
        private const int MAX_LARGE = 1200, MAX_SMALL = 2500;    // per tile; past it the rest are dropped
        private const float CELL_LARGE = 2.6f, CELL_SMALL = 1.2f;    // metres between candidates
        private const float LARGE_MIN = 0.9f, LARGE_MAX = 2.6f;      // metres across, in average rock
        private const float SMALL_MIN = 0.35f, SMALL_MAX = 0.9f;
        private const float WIDEST = 0.4f;              // no boulder in the water is wider than this share of the river
        private const float BESIDE = 3.5f;              // metres from the water's edge to the last of them, besides its gravel
        private const float FALL_NEAR = 4f, FALL_FAR = 9f;           // metres along the river from a waterfall that count as beside it
        private const float FALL_LARGER = 1.25f;
        private const float CLUSTER = 5f;               // metres, about, from one cluster of boulders to the next
        private const float BURIED = 0.3f;              // share of its height in the ground
        private const float STEEP_FROM = 42f, STEEP_NONE = 56f;      // degrees: none come to rest on steeper ground
        private const float WET_ABOVE = 0.1f, WET_WHITE = 0.35f;     // metres above the water a boulder is wet, and how much more in white water
        private const float WET_FADE = 0.35f;
        private const float STANDS = 0.12f;             // metres out of the water at which a boulder parts it in full
        private const float LEAST_STANDING = 0.15f;     // half widths below this are too small to part it
        private const float FACE_NEAR = 0.6f, FACE_FAR = 0.92f;      // how far a boulder's flat faces lie from its middle, as a share of its size
        private const float FACE_TILT = 0.4f;           // how unevenly they are turned
        private const float WELD = 0.09f;               // corners closer than this become one
        private const float BULK_20 = 1.04f, BULK_8 = 1.12f;         // the simple shapes are grown to keep the full one's bulk

        // The 12 corners and 20 faces of an icosahedron, and the 6 and 8 of an octahedron, facing outwards.
        private static readonly Vector3[] CORNERS_20 = Icosahedron();
        private static readonly int[] FACES_20 =
        {
            0, 11, 5, 0, 5, 1, 0, 1, 7, 0, 7, 10, 0, 10, 11, 1, 5, 9, 5, 11, 4, 11, 10, 2, 10, 7, 6, 7, 1, 8,
            3, 9, 4, 3, 4, 2, 3, 2, 6, 3, 6, 8, 3, 8, 9, 4, 9, 5, 2, 4, 11, 6, 2, 10, 8, 6, 7, 9, 8, 1
        };
        private static readonly Vector3[] CORNERS_8 = { new(1, 0, 0), new(-1, 0, 0), new(0, 1, 0), new(0, -1, 0), new(0, 0, 1), new(0, 0, -1) };
        private static readonly int[] FACES_8 = { 2, 4, 0, 2, 0, 5, 2, 5, 1, 2, 1, 4, 3, 0, 4, 3, 5, 0, 3, 1, 5, 3, 4, 1 };

        /// <summary>Vertex lists for one mesh, written to a Mesh with WriteTo.</summary>
        internal sealed class MeshData
        {
            internal readonly List<Vector3> Vertices = new(), Normals = new();
            internal readonly List<Vector2> Centres = new();    // of each vertex's boulder, terrain-local X and Z
            internal readonly List<Vector2> States = new();     // height above the ground in metres, and 0 dry .. 1 wet
            internal readonly List<int> Triangles = new();

            internal void WriteTo(Mesh mesh)
            {
                mesh.Clear();
                mesh.indexFormat = Vertices.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16;
                mesh.SetVertices(Vertices);
                mesh.SetNormals(Normals);
                mesh.SetUVs(0, Centres);
                mesh.SetUVs(1, States);
                mesh.SetTriangles(Triangles, 0);
                mesh.RecalculateBounds();
            }
        }

        /// <summary>One draw section: section (X, Z) covers terrain-local [X, X + 1) x [Z, Z + 1) times SECTION metres.</summary>
        internal sealed class Section
        {
            internal int X, Z;
            internal readonly MeshData Lod0 = new(), Lod1 = new(), Lod2 = new();   // Lod2 has the large ones only
        }

        internal sealed class Result
        {
            internal readonly List<Section> Sections = new();
            internal readonly MeshData Collision = new();
            internal readonly List<TerrainTileWaterRocks.Rock> Standing = new();   // those that stand out of the water in a river
            internal int Count;
        }

        /// <summary>
        /// Places the boulders of tile (<paramref name="chunkX"/>, <paramref name="chunkZ"/>). <paramref name="originY"/> is the Terrain
        /// object's world Y; <paramref name="ground"/> returns the world Y of the ground at a world X, Z. Null when there are none.
        /// </summary>
        internal static Result Build(IReadOnlyList<WaterBody> bodies, int chunkX, int chunkZ, float originY, Func<float, float, float> ground)
        {
            int originX = chunkX * (SIDE - 1) - (SIDE - 1) / 2, originZ = chunkZ * (SIDE - 1) - (SIDE - 1) / 2;
            var result = new Result();
            var sections = new Section[SECTIONS * SECTIONS];
            foreach (var body in bodies)
            {
                if (body.Kind != WaterKind.River || body.Boulders <= 0f || body.Course.Count < 2) continue;
                var lanes = RiverBed.Place(body.Course, RiverCourse.MAX_WIDTH + BESIDE, SIDE, originX, originZ);
                if (lanes == null) continue;
                var falls = Falls(body.Course);
                Scatter(CELL_LARGE, true, MAX_LARGE);
                Scatter(CELL_SMALL, false, MAX_SMALL);

                void Scatter(float cell, bool large, int most)
                {
                    int x0 = Mathf.FloorToInt(originX / cell), x1 = Mathf.CeilToInt((originX + SIDE - 1) / cell);
                    int z0 = Mathf.FloorToInt(originZ / cell), z1 = Mathf.CeilToInt((originZ + SIDE - 1) / cell);
                    var placed = 0;
                    for (var cz = z0; cz <= z1 && placed < most; cz++)
                        for (var cx = x0; cx <= x1 && placed < most; cx++)
                        {
                            var seed = Hash((uint)cx * 0x9E3779B1u ^ Hash((uint)cz + (large ? 0x51A3C96Du : 0x2F6E2B1u)) ^ (uint)body.ID * 0x85EBCA6Bu);
                            float x = (cx + Mathf.Lerp(0.15f, 0.85f, Random01(seed, 1))) * cell - originX, z = (cz + Mathf.Lerp(0.15f, 0.85f, Random01(seed, 2))) * cell - originZ;
                            if (x < 0f || z < 0f || x >= SIDE - 1 || z >= SIDE - 1) continue;   // each boulder belongs to one tile
                            var s = Mathf.RoundToInt(z) * SIDE + Mathf.RoundToInt(x);
                            if (lanes.Point[s] < 0) continue;
                            if (Add(body.Course, falls, lanes.Point[s], x, z, seed, large, body.Boulders)) placed++;
                        }
                }
            }
            return result.Count > 0 ? result : null;

            bool Add(List<RiverPoint> course, float[] falls, int near, float x, float z, uint seed, bool large, float amount)
            {
                // The lane was found for the nearest metre: place it exactly.
                var place = new Vector2(originX + x, originZ + z);
                var i = near;
                float t = 0f, distance = float.PositiveInfinity;
                for (var k = Math.Max(near - 1, 0); k <= Math.Min(near + 1, course.Count - 2); k++)
                {
                    var run = course[k + 1].Position - course[k].Position;
                    var share = Mathf.Clamp01(Vector2.Dot(place - course[k].Position, run) / Mathf.Max(run.sqrMagnitude, 1e-6f));
                    var away = Vector2.Distance(course[k].Position + run * share, place);
                    if (away < distance) (i, t, distance) = (k, share, away);
                }
                RiverPoint a = course[i], b = course[i + 1];
                float half = Mathf.Lerp(a.HalfWidth, b.HalfWidth, t), white = Mathf.Lerp(a.White, b.White, t), fall = Mathf.Lerp(falls[i], falls[i + 1], t);
                float bar = Mathf.Lerp(a.Bar, b.Bar, t), hard = Mathf.Lerp(a.Hard, b.Hard, t), beyond = distance - half;
                if (Mathf.Min(a.Fade, b.Fade) < 1f || beyond > BESIDE + bar) return false;

                var wild = RiverCourse.SmoothStep(0.25f, 0.8f, white);
                float inside = 0.02f + 0.4f * wild, beside = 0.1f + 0.6f * wild;
                if (a.Reach == RiverReach.Fall && b.Reach == RiverReach.Fall) inside = 0f;   // the falling water itself is clear
                else inside = Mathf.Lerp(inside, 0.4f, fall);
                beside = Mathf.Lerp(beside, 1f, fall) * (1f - RiverCourse.SmoothStep(0.5f + 0.5f * bar, BESIDE + bar, beyond));
                var chance = Mathf.Lerp(inside, beside, RiverCourse.SmoothStep(-0.8f, 0.2f, beyond))
                    * Mathf.Min(1.5f * Mathf.Lerp(a.Blocks, b.Blocks, t), 1.2f) * amount * (large ? 0.75f : 0.6f);
                // In clusters, with gaps between them; less so beside a waterfall.
                var cluster = 1.9f * RiverCourse.SmoothStep(0.25f, 0.75f, TerrainTileDetail.Noise(place.x / CLUSTER, place.y / CLUSTER, 671u));
                chance *= Mathf.Lerp(cluster, 1.1f, 0.7f * fall);
                if (Random01(seed, 3) >= chance) return false;

                float worldX = place.x, worldZ = place.y, height = ground(worldX, worldZ);
                var normal = new Vector3(ground(worldX - 0.5f, worldZ) - ground(worldX + 0.5f, worldZ), 1f, ground(worldX, worldZ - 0.5f) - ground(worldX, worldZ + 0.5f)).normalized;
                var slope = Mathf.Acos(Mathf.Clamp(normal.y, -1f, 1f)) * Mathf.Rad2Deg;
                if (Random01(seed, 4) < RiverCourse.SmoothStep(STEEP_FROM, STEEP_NONE, slope)) return false;

                var pick = Mathf.Pow(Random01(seed, 5), 1.8f);
                var size = large ? Mathf.Lerp(LARGE_MIN, LARGE_MAX, pick) * Mathf.Lerp(0.75f, 1.2f, 0.5f + 0.5f * hard) * Mathf.Lerp(0.8f, 1f, wild) * Mathf.Lerp(1f, FALL_LARGER, fall)
                    : Mathf.Lerp(SMALL_MIN, SMALL_MAX, pick);
                if (beyond < 0f) size = Mathf.Min(size, WIDEST * 2f * half);
                var scale = 0.5f * size * new Vector3(Mathf.Lerp(0.9f, 1.3f, Random01(seed, 6)), Mathf.Lerp(0.65f, 0.95f, Random01(seed, 7)), Mathf.Lerp(0.8f, 1.05f, Random01(seed, 8)));
                var up = (normal + Vector3.up).normalized;
                var foot = new Vector3(x, height - originY, z);
                var centre = foot + up * (scale.y * (1f - 2f * BURIED));
                var turn = Quaternion.FromToRotation(Vector3.up, up) * Quaternion.Euler(Mathf.Lerp(-14f, 14f, Random01(seed, 9)), 360f * Random01(seed, 10), Mathf.Lerp(-14f, 14f, Random01(seed, 11)));
                var wet = Mathf.Lerp(a.Level, b.Level, t) - originY + WET_ABOVE + WET_WHITE * Mathf.Max(white, fall);

                int sx = Mathf.Min((int)(x / SECTION), SECTIONS - 1), sz = Mathf.Min((int)(z / SECTION), SECTIONS - 1);
                var section = sections[sz * SECTIONS + sx];
                if (section == null) result.Sections.Add(section = sections[sz * SECTIONS + sx] = new Section { X = sx, Z = sz });
                var planes = Planes(seed, hard);
                var simple = Simple(planes, CORNERS_20, FACES_20, BULK_20);
                var simplest = Simple(planes, CORNERS_8, FACES_8, BULK_8);
                var full = large ? Block(planes) : simple;
                Rock(section.Lod0, full, hard, scale, turn, centre, foot, normal, wet);
                Rock(section.Lod1, large ? simple : simplest, hard, scale, turn, centre, foot, normal, wet);
                if (large) Rock(section.Lod2, simplest, hard, scale, turn, centre, foot, normal, wet);
                Rock(result.Collision, full, hard, scale, turn, centre, foot, normal, wet);
                if (fall < 1f && beyond < 0.5f * size && Standing(full, scale, turn, centre, Mathf.Lerp(a.Level, b.Level, t) - originY, (b.Position - a.Position).normalized, out var standing))
                    result.Standing.Add(standing);
                result.Count++;
                return true;
            }
        }

        // 0..1 for every point: how close a waterfall is along the river.
        private static float[] Falls(List<RiverPoint> course)
        {
            var near = new float[course.Count];
            for (var step = 1; step >= -1; step -= 2)
            {
                var metres = float.PositiveInfinity;
                for (var i = step > 0 ? 0 : course.Count - 1; i >= 0 && i < course.Count; i += step)
                {
                    if (i - step >= 0 && i - step < course.Count) metres += Vector2.Distance(course[i].Position, course[i - step].Position);
                    if (course[i].Reach == RiverReach.Fall) metres = 0f;
                    near[i] = Mathf.Max(near[i], 1f - RiverCourse.SmoothStep(FALL_NEAR, FALL_FAR, metres));
                }
            }
            return near;
        }

        // The flat faces a boulder is broken along: the way each one faces (xyz) and how far it lies from the middle (w). Water has
        // rounded weak rock more, so its faces lie at more even distances.
        private static Vector4[] Planes(uint seed, float hard)
        {
            var planes = new Vector4[CORNERS_20.Length];
            for (var i = 0u; i < planes.Length; i++)
            {
                var tilt = new Vector3(Random01(seed, 30u + 4u * i) - 0.5f, Random01(seed, 31u + 4u * i) - 0.5f, Random01(seed, 32u + 4u * i) - 0.5f);
                var face = (CORNERS_20[i] + 2f * FACE_TILT * tilt).normalized;
                planes[i] = new Vector4(face.x, face.y, face.z, Mathf.Lerp(FACE_NEAR + 0.06f * (1f - hard), FACE_FAR, Random01(seed, 33u + 4u * i)));
            }
            return planes;
        }

        // The full boulder: the block between all the planes, one outward-facing polygon for each that shows.
        private static List<List<Vector3>> Block(Vector4[] planes)
        {
            var faces = new List<List<Vector3>>();
            var corners = new List<Vector3>();
            foreach (var plane in planes)
            {
                Vector3 face = plane, side = Vector3.Cross(face, Mathf.Abs(face.y) < 0.9f ? Vector3.up : Vector3.right).normalized, up = Vector3.Cross(side, face);
                var polygon = new List<Vector3>();
                for (var c = 0; c < 4; c++) polygon.Add(plane.w * face + 4f * ((c is 0 or 3 ? -1f : 1f) * side + (c < 2 ? -1f : 1f) * up));
                if (Vector3.Dot(Vector3.Cross(polygon[1] - polygon[0], polygon[2] - polygon[0]), face) < 0f) polygon.Reverse();
                foreach (var other in planes)
                    if (other != plane) polygon = Clip(polygon, other);
                // Corners that nearly meet become one, the same one for every face, so there are no slivers and no gaps.
                var welded = new List<Vector3>();
                foreach (var point in polygon)
                {
                    var at = corners.FindIndex(corner => (corner - point).sqrMagnitude < WELD * WELD);
                    if (at < 0) corners.Add(point);
                    var corner = at < 0 ? point : corners[at];
                    if (!welded.Contains(corner)) welded.Add(corner);
                }
                if (welded.Count >= 3) faces.Add(welded);
            }
            return faces;
        }

        // The part of a polygon behind a plane.
        private static List<Vector3> Clip(List<Vector3> polygon, Vector4 plane)
        {
            var kept = new List<Vector3>();
            for (var i = 0; i < polygon.Count; i++)
            {
                Vector3 a = polygon[i], b = polygon[(i + 1) % polygon.Count];
                float overA = Vector3.Dot(a, plane) - plane.w, overB = Vector3.Dot(b, plane) - plane.w;
                if (overA <= 0f) kept.Add(a);
                if (overA <= 0f != overB <= 0f) kept.Add(Vector3.Lerp(a, b, overA / (overA - overB)));
            }
            return kept;
        }

        // The outline a boulder has at the water's surface, or false when it lies under it or barely reaches it.
        private static bool Standing(List<List<Vector3>> faces, Vector3 scale, Quaternion turn, Vector3 centre, float level, Vector2 along, out TerrainTileWaterRocks.Rock rock)
        {
            rock = default;
            var side = RiverCourse.Left(along);
            float top = float.NegativeInfinity, left = top, front = top, right = float.PositiveInfinity, back = right;
            foreach (var face in faces)
                for (var i = 0; i < face.Count; i++)
                {
                    Vector3 a = turn * Vector3.Scale(face[i], scale) + centre, b = turn * Vector3.Scale(face[(i + 1) % face.Count], scale) + centre;
                    top = Mathf.Max(top, a.y);
                    if (a.y > level == b.y > level) continue;
                    var cut = Vector3.Lerp(a, b, (level - a.y) / (b.y - a.y));
                    var place = new Vector2(cut.x, cut.z);
                    float down = Vector2.Dot(place, along), aside = Vector2.Dot(place, side);
                    (left, right) = (Mathf.Max(left, aside), Mathf.Min(right, aside));
                    (front, back) = (Mathf.Max(front, down), Mathf.Min(back, down));
                }
            float across = 0.5f * (left - right), length = 0.5f * (front - back);
            if (top <= level || !(across > LEAST_STANDING) || !(length > 0f)) return false;
            rock = new TerrainTileWaterRocks.Rock(0.5f * (front + back) * along + 0.5f * (left + right) * side, along, across, Mathf.Max(length, 0.5f * across), RiverCourse.SmoothStep(0f, STANDS, top - level));
            return true;
        }

        // The same boulder with fewer triangles: a simple solid whose corners lie on the block's surface.
        private static List<List<Vector3>> Simple(Vector4[] planes, Vector3[] corners, int[] triangles, float bulk)
        {
            var points = new Vector3[corners.Length];
            for (var i = 0; i < points.Length; i++)
            {
                var reach = 1.3f;
                foreach (var plane in planes)
                {
                    var towards = Vector3.Dot(corners[i], plane);
                    if (towards > 0f) reach = Mathf.Min(reach, plane.w / towards);
                }
                points[i] = corners[i] * (reach * bulk);
            }
            var faces = new List<List<Vector3>>();
            for (var t = 0; t < triangles.Length; t += 3) faces.Add(new List<Vector3> { points[triangles[t]], points[triangles[t + 1]], points[triangles[t + 2]] });
            return faces;
        }

        // Writes one boulder. Every face has its own corners, so its edges are sharp; the light rolls over it a little all the same,
        // more in weak rock.
        private static void Rock(MeshData mesh, List<List<Vector3>> faces, float hard, Vector3 scale, Quaternion turn, Vector3 centre, Vector3 foot, Vector3 ground, float wet)
        {
            var round = 0.3f - 0.15f * hard;
            foreach (var face in faces)
            {
                var first = mesh.Vertices.Count;
                foreach (var point in face) mesh.Vertices.Add(turn * Vector3.Scale(point, scale) + centre);
                var flat = Vector3.zero;
                for (var i = 2; i < face.Count; i++)
                {
                    flat += Vector3.Cross(mesh.Vertices[first + i - 1] - mesh.Vertices[first], mesh.Vertices[first + i] - mesh.Vertices[first]);
                    mesh.Triangles.Add(first);
                    mesh.Triangles.Add(first + i - 1);
                    mesh.Triangles.Add(first + i);
                }
                flat = flat.normalized;
                for (var i = first; i < mesh.Vertices.Count; i++)
                {
                    var point = mesh.Vertices[i];
                    mesh.Normals.Add(Vector3.Lerp(flat, (point - centre).normalized, round).normalized);
                    mesh.Centres.Add(new Vector2(foot.x, foot.z));
                    mesh.States.Add(new Vector2(Vector3.Dot(point - foot, ground), 1f - RiverCourse.SmoothStep(0f, WET_FADE, point.y - wet)));
                }
            }
        }

        private static Vector3[] Icosahedron()
        {
            var g = 0.5f * (1f + Mathf.Sqrt(5f));
            var corners = new Vector3[]
            {
                new(-1, g, 0), new(1, g, 0), new(-1, -g, 0), new(1, -g, 0), new(0, -1, g), new(0, 1, g),
                new(0, -1, -g), new(0, 1, -g), new(g, 0, -1), new(g, 0, 1), new(-g, 0, -1), new(-g, 0, 1)
            };
            for (var i = 0; i < corners.Length; i++) corners[i] = corners[i].normalized;
            return corners;
        }

        private static uint Hash(uint x)
        {
            x ^= x >> 16;
            x *= 0x7FEB352Du;
            x ^= x >> 15;
            x *= 0x846CA68Bu;
            x ^= x >> 16;
            return x;
        }

        private static float Random01(uint seed, uint salt) => (Hash(seed + salt) >> 8) * (1f / 16777216f);
    }
}
