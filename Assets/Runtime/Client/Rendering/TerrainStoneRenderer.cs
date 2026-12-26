using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Client.Rendering
{
    /// <summary>
    /// Scatters small GPU-generated stones over one exported terrain tile around the camera. Density and the stones'
    /// texture come from the tile's Auto-Paint cover map, which the Texturing rules fill from the biome and geology: stones
    /// gather on scree, thin out across the dirt fringe into grass, and wear the local rock face. Each stone rests on the
    /// slope, mostly buried, and its base blends into the ground material under it. Tiles without a cover map (not yet
    /// Auto-Painted) get none.
    /// </summary>
    [RequireComponent(typeof(Terrain))]
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(1000)]
    public sealed class TerrainStoneRenderer : MonoBehaviour
    {
        private const int MAX_AXIS_CELLS = 512;
        private const int STONE_STRIDE = 48;
        private const int THREAD_GROUP_SIZE = 8;
        private const int INSTANCE_COUNT_OFFSET = 4;
        private const string KERNEL_NAME = "GenerateStones";
        private const string STONE_SHADER_NAME = "Ninth Age/Terrain Stones";
        private const int SETTINGS_VERSION = 2;   // raise to reset every placed renderer's settings to the defaults below

        // Mostly pebbles (a few centimetres), the odd stone up to 18 cm, more than half buried, resting on the slope.
        private const float DEFAULT_CELL_SIZE = 0.2f;
        private const float DEFAULT_MAX_CELL_SHARE = 0.75f;
        private static readonly Vector2 DEFAULT_SIZE_RANGE = new Vector2(0.03f, 0.18f);
        private const float DEFAULT_SIZE_BIAS = 4f;
        private static readonly Vector2 DEFAULT_FLATTEN_RANGE = new Vector2(0.4f, 0.7f);
        private const float DEFAULT_BURIED_SHARE = 0.55f;
        private const float DEFAULT_MAX_TILT_DEGREES = 12f;
        private const float DEFAULT_DRAW_DISTANCE = 25f;

        private static readonly int HEIGHTMAP_ID = Shader.PropertyToID("_Heightmap");
        private static readonly int COVER_ID = Shader.PropertyToID("_NATileCover");
        private static readonly int WORLD_OFFSET_ID = Shader.PropertyToID("_NAWorldOffset");
        private static readonly int CONTROL_ID = Shader.PropertyToID("_NATileControl");
        private static readonly int STONES_ID = Shader.PropertyToID("_Stones");
        private static readonly int SIZE_ID = Shader.PropertyToID("_TerrainSize");
        private static readonly int ORIGIN_ID = Shader.PropertyToID("_TerrainOrigin");
        private static readonly int CAMERA_ID = Shader.PropertyToID("_CameraPosition");
        private static readonly int GRID_ID = Shader.PropertyToID("_GridWindow");
        private static readonly int PLANES_ID = Shader.PropertyToID("_FrustumPlanes");
        private static readonly int GENERATION_ID = Shader.PropertyToID("_StoneGeneration");
        private static readonly int STONE_SIZE_ID = Shader.PropertyToID("_StoneSize");
        private static readonly int STONE_SHAPE_ID = Shader.PropertyToID("_StoneShape");

        private static Mesh s_stoneMesh;

        [SerializeField] private ComputeShader _generationShader;
        [SerializeField] private Shader _stoneShader;

        [Header("Placement")]
        [SerializeField, Range(0.15f, 1f)] private float _cellSize = DEFAULT_CELL_SIZE;
        [SerializeField, Range(0f, 1f)] private float _maxCellShare = DEFAULT_MAX_CELL_SHARE;

        [Header("Stone Shape")]
        [SerializeField] private Vector2 _sizeRange = DEFAULT_SIZE_RANGE;
        [SerializeField, Range(1f, 8f)] private float _sizeBias = DEFAULT_SIZE_BIAS;
        [SerializeField] private Vector2 _flattenRange = DEFAULT_FLATTEN_RANGE;
        [SerializeField, Range(0f, 0.8f)] private float _buriedShare = DEFAULT_BURIED_SHARE;
        [SerializeField, Range(0f, 45f)] private float _maxTiltDegrees = DEFAULT_MAX_TILT_DEGREES;

        [Header("Rendering")]
        [SerializeField, Range(5f, 60f)] private float _drawDistance = DEFAULT_DRAW_DISTANCE;
        [SerializeField, HideInInspector] private int _settingsVersion;   // 0 on renderers placed before the settings changed

        private Terrain _terrain;
        private TerrainTilePaint _paint;
        private GraphicsBuffer _stones;
        private GraphicsBuffer _arguments;
        private Material _material;
        private MaterialPropertyBlock _properties;
        private Plane[] _planes;
        private Vector4[] _planeVectors;
        private int _kernel;

        private void OnEnable()
        {
            _terrain = GetComponent<Terrain>();
            _paint = GetComponent<TerrainTilePaint>();
            MigrateSettings();
        }

        // Renderers saved with older settings take the current defaults once.
        private void MigrateSettings()
        {
            if (_settingsVersion >= SETTINGS_VERSION)
                return;
            _cellSize = DEFAULT_CELL_SIZE;
            _maxCellShare = DEFAULT_MAX_CELL_SHARE;
            _sizeRange = DEFAULT_SIZE_RANGE;
            _sizeBias = DEFAULT_SIZE_BIAS;
            _flattenRange = DEFAULT_FLATTEN_RANGE;
            _buriedShare = DEFAULT_BURIED_SHARE;
            _maxTiltDegrees = DEFAULT_MAX_TILT_DEGREES;
            _drawDistance = DEFAULT_DRAW_DISTANCE;
            _settingsVersion = SETTINGS_VERSION;
        }

#if UNITY_EDITOR
        /// <summary>Assigns the generation compute shader and the stone shader (terrain export).</summary>
        public void EditorAssign(ComputeShader generationShader, Shader stoneShader)
        {
            _generationShader = generationShader;
            _stoneShader = stoneShader;
        }
#endif

        // A unit-radius stone: a once-subdivided icosahedron, its vertices pushed in and out and its underside flattened.
        private static Mesh StoneMesh()
        {
            if (s_stoneMesh != null)
                return s_stoneMesh;

            float g = (1f + Mathf.Sqrt(5f)) * 0.5f;
            var vertices = new List<Vector3>
            {
                new(-1, g, 0), new(1, g, 0), new(-1, -g, 0), new(1, -g, 0),
                new(0, -1, g), new(0, 1, g), new(0, -1, -g), new(0, 1, -g),
                new(g, 0, -1), new(g, 0, 1), new(-g, 0, -1), new(-g, 0, 1)
            };
            int[] faces =
            {
                0, 11, 5, 0, 5, 1, 0, 1, 7, 0, 7, 10, 0, 10, 11, 1, 5, 9, 5, 11, 4, 11, 10, 2, 10, 7, 6, 7, 1, 8,
                3, 9, 4, 3, 4, 2, 3, 2, 6, 3, 6, 8, 3, 8, 9, 4, 9, 5, 2, 4, 11, 6, 2, 10, 8, 6, 7, 9, 8, 1
            };
            var midpoints = new Dictionary<long, int>();
            int Midpoint(int a, int b)
            {
                long key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
                if (midpoints.TryGetValue(key, out int index))
                    return index;
                vertices.Add((vertices[a] + vertices[b]) * 0.5f);
                midpoints[key] = vertices.Count - 1;
                return vertices.Count - 1;
            }

            var triangles = new List<int>(faces.Length * 4);
            for (int f = 0; f < faces.Length; f += 3)
            {
                int a = faces[f], b = faces[f + 1], c = faces[f + 2];
                int ab = Midpoint(a, b), bc = Midpoint(b, c), ca = Midpoint(c, a);
                triangles.AddRange(new[] { a, ab, ca, b, bc, ab, c, ca, bc, ab, bc, ca });
            }

            for (int i = 0; i < vertices.Count; i++)
            {
                Vector3 v = vertices[i].normalized;
                uint h = (uint)i * 2654435761u;
                h ^= h >> 15;
                h *= 2246822519u;
                h ^= h >> 13;
                float radius = 1f + ((h & 0xFFFF) / 65535f - 0.5f) * 0.36f;
                v *= radius;
                if (v.y < -0.35f)
                    v.y = Mathf.Lerp(v.y, -0.35f, 0.7f);   // a flatter base sits better on the ground
                vertices[i] = v;
            }

            s_stoneMesh = new Mesh { name = "Terrain Stone", hideFlags = HideFlags.HideAndDontSave };
            s_stoneMesh.SetVertices(vertices);
            s_stoneMesh.SetTriangles(triangles, 0);
            s_stoneMesh.RecalculateNormals();
            s_stoneMesh.RecalculateBounds();
            return s_stoneMesh;
        }

        private bool TryGetGenerationLimits(out int axisCells, out float margin)
        {
            axisCells = 0;
            margin = 0f;
            if (!float.IsFinite(_cellSize) || _cellSize < 0.15f || _cellSize > 1f ||
                !float.IsFinite(_drawDistance) || _drawDistance < 5f || _drawDistance > 60f ||
                !float.IsFinite(_sizeRange.x) || !float.IsFinite(_sizeRange.y) ||
                _sizeRange.x < 0.01f || _sizeRange.y > 2f || _sizeRange.x > _sizeRange.y ||
                !float.IsFinite(_flattenRange.x) || !float.IsFinite(_flattenRange.y) ||
                _flattenRange.x < 0.1f || _flattenRange.y > 1.5f || _flattenRange.x > _flattenRange.y)
                return false;

            axisCells = Mathf.CeilToInt(2f * _drawDistance / _cellSize) + 2;
            if (axisCells > MAX_AXIS_CELLS)
                return false;

            margin = Mathf.Max(0.5f, _sizeRange.y);
            return true;
        }

        private bool TryInitialize(int capacity)
        {
            if (_generationShader == null || _stoneShader == null || !_generationShader.HasKernel(KERNEL_NAME))
                return false;

            if (!SystemInfo.supportsComputeShaders ||
                !SystemInfo.supportsIndirectArgumentsBuffer ||
                SystemInfo.graphicsShaderLevel < 45 ||
                !_stoneShader.isSupported ||
                _stoneShader.name != STONE_SHADER_NAME)
            {
                Debug.LogWarning("Terrain stone configuration or GPU support is invalid.", this);
                enabled = false;
                return false;
            }

            try
            {
                Mesh mesh = StoneMesh();
                _kernel = _generationShader.FindKernel(KERNEL_NAME);
                _stones = new GraphicsBuffer(GraphicsBuffer.Target.Append, capacity, STONE_STRIDE);
                _arguments = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments, 1, GraphicsBuffer.IndirectDrawIndexedArgs.size);
                _arguments.SetData(new[]
                {
                    new GraphicsBuffer.IndirectDrawIndexedArgs
                    {
                        indexCountPerInstance = mesh.GetIndexCount(0),
                        instanceCount = 0,
                        startIndex = mesh.GetIndexStart(0),
                        baseVertexIndex = mesh.GetBaseVertex(0),
                        startInstance = 0
                    }
                });
                _material = new Material(_stoneShader) { hideFlags = HideFlags.HideAndDontSave };
                _properties = new MaterialPropertyBlock();
                _planes = new Plane[6];
                _planeVectors = new Vector4[6];
                _properties.SetBuffer(STONES_ID, _stones);
                return true;
            }
            catch (Exception exception)
            {
                ReleaseBuffers();
                Debug.LogWarning($"Terrain stone initialization failed: {exception.Message}", this);
                enabled = false;
                return false;
            }
        }

        private void LateUpdate()
        {
            if (Game.Shared.Runtime.Runtime.IsServer() || _terrain == null || !_terrain.isActiveAndEnabled)
                return;

            if (!TryGetGenerationLimits(out int axisCells, out float margin))
            {
                Debug.LogWarning("Invalid stone generation parameters or candidate capacity exceeds the supported limit.", this);
                enabled = false;
                return;
            }
            Camera camera = Camera.main;
            if (camera == null)
                return;

            TerrainData data = _terrain.terrainData;
            if (data == null)
                return;

            if (_paint == null)
                _paint = GetComponent<TerrainTilePaint>();
            if (_paint == null || _paint.Cover == null || _paint.Control == null)
                return;

            Transform terrainTransform = _terrain.transform;
            if (terrainTransform.rotation != Quaternion.identity || terrainTransform.lossyScale != Vector3.one)
                return;

            Vector3 size = data.size;
            if (size.x <= 0f || size.y <= 0f || size.z <= 0f)
                return;

            Vector3 origin = terrainTransform.position;
            Vector3 cameraPosition = camera.transform.position;
            Vector3 localCamera = cameraPosition - origin;

            int cellsX = Mathf.CeilToInt(size.x / _cellSize);
            int cellsZ = Mathf.CeilToInt(size.z / _cellSize);
            int x0 = Mathf.Clamp(Mathf.FloorToInt((localCamera.x - _drawDistance) / _cellSize), 0, cellsX);
            int z0 = Mathf.Clamp(Mathf.FloorToInt((localCamera.z - _drawDistance) / _cellSize), 0, cellsZ);
            int x1 = Mathf.Clamp(Mathf.CeilToInt((localCamera.x + _drawDistance) / _cellSize), 0, cellsX);
            int z1 = Mathf.Clamp(Mathf.CeilToInt((localCamera.z + _drawDistance) / _cellSize), 0, cellsZ);
            int countX = x1 - x0;
            int countZ = z1 - z0;
            if (countX <= 0 || countZ <= 0 || countX > axisCells || countZ > axisCells)
                return;

            RenderTexture heightmap = data.heightmapTexture;
            if (heightmap == null)
                return;

            int capacity = axisCells * axisCells;
            if (_stones != null && _stones.count != capacity)
                ReleaseBuffers();
            if (_stones == null && !TryInitialize(capacity))
                return;

            Vector3 min = origin + new Vector3(x0 * _cellSize - margin, -margin, z0 * _cellSize - margin);
            Vector3 max = origin + new Vector3(x1 * _cellSize + margin, size.y + margin, z1 * _cellSize + margin);
            Bounds bounds = new Bounds();
            bounds.SetMinMax(min, max);

            GeometryUtility.CalculateFrustumPlanes(camera, _planes);
            if (!GeometryUtility.TestPlanesAABB(_planes, bounds))
                return;

            for (int i = 0; i < _planes.Length; i++)
            {
                Vector3 n = _planes[i].normal;
                _planeVectors[i] = new Vector4(n.x, n.y, n.z, _planes[i].distance);
            }

            _stones.SetCounterValue(0);
            _generationShader.SetTexture(_kernel, HEIGHTMAP_ID, heightmap);
            _generationShader.SetTexture(_kernel, COVER_ID, _paint.Cover);
            _generationShader.SetVector(WORLD_OFFSET_ID, Shader.GetGlobalVector(WORLD_OFFSET_ID));
            _paint.BindRoad(_generationShader, _kernel);
            _generationShader.SetTexture(_kernel, CONTROL_ID, _paint.Control);
            _generationShader.SetBuffer(_kernel, STONES_ID, _stones);
            _generationShader.SetVector(SIZE_ID, new Vector4(size.x, size.y, size.z, 0f));
            _generationShader.SetVector(ORIGIN_ID, new Vector4(origin.x, origin.y, origin.z, 0f));
            _generationShader.SetVector(CAMERA_ID, new Vector4(cameraPosition.x, cameraPosition.y, cameraPosition.z, 0f));
            _generationShader.SetVector(GRID_ID, new Vector4(x0, z0, countX, countZ));
            _generationShader.SetVectorArray(PLANES_ID, _planeVectors);
            _generationShader.SetVector(GENERATION_ID, new Vector4(_cellSize, _drawDistance, margin, _maxCellShare));
            Vector4 stoneSize = new Vector4(_sizeRange.x, _sizeRange.y, _sizeBias, _buriedShare);
            _generationShader.SetVector(STONE_SIZE_ID, stoneSize);
            _properties.SetVector(STONE_SIZE_ID, stoneSize);   // the shader finds each stone's ground line from the buried share
            _generationShader.SetVector(STONE_SHAPE_ID,
                new Vector4(_flattenRange.x, _flattenRange.y, _maxTiltDegrees * Mathf.Deg2Rad, 0.75f));
            _generationShader.Dispatch(_kernel,
                (countX + THREAD_GROUP_SIZE - 1) / THREAD_GROUP_SIZE,
                (countZ + THREAD_GROUP_SIZE - 1) / THREAD_GROUP_SIZE, 1);
            GraphicsBuffer.CopyCount(_stones, _arguments, INSTANCE_COUNT_OFFSET);

            _properties.SetVector(ORIGIN_ID, new Vector4(origin.x, origin.y, origin.z, 0f));
            RenderParams renderParams = new RenderParams(_material)
            {
                camera = camera,
                layer = gameObject.layer,
                worldBounds = bounds,
                matProps = _properties,
                shadowCastingMode = ShadowCastingMode.On,
                receiveShadows = true,
                lightProbeUsage = LightProbeUsage.Off,
                reflectionProbeUsage = ReflectionProbeUsage.Off,
                motionVectorMode = MotionVectorGenerationMode.ForceNoMotion
            };
            Graphics.RenderMeshIndirect(renderParams, StoneMesh(), _arguments);
        }

        private void OnDisable()
        {
            ReleaseBuffers();
        }

        private void ReleaseBuffers()
        {
            _stones?.Dispose();
            _arguments?.Dispose();
            _stones = null;
            _arguments = null;
            if (_material != null)
            {
                if (Application.isPlaying) Destroy(_material);
                else DestroyImmediate(_material);
            }
            _material = null;
            _properties = null;
            _planes = null;
            _planeVectors = null;
        }
    }
}
