using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Game.Client.Rendering;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>Packs every used terrain material into the albedo-height and normal-surface texture arrays and a palette asset.</summary>
    internal static class TerrainMaterialArrayBuilder
    {
        internal const int SLICE_SIZE = 1024;
        private const int MAX_COLUMNS = 16;
        private const string DECODER_SHADER = "Hidden/TerrainNormalDecoder";

        internal readonly struct Skipped
        {
            internal Skipped(string guid, string reason) { Guid = guid; Reason = reason; }
            internal string Guid { get; }
            internal string Reason { get; }
        }

        internal static string PalettePath(string sourceKey) => FolderPath(sourceKey) + "/Palette.asset";

        private static string FolderPath(string sourceKey) => "Assets/Generated/TerrainMaterials/" + sourceKey;

        // Materials that load and have an albedo map, in ordinal GUID order; the others are added to skipped.
        internal static List<string> PackableGuids(IEnumerable<string> materialGuids, List<Skipped> skipped)
        {
            var guids = new List<string>(materialGuids);
            guids.Sort(StringComparer.Ordinal);
            var packable = new List<string>();
            foreach (var guid in guids)
            {
                var material = Load(guid);
                if (material == null) skipped.Add(new Skipped(guid, "Missing asset"));
                else if (material.Albedo == null) skipped.Add(new Skipped(guid, "No albedo map"));
                else packable.Add(guid);
            }
            return packable;
        }

        private static TerrainMaterial Load(string guid)
            => AssetDatabase.LoadAssetAtPath<TerrainMaterial>(AssetDatabase.GUIDToAssetPath(guid));

        // Hash of every packable material in ID order: values, enums, source dependencies and the slice size.
        internal static string ContentHash(IReadOnlyList<string> materialGuids)
        {
            var text = new StringBuilder();
            var culture = CultureInfo.InvariantCulture;
            foreach (var guid in materialGuids)
            {
                var material = Load(guid);
                text.Append(guid).Append('|')
                    .Append(material.TileSize.ToString("R", culture)).Append('|')
                    .Append(material.NormalStrength.ToString("R", culture)).Append('|')
                    .Append(material.Metallic.ToString("R", culture)).Append('|')
                    .Append(material.HeightContrast.ToString("R", culture)).Append('|')
                    .Append(material.TintVariation.ToString("R", culture)).Append('|')
                    .Append(material.Smoothness.ToString("R", culture)).Append('|')   // packed into the surface channel without a surface map
                    .Append((int)material.NormalConventionKind).Append('|')
                    .Append((int)material.SurfaceKind).Append('|')
                    .Append((int)material.Transition).Append('|')
                    .Append(material.SurfaceLevel.ToString("R", culture)).Append('|')
                    .Append(material.GrassDensity.ToString("R", culture)).Append('|')
                    .Append(material.StoneDensity.ToString("R", culture)).Append('|')
                    .Append(material.StoneMaterial != null ? AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(material.StoneMaterial)) : "-").Append('|');
                foreach (var map in new[] { material.Albedo, material.Normal, material.Surface, material.Occlusion, material.Height })
                    text.Append(map == null ? "-" : AssetDatabase.GetAssetDependencyHash(AssetDatabase.GetAssetPath(map)).ToString()).Append('|');
                text.Append('\n');
            }
            text.Append(SLICE_SIZE);
            using var sha = SHA256.Create();
            var digest = sha.ComputeHash(Encoding.UTF8.GetBytes(text.ToString()));
            var hex = new StringBuilder(digest.Length * 2);
            foreach (var b in digest) hex.Append(b.ToString("x2"));
            return hex.ToString();
        }

        // Edge width (blend-score units) and scatter strength for each transition style. Soft matches the original blend.
        private static (float edgeWidth, float scatter) TransitionValues(TerrainMaterial.TransitionStyle style) => style switch
        {
            TerrainMaterial.TransitionStyle.Sharp => (0.04f, 0f),
            TerrainMaterial.TransitionStyle.Scatter => (0.06f, 0.6f),
            _ => (0.2f, 0f)
        };

        internal static (TerrainMaterialPalette Palette, IReadOnlyList<Skipped> Skipped)
            Build(string sourceKey, IEnumerable<string> materialGuids)
        {
            var skipped = new List<Skipped>();
            var packable = PackableGuids(materialGuids, skipped);
            if (packable.Count > TerrainMaterialPalette.MAX_MATERIALS)
                throw new InvalidOperationException("More than 255 terrain materials are used. Remove some variants.");
            if (packable.Count == 0)
                throw new InvalidOperationException("No terrain materials with an albedo map are assigned.");

            var columns = Math.Min(packable.Count, MAX_COLUMNS);
            var rows = (packable.Count + MAX_COLUMNS - 1) / MAX_COLUMNS;
            var width = columns * SLICE_SIZE;
            var height = rows * SLICE_SIZE;
            var albedoHeight = NewAtlas(width, height);
            var normalSurface = NewAtlas(width, height);
            var properties = new TerrainMaterialProperties[packable.Count];
            var decoder = new Material(Shader.Find(DECODER_SHADER)) { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                for (var id = 0; id < packable.Count; id++)
                {
                    var material = Load(packable[id]);
                    if (EditorUtility.DisplayCancelableProgressBar("Terrain material arrays", material.name, (float)id / packable.Count))
                        throw new OperationCanceledException();
                    var (edgeWidth, scatter) = TransitionValues(material.Transition);
                    var stoneGuid = material.StoneMaterial != null
                        ? AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(material.StoneMaterial)) : null;
                    var stoneMaterial = stoneGuid != null ? packable.IndexOf(stoneGuid) : -1;   // -1 also when it isn't packed
                    properties[id] = new TerrainMaterialProperties(material.TileSize, material.NormalStrength,
                        material.Metallic, material.HeightContrast, material.TintVariation, edgeWidth, scatter, material.SurfaceLevel,
                        material.GrassDensity, material.StoneDensity, stoneMaterial);
                    Compose(material, decoder, out var ah, out var ns);
                    Place(albedoHeight, ah, id, columns, rows, width);
                    Place(normalSurface, ns, id, columns, rows, width);
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(decoder);
                EditorUtility.ClearProgressBar();
            }

            var folder = FolderPath(sourceKey);
            Directory.CreateDirectory(folder);
            var albedoPath = folder + "/AlbedoHeight.png";
            var normalPath = folder + "/NormalSurface.png";
            WriteAtlas(albedoPath, albedoHeight, width, height, true);
            WriteAtlas(normalPath, normalSurface, width, height, false);
            AssetDatabase.Refresh();
            ConfigureImporter(albedoPath, columns, rows, true);
            ConfigureImporter(normalPath, columns, rows, false);
            var albedoArray = AssetDatabase.LoadAssetAtPath<Texture2DArray>(albedoPath);
            var normalArray = AssetDatabase.LoadAssetAtPath<Texture2DArray>(normalPath);
            if (albedoArray == null || normalArray == null)
                throw new InvalidOperationException("The packed atlases did not import as texture arrays.");

            var palettePath = PalettePath(sourceKey);
            var palette = AssetDatabase.LoadAssetAtPath<TerrainMaterialPalette>(palettePath);
            if (palette == null)
            {
                palette = ScriptableObject.CreateInstance<TerrainMaterialPalette>();
                AssetDatabase.CreateAsset(palette, palettePath);
            }
            palette.EditorAssign(albedoArray, normalArray, packable.ToArray(), properties, ContentHash(packable));
            EditorUtility.SetDirty(palette);
            AssetDatabase.SaveAssets();
            return (palette, skipped);
        }

        private static Color32[] NewAtlas(int width, int height)
        {
            var pixels = new Color32[width * height];
            Array.Fill(pixels, new Color32(128, 128, 128, 128));
            return pixels;
        }

        private static void Compose(TerrainMaterial material, Material decoder, out Color32[] albedoHeight, out Color32[] normalSurface)
        {
            var albedo = Sample(material.Albedo, null);
            var height = material.Height != null ? Sample(material.Height, null) : null;
            var normal = material.Normal != null
                ? Sample(material.Normal, Importer(material.Normal)?.textureType == TextureImporterType.NormalMap ? decoder : null) : null;
            var surface = material.Surface != null ? Sample(material.Surface, null) : null;
            var occlusion = material.Occlusion != null ? Sample(material.Occlusion, null) : null;
            var fallbackSmoothness = (byte)Mathf.RoundToInt(material.Smoothness * 255f);
            var directX = material.NormalConventionKind == TerrainMaterial.NormalConvention.DirectX;
            var smoothnessMap = material.SurfaceKind == TerrainMaterial.SurfaceMapKind.Smoothness;

            albedoHeight = new Color32[SLICE_SIZE * SLICE_SIZE];
            normalSurface = new Color32[SLICE_SIZE * SLICE_SIZE];
            for (var i = 0; i < albedoHeight.Length; i++)
            {
                albedoHeight[i] = new Color32(albedo[i].r, albedo[i].g, albedo[i].b, height != null ? height[i].r : (byte)128);
                var r = normal != null ? normal[i].r : (byte)128;
                var g = normal != null ? (directX ? (byte)(255 - normal[i].g) : normal[i].g) : (byte)128;
                var b = surface != null ? (smoothnessMap ? surface[i].r : (byte)(255 - surface[i].r)) : fallbackSmoothness;
                normalSurface[i] = new Color32(r, g, b, occlusion != null ? occlusion[i].r : (byte)255);
            }
        }

        // Resamples a map to SLICE_SIZE², halving first when it is more than twice that size. The target matches the
        // source's colour space, so the stored bytes are preserved.
        private static Color32[] Sample(Texture2D source, Material decoder)
        {
            var srgb = GraphicsFormatUtility.IsSRGBFormat(source.graphicsFormat);
            var readWrite = srgb ? RenderTextureReadWrite.sRGB : RenderTextureReadWrite.Linear;
            Texture current = source;
            RenderTexture owned = null;
            var width = source.width;
            var height = source.height;
            var first = true;
            try
            {
                while (true)
                {
                    var large = Mathf.Max(width, height) > 2 * SLICE_SIZE;
                    var nextWidth = large ? Mathf.Max(1, width / 2) : SLICE_SIZE;
                    var nextHeight = large ? Mathf.Max(1, height / 2) : SLICE_SIZE;
                    var target = RenderTexture.GetTemporary(nextWidth, nextHeight, 0, RenderTextureFormat.ARGB32, readWrite);
                    if (first && decoder != null) Graphics.Blit(current, target, decoder);
                    else Graphics.Blit(current, target);
                    if (owned != null) RenderTexture.ReleaseTemporary(owned);
                    owned = target;
                    current = target;
                    width = nextWidth;
                    height = nextHeight;
                    first = false;
                    if (!large) break;
                }
                var previous = RenderTexture.active;
                RenderTexture.active = owned;
                var readback = new Texture2D(SLICE_SIZE, SLICE_SIZE, TextureFormat.RGBA32, false, !srgb);
                try
                {
                    readback.ReadPixels(new Rect(0, 0, SLICE_SIZE, SLICE_SIZE), 0, 0);
                    return readback.GetPixels32();
                }
                finally
                {
                    RenderTexture.active = previous;
                    UnityEngine.Object.DestroyImmediate(readback);
                }
            }
            finally
            {
                if (owned != null) RenderTexture.ReleaseTemporary(owned);
            }
        }

        // Slice id goes to cell (id % columns, id / columns), counted from the top left, which is the order a texture array is cut in.
        private static void Place(Color32[] atlas, Color32[] slice, int id, int columns, int rows, int atlasWidth)
        {
            var x0 = id % columns * SLICE_SIZE;
            var y0 = (rows - 1 - id / columns) * SLICE_SIZE;
            for (var y = 0; y < SLICE_SIZE; y++)
                Array.Copy(slice, y * SLICE_SIZE, atlas, (y0 + y) * atlasWidth + x0, SLICE_SIZE);
        }

        private static void WriteAtlas(string path, Color32[] pixels, int width, int height, bool srgb)
        {
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false, !srgb);
            try
            {
                texture.SetPixels32(pixels);
                File.WriteAllBytes(path, ImageConversion.EncodeToPNG(texture));
            }
            finally { UnityEngine.Object.DestroyImmediate(texture); }
        }

        private static void ConfigureImporter(string path, int columns, int rows, bool srgb)
        {
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var importer = (TextureImporter)AssetImporter.GetAtPath(path);
            var settings = new TextureImporterSettings();
            importer.ReadTextureSettings(settings);
            settings.textureShape = TextureImporterShape.Texture2DArray;
            settings.flipbookColumns = columns;
            settings.flipbookRows = rows;
            importer.SetTextureSettings(settings);
            importer.sRGBTexture = srgb;
            importer.alphaSource = TextureImporterAlphaSource.FromInput;
            importer.mipmapEnabled = true;
            importer.mipmapFilter = TextureImporterMipFilter.KaiserFilter;
            importer.isReadable = false;
            importer.wrapMode = TextureWrapMode.Repeat;
            importer.filterMode = FilterMode.Trilinear;
            importer.anisoLevel = 8;
            importer.maxTextureSize = 16384;
            var standalone = importer.GetPlatformTextureSettings("Standalone");
            standalone.overridden = true;
            standalone.maxTextureSize = 16384;
            standalone.format = TextureImporterFormat.BC7;
            importer.SetPlatformTextureSettings(standalone);
            importer.SaveAndReimport();
        }

        private static TextureImporter Importer(Texture2D texture)
            => AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(texture)) as TextureImporter;
    }
}
