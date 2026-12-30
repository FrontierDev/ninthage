using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// Turns a <see cref="CaveField"/> into the cave's shell: one vertex in each grid cell the surface passes through (surface nets),
    /// so a 1.5 m grid gives plain, even triangles and the shader draws the rock's detail. The shell faces into the open air, and is
    /// cut into square pieces on a world grid so each piece lies on one terrain tile and can be culled on its own. Where a finer
    /// shape is cut into the rock (a stream's channel), the triangles there are halved and laid on that shape, so the shell stays
    /// one piece of surface with no seam.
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
        /// <paramref name="levels"/>, if given, says how many times the triangles round a place are halved, and
        /// <paramref name="shape"/> the shape their corners are then laid on (below 0 in the open air): see <see cref="Refine"/>.
        /// </summary>
        internal static List<Piece> Build(CaveField field, float square, Func<Vector3, Vector3, Vector2> paint, string name,
            Func<Vector3, Vector3, Vector3, Vector3, bool> keep = null, Func<Vector3, int> levels = null, Func<Vector3, float> shape = null)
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

            // One quad for every grid edge the surface crosses, joining the four cells round it, turned to face the open air.
            var triangles = new List<int>();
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
                            if (Vector3.Dot(facing, outward) < 0f) (b, d) = (d, b);
                            // Split along the shorter diagonal, so the quad folds the way the surface does.
                            if ((positions[a] - positions[c]).sqrMagnitude <= (positions[b] - positions[d]).sqrMagnitude)
                                triangles.AddRange(new[] { a, b, c, a, c, d });
                            else
                                triangles.AddRange(new[] { a, b, d, b, c, d });
                        }
                    }

            var fine = levels != null && shape != null ? Refine(positions, triangles, levels, shape) : null;
            var normals = new Vector3[positions.Count];
            for (var t = 0; t < triangles.Count; t += 3)
            {
                int a = triangles[t], b = triangles[t + 1], c = triangles[t + 2];
                var facing = Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]);
                normals[a] += facing;
                normals[b] += facing;
                normals[c] += facing;
            }
            for (var i = 0; i < normals.Length; i++)
            {
                // A vertex laid on the finer shape takes that shape's own normal, so its rounded lip shades smoothly.
                if (fine != null && fine.Contains(i))
                {
                    var rock = Gradient(shape, positions[i]);
                    if (rock.sqrMagnitude > 1e-8f && Vector3.Dot(rock, normals[i]) < 0f)
                    {
                        normals[i] = -rock.normalized;
                        continue;
                    }
                }
                normals[i] = normals[i].sqrMagnitude > 1e-12f ? normals[i].normalized : Vector3.up;
            }

            // Cut into squares by each triangle's middle. Vertices on a cut are repeated, with the same normal, so no seam shows.
            var pieces = new Dictionary<Vector2Int, (List<int> Triangles, Dictionary<int, int> Local)>();
            for (var t = 0; t < triangles.Count; t += 3)
            {
                var middle = (positions[triangles[t]] + positions[triangles[t + 1]] + positions[triangles[t + 2]]) / 3f;
                var key = new Vector2Int(Mathf.FloorToInt(middle.x / square), Mathf.FloorToInt(middle.z / square));
                if (!pieces.TryGetValue(key, out var piece)) pieces[key] = piece = (new List<int>(), new Dictionary<int, int>());
                for (var k = 0; k < 3; k++) piece.Triangles.Add(triangles[t + k]);
            }
            var built = new List<Piece>();
            var keys = new List<Vector2Int>(pieces.Keys);
            keys.Sort((p, q) => p.y != q.y ? p.y.CompareTo(q.y) : p.x.CompareTo(q.x));
            foreach (var key in keys)
            {
                var (pieceTriangles, local) = pieces[key];
                var vertices = new List<Vector3>();
                var pieceNormals = new List<Vector3>();
                var uvs = new List<Vector2>();
                var indices = new List<int>(pieceTriangles.Count);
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
                foreach (var global in pieceTriangles) indices.Add(Local(global));
                var mesh = new Mesh { name = $"{name}_{key.x}_{key.y}", indexFormat = vertices.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
                mesh.SetVertices(vertices);
                mesh.SetNormals(pieceNormals);
                mesh.SetUVs(0, uvs);
                mesh.SetTriangles(indices, 0);
                mesh.RecalculateBounds();
                built.Add(new Piece(key, mesh));
            }
            return built;
        }

        private const int MOST_LEVELS = 3;          // the most times a triangle is halved
        private const int RELAX = 2;                // rounds of evening out the new corners along the surface
        private const int PROJECT_STEPS = 6;        // steps that lay a corner on the shape
        private const float PROJECT_CLOSE = 0.005f; // metres from the shape that is close enough
        private const float PROJECT_MOST = 0.6f;    // the furthest one step moves a corner
        private const float SLOPE_STEP = 0.05f;     // metres either side at which the shape's slope is sampled

        /// <summary>
        /// Halves the triangles round each place <paramref name="levels"/> times (an edge is halved when its middle asks for at
        /// least that many), so the shell stays one surface with no cracks: a triangle with one, two or three halved edges is cut
        /// into two, three or four. After each round, every corner of a halved triangle is laid on <paramref name="shape"/>; the
        /// new corners are then evened out along it. Returns the corners laid on the shape.
        /// </summary>
        private static HashSet<int> Refine(List<Vector3> positions, List<int> triangles, Func<Vector3, int> levels, Func<Vector3, float> shape)
        {
            var laid = new HashSet<int>();
            var added = new HashSet<int>();
            for (var level = 1; level <= MOST_LEVELS; level++)
            {
                var middles = new Dictionary<long, int>();
                int Middle(int a, int b)
                {
                    var key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
                    if (middles.TryGetValue(key, out var found)) return found;
                    var middle = (positions[a] + positions[b]) * 0.5f;
                    var index = -1;
                    if (levels(middle) >= level)
                    {
                        index = positions.Count;
                        positions.Add(middle);
                        added.Add(index);
                    }
                    middles[key] = index;
                    return index;
                }
                var next = new List<int>(triangles.Count * 2);
                var any = false;
                var v = new int[3];
                var m = new int[3];
                for (var t = 0; t < triangles.Count; t += 3)
                {
                    v[0] = triangles[t]; v[1] = triangles[t + 1]; v[2] = triangles[t + 2];
                    var halved = 0;
                    for (var k = 0; k < 3; k++)
                    {
                        m[k] = Middle(v[k], v[(k + 1) % 3]);   // the middle of the edge from corner k to the next
                        if (m[k] >= 0) halved++;
                    }
                    if (halved == 0)
                    {
                        next.Add(v[0]); next.Add(v[1]); next.Add(v[2]);
                        continue;
                    }
                    any = true;
                    laid.Add(v[0]); laid.Add(v[1]); laid.Add(v[2]);
                    if (halved == 3)
                    {
                        next.AddRange(new[] { v[0], m[0], m[2], m[0], v[1], m[1], m[2], m[1], v[2], m[0], m[1], m[2] });
                    }
                    else if (halved == 1)
                    {
                        var k = m[0] >= 0 ? 0 : m[1] >= 0 ? 1 : 2;
                        next.AddRange(new[] { v[k], m[k], v[(k + 2) % 3], m[k], v[(k + 1) % 3], v[(k + 2) % 3] });
                    }
                    else
                    {
                        var j = m[0] < 0 ? 0 : m[1] < 0 ? 1 : 2;   // the edge left whole
                        int a = v[j], b = v[(j + 1) % 3], c = v[(j + 2) % 3], bc = m[(j + 1) % 3], ca = m[(j + 2) % 3];
                        next.AddRange(new[] { bc, c, ca, a, b, bc, a, bc, ca });
                    }
                }
                triangles.Clear();
                triangles.AddRange(next);
                if (!any) break;
                foreach (var index in added) laid.Add(index);
                foreach (var index in laid) positions[index] = Project(shape, positions[index]);
            }
            if (added.Count == 0) return laid;

            // Even out the new corners: each moves halfway to the middle of its neighbours, then back onto the shape.
            var neighbours = new Dictionary<int, HashSet<int>>();
            for (var t = 0; t < triangles.Count; t += 3)
                for (var k = 0; k < 3; k++)
                {
                    var a = triangles[t + k];
                    if (!added.Contains(a)) continue;
                    if (!neighbours.TryGetValue(a, out var set)) neighbours[a] = set = new HashSet<int>();
                    set.Add(triangles[t + (k + 1) % 3]);
                    set.Add(triangles[t + (k + 2) % 3]);
                }
            for (var round = 0; round < RELAX; round++)
            {
                var moved = new Dictionary<int, Vector3>();
                foreach (var pair in neighbours)
                {
                    var sum = Vector3.zero;
                    foreach (var other in pair.Value) sum += positions[other];
                    var place = positions[pair.Key];
                    moved[pair.Key] = Project(shape, Vector3.Lerp(place, sum / pair.Value.Count, 0.5f));
                }
                foreach (var pair in moved) positions[pair.Key] = pair.Value;
            }
            return laid;
        }

        // Lays a place on the shape: steps along the shape's slope until it is within PROJECT_CLOSE of it.
        private static Vector3 Project(Func<Vector3, float> shape, Vector3 place)
        {
            for (var step = 0; step < PROJECT_STEPS; step++)
            {
                var value = shape(place);
                if (Mathf.Abs(value) < PROJECT_CLOSE) break;
                var slope = Gradient(shape, place);
                if (slope.sqrMagnitude < 1e-8f) break;
                var move = slope * (value / slope.sqrMagnitude);
                if (move.magnitude > PROJECT_MOST) move = move.normalized * PROJECT_MOST;
                place -= move;
            }
            return place;
        }

        // The shape's slope at a place: towards the rock.
        private static Vector3 Gradient(Func<Vector3, float> shape, Vector3 place)
        {
            return new Vector3(shape(place + Vector3.right * SLOPE_STEP) - shape(place - Vector3.right * SLOPE_STEP),
                shape(place + Vector3.up * SLOPE_STEP) - shape(place - Vector3.up * SLOPE_STEP),
                shape(place + Vector3.forward * SLOPE_STEP) - shape(place - Vector3.forward * SLOPE_STEP)) / (2f * SLOPE_STEP);
        }
    }
}
