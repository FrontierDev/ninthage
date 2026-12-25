using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// Water for one exported tile: the lakes cut to the tile square as one flat mesh in the Terrain object's local space, and a depth map
    /// (R8, DEPTH_SIDE square over the tile) of how far each lake's surface is above the ground.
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
            var triangles = new List<int>();
            var used = new List<WaterBody>();

            foreach (var body in bodies)
            {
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
            return new Result { Vertices = vertices.ToArray(), Uvs = uvs.ToArray(), Triangles = triangles.ToArray(), Depth = depth };
        }
    }
}
