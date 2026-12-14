using System;
using System.Collections.Generic;
using Stopwatch = System.Diagnostics.Stopwatch;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
        private FeatureConditionedHeightfields _conditionedFields;
        private Texture2D[] _conditionedViews, _featureRegionViews;
        private bool _featureApplyPending, _featureInspectionPending, _featureApproved;
        private bool _featureUseGpu = true;
        private double _featureOverviewSeconds;
        private FeatureOverviewBase _featureOverviewBase;
        private FeatureOverviewTimings _featureOverviewTimings;
        private string _featureApplyError, _featureInspectionError;
        private Rect _featureRegionBounds;
        private int _profilePlacement;
        private TerrainFeaturePosition? _profileA, _profileB;
        private double[] _profileDistance;
        private float[] _profileOriginal, _profileBase, _profileModified;

        private bool HasFeatureDraft => _featureEditing || _featureTool != FeatureTool.Select;
        private bool FeatureConditioningCurrent => ResamplingCurrent && _conditionedFields != null
            && ReferenceEquals(_conditionedFields.Input, _resampledFields)
            && ReferenceEquals(_conditionedFields.Document, _featureDocument)
            && _conditionedFields.Revision == _featureDocument.Revision;
        private bool FeatureConditioningApproved => FeatureConditioningCurrent && _featureApproved;
        private bool CanInspectFeatureResult => TerrainFeatureStage && _conditionedFields != null
            && !IsBusy && !HasFeatureDraft && !EditorApplication.isPlayingOrWillChangePlaymode;
        private Texture2D CurrentFeatureRegionTexture => _featureRegionViews == null
            ? null : _featureRegionViews[_featureMapView];

        private static void DestroyFeatureTextures(Texture2D[] textures)
        {
            if (textures == null) return;
            foreach (var texture in textures)
                if (texture != null) DestroyImmediate(texture);
        }

        private void ClearFeatureProfileSamples()
        {
            _profileDistance = null;
            _profileOriginal = _profileBase = _profileModified = null;
        }

        private void ClearFeatureRegion()
        {
            DestroyFeatureTextures(_featureRegionViews);
            _featureRegionViews = null;
            _featureRegionBounds = default;
        }

        private void ReleaseFeatureConditioning()
        {
            ClearFeatureRegion();
            ClearFeatureProfileSamples();
            DestroyFeatureTextures(_conditionedViews);
            _conditionedViews = null;
            _conditionedFields?.Dispose();
            _conditionedFields = null;
            _featureApproved = false;
            _featureOverviewSeconds = 0d;
            _featureOverviewTimings = null;
            _featureApplyError = _featureInspectionError = null;
            _profileA = _profileB = null;
            _profilePlacement = 0;
            if (_featureMapView >= 2) _featureMapView = 0;
        }

        private static void FeatureProgress(string title, string message, float fraction)
        {
            if (EditorUtility.DisplayCancelableProgressBar(title, message, fraction))
                throw new OperationCanceledException(title + " canceled.");
        }

        private void QueueFeatureConditioning()
        {
            if (!CanEditTerrainFeatures || HasFeatureDraft) return;
            var input = _resampledFields;
            var document = _featureDocument;
            var revision = document.Revision;
            var summits = new List<TerrainFeatureDefinition>();
            for (var i = 0; i < document.Count; i++)
            {
                var feature = document.GetFeature(i);
                if (feature.Kind == TerrainFeatureKind.MountainSummit) summits.Add(feature);
            }
            var snapshot = summits.ToArray();
            var useGpu = _featureUseGpu;
            var token = ++_actionToken;
            _featureApplyPending = true;
            _profilePlacement = 0;
            _viewport?.CancelInteraction();
            EditorApplication.delayCall += () =>
            {
                if (this == null || token != _actionToken) return;
                FeatureConditionedHeightfields result = null;
                Texture2D[] views = null;
                try
                {
                    if (!_featureApplyPending || !ResamplingCurrent
                        || !ReferenceEquals(_resampledFields, input)
                        || !ReferenceEquals(_featureDocument, document) || document.Revision != revision
                        || EditorApplication.isPlayingOrWillChangePlaymode) return;
                    using var checkpoint = Checkpoints.Begin(WorldPipelineCheckpoints.FEATURES);
                    result = FeatureConditionedHeightfields.Build(input, document, revision, snapshot, useGpu, checkpoint.DirectoryPath);
                    var overviewWatch = Stopwatch.StartNew();
                    views = BuildConditionedOverview(result, out var overviewPixels, out var overviewTimings);
                    var overviewSeconds = overviewWatch.Elapsed.TotalSeconds;
                    WriteCheckpointOverview(checkpoint.DirectoryPath, overviewPixels);
                    checkpoint.Commit(writer => result.WriteCheckpoint(writer, overviewSeconds));
                    result.RetainCheckpoint();
                    // Publish both before destroying anything belonging to the previous result.
                    var previous = _conditionedFields;
                    var previousViews = _conditionedViews;
                    _conditionedFields = result;
                    _conditionedViews = views;
                    _featureOverviewSeconds = overviewSeconds;
                    _featureOverviewTimings = overviewTimings;
                    result = null;
                    views = null;
                    _featureApproved = false;
                    _featureApplyError = _featureInspectionError = null;
                    ClearFeatureRegion();
                    ClearFeatureProfileSamples();
                    _featureMapView = 2;
                    DestroyFeatureTextures(previousViews);
                    previous?.Dispose();
                    CheckpointPublished();
                }
                catch (Exception exception) { _featureApplyError = exception.Message; }
                finally
                {
                    result?.Dispose();
                    DestroyFeatureTextures(views);
                    EditorUtility.ClearProgressBar();
                    _featureApplyPending = false;
                    Repaint();
                }
            };
        }

        private static Color32 FeaturePixel(FeatureConditionedHeightfields result, int view,
            float h0, float h, byte type, byte allowed, float dx0, float dz0,
            float dx, float dz, float curvature)
        {
            var land = type == CoastlineConditionedFields.LAND;
            Color color;
            if (view == 0 || view == 2)
            {
                var y = view == 0 ? h0 : h;
                if (type == CoastlineConditionedFields.OCEAN)
                {
                    var coast = result.Input.Input.Input.Input;
                    color = Color.Lerp(new Color(0.29f, 0.53f, 0.64f), new Color(0.13f, 0.29f, 0.40f),
                        Mathf.Clamp01((coast.Applied.Sea - y) / coast.PreviewDepth));
                }
                else if (type == CoastlineConditionedFields.INLAND_WATER)
                    color = new Color(0.30f, 0.54f, 0.76f);
                else
                {
                    var source = result.Input.Input.Source;
                    var min = Mathf.Min(source.MinElevation, result.MinElevation);
                    var max = Mathf.Max(source.MaxElevation, result.MaxElevation);
                    var normal = new Vector3(view == 0 ? -dx0 : -dx, 1f, view == 0 ? -dz0 : -dz).normalized;
                    var light = new Vector3(-0.5f, 1f, 0.5f).normalized;
                    var shade = 0.55f + 0.45f * Mathf.Clamp01(Vector3.Dot(normal, light));
                    color = Color.Lerp(new Color(0.24f, 0.40f, 0.23f), new Color(0.84f, 0.82f, 0.72f),
                        Mathf.Clamp01((y - min) / Mathf.Max(1f, max - min))) * shade;
                }
            }
            else if (!land) color = new Color(0.12f, 0.24f, 0.34f);
            else if (view == 3 || view == 6)
            {
                var value = view == 3 ? h - h0 : curvature;
                var scale = view == 3 ? Mathf.Max(1f, result.MaxAbsCorrection)
                    : Mathf.Max(0.0001f, result.MaxAbsModifiedCurvature);
                color = Color.Lerp(new Color(0.55f, 0.55f, 0.55f),
                    value < 0f ? new Color(0.15f, 0.38f, 0.85f) : new Color(0.85f, 0.25f, 0.15f),
                    Mathf.Clamp01(Mathf.Abs(value) / scale));
            }
            else if (view == 4)
                color = allowed == 0 ? new Color(0.20f, 0.23f, 0.22f)
                    : h == h0 ? new Color(0.92f, 0.65f, 0.25f) : new Color(0.32f, 0.74f, 0.48f);
            else
            {
                var slope = Mathf.Atan(Mathf.Sqrt(dx * dx + dz * dz)) * Mathf.Rad2Deg;
                var middle = new Color(0.94f, 0.78f, 0.28f);
                color = slope <= 30f
                    ? Color.Lerp(new Color(0.18f, 0.26f, 0.23f), middle, slope / 30f)
                    : Color.Lerp(middle, new Color(0.85f, 0.25f, 0.15f), Mathf.Clamp01((slope - 30f) / 30f));
            }
            color.a = 1f;
            return color;
        }

        private static Color32[][] FeaturePixels(int count)
        {
            var pixels = new Color32[7][];
            for (var view = 0; view < pixels.Length; view++)
                if (view != 1) pixels[view] = new Color32[count];
            return pixels;
        }

        private static Texture2D[] CreateFeatureTextures(int width, int depth, Color32[][] pixels)
        {
            var textures = new Texture2D[7];
            try
            {
                for (var view = 0; view < textures.Length; view++)
                {
                    if (view == 1) continue;
                    var texture = new Texture2D(width, depth, TextureFormat.RGBA32, false, true)
                    {
                        hideFlags = HideFlags.HideAndDontSave,
                        filterMode = FilterMode.Point,
                        wrapMode = TextureWrapMode.Clamp
                    };
                    textures[view] = texture;
                    texture.SetPixels32(pixels[view]);
                    texture.Apply(false, true);
                }
                return textures;
            }
            catch
            {
                DestroyFeatureTextures(textures);
                throw;
            }
        }

        private static void RenderFeatureSamples(FeatureConditionedHeightfields result, RectInt core,
            int[] sampleX, int[] sampleZ, int startX, int endX, int startZ, int endZ,
            int pixelWidth, Color32[][] pixels)
        {
            var input = result.Input;
            var x0 = Math.Max(0, core.xMin - 1);
            var z0 = Math.Max(0, core.yMin - 1);
            var x1 = Math.Min(input.Width, core.xMax + 1);
            var z1 = Math.Min(input.Depth, core.yMax + 1);
            var w = x1 - x0;
            var d = z1 - z0;
            var count = checked(w * d);
            var height = new float[count];
            var original = new float[count];
            var types = new byte[count];
            var allowed = new byte[count];
            result.ReadRegion(x0, z0, w, d, height, types, original, allowed);
            for (var pz = startZ; pz < endZ; pz++)
                for (var px = startX; px < endX; px++)
                {
                    var x = sampleX[px] - x0;
                    var z = sampleZ[pz] - z0;
                    var i = z * w + x;
                    var p = pz * pixelWidth + px;
                    FeatureConditionedHeightfields.Derivatives(original, types, w, d, x, z,
                        input.Spacing, out var dx0, out var dz0, out _);
                    FeatureConditionedHeightfields.Derivatives(height, types, w, d, x, z,
                        input.Spacing, out var dx, out var dz, out var curvature);
                    for (var view = 0; view < 7; view++)
                        if (view != 1)
                            pixels[view][p] = FeaturePixel(result, view, original[i], height[i], types[i],
                                allowed[i], dx0, dz0, dx, dz, curvature);
                }
        }

        private static int[] FeatureSampleIndices(int sourceCount, int previewCount)
        {
            var indices = new int[previewCount];
            for (var i = 0; i < previewCount; i++)
                indices[i] = (int)Math.Floor((double)i * (sourceCount - 1) / (previewCount - 1) + 0.5d);
            return indices;
        }

        private static int LowerBound(int[] indices, int value)
        {
            var lo = 0;
            var hi = indices.Length;
            while (lo < hi)
            {
                var mid = lo + (hi - lo) / 2;
                if (indices[mid] < value) lo = mid + 1;
                else hi = mid;
            }
            return lo;
        }

        private sealed class FeatureOverviewBase
        {
            internal readonly ResampledHeightfields Input;
            internal readonly int[] X, Z;
            internal readonly float[] Height, Dx, Dz, Laplacian;
            internal readonly byte[] Types;
            internal readonly Color32[] Slope;

            internal FeatureOverviewBase(ResampledHeightfields input)
            {
                Input = input;
                X = FeatureSampleIndices(input.Width, input.PreviewWidth);
                Z = FeatureSampleIndices(input.Depth, input.PreviewDepth);
                var count = checked(X.Length * Z.Length);
                Height = new float[count];
                Dx = new float[count];
                Dz = new float[count];
                Laplacian = new float[count];
                Types = new byte[count];
                Slope = new Color32[count];
            }
        }

        // Applied-result diagnostics for this editor session only. The existing
        // persisted aggregate overview time remains the checkpoint diagnostic.
        private sealed class FeatureOverviewTimings
        {
            internal bool CacheHit;
            internal long BaseReadSamples, PatchReadSamples, PatchPixelWrites;
            internal double BaseSeconds, BackgroundSeconds, PatchSeconds, TextureSeconds;
        }

        private static RectInt ExpandOverviewRect(ResampledHeightfields input, RectInt rect)
        {
            var x0 = Math.Max(0, rect.xMin - 1);
            var z0 = Math.Max(0, rect.yMin - 1);
            var x1 = Math.Min(input.Width, rect.xMax + 1);
            var z1 = Math.Min(input.Depth, rect.yMax + 1);
            return new RectInt(x0, z0, x1 - x0, z1 - z0);
        }

        private static FeatureOverviewBase BuildFeatureOverviewBase(
            FeatureConditionedHeightfields result, FeatureOverviewTimings timings)
        {
            var input = result.Input;
            var cache = new FeatureOverviewBase(input);
            var pixelWidth = cache.X.Length;
            const int BLOCK = ResampledHeightfields.BLOCK_SIZE;
            var blocks = (long)input.BlocksX * input.BlocksZ;

            // Reuse exact-sized read arrays where the halo rectangle size
            // repeats. ReadRegion owns the canonical block/plane mapping.
            float[] height = null;
            byte[] types = null;
            for (var bz = 0; bz < input.BlocksZ; bz++)
                for (var bx = 0; bx < input.BlocksX; bx++)
                {
                    var core = new RectInt(bx * BLOCK, bz * BLOCK,
                        Math.Min(BLOCK, input.Width - bx * BLOCK),
                        Math.Min(BLOCK, input.Depth - bz * BLOCK));
                    var px0 = LowerBound(cache.X, core.xMin);
                    var px1 = LowerBound(cache.X, core.xMax);
                    var pz0 = LowerBound(cache.Z, core.yMin);
                    var pz1 = LowerBound(cache.Z, core.yMax);
                    if (px0 == px1 || pz0 == pz1) continue;
                    FeatureProgress("Terrain feature overview",
                        $"Cache base block {bx + 1}, {bz + 1}",
                        0.5f * (float)(((long)bz * input.BlocksX + bx) / (double)blocks));
                    var read = ExpandOverviewRect(input, core);
                    var count = checked(read.width * read.height);
                    if (height == null || height.Length != count)
                    {
                        height = new float[count];
                        types = new byte[count];
                    }
                    input.ReadRegion(read.x, read.y, read.width, read.height, height, types);
                    timings.BaseReadSamples += count;
                    for (var pz = pz0; pz < pz1; pz++)
                        for (var px = px0; px < px1; px++)
                        {
                            var x = cache.X[px] - read.x;
                            var z = cache.Z[pz] - read.y;
                            var i = z * read.width + x;
                            var p = pz * pixelWidth + px;
                            FeatureConditionedHeightfields.Derivatives(height, types,
                                read.width, read.height, x, z, input.Spacing,
                                out var dx, out var dz, out var laplacian);
                            cache.Height[p] = height[i];
                            cache.Types[p] = types[i];
                            cache.Dx[p] = dx;
                            cache.Dz[p] = dz;
                            cache.Laplacian[p] = laplacian;
                            // View 5 depends only on type and slope, never on
                            // the applied result's elevation/curvature bounds.
                            cache.Slope[p] = FeaturePixel(result, 5, height[i], height[i],
                                types[i], 0, dx, dz, dx, dz, laplacian);
                        }
                }
            return cache;
        }

        private static void RenderFeatureOverviewBackground(
            FeatureConditionedHeightfields result, FeatureOverviewBase cache, Color32[][] pixels)
        {
            var width = cache.X.Length;
            var depth = cache.Z.Length;
            const byte LAND = CoastlineConditionedFields.LAND;
            const byte WATER = CoastlineConditionedFields.OCEAN;

            // Exact existing palette values for unchanged land and water.
            // These views are independent of result bounds when h == h0
            // and allowed == 0. All non-land types share the same colours.
            var landDifference = FeaturePixel(result, 3, 0f, 0f, LAND, 0, 0f, 0f, 0f, 0f, 0f);
            var waterDifference = FeaturePixel(result, 3, 0f, 0f, WATER, 0, 0f, 0f, 0f, 0f, 0f);
            var landSupport = FeaturePixel(result, 4, 0f, 0f, LAND, 0, 0f, 0f, 0f, 0f, 0f);
            var waterSupport = FeaturePixel(result, 4, 0f, 0f, WATER, 0, 0f, 0f, 0f, 0f, 0f);
            Array.Copy(cache.Slope, pixels[5], cache.Slope.Length);

            for (var z = 0; z < depth; z++)
            {
                if ((z & 31) == 0)
                    FeatureProgress("Terrain feature overview", $"Render base row {z + 1}/{depth}",
                        0.5f + 0.25f * z / depth);
                var end = (z + 1) * width;
                for (var p = z * width; p < end; p++)
                {
                    var h = cache.Height[p];
                    var type = cache.Types[p];
                    var dx = cache.Dx[p];
                    var dz = cache.Dz[p];
                    var laplacian = cache.Laplacian[p];
                    // Recolour globally with this result's actual extrema.
                    // Never reuse elevation or curvature colours from an
                    // earlier applied result with different display scales.
                    var elevation = FeaturePixel(result, 0, h, h, type, 0,
                        dx, dz, dx, dz, laplacian);
                    pixels[0][p] = elevation;
                    pixels[2][p] = elevation;
                    pixels[3][p] = type == LAND ? landDifference : waterDifference;
                    pixels[4][p] = type == LAND ? landSupport : waterSupport;
                    pixels[6][p] = FeaturePixel(result, 6, h, h, type, 0,
                        dx, dz, dx, dz, laplacian);
                }
            }
        }

        private static void RenderFeatureOverviewPatches(FeatureConditionedHeightfields result,
            FeatureOverviewBase cache, Color32[][] pixels, FeatureOverviewTimings timings)
        {
            var input = result.Input;
            const int BLOCK = ResampledHeightfields.BLOCK_SIZE;
            for (var index = 0; index < result.PatchCount; index++)
            {
                // A modified sample changes its own views and can affect
                // derivative stencils of the four adjacent centres. Expand
                // the affected rectangle by one canonical sample, including
                // centres that are themselves outside the patch.
                var affected = ExpandOverviewRect(input, result.GetPatchBounds(index));
                for (var z = affected.yMin; z < affected.yMax; z += BLOCK)
                    for (var x = affected.xMin; x < affected.xMax; x += BLOCK)
                    {
                        var core = new RectInt(x, z,
                            Math.Min(BLOCK, affected.xMax - x),
                            Math.Min(BLOCK, affected.yMax - z));
                        var px0 = LowerBound(cache.X, core.xMin);
                        var px1 = LowerBound(cache.X, core.xMax);
                        var pz0 = LowerBound(cache.Z, core.yMin);
                        var pz1 = LowerBound(cache.Z, core.yMax);
                        if (px0 == px1 || pz0 == pz1) continue;
                        FeatureProgress("Terrain feature overview",
                            $"Render patch {index + 1}/{result.PatchCount}",
                            0.75f + 0.20f * index / result.PatchCount);
                        // RenderFeatureSamples obtains a further one-sample
                        // read halo and overlays ALL patches intersecting it.
                        // Therefore adjacent patch halos may overwrite the
                        // same pixels, but always with the same final values.
                        var read = ExpandOverviewRect(input, core);
                        timings.PatchReadSamples += (long)read.width * read.height;
                        timings.PatchPixelWrites += (long)(px1 - px0) * (pz1 - pz0);
                        RenderFeatureSamples(result, core, cache.X, cache.Z,
                            px0, px1, pz0, pz1, cache.X.Length, pixels);
                    }
            }
        }

        private Texture2D[] BuildConditionedOverview(FeatureConditionedHeightfields result,
            out Color32[][] pixels, out FeatureOverviewTimings timings)
        {
            timings = new FeatureOverviewTimings();
            var watch = Stopwatch.StartNew();
            var input = result.Input;
            var cache = _featureOverviewBase;
            timings.CacheHit = cache != null && ReferenceEquals(cache.Input, input);
            if (!timings.CacheHit)
            {
                // Publish only a fully built base cache. An interrupted scan
                // must not leave a partially initialized cache for later use.
                cache = BuildFeatureOverviewBase(result, timings);
                _featureOverviewBase = cache;
            }
            timings.BaseSeconds = watch.Elapsed.TotalSeconds;

            watch.Restart();
            pixels = FeaturePixels(checked(cache.X.Length * cache.Z.Length));
            RenderFeatureOverviewBackground(result, cache, pixels);
            timings.BackgroundSeconds = watch.Elapsed.TotalSeconds;

            watch.Restart();
            RenderFeatureOverviewPatches(result, cache, pixels, timings);
            timings.PatchSeconds = watch.Elapsed.TotalSeconds;

            watch.Restart();
            FeatureProgress("Terrain feature overview", "Create textures", 0.95f);
            var textures = CreateFeatureTextures(cache.X.Length, cache.Z.Length, pixels);
            timings.TextureSeconds = watch.Elapsed.TotalSeconds;
            return textures;
        }

        private static void WriteCheckpointOverview(string directory, Color32[][] pixels)
        {
            WorldPipelineCheckpoints.WriteFile(System.IO.Path.Combine(directory, "overview.bin"), writer =>
            {
                var buffer = new byte[65536];
                for (var view = 0; view < pixels.Length; view++)
                {
                    if (view == 1) continue;
                    var values = pixels[view];
                    for (var offset = 0; offset < values.Length;)
                    {
                        var count = Math.Min(buffer.Length / 4, values.Length - offset);
                        for (var i = 0; i < count; i++)
                        {
                            var v = values[offset + i]; var k = i * 4;
                            buffer[k] = v.r; buffer[k + 1] = v.g; buffer[k + 2] = v.b; buffer[k + 3] = v.a;
                        }
                        writer.Write(buffer, 0, count * 4); offset += count;
                    }
                }
            });
        }

        private void QueueFeatureRegion()
        {
            if (!CanInspectFeatureResult || _viewport == null) return;
            var result = _conditionedFields;
            var input = result.Input;
            var bounds = _viewport.GetVisibleWorldBounds(_viewportRect);
            if (bounds.width <= 0f || bounds.height <= 0f)
            {
                _featureInspectionError = "No visible world region.";
                return;
            }
            var s = input.Spacing;
            var x0 = (int)Math.Clamp(Math.Floor((bounds.xMin - input.MinX) / s), 0d, input.Width - 2d);
            var z0 = (int)Math.Clamp(Math.Floor((bounds.yMin - input.MinZ) / s), 0d, input.Depth - 2d);
            var x1 = (int)Math.Clamp(Math.Ceiling((bounds.xMax - input.MinX) / s), x0 + 1d, input.Width - 1d);
            var z1 = (int)Math.Clamp(Math.Ceiling((bounds.yMax - input.MinZ) / s), z0 + 1d, input.Depth - 1d);
            var w = x1 - x0 + 1;
            var d = z1 - z0 + 1;
            if (w > 1024 || d > 1024)
            {
                _featureInspectionError = "Zoom in before regional inspection (maximum 1024 × 1024 actual samples).";
                return;
            }
            var token = ++_actionToken;
            _featureInspectionPending = true;
            _profilePlacement = 0;
            _viewport.CancelInteraction();
            EditorApplication.delayCall += () =>
            {
                if (this == null || token != _actionToken) return;
                Texture2D[] views = null;
                try
                {
                    if (!_featureInspectionPending || !ReferenceEquals(_conditionedFields, result)
                        || EditorApplication.isPlayingOrWillChangePlaymode) return;
                    FeatureProgress("Regional inspection", "Read canonical samples", 0f);
                    var pixels = FeaturePixels(checked(w * d));
                    var xs = new int[w];
                    var zs = new int[d];
                    for (var i = 0; i < w; i++) xs[i] = x0 + i;
                    for (var i = 0; i < d; i++) zs[i] = z0 + i;
                    RenderFeatureSamples(result, new RectInt(x0, z0, w, d),
                        xs, zs, 0, w, 0, d, w, pixels);
                    FeatureProgress("Regional inspection", "Create textures", 0.9f);
                    views = CreateFeatureTextures(w, d, pixels);
                    var previous = _featureRegionViews;
                    _featureRegionViews = views;
                    views = null;
                    _featureRegionBounds = new Rect((float)(input.MinX + (double)x0 * s),
                        (float)(input.MinZ + (double)z0 * s), (w - 1) * s, (d - 1) * s);
                    _featureInspectionError = null;
                    DestroyFeatureTextures(previous);
                }
                catch (Exception exception) { _featureInspectionError = exception.Message; }
                finally
                {
                    DestroyFeatureTextures(views);
                    EditorUtility.ClearProgressBar();
                    _featureInspectionPending = false;
                    Repaint();
                }
            };
        }

        private void FeatureProfileClick(double x, double z, double metresPerPoint)
        {
            if (!CanInspectFeatureResult || _profilePlacement == 0 || _featureDocument == null
                || !_featureDocument.Contains(x, z)) return;
            var point = new TerrainFeaturePosition(x, z);
            if (_profilePlacement == 1) _profileA = point;
            else _profileB = point;
            _profilePlacement = 0;
            ClearFeatureProfileSamples();
            Repaint();
        }

        private void DrawFeatureInspectionOverlay(Func<double, double, Vector2> project)
        {
            if (_showTerrainFeatures) DrawTerrainFeatureOverlay(project);
            Vector2 a = default, b = default;
            var hasA = _profileA.HasValue && TryProject(_profileA.Value, project, out a);
            var hasB = _profileB.HasValue && TryProject(_profileB.Value, project, out b);
            if (hasA && hasB)
            {
                using (new Handles.DrawingScope(new Color(0.06f, 0.08f, 0.10f, 0.95f)))
                    Handles.DrawLine(a, b, 4f);
                using (new Handles.DrawingScope(Color.white)) Handles.DrawLine(a, b, 1.5f);
            }
            void Endpoint(Vector2 p, string label)
            {
                var rect = new Rect(p.x - 9f, p.y - 9f, 18f, 18f);
                EditorGUI.DrawRect(rect, new Color(0.06f, 0.08f, 0.10f, 0.95f));
                var style = new GUIStyle(EditorStyles.boldLabel) { alignment = TextAnchor.MiddleCenter };
                style.normal.textColor = Color.white;
                GUI.Label(rect, label, style);
            }
            if (hasA) Endpoint(a, "A");
            if (hasB) Endpoint(b, "B");
        }

        private void QueueFeatureProfile()
        {
            if (!CanInspectFeatureResult || !_profileA.HasValue || !_profileB.HasValue) return;
            var a = _profileA.Value;
            var b = _profileB.Value;
            var dx = b.X - a.X;
            var dz = b.Z - a.Z;
            var length = Math.Sqrt(dx * dx + dz * dz);
            if (length <= 0d)
            {
                _featureInspectionError = "Profile endpoints must be distinct.";
                return;
            }
            var result = _conditionedFields;
            var input = result.Input;
            var provider = _provider;
            var n = (int)Math.Min(1025d, Math.Max(2d, Math.Ceiling(length / input.Spacing) + 1d));
            var token = ++_actionToken;
            _featureInspectionPending = true;
            _profilePlacement = 0;
            _viewport?.CancelInteraction();
            EditorApplication.delayCall += () =>
            {
                if (this == null || token != _actionToken) return;
                try
                {
                    if (!_featureInspectionPending || !ReferenceEquals(_conditionedFields, result)
                        || !ReferenceEquals(_provider, provider) || EditorApplication.isPlayingOrWillChangePlaymode) return;
                    var definition = provider.Definition;
                    var elevationRange = (double)definition.MaxHeight - definition.MinHeight;
                    var distance = new double[n];
                    var original = new float[n];
                    var baseHeight = new float[n];
                    var modified = new float[n];
                    var heights = new float[4];
                    var baseSamples = new float[4];
                    var types = new byte[4];
                    for (var i = 0; i < n; i++)
                    {
                        if ((i & 31) == 0) FeatureProgress("Elevation profile", $"Sample {i + 1}/{n}", (float)i / n);
                        var t = (double)i / (n - 1);
                        var x = a.X + dx * t;
                        var z = a.Z + dz * t;
                        var u = Math.Clamp((x - input.MinX) / input.Spacing, 0d, input.Width - 1d);
                        var v = Math.Clamp((z - input.MinZ) / input.Spacing, 0d, input.Depth - 1d);
                        var ix = Math.Min(input.Width - 2, (int)Math.Floor(u));
                        var iz = Math.Min(input.Depth - 2, (int)Math.Floor(v));
                        result.ReadRegion(ix, iz, 2, 2, heights, types, baseSamples);
                        distance[i] = t * length;
                        original[i] = (float)(definition.MinHeight + provider.Sample(x, z) * elevationRange);
                        baseHeight[i] = FeatureConditionedHeightfields.Bilinear(baseSamples[0], baseSamples[1],
                            baseSamples[2], baseSamples[3], u - ix, v - iz);
                        modified[i] = FeatureConditionedHeightfields.Bilinear(heights[0], heights[1],
                            heights[2], heights[3], u - ix, v - iz);
                    }
                    _profileDistance = distance;
                    _profileOriginal = original;
                    _profileBase = baseHeight;
                    _profileModified = modified;
                    _featureInspectionError = null;
                }
                catch (Exception exception) { _featureInspectionError = exception.Message; }
                finally
                {
                    EditorUtility.ClearProgressBar();
                    _featureInspectionPending = false;
                    Repaint();
                }
            };
        }

        private void DrawFeatureProfile()
        {
            if (_profileDistance == null) return;
            var n = _profileDistance.Length;
            var length = _profileDistance[n - 1];
            float min = float.PositiveInfinity, max = float.NegativeInfinity;
            void Range(float[] values)
            {
                foreach (var v in values) { min = Math.Min(min, v); max = Math.Max(max, v); }
            }
            Range(_profileOriginal);
            Range(_profileBase);
            Range(_profileModified);
            if (max - min < 1f) { min -= 0.5f; max += 0.5f; }
            DrawInspectorMetric("Profile interval", $"{length / (n - 1):F1} m");
            DrawInspectorMetric("Applied revision", _conditionedFields.Revision.ToString());
            if (!FeatureConditioningCurrent) EditorGUILayout.HelpBox("Profile belongs to the stale applied result.", MessageType.Warning);
            var rect = GUILayoutUtility.GetRect(1f, 180f, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(rect, new Color(0.12f, 0.14f, 0.15f));
                var plot = new Rect(rect.x + 47f, rect.y + 12f, Mathf.Max(1f, rect.width - 57f), rect.height - 37f);
                var style = new GUIStyle(EditorStyles.miniLabel);
                style.normal.textColor = Color.white;
                Handles.BeginGUI();
                try
                {
                    for (var i = 0; i <= 4; i++)
                    {
                        var t = i / 4f;
                        var y = Mathf.Lerp(plot.yMax, plot.yMin, t);
                        using (new Handles.DrawingScope(new Color(1f, 1f, 1f, 0.18f)))
                            Handles.DrawLine(new Vector3(plot.xMin, y), new Vector3(plot.xMax, y));
                        GUI.Label(new Rect(rect.x + 2f, y - 8f, 45f, 16f), $"{Mathf.Lerp(min, max, t):F0}", style);
                    }
                    void Curve(float[] values, Color color)
                    {
                        Vector3 Point(int i) => new(plot.x + (float)(_profileDistance[i] / length) * plot.width,
                            plot.yMax - (values[i] - min) / (max - min) * plot.height, 0f);
                        using (new Handles.DrawingScope(color))
                            for (var i = 1; i < n; i++) Handles.DrawLine(Point(i - 1), Point(i), 2f);
                    }
                    Curve(_profileOriginal, new Color(0.93f, 0.73f, 0.32f));
                    Curve(_profileBase, new Color(0.76f, 0.77f, 0.79f));
                    Curve(_profileModified, new Color(0.31f, 0.81f, 0.46f));
                }
                finally { Handles.EndGUI(); }
                GUI.Label(new Rect(plot.x, plot.yMax + 4f, 75f, 16f), "0 km (A)", style);
                var end = new GUIStyle(style) { alignment = TextAnchor.MiddleRight };
                GUI.Label(new Rect(plot.xMax - 105f, plot.yMax + 4f, 105f, 16f), $"{length / 1000d:F2} km (B)", end);
            }
            EditorGUILayout.LabelField("Elevation (m) vs distance (km)", EditorStyles.miniLabel);
            DrawSidebarMarker(new Color(0.93f, 0.73f, 0.32f), "Original imported", _inspectorContentWidth);
            DrawSidebarMarker(new Color(0.76f, 0.77f, 0.79f), "Resampled base", _inspectorContentWidth);
            DrawSidebarMarker(new Color(0.31f, 0.81f, 0.46f), "Modified", _inspectorContentWidth);
        }

        private void DrawFeatureViewDescription()
        {
            if (_conditionedFields == null) return;
            var result = _conditionedFields;
            EditorGUILayout.LabelField($"Applied revision {result.Revision} — {(FeatureConditioningCurrent ? "current" : "stale")}",
                EditorStyles.wordWrappedMiniLabel);
            if (_featureMapView == 0 || _featureMapView == 2)
            {
                var source = result.Input.Input.Source;
                DrawInspectorMetric("Common height colours",
                    $"{Math.Min(source.MinElevation, result.MinElevation):F0} to {Math.Max(source.MaxElevation, result.MaxElevation):F0} m");
            }
            else if (_featureMapView == 3)
            {
                var scale = Mathf.Max(1f, result.MaxAbsCorrection);
                DrawSidebarMarker(new Color(0.15f, 0.38f, 0.85f), $"Lowered (-{scale:F1} m)", _inspectorContentWidth);
                DrawSidebarMarker(new Color(0.55f, 0.55f, 0.55f), "Unchanged (0 m)", _inspectorContentWidth);
                DrawSidebarMarker(new Color(0.85f, 0.25f, 0.15f), $"Raised (+{scale:F1} m)", _inspectorContentWidth);
            }
            else if (_featureMapView == 4)
            {
                DrawSidebarMarker(new Color(0.20f, 0.23f, 0.22f), "Outside allowed support / protected", _inspectorContentWidth);
                DrawSidebarMarker(new Color(0.92f, 0.65f, 0.25f), "Allowed, unchanged", _inspectorContentWidth);
                DrawSidebarMarker(new Color(0.32f, 0.74f, 0.48f), "Allowed, modified", _inspectorContentWidth);
            }
            else if (_featureMapView == 5)
            {
                DrawSidebarMarker(new Color(0.18f, 0.26f, 0.23f), "0 degrees", _inspectorContentWidth);
                DrawSidebarMarker(new Color(0.94f, 0.78f, 0.28f), "30 degrees", _inspectorContentWidth);
                DrawSidebarMarker(new Color(0.85f, 0.25f, 0.15f), "60+ degrees", _inspectorContentWidth);
            }
            else if (_featureMapView == 6)
            {
                var scale = Mathf.Max(0.0001f, result.MaxAbsModifiedCurvature);
                DrawSidebarMarker(new Color(0.15f, 0.38f, 0.85f), $"Negative (-{scale:G4} m^-1)", _inspectorContentWidth);
                DrawSidebarMarker(new Color(0.55f, 0.55f, 0.55f), "Zero curvature", _inspectorContentWidth);
                DrawSidebarMarker(new Color(0.85f, 0.25f, 0.15f), $"Positive (+{scale:G4} m^-1)", _inspectorContentWidth);
                EditorGUILayout.LabelField("Scale from solved patch diagnostics; values beyond limits saturate.",
                    EditorStyles.wordWrappedMiniLabel);
            }
            if (_featureMapView != 1)
                EditorGUILayout.LabelField(_featureRegionViews == null ? "Whole-world overview; zoom and inspect a region for actual samples."
                    : $"Cached region at {result.Input.Spacing} m spacing; outside region remains overview.",
                    EditorStyles.wordWrappedMiniLabel);
        }

        private void DrawFeatureApplicationControls()
        {
            DrawInspectorHeading("Apply terrain features");
            var count = 0;
            for (var i = 0; i < _featureDocument.Count; i++)
                if (_featureDocument.GetFeature(i).Kind == TerrainFeatureKind.MountainSummit) count++;
            DrawInspectorMetric("Saved summits", count.ToString());
            DrawInspectorMetric("Result", _conditionedFields == null ? "Not applied"
                : FeatureConditioningApproved ? "Approved" : FeatureConditioningCurrent ? "Current / unapproved" : "Stale");
            if (_conditionedFields != null)
                DrawInspectorMetric("Applied revision", _conditionedFields.Revision.ToString());
            if (!string.IsNullOrEmpty(_featureApplyError)) EditorGUILayout.HelpBox(_featureApplyError, MessageType.Error);
            using (new EditorGUI.DisabledScope(IsBusy || HasFeatureDraft))
                _featureUseGpu = EditorGUILayout.Popup("Solver backend", _featureUseGpu ? 0 : 1,
                    new[] { "GPU mixed precision", "CPU reference (double)" }) == 0;
            var gpuError = _featureUseGpu && count > 0 ? GpuSummitSolver.AdmissionError() : null;
            if (gpuError != null)
                EditorGUILayout.HelpBox(gpuError + " Select CPU reference explicitly.", MessageType.Warning);
            using (new EditorGUI.DisabledScope(!CanEditTerrainFeatures || HasFeatureDraft || gpuError != null))
                if (GUILayout.Button("Apply terrain features")) QueueFeatureConditioning();
            using (new EditorGUI.DisabledScope(!CanEditTerrainFeatures || HasFeatureDraft
                || !FeatureConditioningCurrent || FeatureConditioningApproved))
                if (GUILayout.Button(FeatureConditioningApproved ? "Approved" : "Approve applied terrain"))
                    ApproveFeatureCheckpoint();
            EditorGUILayout.HelpBox("Experimental constrained solve. Review real elevation, slope, curvature, profiles and summit plateaus before approval.",
                MessageType.Info);
            if (_conditionedFields == null) return;
            if (!FeatureConditioningCurrent)
                EditorGUILayout.HelpBox("The displayed applied result is stale. Reapply before approval.", MessageType.Warning);

            DrawInspectorHeading("Full-resolution region");
            using (new EditorGUI.DisabledScope(!CanInspectFeatureResult))
            {
                if (GUILayout.Button("Inspect current view at full resolution")) QueueFeatureRegion();
                using (new EditorGUI.DisabledScope(_featureRegionViews == null))
                    if (GUILayout.Button("Clear cached region")) ClearFeatureRegion();
            }
            if (_featureRegionViews != null)
                EditorGUILayout.LabelField($"Region: X {_featureRegionBounds.xMin:F0} to {_featureRegionBounds.xMax:F0} m; Z {_featureRegionBounds.yMin:F0} to {_featureRegionBounds.yMax:F0} m. Refresh after navigation.",
                    EditorStyles.wordWrappedMiniLabel);

            DrawInspectorHeading("Elevation cross-section");
            using (new EditorGUI.DisabledScope(!CanInspectFeatureResult))
            {
                EditorGUILayout.BeginHorizontal();
                try
                {
                    if (GUILayout.Button("Set A")) _profilePlacement = 1;
                    if (GUILayout.Button("Set B")) _profilePlacement = 2;
                    if (GUILayout.Button("Clear"))
                    {
                        _profileA = _profileB = null;
                        _profilePlacement = 0;
                        ClearFeatureProfileSamples();
                    }
                }
                finally { EditorGUILayout.EndHorizontal(); }
                if (_profilePlacement != 0)
                    EditorGUILayout.HelpBox(_profilePlacement == 1 ? "Click the map to place A." : "Click the map to place B.", MessageType.Info);
                using (new EditorGUI.DisabledScope(!_profileA.HasValue || !_profileB.HasValue))
                    if (GUILayout.Button("Sample elevation profile")) QueueFeatureProfile();
            }
            if (_profileA.HasValue) DrawInspectorMetric("A (X, Z)", $"{_profileA.Value.X:F0}, {_profileA.Value.Z:F0} m");
            if (_profileB.HasValue) DrawInspectorMetric("B (X, Z)", $"{_profileB.Value.X:F0}, {_profileB.Value.Z:F0} m");
            if (!string.IsNullOrEmpty(_featureInspectionError))
                EditorGUILayout.HelpBox(_featureInspectionError, MessageType.Error);
            DrawFeatureProfile();
        }

        private void DrawFeatureApplicationDiagnostics()
        {
            DrawInspectorHeading("Applied terrain features");
            if (!string.IsNullOrEmpty(_featureApplyError)) EditorGUILayout.HelpBox(_featureApplyError, MessageType.Error);
            var result = _conditionedFields;
            if (result == null)
            {
                EditorGUILayout.LabelField("No applied feature-conditioned result.", EditorStyles.wordWrappedMiniLabel);
                return;
            }
            DrawInspectorMetric("Status", FeatureConditioningApproved ? "Approved"
                : FeatureConditioningCurrent ? "Current / unapproved" : "Stale");
            DrawInspectorMetric("Applied revision", result.Revision.ToString());
            DrawInspectorMetric("Spacing", $"{result.Input.Spacing} m");
            DrawInspectorMetric("Patches", result.PatchCount.ToString());
            DrawInspectorMetric("Payload", $"{result.PayloadBytes / 1000000d:F2} MB");
            DrawInspectorMetric("Applied backend", result.SummitCount == 0 ? "Identity (no summits)"
                : result.UsedGpu ? "GPU mixed precision" : "CPU double reference");
            DrawInspectorMetric(result.UsedGpu ? "Scheduled GPU PCG steps" : "CPU PCG iterations",
                result.Iterations.ToString("N0"));
            DrawInspectorMetric("Active-set passes (total)", result.ActiveSetPasses.ToString("N0"));
            DrawInspectorMetric("Strictly solved faces", result.StrictPasses.ToString("N0"));
            DrawInspectorMetric("Hierarchy builds", result.HierarchyBuilds.ToString("N0"));
            DrawInspectorMetric("Prediction checks", result.PredictorChecks.ToString("N0"));
            DrawInspectorMetric("Early face transitions", result.EarlyTransitions.ToString("N0"));
            DrawInspectorMetric("Bound activations", result.BoundAdditions.ToString("N0"));
            DrawInspectorMetric("Bound releases", result.BoundReleases.ToString("N0"));
            DrawInspectorMetric("Most passes in one group", result.MaxPassesPerGroup.ToString("N0"));
            DrawInspectorMetric("Peak active bounds in one group", result.PeakActiveBounds.ToString("N0"));
            DrawInspectorMetric("Worst final residual / tolerance", result.WorstFinalResidualRatio.ToString("G5"));
            DrawInspectorMetric("Worst final projected gradient", result.WorstFinalProjectedGradient.ToString("G5"));
            EditorGUILayout.LabelField("Pass and transition totals include all solved groups. Bound activations/releases are events, not distinct samples. Early transitions use provisional GPU corrections only; every published group passes the strict CPU checks.",
                EditorStyles.wordWrappedMiniLabel);
            DrawInspectorMetric("Build wall time", $"{result.BuildSeconds:F2} s");
            DrawInspectorMetric("Solver wall time", $"{result.SolveSeconds:F2} s");
            DrawInspectorMetric("Patch disk I/O (within build)", $"{result.DiskSeconds:F2} s");
            DrawInspectorMetric("Overview (including reads)", $"{_featureOverviewSeconds:F2} s");
            var overview = _featureOverviewTimings;
            if (overview != null)
            {
                DrawInspectorMetric("Overview base cache", overview.CacheHit ? "Reused" : "Built");
                DrawInspectorMetric("Base cache lookup / build", $"{overview.BaseSeconds:F3} s");
                DrawInspectorMetric("Overview background", $"{overview.BackgroundSeconds:F3} s");
                DrawInspectorMetric("Overview patch rendering", $"{overview.PatchSeconds:F3} s");
                DrawInspectorMetric("Overview texture creation", $"{overview.TextureSeconds:F3} s");
                DrawInspectorMetric("Base samples requested", overview.BaseReadSamples.ToString("N0"));
                DrawInspectorMetric("Patch samples requested", overview.PatchReadSamples.ToString("N0"));
                DrawInspectorMetric("Patch pixel writes", overview.PatchPixelWrites.ToString("N0"));
                EditorGUILayout.LabelField("Overview detail is session-local. Sample counts include repeated halo reads; pixel writes can include overlapping patch halos. These are not physical disk bytes or unique changed pixels.",
                    EditorStyles.wordWrappedMiniLabel);
            }
            DrawInspectorMetric("Build + overview", $"{result.BuildSeconds + _featureOverviewSeconds:F2} s");
            if (result.UsedGpu && result.SummitCount > 0)
            {
                DrawInspectorMetric("GPU refinements", result.GpuRefinements.ToString("N0"));
                DrawInspectorMetric("GPU submitted batches", result.GpuBatches.ToString("N0"));
                DrawInspectorMetric("GPU scheduled dispatches", result.GpuDispatches.ToString("N0"));
                DrawInspectorMetric("GPU upload (within solve)", $"{result.GpuUploadSeconds:F2} s");
                DrawInspectorMetric("GPU submit + wait (within solve)", $"{result.GpuBatchSeconds:F2} s");
                DrawInspectorMetric("GPU correction readback (within solve)", $"{result.GpuCorrectionReadSeconds:F2} s");
                EditorGUILayout.LabelField("GPU times are host-observed wall times, not GPU timestamp measurements. Scheduled steps include gated no-ops in the final batch.",
                    EditorStyles.wordWrappedMiniLabel);
            }
            DrawInspectorMetric("Allowed samples", result.AllowedSamples.ToString("N0"));
            DrawInspectorMetric("Modified samples", result.ModifiedSamples.ToString("N0"));
            DrawInspectorMetric("Max abs correction", $"{result.MaxAbsCorrection:F3} m");
            DrawInspectorMetric("Whole-grid RMS", $"{result.RMSCorrection:F3} m");
            DrawInspectorMetric("Allowed-region RMS", $"{result.AllowedRMSCorrection:F3} m");
            DrawInspectorMetric("Elevation colour bounds", $"{result.MinElevation:F1} to {result.MaxElevation:F1} m");
            DrawInspectorMetric("Protected/outside violations", "0 (fixed by construction)");
            EditorGUILayout.LabelField("Slope/curvature statistics: land samples inside solved patch rectangles, excluding outermost rows/columns.",
                EditorStyles.wordWrappedMiniLabel);
            DrawInspectorMetric("Max slope (base)", $"{result.MaxBaseSlope:F2} degrees");
            DrawInspectorMetric("Max slope (modified)", $"{result.MaxModifiedSlope:F2} degrees");
            DrawInspectorMetric("Max slope change", $"{result.MaxSlopeChange:F2} degrees");
            DrawInspectorMetric("Max abs curvature (base)", $"{result.MaxAbsBaseCurvature:G4} m^-1");
            DrawInspectorMetric("Max abs curvature (modified)", $"{result.MaxAbsModifiedCurvature:G4} m^-1");
            DrawInspectorMetric("Max curvature change", $"{result.MaxCurvatureChange:G4} m^-1");
            DrawInspectorMetric("Unsatisfied applied summits", "0 (publication requires satisfaction)");
            for (var i = 0; i < result.SummitCount; i++)
            {
                var report = result.GetSummitReport(i);
                DrawInspectorHeading(report.Name);
                DrawInspectorMetric("Target", $"{report.Target:F2} m");
                DrawInspectorMetric("Achieved", $"{report.Achieved:F2} m");
                DrawInspectorMetric("Resampled anchor", $"{report.BaseElevation:F2} m");
                DrawInspectorMetric("Anchor correction", $"{report.AnchorCorrection:+0.00;-0.00;0.00} m");
                DrawInspectorMetric("Influence radius", $"{report.InfluenceRadius:F0} m");
                DrawInspectorMetric("Nominal deformation length", $"{report.NominalDeformationLength:F1} m");
                if (report.HasHalfCorrectionFootprint)
                {
                    var halfArea = (double)report.HalfCorrectionSamples * result.Input.Spacing * result.Input.Spacing;
                    var equivalentRadius = Math.Sqrt(halfArea / Math.PI);
                    DrawInspectorMetric("Half-correction area", $"{halfArea / 1000000d:F4} km²");
                    DrawInspectorMetric("Equivalent half-correction radius", $"{equivalentRadius:F1} m");
                    DrawInspectorMetric("Radius / influence", $"{equivalentRadius / report.InfluenceRadius:P1}");
                }
                else
                    DrawInspectorMetric("Half-correction footprint", "N/A (anchor change ≤ 0.05 m)");
                DrawInspectorMetric("Max correction gradient", $"{report.MaxCorrectionGradient:F4} m/m");
                DrawInspectorMetric("Max abs correction Laplacian", $"{report.MaxAbsCorrectionLaplacian:G4} m^-1");
                EditorGUILayout.LabelField("Footprint: same-sign land samples within the influence disc at least half the anchor correction. Equivalent-area radius, not a directional crossing. Joint corrections are included; not attributable to one summit.",
                    EditorStyles.wordWrappedMiniLabel);
                DrawInspectorMetric("Error", $"{report.Achieved - report.Target:+0.000;-0.000;0.000} m");
                DrawInspectorMetric("Neighbourhood max", $"{report.NeighbourhoodMaximum:F2} m");
                DrawInspectorMetric("Local maximum", report.IsLocalMaximum ? "Yes (non-strict)" : "No");
                DrawInspectorMetric("Near-target samples", report.PlateauSamples.ToString("N0"));
                DrawInspectorMetric("Changed in influence", report.ModifiedSamples.ToString("N0"));
                if (report.PlateauSamples > 1)
                    EditorGUILayout.HelpBox("Multiple near-target samples. Inspect summit profile and plateau extent.", MessageType.Warning);
            }
        }
    }
}
