using System;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
        private ValleyCorridors _valleyCorridors;
        private Texture2D[] _corridorOverlays;
        private int _corridorFloor = ValleyCorridors.DEFAULT_FLOOR, _corridorTransition = ValleyCorridors.DEFAULT_TRANSITION;
        private bool _showCorridors, _showCorridorDiagnostics;
        private int _corridorView, _corridorSelection = -1;
        private string _corridorError;
        private ValleyCorridors.Cell[] _corridorProfile;
        private bool[] _corridorValid;
        private bool _corridorFallback;
        private ValleyCorridors.Settings CorridorDraft => new(_corridorFloor, _corridorTransition);
        private bool CorridorsCurrent => ValleysCurrent && _valleyCorridors != null
            && ReferenceEquals(_valleyCorridors.Network, _valleys) && _valleyCorridors.Applied.Equals(CorridorDraft);
        private bool ShowingCorridors => ShowingValleys && CorridorsCurrent && _showCorridors && _corridorOverlays != null;
        private void ReleaseCorridors()
        {
            DestroyDrainageViews(_corridorOverlays); _corridorOverlays = null; _valleyCorridors = null;
            _showCorridors = false; _corridorView = 0; _corridorSelection = -1; _corridorProfile = null; _corridorValid = null; _corridorError = null;
        }
        private void QueueCorridors()
        {
            if (IsBusy || !ValleysCurrent || ValleyCorridors.AdmissionError(_valleys.Input.Grid) != null || EditorApplication.isPlayingOrWillChangePlaymode) return;
            var network = _valleys; var settings = CorridorDraft; var features = _featureDocument; var overrides = _treatmentOverrides; var token = ++_actionToken;
            _valleysPending = true; _viewport?.CancelInteraction();
            EditorApplication.delayCall += () =>
            {
                if (this == null || token != _actionToken) return;
                Texture2D[] views = null;
                try
                {
                    if (!_valleysPending || !ValleysCurrent || !ReferenceEquals(network, _valleys) || !settings.Equals(CorridorDraft)
                        || !ReferenceEquals(features, _featureDocument) || !ReferenceEquals(overrides, _treatmentOverrides)
                        || EditorApplication.isPlayingOrWillChangePlaymode) return;
                    features.EnsureUnchangedForTreatment(); overrides.EnsureUnchanged();
                    var result = ValleyCorridors.Build(network, settings, out var pixels); var grid = network.Input.Grid;
                    views = new Texture2D[3];
                    for (var i = 0; i < views.Length; i++)
                    {
                        views[i] = new Texture2D(grid.PreviewWidth, grid.PreviewDepth, TextureFormat.RGBA32, false, true)
                        { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                        views[i].SetPixels32(pixels[i]); views[i].Apply(false, true);
                    }
                    features.EnsureUnchangedForTreatment(); overrides.EnsureUnchanged();
                    ReleaseCorridors(); _valleyCorridors = result; _corridorOverlays = views; views = null;
                    _corridorView = 0; _showCorridors = true; _showValleyClimate = false; _showValleys = true;
                    _conditioningView = -1; _showTreatmentMap = false; _runoffView = -1; _selectedValleyID = 0; _selectedValleySample = -1;
                }
                catch (Exception e) { _corridorError = e.Message; }
                finally { DestroyDrainageViews(views); EditorUtility.ClearProgressBar(); _valleysPending = false; Repaint(); }
            };
        }
        private void DrawCorridorControls()
        {
            DrawInspectorHeading("Valley corridors"); HydrologyCaption("Potential terrain-shaping footprints, not rivers; analysis cells are 32 m.");
            DrawInspectorMetric("State", _valleyCorridors == null ? "Not built" : CorridorsCurrent ? "Current" : "Stale");
            HydrologyCaption("Secondary floor half-width (m)"); _corridorFloor = Math.Clamp(EditorGUILayout.IntField(_corridorFloor, GUILayout.Width(_inspectorContentWidth)), 64, 512);
            HydrologyCaption("Secondary transition width per side (m)"); _corridorTransition = Math.Clamp(EditorGUILayout.IntField(_corridorTransition, GUILayout.Width(_inspectorContentWidth)), 32, 256);
            DrawInspectorMetric("Full floor widths", $"{2 * _corridorFloor} / {4 * _corridorFloor} / {8 * _corridorFloor} m");
            DrawInspectorMetric("Transition per side", $"{_corridorTransition} / {2 * _corridorTransition} / {4 * _corridorTransition} m");
            HydrologyCaption("Floor grade ≤15° and relief ≤20 m × rank; transition grade ≤35° and relief ≤60 m × rank.");
            if (_valleyCorridors != null && !CorridorsCurrent && ReferenceEquals(_valleyCorridors.Network, _valleys)
                && HydrologyButton("Use applied corridor settings"))
            { _corridorFloor = _valleyCorridors.Applied.FloorHalfWidth; _corridorTransition = _valleyCorridors.Applied.TransitionWidth; }
            var error = ValleyCorridors.AdmissionError(_valleys?.Input.Grid);
            if (error != null) HydrologyCaption(error);
            else DrawInspectorMetric("Estimated working set", $"{ValleyCorridors.EstimatedWorkingBytes(_valleys.Input.Grid) / (1024d * 1024d * 1024d):F2} GiB");
            if (!string.IsNullOrEmpty(_corridorError)) EditorGUILayout.HelpBox(_corridorError, MessageType.Warning);
            using (new EditorGUI.DisabledScope(IsBusy || !ValleysCurrent || error != null || EditorApplication.isPlayingOrWillChangePlaymode))
                if (HydrologyButton(_valleyCorridors == null ? "Identify valley corridors" : "Rebuild valley corridors")) QueueCorridors();
        }
        private void InspectCorridor(double x, double z)
        {
            _corridorSelection = _valleyCorridors.CellAt(x, z); _corridorProfile = null; _corridorValid = null;
            _selectedValleyID = 0; _selectedValleySample = -1;
            if (_corridorSelection < 0) return;
            var cell = _valleyCorridors.GetCell(_corridorSelection);
            if (cell.SegmentID == 0) return;
            var network = _valleyCorridors.Network; var segment = network.GetSegment(cell.SegmentID); var grid = network.Input.Grid;
            _selectedValleyID = cell.SegmentID; _selectedValleySample = network.GetSampleIndex(cell.SegmentID, cell.SourceOffset);
            var prev = network.GetSampleIndex(cell.SegmentID, Math.Max(0, cell.SourceOffset - 1));
            var next = network.GetSampleIndex(cell.SegmentID, Math.Min(segment.Count - 1, cell.SourceOffset + 1));
            double dx = next % grid.Width - prev % grid.Width, dz = next / grid.Width - prev / grid.Width;
            if (dx == 0d && dz == 0d && segment.DownstreamID > 0)
            { next = network.GetSampleIndex(segment.DownstreamID, 0); dx = next % grid.Width - _selectedValleySample % grid.Width; dz = next / grid.Width - _selectedValleySample / grid.Width; }
            _corridorFallback = dx == 0d && dz == 0d;
            if (_corridorFallback) dx = 1d;
            var magnitude = Math.Sqrt(dx * dx + dz * dz); var ux = -dz / magnitude; var uz = dx / magnitude;
            var sourceX = Math.Min(_valleyCorridors.Width - 1, (_selectedValleySample % grid.Width) / (ValleyCorridors.CELL_SIZE / grid.Spacing));
            var sourceZ = Math.Min(_valleyCorridors.Depth - 1, (_selectedValleySample / grid.Width) / (ValleyCorridors.CELL_SIZE / grid.Spacing));
            var cx = grid.MinX + (sourceX + 0.5d) * ValleyCorridors.CELL_SIZE; var cz = grid.MinZ + (sourceZ + 0.5d) * ValleyCorridors.CELL_SIZE;
            var multiplier = 1 << ((int)segment.Kind - 1);
            var halfLength = (_valleyCorridors.Applied.FloorHalfWidth + _valleyCorridors.Applied.TransitionWidth) * multiplier + 32d;
            var m = (int)Math.Ceiling(halfLength / 32d);
            _corridorProfile = new ValleyCorridors.Cell[2 * m + 1]; _corridorValid = new bool[_corridorProfile.Length];
            for (var i = -m; i <= m; i++)
            {
                var p = _valleyCorridors.CellAt(cx + i * 32d * ux, cz + i * 32d * uz); if (p < 0) continue;
                var sample = _valleyCorridors.GetCell(p); _corridorProfile[i + m] = sample;
                _corridorValid[i + m] = sample.Kind != ValleyCorridors.Region.ExcludedWaterOrMixed;
            }
        }
        private static Color CorridorColour(ValleyCorridors.Region kind)
        {
            return kind == ValleyCorridors.Region.Floor ? new Color32(99, 188, 115, 180)
                : kind == ValleyCorridors.Region.Transition ? new Color32(229, 165, 73, 170)
                : kind == ValleyCorridors.Region.AxisOnly ? new Color32(177, 125, 216, 220) : new Color32(100, 100, 100, 140);
        }
        private void DrawCorridorLegend()
        {
            HydrologyCaption("Existing terrain is unchanged; overlays are candidate footprints.");
            _corridorView = EditorGUILayout.Popup(_corridorView, new[] { "Combined", "Floor", "Transition" }, GUILayout.Width(_inspectorContentWidth));
            DrawSidebarMarker(CorridorColour(ValleyCorridors.Region.Floor), "Candidate floor", _inspectorContentWidth);
            DrawSidebarMarker(CorridorColour(ValleyCorridors.Region.Transition), "Transition", _inspectorContentWidth);
            DrawSidebarMarker(CorridorColour(ValleyCorridors.Region.AxisOnly), "Steep axis only", _inspectorContentWidth);
        }
        private void DrawCorridorSample()
        {
            DrawInspectorHeading("Corridor cell");
            if (_corridorSelection < 0) { HydrologyCaption("Click a cell to inspect it."); return; }
            var c = _valleyCorridors.GetCell(_corridorSelection); var grid = _valleyCorridors.Network.Input.Grid;
            var x = grid.MinX + (_corridorSelection % _valleyCorridors.Width + 0.5d) * 32d;
            var z = grid.MinZ + (_corridorSelection / _valleyCorridors.Width + 0.5d) * 32d;
            DrawInspectorMetric("Cell centre", $"{x:F0}, {z:F0} m"); DrawInspectorMetric("Class", c.Kind.ToString());
            DrawInspectorMetric("Height", $"{c.Height:F2} m"); DrawInspectorMetric("Coarse grade proxy", $"{Math.Atan(c.Grade) * 180d / Math.PI:F1}°");
            if (c.SegmentID != 0)
            {
                var s = _valleys.GetSegment(c.SegmentID); var multiplier = 1 << ((int)s.Kind - 1);
                DrawInspectorMetric("Source valley / rank", $"{s.ID} / {s.Kind}");
                DrawInspectorMetric("Source axis marker", DrainagePositionText(_selectedValleySample));
                DrawInspectorMetric("Nominal half floor / transition", $"{_valleyCorridors.Applied.FloorHalfWidth * multiplier} / {_valleyCorridors.Applied.TransitionWidth * multiplier} m");
                if (ValleyClimateCurrent)
                {
                    var climate = _valleyClimate.GetSegment(s.ID); var mean = climate.KnownAreaMean(s.MaxAreaUnits);
                    DrawInspectorMetric("Upstream mean precipitation", double.IsNaN(mean) ? "Unknown" : $"{mean:F3}" + (climate.MissingUnits > 0 ? " (known area)" : ""));
                    DrawInspectorMetric("Known coverage", $"{100d * (s.MaxAreaUnits - climate.MissingUnits) / s.MaxAreaUnits:F2}%");
                    DrawInspectorMetric("Weighted accumulation", $"{_valleyClimate.Runoff.WeightedSquareKilometres(climate.WeightedUnits):N3} index·km²");
                }
                DrawCorridorProfile();
            }
            if (HydrologyButton("Clear corridor selection"))
            { _corridorSelection = -1; _corridorProfile = null; _corridorValid = null; _selectedValleyID = 0; _selectedValleySample = -1; }
        }
        private void DrawCorridorProfile()
        {
            if (_corridorProfile == null) return;
            if (_corridorFallback) HydrologyCaption("Fallback transect (no local direction).");
            var min = float.PositiveInfinity; var max = float.NegativeInfinity;
            for (var i = 0; i < _corridorProfile.Length; i++) if (_corridorValid[i]) { min = Math.Min(min, _corridorProfile[i].Height); max = Math.Max(max, _corridorProfile[i].Height); }
            if (!float.IsFinite(min)) { HydrologyCaption("No land samples in transect."); return; }
            if (min == max) { min -= 1f; max += 1f; }
            var rect = GUILayoutUtility.GetRect(_inspectorContentWidth, 120f, GUILayout.Width(_inspectorContentWidth));
            var step = rect.width / Math.Max(1, _corridorProfile.Length - 1);
            if (Event.current.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(rect, new Color(0.12f, 0.12f, 0.12f));
                for (var i = 0; i < _corridorProfile.Length; i++) if (_corridorValid[i])
                {
                    EditorGUI.DrawRect(new Rect(rect.x + i * step, rect.yMax - 8f, Math.Max(1f, step), 8f), CorridorColour(_corridorProfile[i].Kind));
                    if (_corridorProfile[i].SegmentID != 0 && _corridorProfile[i].SegmentID != _selectedValleyID)
                        EditorGUI.DrawRect(new Rect(rect.x + i * step, rect.yMax - 11f, Math.Max(1f, step), 2f), Color.cyan);
                }
                using (new Handles.DrawingScope(Color.white))
                    for (var i = 1; i < _corridorProfile.Length; i++)
                    {
                        if (!_corridorValid[i - 1] || !_corridorValid[i]) continue;
                        var a = new Vector3(rect.x + (i - 1) * step, rect.yMax - 10f - (_corridorProfile[i - 1].Height - min) / (max - min) * (rect.height - 14f));
                        var b = new Vector3(rect.x + i * step, rect.yMax - 10f - (_corridorProfile[i].Height - min) / (max - min) * (rect.height - 14f));
                        Handles.DrawLine(a, b);
                    }
            }
            var m = _corridorProfile.Length / 2; var left = m; var right = m;
            if (_corridorValid[m] && _corridorProfile[m].Kind == ValleyCorridors.Region.Floor)
            {
                while (left > 0 && _corridorValid[left - 1] && _corridorProfile[left - 1].Kind == ValleyCorridors.Region.Floor) left--;
                while (right + 1 < _corridorProfile.Length && _corridorValid[right + 1] && _corridorProfile[right + 1].Kind == ValleyCorridors.Region.Floor) right++;
            }
            else { left = 1; right = 0; }
            HydrologyCaption($"−{m * 32} m  |  0  |  +{m * 32} m; elevation {min:F1}–{max:F1} m. Approximate sampled floor span {(right - left + 1) * 32} m; cyan marks cells owned by another reach.");
        }
        private void DrawCorridorDiagnostics()
        {
            _showCorridorDiagnostics = EditorGUILayout.Foldout(_showCorridorDiagnostics, "Valley corridor diagnostics", true);
            if (!_showCorridorDiagnostics) return;
            if (_valleyCorridors == null) { HydrologyCaption("Identify corridors in Setup first."); return; }
            var c = _valleyCorridors; var land = (long)c.Width * c.Depth - c.ExcludedCells;
            DrawInspectorMetric("State", CorridorsCurrent ? "Current" : "Stale");
            DrawInspectorMetric("Applied half-width / transition", $"{c.Applied.FloorHalfWidth} / {c.Applied.TransitionWidth} m");
            DrawInspectorMetric("Analysis grid", $"{c.Width:N0} × {c.Depth:N0} at 32 m");
            DrawInspectorMetric("Seeds / excluded axis samples", $"{c.SeedCells:N0} / {c.ExcludedAxisSamples:N0}");
            DrawInspectorMetric("Floor / transition / axis-only", $"{c.FloorCells:N0} / {c.TransitionCells:N0} / {c.AxisOnlyCells:N0}");
            DrawInspectorMetric("Retained / excluded", $"{c.RetainedCells:N0} / {c.ExcludedCells:N0}");
            DrawInspectorMetric("Floor / footprint area", $"{c.CellAreaKm2(c.FloorCells):N3} / {c.CellAreaKm2(c.FloorCells + c.TransitionCells + c.AxisOnlyCells):N3} km²");
            DrawInspectorMetric("Footprint / admitted land", land == 0 ? "N/A" : $"{100d * (c.FloorCells + c.TransitionCells + c.AxisOnlyCells) / land:F2}%");
            DrawInspectorMetric("Elapsed / retained", $"{c.Seconds:F2} s / {c.ResultBytes / (1024d * 1024d):N1} MiB");
            DrawInspectorMetric("Estimated working set", $"{ValleyCorridors.EstimatedWorkingBytes(c.Network.Input.Grid) / (1024d * 1024d * 1024d):F2} GiB");
            HydrologyCaption("Session-only candidates; no terrain is changed.");
        }
    }
}
