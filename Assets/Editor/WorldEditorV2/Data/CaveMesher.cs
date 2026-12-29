using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// Turns a <see cref="CaveField"/> into the cave's shell: one vertex in each grid cell the surface passes through (surface nets),
    /// so a 1.5 m grid gives plain, even triangles and the shader draws the rock's detail. The shell faces into the open air, and is
    /// cut into square pieces on a world grid so each piece lies on one terrain tile and can be culled on its own.
    /// </summary>
    internal static class CaveMesher
    {
        /// <summary>A piece of the shell: the world square it covers and its mesh.</summary>
        internal readonly struct Piece
        {
            internal readonly Vector2Int Square;
            internal readonly Mesh Mesh;

            internal Piece(Vector2Int square, Mesh mesh)
            {
                Square = square;
                Mesh = mesh;
            }
        }

        /// <summary>
        /// The shell, in pieces of <paramref name="square"/> metres. <paramref name="paint"/> gives each vertex its first texture
        /// coordinate from its world position and normal (the shader reads it as daylight and wear). <paramref name="keep"/>, if
        /// given, says from a quad's four corners whether it is part of the shell (the mouth leaves out what lies on the land).
        /// <paramref name="move"/>, if given, moves each vertex before the quads are made (the channel's grid tucks its edges under
        /// the coarser shell).
        /// </summary>
        internal static List<Piece> Build(CaveField field, float square, Func<Vector3, Vector3, Vector2> paint, string name,
            Func<Vector3, Vector3, Vector3, Vector3, bool> keep = null, Func<Vector3, Vector3> move = null)
        {
            int cx = field.X - 1, cy = field.Y - 1, cz = field.Z - 1;
            var cellVertex = new int[cx * cy * cz];
            Array.Fill(cellVertex, -1);
            var positions = new List<Vector3>();
            var corner = new float[8];

            // One vertex per cell the surface crosses: the mean of the places it crosses the cell's edges.
            for (var z = 0; z < cz; z++)
                for (var y = 0; y < cy; y++)
                    for (var x = 0; x < cx; x++)
                    {
                        var air = 0;
                        for (var c = 0; c < 8; c++)
                        {
                            corner[c] = field.Values[field.Index(x + (c & 1), y + ((c >> 1) & 1), z + ((c >> 2) & 1))];
                            if (corner[c] < 0f) air++;
                        }
                        if (air == 0 || air == 8) continue;
                        var sum = Vector3.zero;
                        var crossings = 0;
                        for (var c = 0; c < 8; c++)
                            for (var axis = 0; axis < 3; axis++)
                            {
                                var other = c | (1 << axis);
                                if (other == c) continue;
                                if ((corner[c] < 0f) == (corner[other] < 0f)) continue;
                                var t = corner[c] / (corner[c] - corner[other]);
                                var from = new Vector3(c & 1, (c >> 1) & 1, (c >> 2) & 1);
                                var to = new Vector3(other & 1, (other >> 1) & 1, (other >> 2) & 1);
                                sum += Vector3.Lerp(from, to, t);
                                crossings++;
                            }
                        cellVertex[(z * cy + y) * cx + x] = positions.Count;
                        positions.Add(field.At(x, y, z) + sum / crossings * field.Cell);
                    }

            if (move != null)
                for (var i = 0; i < positions.Count; i++) positions[i] = move(positions[i]);

            // One quad for every grid edge the surface crosses, joining the four cells round it, turned to face the open air.
            var quads = new List<int>();
            var normals = new Vector3[positions.Count];
            int Cell(int x, int y, int z) => cellVertex[(z * cy + y) * cx + x];
            for (var z = 1; z < cz; z++)
                for (var y = 1; y < cy; y++)
                    for (var x = 1; x < cx; x++)
                    {
                        var here = field.Values[field.Index(x, y, z)];
                        for (var axis = 0; axis < 3; axis++)
                        {
                            var next = axis == 0 ? field.Values[field.Index(x + 1, y, z)] : axis == 1 ? field.Values[field.Index(x, y + 1, z)] : field.Values[field.Index(x, y, z + 1)];
                            if ((here < 0f) == (next < 0f)) continue;
                            int a, b, c, d;
                            if (axis == 0)
                            {
                                if (y >= cy || z >= cz) continue;
                                a = Cell(x, y - 1, z - 1); b = Cell(x, y, z - 1); c = Cell(x, y, z); d = Cell(x, y - 1, z);
                            }
                            else if (axis == 1)
                            {
                                if (x >= cx || z >= cz) continue;
                                a = Cell(x - 1, y, z - 1); b = Cell(x, y, z - 1); c = Cell(x, y, z); d = Cell(x - 1, y, z);
                            }
                            else
                            {
                                if (x >= cx || y >= cy) continue;
                                a = Cell(x - 1, y - 1, z); b = Cell(x, y - 1, z); c = Cell(x, y, z); d = Cell(x - 1, y, z);
                            }
                            if (a < 0 || b < 0 || c < 0 || d < 0) continue;
                            if (keep != null && !keep(positions[a], positions[b], positions[c], positions[d])) continue;
                            var outward = Vector3.zero;
                            outward[axis] = here < 0f ? -1f : 1f;   // towards the open air
                            var facing = Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]) + Vector3.Cross(positions[c] - positions[a], positions[d] - positions[a]);
                            if (Vector3.Dot(facing, outward) < 0f)
                            {
                                (b, d) = (d, b);
                                facing = -facing;
                            }
                            quads.Add(a);
                            quads.Add(b);
                            quads.Add(c);
                            quads.Add(d);
                            normals[a] += facing;
                            normals[b] += facing;
                            normals[c] += facing;
                            normals[d] += facing;
                        }
                    }
            for (var i = 0; i < normals.Length; i++) normals[i] = normals[i].sqrMagnitude > 1e-12f ? normals[i].normalized : Vector3.up;

            // Cut into squares by each quad's middle. Vertices on a cut are repeated, with the same normal, so no seam shows.
            var pieces = new Dictionary<Vector2Int, (List<int> Quads, Dictionary<int, int> Local)>();
            for (var q = 0; q < quads.Count; q += 4)
            {
                var middle = (positions[quads[q]] + positions[quads[q + 1]] + positions[quads[q + 2]] + positions[quads[q + 3]]) * 0.25f;
                var key = new Vector2Int(Mathf.FloorToInt(middle.x / square), Mathf.FloorToInt(middle.z / square));
                if (!pieces.TryGetValue(key, out var piece)) pieces[key] = piece = (new List<int>(), new Dictionary<int, int>());
                for (var k = 0; k < 4; k++) piece.Quads.Add(quads[q + k]);
            }
            var built = new List<Piece>();
            var keys = new List<Vector2Int>(pieces.Keys);
            keys.Sort((p, q) => p.y != q.y ? p.y.CompareTo(q.y) : p.x.CompareTo(q.x));
            foreach (var key in keys)
            {
                var (pieceQuads, local) = pieces[key];
                var vertices = new List<Vector3>();
                var pieceNormals = new List<Vector3>();
                var uvs = new List<Vector2>();
                var triangles = new List<int>(pieceQuads.Count / 4 * 6);
                int Local(int global)
                {
                    if (local.TryGetValue(global, out var index)) return index;
                    index = vertices.Count;
                    local[global] = index;
                    vertices.Add(positions[global]);
                    pieceNormals.Add(normals[global]);
                    uvs.Add(paint(positions[global], normals[global]));
                    return index;
                }
                for (var q = 0; q < pieceQuads.Count; q += 4)
                {
                    int a = Local(pieceQuads[q]), b = Local(pieceQuads[q + 1]), c = Local(pieceQuads[q + 2]), d = Local(pieceQuads[q + 3]);
                    // Split along the shorter diagonal, so the quad folds the way the surface does.
                    if ((vertices[a] - vertices[c]).sqrMagnitude <= (vertices[b] - vertices[d]).sqrMagnitude)
                    {
                        triangles.Add(a); triangles.Add(b); triangles.Add(c);
                        triangles.Add(a); triangles.Add(c); triangles.Add(d);
                    }
                    else
                    {
                        triangles.Add(a); triangles.Add(b); triangles.Add(d);
                        triangles.Add(b); triangles.Add(c); triangles.Add(d);
                    }
                }
                var mesh = new Mesh { name = $"{name}_{key.x}_{key.y}", indexFormat = vertices.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
                mesh.SetVertices(vertices);
                mesh.SetNormals(pieceNormals);
                mesh.SetUVs(0, uvs);
                mesh.SetTriangles(triangles, 0);
                mesh.RecalculateBounds();
                built.Add(new Piece(key, mesh));
            }
            return built;
        }
    }
}
