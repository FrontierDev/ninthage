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
        internal bool Fine;                     // 0.5 m render mesh instead of 1 m
        internal float Slope;                   // degrees: ground at least this steep becomes a cliff mesh
        internal float Relief;                  // metres the buttresses stand out from the hollows between them
        internal float ReliefSize;              // metres across the large buttresses; the smaller ones are half that

        internal static CliffMeshSettings Default => new()
        {
            Enabled = true, Fine = false, Slope = 50f, Relief = 2.5f, ReliefSize = 24f
        };

        internal static CliffMeshSettings Load()
        {
            var d = Default;
            return new CliffMeshSettings
            {
                Enabled = EditorPrefs.GetBool(KEY + "Enabled", d.Enabled),
                Fine = EditorPrefs.GetBool(KEY + "Fine", d.Fine),
                Slope = EditorPrefs.GetFloat(KEY + "Slope", d.Slope),
                Relief = EditorPrefs.GetFloat(KEY + "Relief", d.Relief),
                ReliefSize = EditorPrefs.GetFloat(KEY + "ReliefSize", d.ReliefSize)
            };
        }

        internal void Save()
        {
            EditorPrefs.SetBool(KEY + "Enabled", Enabled);
            EditorPrefs.SetBool(KEY + "Fine", Fine);
            EditorPrefs.SetFloat(KEY + "Slope", Slope);
            EditorPrefs.SetFloat(KEY + "Relief", Relief);
            EditorPrefs.SetFloat(KEY + "ReliefSize", ReliefSize);
        }

        /// <summary>Adds every value that changes the output to a tile's source hash.</summary>
        internal void AppendTo(IncrementalHash sha)
        {
            sha.AppendData(BitConverter.GetBytes(TerrainTileCliffs.VERSION));
            sha.AppendData(BitConverter.GetBytes(Enabled));
            sha.AppendData(BitConverter.GetBytes(Fine));
            foreach (var value in new[] { Slope, Relief, ReliefSize })
                sha.AppendData(BitConverter.GetBytes(value));
        }
    }

    /// <summary>
    /// Procedural cliff shells for one exported tile. Every 1 m terrain cell whose four corners are on ground at least Slope
    /// steep is covered by a rock mesh (cell regions narrower than about 5 m are dropped). The terrain stays whole
    /// underneath: the mesh starts on the terrain's own heights and only ever moves outward, horizontally down the fall line,
    /// by STANDOFF plus broad buttresses and the hollows between them. The mesh holds only shapes far larger than the drop
    /// across one of its cells (up to 4 m on the steepest faces), so nothing is sampled too coarsely down a face; beds, chips
    /// and cracks are drawn by the Cliff Array shader. Wherever the mesh is
    /// simplified or culled at distance, the terrain shows instead of the sky. The detail fades in over BLEND metres from
    /// the region edge, and at the edge itself the mesh tucks TUCK metres inside the terrain, so the rock emerges from the
    /// ground along a ragged line instead of standing off it with a step; the skirt stays hidden inside the terrain. The 1 m mesh is also the
    /// collision mesh; with Fine, a separate 1 m collision mesh is built. Everything depends only on world position and the detailed field within REACH metres, so
    /// neighbouring tiles agree at their shared edges when they were built from the same ground. They need not have been (an
    /// export, an Apply of terrain edits and an Apply of roads each pass a slightly different field), and Unity simplifies each
    /// tile's mesh on its own at a distance, so a tile never relies on its neighbour's mesh: it closes its own edge with a skirt,
    /// and keeps the terrain along that edge.
    /// </summary>
    internal static class TerrainTileCliffs
    {
        internal const int VERSION = 7;
        internal const int REACH = 14;                  // metres of exact detailed heights needed around the tile: RING, the
                                                        // opening (2 OPEN_RADIUS), SLOPE_RADIUS and one for the slope, all used
        internal const string MESH_NAME = "Cliffs", COLLISION_NAME = "CliffCollision";
        private const int CELLS = 256;                  // terrain cells per tile side
        private const int SUB = 2;                      // mesh vertices per metre
        private const int GRID = CELLS * SUB + 1;       // mesh vertex grid side (513)
        private const int SLOPE_RADIUS = 4;             // box radius (m) of the heights the slope and push direction use
        private const float BLEND = 4f;                 // metres over which the detail fades in from the region edge. The rock
                                                        // leaves the ground about half of this in: far enough from the edge's
                                                        // 1 m cell steps that the line it leaves along is smooth (see TUCK_RISE)
        private const int BLEND_CELLS = 4;              // cells searched for the region edge (>= BLEND)
        private const int RING = BLEND_CELLS + 1;       // cells classified around the tile, for edges, skirts and normals
        private const int OPEN_RADIUS = 2;              // cells: covered regions must hold a (2 r + 1) square somewhere
        private const int SPAN = CELLS + 2 * RING;
        private const int HOLE_MARGIN = RING;           // cells of mesh kept between a cut-away cell and the edge of the covered
                                                        // region; RING is as far past the tile as the covered map reaches
        private const int HOLE_EDGE = 3;                // cells along the tile's own edges that are never cut away: the neighbour's
                                                        // mesh may meet this one a little apart, and the terrain then closes the gap
        private const int MESH_LODS = 4;                // levels of detail Unity may make of the mesh (0 = the full mesh only). With
                                                        // no limit it went down to about 64 indices for the whole tile
        private const float RELIEF_LEAST_METRES = 16f;  // the smallest ReliefSize used: its half-size shapes (8 m) still span two cells' drop
        private const float RELIEF_SMALL_SHARE = 0.3f;  // share of Relief taken by the half-size buttresses
        private const float RELIEF_FROM = 0.3f;         // the large buttress noise below this is a hollow (no push),
        private const float RELIEF_FULL = 0.75f;        // above this a buttress front (full push)
        private const float RELIEF_SQUASH = 0.6f;       // buttresses are this much taller than wide: noise height scale
        private const float STANDOFF = 0.25f;           // metres the whole mesh stands out from the terrain
        private const float SKIRT = 1f;                 // metres the skirt reaches below the terrain at the region edge
        private const float TUCK = 0.3f;                // metres the region edge sits inside the terrain (horizontally, uphill)
        private const float TUCK_RISE = 0.85f;          // edge weight (about 3 m in) by which the mesh is out at STANDOFF. It
                                                        // crosses the terrain at 0.55 of this, about 1.9 m in. The region's edge
                                                        // runs along 1 m cells, so the line at a fixed distance in from it is a
                                                        // chain of arcs around the steps' corners, and those only join up into a
                                                        // smooth line once the distance passes half the corners' spacing (0.7 m on
                                                        // a diagonal). At 0.7 m in, where the rock used to emerge, they barely
                                                        // touched, and on a steep face each one stood metres tall: the sawtooth.
        private const float EMERGE_RAGGED = 0.2f;       // metres of noise on the tuck, so the line where rock leaves the ground wanders
        private const float EMERGE_NOISE_METRES = 1.5f; // size of that noise
        private const float CALM = 4f;                  // metres from a cave mouth's opening over which the buttresses come back,
                                                        // so the rock round a mouth lies at the standoff, close over the land

        /// <summary>
        /// Builds the cliff meshes for one tile. field is the side x side detailed field (world metres), with tile sample
        /// (0, 0) at field sample (margin, margin) and at world (originX, originZ); it must be exact within REACH metres of the
        /// tile; wet, laid out like it, marks samples to keep free of cliffs, or is null. rendered is the tile's normalised 257 x 257 heights as the terrain stores them (row = Z) and heightRange its
        /// size Y; the meshes take their heights from them. mesh (1 m, or 0.5 m when Fine; normals, skirts, LODs) and collision
        /// (1 m, only when Fine) are cleared and filled in the terrain object's local space. solid, a CELLS x CELLS array
        /// (row = Z) for the terrain's holes, is filled: false only where the terrain is cut away under the mesh. Returns
        /// false, with both meshes empty and the whole terrain solid, when the tile has no cliff cells. caveCut, when given, is a
        /// CELLS x CELLS array (row = Z) of the cells cave mouths cut in the terrain (CaveHoles.Cut): the mesh leaves out exactly
        /// those cells, so it ends where the terrain does and the cave's own mesh carries on. opening, when given, is the distance at
        /// a world place to the open air of the cave mouths walked in through a face (CaveHoles.Opening): the buttresses calm down
        /// round it.
        /// </summary>
        internal static bool Build(float[] field, bool[] wet, int side, int margin, int originX, int originZ, float[,] rendered,
            float heightRange, in CliffMeshSettings s, Mesh mesh, Mesh collision, bool[,] solid, bool[,] caveCut = null,
            Func<Vector3, float> opening = null)
        {
            mesh.Clear();
            collision.Clear();
            for (var k = 0; k < CELLS; k++)
                for (var j = 0; j < CELLS; j++)
                    solid[k, j] = true;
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
                    cliff[i] = length >= limit && (wet == null || !wet[i]);
                    if (length > 1e-6f)
                    {
                        downX[i] = -gx / length;
                        downZ[i] = -gz / length;
                    }
                }

            // 2. Covered cells over the tile plus RING around it (outside cells only decide edges, skirts and normals): cliff
            // cells (all four corners steep) after a morphological opening, so specks and slivers stay plain terrain.
            const int WIDE = SPAN + 4 * OPEN_RADIUS;
            const int WIDE_RING = RING + 2 * OPEN_RADIUS;
            var raw = new bool[WIDE * WIDE];
            for (var ck = 0; ck < WIDE; ck++)
                for (var cj = 0; cj < WIDE; cj++)
                {
                    int fj = margin + cj - WIDE_RING, fk = margin + ck - WIDE_RING, i = fk * side + fj;
                    raw[ck * WIDE + cj] = cliff[i] && cliff[i + 1] && cliff[i + side] && cliff[i + side + 1];
                }
            const int CORE = SPAN + 2 * OPEN_RADIUS;
            var core = new bool[CORE * CORE];
            for (var ck = 0; ck < CORE; ck++)
                for (var cj = 0; cj < CORE; cj++)
                    core[ck * CORE + cj] = All(raw, WIDE, cj + OPEN_RADIUS, ck + OPEN_RADIUS, OPEN_RADIUS);
            var covered = new bool[SPAN * SPAN];
            var any = false;
            for (var ck = 0; ck < SPAN; ck++)
                for (var cj = 0; cj < SPAN; cj++)
                {
                    var c = Any(core, CORE, cj + OPEN_RADIUS, ck + OPEN_RADIUS, OPEN_RADIUS);
                    covered[ck * SPAN + cj] = c;
                    if (c && ck >= RING && ck < RING + CELLS && cj >= RING && cj < RING + CELLS) any = true;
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
                    cache[c] = Pushed(field, side, margin, originX, originZ, covered, downX, downZ, vj, vk, settings, opening);
                    cached[c] = true;
                }
                return cache[c];
            }

            // 4. The render mesh with normals and skirts; with Fine, also a 1 m collision mesh (otherwise collision stays
            // empty and the 1 m render mesh collides, its skirts hidden inside the terrain).
            Surface(mesh, covered, rendered, heightRange, originX, originZ, At, s.Fine ? 1 : SUB, true, caveCut);
            MeshLodUtility.GenerateMeshLods(mesh, MESH_LODS);
            if (s.Fine) Surface(collision, covered, rendered, heightRange, originX, originZ, At, SUB, false, caveCut);

            // 5. The terrain under the mesh is cut away, so that it is not drawn or shaded behind the rock: every covered cell
            // at least HOLE_MARGIN cells inside the covered region, that every level of detail of the mesh covers (a coarser
            // level pulls the border in and can pinch a narrow crest away, and the sky showed through the hole there), and that
            // is not within HOLE_EDGE cells of the tile's edge.
            var under = Under(mesh);
            for (var ck = 0; ck < CELLS; ck++)
                for (var cj = 0; cj < CELLS; cj++)
                {
                    var inner = ck >= HOLE_EDGE && ck < CELLS - HOLE_EDGE && cj >= HOLE_EDGE && cj < CELLS - HOLE_EDGE;
                    solid[ck, cj] = !(inner && under[ck * CELLS + cj] && All(covered, SPAN, cj + RING, ck + RING, HOLE_MARGIN));
                }
            return true;
        }

        // Which tile cells every level of detail of the mesh covers seen from above, CELLS x CELLS (row = Z): all nine of a
        // cell's points at 0.5 m lie inside one of the level's triangles. Reads the whole index buffer, which holds every level.
        // When a level's range cannot be read, no cell counts as covered and the terrain stays whole, with a warning.
        private static bool[] Under(Mesh mesh)
        {
            const int POINTS = 2 * CELLS + 1;
            var under = new bool[CELLS * CELLS];
            int[] indices;
            int subStart, subCount, baseVertex;
            using (var data = Mesh.AcquireReadOnlyMeshData(mesh))
            {
                var meshData = data[0];
                if (meshData.indexFormat == IndexFormat.UInt32) indices = meshData.GetIndexData<int>().ToArray();
                else
                {
                    var shorts = meshData.GetIndexData<ushort>();
                    indices = new int[shorts.Length];
                    for (var i = 0; i < indices.Length; i++) indices[i] = shorts[i];
                }
                var sub = meshData.GetSubMesh(0);
                subStart = sub.indexStart;
                subCount = sub.indexCount;
                baseVertex = sub.baseVertex;
            }
            var ranges = new List<Vector2Int>();
            foreach (var level in mesh.GetLods(0)) ranges.Add(new Vector2Int(subStart + (int)level.indexStart, (int)level.indexCount));
            if (ranges.Count == 0) ranges.Add(new Vector2Int(subStart, subCount));

            for (var i = 0; i < under.Length; i++) under[i] = true;
            var vertices = mesh.vertices;
            var inside = new bool[POINTS * POINTS];
            foreach (var range in ranges)
            {
                if (range.x < 0 || range.x + range.y > indices.Length)
                {
                    Debug.LogWarning($"Cliff mesh: a level of detail lies outside the index buffer ({range.x} + {range.y} > {indices.Length}); the terrain under the mesh is left whole.");
                    return new bool[CELLS * CELLS];
                }
                Array.Clear(inside, 0, inside.Length);
                for (var t = range.x; t + 2 < range.x + range.y; t += 3)
                    Mark(inside, POINTS, vertices[indices[t] + baseVertex], vertices[indices[t + 1] + baseVertex], vertices[indices[t + 2] + baseVertex]);
                for (var ck = 0; ck < CELLS; ck++)
                    for (var cj = 0; cj < CELLS; cj++)
                    {
                        var c = ck * CELLS + cj;
                        for (var b = 0; b <= 2 && under[c]; b++)
                            for (var a = 0; a <= 2 && under[c]; a++)
                                under[c] = inside[(2 * ck + b) * POINTS + 2 * cj + a];
                    }
            }
            return under;
        }

        // Sets every point of the 0.5 m grid (tile metres times two) that lies inside the triangle seen from above. Triangles
        // seen edge-on from above set none.
        private static void Mark(bool[] inside, int points, Vector3 a, Vector3 b, Vector3 c)
        {
            var area = (b.x - a.x) * (c.z - a.z) - (c.x - a.x) * (b.z - a.z);
            if (Mathf.Abs(area) < 1e-6f) return;
            int j0 = Mathf.Max(0, Mathf.CeilToInt(2f * Mathf.Min(a.x, Mathf.Min(b.x, c.x)))), j1 = Mathf.Min(points - 1, Mathf.FloorToInt(2f * Mathf.Max(a.x, Mathf.Max(b.x, c.x))));
            int k0 = Mathf.Max(0, Mathf.CeilToInt(2f * Mathf.Min(a.z, Mathf.Min(b.z, c.z)))), k1 = Mathf.Min(points - 1, Mathf.FloorToInt(2f * Mathf.Max(a.z, Mathf.Max(b.z, c.z))));
            const float SLACK = -1e-4f;
            for (var k = k0; k <= k1; k++)
                for (var j = j0; j <= j1; j++)
                {
                    float px = 0.5f * j, pz = 0.5f * k;
                    var w0 = ((b.x - px) * (c.z - pz) - (c.x - px) * (b.z - pz)) / area;   // share of a: the area of p, b, c
                    var w1 = ((px - a.x) * (c.z - a.z) - (c.x - a.x) * (pz - a.z)) / area; // share of b: the area of a, p, c
                    if (w0 >= SLACK && w1 >= SLACK && 1f - w0 - w1 >= SLACK) inside[k * points + j] = true;
                }
        }

        // Fills mesh from every covered tile cell on the vertex grid every step (1 = 0.5 m, SUB = 1 m): positions pushed out
        // horizontally but with the terrain's own heights, two triangles per quad, clockwise seen from above like the
        // terrain's. With detail, also normals from the pushed neighbours and a skirt along every region edge. Cells caves cut
        // in the terrain get no quads.
        private static void Surface(Mesh mesh, bool[] covered, float[,] rendered, float heightRange,
            int originX, int originZ, Func<int, int, Vector3> at, int step, bool detail, bool[,] caveCut)
        {
            var size = (GRID - 1) / step + 1;
            var quads = SUB / step;
            var index = new int[size * size];
            for (var i = 0; i < index.Length; i++) index[i] = -1;
            var vertices = new List<Vector3>();
            var normals = new List<Vector3>();
            var bases = new List<Vector3>();   // the unpushed terrain point under each grid vertex, for skirts
            for (var ck = 0; ck < CELLS; ck++)
                for (var cj = 0; cj < CELLS; cj++)
                {
                    if (!covered[(ck + RING) * SPAN + cj + RING]) continue;
                    for (var b = 0; b <= quads; b++)
                        for (var a = 0; a <= quads; a++)
                        {
                            int gj = cj * quads + a, gk = ck * quads + b, v = gk * size + gj;
                            if (index[v] >= 0) continue;
                            index[v] = vertices.Count;
                            int vj = gj * step, vk = gk * step;
                            var p = at(vj, vk);
                            var y = Rendered(rendered, vj, vk) * heightRange;
                            vertices.Add(new Vector3(p.x - originX, y, p.z - originZ));
                            bases.Add(new Vector3(vj / (float)SUB, y, vk / (float)SUB));
                            if (detail) normals.Add(Vector3.Normalize(Vector3.Cross(at(vj, vk + 1) - at(vj, vk - 1), at(vj + 1, vk) - at(vj - 1, vk))));
                        }
                }

            var triangles = new List<int>();
            for (var ck = 0; ck < CELLS; ck++)
                for (var cj = 0; cj < CELLS; cj++)
                {
                    if (!covered[(ck + RING) * SPAN + cj + RING] || caveCut != null && caveCut[ck, cj]) continue;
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
                        int hk = ck + RING, hj = cj + RING;
                        if (!covered[hk * SPAN + hj]) continue;
                        // Along the tile's own edge too, whatever this tile thinks is beyond it: where the neighbour's mesh
                        // meets this one exactly the skirt is hidden inside the rock, and where it does not, the skirt closes
                        // the gap down to the ground instead of leaving a slot through the face.
                        if (cj == 0 || !covered[hk * SPAN + hj - 1]) AddSkirt(vertices, normals, triangles, bases, index, size, cj * quads, ck * quads, 0, 1, quads, Vector3.left);
                        if (cj == CELLS - 1 || !covered[hk * SPAN + hj + 1]) AddSkirt(vertices, normals, triangles, bases, index, size, (cj + 1) * quads, ck * quads, 0, 1, quads, Vector3.right);
                        if (ck == 0 || !covered[(hk - 1) * SPAN + hj]) AddSkirt(vertices, normals, triangles, bases, index, size, cj * quads, ck * quads, 1, 0, quads, Vector3.back);
                        if (ck == CELLS - 1 || !covered[(hk + 1) * SPAN + hj]) AddSkirt(vertices, normals, triangles, bases, index, size, cj * quads, (ck + 1) * quads, 1, 0, quads, Vector3.forward);
                    }

            mesh.indexFormat = vertices.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            mesh.SetVertices(vertices);
            if (detail) mesh.SetNormals(normals);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateBounds();
        }

        // One cell side of segments grid points starting at (gj, gk) along (stepJ, stepK): each segment gets two vertices on
        // the unpushed terrain points SKIRT metres down, closing the standoff, and four triangles (both windings).
        private static void AddSkirt(List<Vector3> vertices, List<Vector3> normals, List<int> triangles, List<Vector3> bases,
            int[] index, int size, int gj, int gk, int stepJ, int stepK, int segments, Vector3 outward)
        {
            for (var s = 0; s < segments; s++)
            {
                var top0 = index[(gk + s * stepK) * size + gj + s * stepJ];
                var top1 = index[(gk + (s + 1) * stepK) * size + gj + (s + 1) * stepJ];
                var low0 = vertices.Count;
                vertices.Add(bases[top0] + Vector3.down * SKIRT);
                normals.Add(outward);
                vertices.Add(bases[top1] + Vector3.down * SKIRT);
                normals.Add(outward);
                var low1 = low0 + 1;
                triangles.Add(top0); triangles.Add(top1); triangles.Add(low1);
                triangles.Add(top0); triangles.Add(low1); triangles.Add(low0);
                triangles.Add(top0); triangles.Add(low1); triangles.Add(top1);
                triangles.Add(top0); triangles.Add(low0); triangles.Add(low1);
            }
        }

        // Whether every cell within radius (Chebyshev) of (cj, ck) is set, or any is.
        private static bool All(bool[] cells, int span, int cj, int ck, int radius)
        {
            for (var dk = -radius; dk <= radius; dk++)
                for (var dj = -radius; dj <= radius; dj++)
                    if (!cells[(ck + dk) * span + cj + dj]) return false;
            return true;
        }

        private static bool Any(bool[] cells, int span, int cj, int ck, int radius)
        {
            for (var dk = -radius; dk <= radius; dk++)
                for (var dj = -radius; dj <= radius; dj++)
                    if (cells[(ck + dk) * span + cj + dj]) return true;
            return false;
        }

        // The pushed world position of mesh vertex (vj, vk) (0.5 m grid from the tile's min corner; may lie outside the
        // tile by one step, for normals), on the detailed field's own heights.
        private static Vector3 Pushed(float[] field, int side, int margin, int originX, int originZ, bool[] covered,
            float[] downX, float[] downZ, int vj, int vk, in CliffMeshSettings s, Func<Vector3, float> opening)
        {
            float x = originX + vj / (float)SUB, z = originZ + vk / (float)SUB;
            var y = Base(field, side, margin, vj, vk);
            var weight = EdgeWeight(covered, vj, vk);

            int fj = margin + Split(vj, out var tx), fk = margin + Split(vk, out var tz);
            var outX = Lerp2(downX, side, fj, fk, tx, tz);
            var outZ = Lerp2(downZ, side, fj, fk, tx, tz);
            var length = Mathf.Sqrt(outX * outX + outZ * outZ);
            if (length < 1e-6f) return new Vector3(x, y, z);

            // Buttresses and the hollows between them: two sizes of smooth 3D noise, the large one with steep sides. Both are far
            // larger than the drop across one mesh cell, so the faces between vertices follow them. Every term is zero or more,
            // so the mesh never sinks into the terrain.
            var size = Mathf.Max(s.ReliefSize, RELIEF_LEAST_METRES);
            var large = Smooth(RELIEF_FROM, RELIEF_FULL, Noise3(x / size, y * RELIEF_SQUASH / size, z / size, 61u));
            var small = Noise3(2f * x / size, 2f * y * RELIEF_SQUASH / size, 2f * z / size, 62u);
            var shape = s.Relief * ((1f - RELIEF_SMALL_SHARE) * large + RELIEF_SMALL_SHARE * small);
            if (opening != null) shape *= Smooth(0f, CALM, opening(new Vector3(x, y, z)));   // calm round a cave mouth

            // At the region edge the mesh sits inside the terrain and rises out to the standoff about 1 m in, so there is
            // no step for the sun to cast a shadow line under; the noise makes the emergence line wander.
            var settle = Mathf.Lerp(-TUCK, STANDOFF, Mathf.Clamp01(weight / TUCK_RISE))
                + (Noise(x / EMERGE_NOISE_METRES, z / EMERGE_NOISE_METRES, 911u) - 0.5f) * 2f * EMERGE_RAGGED * (1f - weight);
            var push = settle + weight * shape;
            return new Vector3(x + outX / length * push, y, z + outZ / length * push);
        }

        // 0 on the edge of the covered region, rising to 1 at BLEND metres inside it (smoothstep of the distance to the
        // nearest uncovered cell).
        private static float EdgeWeight(bool[] covered, int vj, int vk)
        {
            float px = vj / (float)SUB, pz = vk / (float)SUB;
            int cx = Mathf.FloorToInt(px), cz = Mathf.FloorToInt(pz);
            var nearest = BLEND;
            for (var dz = -BLEND_CELLS; dz <= BLEND_CELLS; dz++)
                for (var dx = -BLEND_CELLS; dx <= BLEND_CELLS; dx++)
                {
                    int hx = cx + dx + RING, hz = cz + dz + RING;
                    if (covered[hz * SPAN + hx]) continue;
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

        // Smooth value noise in 0..1 on a unit 3D lattice.
        private static float Noise3(float x, float y, float z, uint seed)
        {
            int xi = Mathf.FloorToInt(x), yi = Mathf.FloorToInt(y), zi = Mathf.FloorToInt(z);
            float fx = Fade(x - xi), fy = Fade(y - yi), fz = Fade(z - zi);
            float Corner(int a, int b, int c) => Hash(xi + a, unchecked((zi + c) + (yi + b) * 7919), seed);
            var low = Mathf.Lerp(Mathf.Lerp(Corner(0, 0, 0), Corner(1, 0, 0), fx), Mathf.Lerp(Corner(0, 0, 1), Corner(1, 0, 1), fx), fz);
            var high = Mathf.Lerp(Mathf.Lerp(Corner(0, 1, 0), Corner(1, 1, 0), fx), Mathf.Lerp(Corner(0, 1, 1), Corner(1, 1, 1), fx), fz);
            return Mathf.Lerp(low, high, fy);
        }

        private static float Fade(float t) => t * t * t * (t * (t * 6f - 15f) + 10f);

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
