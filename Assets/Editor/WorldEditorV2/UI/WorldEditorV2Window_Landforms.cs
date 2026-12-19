using System;
using UnityEditor;
using UnityEngine;
using Game.Editor.WorldEditorV2.Data;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
        private static readonly string[] LANDFORM_VIEWS =
        {
            "Raw resampling", "Enhanced elevation",
            "Relief difference", "Water classification"
        };
        private ResampledHeightfields _landformFields;
        private Texture2D _landformPreview, _landformDifference,
            _landformWater;
        private PreHydrologyRelief.Settings _landformDraft =
            PreHydrologyRelief.Settings.Default;
        private PreHydrologyRelief.Settings _landformApplied;
        private bool _landformPending;
        private string _landformError;
        private int _landformView = 1;

        private bool LandformStage
            => _selectedStage == PipelineStage.Reconstruct
                && _reconstructionOperation == 4;

        private bool LandformCurrent => ResamplingCurrent
            && _landformFields != null
            && _landformApplied.Equals(_landformDraft)
            && _landformFields.Width == _resampledFields.Width
            && _landformFields.Depth == _resampledFields.Depth
            && _landformFields.Spacing == _resampledFields.Spacing;

        private Texture2D LandformMapPreview => _landformView == 0
            ? _resampledPreview
            : _landformView == 2 ? _landformDifference
            : _landformView == 3 ? _landformWater
            : _landformPreview != null ? _landformPreview
            : _resampledPreview;

        private void ReleaseLandforms()
        {
            ReleaseHydrology();
            ReleaseFeatureInspection();
            _landformFields?.Dispose();
            _landformFields = null;
            _landformError = null;
            if (_landformPreview != null)
                DestroyImmediate(_landformPreview);
            if (_landformDifference != null)
                DestroyImmediate(_landformDifference);
            if (_landformWater != null)
                DestroyImmediate(_landformWater);
            _landformPreview = _landformDifference =
                _landformWater = null;
        }

        private static Texture2D CreateLandformDifference(
            float[] baseline, float[] enhanced, int width, int depth)
        {
            if (baseline == null || enhanced == null
                || baseline.Length != width * depth
                || enhanced.Length != baseline.Length)
                throw new ArgumentException("Landform preview dimensions differ.");
            var pixels = new Color32[baseline.Length];
            var low = new Color(.20f, .35f, .75f);
            var zero = new Color(.48f, .48f, .48f);
            var high = new Color(.83f, .40f, .23f);
            for (var i = 0; i < pixels.Length; i++)
            {
                var delta = enhanced[i] - baseline[i];
                pixels[i] = delta < 0f
                    ? Color.Lerp(zero, low, Mathf.Clamp01(-delta / 30f))
                    : Color.Lerp(zero, high, Mathf.Clamp01(delta / 60f));
            }
            var texture = new Texture2D(width, depth,
                TextureFormat.RGBA32, false, true)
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
            catch { DestroyImmediate(texture); throw; }
        }

        private void QueueLandforms()
        {
            if (IsBusy || !ResamplingCurrent || !GeologySaved
                || LandformCurrent
                || EditorApplication.isPlayingOrWillChangePlaymode)
                return;
            var input = _resampledFields;
            var geology = _geologyApplied;
            var geologyHash = _geologyHash;
            var settings = _landformDraft;
            var token = ++_actionToken;
            _landformPending = true;
            _viewport?.CancelInteraction();

            EditorApplication.delayCall += () =>
            {
                if (this == null || token != _actionToken) return;
                ResampledHeightfields result = null;
                Texture2D preview = null, water = null, difference = null;
                try
                {
                    if (!_landformPending || !ResamplingCurrent
                        || !ReferenceEquals(_resampledFields, input)
                        || !GeologySaved
                        || !ReferenceEquals(_geologyApplied, geology)
                        || !string.Equals(_geologyHash, geologyHash,
                            StringComparison.Ordinal)
                        || !settings.Equals(_landformDraft)
                        || EditorApplication.isPlayingOrWillChangePlaymode)
                        return;

                    using var checkpoint = Checkpoints.Begin(
                        WorldPipelineCheckpoints.LANDFORMS);
                    result = LandformHeightfields.Build(input,
                        new GeologyField(geology), settings,
                        checkpoint.DirectoryPath, out var heights,
                        out var types);
                    preview = CreateResampledPreview(result,
                        heights, types, 1);
                    water = CreateResampledPreview(result,
                        heights, types, 2);
                    difference = CreateLandformDifference(
                        _resampledOverviewElevation, heights,
                        result.PreviewWidth, result.PreviewDepth);
                    checkpoint.Commit(writer =>
                    {
                        settings.WriteCheckpoint(writer);
                        result.WriteCheckpoint(writer, heights, types);
                    });
                    result.RetainCheckpoint();

                    ReleaseLandforms();
                    _landformFields = result;
                    _landformApplied = settings;
                    _landformPreview = preview;
                    _landformWater = water;
                    _landformDifference = difference;
                    result = null;
                    preview = water = difference = null;
                    _landformView = 1;
                    CheckpointPublished();
                }
                catch (Exception exception)
                {
                    _landformError = exception.Message;
                }
                finally
                {
                    result?.Dispose();
                    if (preview != null) DestroyImmediate(preview);
                    if (water != null) DestroyImmediate(water);
                    if (difference != null) DestroyImmediate(difference);
                    _landformPending = false;
                    Repaint();
                }
            };
        }

        private void DrawLandformControls()
        {
            if (!ResamplingCurrent)
                EditorGUILayout.HelpBox(
                    "Apply raw resampling first.", MessageType.Info);

            DrawInspectorHeading("Landform enhancement");
            DrawInspectorMetric("State",
                _landformFields == null ? "Not applied"
                : LandformCurrent ? "Current" : "Stale");
            if (_resampledFields != null)
            {
                var native = _resampledFields.Input.Source;
                var nativeSamples = (long)native.Width * native.Depth;
                DrawInspectorMetric("Sample spacing", $"{_resampledFields.Spacing} m");
                DrawInspectorMetric("Source samples", $"{_resampledFields.SampleCount:N0}");
                DrawInspectorMetric("Native workspace estimate", $"{nativeSamples * 42d / (1024d * 1024d):F1} MiB plus component profiles");
                DrawInspectorMetric("Grid payload", $"{_resampledFields.PayloadBytes / 1000000000d:F2} GB");
            }
            EditorGUILayout.LabelField(
                "Separate pre-hydrology shaping of islands, coastal ridges, "
                + "secondary hills and lowlands. Water and the first 24 m "
                + "of shoreline remain unchanged.",
                EditorStyles.wordWrappedLabel);

            using (new EditorGUI.DisabledScope(
                IsBusy || !ResamplingCurrent
                || EditorApplication.isPlayingOrWillChangePlaymode))
            {
                var v = _landformDraft;
                var primary = EditorGUILayout.Slider(
                    "Primary summits (m)", v.PrimaryRelief, 0f, 120f);
                var secondary = EditorGUILayout.Slider(
                    "Secondary hills (m)", v.SecondaryRelief, 0f, 40f);
                var rolling = EditorGUILayout.Slider(
                    "Rolling terrain (m)", v.RollingRelief, 0f, 15f);
                var lowland = EditorGUILayout.Slider(
                    "Lowland uplift (m)", v.LowlandRelief, 0f, 24f);
                var secondaryScale = EditorGUILayout.Slider(
                    "Secondary scale (m)", v.SecondaryScale, 150f, 900f);
                var rollingScale = EditorGUILayout.Slider(
                    "Rolling scale (m)", v.RollingScale, 64f, 320f);
                var coastalFade = EditorGUILayout.Slider(
                    "Coastal fade (m)", v.CoastalFade, 48f, 192f);
                _landformDraft = new PreHydrologyRelief.Settings(
                    primary, secondary, rolling, lowland,
                    secondaryScale, rollingScale, coastalFade);
                if (GUILayout.Button("Reset landform defaults"))
                    _landformDraft = PreHydrologyRelief.Settings.Default;
            }
            if (_landformFields != null && !LandformCurrent)
                EditorGUILayout.HelpBox(
                    "Landform parameters changed. Reapply before hydrology.",
                    MessageType.Warning);
            if (!string.IsNullOrEmpty(_landformError))
                EditorGUILayout.HelpBox(_landformError, MessageType.Error);
            using (new EditorGUI.DisabledScope(IsBusy
                || !ResamplingCurrent || !GeologySaved
                || LandformCurrent
                || EditorApplication.isPlayingOrWillChangePlaymode))
            {
                if (GUILayout.Button(
                    LandformCurrent ? "Landforms applied"
                    : "Apply landform enhancement"))
                    QueueLandforms();
            }

            DrawInspectorHeading("Map preview");
            using (new EditorGUI.DisabledScope(IsBusy))
                _landformView = EditorGUILayout.Popup(
                    _landformView, LANDFORM_VIEWS);
        }

        private void DrawLandformDiagnostics()
        {
            DrawInspectorHeading("Applied landform result");
            if (_landformFields == null)
            {
                EditorGUILayout.LabelField(
                    "No landform enhancement has been applied.",
                    EditorStyles.wordWrappedLabel);
                return;
            }
            var s = _landformApplied;
            DrawInspectorMetric("State",
                LandformCurrent ? "Current" : "Stale");
            DrawInspectorMetric("Grid",
                $"{_landformFields.Width:N0} x {_landformFields.Depth:N0}");
            DrawInspectorMetric("Spacing",
                $"{_landformFields.Spacing} m");
            DrawInspectorMetric("Primary summits",
                $"{s.PrimaryRelief:F1} m");
            DrawInspectorMetric("Secondary hills",
                $"{s.SecondaryRelief:F1} m");
            DrawInspectorMetric("Rolling terrain",
                $"{s.RollingRelief:F1} m");
            DrawInspectorMetric("Lowland uplift",
                $"{s.LowlandRelief:F1} m");
            DrawInspectorMetric("Secondary scale",
                $"{s.SecondaryScale:F0} m");
            DrawInspectorMetric("Rolling scale",
                $"{s.RollingScale:F0} m");
            DrawInspectorMetric("Coastal fade",
                $"{s.CoastalFade:F0} m");
            DrawInspectorMetric("Bed range",
                $"{_landformFields.MinElevation:F1}-"
                + $"{_landformFields.MaxElevation:F1} m");
            EditorGUILayout.LabelField(
                "Relief difference: grey = unchanged, orange = uplift, "
                + "blue = lowering. Hydrology uses only this applied grid.",
                EditorStyles.wordWrappedLabel);
            using (new EditorGUI.DisabledScope(IsBusy))
                _landformView = EditorGUILayout.Popup(
                    _landformView, LANDFORM_VIEWS);
        }

    }
}
