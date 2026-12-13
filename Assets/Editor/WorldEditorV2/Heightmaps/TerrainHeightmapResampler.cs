using Game.Editor.WorldEditorV2.Data;
using System;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Game.Editor.WorldEditorV2.Heightmaps
{
    /// <summary>Resamples the processed source into newly created terrain heightmaps.</summary>
    public sealed class TerrainHeightmapResampler : IDisposable
    {
        private readonly HeightmapTileProvider _provider;
        private readonly ComputeShader _shader;
        private readonly Shader _packShader;
        private Material _packMaterial;
        private int _kernel;
        private ComputeBuffer _sourceBuffer, _xIndexBuffer, _zIndexBuffer, _xFractionBuffer, _zFractionBuffer;
        private float[] _source, _row, _xFractions, _zFractions;
        private int[] _xIndices, _zIndices;

        /// <summary>Initializes the resampler using a committed processed source.</summary>
        public TerrainHeightmapResampler(HeightmapTileProvider provider, ComputeShader shader, Shader packShader)
        {
            if (provider == null || !provider.IsProcessed) throw new ArgumentException("A committed processed source is required.", nameof(provider));
            _provider = provider;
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

        /// <summary>Fills a newly created terrain from the processed source.</summary>
        public void Apply(TerrainData data, Vector2Int chunk)
        {
            var previous = RenderTexture.active;
            RenderTexture result = null, packed = null;
            try
            {
                if (_packMaterial == null) _packMaterial = new Material(_packShader) { hideFlags = HideFlags.HideAndDontSave };
                _source = new float[1024 * 1024]; _row = new float[1024];
                _xFractions = new float[128]; _zFractions = new float[128];
                _xIndices = new int[128]; _zIndices = new int[128];
                _sourceBuffer = new ComputeBuffer(1024 * 1024, sizeof(float));
                _xIndexBuffer = new ComputeBuffer(128, sizeof(int)); _zIndexBuffer = new ComputeBuffer(128, sizeof(int));
                _xFractionBuffer = new ComputeBuffer(128, sizeof(float)); _zFractionBuffer = new ComputeBuffer(128, sizeof(float));
                const int RESOLUTION = WorldAuthoringDefinition.HEIGHTMAP_RESOLUTION;
                result = new RenderTexture(RESOLUTION, RESOLUTION, 0, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear)
                { enableRandomWrite = true, useMipMap = false, autoGenerateMips = false, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                packed = new RenderTexture(RESOLUTION, RESOLUTION, 0, Terrain.heightmapRenderTextureFormat, RenderTextureReadWrite.Linear)
                { useMipMap = false, autoGenerateMips = false, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                if (!result.Create() || !packed.Create()) throw new InvalidOperationException("Failed to create terrain heightmap render textures.");
                for (var z = 0; z < RESOLUTION; z += 128)
                    for (var x = 0; x < RESOLUTION; x += 128)
                        ResampleBlock(chunk, x, z, Math.Min(128, RESOLUTION - x), Math.Min(128, RESOLUTION - z), result);
                Graphics.Blit(result, packed, _packMaterial, 0);
                RenderTexture.active = packed;
                data.CopyActiveRenderTextureToHeightmap(new RectInt(0, 0, RESOLUTION, RESOLUTION), Vector2Int.zero, TerrainHeightmapSyncControl.None);
                data.SyncHeightmap();
            }
            finally
            {
                RenderTexture.active = previous;
                _sourceBuffer?.Dispose(); _xIndexBuffer?.Dispose(); _zIndexBuffer?.Dispose();
                _xFractionBuffer?.Dispose(); _zFractionBuffer?.Dispose();
                _sourceBuffer = _xIndexBuffer = _zIndexBuffer = _xFractionBuffer = _zFractionBuffer = null;
                _source = _row = _xFractions = _zFractions = null; _xIndices = _zIndices = null;
                if (result != null) { result.Release(); Object.DestroyImmediate(result); }
                if (packed != null) { packed.Release(); Object.DestroyImmediate(packed); }
            }
        }

        private void ResampleBlock(Vector2Int chunk, int x, int z, int width, int height, RenderTexture result)
        {
            var definition = _provider.Definition;
            var firstX = _provider.GetSourceAxisSample(chunk.x, x, true).index;
            var lastX = Math.Min(definition.SourceWidth - 1, _provider.GetSourceAxisSample(chunk.x, x + width - 1, true).index + 1);
            var firstZ = _provider.GetSourceAxisSample(chunk.y, z, false).index;
            var lastZ = Math.Min(definition.SourceHeight - 1, _provider.GetSourceAxisSample(chunk.y, z + height - 1, false).index + 1);
            var sw = lastX - firstX + 1;
            var sh = lastZ - firstZ + 1;
            if (sw > 1024)
            {
                var half = width / 2;
                ResampleBlock(chunk, x, z, half, height, result);
                ResampleBlock(chunk, x + half, z, width - half, height, result);
                return;
            }
            if (sh > 1024)
            {
                var half = height / 2;
                ResampleBlock(chunk, x, z, width, half, result);
                ResampleBlock(chunk, x, z + half, width, height - half, result);
                return;
            }
            for (var row = 0; row < sh; row++)
            {
                _provider.ReadSourceRowSegment(firstZ + row, firstX, _row, sw);
                Array.Copy(_row, 0, _source, row * sw, sw);
            }
            for (var i = 0; i < width; i++)
            {
                var sample = _provider.GetSourceAxisSample(chunk.x, x + i, true);
                _xIndices[i] = sample.index - firstX; _xFractions[i] = sample.fraction;
            }
            for (var i = 0; i < height; i++)
            {
                var sample = _provider.GetSourceAxisSample(chunk.y, z + i, false);
                _zIndices[i] = sample.index - firstZ; _zFractions[i] = sample.fraction;
            }
            _sourceBuffer.SetData(_source, 0, 0, sw * sh);
            _xIndexBuffer.SetData(_xIndices, 0, 0, width); _zIndexBuffer.SetData(_zIndices, 0, 0, height);
            _xFractionBuffer.SetData(_xFractions, 0, 0, width); _zFractionBuffer.SetData(_zFractions, 0, 0, height);
            _shader.SetInts("_SourceSize", sw, sh); _shader.SetInts("_BlockSize", width, height); _shader.SetInts("_Destination", x, z);
            _shader.SetBuffer(_kernel, "_Source", _sourceBuffer); _shader.SetBuffer(_kernel, "_XIndices", _xIndexBuffer);
            _shader.SetBuffer(_kernel, "_ZIndices", _zIndexBuffer); _shader.SetBuffer(_kernel, "_XFractions", _xFractionBuffer);
            _shader.SetBuffer(_kernel, "_ZFractions", _zFractionBuffer); _shader.SetTexture(_kernel, "_Result", result);
            _shader.Dispatch(_kernel, (width + 7) / 8, (height + 7) / 8, 1);
        }

        /// <summary>Releases the transient packing material.</summary>
        public void Dispose() { if (_packMaterial != null) Object.DestroyImmediate(_packMaterial); }
    }
}
