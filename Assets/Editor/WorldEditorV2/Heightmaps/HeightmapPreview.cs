using Game.Editor.WorldEditorV2.Data;
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Game.Editor.WorldEditorV2.Heightmaps
{
    /// <summary>Owns the derived height pyramid and bounded display texture cache.</summary>
    public sealed class HeightmapPreview : IDisposable
    {
        private const int TILE_SIZE = 256;
        private const int PADDED_SIZE = 258;
        private const int CACHE_SIZE = 64;
        private const string CACHE_ROOT = "Library/WorldEditorV2/Preview";
        private readonly HeightmapTileProvider _provider;
        private readonly ComputeShader _reduction;
        private readonly Material _material;
        private readonly string _cachePath;
        private readonly List<Vector2Int> _sizes = new();
        private readonly Dictionary<(int, Vector2Int), LinkedListNode<((int, Vector2Int) key, Texture2D texture)>> _tiles = new();
        private readonly LinkedList<((int, Vector2Int) key, Texture2D texture)> _lru = new();

        /// <summary>Gets whether all derived levels are available for this source.</summary>
        public bool IsBuilt { get; private set; }
        /// <summary>Gets the number of pyramid levels, including the original raster.</summary>
        public int LevelCount => _sizes.Count;

        /// <summary>Initializes preview resources for the supplied immutable source.</summary>
        public HeightmapPreview(HeightmapTileProvider provider, ComputeShader reduction, Shader display)
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.SupportsTextureFormat(TextureFormat.RFloat)
                || SystemInfo.maxTextureSize < PADDED_SIZE || reduction == null || display == null || !display.isSupported)
                throw new NotSupportedException("Heightmap preview requires compute shaders, RFloat textures, a supported display shader, and a maximum texture size of at least 258.");
            _provider = provider;
            _reduction = reduction;
            var size = new Vector2Int(provider.Definition.SourceWidth, provider.Definition.SourceHeight);
            _sizes.Add(size);
            while (size.x > 1 || size.y > 1)
            {
                size = new Vector2Int((int)(((long)size.x + 1) / 2), (int)(((long)size.y + 1) / 2));
                _sizes.Add(size);
            }
            var sourcePath = Path.Combine(WorldAuthoringDefinition.DATA_PATH, "heightmap.f32");
            var info = new FileInfo(sourcePath);
            using var hash = SHA256.Create();
            var json = File.ReadAllBytes(Path.Combine(WorldAuthoringDefinition.DATA_PATH, "world.json"));
            var suffix = Encoding.UTF8.GetBytes($"|{info.Length}|{info.LastWriteTimeUtc.Ticks}|gpu-average-v1");
            hash.TransformBlock(json, 0, json.Length, json, 0);
            hash.TransformFinalBlock(suffix, 0, suffix.Length);
            _cachePath = Path.Combine(CACHE_ROOT, BitConverter.ToString(hash.Hash).Replace("-", "").ToLowerInvariant());
            IsBuilt = CacheValid();
            _material = new Material(display) { hideFlags = HideFlags.HideAndDontSave };
        }

        private bool CacheValid()
        {
            if (!File.Exists(Path.Combine(_cachePath, "complete"))) return false;
            for (var level = 1; level < _sizes.Count; level++)
            {
                var file = new FileInfo(LevelPath(_cachePath, level));
                var size = _sizes[level];
                if (!file.Exists || file.Length != (long)size.x * size.y * sizeof(float)) return false;
            }
            return true;
        }

        private static string LevelPath(string directory, int level) => Path.Combine(directory, $"level-{level}.f32");

        /// <summary>Builds missing derived levels using bounded GPU blocks.</summary>
        public void Build()
        {
            if (IsBuilt) return;
            Directory.CreateDirectory(CACHE_ROOT);
            var staging = Path.Combine(CACHE_ROOT, $"{Guid.NewGuid():N}.staging");
            Directory.CreateDirectory(staging);
            try
            {
                using var input = new ComputeBuffer(512 * 512, sizeof(float));
                using var output = new ComputeBuffer(256 * 256, sizeof(float));
                var source = new float[512 * 512];
                var destination = new float[256 * 256];
                var row = new float[512];
                var kernel = _reduction.FindKernel("ReduceHeightmap");
                for (var level = 1; level < _sizes.Count; level++)
                    BuildLevel(staging, level, kernel, input, output, source, destination, row);
                File.WriteAllText(Path.Combine(staging, "complete"), "gpu-average-v1");
                if (Directory.Exists(_cachePath)) Directory.Delete(_cachePath, true);
                Directory.Move(staging, _cachePath);
                IsBuilt = true;
            }
            finally
            {
                EditorUtility.ClearProgressBar();
                if (Directory.Exists(staging)) Directory.Delete(staging, true);
            }
        }

        private void BuildLevel(string staging, int level, int kernel, ComputeBuffer input, ComputeBuffer output,
            float[] source, float[] destination, float[] row)
        {
            var inputSize = _sizes[level - 1];
            var outputSize = _sizes[level];
            using var reader = level == 1 ? null : new BinaryReader(File.OpenRead(LevelPath(staging, level - 1)));
            using var stream = new FileStream(LevelPath(staging, level), FileMode.CreateNew, FileAccess.Write, FileShare.None);
            using var writer = new BinaryWriter(stream);
            stream.SetLength((long)outputSize.x * outputSize.y * sizeof(float));
            for (var z = 0; z < outputSize.y; z += TILE_SIZE)
            {
                var outputHeight = Math.Min(TILE_SIZE, outputSize.y - z);
                for (var x = 0; x < outputSize.x; x += TILE_SIZE)
                {
                    if (EditorUtility.DisplayCancelableProgressBar("Building heightmap preview", $"Level {level} of {_sizes.Count - 1}",
                        (float)(level - 1 + (double)z / outputSize.y) / (_sizes.Count - 1)))
                        throw new OperationCanceledException("Heightmap preview build canceled.");
                    var outputWidth = Math.Min(TILE_SIZE, outputSize.x - x);
                    var inputWidth = Math.Min(outputWidth * 2, inputSize.x - x * 2);
                    var inputHeight = Math.Min(outputHeight * 2, inputSize.y - z * 2);
                    for (var iz = 0; iz < inputHeight; iz++)
                    {
                        if (level == 1) _provider.ReadSourceRowSegment(z * 2 + iz, x * 2, row, inputWidth);
                        else
                        {
                            reader.BaseStream.Seek(((long)(z * 2 + iz) * inputSize.x + x * 2L) * sizeof(float), SeekOrigin.Begin);
                            for (var ix = 0; ix < inputWidth; ix++) row[ix] = reader.ReadSingle();
                        }
                        Array.Copy(row, 0, source, iz * inputWidth, inputWidth);
                    }
                    ReduceBlock(_reduction, kernel, input, output, source, destination, inputWidth, inputHeight, outputWidth, outputHeight);
                    for (var oz = 0; oz < outputHeight; oz++)
                    {
                        stream.Seek(((long)(z + oz) * outputSize.x + x) * sizeof(float), SeekOrigin.Begin);
                        for (var ox = 0; ox < outputWidth; ox++) writer.Write(destination[oz * outputWidth + ox]);
                    }
                }
            }
        }

        private static void ReduceBlock(ComputeShader shader, int kernel, ComputeBuffer input, ComputeBuffer output,
            float[] source, float[] destination, int inputWidth, int inputHeight, int outputWidth, int outputHeight)
        {
            input.SetData(source, 0, 0, inputWidth * inputHeight);
            shader.SetInts("_InputSize", inputWidth, inputHeight);
            shader.SetInts("_OutputSize", outputWidth, outputHeight);
            shader.SetBuffer(kernel, "_Input", input);
            shader.SetBuffer(kernel, "_Output", output);
            shader.Dispatch(kernel, (outputWidth + 7) / 8, (outputHeight + 7) / 8, 1);
            output.GetData(destination, 0, 0, outputWidth * outputHeight);
        }

        /// <summary>Gets the sample dimensions of a pyramid level.</summary>
        public Vector2Int GetLevelSize(int level) => _sizes[level];

        /// <summary>Gets a padded tile, loading it from the source or derived cache on a miss.</summary>
        public Texture2D GetTile(int level, Vector2Int tile)
        {
            var key = (level, tile);
            if (_tiles.TryGetValue(key, out var cached))
            {
                _lru.Remove(cached);
                _lru.AddFirst(cached);
                return cached.Value.texture;
            }
            var size = _sizes[level];
            var pixels = new float[PADDED_SIZE * PADDED_SIZE];
            var row = new float[PADDED_SIZE];
            using (var reader = level == 0 ? null : new BinaryReader(File.OpenRead(LevelPath(_cachePath, level))))
            {
                var firstX = Math.Max(0, tile.x * TILE_SIZE - 1);
                var lastX = (int)Math.Min((long)size.x - 1, (long)tile.x * TILE_SIZE + TILE_SIZE);
                var count = lastX - firstX + 1;
                for (var z = 0; z < PADDED_SIZE; z++)
                {
                    var sourceZ = (int)Math.Clamp((long)tile.y * TILE_SIZE + z - 1, 0L, (long)size.y - 1);
                    if (level == 0) _provider.ReadSourceRowSegment(sourceZ, firstX, row, count);
                    else
                    {
                        reader.BaseStream.Seek(((long)sourceZ * size.x + firstX) * sizeof(float), SeekOrigin.Begin);
                        for (var i = 0; i < count; i++) row[i] = reader.ReadSingle();
                    }
                    for (var x = 0; x < PADDED_SIZE; x++)
                    {
                        var sourceX = (int)Math.Clamp((long)tile.x * TILE_SIZE + x - 1, 0L, (long)size.x - 1);
                        pixels[z * PADDED_SIZE + x] = row[sourceX - firstX];
                    }
                }
            }
            var texture = new Texture2D(PADDED_SIZE, PADDED_SIZE, TextureFormat.RFloat, false, true)
            {
                filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave
            };
            try
            {
                texture.SetPixelData(pixels, 0);
                texture.Apply(false, true);
            }
            catch
            {
                Object.DestroyImmediate(texture);
                throw;
            }
            if (_tiles.Count == CACHE_SIZE)
            {
                var oldest = _lru.Last;
                _tiles.Remove(oldest.Value.key);
                _lru.RemoveLast();
                Object.DestroyImmediate(oldest.Value.texture);
            }
            var node = _lru.AddFirst((key, texture));
            _tiles.Add(key, node);
            return texture;
        }

        /// <summary>Draws a tile using the current display settings.</summary>
        public void DrawTile(Rect rect, int level, Vector2Int tile, float seaLevel, float contourInterval, bool hillshade)
        {
            var texture = GetTile(level, tile);
            var size = GetLevelSize(level);
            var width = Math.Min(256, size.x - tile.x * 256);
            var height = Math.Min(256, size.y - tile.y * 256);
            const float TEXTURE_SIZE = 258f;
            var definition = _provider.Definition;
            _material.SetVector("_UVScaleOffset", new Vector4(width / TEXTURE_SIZE, height / TEXTURE_SIZE, 1f / TEXTURE_SIZE, 1f / TEXTURE_SIZE));
            _material.SetVector("_SampleStep", new Vector4(1f / TEXTURE_SIZE, 1f / TEXTURE_SIZE, (float)(definition.Width / size.x), (float)(definition.Depth / size.y)));
            _material.SetFloat("_MinHeight", definition.MinHeight);
            _material.SetFloat("_HeightRange", definition.MaxHeight - definition.MinHeight);
            _material.SetFloat("_SeaLevel", seaLevel);
            _material.SetFloat("_ContourInterval", contourInterval);
            _material.SetFloat("_Hillshade", hillshade ? 1f : 0f);
            EditorGUI.DrawPreviewTexture(rect, texture, _material, ScaleMode.StretchToFill);
        }

        /// <summary>Releases cached textures and the transient display material.</summary>
        public void Dispose()
        {
            foreach (var tile in _lru) Object.DestroyImmediate(tile.texture);
            _tiles.Clear();
            _lru.Clear();
            Object.DestroyImmediate(_material);
        }
    }
}
