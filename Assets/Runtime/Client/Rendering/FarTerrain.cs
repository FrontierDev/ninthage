using System;
using System.Collections.Generic;
using Game.Shared.Components;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.Rendering;
using UnityEngine.ResourceManagement.AsyncOperations;

namespace Game.Client.Rendering
{
    /// <summary>
    /// Draws the terrain beyond the loaded chunk scenes, out to about 49 km, from the far height pyramid FarTerrainBake writes
    /// (World_Far Addressables group). Each of the LEVELS levels keeps a 512 x 512 height texture centred on the camera
    /// (4 m cells to 512 m cells, so 2 km to 262 km across), filled from the about 3 x 3 tiles of that level it covers and
    /// refilled when the camera has moved RECENTRE_CELLS cells, and a 512 x 512 BC1 colour texture filled block for block
    /// from the colour tiles beside them (one texel per cell). Two horizon textures (levels 3 and 5, 16 km and 65 km
    /// across) hold, per cell, the horizon angle in 16 directions for the far mountain shadows. A quadtree of 32 x 32-cell patches is chosen each frame (a
    /// patch of level L splits while the camera is within RANGE_CELLS of the next level's cells) and drawn in one call with
    /// one shared grid mesh; the shader morphs each vertex toward the next two coarser levels with distance, so levels meet
    /// without cracks or popping. Where a chunk scene is loaded the far ground sinks out of sight under the real terrain.
    /// Client only: nothing is made in batch mode.
    /// </summary>
    public sealed class FarTerrain : MonoBehaviour
    {
        private const string INDEX_ADDRESS = "FarTerrain/Index";           // FarTerrainBake.INDEX_ADDRESS
        private const string MATERIAL_ADDRESS = "FarTerrain/Material";     // FarTerrainBake.MATERIAL_ADDRESS
        private const string TILE_ADDRESS = "FarTerrain/H_{0}_{1}_{2}";    // FarTerrainBake.TILE_ADDRESS
        private const string COLOUR_ADDRESS = "FarTerrain/C_{0}_{1}_{2}";  // FarTerrainBake.COLOUR_ADDRESS
        private const string HORIZON_ADDRESS = "FarTerrain/S_{0}_{1}_{2}"; // FarTerrainBake.HORIZON_ADDRESS
        private const int TILE_MAGIC = 0x54524146, INDEX_MAGIC = 0x58444946, HORIZON_MAGIC = 0x524F4846, VERSION = 4;   // FarTerrainBake
        private static readonly int[] HORIZON_LEVELS = { 3, 5 };                 // FarTerrainBake.HORIZON_LEVELS
        private const int HORIZON_SLICES = 4;                                    // 16 directions, 4 per RGBA slice
        private const int HORIZON_TILE_BYTES = HORIZON_SLICES * TILE_CELLS * TILE_CELLS * 4;
        private const int HEADER_BYTES = 5 * sizeof(int);
        public const int LEVELS = 8;
        public const int BASE_CELL_METRES = 4;
        public const int TILE_CELLS = 256;
        public const int SAMPLES = TILE_CELLS + 1;
        public const float WORLD_OFFSET = -128f;        // every far grid (and chunk edge) lies on WORLD_OFFSET + n * cell
        public const int TEXTURE = 512;                 // height texture side per level
        public const int GRID = 32;                     // patch cells per side
        public const float RANGE_CELLS = 96f;           // a level reaches this many of its own cells from the camera; must match the shader
        private const float RECENTRE_CELLS = 48f;       // a level's texture is refilled when the camera is this many cells off its centre
        private const float FAR_CLIP = 60000f;
        private const int CHUNK_METRES = 256;
        private const int HOLE_WINDOW = 2 * TerrainRing.MOST_REACH + 3;   // chunks per side of the loaded-chunk mask round the camera's chunk (11)
        private const int HOLE_WORDS = 8;               // the mask in floats of 16 bits each (exact), at least HOLE_WINDOW^2 bits
        private const int MAX_PATCHES = 4096;
        private const int BLOCK = 4;                    // BC1 block side: texture origins and copies are whole blocks
        private static readonly Color SEA_COLOUR = new(0.15f, 0.24f, 0.28f);   // sRGB; FarTerrainBake.SEA_COLOUR

        private static readonly int HEIGHTS_ID = Shader.PropertyToID("_FarHeights");
        private static readonly int COLOURS_ID = Shader.PropertyToID("_FarColours");
        private static readonly int HORIZON_ID = Shader.PropertyToID("_FarHorizon");
        private static readonly int HORIZON_LEVEL_ID = Shader.PropertyToID("_FarHorizonLevel");
        private static readonly int LEVEL_ID = Shader.PropertyToID("_FarLevel");
        private static readonly int PATCHES_ID = Shader.PropertyToID("_FarPatches");
        private static readonly int HEIGHT_ID = Shader.PropertyToID("_FarHeight");
        private static readonly int CAMERA_ID = Shader.PropertyToID("_FarCamera");
        private static readonly int HOLE_ID = Shader.PropertyToID("_FarHole");
        private static readonly int HOLE_BITS_ID = Shader.PropertyToID("_FarHoleBits");
        private readonly float[] _holeBits = new float[HOLE_WORDS];
        private readonly int[] _holeWords = new int[HOLE_WORDS];
        private static readonly int WORLD_OFFSET_ID = Shader.PropertyToID("_NAWorldOffset");   // ClientPositionManager's floating origin

        private sealed class Level
        {
            public bool Ready;                  // the texture slice holds Origin
            public Vector2Int Origin;           // global sample of texel (0, 0)
            public Vector2Int Wanted;           // the origin being loaded
            public bool Loading;
            public readonly ushort[] Texels = new ushort[TEXTURE * TEXTURE];
        }

        private readonly Level[] _levels = new Level[LEVELS];
        private readonly Level[] _horizonLevels = new Level[2];   // their Texels are unused
        private readonly Dictionary<(int, int, int), byte[]> _horizonTiles = new();
        private readonly Dictionary<(int, int, int), AsyncOperationHandle<TextAsset>> _horizonLoads = new();
        private readonly byte[] _horizonTexels = new byte[TEXTURE * TEXTURE * 4];
        private readonly Vector4[] _horizonVectors = new Vector4[2];
        private readonly HashSet<(int, int)>[] _present = new HashSet<(int, int)>[LEVELS];
        private readonly Dictionary<(int, int, int), ushort[]> _tiles = new();
        private readonly Dictionary<(int, int, int), AsyncOperationHandle<TextAsset>> _loads = new();
        private readonly Dictionary<(int, int, int), AsyncOperationHandle<Texture2D>> _colourTiles = new();   // held until evicted
        private readonly List<Vector4> _patches = new();
        private readonly Vector4[] _levelVectors = new Vector4[LEVELS];
        private readonly Plane[] _planes = new Plane[6];
        private MaterialPropertyBlock _properties;
        private AsyncOperationHandle<TextAsset> _indexHandle;
        private AsyncOperationHandle<Material> _materialHandle;
        private Material _material;
        private Mesh _mesh;
        private Texture2DArray _heights;
        private Texture2DArray _colours;
        private Texture2D _staging;
        private Texture2D _seaColour;
        private Texture2DArray _horizon;
        private Texture2D _horizonStaging;
        private GraphicsBuffer _patchBuffer;
        private float _heightMin, _heightRange, _seaLevel;
        private ushort _sea;
        private RectInt _dataTiles;             // level 0 tiles that hold data
        private bool _started, _failed;
        private Vector3 _origin;                // world position of the render origin (the floating origin), this frame
        private readonly Vector4[] _sharedLevels = new Vector4[LEVELS];
        private readonly Vector4[] _sharedHorizons = new Vector4[2];

        /// <summary>The far terrain now drawing, or null. FarObjects stands its objects on its ground.</summary>
        public static FarTerrain Current { get; private set; }

        /// <summary>
        /// Sets on another block what the far terrain shader reads for the ground and the horizon (_FarHeights, _FarLevel,
        /// _FarHeight, _FarHorizon, _FarHorizonLevel), as they stand now. False until the far terrain has started.
        /// </summary>
        public bool Share(MaterialPropertyBlock block)
        {
            if (!_started) return false;
            for (var level = 0; level < LEVELS; level++)
            {
                var cell = Cell(level);
                var origin = _levels[level].Origin;
                _sharedLevels[level] = new Vector4(origin.x * cell + WORLD_OFFSET, origin.y * cell + WORLD_OFFSET, 1f / cell, cell);
            }
            for (var h = 0; h < _horizonLevels.Length; h++)
            {
                var cell = Cell(HORIZON_LEVELS[h]);
                var state = _horizonLevels[h];
                _sharedHorizons[h] = new Vector4(state.Origin.x * cell + WORLD_OFFSET, state.Origin.y * cell + WORLD_OFFSET, 1f / cell, state.Ready ? 1f : 0f);
            }
            block.SetTexture(HEIGHTS_ID, _heights);
            block.SetVectorArray(LEVEL_ID, _sharedLevels);
            block.SetVector(HEIGHT_ID, new Vector4(_heightMin, _heightRange, _seaLevel, 0f));
            block.SetTexture(HORIZON_ID, _horizon);
            block.SetVectorArray(HORIZON_LEVEL_ID, _sharedHorizons);
            return true;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            if (Application.isBatchMode) return;
            var host = new GameObject("Far Terrain");
            DontDestroyOnLoad(host);
            host.AddComponent<FarTerrain>();
        }

        private void Start()
        {
            Current = this;
            for (var level = 0; level < LEVELS; level++)
            {
                _levels[level] = new Level();
                _present[level] = new HashSet<(int, int)>();
            }
            for (var h = 0; h < _horizonLevels.Length; h++) _horizonLevels[h] = new Level();
            _indexHandle = Addressables.LoadAssetAsync<TextAsset>(INDEX_ADDRESS);
            _materialHandle = Addressables.LoadAssetAsync<Material>(MATERIAL_ADDRESS);
        }

        private void OnDestroy()
        {
            if (Current == this) Current = null;
            foreach (var handle in _loads.Values)
                if (handle.IsValid()) Addressables.Release(handle);
            _loads.Clear();
            foreach (var handle in _horizonLoads.Values)
                if (handle.IsValid()) Addressables.Release(handle);
            _horizonLoads.Clear();
            foreach (var handle in _colourTiles.Values)
                if (handle.IsValid()) Addressables.Release(handle);
            _colourTiles.Clear();
            if (_indexHandle.IsValid()) Addressables.Release(_indexHandle);
            if (_materialHandle.IsValid()) Addressables.Release(_materialHandle);
            _patchBuffer?.Release();
            if (_mesh != null) Destroy(_mesh);
            if (_heights != null) Destroy(_heights);
            if (_colours != null) Destroy(_colours);
            if (_staging != null) Destroy(_staging);
            if (_seaColour != null) Destroy(_seaColour);
            if (_horizon != null) Destroy(_horizon);
            if (_horizonStaging != null) Destroy(_horizonStaging);
        }

        private void Update()
        {
            if (_failed) return;
            if (!_started && !TryStart()) return;
            var camera = Camera.main;
            if (camera == null) return;
            if (camera.farClipPlane < FAR_CLIP) camera.farClipPlane = FAR_CLIP;

            // Everything here is in world metres; the client draws relative to a floating origin, so the camera's world place
            // is its position plus _NAWorldOffset, and the shader takes the offset off again to draw.
            var position = camera.transform.position;
            _origin = Shader.GetGlobalVector(WORLD_OFFSET_ID);
            var eye = new Vector2(position.x + _origin.x, position.z + _origin.z);
            UpdateTiles();
            var filled = false;
            for (var level = 0; level < LEVELS; level++) filled |= UpdateLevel(level, eye, !filled);
            for (var h = 0; h < _horizonLevels.Length; h++) filled |= UpdateHorizon(h, eye, !filled);

            _patches.Clear();
            GeometryUtility.CalculateFrustumPlanes(camera, _planes);
            int top = LEVELS - 1, size = PatchMetres(top);
            var reach = Range(top);
            float minX = _dataTiles.xMin * TileMetres(0) + WORLD_OFFSET, maxX = _dataTiles.xMax * TileMetres(0) + WORLD_OFFSET;
            float minZ = _dataTiles.yMin * TileMetres(0) + WORLD_OFFSET, maxZ = _dataTiles.yMax * TileMetres(0) + WORLD_OFFSET;
            int x0 = Mathf.FloorToInt((Mathf.Max(minX, eye.x - reach) - WORLD_OFFSET) / size), x1 = Mathf.FloorToInt((Mathf.Min(maxX, eye.x + reach) - WORLD_OFFSET) / size);
            int z0 = Mathf.FloorToInt((Mathf.Max(minZ, eye.y - reach) - WORLD_OFFSET) / size), z1 = Mathf.FloorToInt((Mathf.Min(maxZ, eye.y + reach) - WORLD_OFFSET) / size);
            for (var nz = z0; nz <= z1; nz++)
                for (var nx = x0; nx <= x1; nx++)
                    if (Distance(eye, top, nx, nz) < reach) Select(top, nx, nz, eye);
            if (_patches.Count == 0) return;

            if (_patchBuffer == null || _patchBuffer.count < _patches.Count)
            {
                _patchBuffer?.Release();
                _patchBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.Min(MAX_PATCHES, Mathf.NextPowerOfTwo(_patches.Count)), 16);
            }
            var count = Mathf.Min(_patches.Count, _patchBuffer.count);
            _patchBuffer.SetData(_patches, 0, 0, count);

            for (var level = 0; level < LEVELS; level++)
            {
                var cell = Cell(level);
                var origin = _levels[level].Origin;
                _levelVectors[level] = new Vector4(origin.x * cell + WORLD_OFFSET, origin.y * cell + WORLD_OFFSET, 1f / cell, cell);
            }
            _properties.SetTexture(HEIGHTS_ID, _heights);
            _properties.SetTexture(COLOURS_ID, _colours);
            for (var h = 0; h < _horizonLevels.Length; h++)
            {
                var cell = Cell(HORIZON_LEVELS[h]);
                var state = _horizonLevels[h];
                _horizonVectors[h] = new Vector4(state.Origin.x * cell + WORLD_OFFSET, state.Origin.y * cell + WORLD_OFFSET, 1f / cell, state.Ready ? 1f : 0f);
            }
            _properties.SetTexture(HORIZON_ID, _horizon);
            _properties.SetVectorArray(HORIZON_LEVEL_ID, _horizonVectors);
            _properties.SetVectorArray(LEVEL_ID, _levelVectors);
            _properties.SetBuffer(PATCHES_ID, _patchBuffer);
            _properties.SetVector(HEIGHT_ID, new Vector4(_heightMin, _heightRange, _seaLevel, 0f));
            _properties.SetVector(CAMERA_ID, new Vector4(eye.x, position.y + _origin.y, eye.y, 0f));
            SetHole(eye);

            var parameters = new RenderParams(_material)
            {
                worldBounds = new Bounds(position, new Vector3(2f * FAR_CLIP, 2f * Mathf.Max(_heightRange, 1000f) + 2f * Mathf.Abs(position.y), 2f * FAR_CLIP)),
                shadowCastingMode = ShadowCastingMode.Off,
                receiveShadows = false,
                matProps = _properties,
                layer = gameObject.layer
            };
            Graphics.RenderMeshPrimitives(parameters, _mesh, 0, count);
        }

        public static float Cell(int level) => BASE_CELL_METRES << level;
        public static int TileMetres(int level) => (BASE_CELL_METRES << level) * TILE_CELLS;
        public static int PatchMetres(int level) => (BASE_CELL_METRES << level) * GRID;
        public static float Range(int level) => RANGE_CELLS * Cell(level);

        // Reads the index and makes the textures, mesh and buffers once the index and the material have loaded.
        private bool TryStart()
        {
            if (!_indexHandle.IsDone || !_materialHandle.IsDone) return false;
            if (_indexHandle.Status != AsyncOperationStatus.Succeeded || _materialHandle.Status != AsyncOperationStatus.Succeeded
                || !ReadIndex(_indexHandle.Result.bytes))
            {
                Debug.LogWarning("[FarTerrain] No far terrain: bake it with Window > Terrain Far > Bake Far Heights and build Addressables.");
                _failed = true;
                return false;
            }
            Addressables.Release(_indexHandle);
            _material = _materialHandle.Result;
            _heights = new Texture2DArray(TEXTURE, TEXTURE, LEVELS, TextureFormat.R16, false, true)
            {
                name = "Far Terrain Heights",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.DontSave
            };
            _heights.Apply(false, true);
            _colours = new Texture2DArray(TEXTURE, TEXTURE, LEVELS, TextureFormat.DXT1, false, false)
            {
                name = "Far Terrain Colours",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.DontSave
            };
            _colours.Apply(false, true);
            _seaColour = SolidBlocks(SEA_COLOUR);
            _horizon = new Texture2DArray(TEXTURE, TEXTURE, _horizonLevels.Length * HORIZON_SLICES, TextureFormat.RGBA32, false, true)
            {
                name = "Far Terrain Horizons",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.DontSave
            };
            _horizon.Apply(false, true);
            _horizonStaging = new Texture2D(TEXTURE, TEXTURE, TextureFormat.RGBA32, false, true) { hideFlags = HideFlags.DontSave };
            _staging = new Texture2D(TEXTURE, TEXTURE, TextureFormat.R16, false, true) { hideFlags = HideFlags.DontSave };
            _mesh = BuildMesh();
            _properties = new MaterialPropertyBlock();
            _started = true;
            return true;
        }

        private bool ReadIndex(byte[] bytes)
        {
            if (bytes.Length < 24 || BitConverter.ToInt32(bytes, 0) != INDEX_MAGIC || BitConverter.ToInt32(bytes, 4) != VERSION) return false;
            _heightMin = BitConverter.ToSingle(bytes, 8);
            _heightRange = BitConverter.ToSingle(bytes, 12);
            _seaLevel = BitConverter.ToSingle(bytes, 16);
            if (BitConverter.ToInt32(bytes, 20) != LEVELS) return false;
            _sea = (ushort)Mathf.Clamp(Mathf.RoundToInt((_seaLevel - _heightMin) / _heightRange * ushort.MaxValue), 0, ushort.MaxValue);
            var offset = 24;
            int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
            for (var level = 0; level < LEVELS; level++)
            {
                var count = BitConverter.ToInt32(bytes, offset);
                offset += 4;
                for (var i = 0; i < count; i++, offset += 8)
                {
                    int x = BitConverter.ToInt32(bytes, offset), y = BitConverter.ToInt32(bytes, offset + 4);
                    _present[level].Add((x, y));
                    if (level != 0) continue;
                    minX = Mathf.Min(minX, x);
                    minY = Mathf.Min(minY, y);
                    maxX = Mathf.Max(maxX, x);
                    maxY = Mathf.Max(maxY, y);
                }
            }
            if (minX > maxX) return false;
            _dataTiles = new RectInt(minX, minY, maxX - minX + 1, maxY - minY + 1);
            return true;
        }

        // A TILE_CELLS square BC1 texture of one colour, copied where a level's texture covers a tile that has no file.
        private static Texture2D SolidBlocks(Color colour)
        {
            var r = (ushort)Mathf.RoundToInt(Mathf.Clamp01(colour.r) * 31f);
            var g = (ushort)Mathf.RoundToInt(Mathf.Clamp01(colour.g) * 63f);
            var b = (ushort)Mathf.RoundToInt(Mathf.Clamp01(colour.b) * 31f);
            var packed = (ushort)((r << 11) | (g << 5) | b);
            var blocks = new byte[TILE_CELLS / BLOCK * (TILE_CELLS / BLOCK) * 8];
            for (var i = 0; i < blocks.Length; i += 8)
            {
                // Both end colours the same and every index 0: the whole block is that colour.
                blocks[i] = blocks[i + 2] = (byte)(packed & 0xFF);
                blocks[i + 1] = blocks[i + 3] = (byte)(packed >> 8);
            }
            var texture = new Texture2D(TILE_CELLS, TILE_CELLS, TextureFormat.DXT1, false, false) { hideFlags = HideFlags.DontSave };
            texture.SetPixelData(blocks, 0);
            texture.Apply(false, true);
            return texture;
        }

        // One GRID x GRID patch: vertex (i, 0, j) for grid corner (i, j); the shader places and shapes it.
        private static Mesh BuildMesh()
        {
            var vertices = new Vector3[(GRID + 1) * (GRID + 1)];
            for (var j = 0; j <= GRID; j++)
                for (var i = 0; i <= GRID; i++)
                    vertices[j * (GRID + 1) + i] = new Vector3(i, 0f, j);
            var indices = new int[GRID * GRID * 6];
            var n = 0;
            for (var j = 0; j < GRID; j++)
                for (var i = 0; i < GRID; i++)
                {
                    int a = j * (GRID + 1) + i, b = a + 1, c = a + GRID + 1, d = c + 1;
                    // Alternate the diagonal so the grid has no direction.
                    if (((i + j) & 1) == 0)
                    {
                        indices[n++] = a; indices[n++] = c; indices[n++] = d;
                        indices[n++] = a; indices[n++] = d; indices[n++] = b;
                    }
                    else
                    {
                        indices[n++] = a; indices[n++] = c; indices[n++] = b;
                        indices[n++] = b; indices[n++] = c; indices[n++] = d;
                    }
                }
            var mesh = new Mesh { name = "Far Terrain Patch", hideFlags = HideFlags.DontSave, indexFormat = IndexFormat.UInt16 };
            mesh.SetVertices(vertices);
            mesh.SetIndices(indices, MeshTopology.Triangles, 0, false);
            mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 1e6f);
            return mesh;
        }

        // Distance on the ground from the eye to patch (nx, nz) of a level (0 inside).
        private static float Distance(Vector2 eye, int level, int nx, int nz)
        {
            float size = PatchMetres(level), x = nx * size + WORLD_OFFSET, z = nz * size + WORLD_OFFSET;
            var dx = Mathf.Max(0f, Mathf.Max(x - eye.x, eye.x - (x + size)));
            var dz = Mathf.Max(0f, Mathf.Max(z - eye.y, eye.y - (z + size)));
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        // Draws patch (nx, nz) of a level, or its four children when the eye is within the next level down's range.
        private void Select(int level, int nx, int nz, Vector2 eye)
        {
            float size = PatchMetres(level), x = nx * size + WORLD_OFFSET, z = nz * size + WORLD_OFFSET;
            var bounds = new Bounds(new Vector3(x + 0.5f * size, _heightMin + 0.5f * _heightRange, z + 0.5f * size) - _origin,
                new Vector3(size, _heightRange + 2f, size));
            if (!GeometryUtility.TestPlanesAABB(_planes, bounds)) return;
            if (level > 0 && Distance(eye, level, nx, nz) < Range(level - 1))
            {
                for (var cz = 0; cz < 2; cz++)
                    for (var cx = 0; cx < 2; cx++)
                        Select(level - 1, 2 * nx + cx, 2 * nz + cz, eye);
                return;
            }
            // The shader reads this level and the next two; draw only where all three textures cover the patch.
            for (var l = level; l <= Mathf.Min(level + 2, LEVELS - 1); l++)
                if (!Covers(l, x, z, size)) return;
            if (_patches.Count < MAX_PATCHES) _patches.Add(new Vector4(x, z, Cell(level), level));
        }

        private bool Covers(int level, float x, float z, float size)
        {
            var state = _levels[level];
            if (!state.Ready) return false;
            var cell = Cell(level);
            float ox = state.Origin.x * cell + WORLD_OFFSET, oz = state.Origin.y * cell + WORLD_OFFSET, side = (TEXTURE - 1) * cell;
            return x >= ox && z >= oz && x + size <= ox + side && z + size <= oz + side;
        }

        // Starts loading the tiles a level's wanted origin needs when the camera has moved off its centre, and fills the
        // texture when they are all in (at most one level a frame, when fill is true). Returns whether it filled.
        private bool UpdateLevel(int level, Vector2 eye, bool fill)
        {
            var state = _levels[level];
            var cell = Cell(level);
            var centre = new Vector2((state.Origin.x + TEXTURE / 2) * cell + WORLD_OFFSET, (state.Origin.y + TEXTURE / 2) * cell + WORLD_OFFSET);
            var off = Mathf.Max(Mathf.Abs(eye.x - centre.x), Mathf.Abs(eye.y - centre.y)) / cell;
            if (!state.Loading && (!state.Ready || off > RECENTRE_CELLS))
            {
                state.Wanted = new Vector2Int(FloorDiv(Mathf.FloorToInt((eye.x - WORLD_OFFSET) / cell) - TEXTURE / 2, BLOCK) * BLOCK,
                    FloorDiv(Mathf.FloorToInt((eye.y - WORLD_OFFSET) / cell) - TEXTURE / 2, BLOCK) * BLOCK);
                state.Loading = true;
                ForEachTile(level, state.Wanted, (tx, ty) => Request(level, tx, ty));
            }
            if (!state.Loading || !fill) return false;
            var ready = true;
            ForEachTile(level, state.Wanted, (tx, ty) => ready &= !_present[level].Contains((tx, ty))
                || (_tiles.ContainsKey((level, tx, ty)) && _colourTiles.TryGetValue((level, tx, ty), out var colour) && colour.IsDone));
            if (!ready) return false;

            Fill(level, state.Wanted, state.Texels);
            _staging.SetPixelData(state.Texels, 0);
            _staging.Apply(false, false);
            Graphics.CopyTexture(_staging, 0, 0, _heights, level, 0);
            CopyColours(level, state.Wanted);
            state.Origin = state.Wanted;
            state.Ready = true;
            state.Loading = false;
            Evict();
            return true;
        }

        // As UpdateLevel, for horizon level h: loads the horizon tiles its texture needs and fills its four slices (no
        // horizon, so full sun, where a tile has no file). The horizon is a refinement, so the far ground draws without it.
        private bool UpdateHorizon(int h, Vector2 eye, bool fill)
        {
            var state = _horizonLevels[h];
            var level = HORIZON_LEVELS[h];
            var cell = Cell(level);
            var centre = new Vector2((state.Origin.x + TEXTURE / 2) * cell + WORLD_OFFSET, (state.Origin.y + TEXTURE / 2) * cell + WORLD_OFFSET);
            var off = Mathf.Max(Mathf.Abs(eye.x - centre.x), Mathf.Abs(eye.y - centre.y)) / cell;
            if (!state.Loading && (!state.Ready || off > RECENTRE_CELLS))
            {
                state.Wanted = new Vector2Int(Mathf.FloorToInt((eye.x - WORLD_OFFSET) / cell) - TEXTURE / 2, Mathf.FloorToInt((eye.y - WORLD_OFFSET) / cell) - TEXTURE / 2);
                state.Loading = true;
                ForEachTile(level, state.Wanted, (tx, ty) =>
                {
                    var key = (h, tx, ty);
                    if (_present[level].Contains((tx, ty)) && !_horizonTiles.ContainsKey(key) && !_horizonLoads.ContainsKey(key))
                        _horizonLoads[key] = Addressables.LoadAssetAsync<TextAsset>(string.Format(HORIZON_ADDRESS, level, tx, ty));
                });
            }
            if (!state.Loading || !fill) return false;
            var ready = true;
            ForEachTile(level, state.Wanted, (tx, ty) => ready &= !_present[level].Contains((tx, ty)) || _horizonTiles.ContainsKey((h, tx, ty))
                || (_horizonLoads.TryGetValue((h, tx, ty), out var handle) && handle.IsDone && handle.Status != AsyncOperationStatus.Succeeded));
            if (!ready) return false;

            const int TILE_TEXELS = TILE_CELLS * TILE_CELLS;
            for (var slice = 0; slice < HORIZON_SLICES; slice++)
            {
                for (var v = 0; v < TEXTURE; v++)
                {
                    var gz = state.Wanted.y + v;
                    var ty = FloorDiv(gz, TILE_CELLS);
                    var u = 0;
                    while (u < TEXTURE)
                    {
                        var gx = state.Wanted.x + u;
                        var tx = FloorDiv(gx, TILE_CELLS);
                        var first = gx - tx * TILE_CELLS;
                        var run = Mathf.Min(TILE_CELLS - first, TEXTURE - u);
                        var target = (v * TEXTURE + u) * 4;
                        if (_horizonTiles.TryGetValue((h, tx, ty), out var tile))
                            Buffer.BlockCopy(tile, HEADER_BYTES + (slice * TILE_TEXELS + (gz - ty * TILE_CELLS) * TILE_CELLS + first) * 4, _horizonTexels, target, run * 4);
                        else Array.Clear(_horizonTexels, target, run * 4);
                        u += run;
                    }
                }
                _horizonStaging.SetPixelData(_horizonTexels, 0);
                _horizonStaging.Apply(false, false);
                Graphics.CopyTexture(_horizonStaging, 0, 0, _horizon, h * HORIZON_SLICES + slice, 0);
            }
            state.Origin = state.Wanted;
            state.Ready = true;
            state.Loading = false;

            // Keep only the tiles this texture now covers.
            var keep = new HashSet<(int, int, int)>();
            ForEachTile(level, state.Origin, (tx, ty) => keep.Add((h, tx, ty)));
            var drop = new List<(int, int, int)>();
            foreach (var key in _horizonTiles.Keys)
                if (key.Item1 == h && !keep.Contains(key)) drop.Add(key);
            foreach (var key in drop) _horizonTiles.Remove(key);
            return true;
        }

        // The tiles whose samples 0..255 hold the texels of a level's texture at this origin.
        private static void ForEachTile(int level, Vector2Int origin, Action<int, int> action)
        {
            int tx0 = FloorDiv(origin.x, TILE_CELLS), tx1 = FloorDiv(origin.x + TEXTURE - 1, TILE_CELLS);
            int ty0 = FloorDiv(origin.y, TILE_CELLS), ty1 = FloorDiv(origin.y + TEXTURE - 1, TILE_CELLS);
            for (var ty = ty0; ty <= ty1; ty++)
                for (var tx = tx0; tx <= tx1; tx++)
                    action(tx, ty);
        }

        private void Fill(int level, Vector2Int origin, ushort[] texels)
        {
            for (var v = 0; v < TEXTURE; v++)
            {
                var gz = origin.y + v;
                var ty = FloorDiv(gz, TILE_CELLS);
                var row = (gz - ty * TILE_CELLS) * SAMPLES;
                var u = 0;
                while (u < TEXTURE)
                {
                    var gx = origin.x + u;
                    var tx = FloorDiv(gx, TILE_CELLS);
                    var first = gx - tx * TILE_CELLS;
                    var run = Mathf.Min(TILE_CELLS - first, TEXTURE - u);
                    if (_tiles.TryGetValue((level, tx, ty), out var tile)) Array.Copy(tile, row + first, texels, v * TEXTURE + u, run);
                    else Array.Fill(texels, _sea, v * TEXTURE + u, run);
                    u += run;
                }
            }
        }

        // Copies the colour tiles' blocks a level's texture covers into its slice (the sea colour where a tile has none).
        private void CopyColours(int level, Vector2Int origin)
        {
            ForEachTile(level, origin, (tx, ty) =>
            {
                int x0 = Mathf.Max(origin.x, tx * TILE_CELLS), x1 = Mathf.Min(origin.x + TEXTURE, (tx + 1) * TILE_CELLS);
                int y0 = Mathf.Max(origin.y, ty * TILE_CELLS), y1 = Mathf.Min(origin.y + TEXTURE, (ty + 1) * TILE_CELLS);
                Texture2D source = _seaColour;
                if (_colourTiles.TryGetValue((level, tx, ty), out var handle) && handle.Status == AsyncOperationStatus.Succeeded
                    && handle.Result != null && handle.Result.width == TILE_CELLS && handle.Result.format == TextureFormat.DXT1)
                    source = handle.Result;
                Graphics.CopyTexture(source, 0, 0, x0 - tx * TILE_CELLS, y0 - ty * TILE_CELLS, x1 - x0, y1 - y0,
                    _colours, level, 0, x0 - origin.x, y0 - origin.y);
            });
        }

        private void Request(int level, int tx, int ty)
        {
            var key = (level, tx, ty);
            if (!_present[level].Contains((tx, ty))) return;
            if (!_colourTiles.ContainsKey(key)) _colourTiles[key] = Addressables.LoadAssetAsync<Texture2D>(string.Format(COLOUR_ADDRESS, level, tx, ty));
            if (_tiles.ContainsKey(key) || _loads.ContainsKey(key)) return;
            _loads[key] = Addressables.LoadAssetAsync<TextAsset>(string.Format(TILE_ADDRESS, level, tx, ty));
        }

        // Copies finished loads into the tile cache and releases them. A tile that fails to load is left as sea.
        private void UpdateTiles()
        {
            List<(int, int, int)> finished = null;
            foreach (var (key, handle) in _loads)
            {
                if (!handle.IsDone) continue;
                (finished ??= new List<(int, int, int)>()).Add(key);
                ushort[] samples = null;
                if (handle.Status == AsyncOperationStatus.Succeeded)
                {
                    var bytes = handle.Result.bytes;
                    if (bytes.Length == HEADER_BYTES + SAMPLES * SAMPLES * sizeof(ushort)
                        && BitConverter.ToInt32(bytes, 0) == TILE_MAGIC && BitConverter.ToInt32(bytes, 4) == VERSION)
                    {
                        samples = new ushort[SAMPLES * SAMPLES];
                        Buffer.BlockCopy(bytes, HEADER_BYTES, samples, 0, samples.Length * sizeof(ushort));
                    }
                }
                if (samples == null)
                {
                    Debug.LogWarning($"[FarTerrain] Far tile {key} did not load; it is drawn as sea.");
                    _present[key.Item1].Remove((key.Item2, key.Item3));
                }
                else _tiles[key] = samples;
                Addressables.Release(handle);
            }
            if (finished != null)
                foreach (var key in finished) _loads.Remove(key);

            finished = null;
            foreach (var (key, handle) in _horizonLoads)
            {
                if (!handle.IsDone) continue;
                (finished ??= new List<(int, int, int)>()).Add(key);
                if (handle.Status == AsyncOperationStatus.Succeeded)
                {
                    var bytes = handle.Result.bytes;
                    if (bytes.Length == HEADER_BYTES + HORIZON_TILE_BYTES && BitConverter.ToInt32(bytes, 0) == HORIZON_MAGIC
                        && BitConverter.ToInt32(bytes, 4) == VERSION)
                        _horizonTiles[key] = bytes;
                }
                Addressables.Release(handle);
            }
            if (finished != null)
                foreach (var key in finished)
                {
                    // A tile that failed is recorded as empty, so its texture still fills (without shadow there).
                    if (!_horizonTiles.ContainsKey(key)) _horizonTiles[key] = new byte[HEADER_BYTES + HORIZON_TILE_BYTES];
                    _horizonLoads.Remove(key);
                }
        }

        // Drops cached tiles no level's current or wanted texture needs.
        private void Evict()
        {
            var keep = new HashSet<(int, int, int)>();
            for (var level = 0; level < LEVELS; level++)
            {
                var state = _levels[level];
                var l = level;
                if (state.Ready) ForEachTile(level, state.Origin, (tx, ty) => keep.Add((l, tx, ty)));
                if (state.Loading) ForEachTile(level, state.Wanted, (tx, ty) => keep.Add((l, tx, ty)));
            }
            var drop = new List<(int, int, int)>();
            foreach (var key in _tiles.Keys)
                if (!keep.Contains(key)) drop.Add(key);
            foreach (var key in drop) _tiles.Remove(key);
            drop.Clear();
            foreach (var (key, handle) in _colourTiles)
                if (!keep.Contains(key) && handle.IsDone) drop.Add(key);
            foreach (var key in drop)
            {
                Addressables.Release(_colourTiles[key]);
                _colourTiles.Remove(key);
            }
        }

        // Which chunks of the HOLE_WINDOW x HOLE_WINDOW round the eye's chunk have their terrain loaded: there the far
        // ground sinks under the real terrain.
        private void SetHole(Vector2 eye)
        {
            int cx = Mathf.FloorToInt((eye.x - WORLD_OFFSET) / CHUNK_METRES) - HOLE_WINDOW / 2;
            int cz = Mathf.FloorToInt((eye.y - WORLD_OFFSET) / CHUNK_METRES) - HOLE_WINDOW / 2;
            Array.Clear(_holeWords, 0, HOLE_WORDS);
            foreach (var terrain in Terrain.activeTerrains)
            {
                if (terrain == null || !terrain.TryGetComponent<TerrainTileComponent>(out var tile)) continue;
                int u = tile.TileX - cx, v = tile.TileZ - cz;
                if (u < 0 || v < 0 || u >= HOLE_WINDOW || v >= HOLE_WINDOW) continue;
                var bit = v * HOLE_WINDOW + u;
                _holeWords[bit >> 4] |= 1 << (bit & 15);
            }
            for (var i = 0; i < HOLE_WORDS; i++) _holeBits[i] = _holeWords[i];
            _properties.SetVector(HOLE_ID, new Vector4(cx * CHUNK_METRES + WORLD_OFFSET, cz * CHUNK_METRES + WORLD_OFFSET, CHUNK_METRES, HOLE_WINDOW));
            _properties.SetFloatArray(HOLE_BITS_ID, _holeBits);
        }

        private static int FloorDiv(int value, int divisor) => value >= 0 ? value / divisor : -((-value + divisor - 1) / divisor);
    }
}
