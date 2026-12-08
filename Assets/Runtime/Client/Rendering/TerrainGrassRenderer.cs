using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Client.Rendering
{
    /// <summary>Submits bounded GPU-generated grass for one authored Terrain.</summary>
    [RequireComponent(typeof(Terrain))]
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(1000)]
    public sealed class TerrainGrassRenderer : MonoBehaviour
    {
        private const int MAX_AXIS_CELLS = 1024;
        private const float ROOT_EMBED = 0.025f;
        private const int BLADE_STRIDE = 32;
        private const int THREAD_GROUP_SIZE = 8;
        private const int VERTICES_PER_BLADE = 9;
        private const int INSTANCE_COUNT_OFFSET = 4;
        private const string KERNEL_NAME = "GenerateGrassByLayer";
        private const string GRASS_SHADER_NAME = "Ninth Age/Grass";

        private static readonly int HEIGHTMAP_ID = Shader.PropertyToID("_Heightmap");
        private static readonly int CONTROL_ID = Shader.PropertyToID("_Control0");
        private static readonly int CONTROL1_ID = Shader.PropertyToID("_Control1");
        private static readonly int HOLES_ID = Shader.PropertyToID("_Holes");
        private static readonly int BLADES_ID = Shader.PropertyToID("_Blades");
        private static readonly int SIZE_ID = Shader.PropertyToID("_TerrainSize");
        private static readonly int ORIGIN_ID = Shader.PropertyToID("_TerrainOrigin");
        private static readonly int CAMERA_ID = Shader.PropertyToID("_CameraPosition");
        private static readonly int GRID_ID = Shader.PropertyToID("_GridWindow");
        private static readonly int PLANES_ID = Shader.PropertyToID("_FrustumPlanes");
        private static readonly int GENERATION_ID = Shader.PropertyToID("_GrassGeneration");
        private static readonly int DENSITY_ID = Shader.PropertyToID("_GrassDensity");
        private static readonly int DENSITY1_ID = Shader.PropertyToID("_GrassDensity1");
        private static readonly int HEIGHT_WIDTH_ID = Shader.PropertyToID("_GrassHeightWidth");
        private static readonly int LEAN_ID = Shader.PropertyToID("_GrassLean");

        [Serializable]
        private struct GrassLayerDensity
        {
            [SerializeField] private TerrainLayer _layer;
            [SerializeField, Range(0f, 1f)] private float _density;

            public TerrainLayer Layer => _layer;
            public float Density => _density;
        }

        [SerializeField] private ComputeShader _generationShader;
        [SerializeField] private Material _grassMaterial;

        [Header("Placement")]
        [SerializeField, Range(0.04f, 0.5f)] private float _cellSize = 0.05f;
        [SerializeField] private GrassLayerDensity[] _grassLayers =
            Array.Empty<GrassLayerDensity>();

        [Header("Blade Shape")]
        [SerializeField] private Vector2 _heightRange = new Vector2(0.18f, 0.32f);
        [SerializeField] private Vector2 _widthRange = new Vector2(0.015f, 0.045f);
        [SerializeField] private Vector2 _leanRange = new Vector2(0.10f, 0.25f);

        [Header("Rendering")]
        [SerializeField, Range(5f, 40f)] private float _drawDistance = 20f;

        private Terrain _terrain;
        private GraphicsBuffer _blades;
        private GraphicsBuffer _arguments;
        private MaterialPropertyBlock _properties;
        private Plane[] _planes;
        private Vector4[] _planeVectors;
        private int _kernel;
        private TerrainData _densityTerrainData;
        private Vector4 _density0;
        private Vector4 _density1;
        private volatile bool _layerDensitiesDirty = true;

        private void OnEnable()
        {
            _terrain = GetComponent<Terrain>();
            _layerDensitiesDirty = true;
        }

        private void OnValidate()
        {
            _layerDensitiesDirty = true;
        }

        private bool TryResolveLayerDensities(TerrainData data)
        {
            Vector4 density0 = Vector4.zero;
            Vector4 density1 = Vector4.zero;
            TerrainLayer[] layers = data.terrainLayers;
            if (layers == null || layers.Length != 8)
                return false;

            if (_grassLayers != null)
            {
                foreach (GrassLayerDensity entry in _grassLayers)
                {
                    if (entry.Layer == null)
                        continue;

                    for (int i = 0; i < layers.Length; i++)
                    {
                        if (layers[i] != entry.Layer)
                            continue;

                        float density = entry.Density;
                        if (!float.IsFinite(density) || density < 0f || density > 1f)
                            return false;

                        if (i < 4)
                            density0[i] = Mathf.Max(density0[i], density);
                        else
                            density1[i - 4] = Mathf.Max(density1[i - 4], density);
                    }
                }
            }

            _density0 = density0;
            _density1 = density1;
            _densityTerrainData = data;
            return true;
        }

        private bool TryGetGenerationLimits(out int axisCells, out float margin)
        {
            axisCells = 0;
            margin = 0f;

            if (!float.IsFinite(_cellSize) || _cellSize < 0.04f || _cellSize > 0.5f ||
                !float.IsFinite(_drawDistance) || _drawDistance < 5f || _drawDistance > 40f ||
                !float.IsFinite(_heightRange.x) || !float.IsFinite(_heightRange.y) ||
                _heightRange.x < 0.05f || _heightRange.y > 1f || _heightRange.x > _heightRange.y ||
                !float.IsFinite(_widthRange.x) || !float.IsFinite(_widthRange.y) ||
                _widthRange.x < 0.01f || _widthRange.y > 0.25f || _widthRange.x > _widthRange.y ||
                !float.IsFinite(_leanRange.x) || !float.IsFinite(_leanRange.y) ||
                _leanRange.x < 0f || _leanRange.y > 1f || _leanRange.x > _leanRange.y)
                return false;

            axisCells = Mathf.CeilToInt(2f * _drawDistance / _cellSize) + 2;
            if (axisCells > MAX_AXIS_CELLS)
                return false;

            margin = Mathf.Max(0.5f, _heightRange.y * (1f + _leanRange.y)
                + 0.5f * _widthRange.y + ROOT_EMBED);
            return true;
        }

        private bool TryInitialize(int capacity)
        {
            if (_generationShader == null || _grassMaterial == null ||
                !_generationShader.HasKernel(KERNEL_NAME))
                return false;

            if (!SystemInfo.supportsComputeShaders ||
                !SystemInfo.supportsIndirectArgumentsBuffer ||
                !SystemInfo.supportsInstancing ||
                SystemInfo.graphicsShaderLevel < 45 ||
                _grassMaterial.shader == null ||
                !_grassMaterial.shader.isSupported ||
                _grassMaterial.shader.name != GRASS_SHADER_NAME)
            {
                Debug.LogWarning("Terrain grass configuration or GPU support is invalid.", this);
                enabled = false;
                return false;
            }

            try
            {
                _kernel = _generationShader.FindKernel(KERNEL_NAME);
                _blades = new GraphicsBuffer(GraphicsBuffer.Target.Append,
                    capacity, BLADE_STRIDE);
                _arguments = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments,
                    1, GraphicsBuffer.IndirectDrawArgs.size);
                _arguments.SetData(new[]
                {
                    new GraphicsBuffer.IndirectDrawArgs
                    {
                        vertexCountPerInstance = VERTICES_PER_BLADE,
                        instanceCount = 0,
                        startVertex = 0,
                        startInstance = 0
                    }
                });
                _properties = new MaterialPropertyBlock();
                _planes = new Plane[6];
                _planeVectors = new Vector4[6];
                _properties.SetBuffer(BLADES_ID, _blades);
                return true;
            }
            catch (Exception exception)
            {
                ReleaseBuffers();
                Debug.LogWarning($"Terrain grass initialization failed: {exception.Message}", this);
                enabled = false;
                return false;
            }
        }

        private void LateUpdate()
        {
            if (Game.Shared.Runtime.Runtime.IsServer() ||
                _terrain == null || !_terrain.isActiveAndEnabled)
                return;

            if (!TryGetGenerationLimits(out int axisCells, out float margin))
            {
                Debug.LogWarning("Invalid grass generation parameters or candidate capacity exceeds the supported limit.", this);
                enabled = false;
                return;
            }
            Camera camera = Camera.main;
            if (camera == null)
                return;

            TerrainData data = _terrain.terrainData;
            if (data == null || data.alphamapLayers != 8 ||
                data.alphamapTextureCount < 2)
                return;

            if (_layerDensitiesDirty || _densityTerrainData != data)
            {
                _layerDensitiesDirty = false;
                if (!TryResolveLayerDensities(data))
                {
                    Debug.LogWarning("Invalid grass layer density configuration.", this);
                    enabled = false;
                    return;
                }
            }
            if (_density0.x == 0f && _density0.y == 0f &&
                _density0.z == 0f && _density0.w == 0f &&
                _density1.x == 0f && _density1.y == 0f &&
                _density1.z == 0f && _density1.w == 0f)
                return;

            Transform terrainTransform = _terrain.transform;
            if (terrainTransform.rotation != Quaternion.identity ||
                terrainTransform.lossyScale != Vector3.one)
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
            if (countX <= 0 || countZ <= 0 ||
                countX > axisCells || countZ > axisCells)
                return;

            RenderTexture heightmap = data.heightmapTexture;
            Texture2D control = data.GetAlphamapTexture(0);
            Texture2D control1 = data.GetAlphamapTexture(1);
            Texture holes = data.holesTexture;
            if (heightmap == null || control == null || control1 == null || holes == null)
                return;

            int capacity = axisCells * axisCells;
            if (_blades != null && _blades.count != capacity)
                ReleaseBuffers();
            if (_blades == null && !TryInitialize(capacity))
                return;

            Vector3 min = origin + new Vector3(x0 * _cellSize - margin, -margin,
                z0 * _cellSize - margin);
            Vector3 max = origin + new Vector3(x1 * _cellSize + margin, size.y + margin,
                z1 * _cellSize + margin);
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

            _blades.SetCounterValue(0);
            _generationShader.SetTexture(_kernel, HEIGHTMAP_ID, heightmap);
            _generationShader.SetTexture(_kernel, CONTROL_ID, control);
            _generationShader.SetTexture(_kernel, CONTROL1_ID, control1);
            _generationShader.SetTexture(_kernel, HOLES_ID, holes);
            _generationShader.SetBuffer(_kernel, BLADES_ID, _blades);
            _generationShader.SetVector(SIZE_ID, new Vector4(size.x, size.y, size.z, 0f));
            _generationShader.SetVector(ORIGIN_ID, new Vector4(origin.x, origin.y, origin.z, 0f));
            _generationShader.SetVector(CAMERA_ID, new Vector4(cameraPosition.x, cameraPosition.y, cameraPosition.z, 0f));
            _generationShader.SetVector(GRID_ID, new Vector4(x0, z0, countX, countZ));
            _generationShader.SetVectorArray(PLANES_ID, _planeVectors);
            Vector4 generation = new Vector4(_cellSize,
                _drawDistance * _drawDistance, margin, ROOT_EMBED);
            _generationShader.SetVector(GENERATION_ID, generation);
            _properties.SetVector(GENERATION_ID, generation);
            _generationShader.SetVector(DENSITY_ID, _density0);
            _generationShader.SetVector(DENSITY1_ID, _density1);
            _generationShader.SetVector(HEIGHT_WIDTH_ID,
                new Vector4(_heightRange.x, _heightRange.y, _widthRange.x, _widthRange.y));
            _generationShader.SetVector(LEAN_ID,
                new Vector4(_leanRange.x, _leanRange.y, 0f, 0f));
            _generationShader.Dispatch(_kernel,
                (countX + THREAD_GROUP_SIZE - 1) / THREAD_GROUP_SIZE,
                (countZ + THREAD_GROUP_SIZE - 1) / THREAD_GROUP_SIZE, 1);
            GraphicsBuffer.CopyCount(_blades, _arguments, INSTANCE_COUNT_OFFSET);

            _properties.SetVector(ORIGIN_ID, new Vector4(origin.x, origin.y, origin.z, 0f));
            RenderParams renderParams = new RenderParams(_grassMaterial)
            {
                camera = camera,
                layer = gameObject.layer,
                worldBounds = bounds,
                matProps = _properties,
                shadowCastingMode = ShadowCastingMode.Off,
                receiveShadows = false,
                lightProbeUsage = LightProbeUsage.Off,
                reflectionProbeUsage = ReflectionProbeUsage.Off,
                motionVectorMode = MotionVectorGenerationMode.ForceNoMotion
            };
            Graphics.RenderPrimitivesIndirect(renderParams,
                MeshTopology.Triangles, _arguments);
        }

        private void OnDisable()
        {
            ReleaseBuffers();
            _densityTerrainData = null;
            _density0 = Vector4.zero;
            _density1 = Vector4.zero;
            _layerDensitiesDirty = true;
        }

        private void ReleaseBuffers()
        {
            _blades?.Dispose();
            _arguments?.Dispose();
            _blades = null;
            _arguments = null;
            _properties = null;
            _planes = null;
            _planeVectors = null;
        }
    }
}
