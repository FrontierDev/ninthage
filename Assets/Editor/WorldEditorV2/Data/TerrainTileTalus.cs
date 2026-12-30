using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// Talus for one exported tile: broken rocks (25-70 cm) baked into one mesh at export, along the foot of bare rock and
    /// on ledges under cliffs. They start from the same rock-foot band the Texturing rules paint as scree (TerrainRules.hlsl)
    /// and run out a few metres from it, never resting on ground steeper than about 45 degrees. The mesh is also the collision mesh, so players can't walk through
    /// them, and the server loads the same colliders from the chunk scene. Placement depends only on world position, the
    /// tile's final heights and its form map, so a re-export gives the same rocks.
    /// For drawing, the rocks are also split into SECTION-metre sections, each with a full mesh (LOD0) and an 8-triangle
    /// mesh (LOD1), so the export can give every section its own LODGroup: culled when off screen, simplified past a few
    /// tens of metres and faded out completely further away.
    /// </summary>
    internal static class TerrainTileTalus
    {
        internal const int VERSION = 2;
        internal const string MESH_NAME = "Talus";      // the collision mesh: every rock at full detail
        internal const int SECTION = 32;                // metres per draw section side
        internal const int SECTIONS = 256 / SECTION;    // sections per tile side
        internal const string SECTION_PREFIX = "Talus LOD";   // start of every section mesh name
        private const float LOD1_SCALE = 1.15f;         // the octahedron is grown to keep about the full rock's bulk
        private const int SIDE = 257;                   // heightmap and form map side
        private const float CELL = 0.6f;                // metres between candidate rocks
        private const int HOLE_CLEAR = 2;               // metres round a terrain hole (a cave's mouth) where no rock lies
        private const float MAX_CELL_SHARE = 0.45f;     // share of candidates kept where talus is full
        private const int MAX_ROCKS = 6000;             // per tile; past it the rest are dropped
        private const float SIZE_MIN = 0.25f, SIZE_MAX = 0.7f;   // metres across before stretch
        private const float SIZE_BIAS = 2f;             // power on the size random: higher = more small rocks
        private const float FLATTEN_MIN = 0.5f, FLATTEN_MAX = 0.85f;
        private const float BURIED_SHARE = 0.4f;        // share of each rock's height below the ground
        private const float MAX_TILT_DEGREES = 25f;
        private const float RADIUS_JITTER = 0.6f;       // corners pushed in and out by up to half this, for a fractured shape
        private const float BASE_FLATTEN_Y = -0.3f;     // unit-rock height below which the underside is flattened

        // The rock-foot band and ledge weights, matching NAEvaluateTerrainRules (TerrainRules.hlsl).
        private const float ROCKFOOT_DEGREES = 6f;
        private const float ROCKFOOT_OUT_FROM = 0.4f, ROCKFOOT_OUT_TO = 0.75f;
        private const float ROCKFOOT_SHARE = 0.85f;
        private const float FOOT_FROM = 0f, FOOT_FULL = 1.5f;    // metres of broad hollow
        private const float BROAD_RANGE = 6f;                    // TerrainTileForm.BROAD_RANGE
        private const float LEDGE_SHADE_FROM = 0.3f, LEDGE_SHADE_FULL = 0.55f;
        private const float LEDGE_SLOPE_FROM = 20f, LEDGE_SLOPE_TO = 30f;
        private const float TALUS_LEDGE = 0.6f;
        private const int SPREAD = 4;                   // metres fallen rock spreads out from the band, fading to nothing
        private const float STEEP_FROM = 40f, STEEP_NONE = 48f;  // degrees: no rocks resting on ground steeper than this

        private static readonly Vector3[] ICOSAHEDRON = BuildIcosahedron();
        private static readonly Vector3[] OCTAHEDRON =
        {
            new(1, 0, 0), new(-1, 0, 0), new(0, 1, 0), new(0, -1, 0), new(0, 0, 1), new(0, 0, -1)
        };
        // Outward-facing (Unity winding: cross(b - a, c - a) points out).
        private static readonly int[] OCTAHEDRON_FACES = { 2, 4, 0, 2, 0, 5, 2, 5, 1, 2, 1, 4, 3, 0, 4, 3, 5, 0, 3, 1, 5, 3, 4, 1 };
        private static readonly int[] FACES =
        {
            0, 11, 5, 0, 5, 1, 0, 1, 7, 0, 7, 10, 0, 10, 11, 1, 5, 9, 5, 11, 4, 11, 10, 2, 10, 7, 6, 7, 1, 8,
            3, 9, 4, 3, 4, 2, 3, 2, 6, 3, 6, 8, 3, 8, 9, 4, 9, 5, 2, 4, 11, 6, 2, 10, 8, 6, 7, 9, 8, 1
        };

        /// <summary>Vertex lists for one mesh, written to a Mesh with WriteTo.</summary>
        internal sealed class MeshData
        {
            private readonly List<Vector3> _vertices = new();
            private readonly List<Vector2> _centres = new();
            private readonly List<Vector2> _heights = new();
            private readonly List<int> _triangles = new();

            internal int VertexCount => _vertices.Count;

            internal void Add(Vector3 position, Vector2 centre, float aboveGround)
            {
                _triangles.Add(_vertices.Count);
                _vertices.Add(position);
                _centres.Add(centre);
                _heights.Add(new Vector2(aboveGround, 0f));
            }

            internal void WriteTo(Mesh mesh)
            {
                mesh.Clear();
                if (_vertices.Count == 0) return;
                mesh.indexFormat = _vertices.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16;
                mesh.SetVertices(_vertices);
                mesh.SetUVs(0, _centres);
                mesh.SetUVs(1, _heights);
                mesh.SetTriangles(_triangles, 0);
                mesh.RecalculateNormals();
                mesh.RecalculateBounds();
            }
        }

        /// <summary>One draw section: section (X, Z) covers terrain-local [X, X + 1) x [Z, Z + 1) times SECTION metres.</summary>
        internal sealed class Section
        {
            internal int X, Z;
            internal readonly MeshData Lod0 = new();
            internal readonly MeshData Lod1 = new();
        }

        // Whether a hole in the terrain lies within HOLE_CLEAR metres of a place (tile metres).
        private static bool NearHole(bool[,] solid, float lx, float lz)
        {
            int rows = solid.GetLength(0), columns = solid.GetLength(1);
            int x = Mathf.FloorToInt(lx), z = Mathf.FloorToInt(lz);
            for (var dz = -HOLE_CLEAR; dz <= HOLE_CLEAR; dz++)
                for (var dx = -HOLE_CLEAR; dx <= HOLE_CLEAR; dx++)
                {
                    int cx = x + dx, cz = z + dz;
                    if (cx >= 0 && cz >= 0 && cx < columns && cz < rows && !solid[cz, cx]) return true;
                }
            return false;
        }

        /// <summary>The section mesh names, as sub-assets of the TerrainData.</summary>
        internal static string Lod0Name(int x, int z) => $"{SECTION_PREFIX}0 {x} {z}";
        internal static string Lod1Name(int x, int z) => $"{SECTION_PREFIX}1 {x} {z}";

        /// <summary>
        /// Fills mesh (in the terrain object's local space) with the tile's talus. rendered is the tile's normalised
        /// 257 x 257 heights as the terrain stores them (row = Z) and heightRange its size Y; form is the tile's form map
        /// (TerrainTileForm); rockSlopeStart / rockSlopeFull are the Texturing rules' rock slope (degrees). originX/Z is the
        /// tile's min corner in world metres. Each vertex carries the rock's centre (terrain-local X, Z) in UV0 and its height
        /// above the ground in UV1.x, for the talus shader. sections receives the draw sections that hold rocks, in no order.
        /// solid, if given, is the tile's hole map (TerrainData.GetHoles, row = Z, false = hole): no rock lies within
        /// HOLE_CLEAR metres of a hole. Returns the rock count; the mesh is left empty when there are none.
        /// </summary>
        internal static int Build(float[,] rendered, float heightRange, byte[] form, float rockSlopeStart, float rockSlopeFull,
            int originX, int originZ, Mesh mesh, List<Section> sections, bool[,] solid = null)
        {
            sections.Clear();
            var all = new MeshData();
            var bySection = new Section[SECTIONS * SECTIONS];
            var rocks = 0;
            var talus = TalusField(rendered, heightRange, form, rockSlopeStart, rockSlopeFull);

            int c0x = Mathf.FloorToInt(originX / CELL) - 1, c0z = Mathf.FloorToInt(originZ / CELL) - 1;
            int c1x = Mathf.CeilToInt((originX + SIDE - 1) / CELL) + 1, c1z = Mathf.CeilToInt((originZ + SIDE - 1) / CELL) + 1;
            for (var cz = c0z; cz <= c1z && rocks < MAX_ROCKS; cz++)
                for (var cx = c0x; cx <= c1x && rocks < MAX_ROCKS; cx++)
                {
                    var seed = Hash((uint)cx * 0x9E3779B1u ^ Hash((uint)cz + 0x7F4A7C15u));
                    float wx = (cx + Mathf.Lerp(0.05f, 0.95f, Random01(seed, 1))) * CELL;
                    float wz = (cz + Mathf.Lerp(0.05f, 0.95f, Random01(seed, 2))) * CELL;
                    float lx = wx - originX, lz = wz - originZ;
                    if (lx < 0f || lz < 0f || lx >= SIDE - 1 || lz >= SIDE - 1) continue;   // each rock belongs to one tile
                    if (solid != null && NearHole(solid, lx, lz)) continue;                  // a cave's mouth opens here

                    var groundNormal = Normal(rendered, heightRange, lx, lz);
                    var slope = Mathf.Acos(Mathf.Clamp(groundNormal.y, -1f, 1f)) * Mathf.Rad2Deg;
                    var density = talus[Mathf.RoundToInt(lz) * SIDE + Mathf.RoundToInt(lx)] * (1f - Smooth(STEEP_FROM, STEEP_NONE, slope));
                    if (Random01(seed, 3) >= density * MAX_CELL_SHARE) continue;

                    var size = Mathf.Lerp(SIZE_MIN, SIZE_MAX, Mathf.Pow(Random01(seed, 4), SIZE_BIAS));
                    var stretch = new Vector3(Mathf.Lerp(0.8f, 1.25f, Random01(seed, 5)),
                        Mathf.Lerp(FLATTEN_MIN, FLATTEN_MAX, Random01(seed, 6)), Mathf.Lerp(0.8f, 1.25f, Random01(seed, 7)));
                    var scale = 0.5f * size * stretch;
                    var groundY = Height(rendered, heightRange, lx, lz);
                    var centre = new Vector3(lx, groundY, lz) + groundNormal * (scale.y * (1f - 2f * BURIED_SHARE));
                    var tiltAxis = Random01(seed, 9) * 360f;
                    var rotation = Quaternion.FromToRotation(Vector3.up, groundNormal)
                        * Quaternion.AngleAxis(Random01(seed, 10) * MAX_TILT_DEGREES, Quaternion.Euler(0f, tiltAxis, 0f) * Vector3.right)
                        * Quaternion.Euler(0f, Random01(seed, 8) * 360f, 0f);

                    // Unshared vertices per face, so each face keeps its own flat normal.
                    var corners = new Vector3[ICOSAHEDRON.Length];
                    for (var i = 0; i < corners.Length; i++)
                    {
                        var v = ICOSAHEDRON[i] * (1f + (Random01(seed, 20u + (uint)i) - 0.5f) * RADIUS_JITTER);
                        if (v.y < BASE_FLATTEN_Y) v.y = Mathf.Lerp(v.y, BASE_FLATTEN_Y, 0.8f);
                        corners[i] = rotation * Vector3.Scale(v, scale) + centre;
                    }
                    int sx = Mathf.Min((int)(lx / SECTION), SECTIONS - 1), sz = Mathf.Min((int)(lz / SECTION), SECTIONS - 1);
                    var section = bySection[sz * SECTIONS + sx];
                    if (section == null)
                    {
                        bySection[sz * SECTIONS + sx] = section = new Section { X = sx, Z = sz };
                        sections.Add(section);
                    }
                    var ground = new Vector3(lx, groundY, lz);
                    var centreXZ = new Vector2(lx, lz);
                    for (var f = 0; f < FACES.Length; f++)
                    {
                        var p = corners[FACES[f]];
                        var above = Vector3.Dot(p - ground, groundNormal);
                        all.Add(p, centreXZ, above);
                        section.Lod0.Add(p, centreXZ, above);
                    }
                    // LOD1: an octahedron with the same size, stretch and rotation, its corners jittered like the full rock's.
                    for (var f = 0; f < OCTAHEDRON_FACES.Length; f++)
                    {
                        var i = OCTAHEDRON_FACES[f];
                        var v = OCTAHEDRON[i] * (LOD1_SCALE * (1f + (Random01(seed, 40u + (uint)i) - 0.5f) * RADIUS_JITTER));
                        if (v.y < BASE_FLATTEN_Y) v.y = Mathf.Lerp(v.y, BASE_FLATTEN_Y, 0.8f);
                        var p = rotation * Vector3.Scale(v, scale) + centre;
                        section.Lod1.Add(p, centreXZ, Vector3.Dot(p - ground, groundNormal));
                    }
                    rocks++;
                }

            all.WriteTo(mesh);
            return rocks;
        }

        // Talus density (0..1) at every heightmap sample: the rock-foot band and ledge weights, then spread SPREAD metres
        // around (fading with distance), as fallen rock runs out from the foot.
        private static float[] TalusField(float[,] rendered, float heightRange, byte[] form, float rockSlopeStart, float rockSlopeFull)
        {
            var source = new float[SIDE * SIDE];
            for (var k = 0; k < SIDE; k++)
                for (var j = 0; j < SIDE; j++)
                {
                    var normal = Normal(rendered, heightRange, j, k);
                    var slope = Mathf.Acos(Mathf.Clamp(normal.y, -1f, 1f)) * Mathf.Rad2Deg;
                    var texel = (k * SIDE + j) * 4;
                    var broad = (form[texel + 1] / 255f - 0.5f) * 2f * BROAD_RANGE;
                    var sky = form[texel + 2] / 255f;
                    var rock = Smooth(rockSlopeStart, rockSlopeFull, slope);
                    var foot = Smooth(FOOT_FROM, FOOT_FULL, -broad);
                    var band = ROCKFOOT_SHARE * Mathf.Max(Smooth(rockSlopeStart - ROCKFOOT_DEGREES, rockSlopeStart, slope), rock)
                        * (1f - Smooth(ROCKFOOT_OUT_FROM, ROCKFOOT_OUT_TO, rock)) * foot;
                    var ledge = Smooth(LEDGE_SHADE_FROM, LEDGE_SHADE_FULL, 1f - sky) * (1f - Smooth(LEDGE_SLOPE_FROM, LEDGE_SLOPE_TO, slope));
                    source[k * SIDE + j] = Mathf.Clamp01(Mathf.Max(band, TALUS_LEDGE * ledge));
                }

            var spread = new float[SIDE * SIDE];
            for (var k = 0; k < SIDE; k++)
                for (var j = 0; j < SIDE; j++)
                {
                    var best = 0f;
                    for (var dk = -SPREAD; dk <= SPREAD; dk++)
                        for (var dj = -SPREAD; dj <= SPREAD; dj++)
                        {
                            int sj = j + dj, sk = k + dk;
                            if (sj < 0 || sk < 0 || sj >= SIDE || sk >= SIDE) continue;
                            var fade = 1f - Mathf.Sqrt(dj * dj + dk * dk) / (SPREAD + 1f);
                            if (fade > 0f) best = Mathf.Max(best, source[sk * SIDE + sj] * fade);
                        }
                    spread[k * SIDE + j] = best;
                }
            return spread;
        }

        // The ground normal at a terrain-local point, from heights 0.5 m either side.
        private static Vector3 Normal(float[,] rendered, float heightRange, float lx, float lz)
        {
            var dx = Height(rendered, heightRange, lx + 0.5f, lz) - Height(rendered, heightRange, lx - 0.5f, lz);
            var dz = Height(rendered, heightRange, lx, lz + 0.5f) - Height(rendered, heightRange, lx, lz - 0.5f);
            return new Vector3(-dx, 1f, -dz).normalized;
        }

        // Terrain-local height (metres) at a terrain-local point, bilinear like the terrain's own surface along cell edges.
        private static float Height(float[,] rendered, float heightRange, float lx, float lz)
        {
            lx = Mathf.Clamp(lx, 0f, SIDE - 1);
            lz = Mathf.Clamp(lz, 0f, SIDE - 1);
            int j = Mathf.Min((int)lx, SIDE - 2), k = Mathf.Min((int)lz, SIDE - 2);
            float tx = lx - j, tz = lz - k;
            var a = Mathf.Lerp(rendered[k, j], rendered[k, j + 1], tx);
            var b = Mathf.Lerp(rendered[k + 1, j], rendered[k + 1, j + 1], tx);
            return Mathf.Lerp(a, b, tz) * heightRange;
        }

        private static Vector3[] BuildIcosahedron()
        {
            var g = (1f + Mathf.Sqrt(5f)) * 0.5f;
            var corners = new[]
            {
                new Vector3(-1, g, 0), new Vector3(1, g, 0), new Vector3(-1, -g, 0), new Vector3(1, -g, 0),
                new Vector3(0, -1, g), new Vector3(0, 1, g), new Vector3(0, -1, -g), new Vector3(0, 1, -g),
                new Vector3(g, 0, -1), new Vector3(g, 0, 1), new Vector3(-g, 0, -1), new Vector3(-g, 0, 1)
            };
            for (var i = 0; i < corners.Length; i++) corners[i] = corners[i].normalized;
            return corners;
        }

        private static float Smooth(float from, float to, float value)
        {
            var t = Mathf.Clamp01((value - from) / (to - from));
            return t * t * (3f - 2f * t);
        }

        private static uint Hash(uint x)
        {
            x ^= x >> 16;
            x *= 0x7FEB352Du;
            x ^= x >> 15;
            x *= 0x846CA68Bu;
            x ^= x >> 16;
            return x;
        }

        private static float Random01(uint seed, uint salt) => (Hash(seed + salt) >> 8) * (1f / 16777216f);
    }
}
