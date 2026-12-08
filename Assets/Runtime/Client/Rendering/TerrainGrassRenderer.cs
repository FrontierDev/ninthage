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
        private const float CELL_SIZE = 0.125f;
        private const float DRAW_RADIUS = 20f;
        private const int MAX_AXIS_CELLS = 322;
        private const int BLADE_STRIDE = 32;
        private const int THREAD_GROUP_SIZE = 8;
        private const int VERTICES_PER_BLADE = 9;
        private const int INSTANCE_COUNT_OFFSET = 4;
        private const string KERNEL_NAME = "GenerateGrass";
        private const string GRASS_SHADER_NAME = "Ninth Age/Grass";

        private static readonly int HEIGHTMAP_ID = Shader.PropertyToID("_Heightmap");
        private static readonly int CONTROL_ID = Shader.PropertyToID("_Control0");
        private static readonly int HOLES_ID = Shader.PropertyToID("_Holes");
        private static readonly int BLADES_ID = Shader.PropertyToID("_Blades");
        private static readonly int SIZE_ID = Shader.PropertyToID("_TerrainSize");
        private static readonly int ORIGIN_ID = Shader.PropertyToID("_TerrainOrigin");
        private static readonly int CAMERA_ID = Shader.PropertyToID("_CameraPosition");
        private static readonly int GRID_ID = Shader.PropertyToID("_GridWindow");
        private static readonly int PLANES_ID = Shader.PropertyToID("_FrustumPlanes");

        [SerializeField] private ComputeShader _generationShader;
        [SerializeField] private Material _grassMaterial;

        private Terrain _terrain;
        private GraphicsBuffer _blades;
        private GraphicsBuffer _arguments;
        private MaterialPropertyBlock _properties;
        private Plane[] _planes;
        private Vector4[] _planeVectors;
        private int _kernel;

        private void OnEnable()
        {
            _terrain = GetComponent<Terrain>();
        }

        private bool TryInitialize()
        {
            if (_generationShader == null || _grassMaterial == null)
                return false;

            if (!SystemInfo.supportsComputeShaders ||
                !SystemInfo.supportsIndirectArgumentsBuffer ||
                SystemInfo.graphicsShaderLevel < 45 ||
                !_generationShader.HasKernel(KERNEL_NAME) ||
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
                    MAX_AXIS_CELLS * MAX_AXIS_CELLS, BLADE_STRIDE);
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
            if (!Game.Shared.Runtime.Runtime.IsClient() ||
                _terrain == null || !_terrain.isActiveAndEnabled ||
                !_terrain.drawHeightmap || !_terrain.drawTreesAndFoliage)
                return;

            Camera camera = Camera.main;
            if (camera == null || !camera.isActiveAndEnabled ||
                camera.cameraType != CameraType.Game ||
                (camera.cullingMask & (1 << gameObject.layer)) == 0)
                return;

            TerrainData data = _terrain.terrainData;
            if (data == null || data.alphamapLayers != 8 ||
                data.alphamapTextureCount < 2)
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

            int cellsX = Mathf.CeilToInt(size.x / CELL_SIZE);
            int cellsZ = Mathf.CeilToInt(size.z / CELL_SIZE);
            int x0 = Mathf.Clamp(Mathf.FloorToInt((localCamera.x - DRAW_RADIUS) / CELL_SIZE), 0, cellsX);
            int z0 = Mathf.Clamp(Mathf.FloorToInt((localCamera.z - DRAW_RADIUS) / CELL_SIZE), 0, cellsZ);
            int x1 = Mathf.Clamp(Mathf.CeilToInt((localCamera.x + DRAW_RADIUS) / CELL_SIZE), 0, cellsX);
            int z1 = Mathf.Clamp(Mathf.CeilToInt((localCamera.z + DRAW_RADIUS) / CELL_SIZE), 0, cellsZ);
            int countX = x1 - x0;
            int countZ = z1 - z0;
            if (countX <= 0 || countZ <= 0 ||
                countX > MAX_AXIS_CELLS || countZ > MAX_AXIS_CELLS)
                return;

            RenderTexture heightmap = data.heightmapTexture;
            Texture2D control = data.GetAlphamapTexture(0);
            Texture holes = data.holesTexture;
            if (heightmap == null || control == null || holes == null)
                return;

            if (_blades == null && !TryInitialize())
                return;

            Vector3 min = origin + new Vector3(x0 * CELL_SIZE - 0.5f, -0.5f,
                z0 * CELL_SIZE - 0.5f);
            Vector3 max = origin + new Vector3(x1 * CELL_SIZE + 0.5f, size.y + 0.5f,
                z1 * CELL_SIZE + 0.5f);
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
            _generationShader.SetTexture(_kernel, HOLES_ID, holes);
            _generationShader.SetBuffer(_kernel, BLADES_ID, _blades);
            _generationShader.SetVector(SIZE_ID, new Vector4(size.x, size.y, size.z, 0f));
            _generationShader.SetVector(ORIGIN_ID, new Vector4(origin.x, origin.y, origin.z, 0f));
            _generationShader.SetVector(CAMERA_ID, new Vector4(cameraPosition.x, cameraPosition.y, cameraPosition.z, 0f));
            _generationShader.SetVector(GRID_ID, new Vector4(x0, z0, countX, countZ));
            _generationShader.SetVectorArray(PLANES_ID, _planeVectors);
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
