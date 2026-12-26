using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// Water for one exported tile: the lakes, marsh pools and rivers cut to the tile square as one mesh in the Terrain object's local space, and a depth
    /// map (R8, DEPTH_SIDE square over the tile) of how far each lake's surface is above the ground. Rivers are drawn after the lakes, and a
    /// river after the one it runs into, so each fades out over the water it joins.
    /// Depends only on the bodies, the tile and the ground heights, so a re-bake gives the same result.
    /// </summary>
    internal static class TerrainTileWater
    {
        internal const int VERSION = 7;
        internal const int DEPTH_SIDE = 128;       // depth map texels per tile side
        internal const float MAX_DEPTH = 16f;      // metres stored as 255; the water shader uses the same number
        private const float LIP_TRIM = 0.3f;       // metres a fall's water ends nearer the middle than a river's: no bank covers its edge
        private const float CLEARING_WIDTHS = 2f;   // river widths below a drop over which its foam thins out
        private const float ONSET = 5f;            // metres over which white water sets in before a drop that is not a fall
        private const float BREAK_UP = 2.4f;       // metres water falls before it has all broken up into white strands
        private const float MIX_WIDTHS = 3f;       // river widths before a lake's shore over which a river takes on the lake's colour
        private const float MIN_AREA = 1e-3f;      // square metres; smaller clipped pieces are dropped

        internal sealed class Result
        {
            internal Vector3[] Vertices;   // terrain-local metres
            internal Vector2[] Uvs;        // tile-local 0..1
            internal Vector3[] Normals;
            internal Vector4[] Flows;      // rivers: seconds the water has travelled, metres left of the middle, white water 0..1, 1 - Fade; lakes: 0; marsh pools: 0, 0, 1, 0
            internal Vector4[] Currents;   // rivers: the way it flows in world X and Z times its metres per second, half the width, how much it looks like the lake it is near 0..1; lakes and marsh pools: 0
            internal Vector2[] Winds;      // the wind of the lake each vertex belongs to; one value per lake, so its waves meet at tile edges
            internal int[] Triangles;      // clockwise seen from above (front faces up)
            internal byte[] Depth;         // DEPTH_SIDE * DEPTH_SIDE, row = Z, column = X
        }

        /// <summary>
        /// Bakes tile (<paramref name="chunkX"/>, <paramref name="chunkZ"/>). <paramref name="originY"/> is the Terrain object's world Y;
        /// <paramref name="ground"/> returns the world Y of the ground at a world X, Z. Returns null when no water touches the tile.
        /// Bodies whose outline is not simple are skipped; the caller reports them. <paramref name="pools"/> is TerrainTileShore.Pools.
        /// </summary>
        internal static Result Build(IReadOnlyList<WaterBody> bodies, int chunkX, int chunkZ, float originY, Func<float, float, float> ground, float[] pools = null)
        {
            const float SIZE = TerrainChunkExport.CHUNK_METRES;
            float minX = (chunkX - 0.5f) * SIZE, minZ = (chunkZ - 0.5f) * SIZE, maxX = minX + SIZE, maxZ = minZ + SIZE;

            var vertices = new List<Vector3>();
            var uvs = new List<Vector2>();
            var winds = new List<Vector2>();
            var normals = new List<Vector3>();
            var flows = new List<Vector4>();
            var currents = new List<Vector4>();
            var triangles = new List<int>();
            var used = new List<WaterBody>();

            foreach (var body in bodies)
            {
                if (body.Kind != WaterKind.Lake) continue;
                var bounds = body.Bounds();
                if (bounds.xMax <= minX || bounds.xMin >= maxX || bounds.yMax <= minZ || bounds.yMin >= maxZ) continue;
                var fan = WaterGeometry.Triangulate(body.Outline);
                if (fan == null) continue;
                var before = triangles.Count;
                for (var t = 0; t < fan.Count; t += 3)
                {
                    var piece = new List<Vector2> { body.Outline[fan[t]], body.Outline[fan[t + 1]], body.Outline[fan[t + 2]] };
                    var clipped = WaterGeometry.ClipToRect(piece, minX, minZ, maxX, maxZ);
                    if (clipped.Count < 3 || WaterGeometry.SignedArea(clipped) < MIN_AREA) continue;
                    var first = vertices.Count;
                    foreach (var point in clipped)
                    {
                        vertices.Add(new Vector3(point.x - minX, body.Level - originY, point.y - minZ));
                        uvs.Add(new Vector2((point.x - minX) / SIZE, (point.y - minZ) / SIZE));
                        winds.Add(body.Wind);
                        normals.Add(Vector3.up);
                        flows.Add(Vector4.zero);
                        currents.Add(Vector4.zero);
                    }
                    // Counter-clockwise fan in X/Z, written clockwise (second and third swapped) so the surface faces up.
                    for (var k = 1; k < clipped.Count - 1; k++)
                    {
                        triangles.Add(first);
                        triangles.Add(first + k + 1);
                        triangles.Add(first + k);
                    }
                }
                if (triangles.Count > before) used.Add(body);
            }
            if (pools != null)
            {
                var wind = Vector2.zero;
                foreach (var body in bodies)
                    if (body.Kind == WaterKind.Marsh && body.Bounds().Overlaps(Rect.MinMaxRect(minX, minZ, maxX, maxZ))) wind = body.Wind;
                foreach (var (area, level) in Sheets(pools))
                {
                    var first = vertices.Count;
                    for (var corner = 0; corner < 4; corner++)
                    {
                        var point = new Vector2(corner is 1 or 2 ? area.xMax : area.xMin, corner >= 2 ? area.yMax : area.yMin);
                        vertices.Add(new Vector3(point.x, level - originY, point.y));
                        uvs.Add(point / SIZE);
                        winds.Add(wind);
                        normals.Add(Vector3.up);
                        flows.Add(new Vector4(0f, 0f, 1f, 0f));
                        currents.Add(Vector4.zero);
                    }
                    foreach (var corner in new[] { 0, 2, 1, 0, 3, 2 }) triangles.Add(first + corner);
                }
            }
            foreach (var river in InDrawOrder(bodies))
                foreach (var (a, b, c) in Ribbon(river, RiverBed.Joined(river, bodies), minX, minZ, maxX, maxZ))
                {
                    var corners = new List<Vector2> { a.Place, b.Place, c.Place };
                    var twice = 2f * WaterGeometry.SignedArea(corners);
                    var clipped = WaterGeometry.ClipToRect(corners, minX, minZ, maxX, maxZ);
                    if (clipped.Count < 3 || WaterGeometry.SignedArea(clipped) < MIN_AREA) continue;
                    var first = vertices.Count;
                    foreach (var point in clipped)
                    {
                        // Shares of the three corners, so a cut edge lies exactly on the surface on both of its sides.
                        var shareA = Mathf.Clamp01(Twice(b.Place, c.Place, point) / twice);
                        var shareB = Mathf.Clamp01(Twice(c.Place, a.Place, point) / twice);
                        var shareC = 1f - shareA - shareB;
                        vertices.Add(new Vector3(point.x - minX, a.Level * shareA + b.Level * shareB + c.Level * shareC - originY, point.y - minZ));
                        uvs.Add(new Vector2((point.x - minX) / SIZE, (point.y - minZ) / SIZE));
                        winds.Add(river.Wind);
                        normals.Add((a.Normal * shareA + b.Normal * shareB + c.Normal * shareC).normalized);
                        flows.Add(a.Flow * shareA + b.Flow * shareB + c.Flow * shareC);
                        currents.Add(a.Current * shareA + b.Current * shareB + c.Current * shareC);
                    }
                    for (var k = 1; k < clipped.Count - 1; k++)
                    {
                        triangles.Add(first);
                        triangles.Add(first + k + 1);
                        triangles.Add(first + k);
                    }
                }
            if (triangles.Count == 0) return null;

            var depth = new byte[DEPTH_SIDE * DEPTH_SIDE];
            for (var j = 0; j < DEPTH_SIDE; j++)
            {
                var z = minZ + (j + 0.5f) / DEPTH_SIDE * SIZE;
                for (var i = 0; i < DEPTH_SIDE; i++)
                {
                    var x = minX + (i + 0.5f) / DEPTH_SIDE * SIZE;
                    var point = new Vector2(x, z);
                    if (pools != null)
                    {
                        // The pools are kept at the same 1 m samples as the ground.
                        var level = pools[Mathf.RoundToInt(z - minZ) * ((int)SIZE + 1) + Mathf.RoundToInt(x - minX)];
                        if (level > MarshBed.NO_POOL) depth[j * DEPTH_SIDE + i] = (byte)Mathf.RoundToInt(Mathf.Clamp(level - ground(x, z), 0f, MAX_DEPTH) / MAX_DEPTH * 255f);
                    }
                    foreach (var body in used)
                    {
                        if (!WaterGeometry.Contains(body.Outline, point)) continue;
                        var metres = Mathf.Clamp(body.Level - ground(x, z), 0f, MAX_DEPTH);
                        depth[j * DEPTH_SIDE + i] = (byte)Mathf.RoundToInt(metres / MAX_DEPTH * 255f);
                        break;
                    }
                }
            }
            return new Result
            {
                Vertices = vertices.ToArray(), Uvs = uvs.ToArray(), Winds = winds.ToArray(), Normals = normals.ToArray(), Flows = flows.ToArray(),
                Currents = currents.ToArray(), Triangles = triangles.ToArray(), Depth = depth
            };
        }

        // The pools of a tile as level rectangles in tile metres: every 1 m square of ground with a wet corner, joined up along X and
        // then along Z. The ground around a pool hides what runs past its waterline.
        private static IEnumerable<(Rect Area, float Level)> Sheets(float[] pools)
        {
            const int CELLS = TerrainChunkExport.CHUNK_METRES, SIDE = CELLS + 1;
            var open = new Dictionary<(int From, int To, float Level), int>();   // strips of the row before, and the row each began in
            for (var z = 0; z <= CELLS; z++)
            {
                var row = new Dictionary<(int, int, float), int>();
                for (var x = 0; x < CELLS && z < CELLS;)
                {
                    var level = Cell(x, z);
                    var from = x++;
                    if (level <= MarshBed.NO_POOL) continue;
                    while (x < CELLS && Cell(x, z) == level) x++;
                    var strip = (from, x, level);
                    row[strip] = open.Remove(strip, out var began) ? began : z;
                }
                foreach (var ((from, to, level), began) in open) yield return (Rect.MinMaxRect(from, began, to, z), level);
                open = row;
            }
            float Cell(int x, int z)
            {
                var i = z * SIDE + x;
                return Mathf.Max(Mathf.Max(pools[i], pools[i + 1]), Mathf.Max(pools[i + SIDE], pools[i + SIDE + 1]));
            }
        }

        private struct Corner
        {
            internal Vector2 Place;      // world X and Z
            internal float Level;
            internal Vector3 Normal;
            internal Vector4 Flow, Current;
        }

        // The river's surface near a rectangle: a strip of ACROSS quads between each point and the next, as counter-clockwise
        // triangles seen in X/Z. It runs RiverBed.EDGE past the waterline; the banks hide that part, and the shader fades it out
        // where they do not. Where it runs into another river it
        // takes that river's surface and fades out from its waterline to its middle.
        private static IEnumerable<(Corner, Corner, Corner)> Ribbon(WaterBody river, WaterBody into, float minX, float minZ, float maxX, float maxZ)
        {
            const int ACROSS = 8;
            var course = river.Course;
            var seconds = 0f;
            var from = into != null ? Side(into.Course, course[0].Position) : 0f;
            var calm = Calm(river, into != null);
            var rush = Rush(course);
            Corner[] before = null;
            for (var i = 0; i < course.Count; i++)
            {
                var point = course[i];
                var back = course[Math.Max(i - 1, 0)];
                var ahead = course[Math.Min(i + 1, course.Count - 1)];
                var metres = Vector2.Distance(back.Position, point.Position);
                seconds += 2f * metres / Mathf.Max(back.Speed + point.Speed, 0.1f);
                var half = point.HalfWidth + RiverBed.EDGE;
                if (point.Position.x + half + 16f < minX || point.Position.x - half - 16f > maxX || point.Position.y + half + 16f < minZ || point.Position.y - half - 16f > maxZ)
                {
                    before = null;
                    continue;
                }
                var direction = (ahead.Position - back.Position).normalized;
                var side = RiverCourse.Left(direction);
                var run = Vector2.Distance(ahead.Position, back.Position);
                var fall = run > 0f ? (back.Level - ahead.Level) / run : 0f;
                var normal = new Vector3(direction.x * fall, 1f, direction.y * fall).normalized;
                // The inside of a bend must not reach past the point it turns about.
                var held = Mathf.Min(half, 0.9f * point.HalfWidth / Mathf.Max(Mathf.Abs(point.Bend), 0.01f));
                var near = into != null ? RiverCourse.Nearest(into.Course, point.Position) : -1;
                if (near >= 0 && Vector2.Distance(into.Course[near].Position, point.Position) > half + into.Course[near].HalfWidth + RiverBed.JOIN + 4f) near = -1;
                var row = new Corner[ACROSS + 1];
                for (var k = 0; k <= ACROSS; k++)
                {
                    var share = 2f * k / ACROSS - 1f;
                    var aside = share * (share * point.Bend > 0f ? held : half);
                    var place = point.Position + side * aside;
                    float level = point.Level, fade = point.Fade;
                    if (near >= 0)
                    {
                        var other = Across(into.Course, near, place, out var surface, out var width);
                        other *= from;   // above 0 on the side this river comes from
                        level = Mathf.Lerp(level, surface, RiverCourse.SmoothStep(width + RiverBed.JOIN, width, Mathf.Abs(other)));
                        fade = RiverCourse.SmoothStep(0.1f * width, 0.95f * width, other) * RiverCourse.SmoothStep(0f, 0.4f, fade);
                    }
                    // In open water its sides melt away before its middle does.
                    else fade *= 1f - RiverCourse.SmoothStep(1f, 0.94f, fade) * RiverCourse.SmoothStep(0.25f, 1f, Mathf.Abs(share));
                    row[k] = new Corner
                    {
                        Place = place, Level = level, Normal = normal,
                        Flow = new Vector4(seconds, aside, rush[i], 1f - fade),
                        Current = new Vector4(direction.x * point.Speed, direction.y * point.Speed, point.HalfWidth - (point.Reach == RiverReach.Fall ? LIP_TRIM : 0f), calm[i])
                    };
                }
                if (before != null)
                    for (var k = 0; k < ACROSS; k++)
                    {
                        yield return (before[k], row[k], row[k + 1]);
                        yield return (before[k], row[k + 1], before[k + 1]);
                    }
                before = row;
            }
        }

        // For every point of a river's course, how white its water is, 0..1: whitest where it drops, then clearing towards the next drop.
        private static float[] Rush(List<RiverPoint> course)
        {
            var rush = new float[course.Count];
            float foam = 0f, lip = 0f;
            for (var i = 0; i < course.Count; i++)
            {
                RiverPoint point = course[i], back = course[Math.Max(i - 1, 0)], ahead = course[Math.Min(i + 1, course.Count - 1)];
                foam *= Mathf.Exp(-Vector2.Distance(back.Position, point.Position) / Mathf.Max(CLEARING_WIDTHS * 2f * point.HalfWidth, 0.1f));
                var run = Vector2.Distance(ahead.Position, back.Position);
                // Water leaves a lip as clear as it came, and breaks up as it falls.
                if (ahead.Level < point.Level && (back.Reach != RiverReach.Fall || back.Level <= point.Level)) lip = point.Level;
                var drop = point.Reach == RiverReach.Fall ? ahead.Level < point.Level ? RiverCourse.SmoothStep(0f, BREAK_UP, lip - point.Level) : 1f : RiverCourse.SmoothStep(0.03f, 0.25f, run > 0f ? (back.Level - ahead.Level) / run : 0f);
                foam = Mathf.Max(foam, drop);
                rush[i] = point.White * Mathf.Lerp(0.5f, 1f, foam);
            }
            for (var i = course.Count - 2; i >= 0; i--)
                if (course[i + 1].Reach != RiverReach.Fall)
                    rush[i] = Mathf.Max(rush[i], rush[i + 1] - Vector2.Distance(course[i].Position, course[i + 1].Position) / ONSET);
            return rush;
        }

        // For every point of a river's course, how far its water has turned into that of a lake it leaves or runs into: 0 well away
        // from the shore, 1 at the shore and past it.
        private static float[] Calm(WaterBody river, bool joins)
        {
            var course = river.Course;
            var calm = new float[course.Count];
            void Mix(int from, int step)
            {
                // The course fades only inside the lake, so the shore is the first point that has not begun to.
                var i = from;
                for (; i >= 0 && i < course.Count && course[i].Fade < 1f; i += step) calm[i] = 1f;
                if (i < 0 || i >= course.Count) return;
                var length = MIX_WIDTHS * 2f * course[i].HalfWidth;
                for (var back = 0f; i >= 0 && i < course.Count && back < length; i += step)
                {
                    calm[i] = Mathf.Max(calm[i], RiverCourse.SmoothStep(length, 0f, back));
                    if (i + step >= 0 && i + step < course.Count) back += Vector2.Distance(course[i].Position, course[i + step].Position);
                }
            }
            if (river.FromID != 0) Mix(0, 1);
            if (river.IntoID != 0 && !joins) Mix(course.Count - 1, -1);
            return calm;
        }

        // 1 when a place is to the left of a course, else -1.
        private static float Side(List<RiverPoint> course, Vector2 place)
        {
            var at = RiverCourse.Nearest(course, place);
            Vector2 a = course[Math.Max(at - 1, 0)].Position, b = course[Math.Min(at + 1, course.Count - 1)].Position;
            return Twice(a, b, place) >= 0f ? 1f : -1f;
        }

        // Metres a place lies to the left of a course (below 0 to the right), and the course's surface and half width there.
        // Only looks at the points around near.
        private static float Across(List<RiverPoint> course, int near, Vector2 place, out float surface, out float half)
        {
            const int AROUND = 24;
            var nearest = float.PositiveInfinity;
            var aside = 0f;
            surface = half = 0f;
            for (var i = Math.Max(near - AROUND, 0); i < Math.Min(near + AROUND, course.Count - 1); i++)
            {
                RiverPoint a = course[i], b = course[i + 1];
                var along = b.Position - a.Position;
                var t = Mathf.Clamp01(Vector2.Dot(place - a.Position, along) / Mathf.Max(along.sqrMagnitude, 1e-6f));
                var distance = Vector2.Distance(a.Position + along * t, place);
                if (distance >= nearest) continue;
                nearest = distance;
                aside = distance * (Twice(a.Position, b.Position, place) >= 0f ? 1f : -1f);
                surface = Mathf.Lerp(a.Level, b.Level, t);
                half = Mathf.Lerp(a.HalfWidth, b.HalfWidth, t);
            }
            return aside;
        }

        // Rivers, each after the one it runs into.
        private static List<WaterBody> InDrawOrder(IReadOnlyList<WaterBody> bodies)
        {
            var order = new List<WaterBody>();
            var waiting = new List<WaterBody>();
            foreach (var body in bodies)
                if (body.Kind == WaterKind.River) waiting.Add(body);
            while (waiting.Count > 0)
            {
                var next = waiting.Find(river => !waiting.Exists(other => other != river && other.ID == river.IntoID)) ?? waiting[0];
                waiting.Remove(next);
                order.Add(next);
            }
            return order;
        }

        // Twice the area of a triangle, above 0 when its corners run counter-clockwise.
        private static float Twice(Vector2 a, Vector2 b, Vector2 c) => (b.x - a.x) * (c.y - a.y) - (c.x - a.x) * (b.y - a.y);
    }
}
