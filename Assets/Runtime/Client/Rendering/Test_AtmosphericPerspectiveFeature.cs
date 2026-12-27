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
        private static readonly int SHAFTS_ID =
            Shader.PropertyToID("_NASunShafts");
        private static readonly int RAYS_ID =
            Shader.PropertyToID("_NASunRays");

        [SerializeField] private Material _atmosphericMaterial;
        private AtmosphericPass _pass;
        private SunShaftPass _shaftPass;

        public override void Create()
        {
            _pass = new AtmosphericPass
            {
                renderPassEvent = RenderPassEvent.AfterRenderingSkybox
            };
            _pass.ConfigureInput(ScriptableRenderPassInput.Depth);
            // After the clouds (BeforeRenderingTransparents, earlier in the renderer's feature list), so the sun's
            // rays are broken by clouds as well as by trees, buildings and terrain; before the water and other
            // transparent surfaces.
            _shaftPass = new SunShaftPass
            {
                renderPassEvent = RenderPassEvent.BeforeRenderingTransparents + 1
            };
            _shaftPass.ConfigureInput(ScriptableRenderPassInput.Depth);
        }

        public override void AddRenderPasses(ScriptableRenderer renderer,
            ref RenderingData renderingData)
        {
            if (_pass == null || _atmosphericMaterial == null ||
                _atmosphericMaterial.shader == null ||
                _atmosphericMaterial.shader.name != "Ninth Age/Atmospheric Perspective" ||
                _atmosphericMaterial.FindPass("AtmosphericOpaque") != 0)
                return;

            var data = renderingData.cameraData;
            var camera = data.camera;
            var fog = Shader.GetGlobalVector(FOG_ID);
            if (camera == null || camera.cameraType != CameraType.Game ||
                camera.orthographic || data.renderType != CameraRenderType.Base ||
                fog.w < 0.5f || fog.z < 0.5f || fog.x <= 0f ||
                Shader.GetGlobalVector(SKY_ID).w < 0.5f)
                return;

            _pass.Material = _atmosphericMaterial;
            renderer.EnqueuePass(_pass);

            var shafts = Shader.GetGlobalVector(SHAFTS_ID);
            var rays = Shader.GetGlobalVector(RAYS_ID);
            var horizonPass = _atmosphericMaterial.FindPass("SunShaftsHorizon");
            var tracePass = _atmosphericMaterial.FindPass("SunShaftsTrace");
            var raysPass = _atmosphericMaterial.FindPass("SunShaftsRays");
            var compositePass = _atmosphericMaterial.FindPass("SunShaftsComposite");
            var wantShafts = shafts.w >= 0.5f && shafts.x > 0f;
            var wantRays = rays.w >= 0.5f && rays.x > 0f;
            if (_shaftPass == null || (!wantShafts && !wantRays) ||
                horizonPass < 0 || tracePass < 0 || raysPass < 0 || compositePass < 0)
                return;
            _shaftPass.Material = _atmosphericMaterial;
            _shaftPass.Passes = new Vector4(horizonPass, tracePass, raysPass, compositePass);
            _shaftPass.Shafts = wantShafts;
            _shaftPass.Rays = wantRays;
            renderer.EnqueuePass(_shaftPass);
        }

        protected override void Dispose(bool disposing)
        {
            _pass = null;
            _shaftPass = null;
        }

        // Sun shafts (SunShafts.hlsl), drawn after the clouds:
        //   1. Horizon: how high the terrain hides the sun over the ground height map (256 x 256).
        //   2. Trace (half resolution): light scattered towards the camera by haze and weather fog in the sun's beams,
        //      broken by the shadow map (trees, buildings, near terrain), the terrain horizon and the cloud shadows.
        //   3. Rays (half resolution): bright sky and cloud edges near the sun streaked towards the camera across
        //      whatever stands in front of the sun on screen: the "sun behind a tree" look.
        //   4. Composite (full resolution): picture x haze transmittance + shafts + rays, smoothed over nearby texels
        //      at about the same depth so the effect stops cleanly at edges.
        private sealed class SunShaftPass : ScriptableRenderPass
        {
            private static readonly int BLIT_SCALE_BIAS_ID = Shader.PropertyToID("_BlitScaleBias");
            private static readonly int DEPTH_ID = Shader.PropertyToID("_NinthAgeAtmosphericDepth");
            private static readonly int SIZE_ID = Shader.PropertyToID("_NinthAgeAtmosphericSize");
            private static readonly int HORIZON_ID = Shader.PropertyToID("_NASunShaftHorizon");
            private static readonly int SCENE_ID = Shader.PropertyToID("_NASunShaftScene");
            private static readonly int SHAFT_LIGHT_ID = Shader.PropertyToID("_NASunShaftLight");
            private static readonly int RAY_LIGHT_ID = Shader.PropertyToID("_NASunRayLight");
            private static readonly int LIGHT_SIZE_ID = Shader.PropertyToID("_NASunShaftLightSize");
            private static readonly int PARTS_ID = Shader.PropertyToID("_NASunShaftParts");
            private const int HORIZON_SIZE = 256;   // must equal NA_SHAFT_HORIZON_SIZE in SunShafts.hlsl
            private readonly MaterialPropertyBlock _properties = new();

            public Material Material { get; set; }
            /// <summary>The material's horizon, trace, rays and composite pass indices.</summary>
            public Vector4 Passes { get; set; }
            public bool Shafts { get; set; }
            public bool Rays { get; set; }

            private sealed class PassData
            {
                public Material Material;
                public MaterialPropertyBlock Properties;
                public int Pass;
                public TextureHandle Depth, Horizon, Scene, ShaftLight, RayLight;
                public Vector4 Size, LightSize;
            }

            private static void Draw(PassData d, RasterGraphContext ctx)
            {
                d.Properties.Clear();
                d.Properties.SetVector(BLIT_SCALE_BIAS_ID, new Vector4(1f, 1f, 0f, 0f));
                d.Properties.SetVector(SIZE_ID, d.Size);
                d.Properties.SetVector(LIGHT_SIZE_ID, d.LightSize);
                d.Properties.SetVector(PARTS_ID, new Vector4(d.ShaftLight.IsValid() ? 1f : 0f,
                    d.RayLight.IsValid() ? 1f : 0f, 0f, 0f));
                if (d.Depth.IsValid()) d.Properties.SetTexture(DEPTH_ID, (Texture)d.Depth);
                if (d.Horizon.IsValid()) d.Properties.SetTexture(HORIZON_ID, (Texture)d.Horizon);
                if (d.Scene.IsValid()) d.Properties.SetTexture(SCENE_ID, (Texture)d.Scene);
                if (d.ShaftLight.IsValid()) d.Properties.SetTexture(SHAFT_LIGHT_ID, (Texture)d.ShaftLight);
                if (d.RayLight.IsValid()) d.Properties.SetTexture(RAY_LIGHT_ID, (Texture)d.RayLight);
                ctx.cmd.DrawProcedural(Matrix4x4.identity, d.Material, d.Pass,
                    MeshTopology.Triangles, 3, 1, d.Properties);
            }

            private PassData Fill(PassData data, int pass, Vector4 size, Vector4 lightSize)
            {
                data.Material = Material;
                data.Properties = _properties;
                data.Pass = pass;
                data.Size = size;
                data.LightSize = lightSize;
                data.Depth = data.Horizon = data.Scene = data.ShaftLight = data.RayLight = TextureHandle.nullHandle;
                return data;
            }

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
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
                    return;

                var size = new Vector4(desc.width, desc.height, 1f / desc.width, 1f / desc.height);
                var lightWidth = Mathf.Max(1, (desc.width + 1) / 2);
                var lightHeight = Mathf.Max(1, (desc.height + 1) / 2);
                var lightSize = new Vector4(lightWidth, lightHeight, 1f / lightWidth, 1f / lightHeight);
                TextureDesc HalfTexture(string name) => new TextureDesc(lightWidth, lightHeight)
                {
                    name = name,
                    format = GraphicsFormat.R16G16B16A16_SFloat,
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp,
                    clearBuffer = false
                };

                var shaftLight = TextureHandle.nullHandle;
                if (Shafts)
                {
                    var horizon = graph.CreateTexture(new TextureDesc(HORIZON_SIZE, HORIZON_SIZE)
                    {
                        name = "Sun Shaft Horizon",
                        format = GraphicsFormat.R32_SFloat,
                        filterMode = FilterMode.Bilinear,
                        wrapMode = TextureWrapMode.Clamp,
                        clearBuffer = false
                    });
                    using (var builder = graph.AddRasterRenderPass<PassData>("Sun Shafts Horizon", out var data))
                    {
                        Fill(data, (int)Passes.x, size, lightSize);
                        builder.UseAllGlobalTextures(true);
                        builder.SetRenderAttachment(horizon, 0, AccessFlags.WriteAll);
                        builder.SetRenderFunc(static (PassData d, RasterGraphContext ctx) => Draw(d, ctx));
                    }
                    shaftLight = graph.CreateTexture(HalfTexture("Sun Shaft Light"));
                    using (var builder = graph.AddRasterRenderPass<PassData>("Sun Shafts Trace", out var data))
                    {
                        Fill(data, (int)Passes.y, size, lightSize);
                        data.Depth = resources.cameraDepthTexture;
                        data.Horizon = horizon;
                        // The shadow map and the cloud shadow cookie are global textures.
                        builder.UseAllGlobalTextures(true);
                        builder.UseTexture(data.Depth, AccessFlags.Read);
                        builder.UseTexture(data.Horizon, AccessFlags.Read);
                        builder.SetRenderAttachment(shaftLight, 0, AccessFlags.WriteAll);
                        builder.SetRenderFunc(static (PassData d, RasterGraphContext ctx) => Draw(d, ctx));
                    }
                }

                var rayLight = TextureHandle.nullHandle;
                if (Rays)
                {
                    rayLight = graph.CreateTexture(HalfTexture("Sun Ray Light"));
                    using (var builder = graph.AddRasterRenderPass<PassData>("Sun Shafts Rays", out var data))
                    {
                        Fill(data, (int)Passes.z, size, lightSize);
                        data.Depth = resources.cameraDepthTexture;
                        data.Scene = resources.activeColorTexture;
                        builder.UseAllGlobalTextures(true);
                        builder.UseTexture(data.Depth, AccessFlags.Read);
                        builder.UseTexture(data.Scene, AccessFlags.Read);
                        builder.SetRenderAttachment(rayLight, 0, AccessFlags.WriteAll);
                        builder.SetRenderFunc(static (PassData d, RasterGraphContext ctx) => Draw(d, ctx));
                    }
                }

                using (var builder = graph.AddRasterRenderPass<PassData>("Sun Shafts Composite", out var data))
                {
                    Fill(data, (int)Passes.w, size, lightSize);
                    data.Depth = resources.cameraDepthTexture;
                    data.ShaftLight = shaftLight;
                    data.RayLight = rayLight;
                    builder.UseAllGlobalTextures(true);
                    builder.UseTexture(data.Depth, AccessFlags.Read);
                    if (shaftLight.IsValid()) builder.UseTexture(shaftLight, AccessFlags.Read);
                    if (rayLight.IsValid()) builder.UseTexture(rayLight, AccessFlags.Read);
                    builder.SetRenderAttachment(resources.activeColorTexture, 0, AccessFlags.ReadWrite);
                    builder.SetRenderFunc(static (PassData d, RasterGraphContext ctx) => Draw(d, ctx));
                }
            }
        }

        private sealed class AtmosphericPass : ScriptableRenderPass
        {
            private static readonly int BLIT_SCALE_BIAS_ID =
                Shader.PropertyToID("_BlitScaleBias");
            private static readonly int DEPTH_ID =
                Shader.PropertyToID("_NinthAgeAtmosphericDepth");
            private static readonly int SIZE_ID =
                Shader.PropertyToID("_NinthAgeAtmosphericSize");
            private readonly MaterialPropertyBlock _properties = new();

            public Material Material { get; set; }

            private sealed class PassData
            {
                public Material Material;
                public MaterialPropertyBlock Properties;
                public TextureHandle Depth;
                public Vector4 Size;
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
                    return;

                using (var builder = graph.AddRasterRenderPass<PassData>(
                    "Atmospheric Perspective", out var data))
                {
                    data.Material = Material;
                    data.Properties = _properties;
                    data.Depth = resources.cameraDepthTexture;
                    data.Size = new Vector4(desc.width, desc.height,
                        1f/desc.width, 1f/desc.height);
                    builder.UseTexture(data.Depth, AccessFlags.Read);
                    builder.SetRenderAttachment(resources.activeColorTexture, 0,
                        AccessFlags.ReadWrite);
                    builder.SetRenderFunc(static (PassData d, RasterGraphContext ctx) =>
                    {
                        d.Properties.Clear();
                        d.Properties.SetVector(BLIT_SCALE_BIAS_ID,
                            new Vector4(1f,1f,0f,0f));
                        d.Properties.SetTexture(DEPTH_ID,(Texture)d.Depth);
                        d.Properties.SetVector(SIZE_ID,d.Size);
                        ctx.cmd.DrawProcedural(Matrix4x4.identity,d.Material,0,
                            MeshTopology.Triangles,3,1,d.Properties);
                    });
                }
            }
        }
    }
}
