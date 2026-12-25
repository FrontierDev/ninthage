using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// Water for one exported tile: the lakes and rivers cut to the tile square as one mesh in the Terrain object's local space, and a depth
    /// map (R8, DEPTH_SIDE square over the tile) of how far each lake's surface is above the ground. Rivers are drawn after the lakes, and a
    /// river after the one it runs into, so each fades out over the water it joins.
    /// Depends only on the bodies, the tile and the ground heights, so a re-bake gives the same result.
    /// </summary>
    internal static class TerrainTileWater
    {
        internal const int VERSION = 1;
        internal const int DEPTH_SIDE = 128;       // depth map texels per tile side
        internal const float MAX_DEPTH = 16f;      // metres stored as 255; the water shader uses the same number
        private const float MIN_AREA = 1e-3f;      // square metres; smaller clipped pieces are dropped

        internal sealed class Result
        {
            internal Vector3[] Vertices;   // terrain-local metres
            internal Vector2[] Uvs;        // tile-local 0..1
            internal Vector3[] Normals;
            internal Vector4[] Flows;      // rivers: seconds the water has travelled, metres left of the middle, white water 0..1, 1 - Fade; lakes: 0
            internal Vector4[] Currents;   // rivers: the way it flows in world X and Z times its metres per second, half the width, depth; lakes: 0
            internal Vector2[] Winds;      // the wind of the lake each vertex belongs to; one value per lake, so its waves meet at tile edges
            internal int[] Triangles;      // clockwise seen from above (front faces up)
            internal byte[] Depth;         // DEPTH_SIDE * DEPTH_SIDE, row = Z, column = X
        }

        /// <summary>
        /// Bakes tile (<paramref name="chunkX"/>, <paramref name="chunkZ"/>). <paramref name="originY"/> is the Terrain object's world Y;
        /// <paramref name="ground"/> returns the world Y of the ground at a world X, Z. Returns null when no water touches the tile.
        /// Bodies whose outline is not simple are skipped; the caller reports them.
        /// </summary>
        internal static Result Build(IReadOnlyList<WaterBody> bodies, int chunkX, int chunkZ, float originY, Func<float, float, float> ground)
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
                if (body.Kind == WaterKind.River) continue;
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
            foreach (var river in InDrawOrder(bodies))
                foreach (var (a, b, c) in Ribbon(river, minX, minZ, maxX, maxZ))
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

        private struct Corner
        {
            internal Vector2 Place;      // world X and Z
            internal float Level;
            internal Vector3 Normal;
            internal Vector4 Flow, Current;
        }

        // The river's surface near a rectangle: a strip of ACROSS quads between each point and the next, as counter-clockwise
        // triangles seen in X/Z. It runs RiverBed.EDGE into the banks, which hide its edge.
        private static IEnumerable<(Corner, Corner, Corner)> Ribbon(WaterBody river, float minX, float minZ, float maxX, float maxZ)
        {
            const int ACROSS = 6;
            var course = river.Course;
            var seconds = 0f;
            Corner[] before = null;
            for (var i = 0; i < course.Count; i++)
            {
                var point = course[i];
                var back = course[Math.Max(i - 1, 0)];
                var ahead = course[Math.Min(i + 1, course.Count - 1)];
                var metres = Vector2.Distance(back.Position, point.Position);
                seconds += 2f * metres / Mathf.Max(back.Speed + point.Speed, 0.1f);
                // Falling water hangs free of the banks.
                var steep = Mathf.Max((back.Level - point.Level) / Mathf.Max(metres, 0.1f), (point.Level - ahead.Level) / Mathf.Max(Vector2.Distance(ahead.Position, point.Position), 0.1f));
                var half = point.HalfWidth + RiverBed.EDGE * (1f - RiverCourse.SmoothStep(0.8f, 1.6f, steep));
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
                var row = new Corner[ACROSS + 1];
                for (var k = 0; k <= ACROSS; k++)
                {
                    var aside = half * (2f * k / ACROSS - 1f);
                    row[k] = new Corner
                    {
                        Place = point.Position + side * aside, Level = point.Level, Normal = normal,
                        Flow = new Vector4(seconds, aside, point.White, 1f - point.Fade),
                        Current = new Vector4(direction.x * point.Speed, direction.y * point.Speed, point.HalfWidth, point.Depth)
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
