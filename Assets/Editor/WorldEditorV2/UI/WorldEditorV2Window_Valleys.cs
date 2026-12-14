using System;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
        private ValleyNetwork _valleys;
        private Texture2D _valleyOverlay;
        private double _valleyMinimumArea = ValleyNetwork.DEFAULT_MINIMUM_AREA;
        private bool _valleysPending, _showValleys, _showValleyDiagnostics;
        private string _valleyError;
        private int _selectedValleyID, _selectedValleySample = -1;
        private bool ValleysCurrent => ConditioningCurrent && !HasFeatureDraft && _valleys != null
            && ReferenceEquals(_valleys.Input, _localConditioning) && _valleys.MinimumArea.Equals(_valleyMinimumArea);
        private bool ShowingValleys => ValleysCurrent && _showValleys && _valleyOverlay != null
            && _runoffView < 0 && _conditioningView < 0 && !_showTreatmentMap;

        private void ReleaseValleys()
        {
            if (_valleyOverlay != null) DestroyImmediate(_valleyOverlay);
            _valleyOverlay = null; _valleys = null; _selectedValleyID = 0; _selectedValleySample = -1;
            _showValleys = false; _valleyError = null;
        }
        private void QueueValleys()
        {
            if (IsBusy || !ConditioningCurrent || HasFeatureDraft || _localConditioning == null
                || ValleyNetwork.AdmissionError(_localConditioning.Grid) != null || EditorApplication.isPlayingOrWillChangePlaymode) return;
            var input = _localConditioning; var minimum = _valleyMinimumArea;
            var features = _featureDocument; var overrides = _treatmentOverrides; var token = ++_actionToken;
            _valleysPending = true; _viewport?.CancelInteraction();
            EditorApplication.delayCall += () =>
            {
                if (this == null || token != _actionToken) return;
                Texture2D overlay = null;
                try
                {
                    if (!_valleysPending || !ConditioningCurrent || HasFeatureDraft || !ReferenceEquals(input, _localConditioning)
                        || minimum != _valleyMinimumArea || !ReferenceEquals(features, _featureDocument)
                        || !ReferenceEquals(overrides, _treatmentOverrides) || EditorApplication.isPlayingOrWillChangePlaymode) return;
                    features.EnsureUnchangedForTreatment(); overrides.EnsureUnchanged();
                    var result = ValleyNetwork.Build(input, minimum, out var pixels);
                    overlay = new Texture2D(input.Grid.PreviewWidth, input.Grid.PreviewDepth, TextureFormat.RGBA32, false, true)
                    { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                    overlay.SetPixels32(pixels); overlay.Apply(false, true);
                    features.EnsureUnchangedForTreatment(); overrides.EnsureUnchanged();
                    ReleaseValleys(); _valleys = result; _valleyOverlay = overlay; overlay = null;
                    _showValleys = true; _conditioningView = -1; _showTreatmentMap = false; _runoffView = -1;
                }
                catch (Exception e) { _valleyError = e.Message; }
                finally { if (overlay != null) DestroyImmediate(overlay); EditorUtility.ClearProgressBar(); _valleysPending = false; Repaint(); }
            };
        }
        private void DrawValleyControls()
        {
            DrawInspectorHeading("Valley identification");
            HydrologyCaption("Potential terrain-shaping axes from conditioned contributing area, not rivers.");
            DrawInspectorMetric("State", _valleys == null ? "Not built" : ValleysCurrent ? "Current" : "Stale");
            HydrologyCaption("Minimum valley contributing area (km²)");
            var value = EditorGUILayout.DoubleField(_valleyMinimumArea, GUILayout.Width(_inspectorContentWidth));
            if (double.IsFinite(value)) _valleyMinimumArea = Math.Clamp(value, 0.1d, 100d);
            DrawInspectorMetric("Secondary / major / principal", $"{_valleyMinimumArea:F2} / {4d * _valleyMinimumArea:F2} / {16d * _valleyMinimumArea:F2} km²");
            if (_valleys != null && !ValleysCurrent)
            {
                DrawInspectorMetric("Applied minimum", $"{_valleys.MinimumArea:F2} km²");
                if (ReferenceEquals(_valleys.Input, _localConditioning) && _valleyMinimumArea != _valleys.MinimumArea
                    && HydrologyButton("Use applied threshold")) _valleyMinimumArea = _valleys.MinimumArea;
            }
            var error = ValleyNetwork.AdmissionError(_localConditioning?.Grid);
            if (_localConditioning != null) DrawInspectorMetric("Estimated working set", $"{ValleyNetwork.EstimatedWorkingBytes(_localConditioning.Grid) / (1024d * 1024d * 1024d):F2} GiB");
            if (!ConditioningCurrent) HydrologyCaption("Apply current local conditioning first.");
            if (HasFeatureDraft) HydrologyCaption("Save or cancel the feature draft first.");
            if (error != null) HydrologyCaption(error);
            if (!string.IsNullOrEmpty(_valleyError)) EditorGUILayout.HelpBox(_valleyError, MessageType.Warning);
            using (new EditorGUI.DisabledScope(IsBusy || !ConditioningCurrent || HasFeatureDraft || error != null || EditorApplication.isPlayingOrWillChangePlaymode))
                if (HydrologyButton(_valleys == null ? "Identify valleys" : "Rebuild valleys")) QueueValleys();
        }
        private void DrawValleyLegend()
        {
            for (var i = 1; i <= 3; i++)
            {
                var rank = (ValleyNetwork.Rank)i; var scale = i == 1 ? 1 : i == 2 ? 4 : 16;
                DrawSidebarMarker(ValleyNetwork.Colour(rank), $"{rank}: ≥{_valleys.MinimumArea * scale:F2} km²", _inspectorContentWidth);
            }
            HydrologyCaption("Candidate axes, not rivers or physical widths. Click a visible line to inspect it.");
        }
        private void InspectValley(double x, double z, double metresPerPoint)
        {
            _selectedValleyID = _valleys.PickPreview(x, z, metresPerPoint, out _selectedValleySample); Repaint();
        }
        private void DrawValleySample()
        {
            DrawInspectorHeading("Nearest visible valley sample");
            if (_selectedValleyID == 0) { HydrologyCaption("Click a visible valley line to inspect it."); return; }
            var s = _valleys.GetSegment(_selectedValleyID);
            DrawInspectorMetric("Valley", s.ID.ToString()); DrawInspectorMetric("Rank", s.Kind.ToString());
            DrawInspectorMetric("Length", $"{s.LengthMetres / 1000d:N3} km"); DrawInspectorMetric("Samples", s.Count.ToString("N0"));
            DrawInspectorMetric("Maximum contributing area", $"{_localConditioning.After.AreaSquareMetres(s.MaxAreaUnits) / 1000000d:N3} km²");
            DrawInspectorMetric("Downstream", s.DownstreamID > 0 ? s.DownstreamID.ToString() : DrainageFields.DirectionName(s.TerminalDirection));
            DrawInspectorMetric("Position", DrainagePositionText(_selectedValleySample));
            if (s.DownstreamID > 0 && HydrologyButton("Select downstream valley"))
            { _selectedValleyID = s.DownstreamID; _selectedValleySample = _valleys.GetSampleIndex(s.DownstreamID, 0); }
            if (HydrologyButton("Clear valley selection")) { _selectedValleyID = 0; _selectedValleySample = -1; }
        }
        private void DrawValleyDiagnostics()
        {
            _showValleyDiagnostics = EditorGUILayout.Foldout(_showValleyDiagnostics, "Valley candidates", true);
            if (!_showValleyDiagnostics) return;
            if (_valleys == null) { HydrologyCaption("Identify valleys in Setup first."); return; }
            DrawInspectorMetric("State", ValleysCurrent ? "Current" : "Stale");
            DrawInspectorMetric("Applied minimum", $"{_valleys.MinimumArea:F2} km²");
            DrawInspectorMetric("Selected samples", _valleys.SelectedSamples.ToString("N0"));
            DrawInspectorMetric("Segments", _valleys.SegmentCount.ToString("N0"));
            DrawInspectorMetric("Secondary / major / principal", $"{_valleys.RankCount(1):N0} / {_valleys.RankCount(2):N0} / {_valleys.RankCount(3):N0}");
            DrawInspectorMetric("Total length", $"{_valleys.TotalLengthMetres / 1000d:N2} km");
            DrawInspectorMetric("Ocean / lake / edge terminals", $"{_valleys.TerminalCount(8):N0} / {_valleys.TerminalCount(9):N0} / {_valleys.TerminalCount(10):N0}");
            DrawInspectorMetric("Retained result (approx.)", $"{_valleys.ResultBytes / (1024d * 1024d):N1} MiB");
            DrawInspectorMetric("Elapsed / estimated memory", $"{_valleys.Seconds:F2} s / {ValleyNetwork.EstimatedWorkingBytes(_valleys.Input.Grid) / (1024d * 1024d * 1024d):F2} GiB");
            HydrologyCaption("Session-only candidate axes; no verified valley floors or terrain modifications.");
        }
    }
}
