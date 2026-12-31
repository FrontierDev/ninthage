using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Client.Rendering
{
    /// <summary>
    /// Builds one tile's talus from its TerrainTalusData when the tile loads: the collision mesh (every rock at full detail,
    /// on the MeshCollider of the Talus object, so players and the server stand on the rocks) and, outside batch mode, a full
    /// mesh (LOD0) and an 8-triangle mesh (LOD1) for each 32 m draw section, set on the section MeshFilters the export made.
    /// The meshes are never saved, so neither the scene nor the build stores them. In Play Mode the geometry is built and the
    /// collision mesh cooked on a background thread; in Edit Mode it is built at once. A rock is stored as its placement cell
    /// only: its seed and place in the cell come from the cell, and the ground under it from the heights of the Terrain this
    /// object sits under (its parent), so the Editor, every client and the server build the same rocks.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    public sealed class TerrainTalusRocks : MonoBehaviour
    {
        public const int ROCK_BYTES = 4;
        public const float CELL = 0.6f;                 // metres between candidate rocks (one rock at most per cell)
        public const int SECTION = 32;                  // metres per draw section side
        public const int SECTIONS = 256 / SECTION;      // sections per tile side

        private const float LOD1_SCALE = 1.15f;         // the octahedron is grown to keep about the full rock's bulk
        private const float SIZE_MIN = 0.25f, SIZE_MAX = 0.7f;   // metres across before stretch
        private const float SIZE_BIAS = 2f;             // power on the size random: higher = more small rocks
        private const float FLATTEN_MIN = 0.5f, FLATTEN_MAX = 0.85f;
        private const float BURIED_SHARE = 0.4f;        // share of each rock's height below the ground
        private const float MAX_TILT_DEGREES = 25f;
        private const float RADIUS_JITTER = 0.6f;       // corners pushed in and out by up to half this, for a fractured shape
        private const float BASE_FLATTEN_Y = -0.3f;     // unit-rock height below which the underside is flattened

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

        [SerializeField] private TerrainTalusData _data;
        [SerializeField] private MeshFilter[] _lod0 = Array.Empty<MeshFilter>();   // by sz * SECTIONS + sx; null where a section has no rocks
        [SerializeField] private MeshFilter[] _lod1 = Array.Empty<MeshFilter>();
        [SerializeField] private MeshCollider _collider;

        private readonly List<Mesh> _meshes = new();
        private int _generation;

        /// <summary>Flat-shaded triangles for one mesh: unshared vertices, each face with its own normal.</summary>
        public sealed class MeshParts
        {
            internal readonly List<Vector3> Vertices = new();
            internal readonly List<Vector3> Normals = new();
            internal readonly List<Vector2> Centres = new();
            internal readonly List<Vector2> Heights = new();

            internal void AddFace(Vector3 a, Vector3 b, Vector3 c, Vector2 centre, Vector3 ground, Vector3 groundNormal)
            {
                var normal = Vector3.Cross(b - a, c - a).normalized;
                Add(a, normal, centre, ground, groundNormal);
                Add(b, normal, centre, ground, groundNormal);
                Add(c, normal, centre, ground, groundNormal);
            }

            private void Add(Vector3 position, Vector3 normal, Vector2 centre, Vector3 ground, Vector3 groundNormal)
            {
                Vertices.Add(position);
                Normals.Add(normal);
                Centres.Add(centre);
                Heights.Add(new Vector2(Vector3.Dot(position - ground, groundNormal), 0f));
            }
        }

        /// <summary>One draw section's meshes.</summary>
        public sealed class SectionParts
        {
            public readonly MeshParts Lod0 = new();
            public readonly MeshParts Lod1 = new();
        }

        /// <summary>A tile's talus geometry: the collision mesh (shared corners per rock) and the draw sections (null where empty).</summary>
        public sealed class Geometry
        {
            public readonly List<Vector3> CollisionVertices = new();
            public readonly List<int> CollisionTriangles = new();
            public readonly SectionParts[] Sections = new SectionParts[SECTIONS * SECTIONS];
        }

#if UNITY_EDITOR
        /// <summary>Sets the rocks, the section filters (by sz * SECTIONS + sx) and the collider, and builds at once.</summary>
        public void EditorAssign(TerrainTalusData data, MeshFilter[] lod0, MeshFilter[] lod1, MeshCollider meshCollider)
        {
            _data = data;
            _lod0 = lod0;
            _lod1 = lod1;
            _collider = meshCollider;
            _generation++;
            Release();
            BuildNow();
        }
#endif

        private void OnEnable()
        {
            if (Application.isPlaying) BuildAsync();
            else BuildNow();
        }

        private void OnDisable()
        {
            _generation++;
            Release();
        }

        // The heights and height range of the Terrain this object sits under, or null without one.
        private float[,] Heights(out float heightRange)
        {
            heightRange = 0f;
            var parent = transform.parent;
            if (parent == null || !parent.TryGetComponent<Terrain>(out var terrain) || terrain.terrainData == null) return null;
            var terrainData = terrain.terrainData;
            heightRange = terrainData.size.y;
            var side = terrainData.heightmapResolution;
            return terrainData.GetHeights(0, 0, side, side);
        }

        private void BuildNow()
        {
            if (_data == null || _data.Count == 0) return;
            var heights = Heights(out var heightRange);
            if (heights == null) return;
            var collision = Apply(Generate(_data.Rocks, _data.OriginX, _data.OriginZ, heights, heightRange, true));
            if (_collider == null) return;
            _meshes.Add(collision);
            _collider.sharedMesh = null;
            _collider.sharedMesh = collision;
        }

        private async void BuildAsync()
        {
            var generation = ++_generation;
            if (_data == null || _data.Count == 0) return;
            var rocks = _data.Rocks;
            int originX = _data.OriginX, originZ = _data.OriginZ;
            var heights = Heights(out var heightRange);
            if (heights == null) return;
            var render = !Application.isBatchMode;

            await Awaitable.BackgroundThreadAsync();
            var geometry = Generate(rocks, originX, originZ, heights, heightRange, render);
            await Awaitable.MainThreadAsync();
            if (generation != _generation) return;
            var collision = Apply(geometry);
            if (_collider == null)
            {
                DestroyMesh(collision);
                return;
            }

            var meshID = collision.GetInstanceID();
            var cookingOptions = _collider.cookingOptions;
            await Awaitable.BackgroundThreadAsync();
            Physics.BakeMesh(meshID, false, cookingOptions);
            await Awaitable.MainThreadAsync();
            if (generation != _generation)
            {
                DestroyMesh(collision);
                return;
            }
            _meshes.Add(collision);
            _collider.sharedMesh = collision;
        }

        // Puts the draw meshes on the section filters (they join _meshes) and returns the collision mesh, which the caller owns.
        private Mesh Apply(Geometry geometry)
        {
            for (var i = 0; i < geometry.Sections.Length; i++)
            {
                var section = geometry.Sections[i];
                if (section == null) continue;
                if (i < _lod0.Length && _lod0[i] != null)
                {
                    var near = ToMesh(section.Lod0, "Talus LOD0");
                    _meshes.Add(near);
                    _lod0[i].sharedMesh = near;
                }
                if (i < _lod1.Length && _lod1[i] != null)
                {
                    var far = ToMesh(section.Lod1, "Talus LOD1");
                    _meshes.Add(far);
                    _lod1[i].sharedMesh = far;
                }
            }
            var collision = new Mesh { name = "Talus", hideFlags = HideFlags.DontSave };
            collision.indexFormat = geometry.CollisionVertices.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            collision.SetVertices(geometry.CollisionVertices);
            collision.SetTriangles(geometry.CollisionTriangles, 0);
            collision.RecalculateBounds();
            return collision;
        }

        private void Release()
        {
            foreach (var mesh in _meshes) DestroyMesh(mesh);
            _meshes.Clear();
        }

        private static void DestroyMesh(Mesh mesh)
        {
            if (mesh == null) return;
            if (Application.isPlaying) Destroy(mesh);
            else DestroyImmediate(mesh);
        }

        /// <summary>A never-saved mesh from one section's parts, with the rock centre in UV0 and the height above ground in UV1.x.</summary>
        public static Mesh ToMesh(MeshParts parts, string name)
        {
            var mesh = new Mesh { name = name, hideFlags = HideFlags.DontSave };
            mesh.indexFormat = parts.Vertices.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            var triangles = new int[parts.Vertices.Count];
            for (var i = 0; i < triangles.Length; i++) triangles[i] = i;
            mesh.SetVertices(parts.Vertices);
            mesh.SetNormals(parts.Normals);
            mesh.SetUVs(0, parts.Centres);
            mesh.SetUVs(1, parts.Heights);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        /// <summary>The first placement cell (column or row) a tile with this min corner (world metres) stores rocks from.</summary>
        public static int FirstCell(int origin) => Mathf.FloorToInt(origin / CELL) - 1;

        /// <summary>The seed of the placement cell at world column cx, row cz.</summary>
        public static uint CellSeed(int cx, int cz) => Hash((uint)cx * 0x9E3779B1u ^ Hash((uint)cz + 0x7F4A7C15u));

        /// <summary>Where in its cell a rock with this seed lies, in terrain-local metres of the tile with min corner origin.</summary>
        public static float CellPlace(int cell, uint seed, uint salt, int origin) =>
            (cell + Mathf.Lerp(0.05f, 0.95f, Random01(seed, salt))) * CELL - origin;

        /// <summary>Terrain-local height (metres) at a terrain-local point, bilinear like the terrain's own surface along cell edges.
        /// heights are normalised as the terrain stores them (row = Z), heightRange its size Y.</summary>
        public static float GroundHeight(float[,] heights, float heightRange, float lx, float lz)
        {
            var side = heights.GetLength(0);
            lx = Mathf.Clamp(lx, 0f, side - 1);
            lz = Mathf.Clamp(lz, 0f, side - 1);
            int j = Mathf.Min((int)lx, side - 2), k = Mathf.Min((int)lz, side - 2);
            float tx = lx - j, tz = lz - k;
            var a = Mathf.Lerp(heights[k, j], heights[k, j + 1], tx);
            var b = Mathf.Lerp(heights[k + 1, j], heights[k + 1, j + 1], tx);
            return Mathf.Lerp(a, b, tz) * heightRange;
        }

        /// <summary>The ground normal at a terrain-local point, from heights 0.5 m either side.</summary>
        public static Vector3 GroundNormal(float[,] heights, float heightRange, float lx, float lz)
        {
            var dx = GroundHeight(heights, heightRange, lx + 0.5f, lz) - GroundHeight(heights, heightRange, lx - 0.5f, lz);
            var dz = GroundHeight(heights, heightRange, lx, lz + 0.5f) - GroundHeight(heights, heightRange, lx, lz - 0.5f);
            return new Vector3(-dx, 1f, -dz).normalized;
        }

        /// <summary>
        /// The geometry of every rock in rocks (TerrainTalusData layout: cells counted from FirstCell of originX / originZ) on
        /// the ground given by heights (normalised, row = Z) and heightRange. Without render only the collision mesh is filled.
        /// Uses no Unity object, so it may run on any thread.
        /// </summary>
        public static Geometry Generate(byte[] rocks, int originX, int originZ, float[,] heights, float heightRange, bool render)
        {
            var geometry = new Geometry();
            var corners = new Vector3[ICOSAHEDRON.Length];
            var lowCorners = new Vector3[OCTAHEDRON.Length];
            int c0x = FirstCell(originX), c0z = FirstCell(originZ);
            for (var offset = 0; offset + ROCK_BYTES <= rocks.Length; offset += ROCK_BYTES)
            {
                int cx = c0x + BitConverter.ToUInt16(rocks, offset), cz = c0z + BitConverter.ToUInt16(rocks, offset + 2);
                var seed = CellSeed(cx, cz);
                float lx = CellPlace(cx, seed, 1, originX), lz = CellPlace(cz, seed, 2, originZ);
                var ground = new Vector3(lx, GroundHeight(heights, heightRange, lx, lz), lz);
                var groundNormal = GroundNormal(heights, heightRange, lx, lz);

                var size = Mathf.Lerp(SIZE_MIN, SIZE_MAX, Mathf.Pow(Random01(seed, 4), SIZE_BIAS));
                var stretch = new Vector3(Mathf.Lerp(0.8f, 1.25f, Random01(seed, 5)),
                    Mathf.Lerp(FLATTEN_MIN, FLATTEN_MAX, Random01(seed, 6)), Mathf.Lerp(0.8f, 1.25f, Random01(seed, 7)));
                var scale = 0.5f * size * stretch;
                var centre = ground + groundNormal * (scale.y * (1f - 2f * BURIED_SHARE));
                var tiltAxis = Random01(seed, 9) * 360f;
                var rotation = Quaternion.FromToRotation(Vector3.up, groundNormal)
                    * Quaternion.AngleAxis(Random01(seed, 10) * MAX_TILT_DEGREES, Quaternion.Euler(0f, tiltAxis, 0f) * Vector3.right)
                    * Quaternion.Euler(0f, Random01(seed, 8) * 360f, 0f);

                for (var i = 0; i < corners.Length; i++)
                {
                    var v = ICOSAHEDRON[i] * (1f + (Random01(seed, 20u + (uint)i) - 0.5f) * RADIUS_JITTER);
                    if (v.y < BASE_FLATTEN_Y) v.y = Mathf.Lerp(v.y, BASE_FLATTEN_Y, 0.8f);
                    corners[i] = rotation * Vector3.Scale(v, scale) + centre;
                }
                var first = geometry.CollisionVertices.Count;
                geometry.CollisionVertices.AddRange(corners);
                foreach (var corner in FACES) geometry.CollisionTriangles.Add(first + corner);
                if (!render) continue;

                int sx = Mathf.Clamp((int)(ground.x / SECTION), 0, SECTIONS - 1), sz = Mathf.Clamp((int)(ground.z / SECTION), 0, SECTIONS - 1);
                var section = geometry.Sections[sz * SECTIONS + sx] ??= new SectionParts();
                var centreXZ = new Vector2(ground.x, ground.z);
                for (var f = 0; f < FACES.Length; f += 3)
                    section.Lod0.AddFace(corners[FACES[f]], corners[FACES[f + 1]], corners[FACES[f + 2]], centreXZ, ground, groundNormal);
                // LOD1: an octahedron with the same size, stretch and rotation, its corners jittered like the full rock's.
                for (var i = 0; i < lowCorners.Length; i++)
                {
                    var v = OCTAHEDRON[i] * (LOD1_SCALE * (1f + (Random01(seed, 40u + (uint)i) - 0.5f) * RADIUS_JITTER));
                    if (v.y < BASE_FLATTEN_Y) v.y = Mathf.Lerp(v.y, BASE_FLATTEN_Y, 0.8f);
                    lowCorners[i] = rotation * Vector3.Scale(v, scale) + centre;
                }
                for (var f = 0; f < OCTAHEDRON_FACES.Length; f += 3)
                    section.Lod1.AddFace(lowCorners[OCTAHEDRON_FACES[f]], lowCorners[OCTAHEDRON_FACES[f + 1]], lowCorners[OCTAHEDRON_FACES[f + 2]], centreXZ, ground, groundNormal);
            }
            return geometry;
        }

        public static uint Hash(uint x)
        {
            x ^= x >> 16;
            x *= 0x7FEB352Du;
            x ^= x >> 15;
            x *= 0x846CA68Bu;
            x ^= x >> 16;
            return x;
        }

        public static float Random01(uint seed, uint salt) => (Hash(seed + salt) >> 8) * (1f / 16777216f);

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
    }
}
