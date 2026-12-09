using UnityEngine;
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

        [SerializeField] private Material _atmosphericMaterial;
        private AtmosphericPass _pass;

        public override void Create()
        {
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
        }

        protected override void Dispose(bool disposing)
        {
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
