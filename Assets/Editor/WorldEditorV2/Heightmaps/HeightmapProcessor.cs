using Game.Editor.WorldEditorV2.Data;
using System;
using System.IO;
using System.Security.Cryptography;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Heightmaps
{
    /// <summary>Builds and publishes a bounded processed raster derived from the original source.</summary>
    public static class HeightmapProcessor
    {
        private const int BLOCK = 256;
        private static readonly string RESULT_PATH = Path.Combine(WorldAuthoringDefinition.DATA_PATH, "Processed");

        internal static void ValidateResultContents(string path)
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(path))
            {
                var name = Path.GetFileName(entry);
                if (Directory.Exists(entry) || (name != "heightmap.f32" && name != "continent.u8"
                    && name != "processing.json" && name != "heightmap.f32.meta"
                    && name != "continent.u8.meta" && name != "processing.json.meta"))
                    throw new IOException($"Unexpected processed source content: {entry}");
            }
        }

        private static string SourceHash()
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[65536];
            foreach (var name in new[] { "world.json", "heightmap.f32" })
            {
                using var stream = File.OpenRead(Path.Combine(WorldAuthoringDefinition.DATA_PATH, name));
                int count;
                while ((count = stream.Read(buffer, 0, buffer.Length)) != 0) hash.AppendData(buffer, 0, count);
            }
            return BitConverter.ToString(hash.GetHashAndReset()).Replace("-", "");
        }

        /// <summary>Reads and validates the committed result for an original source, or returns null.</summary>
        public static HeightmapProcessingDefinition ReadDefinition(HeightmapTileProvider original)
        {
            if (original.IsProcessed) throw new ArgumentException("An original provider is required.", nameof(original));
            return ReadDefinition(original.Definition);
        }

        internal static HeightmapProcessingDefinition ReadDefinition(WorldAuthoringDefinition world)
        {
            if (File.Exists(RESULT_PATH)) throw new InvalidDataException($"Processed source path is a file: {RESULT_PATH}");
            if (!Directory.Exists(RESULT_PATH)) return null;
            ValidateResultContents(RESULT_PATH);
            var definition = JsonUtility.FromJson<HeightmapProcessingDefinition>(File.ReadAllText(Path.Combine(RESULT_PATH, "processing.json")));
            if (definition == null) throw new InvalidDataException("Processed settings are missing or invalid.");
            definition.Validate(world, true);
            var samples = checked((long)world.SourceWidth * world.SourceHeight);
            if (new FileInfo(Path.Combine(RESULT_PATH, "heightmap.f32")).Length != checked(samples * sizeof(float))
                || new FileInfo(Path.Combine(RESULT_PATH, "continent.u8")).Length != samples)
                throw new InvalidDataException("Processed source dimensions do not match the world.");
            if (!string.Equals(definition.SourceSha256, SourceHash(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Processed source does not match the original world.");
            return definition;
        }

        /// <summary>Processes the original raster and publishes it only after all passes succeed.</summary>
        public static void Process(HeightmapTileProvider original, Texture2D continentMask, bool flipMaskZ,
            HeightmapProcessingDefinition settings, ComputeShader shader)
        {
            if (original == null || original.IsProcessed) throw new ArgumentException("An original provider is required.", nameof(original));
            var world = original.Definition;
            settings.Validate(world, false);
            if (!SystemInfo.supportsComputeShaders || shader == null)
                throw new NotSupportedException("Heightmap processing requires a supported compute shader.");
            var remap = shader.FindKernel("RemapHeightmap");
            var smooth = shader.FindKernel("SmoothHeightmap");
            var tiles = Path.Combine(WorldAuthoringDefinition.DATA_PATH, "Tiles");
            const string SCENES = "Assets/Scenes/WorldEditorV2";
            if (Directory.Exists(tiles) || File.Exists(tiles) || Directory.Exists(SCENES) || File.Exists(SCENES))
                throw new IOException("Cannot process the world after detailed terrain authoring has begun.");
            var backup = RESULT_PATH + ".backup";
            var worldBackup = WorldAuthoringDefinition.DATA_PATH + ".backup";
            if (Directory.Exists(backup) || File.Exists(backup)) throw new IOException($"Recover processed backup before retrying: {backup}");
            if (Directory.Exists(worldBackup) || File.Exists(worldBackup)) throw new IOException($"Recover world backup before retrying: {worldBackup}");
            var previous = ReadDefinition(world);
            if (continentMask == null && previous == null) throw new InvalidDataException("Select an aligned continent mask.");
            if (continentMask != null)
            {
                if (!continentMask.isReadable || continentMask.width != world.SourceWidth || continentMask.height != world.SourceHeight)
                    throw new InvalidDataException("Continent mask must be readable and match source dimensions.");
                var importer = AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(continentMask)) as TextureImporter;
                if (importer == null || importer.sRGBTexture || importer.textureCompression != TextureImporterCompression.Uncompressed)
                    throw new InvalidDataException("Continent mask must have a linear, uncompressed source importer.");
                importer.GetSourceTextureWidthAndHeight(out var width, out var height);
                if (width != world.SourceWidth || height != world.SourceHeight)
                    throw new InvalidDataException("Continent mask source dimensions differ from loaded dimensions.");
            }
            var identity = SourceHash();
            var committed = new HeightmapProcessingDefinition(settings.SeaLevel, settings.LandFreeboard, settings.PlateauCount,
                settings.PlateauTop, settings.PlateauSharpness, settings.SmoothingPasses, settings.SmoothingStrength,
                identity, Guid.NewGuid().ToString("N"));
            committed.Validate(world, true);
            var parent = Path.GetDirectoryName(WorldAuthoringDefinition.DATA_PATH);
            var staging = Path.Combine(parent, $"WorldEditorV2-Processed-{Guid.NewGuid():N}.staging");
            Directory.CreateDirectory(staging);
            try
            {
                var maskPath = Path.Combine(staging, "continent.u8");
                if (continentMask == null) File.Copy(Path.Combine(RESULT_PATH, "continent.u8"), maskPath);
                else WriteMask(continentMask, flipMaskZ, maskPath);
                using (var input = new ComputeBuffer(258 * 258, sizeof(float)))
                using (var land = new ComputeBuffer(258 * 258, sizeof(uint)))
                using (var output = new ComputeBuffer(BLOCK * BLOCK, sizeof(float)))
                {
                    var source = new float[258 * 258];
                    var mask = new uint[258 * 258];
                    var result = new float[BLOCK * BLOCK];
                    var row = new float[258];
                    var maskRow = new byte[258];
                    shader.SetFloat("_LandFloor", (float)(((double)settings.SeaLevel + settings.LandFreeboard - world.MinHeight) / (world.MaxHeight - (double)world.MinHeight)));
                    shader.SetInt("_PlateauCount", settings.PlateauCount);
                    shader.SetFloat("_PlateauTop", settings.PlateauTop);
                    shader.SetFloat("_PlateauSharpness", settings.PlateauSharpness);
                    shader.SetFloat("_SmoothStrength", settings.SmoothingStrength);
                    string previousPath = null;
                    for (var pass = 0; pass <= settings.SmoothingPasses; pass++)
                    {
                        var nextPath = Path.Combine(staging, pass % 2 == 0 ? "pass-a.f32" : "pass-b.f32");
                        ProcessPass(original, maskPath, previousPath, nextPath, pass, settings.SmoothingPasses,
                            shader, pass == 0 ? remap : smooth, input, land, output, source, mask, result, row, maskRow);
                        if (previousPath != null) File.Delete(previousPath);
                        previousPath = nextPath;
                    }
                    File.Move(previousPath, Path.Combine(staging, "heightmap.f32"));
                }
                File.WriteAllText(Path.Combine(staging, "processing.json"), JsonUtility.ToJson(committed, true));
                if (!Directory.Exists(RESULT_PATH)) Directory.Move(staging, RESULT_PATH);
                else
                {
                    Directory.Move(RESULT_PATH, backup);
                    try { Directory.Move(staging, RESULT_PATH); }
                    catch (Exception exception)
                    {
                        try { Directory.Move(backup, RESULT_PATH); }
                        catch (Exception rollback) { throw new IOException($"Processing failed; restore the original result from '{backup}'.", new AggregateException(exception, rollback)); }
                        throw;
                    }
                    try { Directory.Delete(backup, true); }
                    catch (Exception exception) { Debug.LogWarning($"Processed result committed, but backup remains at '{backup}': {exception.Message}"); }
                }
            }
            catch (Exception exception)
            {
                try { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
                catch (Exception cleanup) { exception.Data["Staging cleanup failure"] = cleanup; }
                throw;
            }
            finally { EditorUtility.ClearProgressBar(); }
        }

        private static void WriteMask(Texture2D texture, bool flipZ, string path)
        {
            var single = texture.format == TextureFormat.R8 || texture.format == TextureFormat.R16 || texture.format == TextureFormat.RFloat;
            using var writer = new BinaryWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None));
            for (var z = 0; z < texture.height; z++)
            {
                var pixels = texture.GetPixels(0, flipZ ? texture.height - 1 - z : z, texture.width, 1, 0);
                foreach (var pixel in pixels)
                {
                    if (!float.IsFinite(pixel.r) || pixel.r < 0 || pixel.r > 1 || (!single
                        && (!float.IsFinite(pixel.g) || !float.IsFinite(pixel.b)
                        || Math.Abs(pixel.r - pixel.g) > 1f / 65535f || Math.Abs(pixel.r - pixel.b) > 1f / 65535f
                        || Math.Abs(pixel.g - pixel.b) > 1f / 65535f)))
                        throw new InvalidDataException("Continent mask must contain finite grayscale samples in [0,1].");
                    writer.Write((byte)(pixel.r > 0.5f ? 1 : 0));
                }
            }
        }

        private static void ProcessPass(HeightmapTileProvider original, string maskPath, string previousPath, string outputPath,
            int pass, int passes, ComputeShader shader, int kernel, ComputeBuffer input, ComputeBuffer land, ComputeBuffer output,
            float[] source, uint[] mask, float[] result, float[] row, byte[] maskRow)
        {
            var width = original.Definition.SourceWidth;
            var height = original.Definition.SourceHeight;
            using var maskReader = new BinaryReader(File.OpenRead(maskPath));
            using var previous = previousPath == null ? null : new BinaryReader(File.OpenRead(previousPath));
            using var writer = new BinaryWriter(new FileStream(outputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None));
            writer.BaseStream.SetLength(checked((long)width * height * sizeof(float)));
            for (long blockZ = 0; blockZ < height; blockZ += BLOCK)
                for (long blockX = 0; blockX < width; blockX += BLOCK)
                {
                    var z = (int)blockZ;
                    var x = (int)blockX;
                    if (EditorUtility.DisplayCancelableProgressBar("Processing heightmap", $"Pass {pass + 1} of {passes + 1}",
                        (float)((pass + (double)z / height) / (passes + 1))))
                        throw new OperationCanceledException("Heightmap processing canceled.");
                    var w = Math.Min(BLOCK, width - x);
                    var h = Math.Min(BLOCK, height - z);
                    var iw = w + (pass == 0 ? 0 : 2);
                    var ih = h + (pass == 0 ? 0 : 2);
                    for (var j = 0; j < ih; j++)
                    {
                        var gz = (int)Math.Clamp((long)z + j - (pass == 0 ? 0 : 1), 0L, (long)height - 1);
                        var start = Math.Max(0, x - (pass == 0 ? 0 : 1));
                        var end = (int)Math.Min((long)width - 1, (long)x + iw - (pass == 0 ? 1 : 2));
                        var count = end - start + 1;
                        if (pass == 0) original.ReadSourceRowSegment(gz, start, row, count);
                        else
                        {
                            previous.BaseStream.Seek(((long)gz * width + start) * sizeof(float), SeekOrigin.Begin);
                            for (var i = 0; i < count; i++) row[i] = previous.ReadSingle();
                        }
                        maskReader.BaseStream.Seek((long)gz * width + start, SeekOrigin.Begin);
                        for (var i = 0; i < count; i++)
                        {
                            maskRow[i] = maskReader.ReadByte();
                            if (maskRow[i] > 1) throw new InvalidDataException("Continent mask contains an invalid classification.");
                        }
                        for (var i = 0; i < iw; i++)
                        {
                            var gx = (int)Math.Clamp((long)x + i - (pass == 0 ? 0 : 1), 0L, (long)width - 1);
                            source[j * iw + i] = row[gx - start];
                            mask[j * iw + i] = maskRow[gx - start];
                        }
                    }
                    input.SetData(source, 0, 0, iw * ih);
                    land.SetData(mask, 0, 0, iw * ih);
                    shader.SetInts("_InputSize", iw, ih);
                    shader.SetInts("_OutputSize", w, h);
                    shader.SetBuffer(kernel, "_Input", input);
                    shader.SetBuffer(kernel, "_Land", land);
                    shader.SetBuffer(kernel, "_Output", output);
                    shader.Dispatch(kernel, (w + 7) / 8, (h + 7) / 8, 1);
                    output.GetData(result, 0, 0, w * h);
                    for (var j = 0; j < h; j++)
                    {
                        writer.BaseStream.Seek(((long)(z + j) * width + x) * sizeof(float), SeekOrigin.Begin);
                        for (var i = 0; i < w; i++)
                        {
                            var value = result[j * w + i];
                            if (!float.IsFinite(value) || value < 0 || value > 1) throw new InvalidDataException("GPU processing returned an invalid height.");
                            writer.Write(value);
                        }
                    }
                }
        }
    }
}
