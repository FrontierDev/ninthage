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
        /// <summary>Imports a little-endian unsigned 16-bit raster, optionally reversing its row order or replacing an existing source.</summary>
        /// <remarks>Close the open source provider and preview before replacing an existing source.</remarks>
        public static void ImportRaw16(string sourcePath, WorldAuthoringDefinition definition,
            GameConfiguration configuration, bool flipZ, bool replaceExisting = false)
        {
            if (definition == null)
                throw new ArgumentNullException(nameof(definition));

            using var stream = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var reader = new BinaryReader(stream);
            if (stream.Length != checked((long)definition.SourceWidth * definition.SourceHeight * sizeof(ushort)))
                throw new InvalidDataException("RAW heightmap length does not match the source dimensions.");

            Import(definition, configuration, flipZ, replaceExisting, (row, writer) =>
            {
                stream.Seek(checked((long)row * definition.SourceWidth * sizeof(ushort)), SeekOrigin.Begin);
                for (var x = 0; x < definition.SourceWidth; x++)
                    WriteHeight(writer, reader.ReadUInt16() / 65535f);
            });
        }

        /// <summary>Imports a readable linear, uncompressed texture, optionally reversing its row order or replacing an existing source.</summary>
        /// <remarks>Close the open source provider and preview before replacing an existing source.</remarks>
        public static void ImportTexture(Texture2D source, WorldAuthoringDefinition definition,
            GameConfiguration configuration, bool flipZ, bool replaceExisting = false)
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
            Import(definition, configuration, flipZ, replaceExisting, (row, writer) =>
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
            bool flipZ, bool replaceExisting, Action<int, BinaryWriter> writeRow)
        {
            definition.Validate(configuration);
            var destination = WorldAuthoringDefinition.DATA_PATH;
            var backupPath = destination + ".backup";
            if (Directory.Exists(backupPath) || File.Exists(backupPath))
                throw new IOException($"World source backup exists at '{backupPath}'. Recover it before importing.");
            if (File.Exists(destination))
                throw new IOException($"World source path is a file: {destination}");
            var destinationExists = Directory.Exists(destination);
            if (destinationExists && !replaceExisting)
                throw new IOException($"World source already exists: {destination}");
            if (replaceExisting && !destinationExists)
                throw new IOException($"World source does not exist for replacement: {destination}");
            if (replaceExisting)
            {
                var tilesPath = Path.Combine(destination, "Tiles");
                const string SCENES_PATH = "Assets/Scenes/WorldEditorV2";
                if (Directory.Exists(tilesPath) || File.Exists(tilesPath))
                    throw new IOException($"Cannot replace the world source while authored output exists: {tilesPath}");
                if (Directory.Exists(SCENES_PATH) || File.Exists(SCENES_PATH))
                    throw new IOException($"Cannot replace the world source while authored output exists: {SCENES_PATH}");
                foreach (var path in Directory.EnumerateFileSystemEntries(destination))
                {
                    var name = Path.GetFileName(path);
                    if (name == "Processed" && Directory.Exists(path))
                    {
                        HeightmapProcessor.ValidateResultContents(path);
                        continue;
                    }
                    if (Directory.Exists(path) || (name != "world.json" && name != "heightmap.f32"
                        && name != "world.json.meta" && name != "heightmap.f32.meta" && name != "Processed.meta"))
                        throw new IOException($"Unexpected world source content prevents replacement: {path}");
                }
            }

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
                if (!replaceExisting)
                {
                    Directory.Move(staging, destination);
                }
                else
                {
                    Directory.Move(destination, backupPath);
                    try
                    {
                        Directory.Move(staging, destination);
                    }
                    catch (Exception exception)
                    {
                        try
                        {
                            Directory.Move(backupPath, destination);
                        }
                        catch (Exception rollbackException)
                        {
                            throw new IOException(
                                $"World replacement failed and the original source remains at '{backupPath}'. Restore it before retrying.",
                                new AggregateException(exception, rollbackException));
                        }
                        throw;
                    }

                    try
                    {
                        Directory.Delete(backupPath, true);
                    }
                    catch (Exception exception)
                    {
                        Debug.LogWarning($"New world source imported, but old backup remains at '{backupPath}': {exception.Message}");
                    }
                }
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
