using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// A cave's stream, as the surface rivers are made: it finds its way down the floor from where it rises to where it ends, and its
    /// level only ever falls. Like an upland brook it is carved down into the floor: a channel with upright rock edges a little
    /// above the water and a bed that is deepest in the middle, cut finer than the rest of the cave (<see cref="Channel"/>), so a
    /// player wades across and steps out. Where the way climbs, the floor round it is first cut down to the stream's level, with
    /// banks that can be walked up. It ends in a lake. Falls are where the level drops steeply. The water is a mesh for the Ninth
    /// Age/Water shader, like a tile's rivers and lakes.
    /// </summary>
    internal sealed class CaveWater
    {
        internal const float DEPTH = 0.5f;          // metres of water in the middle of the channel: a player wades across
        internal const float CHANNEL_CELL = 0.5f;   // metres between the samples of the channel's finer grid
        internal const float BAND = 3.6f;           // metres from the middle that the finer grid's shell reaches
        internal const float OPEN = 1.6f;           // metres from the middle within which the channel is open, at the most
        private const float SUNK = 0.3f;            // metres the water lies under the floor beside it: the channel's edge
        private const float EDGE_DEPTH = 0.2f;      // metres of water at the channel's sides
        private const float HALF = 1.1f;            // half the channel's width at the water
        private const float LEAN = 0.25f;           // how far its edges lean back, in metres out for each metre up
        private const float MEANDER = 0.25f;        // metres its edges wander in and out
        private const float BANK_SLOPE = 0.45f;     // rise over run of the banks where the floor is cut down, so they can be walked up
        private const float BANK_FROM = 1.7f;       // metres from the middle where those banks begin
        private const float OVER = 1f;              // metres above the floor that a cut reaches, so it opens into the passage
        private const float SPEED = 0.6f;           // metres a second the stream runs
        private const float FALL_DROP = 1.2f;       // a drop of more than this within FALL_RUN metres is a fall
        private const float FALL_RUN = 3f;
        private const float LAKE_DEPTH = 1.3f;      // metres of water in the middle of the lake
        private const float LAKE_MOST = 12f;        // the largest lake's radius
        private const int LAKE_SIDES = 32;
        private const int DEPTH_SIDE = 128;         // texels along each side of the depth map
        private const float STEP = 1f;              // metres between points of the course
        private const float MOST_REACH = 10f;       // the furthest the banks reach from the middle
        private const float MOST_HELD = 1.5f;       // the deepest the floor may be cut down where the way climbs
        private const float BELOW = 3f;             // metres under and over a point's level in which it shapes the rock,
        private const float ABOVE = 2.5f;           // so a stream on one level never cuts through to its course on another

        /// <summary>The course, about every metre: where the channel's middle is, and the level of the floor beside it (the water lies SUNK under it).</summary>
        internal readonly List<Vector3> Course = new();
        /// <summary>The floor's height under each point of the course before the bed was cut: where the level is held below it, the banks reach further.</summary>
        internal readonly List<float> Ground = new();
        /// <summary>The middle of the lake at the end, and its radius (0 for none). Its floor level is the course's last.</summary>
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

        // The point of the course a place is nearest, seen from above, among those within BELOW and ABOVE of it: how far it is
        // from the middle, and the floor level there. False where no point is.
        private bool Nearest(Vector3 place, float reach, out float aside, out float level, out float along)
        {
            aside = float.MaxValue;
            level = 0f;
            along = 0f;
            var run = 0f;
            for (var i = 0; i + 1 < Course.Count; i++)
            {
                Vector3 a = Course[i], b = Course[i + 1];
                var length = new Vector2(b.x - a.x, b.z - a.z).magnitude;
                run += length;
                if (place.y < Mathf.Min(a.y, b.y) - BELOW || place.y > Mathf.Max(a.y, b.y) + ABOVE) continue;
                var ab = new Vector2(b.x - a.x, b.z - a.z);
                var ap = new Vector2(place.x - a.x, place.z - a.z);
                var t = ab.sqrMagnitude > 1e-6f ? Mathf.Clamp01(Vector2.Dot(ap, ab) / ab.sqrMagnitude) : 0f;
                var distance = (ap - ab * t).magnitude;
                if (distance >= aside || distance > reach) continue;
                aside = distance;
                level = Mathf.Lerp(a.y, b.y, t);
                along = run - length * (1f - t);
            }
            return aside < float.MaxValue;
        }

        /// <summary>
        /// How far a place is from the channel's middle, seen from above, and the floor level beside the channel there, among the
        /// course near the place's height. False when it is further than <see cref="BAND"/> and a little.
        /// </summary>
        internal bool Near(Vector3 place, out float aside, out float level) => Nearest(place, BAND + 2f, out aside, out level, out _);

        /// <summary>
        /// Cuts the coarse shell for the water: the lake's basin, and where the way climbs and the stream's level is held under the
        /// floor, the floor down to it with banks that can be walked up. The channel itself is cut into the finer grid
        /// (<see cref="Channel"/>). Water cuts the rock; paths never do.
        /// </summary>
        internal void Carve(CaveField field)
        {
            var low = float.MaxValue;
            var high = float.MinValue;
            for (var i = 0; i < Course.Count; i++)
            {
                low = Mathf.Min(low, Course[i].y - LAKE_DEPTH - BELOW);
                high = Mathf.Max(high, Mathf.Max(Course[i].y, Ground[i]) + OVER + ABOVE);
            }
            for (var z = 0; z < field.Z; z++)
                for (var x = 0; x < field.X; x++)
                    for (var y = 0; y < field.Y; y++)
                    {
                        var place = field.At(x, y, z);
                        if (place.y < low || place.y > high) continue;
                        var i = field.Index(x, y, z);
                        field.Values[i] = Mathf.Min(field.Values[i], Mathf.Min(Held(place), Basin(place)));
                    }
        }

        // The cut where the level is held under the floor: open above the stream's floor level beside it, out to banks that rise at
        // BANK_SLOPE until they meet the old floor.
        private float Held(Vector3 place)
        {
            var best = float.MaxValue;
            for (var i = 0; i < Course.Count; i++)
            {
                var held = Ground[i] - Course[i].y;
                if (held < 0.1f) continue;
                var point = Course[i];
                if (place.y < point.y - BELOW || place.y > Ground[i] + OVER + ABOVE) continue;
                var reach = Mathf.Min(MOST_REACH, BANK_FROM + (held + 0.3f) / BANK_SLOPE);
                var dx = place.x - point.x;
                var dz = place.z - point.z;
                if (dx * dx + dz * dz > reach * reach) continue;
                var aside = Mathf.Sqrt(dx * dx + dz * dz);
                var floor = point.y + Mathf.Max(0f, aside - BANK_FROM) * BANK_SLOPE;
                best = Mathf.Min(best, Mathf.Max(floor - place.y, place.y - (Ground[i] + OVER)));
            }
            return best;
        }

        // The lake's basin: open above a bowl LAKE_DEPTH deep under the water, with banks that rise out of it at BANK_SLOPE.
        private float Basin(Vector3 place)
        {
            if (LakeRadius <= 0f || place.y < Lake.y - SUNK - LAKE_DEPTH - BELOW || place.y > Lake.y + OVER + ABOVE) return float.MaxValue;
            var aside = new Vector2(place.x - Lake.x, place.z - Lake.z).magnitude;
            if (aside > LakeRadius + BANK_FROM + 2f) return float.MaxValue;
            return Mathf.Max(LakeBed(aside) - place.y, place.y - (Lake.y + OVER));
        }

        private float LakeBed(float aside)
        {
            var water = Lake.y - SUNK;
            var t = Mathf.Clamp01(aside / LakeRadius);
            return water - LAKE_DEPTH * (1f - t * t) + Mathf.Max(0f, aside - LakeRadius) * BANK_SLOPE;
        }

        // The channel's bed under a place this far from the middle, below a floor at this level: deepest in the middle.
        private static float ChannelBed(float aside, float level)
        {
            var t = Mathf.Clamp01(aside / HALF);
            return level - SUNK - DEPTH + (DEPTH - EDGE_DEPTH) * t * t;
        }

        /// <summary>
        /// The channel, sampled every <see cref="CHANNEL_CELL"/> metres within <see cref="BAND"/> of the course (and a little more):
        /// the coarse field there, with the channel cut into it. Its edges are upright rock that lean back a little and wander, the
        /// water lies SUNK under the floor beside it, and the bed is deepest in the middle. Elsewhere the grid is rock.
        /// </summary>
        internal CaveField Channel(CaveField coarse, uint seed)
        {
            var low = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            var high = new Vector3(float.MinValue, float.MinValue, float.MinValue);
            var reach = BAND + 2f * CHANNEL_CELL;
            foreach (var point in Course)
            {
                low = Vector3.Min(low, point - new Vector3(reach, BELOW, reach));
                high = Vector3.Max(high, point + new Vector3(reach, ABOVE, reach));
            }
            var fine = CaveField.Empty(low, high, CHANNEL_CELL);
            var done = new bool[fine.Values.Length];
            for (var i = 0; i < Course.Count; i++)
            {
                var from = fine.CellOf(Course[i] - new Vector3(reach + 1f, BELOW, reach + 1f));
                var to = fine.CellOf(Course[i] + new Vector3(reach + 1f, ABOVE, reach + 1f));
                for (var z = from.z; z <= to.z; z++)
                    for (var y = from.y; y <= to.y; y++)
                        for (var x = from.x; x <= to.x; x++)
                        {
                            var index = fine.Index(x, y, z);
                            if (done[index]) continue;
                            done[index] = true;
                            var place = fine.At(x, y, z);
                            if (!Nearest(place, reach, out var aside, out var level, out var along)) continue;
                            var value = coarse.Sample(place);
                            // The edge: upright from the water's side, leaning back a little as it rises, and wandering.
                            var wander = MEANDER * CaveField.Noise(new Vector3(along / 6f, 0.5f, 0.5f), seed);
                            var side = HALF + wander + LEAN * Mathf.Max(0f, place.y - (level - SUNK - EDGE_DEPTH));
                            var channel = Mathf.Max(ChannelBed(aside, level) - place.y, Mathf.Max(aside - side, place.y - (level + OVER)));
                            fine.Values[index] = Mathf.Min(value, channel);
                        }
            }
            return fine;
        }

        /// <summary>How near a place is to the water's edge: below 0 in the water, in metres. Paths keep away from it.</summary>
        internal float Distance(Vector3 place)
        {
            var best = float.MaxValue;
            foreach (var point in Course) best = Mathf.Min(best, new Vector2(place.x - point.x, place.z - point.z).magnitude - HALF);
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
            var half = HALF + 0.1f;   // a little into the channel's edges, so the water's own edge never shows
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
                    Add(Course[i] + side * (k * half) + Vector3.down * SUNK, new Vector4(seconds, k * half, white, 0f), new Vector4(direction.x * SPEED, direction.y * SPEED, half, 0f), normal);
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
                var surface = Lake + Vector3.down * SUNK;
                Add(surface, Vector4.zero, Vector4.zero, Vector3.up);
                for (var k = 0; k <= LAKE_SIDES; k++)
                {
                    var angle = k * Mathf.PI * 2f / LAKE_SIDES;
                    Add(surface + new Vector3(Mathf.Sin(angle), 0f, Mathf.Cos(angle)) * (LakeRadius + 0.3f), Vector4.zero, Vector4.zero, Vector3.up);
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
                    var surface = Level(place, out var bed);
                    depths[j * DEPTH_SIDE + i] = float.IsNaN(surface) ? (byte)0 : (byte)Mathf.Clamp(Mathf.RoundToInt((surface - bed) / 16f * 255f), 0, 255);
                }
            var depth = new Texture2D(DEPTH_SIDE, DEPTH_SIDE, TextureFormat.R8, false, true) { name = "WaterDepth", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
            depth.SetPixelData(depths, 0);
            depth.Apply(false, false);
            return (mesh, depth);
        }

        // The water's level at a place, and the bed under it: the lake's, or the nearest course point's; NaN where there is no water.
        private float Level(Vector3 place, out float bed)
        {
            bed = 0f;
            var aside = LakeRadius > 0f ? new Vector2(place.x - Lake.x, place.z - Lake.z).magnitude : float.MaxValue;
            if (aside <= LakeRadius)
            {
                bed = LakeBed(aside);
                return Lake.y - SUNK;
            }
            var best = float.MaxValue;
            var level = float.NaN;
            foreach (var point in Course)
            {
                var distance = new Vector2(place.x - point.x, place.z - point.z).sqrMagnitude;
                if (distance >= best || distance > HALF * HALF) continue;
                best = distance;
                level = point.y;
            }
            if (float.IsNaN(level)) return level;
            bed = ChannelBed(Mathf.Sqrt(best), level);
            return level - SUNK;
        }
    }
}
