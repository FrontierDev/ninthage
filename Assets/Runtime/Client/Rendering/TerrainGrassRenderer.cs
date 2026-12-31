using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Client.Rendering
{
    /// <summary>
    /// Submits bounded GPU-generated grass for one exported terrain tile, at three distance levels. Density comes from the tile's
    /// Auto-Paint cover map, which the Texturing rules fill from the biome and geology, so grass grows where the grass slot shows
    /// and thins out across the dirt fringe. Tiles without a cover map (not yet Auto-Painted) get none. How the grass looks is set
    /// on the grass material, for every tile at once. Ground flowers and mushrooms are drawn with it (GroundFloraTable).
    /// </summary>
    [RequireComponent(typeof(Terrain))]
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(1000)]
    public sealed class TerrainGrassRenderer : MonoBehaviour
    {
        private const int LEVELS = 3;
        private const float NEAR_SHARE = 0.25f;     // where the first level ends, as a share of the view distance
        private const float MIDDLE_SHARE = 0.55f;   // and the second
        private const float RELEASE_METRES = 32f;   // how far past the view distance a tile gives its buffers back
        private const float ROOT_EMBED = 0.025f;
        private const float CULL_HEIGHTS = 2.2f;    // the tallest blades worth keeping when their root is out of view, in blade heights
        private const int BLADE_STRIDE = 32;
        private const int THREAD_GROUP_SIZE = 8;
        private const int INSTANCE_COUNT_OFFSET = 4;
        private const string KERNEL_NAME = "GenerateGrass";
        private const string GRASS_SHADER_NAME = "Ninth Age/Grass";

        private static readonly int[] SEGMENTS = { 4, 2, 1 };   // joints along a blade at each level

        private static readonly int HEIGHTMAP_ID = Shader.PropertyToID("_Heightmap");
        private static readonly int COVER_ID = Shader.PropertyToID("_NATileCover");
        private static readonly int WORLD_OFFSET_ID = Shader.PropertyToID("_NAWorldOffset");
        private static readonly int WEATHER_WIND_ID = Shader.PropertyToID("_NAWind");
        private static readonly int HOLES_ID = Shader.PropertyToID("_Holes");
        private static readonly int BLADES_ID = Shader.PropertyToID("_Blades");
        private static readonly int SIZE_ID = Shader.PropertyToID("_TerrainSize");
        private static readonly int ORIGIN_ID = Shader.PropertyToID("_TerrainOrigin");
        private static readonly int CAMERA_ID = Shader.PropertyToID("_CameraPosition");
        private static readonly int GRID_ID = Shader.PropertyToID("_GridWindow");
        private static readonly int PLANES_ID = Shader.PropertyToID("_FrustumPlanes");
        private static readonly int GENERATION_ID = Shader.PropertyToID("_GrassGeneration");
        private static readonly int DISTANCES_ID = Shader.PropertyToID("_GrassDistances");
        private static readonly int HEIGHT_WIDTH_ID = Shader.PropertyToID("_GrassHeightWidth");
        private static readonly int SHAPE_ID = Shader.PropertyToID("_GrassShape");
        private static readonly int WIND_ID = Shader.PropertyToID("_GrassWind");
        private static readonly int DRAW_ID = Shader.PropertyToID("_GrassDraw");

        // Settings on the grass material.
        private static readonly int SPACING_ID = Shader.PropertyToID("_GrassSpacing");
        private static readonly int VIEW_DISTANCE_ID = Shader.PropertyToID("_GrassViewDistance");
        private static readonly int HEIGHT_MIN_ID = Shader.PropertyToID("_GrassHeightMin");
        private static readonly int HEIGHT_MAX_ID = Shader.PropertyToID("_GrassHeightMax");
        private static readonly int WIDTH_MIN_ID = Shader.PropertyToID("_GrassWidthMin");
        private static readonly int WIDTH_MAX_ID = Shader.PropertyToID("_GrassWidthMax");
        private static readonly int BEND_MIN_ID = Shader.PropertyToID("_GrassBendMin");
        private static readonly int BEND_MAX_ID = Shader.PropertyToID("_GrassBendMax");
        private static readonly int TUFTING_ID = Shader.PropertyToID("_GrassTufting");
        private static readonly int HEIGHT_VARIATION_ID = Shader.PropertyToID("_GrassHeightVariation");
        private static readonly int WIND_ANGLE_ID = Shader.PropertyToID("_WindAngle");
        private static readonly int WIND_STRENGTH_ID = Shader.PropertyToID("_WindStrength");

        [SerializeField] private ComputeShader _generationShader;
        [SerializeField] private Material _grassMaterial;

        private readonly GraphicsBuffer[] _blades = new GraphicsBuffer[LEVELS];
        private readonly MaterialPropertyBlock[] _properties = new MaterialPropertyBlock[LEVELS];
        private readonly float[] _ends = new float[LEVELS];   // where each level ends, in metres
        private readonly Plane[] _planes = new Plane[6];
        private readonly Vector4[] _planeVectors = new Vector4[6];
        private Terrain _terrain;
        private TerrainTilePaint _paint;
        private GroundFloraDrawer _flora;
        private GraphicsBuffer _indices;
        private GraphicsBuffer _arguments;
        private int _kernel;

        private void OnEnable()
        {
            _terrain = GetComponent<Terrain>();
            _paint = GetComponent<TerrainTilePaint>();
        }

#if UNITY_EDITOR
        /// <summary>Assigns the generation compute shader and the grass material (terrain export).</summary>
        public void EditorAssign(ComputeShader generationShader, Material grassMaterial)
        {
            _generationShader = generationShader;
            _grassMaterial = grassMaterial;
        }
#endif

        // Room for the blades of a level. Between the round shape and the thinning, even a view all round fills less than half of its cells.
        private static int Capacity(float radius, float cell)
        {
            int side = Mathf.CeilToInt(2f * radius / cell) + 2;
            return side * side / 2;
        }

        private bool TryInitialize(float spacing)
        {
            if (!_generationShader.HasKernel(KERNEL_NAME))
                return false;

            if (!SystemInfo.supportsComputeShaders ||
                !SystemInfo.supportsIndirectArgumentsBuffer ||
                !SystemInfo.supportsInstancing ||
                SystemInfo.graphicsShaderLevel < 45 ||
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

                // Two vertices at every joint from the root up and one at the tip, the same numbering at every level.
                var commands = new GraphicsBuffer.IndirectDrawIndexedArgs[LEVELS];
                int count = 0;
                for (int level = 0; level < LEVELS; level++)
                {
                    commands[level].startIndex = (uint)count;
                    commands[level].indexCountPerInstance = (uint)(6 * SEGMENTS[level] - 3);
                    count += 6 * SEGMENTS[level] - 3;
                }
                var indices = new ushort[count];
                int next = 0;
                foreach (int segments in SEGMENTS)
                {
                    for (int joint = 0; joint < segments; joint++)
                    {
                        int left = 2 * joint;
                        indices[next++] = (ushort)left;
                        indices[next++] = (ushort)(left + 1);
                        indices[next++] = (ushort)(left + 2);
                        if (joint == segments - 1)
                            break;
                        indices[next++] = (ushort)(left + 1);
                        indices[next++] = (ushort)(left + 3);
                        indices[next++] = (ushort)(left + 2);
                    }
                }
                _indices = new GraphicsBuffer(GraphicsBuffer.Target.Index, count, sizeof(ushort));
                _indices.SetData(indices);
                _arguments = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments,
                    LEVELS, GraphicsBuffer.IndirectDrawIndexedArgs.size);
                _arguments.SetData(commands);

                for (int level = 0; level < LEVELS; level++)
                {
                    _blades[level] = new GraphicsBuffer(GraphicsBuffer.Target.Append,
                        Capacity(_ends[level], spacing * (1 << level)), BLADE_STRIDE);
                    _properties[level] = new MaterialPropertyBlock();
                    _properties[level].SetBuffer(BLADES_ID, _blades[level]);
                    _properties[level].SetVector(DRAW_ID, new Vector4(SEGMENTS[level], ROOT_EMBED, 0f, 0f));
                }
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
                _terrain == null || !_terrain.isActiveAndEnabled ||
                _generationShader == null || _grassMaterial == null)
                return;

            Camera camera = Camera.main;
            if (camera == null)
                return;

            TerrainData data = _terrain.terrainData;
            if (data == null)
                return;

            if (_paint == null)
                _paint = GetComponent<TerrainTilePaint>();
            if (_paint == null || _paint.Cover == null)
                return;

            Transform terrainTransform = _terrain.transform;
            if (terrainTransform.rotation != Quaternion.identity ||
                terrainTransform.lossyScale != Vector3.one)
                return;

            Vector3 size = data.size;
            if (size.x <= 0f || size.y <= 0f || size.z <= 0f)
                return;

            // The settings are missing until the shader that has them is in the project.
            if (!_grassMaterial.HasProperty(VIEW_DISTANCE_ID))
                return;
            float spacing = _grassMaterial.GetFloat(SPACING_ID);
            float viewDistance = _grassMaterial.GetFloat(VIEW_DISTANCE_ID);

            Vector3 origin = terrainTransform.position;
            Vector3 cameraPosition = camera.transform.position;
            Vector3 localCamera = cameraPosition - origin;
            float outsideX = Mathf.Max(-localCamera.x, localCamera.x - size.x, 0f);
            float outsideZ = Mathf.Max(-localCamera.z, localCamera.z - size.z, 0f);
            float outside = Mathf.Sqrt(outsideX * outsideX + outsideZ * outsideZ);
            if (outside >= viewDistance)
            {
                if (outside > viewDistance + RELEASE_METRES)
                    ReleaseBuffers();
                return;
            }

            RenderTexture heightmap = data.heightmapTexture;
            Texture holes = data.holesTexture;
            if (heightmap == null || holes == null)
                return;

            _ends[0] = viewDistance * NEAR_SHARE;
            _ends[1] = viewDistance * MIDDLE_SHARE;
            _ends[2] = viewDistance;
            if (_arguments != null && (_blades[0].count != Capacity(_ends[0], spacing) ||
                                       _blades[2].count != Capacity(_ends[2], spacing * 4f)))
                ReleaseBuffers();
            if (_arguments == null && !TryInitialize(spacing))
                return;

            float heightMax = _grassMaterial.GetFloat(HEIGHT_MAX_ID);
            float margin = Mathf.Max(0.5f, heightMax * CULL_HEIGHTS);

            // The ground the camera can see within the view distance lies between the camera and the far corners of its view.
            Vector3 seenMin = cameraPosition, seenMax = cameraPosition;
            for (int corner = 0; corner < 4; corner++)
            {
                Vector3 point = camera.ViewportToWorldPoint(new Vector3(corner & 1, corner >> 1, viewDistance));
                seenMin = Vector3.Min(seenMin, point);
                seenMax = Vector3.Max(seenMax, point);
            }
            seenMin -= origin + Vector3.one * margin;
            seenMax -= origin - Vector3.one * margin;

            GeometryUtility.CalculateFrustumPlanes(camera, _planes);
            for (int i = 0; i < _planes.Length; i++)
            {
                Vector3 n = _planes[i].normal;
                _planeVectors[i] = new Vector4(n.x, n.y, n.z, _planes[i].distance);
            }

            BindTile(_kernel, heightmap, holes);
            _generationShader.SetVector(WORLD_OFFSET_ID, Shader.GetGlobalVector(WORLD_OFFSET_ID));
            _generationShader.SetVector(SIZE_ID, new Vector4(size.x, size.y, size.z, 0f));
            _generationShader.SetVector(ORIGIN_ID, new Vector4(origin.x, origin.y, origin.z, 0f));
            float pixel = 2f / (camera.projectionMatrix.m11 * camera.pixelHeight);
            _generationShader.SetVector(CAMERA_ID, new Vector4(cameraPosition.x, cameraPosition.y, cameraPosition.z, pixel));
            _generationShader.SetVectorArray(PLANES_ID, _planeVectors);
            _generationShader.SetVector(DISTANCES_ID, new Vector4(_ends[0], _ends[1], _ends[2], 0f));
            _generationShader.SetVector(HEIGHT_WIDTH_ID, new Vector4(_grassMaterial.GetFloat(HEIGHT_MIN_ID), heightMax,
                _grassMaterial.GetFloat(WIDTH_MIN_ID), _grassMaterial.GetFloat(WIDTH_MAX_ID)));
            _generationShader.SetVector(SHAPE_ID, new Vector4(_grassMaterial.GetFloat(BEND_MIN_ID), _grassMaterial.GetFloat(BEND_MAX_ID),
                _grassMaterial.GetFloat(TUFTING_ID), _grassMaterial.GetFloat(HEIGHT_VARIATION_ID)));

            // Weather sets the wind for water and grass alike with the global vector _NAWind: x = strength, y = 1 once it does,
            // zw = the direction it blows towards (grass only; each lake keeps its own direction).
            Vector4 weather = Shader.GetGlobalVector(WEATHER_WIND_ID);
            bool weatherWind = weather.y > 0.5f;
            float strength = weatherWind ? weather.x : _grassMaterial.GetFloat(WIND_STRENGTH_ID);
            float angle = _grassMaterial.GetFloat(WIND_ANGLE_ID) * Mathf.Deg2Rad;
            Vector2 towards = weatherWind ? new Vector2(weather.z, weather.w) : new Vector2(Mathf.Sin(angle), Mathf.Cos(angle));
            _generationShader.SetVector(WIND_ID, new Vector4(towards.x, towards.y, strength, Time.time));

            for (int level = 0; level < LEVELS; level++)
                DrawLevel(level, spacing, margin, camera, origin, size, seenMin, seenMax);
            DrawFlora(margin, camera, origin, size, seenMin, seenMax, heightmap, holes);
        }

        // The tile's maps, for one of the kernels.
        private void BindTile(int kernel, Texture heightmap, Texture holes)
        {
            _generationShader.SetTexture(kernel, HEIGHTMAP_ID, heightmap);
            _generationShader.SetTexture(kernel, COVER_ID, _paint.Cover);
            _generationShader.SetTexture(kernel, HOLES_ID, holes);
            _paint.BindRoad(_generationShader, kernel);
            _paint.BindTurf(_generationShader, kernel);
        }

        // Sets the grid of cells the camera can see within a distance, and gives how many thread groups cover it. False when it sees none.
        private bool SetWindow(float cell, float radius, float margin, Camera camera, Vector3 origin, Vector3 size, Vector3 seenMin, Vector3 seenMax, out Vector3Int groups, out Bounds bounds)
        {
            groups = default;
            bounds = new Bounds();
            Vector3 localCamera = camera.transform.position - origin;
            float minX = Mathf.Max(localCamera.x - radius, seenMin.x, 0f), maxX = Mathf.Min(localCamera.x + radius, seenMax.x, size.x);
            float minZ = Mathf.Max(localCamera.z - radius, seenMin.z, 0f), maxZ = Mathf.Min(localCamera.z + radius, seenMax.z, size.z);
            if (minX >= maxX || minZ >= maxZ)
                return false;

            Vector3 reach = new Vector3(margin, margin, margin);
            bounds.SetMinMax(origin + new Vector3(minX, 0f, minZ) - reach, origin + new Vector3(maxX, size.y, maxZ) + reach);
            if (!GeometryUtility.TestPlanesAABB(_planes, bounds))
                return false;

            int x0 = Mathf.FloorToInt(minX / cell), z0 = Mathf.FloorToInt(minZ / cell);
            int countX = Mathf.CeilToInt(maxX / cell) - x0, countZ = Mathf.CeilToInt(maxZ / cell) - z0;
            _generationShader.SetVector(GRID_ID, new Vector4(x0, z0, countX, countZ));
            groups = new Vector3Int((countX + THREAD_GROUP_SIZE - 1) / THREAD_GROUP_SIZE, (countZ + THREAD_GROUP_SIZE - 1) / THREAD_GROUP_SIZE, 1);
            return true;
        }

        // Runs after the grass, which has set the camera and the wind.
        private void DrawFlora(float margin, Camera camera, Vector3 origin, Vector3 size, Vector3 seenMin, Vector3 seenMax, Texture heightmap, Texture holes)
        {
            TerrainPaintTables tables = _paint.Tables;
            if (tables == null || tables.GroundFlora == null || tables.GroundFlora.IsEmpty || _paint.Control == null || _paint.Weights == null)
                return;
            int kernel = GroundFloraDrawer.FindKernel(_generationShader);
            if (kernel < 0 || !SetWindow(GroundFloraDrawer.SPACING, GroundFloraDrawer.VIEW_DISTANCE, margin, camera, origin, size, seenMin, seenMax, out Vector3Int groups, out Bounds bounds))
                return;
            BindTile(kernel, heightmap, holes);
            _flora ??= new GroundFloraDrawer();
            _flora.Draw(_generationShader, kernel, groups, _paint, camera, gameObject.layer, origin, bounds);
        }

        private void DrawLevel(int level, float spacing, float margin, Camera camera, Vector3 origin, Vector3 size, Vector3 seenMin, Vector3 seenMax)
        {
            float cell = spacing * (1 << level);
            if (!SetWindow(cell, _ends[level], margin, camera, origin, size, seenMin, seenMax, out Vector3Int groups, out Bounds bounds))
                return;

            _blades[level].SetCounterValue(0);
            _generationShader.SetBuffer(_kernel, BLADES_ID, _blades[level]);
            _generationShader.SetVector(GENERATION_ID, new Vector4(spacing, level, margin, ROOT_EMBED));
            _generationShader.Dispatch(_kernel, groups.x, groups.y, groups.z);
            GraphicsBuffer.CopyCount(_blades[level], _arguments,
                level * GraphicsBuffer.IndirectDrawIndexedArgs.size + INSTANCE_COUNT_OFFSET);

            _properties[level].SetVector(ORIGIN_ID, new Vector4(origin.x, origin.y, origin.z, 0f));
            RenderParams renderParams = new RenderParams(_grassMaterial)
            {
                camera = camera,
                layer = gameObject.layer,
                worldBounds = bounds,
                matProps = _properties[level],
                shadowCastingMode = ShadowCastingMode.Off,
                receiveShadows = false,
                lightProbeUsage = LightProbeUsage.Off,
                reflectionProbeUsage = ReflectionProbeUsage.Off,
                motionVectorMode = MotionVectorGenerationMode.ForceNoMotion
            };
            Graphics.RenderPrimitivesIndexedIndirect(renderParams,
                MeshTopology.Triangles, _indices, _arguments, 1, level);
        }

        private void OnDisable()
        {
            ReleaseBuffers();
        }

        private void ReleaseBuffers()
        {
            for (int level = 0; level < LEVELS; level++)
            {
                _blades[level]?.Dispose();
                _blades[level] = null;
                _properties[level] = null;
            }
            _indices?.Dispose();
            _arguments?.Dispose();
            _indices = null;
            _arguments = null;
            _flora?.Dispose();
            _flora = null;
        }
    }
}
