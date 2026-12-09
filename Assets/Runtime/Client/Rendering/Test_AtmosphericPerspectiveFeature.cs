using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Game.Client.Rendering
{
    public sealed class Test_AtmosphericPerspectiveFeature : ScriptableRendererFeature
    {
        private static readonly int FOG_ID =
            Shader.PropertyToID("_NinthAgeAtmosphericFog");
        private static readonly int SKY_ID =
            Shader.PropertyToID("_NinthAgeCloudSkyLight");
        private static readonly int LOCAL_DENSITY_ID = Shader.PropertyToID("_NinthAgeLocalFogDensity");

        [SerializeField] private Material _atmosphericMaterial;
        [SerializeField] private Material _localFogInjectionMaterial;
        [SerializeField] private ComputeShader _localFogIntegration;
        [SerializeField, Range(8, 24)] private int _localFogPixelSize = 12;
        [SerializeField, Range(32, 64)] private int _localFogSlices = 64;
        private AtmosphericPass _pass;

        public override void Create()
        {
            _pass?.Release();
            _pass = new AtmosphericPass
            {
                renderPassEvent = RenderPassEvent.AfterRenderingSkybox
            };
            _pass.ConfigureInput(ScriptableRenderPassInput.Depth);
        }

        public override void AddRenderPasses(ScriptableRenderer renderer,
            ref RenderingData renderingData)
        {
            if (_pass == null || _atmosphericMaterial == null ||
                _atmosphericMaterial.shader == null ||
                _atmosphericMaterial.shader.name != "Ninth Age/Atmospheric Perspective" ||
                _atmosphericMaterial.FindPass("AtmosphericOpaque") != 0)
            {
                _pass?.Release();
                return;
            }

            var data = renderingData.cameraData;
            var camera = data.camera;
            var fog = Shader.GetGlobalVector(FOG_ID);
            bool analytic = fog.z >= 0.5f && fog.x > 0f;
            bool local = Shader.GetGlobalVector(LOCAL_DENSITY_ID).w > 0f &&
                _localFogInjectionMaterial != null && _localFogInjectionMaterial.shader != null &&
                _localFogInjectionMaterial.shader.name == "Ninth Age/Local Fog Injection" &&
                _localFogInjectionMaterial.FindPass("InjectLocalFog") == 0 &&
                _localFogIntegration != null && _localFogIntegration.HasKernel("IntegrateLocalFog");
            if (camera == null || camera.cameraType != CameraType.Game ||
                camera.orthographic || data.renderType != CameraRenderType.Base ||
                fog.w < 0.5f || (!analytic && !local) ||
                Shader.GetGlobalVector(SKY_ID).w < 0.5f)
            {
                _pass.Release();
                return;
            }

            _pass.Material = _atmosphericMaterial;
            _pass.InjectionMaterial = _localFogInjectionMaterial;
            _pass.Integration = _localFogIntegration;
            _pass.PixelSize = _localFogPixelSize;
            _pass.Slices = _localFogSlices;
            renderer.EnqueuePass(_pass);
        }

        protected override void Dispose(bool disposing)
        {
            _pass?.Release();
            _pass = null;
        }

        private sealed class AtmosphericPass : ScriptableRenderPass
        {
            private static readonly int BLIT_SCALE_BIAS_ID =
                Shader.PropertyToID("_BlitScaleBias");
            private static readonly int DEPTH_ID =
                Shader.PropertyToID("_NinthAgeAtmosphericDepth");
            private static readonly int SIZE_ID =
                Shader.PropertyToID("_NinthAgeAtmosphericSize");
            private static readonly int OPTICS_ID = Shader.PropertyToID("_NinthAgeLocalFogOptics");
            private static readonly int NOISE_ID = Shader.PropertyToID("_NinthAgeLocalFogNoise");
            private static readonly int ORIGIN_ID = Shader.PropertyToID("_NinthAgeLocalFogTerrainOrigin");
            private static readonly int TERRAIN_SIZE_ID = Shader.PropertyToID("_NinthAgeLocalFogTerrainSize");
            private static readonly int HEIGHTMAP_ID = Shader.PropertyToID("_NinthAgeLocalFogHeightmap");
            private static readonly int COOKIE_ID = Shader.PropertyToID("_NinthAgeLocalFogCloudCookie");
            private static readonly int COOKIE_STATE_ID = Shader.PropertyToID("_NinthAgeLocalFogCloudCookieState");
            private static readonly int COOKIE_MATRIX_ID = Shader.PropertyToID("_NinthAgeLocalFogWorldToCookieUV");
            private static readonly int GRID_ID = Shader.PropertyToID("_NinthAgeLocalFogGrid");
            private static readonly int FOG_DEPTH_ID = Shader.PropertyToID("_NinthAgeLocalFogDepth");
            private static readonly int LIGHTING_ID = Shader.PropertyToID("_NinthAgeLocalFogLighting");
            private static readonly int COMBINED_ID = Shader.PropertyToID("_NinthAgeLocalFogCombined");
            private static readonly int LOCAL_ID = Shader.PropertyToID("_NinthAgeLocalFogLocal");
            private static readonly int AMBIENT_ID = Shader.PropertyToID("_NinthAgeLocalFogAmbient");
            private static readonly int TIME_ID = Shader.PropertyToID("_NinthAgeLocalFogTime");
            private static readonly int INV_VP_ID = Shader.PropertyToID("_NinthAgeLocalFogInvVP");
            private static readonly int CAMERA_ID = Shader.PropertyToID("_NinthAgeLocalFogCamera");
            private static readonly int HORIZON_ID = Shader.PropertyToID("_NinthAgeCloudHorizonLight");
            private readonly MaterialPropertyBlock _properties = new();
            private readonly MaterialPropertyBlock _lightingProperties = new();
            private RenderTexture _terrainSource, _cloudCookieSource;
            private RTHandle _terrainHandle, _cloudCookieHandle;
            private bool _formatWarning, _cookieWarning;

            public Material Material { get; set; }
            public Material InjectionMaterial { get; set; }
            public ComputeShader Integration { get; set; }
            public int PixelSize { get; set; }
            public int Slices { get; set; }

            private sealed class PassData
            {
                public Material Material;
                public MaterialPropertyBlock Properties;
                public TextureHandle Depth;
                public Vector4 Size;
                public TextureHandle FogCombined, FogLocal;
                public Vector4 FogGrid, FogDepth;
            }

            private sealed class LightingData
            {
                public Material Material;
                public MaterialPropertyBlock Properties;
                public TextureHandle Terrain, Cookie;
                public Vector4 Grid, Depth, Density, Optics, Noise, Origin, Size, Ambient, Camera, CookieState;
                public Matrix4x4 InvVP, CookieMatrix;
                public float Time;
            }

            private sealed class IntegrationData
            {
                public ComputeShader Shader;
                public int Kernel, GroupsX, GroupsY;
                public TextureHandle Lighting, Combined, Local;
                public Vector4 Grid, Depth, Camera, Atmosphere, Sky, Horizon;
                public Matrix4x4 InvVP;
            }

            public void Release()
            {
                _terrainHandle?.Release();
                _cloudCookieHandle?.Release();
                _terrainHandle = _cloudCookieHandle = null;
                _terrainSource = _cloudCookieSource = null;
            }

            private static bool Finite(Vector4 value)
            {
                return float.IsFinite(value.x) && float.IsFinite(value.y) &&
                    float.IsFinite(value.z) && float.IsFinite(value.w);
            }

            private static bool Finite(Matrix4x4 value)
            {
                return Finite(value.GetColumn(0)) && Finite(value.GetColumn(1)) &&
                    Finite(value.GetColumn(2)) && Finite(value.GetColumn(3));
            }

            private void RecordLocalFog(RenderGraph graph, ContextContainer frameData,
                UniversalResourceData resources, UniversalCameraData cameraData,
                LocalFogFrameData frame)
            {
                var fog = Shader.GetGlobalVector(FOG_ID);
                var density = Shader.GetGlobalVector(LOCAL_DENSITY_ID);
                var optics = Shader.GetGlobalVector(OPTICS_ID);
                if (fog.w < 0.5f || density.w <= 0f || Shader.GetGlobalVector(SKY_ID).w < 0.5f ||
                    InjectionMaterial == null || InjectionMaterial.shader == null ||
                    InjectionMaterial.shader.name != "Ninth Age/Local Fog Injection" ||
                    InjectionMaterial.FindPass("InjectLocalFog") != 0 || Integration == null ||
                    !Integration.HasKernel("IntegrateLocalFog"))
                {
                    Release();
                    return;
                }
                if (!SystemInfo.supportsComputeShaders ||
                    !SystemInfo.IsFormatSupported(GraphicsFormat.R16G16B16A16_SFloat, GraphicsFormatUsage.Render) ||
                    !SystemInfo.IsFormatSupported(GraphicsFormat.R16G16B16A16_SFloat, GraphicsFormatUsage.LoadStore))
                {
                    if (!_formatWarning)
                        Debug.LogWarning("Local fog requires compute and RGBA16 float render/load-store support.");
                    _formatWarning = true;
                    Release();
                    return;
                }
                var desc = cameraData.cameraTargetDescriptor;
                var camera = cameraData.camera;
                int tile = Mathf.Clamp(PixelSize, 8, 24);
                int nx = (desc.width + tile - 1) / tile;
                int ny = (desc.height + tile - 1) / tile;
                int nz = Mathf.Clamp(Slices, 32, 64);
                int atlasW = nx * 8;
                int atlasH = ny * ((nz + 7) / 8);
                float far = Mathf.Min(camera.farClipPlane, Mathf.Clamp(optics.w, 10f, 500f));
                if (!float.IsFinite(far) || far <= 0f || atlasW > SystemInfo.maxTextureSize ||
                    atlasH > SystemInfo.maxTextureSize)
                {
                    Release();
                    return;
                }
                var grid = new Vector4(nx, ny, nz, 8f);
                var depth = new Vector4(far, Mathf.Log(1f + far), 1f / far, 1f);
                var origin = Shader.GetGlobalVector(ORIGIN_ID);
                var size = Shader.GetGlobalVector(TERRAIN_SIZE_ID);
                var terrain = Shader.GetGlobalTexture(HEIGHTMAP_ID) as RenderTexture;
                if (origin.w < 0.5f || !Finite(origin) || !Finite(size) ||
                    size.x <= 0f || size.y <= 0f || size.z <= 0f || terrain == null || !terrain.IsCreated())
                {
                    terrain = null;
                    origin = Vector4.zero;
                    size = new Vector4(0f, 0f, 0f, float.IsFinite(size.w) ? size.w : 1f);
                }
                if (_terrainSource != terrain)
                {
                    _terrainHandle?.Release();
                    _terrainHandle = terrain != null ? RTHandles.Alloc(terrain, false) : null;
                    _terrainSource = terrain;
                }
                var terrainTexture = _terrainHandle != null ? graph.ImportTexture(_terrainHandle) : default;
                if (!terrainTexture.IsValid()) origin.w = 0f;

                var lightData = frameData.Get<UniversalLightData>();
                var published = Shader.GetGlobalTexture(COOKIE_ID) as RenderTexture;
                var state = Shader.GetGlobalVector(COOKIE_STATE_ID);
                var cookieState = new Vector4(0f, 1f, 0f, 0f);
                var cookieMatrix = Matrix4x4.identity;
                RenderTexture source = null;
                int index = lightData.mainLightIndex;
                if (index >= 0 && index < lightData.visibleLights.Length)
                {
                    var visible = lightData.visibleLights[index];
                    var sun = visible.light;
                    if (sun != null && sun == RenderSettings.sun &&
                        visible.lightType == LightType.Directional && state.x >= 0.5f)
                    {
                        cookieState.y = float.IsFinite(state.y) ? Mathf.Clamp01(state.y) : 1f;
                        if (published != null && published.IsCreated() && sun.cookie == published &&
                            published.graphicsFormat == GraphicsFormat.R8G8B8A8_UNorm &&
                            sun.TryGetComponent<UniversalAdditionalLightData>(out var mapping))
                        {
                            var cookieSize = mapping.lightCookieSize;
                            var offset = mapping.lightCookieOffset;
                            if (float.IsFinite(cookieSize.x) && float.IsFinite(cookieSize.y) &&
                                cookieSize.x > 0f && cookieSize.y > 0f &&
                                float.IsFinite(offset.x) && float.IsFinite(offset.y))
                            {
                                var uv = Matrix4x4.Scale(new Vector3(1f / cookieSize.x, 1f / cookieSize.y, 1f));
                                uv.SetColumn(3, new Vector4(0.5f - offset.x / cookieSize.x,
                                    0.5f - offset.y / cookieSize.y, 0f, 1f));
                                cookieMatrix = uv * visible.localToWorldMatrix.inverse;
                                if (Finite(cookieMatrix)) source = published;
                                else cookieMatrix = Matrix4x4.identity;
                            }
                        }
                    }
                }
                TextureHandle cookieTexture = default;
                try
                {
                    if (_cloudCookieSource != source)
                    {
                        _cloudCookieHandle?.Release();
                        _cloudCookieHandle = null;
                        _cloudCookieSource = null;
                        if (source != null)
                        {
                            _cloudCookieHandle = RTHandles.Alloc(source, false);
                            _cloudCookieSource = source;
                        }
                    }
                    if (_cloudCookieHandle != null)
                        cookieTexture = graph.ImportTexture(_cloudCookieHandle);
                    if (cookieTexture.IsValid()) cookieState.x = 1f;
                }
                catch (System.Exception exception)
                {
                    _cloudCookieHandle?.Release();
                    _cloudCookieHandle = null;
                    _cloudCookieSource = null;
                    if (!_cookieWarning) Debug.LogWarning($"Local fog cloud cookie import failed: {exception.Message}");
                    _cookieWarning = true;
                }

                var textureDesc = new TextureDesc(atlasW, atlasH)
                {
                    name = "Local Fog Lighting", format = GraphicsFormat.R16G16B16A16_SFloat,
                    depthBufferBits = DepthBits.None, msaaSamples = MSAASamples.None,
                    filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, clearBuffer = false
                };
                var lighting = graph.CreateTexture(textureDesc);
                textureDesc.enableRandomWrite = true;
                textureDesc.name = "Local Fog Combined";
                var combined = graph.CreateTexture(textureDesc);
                textureDesc.name = "Local Fog Local";
                var local = graph.CreateTexture(textureDesc);
                var invVP = (cameraData.GetGPUProjectionMatrix() * cameraData.GetViewMatrix()).inverse;
                var cameraPosition = camera.transform.position;
                var cameraVector = new Vector4(cameraPosition.x, cameraPosition.y, cameraPosition.z, 0f);
                var ambient = RenderSettings.ambientEquatorColor.linear;
                using (var builder = graph.AddRasterRenderPass<LightingData>("Local Fog Lighting", out var d))
                {
                    d.Material = InjectionMaterial; d.Properties = _lightingProperties;
                    d.Terrain = terrainTexture; d.Cookie = cookieTexture;
                    d.Grid = grid; d.Depth = depth; d.Density = density; d.Optics = optics;
                    d.Noise = Shader.GetGlobalVector(NOISE_ID); d.Origin = origin; d.Size = size;
                    d.Ambient = new Vector4(ambient.r, ambient.g, ambient.b, 0f);
                    d.Camera = cameraVector; d.InvVP = invVP; d.Time = Time.time;
                    d.CookieState = cookieState; d.CookieMatrix = cookieMatrix;
                    if (terrainTexture.IsValid()) builder.UseTexture(terrainTexture, AccessFlags.Read);
                    if (cookieTexture.IsValid()) builder.UseTexture(cookieTexture, AccessFlags.Read);
                    if (resources.mainShadowsTexture.IsValid()) builder.UseTexture(resources.mainShadowsTexture, AccessFlags.Read);
                    if (resources.additionalShadowsTexture.IsValid()) builder.UseTexture(resources.additionalShadowsTexture, AccessFlags.Read);
                    builder.UseAllGlobalTextures(true);
                    builder.SetRenderAttachment(lighting, 0, AccessFlags.WriteAll);
                    builder.SetRenderFunc(static (LightingData p, RasterGraphContext ctx) =>
                    {
                        var b = p.Properties; b.Clear();
                        b.SetVector(BLIT_SCALE_BIAS_ID, new Vector4(1f, 1f, 0f, 0f));
                        b.SetVector(GRID_ID, p.Grid); b.SetVector(FOG_DEPTH_ID, p.Depth);
                        b.SetVector(LOCAL_DENSITY_ID, p.Density); b.SetVector(OPTICS_ID, p.Optics);
                        b.SetVector(NOISE_ID, p.Noise); b.SetVector(ORIGIN_ID, p.Origin);
                        b.SetVector(TERRAIN_SIZE_ID, p.Size);
                        b.SetTexture(HEIGHTMAP_ID, p.Terrain.IsValid() ? (Texture)p.Terrain : Texture2D.blackTexture);
                        b.SetVector(AMBIENT_ID, p.Ambient); b.SetFloat(TIME_ID, p.Time);
                        b.SetMatrix(INV_VP_ID, p.InvVP); b.SetVector(CAMERA_ID, p.Camera);
                        b.SetTexture(COOKIE_ID, p.Cookie.IsValid() ? (Texture)p.Cookie : Texture2D.whiteTexture);
                        b.SetVector(COOKIE_STATE_ID, p.CookieState); b.SetMatrix(COOKIE_MATRIX_ID, p.CookieMatrix);
                        ctx.cmd.DrawProcedural(Matrix4x4.identity, p.Material, 0, MeshTopology.Triangles, 3, 1, b);
                    });
                }
                using (var builder = graph.AddComputePass<IntegrationData>("Local Fog Integrate", out var d))
                {
                    d.Shader = Integration; d.Kernel = Integration.FindKernel("IntegrateLocalFog");
                    d.GroupsX = (nx + 7) / 8; d.GroupsY = (ny + 7) / 8;
                    d.Lighting = lighting; d.Combined = combined; d.Local = local;
                    d.Grid = grid; d.Depth = depth; d.Camera = cameraVector; d.InvVP = invVP;
                    d.Atmosphere = fog; d.Sky = Shader.GetGlobalVector(SKY_ID);
                    d.Horizon = Shader.GetGlobalVector(HORIZON_ID);
                    builder.UseTexture(lighting, AccessFlags.Read);
                    builder.UseTexture(combined, AccessFlags.WriteAll);
                    builder.UseTexture(local, AccessFlags.WriteAll);
                    builder.SetRenderFunc(static (IntegrationData p, ComputeGraphContext ctx) =>
                    {
                        var cmd = ctx.cmd;
                        cmd.SetComputeTextureParam(p.Shader, p.Kernel, LIGHTING_ID, p.Lighting);
                        cmd.SetComputeTextureParam(p.Shader, p.Kernel, COMBINED_ID, p.Combined);
                        cmd.SetComputeTextureParam(p.Shader, p.Kernel, LOCAL_ID, p.Local);
                        cmd.SetComputeVectorParam(p.Shader, GRID_ID, p.Grid);
                        cmd.SetComputeVectorParam(p.Shader, FOG_DEPTH_ID, p.Depth);
                        cmd.SetComputeVectorParam(p.Shader, CAMERA_ID, p.Camera);
                        cmd.SetComputeVectorParam(p.Shader, FOG_ID, p.Atmosphere);
                        cmd.SetComputeVectorParam(p.Shader, SKY_ID, p.Sky);
                        cmd.SetComputeVectorParam(p.Shader, HORIZON_ID, p.Horizon);
                        cmd.SetComputeMatrixParam(p.Shader, INV_VP_ID, p.InvVP);
                        cmd.DispatchCompute(p.Shader, p.Kernel, p.GroupsX, p.GroupsY, 1);
                    });
                }
                frame.Combined = combined; frame.Local = local; frame.Grid = grid; frame.Depth = depth;
            }

            public override void RecordRenderGraph(RenderGraph graph,
                ContextContainer frameData)
            {
                var resources = frameData.Get<UniversalResourceData>();
                var cameraData = frameData.Get<UniversalCameraData>();
                var desc = cameraData.cameraTargetDescriptor;
                var camera = cameraData.camera;
                if (Material == null || camera == null || cameraData.xrRendering ||
                    desc.useDynamicScale || desc.msaaSamples != 1 ||
                    desc.width <= 0 || desc.height <= 0 ||
                    desc.width != camera.pixelWidth || desc.height != camera.pixelHeight ||
                    camera.pixelRect.x != 0f || camera.pixelRect.y != 0f ||
                    !resources.cameraDepthTexture.IsValid() ||
                    !resources.activeColorTexture.IsValid())
                {
                    Release();
                    return;
                }

                var frame = frameData.GetOrCreate<LocalFogFrameData>();
                frame.Reset();
                RecordLocalFog(graph, frameData, resources, cameraData, frame);
                var fog = Shader.GetGlobalVector(FOG_ID);
                if (!(fog.z >= 0.5f && fog.x > 0f) && !frame.IsValid)
                    return;

                using (var builder = graph.AddRasterRenderPass<PassData>(
                    "Atmospheric Perspective", out var data))
                {
                    data.Material = Material;
                    data.Properties = _properties;
                    data.Depth = resources.cameraDepthTexture;
                    data.Size = new Vector4(desc.width, desc.height,
                        1f/desc.width, 1f/desc.height);
                    data.FogCombined = frame.Combined;
                    data.FogLocal = frame.Local;
                    data.FogGrid = frame.Grid;
                    data.FogDepth = frame.Depth;
                    builder.UseTexture(data.Depth, AccessFlags.Read);
                    frame.Declare(builder);
                    builder.SetRenderAttachment(resources.activeColorTexture, 0,
                        AccessFlags.ReadWrite);
                    builder.SetRenderFunc(static (PassData d, RasterGraphContext ctx) =>
                    {
                        d.Properties.Clear();
                        d.Properties.SetVector(BLIT_SCALE_BIAS_ID,
                            new Vector4(1f,1f,0f,0f));
                        d.Properties.SetTexture(DEPTH_ID,(Texture)d.Depth);
                        d.Properties.SetVector(SIZE_ID,d.Size);
                        LocalFogFrameData.Bind(d.Properties, d.FogCombined, d.FogLocal, d.FogGrid, d.FogDepth);
                        ctx.cmd.DrawProcedural(Matrix4x4.identity,d.Material,0,
                            MeshTopology.Triangles,3,1,d.Properties);
                    });
                }
            }
        }
    }
}
