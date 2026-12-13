using Game.Editor.WorldEditorV2.Data;
using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Heightmaps
{
    /// <summary>Stores an immutable native-resolution binary land/water raster.</summary>
    public sealed class ContinentMaskSource
    {
        private const uint MAGIC = 0x314B534Du;
        private const int MAX_SAMPLES = 16777216;
        private readonly byte[] _samples;

        /// <summary>Gets the mask filename within the imported world source.</summary>
        public const string FILE_NAME = "continent.mask";
        /// <summary>Gets the width in native samples.</summary>
        public int Width { get; }
        /// <summary>Gets the depth in native samples.</summary>
        public int Height { get; }
        /// <summary>Gets the number of land samples.</summary>
        public int LandSamples { get; }
        /// <summary>Gets the fraction of native mask samples representing land.</summary>
        public double LandFraction => (double)LandSamples / _samples.Length;

        private ContinentMaskSource(int width, int height, byte[] samples, int landSamples)
        {
            Width = width; Height = height; _samples = samples; LandSamples = landSamples;
        }

        private static string SourcePath => Path.Combine(WorldAuthoringDefinition.DATA_PATH, FILE_NAME);

        private static int SampleCount(int width, int height)
        {
            var count = (long)width * height;
            if (width < 2 || height < 2 || count > MAX_SAMPLES)
                throw new InvalidDataException("Mask dimensions must be at least 2 × 2 and at most 16,777,216 samples.");
            return (int)count;
        }

        /// <summary>Reads one binary sample at its canonical native coordinates.</summary>
        public byte GetSample(int x, int z)
        {
            if ((uint)x >= (uint)Width || (uint)z >= (uint)Height)
                throw new ArgumentOutOfRangeException(nameof(x), "Mask sample lies outside the raster.");
            return _samples[z * Width + x];
        }

        /// <summary>Opens the imported mask, or returns null if none has been imported.</summary>
        public static ContinentMaskSource Open()
        {
            var path = SourcePath;
            if (Directory.Exists(path)) throw new InvalidDataException($"Mask path is a directory: {path}");
            if (!File.Exists(path)) return null;
            using var reader = new BinaryReader(File.OpenRead(path));
            if (reader.BaseStream.Length < 12 || reader.ReadUInt32() != MAGIC)
                throw new InvalidDataException("Invalid continent mask header.");
            var width = reader.ReadInt32();
            var height = reader.ReadInt32();
            var count = SampleCount(width, height);
            if (reader.BaseStream.Length != 12L + count)
                throw new InvalidDataException("Continent mask length does not match its dimensions.");
            var samples = reader.ReadBytes(count);
            var land = 0;
            foreach (var sample in samples)
            {
                if (sample > 1) throw new InvalidDataException("Continent mask contains a non-binary sample.");
                land += sample;
            }
            return new ContinentMaskSource(width, height, samples, land);
        }

        /// <summary>Imports a grayscale texture using an explicit binary threshold and optional row reversal.</summary>
        public static void Import(Texture2D texture, bool flipZ, bool replaceExisting)
        {
            if (texture == null || !texture.isReadable)
                throw new InvalidDataException("Select a readable continent mask texture.");
            var importer = AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(texture)) as TextureImporter;
            if (importer == null || importer.sRGBTexture || importer.textureCompression != TextureImporterCompression.Uncompressed)
                throw new InvalidDataException("Mask must use a linear, uncompressed texture importer.");
            importer.GetSourceTextureWidthAndHeight(out var width, out var height);
            if (width != texture.width || height != texture.height)
                throw new InvalidDataException("Mask source dimensions differ from loaded dimensions.");
            SampleCount(width, height);
            var directory = WorldAuthoringDefinition.DATA_PATH;
            if (!File.Exists(Path.Combine(directory, "world.json")) || !File.Exists(Path.Combine(directory, "heightmap.f32")))
                throw new InvalidOperationException("Import the heightmap before importing its mask.");
            var path = SourcePath;
            if (Directory.Exists(path) || File.Exists(path) != replaceExisting)
                throw new IOException("Mask destination changed; reopen the world before retrying.");
            var temp = Path.Combine(directory, $"continent-{Guid.NewGuid():N}.tmp");
            var singleChannel = texture.format == TextureFormat.R8 || texture.format == TextureFormat.R16
                || texture.format == TextureFormat.RFloat;
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new BinaryWriter(stream))
                {
                    writer.Write(MAGIC); writer.Write(width); writer.Write(height);
                    var rowBytes = new byte[width];
                    for (var z = 0; z < height; z++)
                    {
                        if (EditorUtility.DisplayCancelableProgressBar("Import continent mask", $"Row {z + 1} of {height}", (float)z / height))
                            throw new OperationCanceledException("Mask import canceled.");
                        var row = texture.GetPixels(0, flipZ ? height - 1 - z : z, width, 1, 0);
                        for (var x = 0; x < width; x++)
                        {
                            var pixel = row[x];
                            if (!float.IsFinite(pixel.r) || pixel.r < 0f || pixel.r > 1f
                                || (!singleChannel && (!float.IsFinite(pixel.g) || !float.IsFinite(pixel.b)
                                    || Mathf.Abs(pixel.r - pixel.g) > 1f / 65535f
                                    || Mathf.Abs(pixel.r - pixel.b) > 1f / 65535f)))
                                throw new InvalidDataException("Mask must contain finite grayscale values between zero and one.");
                            rowBytes[x] = pixel.r >= 0.5f ? (byte)1 : (byte)0;
                        }
                        writer.Write(rowBytes);
                    }
                    writer.Flush(); stream.Flush(true);
                }
                if (replaceExisting) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); }
                finally { EditorUtility.ClearProgressBar(); }
            }
        }
    }
}
