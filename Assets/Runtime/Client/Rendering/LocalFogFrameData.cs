using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace Game.Client.Rendering
{
    internal sealed class LocalFogFrameData : ContextItem
    {
        private static readonly int COMBINED_ID = Shader.PropertyToID("_NinthAgeLocalFogCombined");
        private static readonly int LOCAL_ID = Shader.PropertyToID("_NinthAgeLocalFogLocal");
        private static readonly int GRID_ID = Shader.PropertyToID("_NinthAgeLocalFogGrid");
        private static readonly int DEPTH_ID = Shader.PropertyToID("_NinthAgeLocalFogDepth");

        public TextureHandle Combined, Local;
        public Vector4 Grid, Depth;

        public LocalFogFrameData() { }

        public override void Reset()
        {
            Combined = Local = default;
            Grid = Depth = Vector4.zero;
        }

        public bool IsValid => Combined.IsValid() && Local.IsValid();

        public void Declare(IRasterRenderGraphBuilder builder)
        {
            if (!IsValid) return;
            builder.UseTexture(Combined, AccessFlags.Read);
            builder.UseTexture(Local, AccessFlags.Read);
        }

        public static void Bind(MaterialPropertyBlock properties, TextureHandle combined,
            TextureHandle local, Vector4 grid, Vector4 depth)
        {
            bool valid = combined.IsValid() && local.IsValid();
            properties.SetTexture(COMBINED_ID, valid ? (Texture)combined : Texture2D.blackTexture);
            properties.SetTexture(LOCAL_ID, valid ? (Texture)local : Texture2D.blackTexture);
            properties.SetVector(GRID_ID, valid ? grid : Vector4.zero);
            properties.SetVector(DEPTH_ID, valid ? depth : Vector4.zero);
        }
    }
}
