using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>Cliff mesh settings for terrain export, in degrees and metres; saved in EditorPrefs.</summary>
    internal struct CliffMeshSettings
    {
        private const string KEY = "NinthAge.CliffMesh.";

        internal bool Enabled;
        internal float Slope;                   // degrees: ground at least this steep becomes a cliff mesh
        internal float StrataBand, LipDepth;    // height of one rock band (m) and how far its lip stands out (m)
        internal float FractureCell, FractureDepth;   // size of the broken blocks (m) and their relief (m)

        internal static CliffMeshSettings Default => new()
        {
            Enabled = true, Slope = 50f, StrataBand = 4f, LipDepth = 1f, FractureCell = 4f, FractureDepth = 0.6f
        };

        internal static CliffMeshSettings Load()
        {
            var d = Default;
            return new CliffMeshSettings
            {
                Enabled = EditorPrefs.GetBool(KEY + "Enabled", d.Enabled),
                Slope = EditorPrefs.GetFloat(KEY + "Slope", d.Slope),
                StrataBand = EditorPrefs.GetFloat(KEY + "StrataBand", d.StrataBand),
                LipDepth = EditorPrefs.GetFloat(KEY + "LipDepth", d.LipDepth),
                FractureCell = EditorPrefs.GetFloat(KEY + "FractureCell", d.FractureCell),
                FractureDepth = EditorPrefs.GetFloat(KEY + "FractureDepth", d.FractureDepth)
            };
        }

        internal void Save()
        {
            EditorPrefs.SetBool(KEY + "Enabled", Enabled);
            EditorPrefs.SetFloat(KEY + "Slope", Slope);
            EditorPrefs.SetFloat(KEY + "StrataBand", StrataBand);
            EditorPrefs.SetFloat(KEY + "LipDepth", LipDepth);
            EditorPrefs.SetFloat(KEY + "FractureCell", FractureCell);
            EditorPrefs.SetFloat(KEY + "FractureDepth", FractureDepth);
        }

        /// <summary>Adds every value that changes the output to a tile's source hash.</summary>
        internal void AppendTo(IncrementalHash sha)
        {
            sha.AppendData(BitConverter.GetBytes(TerrainTileCliffs.VERSION));
            sha.AppendData(BitConverter.GetBytes(Enabled));
            foreach (var value in new[] { Slope, StrataBand, LipDepth, FractureCell, FractureDepth })
                sha.AppendData(BitConverter.GetBytes(value));
        }
    }

    /// <summary>
    /// Procedural cliff shells for one exported tile. Every 1 m terrain cell whose four corners are on ground at least Slope
    /// steep becomes a terrain hole, and a 0.5 m mesh covers the holes instead. The mesh starts on the terrain's own heights
    /// and is pushed out horizontally, down the fall line, by rock bands (only some with an overhanging lip) and by broken
    /// blocks at two sizes. The push fades to nothing within BLEND metres of the hole edge, so the mesh meets the terrain
    /// exactly there; a skirt below the edge hides level-of-detail gaps. A 1 m copy without skirts is the collision mesh.
    /// Everything depends only on world position and the detailed field within REACH metres, so neighbouring tiles agree
    /// at their shared edges.
    /// </summary>
    internal static class TerrainTileCliffs
    {
        internal const int VERSION = 1;
        internal const int REACH = 10;                  // metres of exact detailed heights needed around the tile
        internal const string MESH_NAME = "Cliffs", COLLISION_NAME = "CliffCollision";
        private const int CELLS = 256;                  // terrain cells per tile side
        private const int SUB = 2;                      // mesh vertices per metre
        private const int GRID = CELLS * SUB + 1;       // mesh vertex grid side (513)
        private const int SLOPE_RADIUS = 4;             // box radius (m) of the heights the slope and push direction use
        private const float BLEND = 2f;                 // metres over which the push fades in from the hole edge
        private const int BLEND_CELLS = 2;              // cells searched for the hole edge (>= BLEND)
        private const int RING = BLEND_CELLS + 1;       // cells classified around the tile, for edges, skirts and normals
        private const int SPAN = CELLS + 2 * RING;
        private const float LIP_FRACTION = 0.7f;        // share of each band spent leaning out; the rest drops back to the lip
        private const float BAND_WARP = 0.6f;           // band phase warp, as a fraction of the band height
        private const float BAND_WARP_METRES = 40f;     // size of the noise that bends the bands
        private const float LIP_DRIFT_METRES = 24f;     // size of the noise that decides which bands have lips, and how strong
        private const float LIP_SHOW_FROM = 0.45f;      // that noise below this: no lip
        private const float LIP_SHOW_FULL = 0.80f;      // that noise above this: a full lip
        private const float LIP_MEAN = 0.15f;           // average lip push, taken off so the face stays where it was
        private const float COARSE_BLOCK_SCALE = 3f;    // the coarse blocks are this many times the fracture cell
        private const float COARSE_BLOCK_SHARE = 1.5f;  // and stand out this much more than the fine ones
        private const float SKIRT = 1f;                 // metres the skirt reaches below the hole edge

        /// <summary>
        /// Builds the holes and the cliff meshes for one tile. field is the side x side detailed field (world metres), with
        /// tile sample (0, 0) at field sample (margin, margin) and at world (originX, originZ); it must be exact within REACH
        /// metres of the tile. rendered is the tile's normalised 257 x 257 heights as the terrain stores them (row = Z) and
        /// heightRange its size Y; the meshes take their heights from them, so they meet the terrain exactly. holes receives
        /// 256 x 256 cells (row = Z, true = solid). mesh (0.5 m, normals, skirts, LODs) and collision (1 m) are cleared and
        /// filled in the terrain object's local space. Returns false, with every cell solid and both meshes empty, when the
        /// tile has no cliff cells.
        /// </summary>
        internal static bool Build(float[] field, int side, int margin, int originX, int originZ, float[,] rendered,
            float heightRange, in CliffMeshSettings s, bool[,] holes, Mesh mesh, Mesh collision)
        {
            mesh.Clear();
            collision.Clear();
            for (var k = 0; k < CELLS; k++)
                for (var j = 0; j < CELLS; j++)
                    holes[k, j] = true;
            if (!s.Enabled) return false;

            // 1. Smoothed heights, their slope and the downhill direction, at every field sample.
            var smooth = BoxMean(field, side, SLOPE_RADIUS);
            var count = side * side;
            var downX = new float[count];
            var downZ = new float[count];
            var cliff = new bool[count];
            var limit = Mathf.Tan(s.Slope * Mathf.Deg2Rad);
            for (var k = 1; k < side - 1; k++)
                for (var j = 1; j < side - 1; j++)
                {
                    var i = k * side + j;
                    var gx = (smooth[i + 1] - smooth[i - 1]) * 0.5f;
                    var gz = (smooth[i + side] - smooth[i - side]) * 0.5f;
                    var length = Mathf.Sqrt(gx * gx + gz * gz);
                    cliff[i] = length >= limit;
                    if (length > 1e-6f)
                    {
                        downX[i] = -gx / length;
                        downZ[i] = -gz / length;
                    }
                }

            // 2. Hole cells over the tile plus RING around it (outside cells only decide edges, skirts and normals).
            var hole = new bool[SPAN * SPAN];
            var any = false;
            for (var ck = 0; ck < SPAN; ck++)
                for (var cj = 0; cj < SPAN; cj++)
                {
                    int fj = margin + cj - RING, fk = margin + ck - RING, i = fk * side + fj;
                    var h = cliff[i] && cliff[i + 1] && cliff[i + side] && cliff[i + side + 1];
                    hole[ck * SPAN + cj] = h;
                    if (h && ck >= RING && ck < RING + CELLS && cj >= RING && cj < RING + CELLS)
                    {
                        holes[ck - RING, cj - RING] = false;
                        any = true;
                    }
                }
            if (!any) return false;

            // 3. Pushed positions on the 0.5 m vertex grid (one step past the tile for normals), computed once each.
            var settings = s;   // local functions cannot capture an in parameter
            var cache = new Vector3[(GRID + 2) * (GRID + 2)];
            var cached = new bool[cache.Length];
            Vector3 At(int vj, int vk)
            {
                var c = (vk + 1) * (GRID + 2) + vj + 1;
                if (!cached[c])
                {
                    cache[c] = Pushed(field, side, margin, originX, originZ, hole, downX, downZ, vj, vk, settings);
                    cached[c] = true;
                }
                return cache[c];
            }

            // 4. The render mesh at 0.5 m with normals and skirts, and the collision mesh at 1 m.
            Surface(mesh, holes, hole, rendered, heightRange, originX, originZ, At, 1, true);
            MeshLodUtility.GenerateMeshLods(mesh, -1);
            Surface(collision, holes, hole, rendered, heightRange, originX, originZ, At, SUB, false);
            return true;
        }

        // Fills mesh from every tile hole cell on the vertex grid every step (1 = 0.5 m, SUB = 1 m): positions pushed out
        // horizontally but with the terrain's own heights, two triangles per quad, clockwise seen from above like the
        // terrain's. With detail, also normals from the pushed neighbours and a skirt below every hole edge.
        private static void Surface(Mesh mesh, bool[,] holes, bool[] hole, float[,] rendered, float heightRange,
            int originX, int originZ, Func<int, int, Vector3> at, int step, bool detail)
        {
            var size = (GRID - 1) / step + 1;
            var quads = SUB / step;
            var index = new int[size * size];
            for (var i = 0; i < index.Length; i++) index[i] = -1;
            var vertices = new List<Vector3>();
            var normals = new List<Vector3>();
            for (var ck = 0; ck < CELLS; ck++)
                for (var cj = 0; cj < CELLS; cj++)
                {
                    if (holes[ck, cj]) continue;
                    for (var b = 0; b <= quads; b++)
                        for (var a = 0; a <= quads; a++)
                        {
                            int gj = cj * quads + a, gk = ck * quads + b, v = gk * size + gj;
                            if (index[v] >= 0) continue;
                            index[v] = vertices.Count;
                            int vj = gj * step, vk = gk * step;
                            var p = at(vj, vk);
                            vertices.Add(new Vector3(p.x - originX, Rendered(rendered, vj, vk) * heightRange, p.z - originZ));
                            if (detail) normals.Add(Vector3.Normalize(Vector3.Cross(at(vj, vk + 1) - at(vj, vk - 1), at(vj + 1, vk) - at(vj - 1, vk))));
                        }
                }

            var triangles = new List<int>();
            for (var ck = 0; ck < CELLS; ck++)
                for (var cj = 0; cj < CELLS; cj++)
                {
                    if (holes[ck, cj]) continue;
                    for (var b = 0; b < quads; b++)
                        for (var a = 0; a < quads; a++)
                        {
                            int gj = cj * quads + a, gk = ck * quads + b;
                            int v00 = index[gk * size + gj], v10 = index[gk * size + gj + 1];
                            int v01 = index[(gk + 1) * size + gj], v11 = index[(gk + 1) * size + gj + 1];
                            triangles.Add(v00); triangles.Add(v01); triangles.Add(v11);
                            triangles.Add(v00); triangles.Add(v11); triangles.Add(v10);
                        }
                }

            if (detail)
                for (var ck = 0; ck < CELLS; ck++)
                    for (var cj = 0; cj < CELLS; cj++)
                    {
                        if (holes[ck, cj]) continue;
                        int hk = ck + RING, hj = cj + RING;
                        if (!hole[hk * SPAN + hj - 1]) AddSkirt(vertices, normals, triangles, index, size, cj * quads, ck * quads, 0, 1, quads, Vector3.left);
                        if (!hole[hk * SPAN + hj + 1]) AddSkirt(vertices, normals, triangles, index, size, (cj + 1) * quads, ck * quads, 0, 1, quads, Vector3.right);
                        if (!hole[(hk - 1) * SPAN + hj]) AddSkirt(vertices, normals, triangles, index, size, cj * quads, ck * quads, 1, 0, quads, Vector3.back);
                        if (!hole[(hk + 1) * SPAN + hj]) AddSkirt(vertices, normals, triangles, index, size, cj * quads, (ck + 1) * quads, 1, 0, quads, Vector3.forward);
                    }

            mesh.indexFormat = vertices.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            mesh.SetVertices(vertices);
            if (detail) mesh.SetNormals(normals);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateBounds();
        }

        // One cell side of segments grid points starting at (gj, gk) along (stepJ, stepK): each segment gets two vertices
        // copied SKIRT metres down and four triangles (both windings).
        private static void AddSkirt(List<Vector3> vertices, List<Vector3> normals, List<int> triangles, int[] index, int size,
            int gj, int gk, int stepJ, int stepK, int segments, Vector3 outward)
        {
            for (var s = 0; s < segments; s++)
            {
                var top0 = index[(gk + s * stepK) * size + gj + s * stepJ];
                var top1 = index[(gk + (s + 1) * stepK) * size + gj + (s + 1) * stepJ];
                var low0 = vertices.Count;
                vertices.Add(vertices[top0] + Vector3.down * SKIRT);
                normals.Add(outward);
                vertices.Add(vertices[top1] + Vector3.down * SKIRT);
                normals.Add(outward);
                var low1 = low0 + 1;
                triangles.Add(top0); triangles.Add(top1); triangles.Add(low1);
                triangles.Add(top0); triangles.Add(low1); triangles.Add(low0);
                triangles.Add(top0); triangles.Add(low1); triangles.Add(top1);
                triangles.Add(top0); triangles.Add(low0); triangles.Add(low1);
            }
        }

        // The pushed world position of mesh vertex (vj, vk) (0.5 m grid from the tile's min corner; may lie outside the
        // tile by one step, for normals), on the detailed field's own heights.
        private static Vector3 Pushed(float[] field, int side, int margin, int originX, int originZ, bool[] hole,
            float[] downX, float[] downZ, int vj, int vk, in CliffMeshSettings s)
        {
            float x = originX + vj / (float)SUB, z = originZ + vk / (float)SUB;
            var y = Base(field, side, margin, vj, vk);
            var weight = EdgeWeight(hole, vj, vk);
            if (weight <= 0f) return new Vector3(x, y, z);

            int fj = margin + Split(vj, out var tx), fk = margin + Split(vk, out var tz);
            var outX = Lerp2(downX, side, fj, fk, tx, tz);
            var outZ = Lerp2(downZ, side, fj, fk, tx, tz);
            var length = Mathf.Sqrt(outX * outX + outZ * outZ);
            if (length < 1e-6f) return new Vector3(x, y, z);

            // Rock bands: only some bands have a lip, and how far it stands out drifts along the face. Each lip is zero at
            // its band's edges, so a band can change strength without a step.
            var warp = (Noise(x / BAND_WARP_METRES, z / BAND_WARP_METRES, 61u) - 0.5f) * 2f * BAND_WARP * s.StrataBand;
            var u = (y + warp) / s.StrataBand;
            var band = Mathf.FloorToInt(u);
            var f = u - band;
            var lean = f < LIP_FRACTION ? f / LIP_FRACTION : (1f - f) / (1f - LIP_FRACTION);
            lean = lean * lean * (3f - 2f * lean);
            var strength = Smooth(LIP_SHOW_FROM, LIP_SHOW_FULL, Noise(x / LIP_DRIFT_METRES, z / LIP_DRIFT_METRES, 300u + (uint)band));
            var lip = s.LipDepth * (strength * lean - LIP_MEAN);

            // Broken blocks at two sizes: cracks (0 on the block edges) sink, block faces stand out.
            var fine = Mathf.Sqrt(Mathf.Clamp01(Cellular(x / s.FractureCell, y / s.FractureCell, z / s.FractureCell) / 0.6f));
            var coarseCell = s.FractureCell * COARSE_BLOCK_SCALE;
            var coarse = Mathf.Sqrt(Mathf.Clamp01(Cellular(x / coarseCell, y / coarseCell, z / coarseCell + 17.3f) / 0.6f));
            var blocks = s.FractureDepth * (fine - 0.5f + COARSE_BLOCK_SHARE * (coarse - 0.5f));

            var push = weight * (lip + blocks);
            return new Vector3(x + outX / length * push, y, z + outZ / length * push);
        }

        // 0 on the edge of the hole region, rising to 1 at BLEND metres inside it (smoothstep of the distance to the
        // nearest solid cell).
        private static float EdgeWeight(bool[] hole, int vj, int vk)
        {
            float px = vj / (float)SUB, pz = vk / (float)SUB;
            int cx = Mathf.FloorToInt(px), cz = Mathf.FloorToInt(pz);
            var nearest = BLEND;
            for (var dz = -BLEND_CELLS; dz <= BLEND_CELLS; dz++)
                for (var dx = -BLEND_CELLS; dx <= BLEND_CELLS; dx++)
                {
                    int hx = cx + dx + RING, hz = cz + dz + RING;
                    if (hole[hz * SPAN + hx]) continue;
                    float ex = Mathf.Max(0f, Mathf.Max(cx + dx - px, px - (cx + dx + 1)));
                    float ez = Mathf.Max(0f, Mathf.Max(cz + dz - pz, pz - (cz + dz + 1)));
                    nearest = Mathf.Min(nearest, Mathf.Sqrt(ex * ex + ez * ez));
                }
            var t = Mathf.Clamp01(nearest / BLEND);
            return t * t * (3f - 2f * t);
        }

        private static float Smooth(float from, float to, float value)
        {
            var t = Mathf.Clamp01((value - from) / (to - from));
            return t * t * (3f - 2f * t);
        }

        // Detailed height (world metres) at mesh vertex (vj, vk): bilinear between the 1 m samples.
        private static float Base(float[] field, int side, int margin, int vj, int vk)
        {
            int fj = margin + Split(vj, out var tx), fk = margin + Split(vk, out var tz);
            return Lerp2(field, side, fj, fk, tx, tz);
        }

        // The 1 m sample at or below vertex index v (which may be negative) and the fraction of the way to the next one.
        private static int Split(int v, out float t)
        {
            var whole = v >= 0 ? v / SUB : (v - SUB + 1) / SUB;
            t = (v - whole * SUB) / (float)SUB;
            return whole;
        }

        // The terrain's own normalised height at mesh vertex (vj, vk), bilinear between its samples (exact along cell edges,
        // where the terrain's triangles are linear too).
        private static float Rendered(float[,] rendered, int vj, int vk)
        {
            int j = Split(vj, out var tx), k = Split(vk, out var tz);
            int j1 = Math.Min(j + 1, CELLS), k1 = Math.Min(k + 1, CELLS);
            return Mathf.Lerp(Mathf.Lerp(rendered[k, j], rendered[k, j1], tx), Mathf.Lerp(rendered[k1, j], rendered[k1, j1], tx), tz);
        }

        private static float Lerp2(float[] values, int side, int j, int k, float tx, float tz)
        {
            var i = k * side + j;
            return Mathf.Lerp(Mathf.Lerp(values[i], values[i + 1], tx), Mathf.Lerp(values[i + side], values[i + side + 1], tx), tz);
        }

        // Mean over the (2 radius + 1) square around each sample, with the edge samples repeated outside the field. The same
        // samples are added in the same order wherever the tile sits.
        private static float[] BoxMean(float[] field, int side, int radius)
        {
            var rows = new float[side * side];
            for (var k = 0; k < side; k++)
                for (var j = 0; j < side; j++)
                {
                    var sum = 0f;
                    for (var d = -radius; d <= radius; d++) sum += field[k * side + Mathf.Clamp(j + d, 0, side - 1)];
                    rows[k * side + j] = sum;
                }
            var mean = new float[side * side];
            var area = (2 * radius + 1) * (2 * radius + 1);
            for (var k = 0; k < side; k++)
                for (var j = 0; j < side; j++)
                {
                    var sum = 0f;
                    for (var d = -radius; d <= radius; d++) sum += rows[Mathf.Clamp(k + d, 0, side - 1) * side + j];
                    mean[k * side + j] = sum / area;
                }
            return mean;
        }

        // 3D cellular noise: second-nearest minus nearest feature distance, in cell units (0 on block edges).
        private static float Cellular(float x, float y, float z)
        {
            int cx = Mathf.FloorToInt(x), cy = Mathf.FloorToInt(y), cz = Mathf.FloorToInt(z);
            float first = 9f, second = 9f;
            for (var c = -1; c <= 1; c++)
                for (var b = -1; b <= 1; b++)
                    for (var a = -1; a <= 1; a++)
                    {
                        int ix = cx + a, iy = cy + b, iz = cz + c;
                        var key = iz + iy * 7919;
                        float dx = x - (ix + Hash(ix, key, 71u)), dy = y - (iy + Hash(ix, key, 72u)), dz = z - (iz + Hash(ix, key, 73u));
                        var d = Mathf.Sqrt(dx * dx + dy * dy + dz * dz);
                        if (d < first) { second = first; first = d; }
                        else if (d < second) second = d;
                    }
            return second - first;
        }

        // Smooth value noise in 0..1 on a unit lattice.
        private static float Noise(float x, float z, uint seed)
        {
            var xi = Mathf.FloorToInt(x);
            var zi = Mathf.FloorToInt(z);
            float fx = x - xi, fz = z - zi;
            fx = fx * fx * fx * (fx * (fx * 6f - 15f) + 10f);
            fz = fz * fz * fz * (fz * (fz * 6f - 15f) + 10f);
            var a = Mathf.Lerp(Hash(xi, zi, seed), Hash(xi + 1, zi, seed), fx);
            var b = Mathf.Lerp(Hash(xi, zi + 1, seed), Hash(xi + 1, zi + 1, seed), fx);
            return Mathf.Lerp(a, b, fz);
        }

        private static float Hash(int x, int z, uint seed)
        {
            unchecked
            {
                var h = (uint)x * 374761393u + (uint)z * 668265263u + seed * 2246822519u;
                h = (h ^ (h >> 13)) * 1274126177u;
                h ^= h >> 16;
                return (h & 0xFFFFFFu) / 16777215f;
            }
        }
    }
}
