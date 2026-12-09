using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Game.Client.Rendering
{
    public sealed class Test_CloudRendererFeature : ScriptableRendererFeature
    {
        [SerializeField] private Material _cloudMaterial;
        [SerializeField] private bool _referenceFullResolution;
        private CloudPass _pass;

        public override void Create()
        {
            _pass?.ReleaseHistory();
            _pass = new CloudPass
            {
                renderPassEvent = RenderPassEvent.BeforeRenderingTransparents
            };
            _pass.ConfigureInput(ScriptableRenderPassInput.Depth);
        }

        public override void AddRenderPasses(ScriptableRenderer renderer,
            ref RenderingData renderingData)
        {
            if (_pass == null || _cloudMaterial == null || _cloudMaterial.shader == null ||
                _cloudMaterial.shader.name != "Ninth Age/Cloud" ||
                _cloudMaterial.FindPass("CloudFull") != 0 ||
                (!_referenceFullResolution && (_cloudMaterial.FindPass("CloudHalfTrace") != 1 ||
                _cloudMaterial.FindPass("CloudComposite") != 2)))
            {
                _pass?.InvalidateHistory();
                return;
            }

            var camera = renderingData.cameraData.camera;
            if (camera == null || camera.cameraType != CameraType.Game ||
                camera.orthographic ||
                renderingData.cameraData.renderType != CameraRenderType.Base)
            {
                _pass.InvalidateHistory();
                return;
            }

            _pass.Material = _cloudMaterial;
            _pass.ReferenceFullResolution = _referenceFullResolution;
            renderer.EnqueuePass(_pass);
        }

        protected override void Dispose(bool disposing)
        {
            _pass?.ReleaseHistory();
            _pass = null;
        }

        private sealed class CloudPass : ScriptableRenderPass
        {
            private static readonly int FULL_SIZE_ID =
                Shader.PropertyToID("_NinthAgeCloudFullSize");
            private static readonly int HALF_COLOR_ID =
                Shader.PropertyToID("_NinthAgeCloudHalfColor");
            private static readonly int HALF_META_ID =
                Shader.PropertyToID("_NinthAgeCloudHalfMeta");
            private static readonly int BLIT_SCALE_BIAS_ID =
                Shader.PropertyToID("_BlitScaleBias");
            private static readonly int FRAME_ID = Shader.PropertyToID("_NinthAgeCloudFrame");
            private static readonly int HISTORY_VALID_ID = Shader.PropertyToID("_NinthAgeCloudHistoryValid");
            private static readonly int PREVIOUS_VP_ID = Shader.PropertyToID("_NinthAgeCloudPreviousVP");
            private static readonly int PREVIOUS_CAMERA_ID = Shader.PropertyToID("_NinthAgeCloudPreviousCamera");
            private static readonly int PREVIOUS_COLOR_ID = Shader.PropertyToID("_NinthAgeCloudPreviousColor");
            private static readonly int PREVIOUS_META_ID = Shader.PropertyToID("_NinthAgeCloudPreviousMeta");
            private static readonly int BASE_NOISE_ID = Shader.PropertyToID("_CloudBaseNoise");
            private static readonly int DETAIL_NOISE_ID = Shader.PropertyToID("_CloudDetailNoise");
            private static readonly int SUN_LIGHT_ID = Shader.PropertyToID("_NinthAgeCloudSunLight");
            private static readonly int SUN_DIRECTION_ID = Shader.PropertyToID("_NinthAgeCloudSunDirection");
            private static readonly int SKY_LIGHT_ID = Shader.PropertyToID("_NinthAgeCloudSkyLight");
            private static readonly int HORIZON_LIGHT_ID = Shader.PropertyToID("_NinthAgeCloudHorizonLight");
            private static readonly int GROUND_LIGHT_ID = Shader.PropertyToID("_NinthAgeCloudGroundLight");
            private static readonly int[] MATERIAL_FLOAT_IDS =
            {
                Shader.PropertyToID("_CloudCoverage"),
                Shader.PropertyToID("_CloudType"),
                Shader.PropertyToID("_CloudBaseAltitude"),
                Shader.PropertyToID("_CloudThickness"),
                Shader.PropertyToID("_CloudScale"),
                Shader.PropertyToID("_CloudWaterContent"),
                Shader.PropertyToID("_CloudWindDirection"),
                Shader.PropertyToID("_CloudWindSpeed"),
                Shader.PropertyToID("_CloudAmbient"),
                Shader.PropertyToID("_CloudMultipleScattering"),
                Shader.PropertyToID("_CloudDensityTransitionWidth"),
                Shader.PropertyToID("_CloudPrimarySamples"),
                Shader.PropertyToID("_CloudMaxDistance"),
                Shader.PropertyToID("_CloudLightMaxDistance")
            };
            private readonly MaterialPropertyBlock _properties = new();
            private readonly RTHandle[] _historyColor = new RTHandle[2];
            private readonly RTHandle[] _historyMeta = new RTHandle[2];
            private readonly float[] _lastMaterialValues = new float[14];
            private Camera _historyCamera;
            private int _historyWidth, _historyHeight, _historyReadIndex, _lastHistoryFrame, _lastSceneHandle;
            private bool _historyValid, _allocationFailed;
            private float _lastTraceTime;
            private Matrix4x4 _lastVP, _lastProjection;
            private Vector3 _lastCameraPosition;
            private Quaternion _lastCameraRotation;
            private Material _lastMaterial;
            private Texture _lastBaseNoise, _lastDetailNoise;
            private (Vector4, Vector4, Vector4, Vector4, Vector4) _lastLighting;
            private (Vector4, Vector4, Vector4, Vector4) _lastUpper;
            public Material Material { get; set; }
            public bool ReferenceFullResolution { get; set; }

            private sealed class PassData
            {
                public Material Material;
                public MaterialPropertyBlock Properties;
                public Vector4 FullSize, Frame, PreviousCamera;
                public Matrix4x4 PreviousVP;
                public float HistoryValid;
                public TextureHandle HalfColor, HalfMeta, PreviousColor, PreviousMeta;
                public TextureHandle FogCombined, FogLocal;
                public Vector4 FogGrid, FogDepth;
            }

            public void InvalidateHistory()
            {
                _historyValid = false;
            }

            public void ReleaseHistory()
            {
                for (int i = 0; i < 2; i++)
                {
                    _historyColor[i]?.Release();
                    _historyMeta[i]?.Release();
                    _historyColor[i] = null;
                    _historyMeta[i] = null;
                }
                _historyValid = false;
                _historyReadIndex = 0;
                _historyWidth = 0;
                _historyHeight = 0;
                _historyCamera = null;
                _allocationFailed = false;
                _lastMaterial = null;
                _lastBaseNoise = null;
                _lastDetailNoise = null;
                _lastUpper = default;
            }

            private bool EnsureHistory(Camera camera, int width, int height, int halfWidth, int halfHeight)
            {
                if (_historyCamera != camera || _historyWidth != width || _historyHeight != height)
                {
                    ReleaseHistory();
                    _historyCamera = camera;
                    _historyWidth = width;
                    _historyHeight = height;
                    try
                    {
                        for (int i = 0; i < 2; i++)
                        {
                            _historyColor[i] = RTHandles.Alloc(halfWidth, halfHeight,
                                colorFormat: GraphicsFormat.R16G16B16A16_SFloat,
                                filterMode: FilterMode.Point, wrapMode: TextureWrapMode.Clamp,
                                name: $"CloudHistoryColor{i}");
                            _historyMeta[i] = RTHandles.Alloc(halfWidth, halfHeight,
                                colorFormat: GraphicsFormat.R32G32B32A32_SFloat,
                                filterMode: FilterMode.Point, wrapMode: TextureWrapMode.Clamp,
                                name: $"CloudHistoryMeta{i}");
                            if (_historyColor[i] == null || _historyMeta[i] == null)
                                throw new System.InvalidOperationException("Cloud history allocation returned null.");
                        }
                    }
                    catch (System.Exception exception)
                    {
                        ReleaseHistory();
                        _historyCamera = camera;
                        _historyWidth = width;
                        _historyHeight = height;
                        _allocationFailed = true;
                        Debug.LogError($"Cloud history allocation failed: {exception}");
                    }
                }
                return !_allocationFailed;
            }

            private bool SameMaterialAndLighting((Vector4, Vector4, Vector4, Vector4, Vector4) lighting)
            {
                if (_lastMaterial != Material || _lastBaseNoise != Material.GetTexture(BASE_NOISE_ID) ||
                    _lastDetailNoise != Material.GetTexture(DETAIL_NOISE_ID) || !_lastLighting.Equals(lighting) ||
                    !_lastUpper.Equals(CloudLayerSettings.ReadUpper(Material)))
                    return false;
                for (int i = 0; i < MATERIAL_FLOAT_IDS.Length; i++)
                {
                    if (!_lastMaterialValues[i].Equals(Material.GetFloat(MATERIAL_FLOAT_IDS[i])))
                        return false;
                }
                return true;
            }

            private void CaptureMaterialAndLighting((Vector4, Vector4, Vector4, Vector4, Vector4) lighting)
            {
                _lastMaterial = Material;
                _lastBaseNoise = Material.GetTexture(BASE_NOISE_ID);
                _lastDetailNoise = Material.GetTexture(DETAIL_NOISE_ID);
                _lastLighting = lighting;
                _lastUpper = CloudLayerSettings.ReadUpper(Material);
                for (int i = 0; i < MATERIAL_FLOAT_IDS.Length; i++)
                    _lastMaterialValues[i] = Material.GetFloat(MATERIAL_FLOAT_IDS[i]);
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
                    InvalidateHistory();
                    return;
                }

                var fog = frameData.GetOrCreate<LocalFogFrameData>();
                if (ReferenceFullResolution)
                {
                    if (_historyColor[0] != null || _historyColor[1] != null ||
                        _historyMeta[0] != null || _historyMeta[1] != null)
                        ReleaseHistory();
                    using (var builder = graph.AddRasterRenderPass<PassData>("Cloud Full Reference", out var data))
                    {
                        data.Material = Material;
                        data.Properties = _properties;
                        data.FogCombined = fog.Combined;
                        data.FogLocal = fog.Local;
                        data.FogGrid = fog.Grid;
                        data.FogDepth = fog.Depth;
                        builder.UseTexture(resources.cameraDepthTexture, AccessFlags.Read);
                        fog.Declare(builder);
                        builder.SetRenderAttachment(resources.activeColorTexture, 0, AccessFlags.ReadWrite);
                        builder.SetRenderFunc(static (PassData d, RasterGraphContext ctx) =>
                        {
                            d.Properties.Clear();
                            d.Properties.SetVector(BLIT_SCALE_BIAS_ID, new Vector4(1f, 1f, 0f, 0f));
                            LocalFogFrameData.Bind(d.Properties, d.FogCombined, d.FogLocal, d.FogGrid, d.FogDepth);
                            ctx.cmd.DrawProcedural(Matrix4x4.identity, d.Material, 0,
                                MeshTopology.Triangles, 3, 1, d.Properties);
                        });
                    }
                    return;
                }
                if (SystemInfo.supportedRenderTargetCount < 2 ||
                    !SystemInfo.IsFormatSupported(GraphicsFormat.R16G16B16A16_SFloat, GraphicsFormatUsage.Render) ||
                    !SystemInfo.IsFormatSupported(GraphicsFormat.R32G32B32A32_SFloat, GraphicsFormatUsage.Render))
                {
                    InvalidateHistory();
                    return;
                }

                int width = desc.width;
                int height = desc.height;
                int halfWidth = (width + 1) / 2;
                int halfHeight = (height + 1) / 2;
                var fullSize = new Vector4(width, height, 1f / width, 1f / height);
                var lighting = (Shader.GetGlobalVector(SUN_LIGHT_ID),
                    Shader.GetGlobalVector(SUN_DIRECTION_ID), Shader.GetGlobalVector(SKY_LIGHT_ID),
                    Shader.GetGlobalVector(HORIZON_LIGHT_ID), Shader.GetGlobalVector(GROUND_LIGHT_ID));
                bool temporalAvailable = Material.FindPass("CloudTemporal") == 3 &&
                    lighting.Item1.w >= 0.5f && lighting.Item3.w >= 0.5f &&
                    EnsureHistory(camera, width, height, halfWidth, halfHeight);
                if (!temporalAvailable)
                    InvalidateHistory();

                var currentVP = cameraData.GetGPUProjectionMatrix() * cameraData.GetViewMatrix();
                var projection = camera.projectionMatrix;
                var position = camera.transform.position;
                var rotation = camera.transform.rotation;
                int sceneHandle = camera.gameObject.scene.handle;
                int frameCount = Time.frameCount;
                var time = Time.time;
                bool canReadHistory = temporalAvailable && _historyValid &&
                    _lastHistoryFrame + 1 == frameCount && _lastSceneHandle == sceneHandle &&
                    _lastProjection == projection &&
                    Vector3.Distance(_lastCameraPosition, position) <= 250f &&
                    Quaternion.Angle(_lastCameraRotation, rotation) <= 20f &&
                    time >= _lastTraceTime && time - _lastTraceTime <= 0.5f &&
                    SameMaterialAndLighting(lighting);
                var jitter = temporalAvailable ?
                    Mathf.Repeat((frameCount % 1024) * 0.61803398875f, 1f) : 0f;
                var frame = new Vector4(time, jitter, temporalAvailable ? 1f : 0f,
                    canReadHistory ? _lastTraceTime : time);
                var color = graph.CreateTexture(new TextureDesc(halfWidth, halfHeight)
                {
                    name = "Cloud Half Radiance",
                    format = GraphicsFormat.R16G16B16A16_SFloat,
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp,
                    clearBuffer = false
                });
                var meta = graph.CreateTexture(new TextureDesc(halfWidth, halfHeight)
                {
                    name = "Cloud Half Depth and Distance",
                    format = GraphicsFormat.R32G32B32A32_SFloat,
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp,
                    clearBuffer = false
                });
                using (var builder = graph.AddRasterRenderPass<PassData>(
                    "Cloud Half Trace", out var data))
                {
                    data.Material = Material;
                    data.Properties = _properties;
                    data.FullSize = fullSize;
                    data.Frame = frame;
                    builder.UseTexture(resources.cameraDepthTexture, AccessFlags.Read);
                    builder.SetRenderAttachment(color, 0, AccessFlags.WriteAll);
                    builder.SetRenderAttachment(meta, 1, AccessFlags.WriteAll);
                    builder.SetRenderFunc(static (PassData d, RasterGraphContext ctx) =>
                    {
                        d.Properties.Clear();
                        d.Properties.SetVector(FULL_SIZE_ID, d.FullSize);
                        d.Properties.SetVector(BLIT_SCALE_BIAS_ID, new Vector4(1, 1, 0, 0));
                        d.Properties.SetVector(FRAME_ID, d.Frame);
                        ctx.cmd.DrawProcedural(Matrix4x4.identity, d.Material, 1,
                            MeshTopology.Triangles, 3, 1, d.Properties);
                    });
                }
                if (temporalAvailable)
                {
                    int writeIndex = 1 - _historyReadIndex;
                    var writeColor = graph.ImportTexture(_historyColor[writeIndex]);
                    var writeMeta = graph.ImportTexture(_historyMeta[writeIndex]);
                    var previousColor = canReadHistory ? graph.ImportTexture(_historyColor[_historyReadIndex]) : color;
                    var previousMeta = canReadHistory ? graph.ImportTexture(_historyMeta[_historyReadIndex]) : meta;
                    using (var builder = graph.AddRasterRenderPass<PassData>(
                        "Cloud Temporal Resolve", out var data))
                    {
                        data.Material = Material;
                        data.Properties = _properties;
                        data.FullSize = fullSize;
                        data.Frame = frame;
                        data.HalfColor = color;
                        data.HalfMeta = meta;
                        data.PreviousColor = previousColor;
                        data.PreviousMeta = previousMeta;
                        data.HistoryValid = canReadHistory ? 1f : 0f;
                        data.PreviousVP = canReadHistory ? _lastVP : currentVP;
                        var previousPosition = canReadHistory ? _lastCameraPosition : position;
                        data.PreviousCamera = new Vector4(previousPosition.x, previousPosition.y, previousPosition.z, 0f);
                        builder.UseTexture(color, AccessFlags.Read);
                        builder.UseTexture(meta, AccessFlags.Read);
                        if (canReadHistory)
                        {
                            builder.UseTexture(previousColor, AccessFlags.Read);
                            builder.UseTexture(previousMeta, AccessFlags.Read);
                        }
                        builder.SetRenderAttachment(writeColor, 0, AccessFlags.WriteAll);
                        builder.SetRenderAttachment(writeMeta, 1, AccessFlags.WriteAll);
                        builder.SetRenderFunc(static (PassData d, RasterGraphContext ctx) =>
                        {
                            var properties = d.Properties;
                            properties.Clear();
                            properties.SetVector(FULL_SIZE_ID, d.FullSize);
                            properties.SetVector(BLIT_SCALE_BIAS_ID, new Vector4(1, 1, 0, 0));
                            properties.SetVector(FRAME_ID, d.Frame);
                            properties.SetFloat(HISTORY_VALID_ID, d.HistoryValid);
                            properties.SetMatrix(PREVIOUS_VP_ID, d.PreviousVP);
                            properties.SetVector(PREVIOUS_CAMERA_ID, d.PreviousCamera);
                            properties.SetTexture(HALF_COLOR_ID, (Texture)d.HalfColor);
                            properties.SetTexture(HALF_META_ID, (Texture)d.HalfMeta);
                            properties.SetTexture(PREVIOUS_COLOR_ID, (Texture)d.PreviousColor);
                            properties.SetTexture(PREVIOUS_META_ID, (Texture)d.PreviousMeta);
                            ctx.cmd.DrawProcedural(Matrix4x4.identity, d.Material, 3,
                                MeshTopology.Triangles, 3, 1, properties);
                        });
                    }
                    color = writeColor;
                    meta = writeMeta;
                    _historyReadIndex = writeIndex;
                    _lastVP = currentVP;
                    _lastProjection = projection;
                    _lastCameraPosition = position;
                    _lastCameraRotation = rotation;
                    _lastTraceTime = time;
                    _lastHistoryFrame = frameCount;
                    _lastSceneHandle = sceneHandle;
                    CaptureMaterialAndLighting(lighting);
                    _historyValid = true;
                }
                using (var builder = graph.AddRasterRenderPass<PassData>(
                    "Cloud Depth Aware Composite", out var data))
                {
                    data.Material = Material;
                    data.Properties = _properties;
                    data.FullSize = fullSize;
                    data.Frame = frame;
                    data.HalfColor = color;
                    data.HalfMeta = meta;
                    data.FogCombined = fog.Combined;
                    data.FogLocal = fog.Local;
                    data.FogGrid = fog.Grid;
                    data.FogDepth = fog.Depth;
                    builder.UseTexture(resources.cameraDepthTexture, AccessFlags.Read);
                    builder.UseTexture(color, AccessFlags.Read);
                    builder.UseTexture(meta, AccessFlags.Read);
                    fog.Declare(builder);
                    builder.SetRenderAttachment(resources.activeColorTexture, 0,
                        AccessFlags.ReadWrite);
                    builder.SetRenderFunc(static (PassData d, RasterGraphContext ctx) =>
                    {
                        d.Properties.Clear();
                        d.Properties.SetVector(FULL_SIZE_ID, d.FullSize);
                        d.Properties.SetVector(BLIT_SCALE_BIAS_ID, new Vector4(1, 1, 0, 0));
                        d.Properties.SetVector(FRAME_ID, d.Frame);
                        d.Properties.SetTexture(HALF_COLOR_ID, (Texture)d.HalfColor);
                        d.Properties.SetTexture(HALF_META_ID, (Texture)d.HalfMeta);
                        LocalFogFrameData.Bind(d.Properties, d.FogCombined, d.FogLocal, d.FogGrid, d.FogDepth);
                        ctx.cmd.DrawProcedural(Matrix4x4.identity, d.Material, 2,
                            MeshTopology.Triangles, 3, 1, d.Properties);
                    });
                }
            }
        }
    }
}
