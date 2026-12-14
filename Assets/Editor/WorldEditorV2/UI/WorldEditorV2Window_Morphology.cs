using System;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
        private static readonly string[] MORPHOLOGY_VIEWS = { "Landforms", "Slope", "Position 128 m", "Position 512 m", "Position 2048 m", "Position 8192 m" };
        private TerrainMorphology _morphology;
        private Texture2D[] _morphologyViews;
        private bool _morphologyPending, _showMorphology, _showMorphologyAxes, _showMorphologyDiagnostics;
        private int _morphologyView, _morphologySelection = -1;
        private string _morphologyError;
        private double _morphologyGentle = 8d, _morphologySteep = 25d, _morphologyPosition = 0.6d, _morphologyRelief = 8d;
        private TerrainMorphology.Settings MorphologyDraft => new(_morphologyGentle, _morphologySteep, _morphologyPosition, _morphologyRelief);
        private bool MorphologyCurrent => ConditioningCurrent && !HasFeatureDraft && _morphology != null
            && ReferenceEquals(_morphology.Input, _localConditioning) && _morphology.Applied.Equals(MorphologyDraft);
        private bool ShowingMorphology => MorphologyCurrent && _showMorphology && _morphologyViews != null
            && !_showValleys && _runoffView < 0 && _conditioningView < 0 && !_showTreatmentMap;
        private Texture2D MorphologyOverlay => _morphologyView >= 6
            ? CoastalMorphologyCurrent ? _coastalMorphologyViews[_morphologyView - 6] : _morphologyViews[0]
            : _morphologyViews[_morphologyView];
        private void ReleaseMorphology()
        {
            ReleaseCoastalMorphology();
            DestroyDrainageViews(_morphologyViews); _morphologyViews = null; _morphology = null;
            _showMorphology = false; _showMorphologyAxes = false; _morphologyView = 0; _morphologySelection = -1; _morphologyError = null;
        }
        private void QueueMorphology()
        {
            if (IsBusy || !ConditioningCurrent || HasFeatureDraft || TerrainMorphology.AdmissionError(_localConditioning?.Grid) != null
                || EditorApplication.isPlayingOrWillChangePlaymode) return;
            var input = _localConditioning; var settings = MorphologyDraft; var features = _featureDocument; var overrides = _treatmentOverrides; var token = ++_actionToken;
            _morphologyPending = true; _viewport?.CancelInteraction();
            EditorApplication.delayCall += () =>
            {
                if (this == null || token != _actionToken) return;
                Texture2D[] views = null;
                try
                {
                    if (!_morphologyPending || !ConditioningCurrent || HasFeatureDraft || !ReferenceEquals(input, _localConditioning)
                        || !settings.Equals(MorphologyDraft) || !ReferenceEquals(features, _featureDocument) || !ReferenceEquals(overrides, _treatmentOverrides)
                        || EditorApplication.isPlayingOrWillChangePlaymode) return;
                    features.EnsureUnchangedForTreatment(); overrides.EnsureUnchanged();
                    var result = TerrainMorphology.Build(input, settings, out var pixels); var g = input.Grid;
                    views = new Texture2D[6];
                    for (var i = 0; i < views.Length; i++)
                    {
                        views[i] = new Texture2D(g.PreviewWidth, g.PreviewDepth, TextureFormat.RGBA32, false, true)
                        { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                        views[i].SetPixels32(pixels[i]); views[i].Apply(false, true);
                    }
                    features.EnsureUnchangedForTreatment(); overrides.EnsureUnchanged();
                    ReleaseMorphology(); _morphology = result; _morphologyViews = views; views = null;
                    _morphologyView = 0; _showMorphology = true; _showValleys = false; _runoffView = -1; _conditioningView = -1; _showTreatmentMap = false;
                }
                catch (Exception e) { _morphologyError = e.Message; }
                finally { DestroyDrainageViews(views); EditorUtility.ClearProgressBar(); _morphologyPending = false; Repaint(); }
            };
        }
        private double MorphologyField(string label, double value, double min, double max)
        {
            HydrologyCaption(label); var next = EditorGUILayout.DoubleField(value, GUILayout.Width(_inspectorContentWidth));
            return double.IsFinite(next) ? Math.Clamp(next, min, max) : value;
        }
        private void DrawMorphologyControls()
        {
            DrawInspectorHeading("Terrain morphology");
            HydrologyCaption("Existing lowlands, plains, benches, slopes and ridges; terrain shaping is a separate stage.");
            DrawInspectorMetric("State", _morphology == null ? "Not built" : MorphologyCurrent ? "Current" : "Stale");
            _morphologyGentle = MorphologyField("Gentle slope (degrees)", _morphologyGentle, 3d, 15d);
            _morphologySteep = MorphologyField("Steep slope (degrees)", _morphologySteep, 16d, 45d);
            _morphologyPosition = MorphologyField("Position strength", _morphologyPosition, 0.3d, 1.2d);
            _morphologyRelief = MorphologyField("Minimum relief evidence (m)", _morphologyRelief, 2d, 32d);
            HydrologyCaption("32 m cells; centred square radii 128, 512, 2048 and 8192 m; smoothing radius 64 m.");
            if (_morphology != null && !MorphologyCurrent && ReferenceEquals(_morphology.Input, _localConditioning) && HydrologyButton("Use applied settings"))
            { var a = _morphology.Applied; _morphologyGentle = a.GentleDegrees; _morphologySteep = a.SteepDegrees; _morphologyPosition = a.PositionStrength; _morphologyRelief = a.MinimumRelief; }
            var error = TerrainMorphology.AdmissionError(_localConditioning?.Grid);
            if (error != null) HydrologyCaption(error);
            else DrawInspectorMetric("Estimated working set", $"{TerrainMorphology.EstimatedWorkingBytes(_localConditioning.Grid) / (1024d * 1024d * 1024d):F2} GiB");
            if (!ConditioningCurrent) HydrologyCaption("Apply current local conditioning first.");
            if (!string.IsNullOrEmpty(_morphologyError)) EditorGUILayout.HelpBox(_morphologyError, MessageType.Warning);
            using (new EditorGUI.DisabledScope(IsBusy || !ConditioningCurrent || HasFeatureDraft || error != null || EditorApplication.isPlayingOrWillChangePlaymode))
                if (HydrologyButton(_morphology == null ? "Analyse terrain morphology" : "Reanalyse terrain morphology")) QueueMorphology();
            DrawCoastalMorphologyControls();
        }
        private void DrawMorphologyLegend()
        {
            if (!CoastalMorphologyCurrent && _morphologyView >= 6) _morphologyView = 0;
            var options = CoastalMorphologyCurrent ? new string[8] : new string[6];
            Array.Copy(MORPHOLOGY_VIEWS, options, 6);
            if (CoastalMorphologyCurrent) Array.Copy(COASTAL_MORPHOLOGY_VIEWS, 0, options, 6, 2);
            _morphologyView = EditorGUILayout.Popup(Math.Clamp(_morphologyView, 0, options.Length - 1), options, GUILayout.Width(_inspectorContentWidth));
            using (new EditorGUI.DisabledScope(!ValleysCurrent || _valleyOverlay == null))
                _showMorphologyAxes = EditorGUILayout.ToggleLeft("Show valley axes for comparison", _showMorphologyAxes);
            HydrologyCaption("Existing landform metrics, not final playable floors. Mixed shore cells are omitted; square windows may include nearby islands.");
            if (_morphologyView >= 6) { DrawCoastalMorphologyLegend(); return; }
            if (_morphologyView == 0)
            {
                DrawSidebarMarker(new Color32(82,178,132,205), "Valley lowland", _inspectorContentWidth);
                DrawSidebarMarker(new Color32(174,204,120,190), "Plain", _inspectorContentWidth);
                DrawSidebarMarker(new Color32(140,180,211,205), "Elevated bench", _inspectorContentWidth);
                DrawSidebarMarker(new Color32(222,178,102,190), "Valley side", _inspectorContentWidth);
                DrawSidebarMarker(new Color32(179,150,108,180), "Rolling slope", _inspectorContentWidth);
                DrawSidebarMarker(new Color32(176,101,68,205), "Steep slope", _inspectorContentWidth);
                DrawSidebarMarker(new Color32(132,94,160,210), "Ridge / summit", _inspectorContentWidth);
                DrawSidebarMarker(new Color32(150,150,150,190), "Uncertain", _inspectorContentWidth);
            }
            else if (_morphologyView == 1) HydrologyCaption($"Slope: green 0°, yellow {_morphology.Applied.GentleDegrees:F1}°, orange {_morphology.Applied.SteepDegrees:F1}°, purple ≥45°; grey unavailable.");
            else HydrologyCaption("Standardized position: blue −2, neutral 0, purple +2; grey insufficient support.");
        }
        private void InspectMorphology(double x, double z)
        { _morphologySelection = _morphology.CellAt(x, z); CaptureCoastalInspection(); Repaint(); }
        private void DrawMorphologyMarker(Func<double, double, Vector2> project)
        {
            if (_morphologySelection < 0) return;
            var g = _morphology.Input.Grid; var x = g.MinX + (_morphologySelection % _morphology.Width + 0.5d) * 32d;
            var z = g.MinZ + (_morphologySelection / _morphology.Width + 0.5d) * 32d; var p = project(x, z);
            if (!float.IsFinite(p.x) || !float.IsFinite(p.y)) return;
            using (new Handles.DrawingScope(Color.white)) Handles.DrawSolidDisc(p, Vector3.forward, 4f);
            GUI.Label(new Rect(p.x + 8f, p.y - 10f, 130f, 20f), "Morphology cell", EditorStyles.whiteMiniLabel);
        }
        private void DrawMorphologySample()
        {
            DrawInspectorHeading("Morphology cell");
            if (_morphologySelection < 0) { HydrologyCaption("Click a cell to inspect it."); return; }
            var cell = _morphology.GetCell(_morphologySelection); var g = _morphology.Input.Grid;
            var x = g.MinX + (_morphologySelection % _morphology.Width + 0.5d) * 32d; var z = g.MinZ + (_morphologySelection / _morphology.Width + 0.5d) * 32d;
            DrawInspectorMetric("Cell centre", $"{x:F0}, {z:F0} m"); DrawInspectorMetric("Landform", cell.Kind.ToString());
            if (cell.Kind != TerrainMorphology.Landform.Water && cell.Kind != TerrainMorphology.Landform.MixedCoast)
            {
                DrawInspectorMetric("Centre / mean height", $"{cell.Height:F2} / {cell.MeanHeight:F2} m");
                DrawInspectorMetric("Native relief", $"{cell.NativeRelief:F2} m"); DrawInspectorMetric("Broad slope", float.IsFinite(cell.SlopeDegrees) ? $"{cell.SlopeDegrees:F2}°" : "N/A");
                for (var s = 0; s < 4; s++)
                {
                    var v = _morphology.GetScale(_morphologySelection, s); var limit = _morphology.Applied.MinimumRelief * (1 << s);
                    var evidence = !v.Valid ? "N/A" : v.RelativeHeight <= -limit && v.Position <= -_morphology.Applied.PositionStrength ? "Low"
                        : v.RelativeHeight >= limit && v.Position >= _morphology.Applied.PositionStrength ? "High" : "Neither";
                    DrawInspectorHeading($"Radius {128 * (1 << (2 * s))} m");
                    DrawInspectorMetric("Relative / deviation", v.Valid ? $"{v.RelativeHeight:F2} / {v.StandardDeviation:F2} m" : "N/A");
                    DrawInspectorMetric("Position / support", v.Valid ? $"{v.Position:F2} / {v.Support:P1}" : $"N/A / {v.Support:P1}");
                    DrawInspectorMetric("Evidence", evidence);
                }
                var region = _morphology.GetRegion(cell.RegionID);
                DrawInspectorMetric("Base region / area", $"{region.ID} / {_morphology.AreaKm2(region.Cells):N3} km²");
                DrawInspectorMetric("Bounds (cell X, Z)", $"{region.MinX}, {region.MinZ} to {region.MaxX}, {region.MaxZ}");
                DrawInspectorMetric("Region elevation", $"{region.MinHeight:F1}–{region.MaxHeight:F1} m");
            }
            if (_morphologyView >= 6) DrawCoastalMorphologySample();
            if (HydrologyButton("Clear morphology selection")) _morphologySelection = -1;
        }
        private void DrawMorphologyDiagnostics()
        {
            _showMorphologyDiagnostics = EditorGUILayout.Foldout(_showMorphologyDiagnostics, "Terrain morphology", true);
            if (!_showMorphologyDiagnostics) return;
            if (_morphology == null) { HydrologyCaption("Analyse morphology in Setup first."); return; }
            var m = _morphology; var a = m.Applied;
            DrawInspectorMetric("State", MorphologyCurrent ? "Current" : "Stale");
            DrawInspectorMetric("Grid / resolution", $"{m.Width:N0} × {m.Depth:N0} / 32 m");
            DrawInspectorMetric("Applied gentle / steep", $"{a.GentleDegrees:F1}° / {a.SteepDegrees:F1}°");
            DrawInspectorMetric("Position / relief", $"{a.PositionStrength:F2} / {a.MinimumRelief:F1} m");
            HydrologyCaption("Centred square radii: 128, 512, 2048, 8192 m; smoothing radius 64 m. Nearby islands can influence broad windows.");
            for (var i = 0; i <= (int)TerrainMorphology.Landform.Uncertain; i++)
            {
                var kind = (TerrainMorphology.Landform)i;
                DrawInspectorMetric(kind.ToString(), $"{m.Count(kind):N0} / {m.AreaKm2(m.Count(kind)):N3} km²; largest {m.AreaKm2(m.Largest(kind)):N3} km²");
            }
            var land = m.Width * m.Depth - m.Count(TerrainMorphology.Landform.Water) - m.Count(TerrainMorphology.Landform.MixedCoast);
            var gentle = m.Count(TerrainMorphology.Landform.ValleyLowland) + m.Count(TerrainMorphology.Landform.Plain) + m.Count(TerrainMorphology.Landform.ElevatedBench);
            DrawInspectorMetric("Admitted land / mixed", $"{m.AreaKm2(land):N3} / {m.AreaKm2(m.Count(TerrainMorphology.Landform.MixedCoast)):N3} km²");
            DrawInspectorMetric("Potential gentle land", $"{m.AreaKm2(gentle):N3} km² (not proven playable)");
            DrawInspectorMetric("Regions", m.RegionCount.ToString("N0"));
            DrawInspectorMetric("Elapsed / retained", $"{m.Seconds:F2} s / {m.ResultBytes / (1024d * 1024d):N1} MiB");
            DrawInspectorMetric("Estimated / preview", $"{TerrainMorphology.EstimatedWorkingBytes(m.Input.Grid) / (1024d * 1024d * 1024d):F2} GiB / {24d * m.Input.Grid.PreviewWidth * m.Input.Grid.PreviewDepth / (1024d * 1024d):N1} MiB");
            DrawCoastalMorphologyDiagnostics();
        }
    }
}
