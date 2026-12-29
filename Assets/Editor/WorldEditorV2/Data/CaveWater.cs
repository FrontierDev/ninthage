using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// A cave's stream, as the surface rivers are made: it finds its way down the floor from where it rises to where it ends, its
    /// level only ever falls, and it cuts its own bed into the rock with banks a player can walk up. It ends in a lake. Falls are
    /// where the level drops steeply. The water is a mesh for the Ninth Age/Water shader, like a tile's rivers and lakes.
    /// </summary>
    internal sealed class CaveWater
    {
        internal const float DEPTH = 0.5f;          // metres of water in the bed: a player wades across
        private const float BED_HALF = 0.9f;        // half the width of the bed's flat bottom
        private const float BANK_SLOPE = 0.45f;     // rise over run of the banks, so they can be walked up (24 degrees)
        private const float BANK_REACH = 2.8f;      // metres beyond the bed's bottom that the banks are cut
        private const float OVER = 1f;              // metres above the old floor that the cut reaches, so it opens into the passage
        private const float SPEED = 0.6f;           // metres a second the stream runs
        private const float FALL_DROP = 1.2f;       // a drop of more than this within FALL_RUN metres is a fall
        private const float FALL_RUN = 3f;
        private const float LAKE_DEPTH = 1.6f;      // metres of water in the middle of the lake
        private const float LAKE_MOST = 12f;        // the largest lake's radius
        private const int LAKE_SIDES = 32;
        private const int DEPTH_SIDE = 128;         // texels along each side of the depth map
        private const float STEP = 1f;              // metres between points of the course
        private const float MOST_REACH = 10f;       // the furthest the banks reach from the middle
        private const float MOST_HELD = 1.5f;       // the deepest the bed may be cut below the old floor where the way climbs

        /// <summary>The course, about every metre: where the water's middle is, and its level.</summary>
        internal readonly List<Vector3> Course = new();
        /// <summary>The floor's height under each point of the course before the bed was cut: where the level is held below it, the banks reach further.</summary>
        internal readonly List<float> Ground = new();
        /// <summary>The middle of the lake at the end, and its radius (0 for none). Its level is the course's last.</summary>
        internal Vector3 Lake;
        internal float LakeRadius;

        /// <summary>
        /// Works out the stream of a cave over its floor, or returns null with the reason when the cave has none or no way down was
        /// found. It rises in the chamber the cave names, or the highest one, or at the mouth where a river runs in from outside; it
        /// ends in a lake in the chamber the cave names, or the lowest one roomy enough, or runs out of the mouth.
        /// </summary>
        internal static CaveWater Plan(Cave cave, CaveFloor floor, CaveMouth mouth, out string problem)
        {
            problem = null;
            if (!cave.Stream || cave.Chambers.Count == 0) return null;
            int from = cave.StreamFrom, to = cave.StreamTo;
            var fromMouth = from == CaveDocument.MOUTH && mouth != null;
            var toMouth = to == CaveDocument.MOUTH && mouth != null && !fromMouth;
            if (!fromMouth && (from < 0 || from >= cave.Chambers.Count)) from = Highest(cave);
            // The chamber it was told to end in, or else the roomy ones from the lowest up, until one can be reached.
            var ends = new List<int>();
            if (!toMouth && to >= 0 && to < cave.Chambers.Count && to != from) ends.Add(to);
            else if (!toMouth) ends = Lowest(cave, fromMouth ? -1 : from);
            if (!toMouth && ends.Count == 0)
            {
                problem = "No chamber is roomy enough for the stream's lake (16 m across).";
                return null;
            }
            var source = fromMouth ? mouth.Inside : cave.Chambers[from].Floor;
            var start = floor.Nearest(source, 8f);
            CaveWater water = null;
            problem = "No way down was found for the stream.";
            foreach (var end in toMouth ? new List<int> { -1 } : ends)
            {
                var sink = end < 0 ? mouth.Inside : cave.Chambers[end].Floor;
                if (sink.y > source.y + 0.5f)
                {
                    problem = toMouth ? "The stream can only run out of the mouth from a chamber above the mouth." : "The stream would have to run uphill to where it ends.";
                    continue;
                }
                // Downhill is cheap; every metre of climb costs as much as eight of going on, so it climbs only where it must.
                var route = floor.Route(start, floor.Nearest(sink, 8f), (a, b) => floor.Length(a, b) + 8f * Mathf.Max(0f, floor.Points[b].y - floor.Points[a].y));
                if (route == null || route.Count < 4) continue;
                water = Follow(floor, route);
                if (water != null)
                {
                    to = end;
                    break;
                }
                problem = "The only ways down climb too far: the stream would cut a trench. Choose other chambers for it.";
            }
            if (water == null) return null;
            problem = null;
            Smooth(water.Course);
            water.Lake = water.Course[water.Course.Count - 1];
            if (!toMouth) water.LakeRadius = Mathf.Min(LAKE_MOST, 0.3f * Mathf.Min(cave.Chambers[to].Size.x, cave.Chambers[to].Size.z));
            else
            {
                // On out over the lip, where the river outside takes it up.
                water.Course.Add(new Vector3(mouth.Lip.x, Mathf.Min(water.Course[water.Course.Count - 1].y, mouth.Lip.y), mouth.Lip.z));
                water.Ground.Add(mouth.Lip.y);
            }
            return water;
        }

        // The course along a route, about every metre, its level only ever falling; null where that would cut the bed more than
        // MOST_HELD below the floor, as it must where the way climbs.
        private static CaveWater Follow(CaveFloor floor, List<int> route)
        {
            var water = new CaveWater();
            var last = floor.Points[route[0]];
            water.Course.Add(last);
            water.Ground.Add(last.y);
            var level = last.y;
            for (var i = 1; i < route.Count; i++)
            {
                var point = floor.Points[route[i]];
                level = Mathf.Min(level, point.y);
                if (point.y - level > MOST_HELD) return null;
                if ((point - last).magnitude < STEP && i < route.Count - 1) continue;
                water.Course.Add(new Vector3(point.x, level, point.z));
                water.Ground.Add(point.y);
                last = point;
            }
            return water;
        }

        // Rounds the course's corners from side to side; the level is left as it is (only ever falling).
        private static void Smooth(List<Vector3> course)
        {
            for (var pass = 0; pass < 3; pass++)
                for (var i = 1; i + 1 < course.Count; i++)
                {
                    var middle = (course[i - 1] + course[i + 1]) * 0.5f;
                    course[i] = new Vector3(Mathf.Lerp(course[i].x, middle.x, 0.5f), course[i].y, Mathf.Lerp(course[i].z, middle.z, 0.5f));
                }
        }

        private static int Highest(Cave cave)
        {
            var best = 0;
            for (var i = 1; i < cave.Chambers.Count; i++)
                if (cave.Chambers[i].Floor.y > cave.Chambers[best].Floor.y) best = i;
            return best;
        }

        // The chambers other than the source whose floors are wide enough for a lake, lowest first.
        private static List<int> Lowest(Cave cave, int from)
        {
            var found = new List<int>();
            for (var i = 0; i < cave.Chambers.Count; i++)
                if (i != from && Mathf.Min(cave.Chambers[i].Size.x, cave.Chambers[i].Size.z) >= 16f) found.Add(i);
            found.Sort((a, b) => cave.Chambers[a].Floor.y.CompareTo(cave.Chambers[b].Floor.y));
            return found;
        }

        /// <summary>
        /// The height of the bed's bottom under a place, and the top of the cut there: MaxValue where the stream and lake cut nothing.
        /// Only the course near the place's own height counts, so a stream on one level never cuts down to its course on the level
        /// below.
        /// </summary>
        private float Cut(Vector3 place, out float top)
        {
            var bed = float.MaxValue;
            top = float.MinValue;
            for (var i = 0; i < Course.Count; i++)
            {
                var point = Course[i];
                var high = Mathf.Max(point.y, Ground[i]) + OVER;
                if (place.y < point.y - DEPTH - 3f || place.y > high + 3f) continue;
                var dx = place.x - point.x;
                var dz = place.z - point.z;
                // Where the bed is cut below the old floor, the banks climb at the same slope until they meet it.
                var reach = Mathf.Min(MOST_REACH, BED_HALF + Mathf.Max(BANK_REACH, (Ground[i] - point.y + DEPTH + 0.3f) / BANK_SLOPE));
                if (dx * dx + dz * dz > reach * reach) continue;
                var aside = Mathf.Sqrt(dx * dx + dz * dz);
                var height = point.y - DEPTH + Mathf.Max(0f, aside - BED_HALF) * BANK_SLOPE;
                if (height < bed) bed = height;
                top = Mathf.Max(top, high);
            }
            if (LakeRadius > 0f && place.y >= Lake.y - LAKE_DEPTH - 3f && place.y <= Lake.y + OVER + 3f)
            {
                var aside = new Vector2(place.x - Lake.x, place.z - Lake.z).magnitude;
                if (aside < LakeRadius + BANK_REACH)
                {
                    var t = Mathf.Clamp01(aside / LakeRadius);
                    var height = Lake.y - LAKE_DEPTH * (1f - t * t) + Mathf.Max(0f, aside - LakeRadius) * BANK_SLOPE;
                    if (height < bed) bed = height;
                    top = Mathf.Max(top, Lake.y + OVER);
                }
            }
            return bed;
        }

        /// <summary>Cuts the bed, its banks and the lake's basin into the field: water cuts the rock, roads never do.</summary>
        internal void Carve(CaveField field)
        {
            var low = float.MaxValue;
            var high = float.MinValue;
            for (var i = 0; i < Course.Count; i++)
            {
                low = Mathf.Min(low, Course[i].y - DEPTH - 3f);
                high = Mathf.Max(high, Mathf.Max(Course[i].y, Ground[i]) + OVER + 3f);
            }
            for (var z = 0; z < field.Z; z++)
                for (var x = 0; x < field.X; x++)
                    for (var y = 0; y < field.Y; y++)
                    {
                        var place = field.At(x, y, z);
                        if (place.y < low || place.y > high) continue;
                        var bed = Cut(place, out var top);
                        if (bed == float.MaxValue) continue;
                        var i = field.Index(x, y, z);
                        // Open where the place is above the bed and below the top of the cut.
                        field.Values[i] = Mathf.Min(field.Values[i], Mathf.Max(bed - place.y, place.y - top));
                    }
        }

        /// <summary>How near a place is to the water's edge: below 0 in the water, in metres. Paths keep away from it.</summary>
        internal float Distance(Vector3 place)
        {
            var best = float.MaxValue;
            var edge = BED_HALF + DEPTH / BANK_SLOPE;
            foreach (var point in Course) best = Mathf.Min(best, new Vector2(place.x - point.x, place.z - point.z).magnitude - edge);
            if (LakeRadius > 0f) best = Mathf.Min(best, new Vector2(place.x - Lake.x, place.z - Lake.z).magnitude - LakeRadius);
            return best;
        }

        /// <summary>The water's surface for the Ninth Age/Water shader, with its depth map; null when it has none.</summary>
        internal (Mesh Mesh, Texture2D Depth) Surface(string name)
        {
            if (Course.Count < 2) return (null, null);
            var low = new Vector2(float.MaxValue, float.MaxValue);
            var high = new Vector2(float.MinValue, float.MinValue);
            void Grow(Vector3 p, float reach)
            {
                low = Vector2.Min(low, new Vector2(p.x - reach, p.z - reach));
                high = Vector2.Max(high, new Vector2(p.x + reach, p.z + reach));
            }
            var half = BED_HALF + DEPTH / BANK_SLOPE;
            foreach (var point in Course) Grow(point, half + 1f);
            if (LakeRadius > 0f) Grow(Lake, LakeRadius + 1f);
            var size = high - low;

            var vertices = new List<Vector3>();
            var uvs = new List<Vector2>();
            var winds = new List<Vector2>();
            var flows = new List<Vector4>();
            var currents = new List<Vector4>();
            var normals = new List<Vector3>();
            var triangles = new List<int>();
            void Add(Vector3 place, Vector4 flow, Vector4 current, Vector3 normal)
            {
                vertices.Add(place);
                uvs.Add(new Vector2((place.x - low.x) / size.x, (place.z - low.y) / size.y));
                winds.Add(Vector2.zero);
                flows.Add(flow);
                currents.Add(current);
                normals.Add(normal);
            }

            // The stream: a strip, three vertices across, white where it falls.
            var seconds = 0f;
            for (var i = 0; i < Course.Count; i++)
            {
                var back = Course[Mathf.Max(i - 1, 0)];
                var ahead = Course[Mathf.Min(i + 1, Course.Count - 1)];
                var way = new Vector2(ahead.x - back.x, ahead.z - back.z);
                var run = way.magnitude;
                var direction = run > 1e-4f ? way / run : Vector2.up;
                var side = new Vector3(direction.y, 0f, -direction.x);
                var drop = 0f;
                for (var j = i; j < Course.Count && (Course[j] - Course[i]).magnitude < FALL_RUN; j++) drop = Course[i].y - Course[j].y;
                var white = Mathf.Clamp01(drop / FALL_DROP);
                if (i > 0) seconds += (Course[i] - Course[i - 1]).magnitude / SPEED;
                var fall = run > 1e-4f ? (back.y - ahead.y) / run : 0f;
                var normal = new Vector3(direction.x * fall, 1f, direction.y * fall).normalized;
                for (var k = -1; k <= 1; k++)
                    Add(Course[i] + side * (k * half), new Vector4(seconds, k * half, white, 0f), new Vector4(direction.x * SPEED, direction.y * SPEED, half, 0f), normal);
                if (i == 0) continue;
                var row = vertices.Count - 3;
                var before = row - 3;
                for (var k = 0; k < 2; k++)
                {
                    triangles.Add(before + k); triangles.Add(row + k); triangles.Add(row + k + 1);
                    triangles.Add(before + k); triangles.Add(row + k + 1); triangles.Add(before + k + 1);
                }
            }

            // The lake: a flat fan at the stream's last level, still.
            if (LakeRadius > 0f)
            {
                var middle = vertices.Count;
                Add(Lake, Vector4.zero, Vector4.zero, Vector3.up);
                for (var k = 0; k <= LAKE_SIDES; k++)
                {
                    var angle = k * Mathf.PI * 2f / LAKE_SIDES;
                    Add(Lake + new Vector3(Mathf.Sin(angle), 0f, Mathf.Cos(angle)) * LakeRadius, Vector4.zero, Vector4.zero, Vector3.up);
                    if (k == 0) continue;
                    triangles.Add(middle); triangles.Add(middle + k); triangles.Add(middle + k + 1);
                }
            }

            var mesh = new Mesh { name = name, indexFormat = vertices.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            mesh.SetVertices(vertices);
            mesh.SetUVs(0, uvs);
            mesh.SetUVs(1, winds);
            mesh.SetUVs(2, flows);
            mesh.SetUVs(3, currents);
            mesh.SetNormals(normals);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateBounds();

            // The depth map the shader reads: metres of water over 16, over the strip's square.
            var depths = new byte[DEPTH_SIDE * DEPTH_SIDE];
            for (var j = 0; j < DEPTH_SIDE; j++)
                for (var i = 0; i < DEPTH_SIDE; i++)
                {
                    var place = new Vector3(low.x + (i + 0.5f) / DEPTH_SIDE * size.x, 0f, low.y + (j + 0.5f) / DEPTH_SIDE * size.y);
                    var surface = Level(place);
                    var bed = float.IsNaN(surface) ? float.MaxValue : Cut(new Vector3(place.x, surface, place.z), out _);
                    depths[j * DEPTH_SIDE + i] = bed == float.MaxValue || float.IsNaN(surface) ? (byte)0 : (byte)Mathf.Clamp(Mathf.RoundToInt((surface - bed) / 16f * 255f), 0, 255);
                }
            var depth = new Texture2D(DEPTH_SIDE, DEPTH_SIDE, TextureFormat.R8, false, true) { name = "WaterDepth", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
            depth.SetPixelData(depths, 0);
            depth.Apply(false, false);
            return (mesh, depth);
        }

        // The water's level at a place: the nearest course point's, or the lake's; NaN where there is no water.
        private float Level(Vector3 place)
        {
            if (LakeRadius > 0f && new Vector2(place.x - Lake.x, place.z - Lake.z).magnitude <= LakeRadius) return Lake.y;
            var best = float.MaxValue;
            var level = float.NaN;
            var half = BED_HALF + DEPTH / BANK_SLOPE;
            foreach (var point in Course)
            {
                var distance = new Vector2(place.x - point.x, place.z - point.z).sqrMagnitude;
                if (distance >= best || distance > half * half) continue;
                best = distance;
                level = point.y;
            }
            return level;
        }
    }
}
