using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>
    /// Turns a rock's shape into meshes: one fine skin over the whole shape, however many masses and blocks it has, then the few
    /// triangles that keep its outline best. All the fine detail is left to the shader.
    /// </summary>
    internal static class RockMesher
    {
        internal const int LEVELS = 3;
        private const int FINEST = 60;               // cells along the longest side of the grid
        private const int BLOCK = 4;                 // cells along a side of the blocks that are looked at first
        private const int SKY_RAYS = 20;
        private static readonly int[] MOST_TRIANGLES = { 180, 420, 900 };   // of the near level, by RockSize
        private static readonly float[] SHARE = { 1f, 0.4f, 0.14f };        // of those, by level

        /// <summary>The triangles a level of a rock of this size may have.</summary>
        internal static int Budget(RockSize size, int level) => Mathf.RoundToInt(MOST_TRIANGLES[(int)size] * SHARE[level]);

        /// <summary>All levels of a rock, near ones first.</summary>
        internal static RockMeshData[] Build(RockRecipe recipe, RockSize size)
        {
            RockField field = new RockField(recipe);
            Skin(field, out List<Vector3> points, out List<int> faces);
            MeshReducer reducer = new MeshReducer(points, faces, -recipe.Sunk);
            RockMeshData[] levels = new RockMeshData[LEVELS];
            float grain = size == RockSize.Small ? 2f : size == RockSize.Medium ? 1.5f : 1f;
            for (int i = 0; i < LEVELS; i++)
            {
                reducer.Reduce(Budget(size, i));
                levels[i] = Finish(reducer, field, recipe, grain);
            }
            return levels;
        }

        #region Skin

        // Surface nets: one point in each cell the surface passes through, joined across each edge it cuts.
        private static void Skin(RockField field, out List<Vector3> points, out List<int> faces)
        {
            Vector3 low = field.Low, size = field.High - field.Low;
            float step = Mathf.Max(size.x, Mathf.Max(size.y, size.z)) / FINEST;
            int bx = Blocks(size.x, step), by = Blocks(size.y, step), bz = Blocks(size.z, step);
            int nx = bx * BLOCK + 1, ny = by * BLOCK + 1, nz = bz * BLOCK + 1;
            float[] values = new float[nx * ny * nz];
            int At(int x, int y, int z) => (z * ny + y) * nx + x;
            Vector3 Place(float x, float y, float z) => low + new Vector3(x, y, z) * step;

            // Most blocks are far from the surface, and their middle says so.
            float near = step * BLOCK * 2.5f;
            Parallel.For(0, bz, z =>
            {
                for (int y = 0; y < by; y++)
                    for (int x = 0; x < bx; x++)
                    {
                        float middle = field.At(Place((x + 0.5f) * BLOCK, (y + 0.5f) * BLOCK, (z + 0.5f) * BLOCK));
                        bool far = Mathf.Abs(middle) > near;
                        int tx = x == bx - 1 ? BLOCK + 1 : BLOCK, ty = y == by - 1 ? BLOCK + 1 : BLOCK, tz = z == bz - 1 ? BLOCK + 1 : BLOCK;
                        for (int k = 0; k < tz; k++)
                            for (int j = 0; j < ty; j++)
                                for (int i = 0; i < tx; i++)
                                {
                                    int gx = x * BLOCK + i, gy = y * BLOCK + j, gz = z * BLOCK + k;
                                    // Nothing sticks out of the grid's sides. Its bottom is under the ground and stays open.
                                    bool rim = gx == 0 || gz == 0 || gx == nx - 1 || gz == nz - 1 || gy == ny - 1;
                                    values[At(gx, gy, gz)] = rim ? near : far ? middle : field.At(Place(gx, gy, gz));
                                }
                    }
            });

            DropSpikes(values, nx, ny, nz);
            points = new List<Vector3>();
            faces = new List<int>();
            int[] cells = new int[values.Length];
            for (int z = 0; z < nz - 1; z++)
                for (int y = 0; y < ny - 1; y++)
                    for (int x = 0; x < nx - 1; x++)
                    {
                        Vector3 sum = Vector3.zero;
                        int cuts = 0;
                        for (int e = 0; e < 12; e++)
                        {
                            // Edge e runs along axis e / 4 from one of four corners.
                            int axis = e >> 2, u = e & 1, v = e >> 1 & 1;
                            int ax = axis == 0 ? 0 : u, ay = axis == 1 ? 0 : axis == 0 ? u : v, az = axis == 2 ? 0 : v;
                            float a = values[At(x + ax, y + ay, z + az)];
                            float b = values[At(x + ax + (axis == 0 ? 1 : 0), y + ay + (axis == 1 ? 1 : 0), z + az + (axis == 2 ? 1 : 0))];
                            if (a < 0f == b < 0f) continue;
                            float t = a / (a - b);
                            sum += new Vector3(ax + (axis == 0 ? t : 0f), ay + (axis == 1 ? t : 0f), az + (axis == 2 ? t : 0f));
                            cuts++;
                        }
                        if (cuts == 0) continue;
                        points.Add(Place(x, y, z) + sum * (step / cuts));
                        cells[At(x, y, z)] = points.Count;   // one more than its number, so that 0 is none
                    }
            for (int z = 0; z < nz - 1; z++)
                for (int y = 0; y < ny - 1; y++)
                    for (int x = 0; x < nx - 1; x++)
                    {
                        bool inside = values[At(x, y, z)] < 0f;
                        if (y > 0 && z > 0 && inside != values[At(x + 1, y, z)] < 0f)
                            Quad(faces, inside, cells[At(x, y - 1, z - 1)], cells[At(x, y, z - 1)], cells[At(x, y, z)], cells[At(x, y - 1, z)]);
                        if (x > 0 && z > 0 && inside != values[At(x, y + 1, z)] < 0f)
                            Quad(faces, inside, cells[At(x - 1, y, z - 1)], cells[At(x - 1, y, z)], cells[At(x, y, z)], cells[At(x, y, z - 1)]);
                        if (x > 0 && y > 0 && inside != values[At(x, y, z + 1)] < 0f)
                            Quad(faces, inside, cells[At(x - 1, y - 1, z)], cells[At(x, y - 1, z)], cells[At(x, y, z)], cells[At(x - 1, y, z)]);
                    }
            DropLoose(points, ref faces);
        }

        private static int Blocks(float metres, float step) => Mathf.Max(1, Mathf.CeilToInt(metres / step / BLOCK));

        private static void Quad(List<int> faces, bool inside, int a, int b, int c, int d)
        {
            if (!inside) (b, d) = (d, b);
            faces.Add(a - 1); faces.Add(b - 1); faces.Add(c - 1);
            faces.Add(a - 1); faces.Add(c - 1); faces.Add(d - 1);
        }

        // Joints can also leave spikes as thin as a wire. A place goes when no more than two cells are filled there in two directions.
        private static void DropSpikes(float[] values, int nx, int ny, int nz)
        {
            List<int> thin = new List<int>();
            int[] steps = { 1, nx, nx * ny };
            for (int z = 2; z < nz - 2; z++)
                for (int y = 2; y < ny - 2; y++)
                    for (int x = 2; x < nx - 2; x++)
                    {
                        int at = (z * ny + y) * nx + x, narrow = 0;
                        if (values[at] >= 0f) continue;
                        foreach (int step in steps)
                        {
                            bool before = values[at - step] >= 0f, after = values[at + step] >= 0f;
                            if (before && (after || values[at + 2 * step] >= 0f) || after && values[at - 2 * step] >= 0f) narrow++;
                        }
                        if (narrow >= 2) thin.Add(at);
                    }
            foreach (int at in thin) values[at] = -values[at] + 1e-4f;
        }

        // Joints can cut off crumbs that would hang in the air: only pieces that reach the ground stay.
        private static void DropLoose(List<Vector3> points, ref List<int> faces)
        {
            int[] piece = new int[points.Count];
            for (int i = 0; i < piece.Length; i++) piece[i] = i;
            int Find(int i)
            {
                while (piece[i] != i) i = piece[i] = piece[piece[i]];
                return i;
            }
            for (int i = 0; i < faces.Count; i += 3)
            {
                piece[Find(faces[i])] = Find(faces[i + 1]);
                piece[Find(faces[i + 1])] = Find(faces[i + 2]);
            }
            bool[] rooted = new bool[points.Count];
            float ground = 0f;
            for (int i = 0; i < piece.Length; i++)
                if (points[i].y < ground) rooted[Find(i)] = true;
            List<int> kept = new List<int>(faces.Count);
            for (int i = 0; i < faces.Count; i += 3)
                if (rooted[Find(faces[i])]) { kept.Add(faces[i]); kept.Add(faces[i + 1]); kept.Add(faces[i + 2]); }
            faces = kept;
        }

        #endregion

        #region Finish

        // Sharp edges stay sharp: faces that meet at more than this angle don't share a normal.
        private static RockMeshData Finish(MeshReducer mesh, RockField field, RockRecipe recipe, float grain)
        {
            mesh.Read(out List<Vector3> points, out List<int> read);
            List<int> faces = new List<int>(read.Count);
            for (int i = 0; i < read.Count; i += 3)
                if (Vector3.Cross(points[read[i + 1]] - points[read[i]], points[read[i + 2]] - points[read[i]]).sqrMagnitude > 1e-14f)
                    for (int k = 0; k < 3; k++) faces.Add(read[i + k]);
            float crease = Mathf.Cos(Mathf.Lerp(34f, 75f, recipe.Round) * Mathf.Deg2Rad);
            int count = faces.Count / 3;
            Vector3[] flat = new Vector3[count];
            List<int>[] round = new List<int>[points.Count];
            for (int i = 0; i < points.Count; i++) round[i] = new List<int>();
            for (int f = 0; f < count; f++)
            {
                Vector3 a = points[faces[f * 3]], b = points[faces[f * 3 + 1]], c = points[faces[f * 3 + 2]];
                flat[f] = Vector3.Cross(b - a, c - a);
                for (int k = 0; k < 3; k++) round[faces[f * 3 + k]].Add(f);
            }
            float height = Mathf.Max(recipe.Width * recipe.Height, 0.01f);
            Vector4[] baked = new Vector4[points.Count];
            Parallel.For(0, points.Count, i =>
            {
                Vector3 out_ = Vector3.zero;
                foreach (int f in round[i]) out_ += flat[f];
                out_ = Unit(out_);
                baked[i] = new Vector4(Sky(field, points[i], out_, height), Edge(field, points[i], out_, recipe.Width), Mathf.Clamp01(points[i].y / height), grain * 0.25f);
            });
            RockMeshData data = new RockMeshData();
            Dictionary<(int, int), int> made = new Dictionary<(int, int), int>();
            List<Vector3> normals = new List<Vector3>();
            for (int f = 0; f < count; f++)
                for (int k = 0; k < 3; k++)
                {
                    int p = faces[f * 3 + k];
                    Vector3 own = Unit(flat[f]), normal = Vector3.zero;
                    foreach (int other in round[p])
                        if (other == f || Vector3.Dot(own, Unit(flat[other])) > crease) normal += flat[other];
                    normal = Unit(normal);
                    (int, int) key = (p, Mathf.RoundToInt(normal.x * 60f) * 16384 + Mathf.RoundToInt(normal.y * 60f) * 128 + Mathf.RoundToInt(normal.z * 60f));
                    if (!made.TryGetValue(key, out int index))
                    {
                        index = made[key] = data.VertexCount;
                        data.Positions.Add(points[p]);
                        data.Normals.Add(normal);
                        data.Colors.Add(baked[p]);
                    }
                    data.Indices.Add(index);
                }
            return data;
        }

        // Vector3.normalized gives up on faces of a few millimetres.
        private static Vector3 Unit(Vector3 v)
        {
            float length = v.magnitude;
            return length > 1e-20f ? v / length : Vector3.up;
        }

        // The share of the sky that the rock itself leaves open.
        private static float Sky(RockField field, Vector3 at, Vector3 normal, float height)
        {
            float reach = height * 0.5f, open = 0f, all = 0f;
            for (int i = 0; i < SKY_RAYS; i++)
            {
                float up = 1f - 2f * (i + 0.5f) / SKY_RAYS, turn = i * 2.399963f, flat = Mathf.Sqrt(1f - up * up);
                Vector3 way = new Vector3(Mathf.Cos(turn) * flat, up, Mathf.Sin(turn) * flat);
                float facing = Vector3.Dot(way, normal);
                if (facing <= 0.05f) continue;
                float clear = 1f;
                for (int k = 1; k <= 4; k++)
                {
                    float far = reach * k * k / 16f;
                    clear = Mathf.Min(clear, Mathf.Clamp01(0.5f + field.At(at + normal * (reach * 0.02f) + way * far) / (far * 0.35f)));
                }
                all += facing;
                open += facing * clear;
            }
            return all > 0f ? open / all : 1f;
        }

        // 0.5 where the rock is flat, towards 1 on edges that stick out and towards 0 in clefts.
        private static float Edge(RockField field, Vector3 at, Vector3 normal, float width)
        {
            float step = width * 0.045f, sum = 0f;
            Vector3 side = Vector3.Cross(normal, Mathf.Abs(normal.y) < 0.9f ? Vector3.up : Vector3.right).normalized, other = Vector3.Cross(normal, side);
            sum += field.At(at + side * step) + field.At(at - side * step) + field.At(at + other * step) + field.At(at - other * step);
            return Mathf.Clamp01(0.5f + (sum * 0.25f - field.At(at)) / step * 0.9f);
        }

        #endregion
    }
}
