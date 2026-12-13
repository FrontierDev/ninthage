using Game.Editor.WorldEditorV2.Data;
using Game.Shared;
using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Heightmaps
{
    /// <summary>Imports an immutable base height raster into the world source directory.</summary>
    public static class HeightmapImporter
    {
        /// <summary>Imports a little-endian unsigned 16-bit raster, optionally reversing its row order.</summary>
        public static void ImportRaw16(string sourcePath, WorldAuthoringDefinition definition,
            GameConfiguration configuration, bool flipZ)
        {
            if (definition == null)
                throw new ArgumentNullException(nameof(definition));

            using var stream = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var reader = new BinaryReader(stream);
            if (stream.Length != checked((long)definition.SourceWidth * definition.SourceHeight * sizeof(ushort)))
                throw new InvalidDataException("RAW heightmap length does not match the source dimensions.");

            Import(definition, configuration, flipZ, (row, writer) =>
            {
                stream.Seek(checked((long)row * definition.SourceWidth * sizeof(ushort)), SeekOrigin.Begin);
                for (var x = 0; x < definition.SourceWidth; x++)
                    WriteHeight(writer, reader.ReadUInt16() / 65535f);
            });
        }

        /// <summary>Imports a readable linear, uncompressed texture, optionally reversing its row order.</summary>
        public static void ImportTexture(Texture2D source, WorldAuthoringDefinition definition,
            GameConfiguration configuration, bool flipZ)
        {
            if (source == null)
                throw new ArgumentNullException(nameof(source));
            if (definition == null)
                throw new ArgumentNullException(nameof(definition));
            if (!source.isReadable || source.width != definition.SourceWidth || source.height != definition.SourceHeight)
                throw new InvalidDataException("Texture must be readable and match the source dimensions.");

            var importer = AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(source)) as TextureImporter;
            if (importer == null || importer.sRGBTexture || importer.textureCompression != TextureImporterCompression.Uncompressed)
                throw new InvalidDataException("Texture must have a linear, uncompressed source importer.");
            importer.GetSourceTextureWidthAndHeight(out var width, out var height);
            if (width != source.width || height != source.height)
                throw new InvalidDataException("Texture source dimensions differ from the loaded dimensions.");

            var singleChannel = source.format == TextureFormat.R8 || source.format == TextureFormat.R16
                || source.format == TextureFormat.RFloat;
            Import(definition, configuration, flipZ, (row, writer) =>
            {
                var pixels = source.GetPixels(0, row, width, 1, 0);
                foreach (var pixel in pixels)
                {
                    if (!singleChannel && (!float.IsFinite(pixel.g) || !float.IsFinite(pixel.b)
                        || Math.Abs(pixel.r - pixel.g) > 1f / 65535f
                        || Math.Abs(pixel.r - pixel.b) > 1f / 65535f
                        || Math.Abs(pixel.g - pixel.b) > 1f / 65535f))
                        throw new InvalidDataException("Texture heightmap must be grayscale.");
                    WriteHeight(writer, pixel.r);
                }
            });
        }

        private static void Import(WorldAuthoringDefinition definition, GameConfiguration configuration,
            bool flipZ, Action<int, BinaryWriter> writeRow)
        {
            definition.Validate(configuration);
            var destination = WorldAuthoringDefinition.DATA_PATH;
            if (Directory.Exists(destination) || File.Exists(destination))
                throw new IOException($"World source already exists: {destination}");

            var parent = Path.GetDirectoryName(destination);
            Directory.CreateDirectory(parent);
            var staging = Path.Combine(parent, $"WorldEditorV2-{Guid.NewGuid():N}.staging");
            Directory.CreateDirectory(staging);
            try
            {
                using (var stream = new FileStream(Path.Combine(staging, "heightmap.f32"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new BinaryWriter(stream))
                {
                    for (var row = 0; row < definition.SourceHeight; row++)
                    {
                        if (EditorUtility.DisplayCancelableProgressBar("Importing heightmap", $"Row {row + 1} of {definition.SourceHeight}",
                            (float)row / definition.SourceHeight))
                            throw new OperationCanceledException("Heightmap import canceled.");
                        writeRow(flipZ ? definition.SourceHeight - 1 - row : row, writer);
                    }
                }

                File.WriteAllText(Path.Combine(staging, "world.json"), JsonUtility.ToJson(definition, true));
                Directory.Move(staging, destination);
            }
            catch (Exception exception)
            {
                try
                {
                    if (Directory.Exists(staging))
                        Directory.Delete(staging, true);
                }
                catch (Exception cleanupException)
                {
                    exception.Data["Staging cleanup failure"] = cleanupException;
                }
                throw;
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
        }

        private static void WriteHeight(BinaryWriter writer, float height)
        {
            if (!float.IsFinite(height) || height < 0f || height > 1f)
                throw new InvalidDataException("Heightmap samples must be finite and between zero and one.");
            writer.Write(height);
        }
    }
}
