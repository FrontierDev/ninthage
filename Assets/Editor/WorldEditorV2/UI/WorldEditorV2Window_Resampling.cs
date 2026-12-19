using Game.Editor.WorldEditorV2.Data;
using System;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
        private static readonly int[] RESAMPLING_SPACINGS = { 16, 8, 4, 2, 1 };
        private static readonly string[] RESAMPLING_SPACING_LABELS = { "16 m", "8 m", "4 m", "2 m", "1 m" };
        private static readonly string[] RESAMPLING_METHODS = { "Bilinear interior", "Shape-preserving cubic interior" };
        private static readonly string[] RESAMPLING_VIEWS = { "Reconstructed input", "Resampled elevation", "Water classification", "Storage blocks" };
        private ResampledHeightfields _resampledFields;
        private float[] _resampledOverviewElevation;
        private Texture2D _resampledPreview, _resampledWater, _resampledBlocks;
        private bool _resamplingPending;
        private int _resamplingSpacing = 8, _resamplingMethod = 1, _resamplingView = 1;
        private string _resamplingError;

        private bool ResamplingStage => _selectedStage == PipelineStage.Reconstruct
            && _reconstructionOperation == 3;
        private bool ResamplingCurrent => ElevationCurrent && _resampledFields != null
            && ReferenceEquals(_resampledFields.Input, _reconstructedFields)
            && _resampledFields.Spacing == _resamplingSpacing
            && _resampledFields.Cubic == (_resamplingMethod == 1);
        private Texture2D ResamplingMapPreview => _resampledFields == null || _resamplingView == 0
            ? _reconstructedPreview != null ? _reconstructedPreview
                : _dequantisedPreview != null ? _dequantisedPreview : _coastPreview
            : _resamplingView == 2 ? _resampledWater : _resamplingView == 3 ? _resampledBlocks : _resampledPreview;

        private void ReleaseResampling()
        {
            ReleaseLandforms();
            _resampledOverviewElevation = null;
            _resampledFields?.Dispose();
            _resampledFields = null;
            _resamplingError = null;
            if (_resampledPreview != null) DestroyImmediate(_resampledPreview);
            if (_resampledWater != null) DestroyImmediate(_resampledWater);
            if (_resampledBlocks != null) DestroyImmediate(_resampledBlocks);
            _resampledPreview = _resampledWater = _resampledBlocks = null;
        }

        private static Texture2D CreateResampledPreview(ResampledHeightfields result, float[] heights, byte[] types, int view)
        {
            var width = result.PreviewWidth;
            var depth = result.PreviewDepth;
            var source = result.Input.Source;
            var coast = result.Input.Input.Input;
            var pixels = new Color32[width * depth];
            var low = new Color(0.24f, 0.40f, 0.23f);
            var high = new Color(0.84f, 0.82f, 0.72f);
            var oceanNear = new Color(0.29f, 0.53f, 0.64f);
            var oceanDeep = new Color(0.13f, 0.29f, 0.40f);
            var lake = new Color(0.30f, 0.54f, 0.76f);
            var landClass = new Color(0.35f, 0.57f, 0.31f);
            var oceanClass = new Color(0.16f, 0.37f, 0.52f);
            var light = new Vector3(-0.5f, 1f, 0.5f).normalized;
            var range = Mathf.Max(1f, source.MaxElevation - source.MinElevation);
            var sx = result.Definition.Width / (width - 1d);
            var sz = result.Definition.Depth / (depth - 1d);

            for (var z = 0; z < depth; z++)
                for (var x = 0; x < width; x++)
                {
                    var i = z * width + x;
                    var type = types[i];
                    var y = heights[i];
                    Color color;
                    if (view == 2)
                        color = type == CoastlineConditionedFields.LAND ? landClass
                            : type == CoastlineConditionedFields.OCEAN ? oceanClass : lake;
                    else if (type == CoastlineConditionedFields.OCEAN)
                        color = Color.Lerp(oceanNear, oceanDeep, Mathf.Clamp01((coast.Applied.Sea - y) / coast.PreviewDepth));
                    else if (type == CoastlineConditionedFields.INLAND_WATER)
                    {
                        var nx = (int)Math.Floor((double)x * (source.Width - 1) / (width - 1) + .5d);
                        var nz = (int)Math.Floor((double)z * (source.Depth - 1) / (depth - 1) + .5d);
                        var level = coast.GetLakeSurfaceLevel(nx, nz);
                        color = Color.Lerp(lake, new Color(.13f, .31f, .48f),
                            Mathf.Clamp01((level - y) / 100f));
                    }
                    else
                    {
                        var l = Math.Max(0, x - 1);
                        var r = Math.Min(width - 1, x + 1);
                        var b = Math.Max(0, z - 1);
                        var t = Math.Min(depth - 1, z + 1);
                        var hl = types[z * width + l] == CoastlineConditionedFields.LAND ? heights[z * width + l] : y;
                        var hr = types[z * width + r] == CoastlineConditionedFields.LAND ? heights[z * width + r] : y;
                        var hb = types[b * width + x] == CoastlineConditionedFields.LAND ? heights[b * width + x] : y;
                        var ht = types[t * width + x] == CoastlineConditionedFields.LAND ? heights[t * width + x] : y;
                        var dx = (float)((hr - hl) / ((r - l) * sx));
                        var dz = (float)((ht - hb) / ((t - b) * sz));
                        var normal = new Vector3(-dx, 1f, -dz).normalized;
                        var shade = 0.55f + 0.45f * Mathf.Clamp01(Vector3.Dot(normal, light));
                        color = Color.Lerp(low, high, Mathf.Clamp01((y - source.MinElevation) / range)) * shade;
                    }

                    if (view == 3)
                    {
                        var gx = (int)Math.Floor((double)x * (result.Width - 1) / (width - 1) + 0.5d);
                        var gz = (int)Math.Floor((double)z * (result.Depth - 1) / (depth - 1) + 0.5d);
                        var previousX = x == 0 ? gx : (int)Math.Floor((double)(x - 1) * (result.Width - 1) / (width - 1) + 0.5d);
                        var previousZ = z == 0 ? gz : (int)Math.Floor((double)(z - 1) * (result.Depth - 1) / (depth - 1) + 0.5d);
                        if (gx / ResampledHeightfields.BLOCK_SIZE != previousX / ResampledHeightfields.BLOCK_SIZE
                            || gz / ResampledHeightfields.BLOCK_SIZE != previousZ / ResampledHeightfields.BLOCK_SIZE)
                            color = Color.Lerp(color, new Color(0.92f, 0.81f, 0.35f), 0.85f);
                    }
                    color.a = 1f;
                    pixels[i] = color;
                }

            var texture = new Texture2D(width, depth, TextureFormat.RGBA32, false, true)
            {
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };
            try
            {
                texture.SetPixels32(pixels);
                texture.Apply(false, true);
                return texture;
            }
            catch
            {
                DestroyImmediate(texture);
                throw;
            }
        }

        private void QueueResampling()
        {
            if (IsBusy || !ElevationCurrent || !GeologySaved || ResamplingCurrent
                || EditorApplication.isPlayingOrWillChangePlaymode) return;
            var input = _reconstructedFields;
            var definition = _provider.Definition;
            var spacing = _resamplingSpacing;
            var cubic = _resamplingMethod == 1;
            var geology = _geologyApplied;
            var geologyHash = _geologyHash;
            var token = ++_actionToken;
            _resamplingPending = true;
            _viewport?.CancelInteraction();
            EditorApplication.delayCall += () =>
            {
                if (this == null || token != _actionToken) return;
                ResampledHeightfields result = null;
                Texture2D preview = null, water = null, blocks = null;
                try
                {
                    if (!_resamplingPending || !ElevationCurrent || !ReferenceEquals(_reconstructedFields, input)
                        || spacing != _resamplingSpacing || cubic != (_resamplingMethod == 1)
                        || !GeologySaved || !ReferenceEquals(_geologyApplied, geology)
                        || !string.Equals(_geologyHash, geologyHash, StringComparison.Ordinal)
                        || EditorApplication.isPlayingOrWillChangePlaymode) return;
                    using var checkpoint = Checkpoints.Begin(WorldPipelineCheckpoints.RESAMPLE);
                    result = ResampledHeightfields.Build(input, definition,
                        spacing, cubic, out var heights, out var types, checkpoint.DirectoryPath);
                    preview = CreateResampledPreview(result, heights, types, 1);
                    water = CreateResampledPreview(result, heights, types, 2);
                    blocks = CreateResampledPreview(result, heights, types, 3);
                    checkpoint.Commit(writer => result.WriteCheckpoint(writer, heights, types));
                    result.RetainCheckpoint();
                    ReleaseResampling();
                    _resampledOverviewElevation = heights;
                    _resampledFields = result;
                    _resampledPreview = preview;
                    _resampledWater = water;
                    _resampledBlocks = blocks;
                    result = null;
                    preview = water = blocks = null;
                    _resamplingView = 1;
                    CheckpointPublished();
                }
                catch (Exception exception) { _resamplingError = exception.Message; }
                finally
                {
                    result?.Dispose();
                    if (preview != null) DestroyImmediate(preview);
                    if (water != null) DestroyImmediate(water);
                    if (blocks != null) DestroyImmediate(blocks);
                    _resamplingPending = false;
                    Repaint();
                }
            };
        }

        private void DrawResamplingViewDescription()
        {
            if (_resampledFields == null)
            {
                EditorGUILayout.LabelField(_reconstructedFields != null ? "Map shows applied reconstructed input."
                    : _dequantisedFields != null ? "Map shows applied dequantised input."
                    : _coastFields != null ? "Map shows applied coastline input." : "No derived input.",
                    EditorStyles.wordWrappedMiniLabel);
                return;
            }
            EditorGUILayout.LabelField("Map: " + RESAMPLING_VIEWS[_resamplingView], EditorStyles.wordWrappedMiniLabel);
            if (_resamplingView == 2)
            {
                DrawSidebarMarker(new Color(0.35f, 0.57f, 0.31f), "Land", _inspectorContentWidth);
                DrawSidebarMarker(new Color(0.16f, 0.37f, 0.52f), "Ocean", _inspectorContentWidth);
                DrawSidebarMarker(new Color(0.30f, 0.54f, 0.76f), "Enclosed water", _inspectorContentWidth);
            }
            else if (_resamplingView == 3)
                EditorGUILayout.LabelField("Gold lines mark storage block boundaries, not terrain tile boundaries.",
                    EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.LabelField("Bounded overview of endpoint-aligned samples from the written grid, not a full-resolution regional view.",
                EditorStyles.wordWrappedMiniLabel);
        }

        private void DrawResamplingControls()
        {
            if (!ElevationCurrent)
                EditorGUILayout.HelpBox("Apply the current elevation reconstruction in operation 3 first.", MessageType.Info);
            if (_reconstructedFields == null)
            {
                DrawResamplingViewDescription();
                return;
            }

            DrawInspectorHeading("Target grid");
            using (new EditorGUI.DisabledScope(IsBusy || !ElevationCurrent
                || EditorApplication.isPlayingOrWillChangePlaymode))
            {
                _resamplingSpacing = EditorGUILayout.IntPopup("Sample spacing", _resamplingSpacing,
                    RESAMPLING_SPACING_LABELS, RESAMPLING_SPACINGS);
                _resamplingMethod = EditorGUILayout.Popup("Interpolation", _resamplingMethod, RESAMPLING_METHODS);
            }

            var valid = true;
            try
            {
                ResampledHeightfields.GetDimensions(_provider.Definition, _resamplingSpacing, out var width, out var depth);
                var count = (long)width * depth;
                DrawInspectorMetric("Target grid", $"{width:N0} × {depth:N0}");
                DrawInspectorMetric("Samples", $"{count:N0}");
                DrawInspectorMetric("Intervals per tile", $"{256 / _resamplingSpacing}");
                DrawInspectorMetric("Storage block width", $"{ResampledHeightfields.BLOCK_SIZE * _resamplingSpacing:N0} m");
                DrawInspectorMetric("Payload storage", $"{count * 5d / 1000000000d:F2} GB");
            }
            catch (Exception exception)
            {
                valid = false;
                EditorGUILayout.HelpBox(exception.Message, MessageType.Error);
            }

            EditorGUILayout.LabelField("One endpoint-aligned grid. Signed-distance shoreline triangles preserve native water identities; no elevation-threshold land mask. Both interpolation modes share coastal handling. Session-local disk caches, not Unity terrain assets.",
                EditorStyles.wordWrappedLabel);
            if (_resamplingSpacing <= 2)
                EditorGUILayout.HelpBox("Very large whole-world job. Check disk capacity; the existing result stays on disk until replacement succeeds.", MessageType.Warning);
            using (new EditorGUI.DisabledScope(!valid || IsBusy || !ElevationCurrent || ResamplingCurrent
                || EditorApplication.isPlayingOrWillChangePlaymode))
                if (GUILayout.Button(ResamplingCurrent ? "Resampling applied" : "Apply resampling"))
                    QueueResampling();

            DrawInspectorHeading("Map preview");
            if (_resampledFields != null)
                using (new EditorGUI.DisabledScope(IsBusy))
                    _resamplingView = EditorGUILayout.Popup(_resamplingView, RESAMPLING_VIEWS);
            DrawResamplingViewDescription();
        }

        private void DrawResamplingDiagnostics()
        {
            DrawInspectorHeading("Applied resampling result");
            if (_resampledFields == null)
            {
                EditorGUILayout.LabelField("No applied resampling result.", EditorStyles.wordWrappedLabel);
                DrawResamplingViewDescription();
                return;
            }

            var result = _resampledFields;
            DrawInspectorMetric("Sample spacing", $"{result.Spacing} m");
            DrawInspectorMetric("Interpolation", result.Cubic ? RESAMPLING_METHODS[1] : RESAMPLING_METHODS[0]);
            DrawInspectorMetric("Target grid", $"{result.Width:N0} × {result.Depth:N0}");
            DrawInspectorMetric("World extent", $"{result.Definition.Width:N0} × {result.Definition.Depth:N0} m");
            DrawInspectorMetric("World minimum X/Z", $"{result.MinX:N0}, {result.MinZ:N0}");
            DrawInspectorMetric("Unique samples", $"{result.SampleCount:N0}");
            DrawInspectorMetric("Storage blocks", $"{result.BlocksX:N0} × {result.BlocksZ:N0}");
            DrawInspectorMetric("Payload storage", $"{result.PayloadBytes / 1000000000d:F2} GB");
            DrawInspectorMetric("Land samples", $"{result.LandSamples:N0}");
            DrawInspectorMetric("Ocean samples", $"{result.OceanSamples:N0}");
            DrawInspectorMetric("Enclosed water samples", $"{result.LakeSamples:N0}");
            DrawInspectorMetric("Land at/below sea", $"{result.LowLandSamples:N0}");
            DrawInspectorMetric("Mixed-cell samples", $"{result.MixedSamples:N0}");
            DrawInspectorMetric("Bed range", $"{result.MinElevation:F1}–{result.MaxElevation:F1} m");
            DrawInspectorMetric("Preview grid", $"{result.PreviewWidth:N0} × {result.PreviewDepth:N0}");
            EditorGUILayout.LabelField("Counts describe target samples, not exact areas. Source endpoints, tile boundaries and block reads use one canonical grid. Raw resampled terrain; apply reconstruction operation 5 to generate geological landforms before hydrology.",
                EditorStyles.wordWrappedLabel);
            DrawInspectorHeading("Map preview");
            DrawResamplingViewDescription();
        }
    }
}
