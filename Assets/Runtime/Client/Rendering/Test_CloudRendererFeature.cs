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
        private CloudPass _pass;

        public override void Create()
        {
            _pass = new CloudPass
            {
                renderPassEvent = RenderPassEvent.BeforeRenderingTransparents
            };
            _pass.ConfigureInput(ScriptableRenderPassInput.Depth);
        }

        public override void AddRenderPasses(ScriptableRenderer renderer,
            ref RenderingData renderingData)
        {
            if (_pass == null || _cloudMaterial == null ||
                _cloudMaterial.shader.name != "Ninth Age/Cloud" ||
                _cloudMaterial.FindPass("CloudHalfTrace") != 1 ||
                _cloudMaterial.FindPass("CloudComposite") != 2)
                return;

            var camera = renderingData.cameraData.camera;
            if (camera == null || camera.cameraType != CameraType.Game ||
                camera.orthographic ||
                renderingData.cameraData.renderType != CameraRenderType.Base)
                return;

            _pass.Material = _cloudMaterial;
            renderer.EnqueuePass(_pass);
        }

        protected override void Dispose(bool disposing)
        {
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
            private readonly MaterialPropertyBlock _properties = new();
            public Material Material { get; set; }

            private sealed class PassData
            {
                public Material Material;
                public MaterialPropertyBlock Properties;
                public Vector4 FullSize;
                public TextureHandle HalfColor, HalfMeta;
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
                    SystemInfo.supportedRenderTargetCount < 2 ||
                    !SystemInfo.IsFormatSupported(GraphicsFormat.R16G16B16A16_SFloat,
                        GraphicsFormatUsage.Render) ||
                    !SystemInfo.IsFormatSupported(GraphicsFormat.R32G32_SFloat,
                        GraphicsFormatUsage.Render) ||
                    !resources.cameraDepthTexture.IsValid() ||
                    !resources.activeColorTexture.IsValid())
                    return;

                int width = desc.width;
                int height = desc.height;
                int halfWidth = (width + 1) / 2;
                int halfHeight = (height + 1) / 2;
                var fullSize = new Vector4(width, height, 1f / width, 1f / height);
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
                    format = GraphicsFormat.R32G32_SFloat,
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
                    builder.UseTexture(resources.cameraDepthTexture, AccessFlags.Read);
                    builder.SetRenderAttachment(color, 0, AccessFlags.WriteAll);
                    builder.SetRenderAttachment(meta, 1, AccessFlags.WriteAll);
                    builder.SetRenderFunc(static (PassData d, RasterGraphContext ctx) =>
                    {
                        d.Properties.Clear();
                        d.Properties.SetVector(FULL_SIZE_ID, d.FullSize);
                        d.Properties.SetVector(BLIT_SCALE_BIAS_ID, new Vector4(1, 1, 0, 0));
                        ctx.cmd.DrawProcedural(Matrix4x4.identity, d.Material, 1,
                            MeshTopology.Triangles, 3, 1, d.Properties);
                    });
                }
                using (var builder = graph.AddRasterRenderPass<PassData>(
                    "Cloud Depth Aware Composite", out var data))
                {
                    data.Material = Material;
                    data.Properties = _properties;
                    data.FullSize = fullSize;
                    data.HalfColor = color;
                    data.HalfMeta = meta;
                    builder.UseTexture(resources.cameraDepthTexture, AccessFlags.Read);
                    builder.UseTexture(color, AccessFlags.Read);
                    builder.UseTexture(meta, AccessFlags.Read);
                    builder.SetRenderAttachment(resources.activeColorTexture, 0,
                        AccessFlags.ReadWrite);
                    builder.SetRenderFunc(static (PassData d, RasterGraphContext ctx) =>
                    {
                        d.Properties.Clear();
                        d.Properties.SetVector(FULL_SIZE_ID, d.FullSize);
                        d.Properties.SetVector(BLIT_SCALE_BIAS_ID, new Vector4(1, 1, 0, 0));
                        d.Properties.SetTexture(HALF_COLOR_ID, (Texture)d.HalfColor);
                        d.Properties.SetTexture(HALF_META_ID, (Texture)d.HalfMeta);
                        ctx.cmd.DrawProcedural(Matrix4x4.identity, d.Material, 2,
                            MeshTopology.Triangles, 3, 1, d.Properties);
                    });
                }
            }
        }
    }
}
