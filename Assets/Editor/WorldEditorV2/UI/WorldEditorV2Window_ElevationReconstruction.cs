using Game.Editor.WorldEditorV2.Data;
using System;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
        private static readonly string[] ELEVATION_VIEWS =
        {
            "Dequantised input", "Smooth base elevation", "Elevation correction"
        };
        private ReconstructedHeightfields _reconstructedFields;
        private Texture2D _reconstructedPreview, _reconstructedDifference;
        private bool _reconstructionPending;
        private float _reconstructionScale = 250f, _reconstructionStrength = 1f, _reconstructionLimit = 150f;
        private int _elevationView = 1;
        private string _reconstructionError;

        private bool ElevationStage => _selectedStage == PipelineStage.Reconstruct
            && _reconstructionOperation == 2;
        private bool ElevationCurrent => DequantisationCurrent && _reconstructedFields != null
            && ReferenceEquals(_reconstructedFields.Input, _dequantisedFields)
            && _reconstructedFields.Scale == _reconstructionScale
            && _reconstructedFields.Strength == _reconstructionStrength
            && _reconstructedFields.CorrectionLimit == _reconstructionLimit;
        private Texture2D ElevationMapPreview => _reconstructedFields == null || _elevationView == 0
            ? _dequantisedPreview != null ? _dequantisedPreview : _coastPreview
            : _elevationView == 2 ? _reconstructedDifference : _reconstructedPreview;

        private void ReleaseElevationReconstruction()
        {
            ReleaseResampling();
            _reconstructedFields = null;
            _reconstructionError = null;
            if (_reconstructedPreview != null) DestroyImmediate(_reconstructedPreview);
            if (_reconstructedDifference != null) DestroyImmediate(_reconstructedDifference);
            _reconstructedPreview = _reconstructedDifference = null;
        }

        private static Texture2D CreateElevationDifference(ReconstructedHeightfields result)
        {
            var input = result.Input;
            var coast = input.Input;
            var source = result.Source;
            var limit = Math.Min(2048, SystemInfo.maxTextureSize);
            if (limit < 2) throw new NotSupportedException("Elevation reconstruction preview texture unavailable.");
            var scale = Math.Min(1d, (double)limit / Math.Max(source.Width, source.Depth));
            var width = Math.Max(2, (int)Math.Round(source.Width * scale));
            var depth = Math.Max(2, (int)Math.Round(source.Depth * scale));
            var pixels = new Color32[width * depth];
            var oceanNear = new Color(0.29f, 0.53f, 0.64f);
            var oceanDeep = new Color(0.13f, 0.29f, 0.40f);
            var lake = new Color(0.30f, 0.54f, 0.76f);
            var neutral = new Color(0.55f, 0.55f, 0.55f);
            var negative = new Color(0.15f, 0.38f, 0.85f);
            var positive = new Color(0.85f, 0.25f, 0.15f);
            for (var z = 0; z < depth; z++)
                for (var x = 0; x < width; x++)
                {
                    var sx = (int)Math.Floor((double)x * (source.Width - 1) / (width - 1) + 0.5d);
                    var sz = (int)Math.Floor((double)z * (source.Depth - 1) / (depth - 1) + 0.5d);
                    var type = input.GetWaterClass(sx, sz);
                    var height = input.GetElevation(sx, sz);
                    Color color;
                    if (type == CoastlineConditionedFields.OCEAN)
                        color = Color.Lerp(oceanNear, oceanDeep, Mathf.Clamp01((coast.Applied.Sea - height) / coast.PreviewDepth));
                    else if (type == CoastlineConditionedFields.INLAND_WATER)
                        color = lake;
                    else
                    {
                        var delta = result.GetElevation(sx, sz) - height;
                        color = Color.Lerp(neutral, delta < 0f ? negative : positive,
                            Mathf.Clamp01(Mathf.Abs(delta) / result.CorrectionLimit));
                    }
                    color.a = 1f;
                    pixels[z * width + x] = color;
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

        private void QueueElevationReconstruction()
        {
            if (IsBusy || !DequantisationCurrent || ElevationCurrent
                || EditorApplication.isPlayingOrWillChangePlaymode) return;
            var input = _dequantisedFields;
            var scale = _reconstructionScale;
            var strength = _reconstructionStrength;
            var limit = _reconstructionLimit;
            var token = ++_actionToken;
            _reconstructionPending = true;
            _viewport?.CancelInteraction();
            EditorApplication.delayCall += () =>
            {
                if (this == null || token != _actionToken) return;
                Texture2D preview = null, difference = null;
                try
                {
                    if (!_reconstructionPending || !ReferenceEquals(_dequantisedFields, input)
                        || !DequantisationCurrent || scale != _reconstructionScale
                        || strength != _reconstructionStrength || limit != _reconstructionLimit
                        || EditorApplication.isPlayingOrWillChangePlaymode) return;
                    var result = ReconstructedHeightfields.Build(input, scale, strength, limit);
                    preview = CreateCoastPreview(input.Input, input, result);
                    difference = CreateElevationDifference(result);
                    Checkpoints.Save(WorldPipelineCheckpoints.RECONSTRUCT, result.WriteCheckpoint);
                    ReleaseElevationReconstruction();
                    _reconstructedFields = result;
                    _reconstructedPreview = preview;
                    _reconstructedDifference = difference;
                    preview = difference = null;
                    _elevationView = 1;
                    CheckpointPublished();
                }
                catch (Exception exception) { _reconstructionError = exception.Message; }
                finally
                {
                    if (preview != null) DestroyImmediate(preview);
                    if (difference != null) DestroyImmediate(difference);
                    _reconstructionPending = false;
                    Repaint();
                }
            };
        }

        private void DrawElevationViewDescription()
        {
            if (_reconstructedFields == null)
            {
                EditorGUILayout.LabelField(_dequantisedFields != null ? "Map shows applied dequantised input."
                    : _coastFields != null ? "Map shows applied coastline input." : "No derived input.",
                    EditorStyles.wordWrappedMiniLabel);
                return;
            }
            EditorGUILayout.LabelField("Map: " + ELEVATION_VIEWS[_elevationView], EditorStyles.wordWrappedMiniLabel);
            if (_elevationView != 2) return;
            var limit = _reconstructedFields.CorrectionLimit;
            DrawSidebarMarker(new Color(0.15f, 0.38f, 0.85f), $"Lowered (-{limit:F0} m)", _inspectorContentWidth);
            DrawSidebarMarker(new Color(0.55f, 0.55f, 0.55f), "Unchanged (0 m)", _inspectorContentWidth);
            DrawSidebarMarker(new Color(0.85f, 0.25f, 0.15f), $"Raised (+{limit:F0} m)", _inspectorContentWidth);
        }

        private void DrawElevationControls()
        {
            if (!DequantisationCurrent)
                EditorGUILayout.HelpBox("Apply the current coastline and dequantisation drafts in operations 1 and 2 first.", MessageType.Info);
            if (_dequantisedFields == null)
            {
                DrawElevationViewDescription();
                return;
            }

            DrawInspectorHeading("Geographical foundation");
            DrawInspectorMetric("Native grid", $"{_dequantisedFields.Source.Width:N0} × {_dequantisedFields.Source.Depth:N0}");
            EditorGUILayout.LabelField("Remove small and intermediate scale relief to form the smooth base for later drainage, erosion and refinement. Broad relief is retained approximately, not individual minor peaks or valleys.",
                EditorStyles.wordWrappedLabel);
            using (new EditorGUI.DisabledScope(IsBusy || !DequantisationCurrent
                || EditorApplication.isPlayingOrWillChangePlaymode))
            {
                EditorGUILayout.LabelField("Fine smoothing scale (m)");
                _reconstructionScale = EditorGUILayout.Slider(_reconstructionScale, 100f, 800f);
                DrawInspectorMetric("Broad smoothing scale", $"{3f * _reconstructionScale:F0} m");
                EditorGUILayout.LabelField("Reconstruction strength");
                _reconstructionStrength = EditorGUILayout.Slider(_reconstructionStrength, 0f, 1f);
                EditorGUILayout.LabelField("Maximum correction (m)");
                _reconstructionLimit = EditorGUILayout.Slider(_reconstructionLimit, 25f, 300f);
            }
            EditorGUILayout.LabelField("75% fine / 25% broad smoothing. Water, land at or below sea, and actual coastline corrections remain fixed. A feathered band protects nearby land. Scale approximates Gaussian standard deviation, not window diameter.",
                EditorStyles.wordWrappedMiniLabel);
            using (new EditorGUI.DisabledScope(IsBusy || !DequantisationCurrent || ElevationCurrent
                || EditorApplication.isPlayingOrWillChangePlaymode))
                if (GUILayout.Button(ElevationCurrent ? "Elevation reconstruction applied" : "Analyse & apply elevation reconstruction"))
                    QueueElevationReconstruction();

            DrawInspectorHeading("Map preview");
            if (_reconstructedFields != null)
                using (new EditorGUI.DisabledScope(IsBusy))
                    _elevationView = EditorGUILayout.Popup(_elevationView, ELEVATION_VIEWS);
            DrawElevationViewDescription();
            EditorGUILayout.LabelField("Result is retained only for this open source and applied upstream results.",
                EditorStyles.wordWrappedMiniLabel);
        }

        private void DrawElevationDiagnostics()
        {
            DrawInspectorHeading("Applied elevation reconstruction");
            if (_reconstructedFields == null)
            {
                EditorGUILayout.LabelField("No applied elevation reconstruction.", EditorStyles.wordWrappedLabel);
                DrawElevationViewDescription();
                return;
            }
            var result = _reconstructedFields;
            DrawInspectorMetric("Applied fine scale", $"{result.Scale:F0} m");
            DrawInspectorMetric("Applied broad scale", $"{3f * result.Scale:F0} m");
            DrawInspectorMetric("Applied strength", $"{result.Strength:P0}");
            DrawInspectorMetric("Applied correction limit", $"{result.CorrectionLimit:F0} m");
            DrawInspectorMetric("Modified land", $"{result.ModifiedLandSamples:N0}");
            DrawInspectorMetric("Modified land fraction", $"{(double)result.ModifiedLandSamples / result.Source.LandSamples:P2}");
            DrawInspectorMetric("Protected land", $"{result.ProtectedLandSamples:N0}");
            DrawInspectorMetric("Limited land candidates", $"{result.LimitedLandSamples:N0}");
            DrawInspectorMetric("Mean correction", $"{result.MeanCorrection:F3} m");
            DrawInspectorMetric("RMS correction", $"{result.RMSCorrection:F3} m");
            DrawInspectorMetric("Maximum correction", $"{result.MaxCorrection:F3} m");
            DrawInspectorHeading("Geographical structure");
            DrawInspectorMetric("Land peak before", $"{result.InputLandPeak:F1} m");
            DrawInspectorMetric("Land peak after", $"{result.OutputLandPeak:F1} m");
            DrawInspectorMetric("Roughness before", $"{result.RoughnessBefore:F3} m");
            DrawInspectorMetric("Roughness after", $"{result.RoughnessAfter:F3} m");
            DrawInspectorMetric("4 km envelope RMS", $"{result.EnvelopeRMS:F3} m");
            DrawInspectorMetric("4 km envelope max", $"{result.EnvelopeMax:F3} m");
            DrawInspectorMetric("Bed range", $"{result.MinElevation:F1}–{result.MaxElevation:F1} m");
            EditorGUILayout.LabelField("Roughness is the RMS second elevation difference over cardinal land triples at native spacing. Envelope metrics are mean corrections in approximately 4 km blocks, not proof of preserved landforms. Inspect the base and correction map before approval.",
                EditorStyles.wordWrappedLabel);
            DrawInspectorHeading("Map preview");
            DrawElevationViewDescription();
        }
    }
}
