using Game.Editor.WorldEditorV2.Data;
using System;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
        private static readonly string[] DEQUANTISATION_VIEWS =
        {
            "Coastline input", "Reconstructed elevation", "Elevation correction", "Original quantisation terraces"
        };
        private DequantisedHeightfields _dequantisedFields;
        private Texture2D _dequantisedPreview, _dequantisedDifference, _dequantisedTerraces;
        private bool _dequantisationPending;
        private float _dequantisationStrength = 1f;
        private int _dequantisationView = 1;
        private string _dequantisationError;

        private bool DequantisationStage => _selectedStage == PipelineStage.Reconstruct
            && _reconstructionOperation == 1;
        private bool DequantisationCurrent => CoastCurrent && _dequantisedFields != null
            && ReferenceEquals(_dequantisedFields.Input, _coastFields)
            && _dequantisedFields.Strength == _dequantisationStrength;
        private Texture2D DequantisationMapPreview => _dequantisedFields == null ? _coastPreview
            : _dequantisationView switch
            {
                0 => _coastPreview,
                2 => _dequantisedDifference,
                3 => _dequantisedTerraces,
                _ => _dequantisedPreview
            };
        private bool ViewingDerivedMap => TerrainFeatureStage ? TerrainFeatureMapPreview != null
            : ResamplingStage ? ResamplingMapPreview != null
            : ElevationStage ? ElevationMapPreview != null
            : DequantisationStage ? DequantisationMapPreview != null : ViewingCoast;

        private void ReleaseDequantisation()
        {
            ReleaseElevationReconstruction();
            _dequantisedFields = null;
            _dequantisationError = null;
            if (_dequantisedPreview != null) DestroyImmediate(_dequantisedPreview);
            if (_dequantisedDifference != null) DestroyImmediate(_dequantisedDifference);
            if (_dequantisedTerraces != null) DestroyImmediate(_dequantisedTerraces);
            _dequantisedPreview = _dequantisedDifference = _dequantisedTerraces = null;
        }

        private static bool HasEqualNeighbour(CoastlineConditionedFields input, int x, int z)
        {
            var source = input.Source;
            var height = source.GetElevation(x, z);
            bool Equal(int sx, int sz) => input.GetWaterClass(sx, sz) == CoastlineConditionedFields.LAND
                && source.GetElevation(sx, sz) == height;
            return (x > 0 && Equal(x - 1, z))
                || (x + 1 < source.Width && Equal(x + 1, z))
                || (z > 0 && Equal(x, z - 1))
                || (z + 1 < source.Depth && Equal(x, z + 1));
        }

        private static Texture2D CreateDequantisationOverlay(DequantisedHeightfields result, bool terraces)
        {
            var input = result.Input;
            var source = result.Source;
            var limit = Math.Min(2048, SystemInfo.maxTextureSize);
            if (limit < 2) throw new NotSupportedException("Dequantisation preview texture unavailable.");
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
            var equal = new Color(0.92f, 0.68f, 0.22f);
            var unequal = new Color(0.25f, 0.37f, 0.25f);
            var halfInterval = result.QuantisationInterval * 0.5d;

            for (var z = 0; z < depth; z++)
                for (var x = 0; x < width; x++)
                {
                    var sx = (int)Math.Floor((double)x * (source.Width - 1) / (width - 1) + 0.5d);
                    var sz = (int)Math.Floor((double)z * (source.Depth - 1) / (depth - 1) + 0.5d);
                    var type = input.GetWaterClass(sx, sz);
                    var height = input.GetElevation(sx, sz);
                    Color color;
                    if (type == CoastlineConditionedFields.OCEAN)
                        color = Color.Lerp(oceanNear, oceanDeep, Mathf.Clamp01((input.Applied.Sea - height) / input.PreviewDepth));
                    else if (type == CoastlineConditionedFields.INLAND_WATER)
                        color = lake;
                    else if (terraces)
                        color = HasEqualNeighbour(input, sx, sz) ? equal : unequal;
                    else
                    {
                        var delta = (double)result.GetElevation(sx, sz) - height;
                        color = Color.Lerp(neutral, delta < 0d ? negative : positive,
                            Mathf.Clamp01((float)(Math.Abs(delta) / halfInterval)));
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

        private void QueueDequantisation()
        {
            if (IsBusy || !CoastCurrent || DequantisationCurrent
                || EditorApplication.isPlayingOrWillChangePlaymode) return;
            var input = _coastFields;
            var definition = _provider.Definition;
            var strength = _dequantisationStrength;
            var token = ++_actionToken;
            _dequantisationPending = true;
            _viewport?.CancelInteraction();
            EditorApplication.delayCall += () =>
            {
                if (this == null || token != _actionToken) return;
                Texture2D preview = null, difference = null, terraces = null;
                try
                {
                    if (!_dequantisationPending || !ReferenceEquals(_coastFields, input)
                        || !CoastCurrent || strength != _dequantisationStrength
                        || EditorApplication.isPlayingOrWillChangePlaymode) return;

                    var result = DequantisedHeightfields.Build(input, definition, strength);
                    preview = CreateCoastPreview(input, result);
                    difference = CreateDequantisationOverlay(result, false);
                    terraces = CreateDequantisationOverlay(result, true);
                    Checkpoints.Save(WorldPipelineCheckpoints.DEQUANT, result.WriteCheckpoint);
                    ReleaseDequantisation();
                    _dequantisedFields = result;
                    _dequantisedPreview = preview;
                    _dequantisedDifference = difference;
                    _dequantisedTerraces = terraces;
                    preview = difference = terraces = null;
                    _dequantisationView = 1;
                    CheckpointPublished();
                }
                catch (Exception exception) { _dequantisationError = exception.Message; }
                finally
                {
                    if (preview != null) DestroyImmediate(preview);
                    if (difference != null) DestroyImmediate(difference);
                    if (terraces != null) DestroyImmediate(terraces);
                    _dequantisationPending = false;
                    Repaint();
                }
            };
        }

        private void DrawDequantisationViewDescription()
        {
            if (_coastFields == null)
            {
                EditorGUILayout.LabelField("No applied coastline input.", EditorStyles.wordWrappedMiniLabel);
                return;
            }
            if (_dequantisedFields == null)
            {
                EditorGUILayout.LabelField("Map shows applied coastline input.", EditorStyles.wordWrappedMiniLabel);
                return;
            }
            EditorGUILayout.LabelField("Map: " + DEQUANTISATION_VIEWS[_dequantisationView], EditorStyles.wordWrappedMiniLabel);
            if (_dequantisationView == 2)
            {
                var half = _dequantisedFields.QuantisationInterval * 0.5d;
                DrawSidebarMarker(new Color(0.15f, 0.38f, 0.85f), $"Lowered (-{half:F3} m)", _inspectorContentWidth);
                DrawSidebarMarker(new Color(0.55f, 0.55f, 0.55f), "Unchanged (0 m)", _inspectorContentWidth);
                DrawSidebarMarker(new Color(0.85f, 0.25f, 0.15f), $"Raised (+{half:F3} m)", _inspectorContentWidth);
            }
            else if (_dequantisationView == 3)
            {
                DrawSidebarMarker(new Color(0.92f, 0.68f, 0.22f), "Equal original land neighbour", _inspectorContentWidth);
                DrawSidebarMarker(new Color(0.25f, 0.37f, 0.25f), "No equal original land neighbour", _inspectorContentWidth);
                EditorGUILayout.LabelField("Equal elevations are evidence, not proof of artificial terraces.", EditorStyles.wordWrappedMiniLabel);
            }
        }

        private void DrawDequantisationControls()
        {
            if (!CoastCurrent)
                EditorGUILayout.HelpBox("Apply the current coastline conditioning draft in operation 1 first.", MessageType.Info);
            if (_coastFields == null) return;

            var source = _coastFields.Source;
            var definition = _provider.Definition;
            var interval = ((double)definition.MaxHeight - definition.MinHeight) / 255d;
            DrawInspectorHeading("Source quantisation");
            DrawInspectorMetric("Native grid", $"{source.Width:N0} × {source.Depth:N0}");
            DrawInspectorMetric(_dequantisedFields == null ? "Candidate interval (unverified)" : "Compatible interval",
                $"{interval:F3} m");
            if (_dequantisedFields != null)
                DrawInspectorMetric("Occupied source levels", $"{_dequantisedFields.OccupiedLevels:N0}");
            EditorGUILayout.LabelField("Assumes an 8-bit-compatible lattice and centred rounding bins. Stored float precision does not establish original bit depth.",
                EditorStyles.wordWrappedMiniLabel);

            DrawInspectorHeading("Reconstruction");
            using (new EditorGUI.DisabledScope(IsBusy || !CoastCurrent
                || EditorApplication.isPlayingOrWillChangePlaymode))
            {
                EditorGUILayout.LabelField("Correction strength");
                _dequantisationStrength = EditorGUILayout.Slider(_dequantisationStrength, 0f, 1f);
            }
            DrawInspectorMetric("Maximum correction", $"{interval * 0.5d * _dequantisationStrength:F3} m");
            EditorGUILayout.LabelField("Water, land within ten cardinal samples of water, zero-level land and already modified coastline samples are protected. Other land is corrected only where terrace and slope evidence agree.",
                EditorStyles.wordWrappedLabel);
            using (new EditorGUI.DisabledScope(IsBusy || !CoastCurrent || DequantisationCurrent
                || EditorApplication.isPlayingOrWillChangePlaymode))
                if (GUILayout.Button(DequantisationCurrent ? "Dequantisation applied" : "Analyse & apply dequantisation"))
                    QueueDequantisation();

            DrawInspectorHeading("Map preview");
            if (_dequantisedFields != null)
                using (new EditorGUI.DisabledScope(IsBusy))
                    _dequantisationView = EditorGUILayout.Popup(_dequantisationView, DEQUANTISATION_VIEWS);
            DrawDequantisationViewDescription();
            EditorGUILayout.LabelField("Result is retained only for this open aligned source and applied coastline.", EditorStyles.wordWrappedMiniLabel);
        }

        private void DrawDequantisationDiagnostics()
        {
            DrawInspectorHeading("Applied dequantisation result");
            if (_dequantisedFields == null)
            {
                EditorGUILayout.LabelField("No applied dequantisation result.", EditorStyles.wordWrappedLabel);
                DrawDequantisationViewDescription();
                return;
            }
            var result = _dequantisedFields;
            DrawInspectorMetric("Applied strength", $"{result.Strength:P0}");
            DrawInspectorMetric("Compatible interval", $"{result.QuantisationInterval:F3} m");
            DrawInspectorMetric("Occupied source levels", $"{result.OccupiedLevels:N0}");
            DrawInspectorMetric("Modified land", $"{result.ModifiedLandSamples:N0}");
            DrawInspectorMetric("Modified land fraction", $"{(double)result.ModifiedLandSamples / result.Source.LandSamples:P2}");
            DrawInspectorMetric("Protected land", $"{result.ProtectedLandSamples:N0}");
            DrawInspectorMetric("Mean correction", $"{result.MeanCorrection:F4} m");
            DrawInspectorMetric("RMS correction", $"{result.RMSCorrection:F3} m");
            DrawInspectorMetric("Maximum correction", $"{result.MaxCorrection:F3} m");
            DrawInspectorMetric("Equal pairs before", $"{result.EqualPairsBefore:N0}");
            DrawInspectorMetric("Equal pairs after", $"{result.EqualPairsAfter:N0}");
            DrawInspectorMetric("Bed range", $"{result.MinElevation:F1}–{result.MaxElevation:F1} m");
            EditorGUILayout.LabelField("Equal pairs are cardinal land neighbours differing by less than 0.01 m. Water and intentionally conditioned elevations remain unchanged by construction.",
                EditorStyles.wordWrappedLabel);
            DrawInspectorHeading("Map preview");
            DrawDequantisationViewDescription();
        }
    }
}
