using Game.Editor.WorldEditorV2.Data;
using System;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Game.Editor.WorldEditorV2.Heightmaps
{
    /// <summary>Resamples regional chunk samples into native terrain heightmaps.</summary>
    public sealed class TerrainHeightmapResampler : IDisposable
    {
        private readonly RegionalHeightmapProvider _provider;
        private readonly ComputeShader _shader;
        private readonly Shader _packShader;
        private Material _packMaterial;
        private int _kernel;

        /// <summary>Initializes the resampler using a committed regional provider.</summary>
        public TerrainHeightmapResampler(RegionalHeightmapProvider provider, ComputeShader shader, Shader packShader)
        {
            _provider = provider ?? throw new ArgumentNullException(nameof(provider));
            _shader = shader;
            _packShader = packShader;
        }

        /// <summary>Checks generation capabilities without allocating GPU resources.</summary>
        public void ValidateCapabilities()
        {
            if (!SystemInfo.supportsComputeShaders || _shader == null || _packShader == null || !_packShader.isSupported
                || !SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RFloat)
                || !SystemInfo.SupportsRandomWriteOnRenderTextureFormat(RenderTextureFormat.RFloat)
                || !SystemInfo.SupportsRenderTextureFormat(Terrain.heightmapRenderTextureFormat)
                || SystemInfo.maxTextureSize < WorldAuthoringDefinition.HEIGHTMAP_RESOLUTION)
                throw new NotSupportedException("Terrain generation requires the resampling and packing shaders, compute support, RFloat random-write and native terrain render textures, and 2049 texture support.");
            _kernel = _shader.FindKernel("ResampleHeightmap");
        }

        /// <summary>Obtains the regional samples for one newly generated chunk.</summary>
        public float[] Prepare(Vector2Int chunk)
        {
            var samples = _provider.GetChunkSamples(chunk);
            if (samples.Length != 129 * 129) throw new InvalidOperationException($"Invalid regional sample count for {chunk}.");
            return samples;
        }

        /// <summary>Fills a terrain using the supplied 129 by 129 regional samples.</summary>
        public void Apply(TerrainData data, float[] samples)
        {
            const int N = WorldAuthoringDefinition.HEIGHTMAP_RESOLUTION;
            const int SOURCE_N = 129;
            var previous = RenderTexture.active;
            ComputeBuffer sourceBuffer = null, indexBuffer = null, fractionBuffer = null;
            RenderTexture result = null, packed = null;
            try
            {
                if (_packMaterial == null) _packMaterial = new Material(_packShader) { hideFlags = HideFlags.HideAndDontSave };
                var indices = new int[N]; var fractions = new float[N];
                for (var i = 0; i < N; i++) { indices[i] = i / 16; fractions[i] = (i % 16) / 16f; }
                sourceBuffer = new ComputeBuffer(SOURCE_N * SOURCE_N, sizeof(float));
                indexBuffer = new ComputeBuffer(N, sizeof(int)); fractionBuffer = new ComputeBuffer(N, sizeof(float));
                sourceBuffer.SetData(samples); indexBuffer.SetData(indices); fractionBuffer.SetData(fractions);
                result = new RenderTexture(N, N, 0, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear)
                { enableRandomWrite = true, useMipMap = false, autoGenerateMips = false, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                packed = new RenderTexture(N, N, 0, Terrain.heightmapRenderTextureFormat, RenderTextureReadWrite.Linear)
                { useMipMap = false, autoGenerateMips = false, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                if (!result.Create() || !packed.Create()) throw new InvalidOperationException("Failed to create terrain heightmap render textures.");
                _shader.SetInts("_SourceSize", SOURCE_N, SOURCE_N); _shader.SetInts("_BlockSize", N, N); _shader.SetInts("_Destination", 0, 0);
                _shader.SetBuffer(_kernel, "_Source", sourceBuffer); _shader.SetBuffer(_kernel, "_XIndices", indexBuffer);
                _shader.SetBuffer(_kernel, "_ZIndices", indexBuffer); _shader.SetBuffer(_kernel, "_XFractions", fractionBuffer);
                _shader.SetBuffer(_kernel, "_ZFractions", fractionBuffer); _shader.SetTexture(_kernel, "_Result", result);
                _shader.Dispatch(_kernel, (N + 7) / 8, (N + 7) / 8, 1);
                Graphics.Blit(result, packed, _packMaterial, 0);
                RenderTexture.active = packed;
                data.CopyActiveRenderTextureToHeightmap(new RectInt(0, 0, N, N), Vector2Int.zero, TerrainHeightmapSyncControl.None);
                data.SyncHeightmap();
            }
            finally
            {
                RenderTexture.active = previous;
                sourceBuffer?.Dispose(); indexBuffer?.Dispose(); fractionBuffer?.Dispose();
                if (result != null) { result.Release(); Object.DestroyImmediate(result); }
                if (packed != null) { packed.Release(); Object.DestroyImmediate(packed); }
            }
        }

        /// <summary>Releases the transient packing material.</summary>
        public void Dispose() { if (_packMaterial != null) Object.DestroyImmediate(_packMaterial); }
    }
}
