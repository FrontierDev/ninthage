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
        private Texture2D MorphologyOverlay => ShowingFloodplain
            ? _floodplainViews[_morphologyView - FLOODPLAIN_FIRST_VIEW]
            : _morphologyView >= 8
                ? TerrainContoursCurrent && _contourViews != null
                    && _morphologyView - 8 < _contourViews.Length
                    ? _contourViews[_morphologyView - 8] : _morphologyViews[0]
                : _morphologyView >= 6
                    ? CoastalMorphologyCurrent ? _coastalMorphologyViews[_morphologyView - 6] : _morphologyViews[0]
                    : _morphologyViews[_morphologyView];
        private void ReleaseMorphology()
        {
            _derivedIDs[1] = null;
            _derivedStatus[1] = null;
            ReleaseCoastalMorphology();
            var previous = _morphology;
            DestroyDrainageViews(_morphologyViews); _morphologyViews = null; _morphology = null;
            previous?.Dispose();
            _showMorphology = false; _showMorphologyAxes = false; _morphologyView = 0; _morphologySelection = -1; _morphologyError = null;
        }
        private static readonly string[] MORPHOLOGY_CREST_BEARINGS =
            { "E–W", "N–S", "NE–SW", "NW–SE" };

        private long RetainedMorphologyBytes()
        {
            long bytes = (_morphology?.ResultBytes ?? 0L)
                + (_coastalMorphology?.ResultBytes ?? 0L);
            if (_morphologyViews != null)
                foreach (var view in _morphologyViews)
                    bytes += (long)view.width * view.height * 4L;
            if (_coastalMorphologyViews != null)
                foreach (var view in _coastalMorphologyViews)
                    bytes += (long)view.width * view.height * 4L;
            return bytes + RetainedContourBytes();
        }

        private string MorphologyAdmissionError()
        {
            var grid = _localConditioning?.Grid;
            var error = TerrainMorphology.AdmissionError(grid);
            if (error != null) return error;
            var bytes = checked(TerrainMorphology.EstimatedWorkingBytes(grid)
                + RetainedMorphologyBytes() + WorldDerivedPlaneStore.MAX_CACHE_BYTES);
            var physical = (long)SystemInfo.systemMemorySize * 1024L * 1024L;
            return bytes > 4096L * 1024L * 1024L
                || physical > 0 && bytes > physical / 2
                ? "Morphology replacement exceeds the working memory limit including retained results."
                : null;
        }

        private void QueueMorphology()
        {
            if (IsBusy || !ConditioningCurrent || HasFeatureDraft || MorphologyAdmissionError() != null
                || EditorApplication.isPlayingOrWillChangePlaymode) return;
            var input = _localConditioning; var settings = MorphologyDraft; var features = _featureDocument; var overrides = _treatmentOverrides; var token = ++_actionToken;
            _morphologyPending = true; _viewport?.CancelInteraction();
            EditorApplication.delayCall += () =>
            {
                if (this == null || token != _actionToken) return;
                Texture2D[] views = null;
                TerrainMorphology result = null;
                WorldPipelineCheckpoints.DerivedScratch scratch = null;
                try
                {
                    if (!_morphologyPending || !ConditioningCurrent || HasFeatureDraft || !ReferenceEquals(input, _localConditioning)
                        || !settings.Equals(MorphologyDraft) || !ReferenceEquals(features, _featureDocument) || !ReferenceEquals(overrides, _treatmentOverrides)
                        || EditorApplication.isPlayingOrWillChangePlaymode) return;
                    var admission = MorphologyAdmissionError();
                    if (admission != null) throw new InvalidOperationException(admission);
                    features.EnsureUnchangedForTreatment(); overrides.EnsureUnchanged();
                    result = TerrainMorphology.Build(input, settings, out var pixels); var g = input.Grid;
                    scratch = Checkpoints.BeginDerivedScratch();
                    result.StoreScales(scratch); scratch = null;
                    views = new Texture2D[6];
                    for (var i = 0; i < views.Length; i++)
                    {
                        views[i] = new Texture2D(g.PreviewWidth, g.PreviewDepth, TextureFormat.RGBA32, false, true)
                        { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                        views[i].SetPixels32(pixels[i]); views[i].Apply(false, true);
                    }
                    features.EnsureUnchangedForTreatment(); overrides.EnsureUnchanged();
                    var id = SaveDerived(WorldPipelineCheckpoints.DerivedStage.Morphology, result.ResultBytes, 6,
                        writer => result.WriteCheckpoint(writer, pixels));
                    ReleaseMorphology(); _morphology = result; result = null; _morphologyViews = views; views = null;
                    _derivedIDs[1] = id; _derivedStatus[1] = "Saved";
                    _morphologyView = 0; _showMorphology = true; _showValleys = false; _runoffView = -1; _conditioningView = -1; _showTreatmentMap = false;
                }
                catch (Exception e) { _morphologyError = e.Message; }
                finally { try { result?.Dispose(); } finally { scratch?.Dispose(); DestroyDrainageViews(views); EditorUtility.ClearProgressBar(); _morphologyPending = false; Repaint(); } }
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
            var cellSize = _localConditioning == null
                ? TerrainMorphology.CELL_SIZE
                : TerrainMorphology.AnalysisCellSize(_localConditioning.Grid);
            HydrologyCaption($"{cellSize} m cells; centred square radii 128, 512, 2048 and 8192 m; smoothing radius 64 m.");
            if (_morphology != null && !MorphologyCurrent && ReferenceEquals(_morphology.Input, _localConditioning) && HydrologyButton("Use applied settings"))
            { var a = _morphology.Applied; _morphologyGentle = a.GentleDegrees; _morphologySteep = a.SteepDegrees; _morphologyPosition = a.PositionStrength; _morphologyRelief = a.MinimumRelief; }
            var error = MorphologyAdmissionError();
            if (error != null) HydrologyCaption(error);
            else DrawInspectorMetric("Estimated working set", $"{(TerrainMorphology.EstimatedWorkingBytes(_localConditioning.Grid) + RetainedMorphologyBytes() + WorldDerivedPlaneStore.MAX_CACHE_BYTES) / (1024d * 1024d * 1024d):F2} GiB");
            if (!ConditioningCurrent) HydrologyCaption("Apply current local conditioning first.");
            if (!string.IsNullOrEmpty(_morphologyError)) EditorGUILayout.HelpBox(_morphologyError, MessageType.Warning);
            if (_checkpoints == null) HydrologyCaption("Reopen the world to restore checkpoint storage.");
            if (_derivedStatus[1] != null) DrawInspectorMetric("Checkpoint", _derivedStatus[1]);
            using (new EditorGUI.DisabledScope(IsBusy || _checkpoints == null || !ConditioningCurrent || HasFeatureDraft || error != null || EditorApplication.isPlayingOrWillChangePlaymode))
                if (HydrologyButton(_morphology == null ? "Analyse terrain morphology" : "Reanalyse terrain morphology")) QueueMorphology();
        }
        private void DrawMorphologyMapNavigation(float width)
        {
            if (_morphologyView >= 8 || _morphologyView >= 6 && !CoastalMorphologyCurrent)
                _morphologyView = 0;
            var options = new string[CoastalMorphologyCurrent ? 8 : 6];
            Array.Copy(MORPHOLOGY_VIEWS, options, 6);
            if (CoastalMorphologyCurrent) Array.Copy(COASTAL_MORPHOLOGY_VIEWS, 0, options, 6, 2);
            var next = EditorGUILayout.Popup(Math.Clamp(_morphologyView, 0, options.Length - 1),
                options, GUILayout.Width(width));
            if (next == _morphologyView) return;
            _morphologyView = next;
            _hydrologySetupGroup = next >= 6 ? SETUP_COASTAL : SETUP_MORPHOLOGY;
            ResetInspectorScroll();
            Repaint();
        }

        private void DrawMorphologyReview()
        {
            DrawInspectorHeading("Terrain review");
            DrawInspectorMetric("Regions", (_morphologyView >= 6 && CoastalMorphologyCurrent
                ? _coastalMorphology.RegionCount : _morphology.RegionCount).ToString("N0"));
            HydrologyCaption("Select a map using the pinned selector above. Click a location, then select Sample for terrain evidence.");
            if (HydrologyButton("Open sample inspector"))
            {
                _hydrologyControlPage = 2;
                ResetInspectorScroll();
            }
        }

        private void DrawMorphologyLegend()
        {
            using (new EditorGUI.DisabledScope(!ValleysCurrent || _valleyOverlay == null))
                _showMorphologyAxes = EditorGUILayout.ToggleLeft("Show valley axes for comparison", _showMorphologyAxes);
            if (ShowingTerrainContours) { DrawContourLegend(); return; }
            HydrologyCaption("Terrestrial fraction of mixed cells is classified; water is masked. Unresolved or disconnected land is grey. Existing landforms, not final playable floors.");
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
            else if (_morphologyView == 1) HydrologyCaption($"128 m fitted slope: green 0°, yellow {_morphology.Applied.GentleDegrees:F1}°, orange {_morphology.Applied.SteepDegrees:F1}°, purple ≥45°; grey unavailable.");
            else HydrologyCaption("Plane-adjusted standardized position: blue −2, neutral 0, purple +2; grey insufficient support or invalid fit.");
        }
        private void InspectMorphology(double x, double z)
        {
            _morphologySelection = _morphology.CellAt(x, z);
            CaptureCoastalInspection();
            Repaint();
        }
        private void DrawMorphologyMarker(Func<double, double, Vector2> project)
        {
            if (_morphologySelection < 0) return;
            var g = _morphology.Input.Grid;
            var x = g.MinX + (_morphologySelection % _morphology.Width + 0.5d) * _morphology.CellSize;
            var z = g.MinZ + (_morphologySelection / _morphology.Width + 0.5d) * _morphology.CellSize;
            var p = project(x, z);
            if (!float.IsFinite(p.x) || !float.IsFinite(p.y)) return;
            using (new Handles.DrawingScope(Color.white)) Handles.DrawSolidDisc(p, Vector3.forward, 4f);
            GUI.Label(new Rect(p.x + 8f, p.y - 10f, 130f, 20f),
                ShowingTerrainContours ? "Contour cell" : "Morphology cell", EditorStyles.whiteMiniLabel);
        }
        private void DrawMorphologySample()
        {
            if (ShowingTerrainContours)
            {
                DrawContourSample();
                _showContourMorphologyDetails = EditorGUILayout.Foldout(
                    _showContourMorphologyDetails, "Underlying landform and coastal details", true);
                if (!_showContourMorphologyDetails || _morphologySelection < 0)
                {
                    DrawClearContourSelection();
                    return;
                }
            }
            DrawInspectorHeading("Morphology cell");
            if (_morphologySelection < 0) { HydrologyCaption("Click a cell to inspect it."); return; }
            var cell = _morphology.GetCell(_morphologySelection); var g = _morphology.Input.Grid;
            var x = g.MinX + (_morphologySelection % _morphology.Width + 0.5d) * _morphology.CellSize;
            var z = g.MinZ + (_morphologySelection / _morphology.Width + 0.5d) * _morphology.CellSize;
            DrawInspectorMetric("Cell centre", $"{x:F0}, {z:F0} m"); DrawInspectorMetric("Landform", cell.Kind.ToString());
            DrawInspectorMetric("Land fraction / area",
                $"{cell.LandFraction:P1} / {_morphology.AreaFromUnits(cell.LandUnits):N5} km²");
            DrawInspectorMetric("Mixed shoreline", cell.IsMixed ? "Yes" : "No");
            if (cell.LandUnits > 0)
            {
                DrawInspectorMetric("Terrestrial centroid", $"{cell.LandX:F1}, {cell.LandZ:F1} m");
                DrawInspectorMetric("Native land connectivity", cell.HasConnectedLand ? "Connected" : "Disconnected");
                if (!cell.HasConnectedLand)
                    HydrologyCaption("Multiple disconnected land pieces in this cell; morphology unavailable.");
                DrawInspectorMetric("Representative / mean land height", $"{cell.Height:F2} / {cell.MeanHeight:F2} m");
                DrawInspectorMetric("Native relief", $"{cell.NativeRelief:F2} m"); DrawInspectorMetric("128 m fitted slope", float.IsFinite(cell.SlopeDegrees) ? $"{cell.SlopeDegrees:F2}°" : "N/A");
                DrawInspectorMetric("Crest evidence", cell.CrestScale == byte.MaxValue
                    ? "No two-sided crest evidence"
                    : $"{128 * (1 << (2 * cell.CrestScale))} m / {MORPHOLOGY_CREST_BEARINGS[cell.CrestBearing]}");
                for (var s = 0; s < 4; s++)
                {
                    var v = _morphology.GetScale(_morphologySelection, s); var limit = _morphology.Applied.MinimumRelief * (1 << s);
                    var evidence = !v.Valid ? "N/A" : v.RelativeHeight <= -limit && v.Position <= -_morphology.Applied.PositionStrength ? "Low"
                        : v.RelativeHeight >= limit && v.Position >= _morphology.Applied.PositionStrength ? "High" : "Neither";
                    DrawInspectorHeading($"Radius {128 * (1 << (2 * s))} m");
                    DrawInspectorMetric("Plane-adjusted height / raw deviation", v.Valid ? $"{v.RelativeHeight:F2} / {v.StandardDeviation:F2} m" : "N/A");
                    DrawInspectorMetric("Position / support", v.Valid ? $"{v.Position:F2} / {v.Support:P1}"
                        : float.IsFinite(v.Support) ? $"N/A / {v.Support:P1}" : "N/A");
                    DrawInspectorMetric("Evidence", evidence);
                }
                var region = _morphology.GetRegion(cell.RegionID);
                DrawInspectorMetric("Base region / area", $"{region.ID} / {_morphology.AreaFromUnits(region.LandAreaUnits):N3} km²");
                DrawInspectorMetric("Bounds (cell X, Z)", $"{region.MinX}, {region.MinZ} to {region.MaxX}, {region.MaxZ}");
                DrawInspectorMetric("Region elevation", $"{region.MinHeight:F1}–{region.MaxHeight:F1} m");
            }
            if (_morphologyView >= 6) DrawCoastalMorphologySample();
            if (HydrologyButton("Clear morphology selection"))
            {
                _morphologySelection = -1;
            }
        }
        private void DrawMorphologyDiagnostics()
        {
            _showMorphologyDiagnostics = EditorGUILayout.Foldout(_showMorphologyDiagnostics, "Terrain morphology", true);
            if (!_showMorphologyDiagnostics) return;
            if (_morphology == null) { HydrologyCaption("Analyse morphology in Setup first."); return; }
            var m = _morphology; var a = m.Applied;
            DrawInspectorMetric("State", MorphologyCurrent ? "Current" : "Stale");
            DrawInspectorMetric("Grid / resolution", $"{m.Width:N0} × {m.Depth:N0} / {m.CellSize} m");
            DrawInspectorMetric("Applied gentle / steep", $"{a.GentleDegrees:F1}° / {a.SteepDegrees:F1}°");
            DrawInspectorMetric("Position / relief", $"{a.PositionStrength:F2} / {a.MinimumRelief:F1} m");
            HydrologyCaption("Centred square radii: 128, 512, 2048, 8192 m; smoothing radius 64 m. Nearby islands can influence broad windows.");
            for (var i = (int)TerrainMorphology.Landform.ValleyLowland;
                 i <= (int)TerrainMorphology.Landform.Uncertain; i++)
            {
                var kind = (TerrainMorphology.Landform)i;
                DrawInspectorMetric(kind.ToString(),
                    $"{m.Count(kind):N0} / {m.AreaFromUnits(m.ClassAreaUnits(kind)):N3} km²; largest {m.AreaFromUnits(m.LargestAreaUnits(kind)):N3} km²");
            }
            var gentleUnits = m.ClassAreaUnits(TerrainMorphology.Landform.ValleyLowland)
                + m.ClassAreaUnits(TerrainMorphology.Landform.Plain)
                + m.ClassAreaUnits(TerrainMorphology.Landform.ElevatedBench);
            var landArea = m.AreaFromUnits(m.TotalLandUnits);
            DrawInspectorMetric("Full / partial / water cells",
                $"{m.FullCells:N0} / {m.PartialCells:N0} / {m.Count(TerrainMorphology.Landform.Water):N0}");
            DrawInspectorMetric("Disconnected partial cells / area",
                $"{m.DisconnectedCells:N0} / {m.AreaFromUnits(m.DisconnectedAreaUnits):N3} km²");
            DrawInspectorMetric("Land / nonland area",
                $"{landArea:N3} / {m.AreaKm2(m.Width * m.Depth) - landArea:N3} km²");
            DrawInspectorMetric("Potential gentle land",
                $"{m.AreaFromUnits(gentleUnits):N3} km² (not proven playable)");
            DrawInspectorMetric("Regions", m.RegionCount.ToString("N0"));
            DrawInspectorMetric("Elapsed / retained", $"{m.Seconds:F2} s / {m.ResultBytes / (1024d * 1024d):N1} MiB");
            DrawInspectorMetric("Estimated / preview", $"{TerrainMorphology.EstimatedWorkingBytes(m.Input.Grid) / (1024d * 1024d * 1024d):F2} GiB / {24d * m.Input.Grid.PreviewWidth * m.Input.Grid.PreviewDepth / (1024d * 1024d):N1} MiB");
            HydrologyCaption("Ridges require two-sided land crest evidence; position is relative to a local plane. Raw deviation describes neighbourhood relief.");
            DrawCoastalMorphologyDiagnostics();
        }
    }
}
