using System;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
        private double _microCatchmentArea = TerrainContours.DEFAULT_MICRO_AREA;
        private float _upperHillsidePosition = TerrainContours.DEFAULT_UPPER_POSITION;
        private ValleyExpansionPotential _expansion;
        private string _expansionError;
        private float _expansionGrade = ValleyExpansionPotential.DEFAULT_GRADE;
        private float _expansionRise = ValleyExpansionPotential.DEFAULT_RISE;
        private float _expansionScore = ValleyExpansionPotential.DEFAULT_SCORE;
        private float _expansionArea = ValleyExpansionPotential.DEFAULT_MIN_AREA;
        private bool _preserveExpansionUplands = true;
        private float _expansionUplandPosition = ValleyExpansionPotential.DEFAULT_UPLAND_POSITION;
        private int _expansionProfileAxis;
        private const int EXPANSION_FIRST_VIEW = 8 + TerrainContours.VIEW_COUNT;
        private bool ExpansionCurrent => TerrainContoursCurrent && _expansion != null
            && ReferenceEquals(_expansion.Input, _terrainContours);
        private bool ShowingExpansion => ShowingTerrainContours && ExpansionCurrent
            && _morphologyView >= EXPANSION_FIRST_VIEW && _morphologyView < TERRACE_FIRST_VIEW;

        private ValleyTerraceProposal _terraces;
        private NativeTerracePreviewWindow _nativeTerracePreview;
        internal string NativeTerraceGeneration => _derivedIDs[5] ?? "unsaved";
        private string _terraceError;
        private float _terraceCut = ValleyTerraceProposal.DEFAULT_CUT;
        private float _terraceTransition = ValleyTerraceProposal.DEFAULT_TRANSITION;
        private int _terraceWidth = ValleyTerraceProposal.DEFAULT_WIDTH;
        private const int TERRACE_FIRST_VIEW = EXPANSION_FIRST_VIEW + ValleyExpansionPotential.VIEW_COUNT;
        private const int FLOODPLAIN_FIRST_VIEW = TERRACE_FIRST_VIEW + ValleyTerraceProposal.VIEW_COUNT;
        private bool TerracesCurrent => ExpansionCurrent && _terraces != null
            && ReferenceEquals(_terraces.Input, _expansion);
        private bool ShowingTerraces => ShowingTerrainContours && TerracesCurrent
            && _morphologyView >= TERRACE_FIRST_VIEW
            && _morphologyView < FLOODPLAIN_FIRST_VIEW;

        private TerrainContours _terrainContours;
        private Texture2D[] _contourViews;
        private Texture2D[] _floodplainViews;
        private string _floodplainError;
        private string _contourError;
        private bool _showContourMorphologyDetails;

        private bool TerrainContoursCurrent => CoastalMorphologyCurrent && ValleysCurrent
            && _terrainContours != null
            && ReferenceEquals(_terrainContours.Morphology, _morphology)
            && ReferenceEquals(_terrainContours.Coast, _coastalMorphology)
            && ReferenceEquals(_terrainContours.Network, _valleys);
        private bool FloodplainCurrent => TerrainContoursCurrent && _floodplainViews != null;

        private bool ShowingFloodplain => ShowingMorphology && FloodplainCurrent
            && _morphologyView >= FLOODPLAIN_FIRST_VIEW
            && _morphologyView < FLOODPLAIN_FIRST_VIEW + 2;

        private bool ShowingTerrainContours => ShowingFloodplain
            || ShowingMorphology && TerrainContoursCurrent && _contourViews != null
                && _morphologyView >= 8 && _morphologyView < 8 + _contourViews.Length;

        private static readonly string[] CONTOUR_MAPS =
            { "All contours", "Watershed boundaries", "Lower hillside boundary",
              "Valley floor / river", "Watershed regions", "Upper hillside boundary",
              $"Floodplain boundary ({TerrainContours.FLOODPLAIN_POSITION:F2})", $"Floodplain regions ({TerrainContours.FLOODPLAIN_POSITION:F2})" };
        private static readonly string[] EXPANSION_MAPS =
            { "Terrain allocation", "Expansion suitability", "Terrain protection", "Connected priority areas" };
        private static readonly string[] TERRACE_MAPS =
            { "Proposed relief", "Measured floors", "Terrain cut", "Local grade", "Expansion outcome" };
        private void DrawContourViewNavigation(float width)
        {
            var first = ShowingTerraces ? TERRACE_FIRST_VIEW : ShowingExpansion ? EXPANSION_FIRST_VIEW : 8;
            var maps = ShowingTerraces ? TERRACE_MAPS : ShowingExpansion ? EXPANSION_MAPS : CONTOUR_MAPS;
            var index = ShowingFloodplain
                ? TerrainContours.VIEW_COUNT + _morphologyView - FLOODPLAIN_FIRST_VIEW
                : Mathf.Clamp(_morphologyView - first, 0, maps.Length - 1);
            int next;
            using (new EditorGUI.DisabledScope(IsBusy))
                next = EditorGUILayout.Popup(index, maps, GUILayout.Width(width));
            if (next == index) return;

            if (first == 8 && next >= TerrainContours.VIEW_COUNT)
            {
                var view = FLOODPLAIN_FIRST_VIEW + next - TerrainContours.VIEW_COUNT;
                if (!FloodplainCurrent)
                {
                    QueueFloodplainPreviews(view);
                    return;
                }
                _morphologyView = view;
            }
            else _morphologyView = first + next;

            _floodplainError = null;
            _hydrologySetupGroup = first == TERRACE_FIRST_VIEW ? SETUP_TERRACES
                : first == EXPANSION_FIRST_VIEW ? SETUP_EXPANSION : SETUP_CONTOURS;
            if (_inspectorTab == 0 && _hydrologyControlPage == 0) _hydrologyControlPage = 1;
            ResetInspectorScroll();
            Repaint();
        }

        private void ReleaseTerrainContours()
        {
            ReleaseWorldRefinement();
            CloseNativeTerracePreview();
            _derivedIDs[3] = null; _derivedIDs[4] = null; _derivedIDs[5] = null;
            _derivedStatus[3] = null; _derivedStatus[4] = null; _derivedStatus[5] = null;
            DestroyDrainageViews(_floodplainViews);
            _floodplainViews = null;
            _floodplainError = null;
            DestroyDrainageViews(_contourViews);
            _contourViews = null;
            _terrainContours = null;
            _expansion = null;
            _expansionError = null;
            _terraces = null;
            _terraceError = null;
            _showContourMorphologyDetails = false;
            _contourError = null;
            if (_morphologyView >= 8) _morphologyView = 0;
        }

        private long RetainedContourBytes()
        {
            var bytes = (_terrainContours?.ResultBytes ?? 0L) + (_expansion?.ResultBytes ?? 0L)
                + (_terraces?.ResultBytes ?? 0L);
            if (_contourViews != null)
                foreach (var view in _contourViews) bytes += (long)view.width * view.height * 4L;
            if (_floodplainViews != null)
                foreach (var view in _floodplainViews) bytes += (long)view.width * view.height * 4L;
            return bytes;
        }

        private string ContourAdmissionError()
        {
            if (!CoastalMorphologyCurrent || !ValleysCurrent)
                return "Build current valleys, morphology and coastal morphology first.";
            var error = TerrainContours.AdmissionError(_morphology, _coastalMorphology, _valleys);
            if (error != null) return error;
            var g = _morphology.Input.Grid;
            var bytes = checked(TerrainContours.EstimatedWorkingBytes(_morphology, _valleys)
                + RetainedMorphologyBytes() + _valleys.ResultBytes
                + 4L * g.PreviewWidth * g.PreviewDepth);
            var physical = (long)SystemInfo.systemMemorySize * 1024L * 1024L;
            return bytes > 4096L * 1024L * 1024L || physical > 0 && bytes > physical / 2
                ? "Contour replacement exceeds the working memory limit including retained results." : null;
        }

        private string FloodplainAdmissionError()
        {
            if (!TerrainContoursCurrent) return "Analyse current terrain contours first.";
            var g = _morphology.Input.Grid;
            var cells = (long)_morphology.Width * _morphology.Depth;
            var pixels = (long)g.PreviewWidth * g.PreviewDepth;
            var bytes = checked(RetainedMorphologyBytes() + _valleys.ResultBytes
                + 5L * cells + 24L * pixels + 1024L * 1024L);
            var physical = (long)SystemInfo.systemMemorySize * 1024L * 1024L;
            return bytes > 4096L * 1024L * 1024L || physical > 0 && bytes > physical / 2
                ? "Floodplain previews exceed the working memory limit including retained results." : null;
        }

        private void QueueFloodplainPreviews(int view)
        {
            if (IsBusy || EditorApplication.isPlayingOrWillChangePlaymode) return;
            var admission = FloodplainAdmissionError();
            if (admission != null)
            {
                _floodplainError = admission;
                Repaint();
                return;
            }

            var input = _terrainContours;
            var features = _featureDocument;
            var overrides = _treatmentOverrides;
            var token = ++_actionToken;
            _floodplainError = null;
            _morphologyPending = true;
            _viewport?.CancelInteraction();
            EditorApplication.delayCall += () =>
            {
                if (this == null || token != _actionToken) return;
                Texture2D[] views = null;
                try
                {
                    if (!_morphologyPending || !TerrainContoursCurrent
                        || !ReferenceEquals(input, _terrainContours)
                        || !ReferenceEquals(features, _featureDocument)
                        || !ReferenceEquals(overrides, _treatmentOverrides)
                        || EditorApplication.isPlayingOrWillChangePlaymode) return;
                    var error = FloodplainAdmissionError();
                    if (error != null) throw new InvalidOperationException(error);

                    features.EnsureUnchangedForTreatment();
                    overrides.EnsureUnchanged();
                    var pixels = input.MakeFloodplainPreviews();
                    var g = input.Morphology.Input.Grid;
                    views = CreateDerivedViews(pixels, g.PreviewWidth, g.PreviewDepth);
                    features.EnsureUnchangedForTreatment();
                    overrides.EnsureUnchanged();

                    if (token != _actionToken || !TerrainContoursCurrent
                        || !ReferenceEquals(input, _terrainContours)
                        || !ReferenceEquals(features, _featureDocument)
                        || !ReferenceEquals(overrides, _treatmentOverrides)
                        || EditorApplication.isPlayingOrWillChangePlaymode) return;
                    DestroyDrainageViews(_floodplainViews);
                    _floodplainViews = views;
                    views = null;
                    _showMorphology = true;
                    _showValleys = false;
                    _runoffView = -1;
                    _conditioningView = -1;
                    _showTreatmentMap = false;
                    _morphologyView = view;
                    _hydrologySetupGroup = SETUP_CONTOURS;
                    _inspectorTab = 0;
                    _hydrologyControlPage = 1;
                    _floodplainError = null;
                    ResetInspectorScroll();
                }
                catch (Exception e)
                {
                    if (token == _actionToken) _floodplainError = e.Message;
                }
                finally
                {
                    DestroyDrainageViews(views);
                    if (token == _actionToken)
                    {
                        EditorUtility.ClearProgressBar();
                        _morphologyPending = false;
                        Repaint();
                    }
                }
            };
        }

        private void QueueTerrainContours()
        {
            if (IsBusy || ContourAdmissionError() != null
                || EditorApplication.isPlayingOrWillChangePlaymode) return;
            var morphology = _morphology;
            var coast = _coastalMorphology;
            var network = _valleys;
            var microArea = _microCatchmentArea;
            var upperPosition = _upperHillsidePosition;
            var features = _featureDocument;
            var overrides = _treatmentOverrides;
            var token = ++_actionToken;
            _morphologyPending = true;
            _viewport?.CancelInteraction();
            EditorApplication.delayCall += () =>
            {
                if (this == null || token != _actionToken) return;
                Texture2D[] views = null;
                try
                {
                    if (!_morphologyPending || !CoastalMorphologyCurrent || !ValleysCurrent
                        || !ReferenceEquals(morphology, _morphology)
                        || !ReferenceEquals(coast, _coastalMorphology) || !ReferenceEquals(network, _valleys)
                        || !microArea.Equals(_microCatchmentArea) || !upperPosition.Equals(_upperHillsidePosition)
                        || !ReferenceEquals(features, _featureDocument)
                        || !ReferenceEquals(overrides, _treatmentOverrides)
                        || EditorApplication.isPlayingOrWillChangePlaymode) return;
                    var admission = ContourAdmissionError();
                    if (admission != null) throw new InvalidOperationException(admission);
                    features.EnsureUnchangedForTreatment();
                    overrides.EnsureUnchanged();
                    var result = TerrainContours.Build(morphology, coast, network, microArea, upperPosition, out var pixels);
                    var g = morphology.Input.Grid;
                    views = new Texture2D[pixels.Length];
                    for (var i = 0; i < views.Length; i++)
                    {
                        views[i] = new Texture2D(g.PreviewWidth, g.PreviewDepth, TextureFormat.RGBA32, false, true)
                        {
                            hideFlags = HideFlags.HideAndDontSave,
                            filterMode = FilterMode.Point,
                            wrapMode = TextureWrapMode.Clamp
                        };
                        views[i].SetPixels32(pixels[i]);
                        views[i].Apply(false, true);
                    }
                    features.EnsureUnchangedForTreatment();
                    overrides.EnsureUnchanged();
                    var id = SaveDerived(WorldPipelineCheckpoints.DerivedStage.Contours, result.ResultBytes, pixels.Length,
                        writer => result.WriteCheckpoint(writer, pixels));
                    ReleaseTerrainContours();
                    _terrainContours = result;
                    _contourViews = views;
                    _derivedIDs[3] = id; _derivedStatus[3] = "Saved";
                    views = null;
                    _showMorphology = true;
                    _morphologyView = 8;
                    _hydrologySetupGroup = SETUP_CONTOURS;
                    _inspectorTab = 0;
                    _hydrologyControlPage = 1;
                    ResetInspectorScroll();
                    _showValleys = false;
                    _runoffView = -1;
                    _conditioningView = -1;
                    _showTreatmentMap = false;
                    _morphologySelection = -1;
                }
                catch (Exception e) { _contourError = e.Message; }
                finally
                {
                    DestroyDrainageViews(views);
                    EditorUtility.ClearProgressBar();
                    _morphologyPending = false;
                    Repaint();
                }
            };
        }

        private void DrawContourControls()
        {
            DrawInspectorHeading("Terrain contours");
            if (!string.IsNullOrEmpty(_floodplainError))
                EditorGUILayout.HelpBox(_floodplainError, MessageType.Warning);
            DrawInspectorMetric("State", _terrainContours == null ? "Not built"
                : TerrainContoursCurrent ? "Current" : "Stale");
            HydrologyCaption("Existing outlet catchments provide watershed assignment. Small ocean and inland-water catchments are grouped for geographical review only. Original drainage remains unchanged. Wall and river contours are independent.");
            DrawInspectorMetric("Supplementary drainage threshold", $"{(ValleysCurrent ? Math.Min(TerrainContours.MIN_CHANNEL_AREA, _valleys.MinimumArea) : TerrainContours.MIN_CHANNEL_AREA):F2} km²");
            using (new EditorGUI.DisabledScope(IsBusy))
            {
                var draft = EditorGUILayout.DoubleField("Shoreline micro-catchment area (km²)", _microCatchmentArea);
                if (double.IsFinite(draft)) _microCatchmentArea = Math.Clamp(draft, 0d, 2d);
            }
            HydrologyCaption("Small ocean and inland-water catchments are grouped for geographical review only. World-edge basins retained. Zero disables all generalisation.");
            DrawInspectorHeading("Hillside boundaries");
            DrawInspectorMetric("Lower hillside position", "0.25 (25%)");
            using (new EditorGUI.DisabledScope(IsBusy))
            {
                var draft = EditorGUILayout.FloatField("Upper hillside position", _upperHillsidePosition);
                if (float.IsFinite(draft))
                    _upperHillsidePosition = Mathf.Clamp(draft, TerrainContours.MIN_UPPER_POSITION,
                        TerrainContours.MAX_UPPER_POSITION);
            }
            HydrologyCaption("Relative vertical position: 0 = valley bottom, 1 = upland. Upper contour default 0.75; reanalyse to apply. No terrain changes.");
            if (_terrainContours != null)
            {
                DrawInspectorMetric("Applied upper hillside position", $"{_terrainContours.UpperPosition:F2}");
                DrawInspectorMetric("Applied coastal threshold", $"{_terrainContours.MicroArea:F3} km²");
                if (!_microCatchmentArea.Equals(_terrainContours.MicroArea)
                    || !_upperHillsidePosition.Equals(_terrainContours.UpperPosition))
                    HydrologyCaption("Draft differs from applied result. Reanalyse to apply.");
            }
            if (ValleysCurrent) DrawInspectorMetric("Major valley threshold", $"{_valleys.MinimumArea:F2} km²");
            var error = ContourAdmissionError();
            if (error != null) HydrologyCaption(error);
            else DrawInspectorMetric("Estimated additional work",
                $"{TerrainContours.EstimatedWorkingBytes(_morphology, _valleys) / (1024d * 1024d * 1024d):F2} GiB");
            if (!string.IsNullOrEmpty(_contourError))
                EditorGUILayout.HelpBox(_contourError, MessageType.Warning);
            if (_derivedStatus[3] != null) DrawInspectorMetric("Checkpoint", _derivedStatus[3]);
            using (new EditorGUI.DisabledScope(IsBusy || DerivedParent(WorldPipelineCheckpoints.DerivedStage.Contours) == null
                || error != null || EditorApplication.isPlayingOrWillChangePlaymode))
                if (HydrologyButton(_terrainContours == null ? "Analyse terrain contours" : "Reanalyse terrain contours"))
                    QueueTerrainContours();
        }

        private string ExpansionAdmissionError()
        {
            if (!TerrainContoursCurrent) return "Analyse current terrain contours first.";
            var g = _morphology.Input.Grid;
            var bytes = checked(ValleyExpansionPotential.EstimatedWorkingBytes(_terrainContours)
                + RetainedMorphologyBytes() + _valleys.ResultBytes
                + 4L * g.PreviewWidth * g.PreviewDepth);
            var physical = (long)SystemInfo.systemMemorySize * 1024L * 1024L;
            return bytes > 4096L * 1024L * 1024L || physical > 0 && bytes > physical / 2
                ? "Valley expansion review exceeds the working memory limit including retained results." : null;
        }

        private void DrawExpansionControls()
        {
            DrawInspectorHeading("Valley expansion potential");
            if (!TerrainContoursCurrent && HydrologyButton("Open terrain contour setup"))
            {
                _hydrologySetupGroup = SETUP_CONTOURS;
                ResetInspectorScroll();
            }
            DrawInspectorMetric("State", _expansion == null ? "Not built" : ExpansionCurrent ? "Current" : "Stale");
            HydrologyCaption("Read-only review of connected hillside opportunity. Contours need not be closed. No terraces or target elevations.");
            using (new EditorGUI.DisabledScope(IsBusy))
            {
                _preserveExpansionUplands = EditorGUILayout.Toggle("Protect upper terrain", _preserveExpansionUplands);
                using (new EditorGUI.DisabledScope(!_preserveExpansionUplands))
                    _expansionUplandPosition = ExpansionField("Upland protection position", _expansionUplandPosition,
                        ValleyExpansionPotential.MIN_UPLAND_POSITION, ValleyExpansionPotential.MAX_UPLAND_POSITION);
                _expansionGrade = ExpansionField("Existing gentle grade (%)", _expansionGrade, 1f, 15f);
                _expansionRise = ExpansionField("Height penalty scale (m)", _expansionRise, 5f, 200f);
                _expansionScore = ExpansionField("Priority score cutoff", _expansionScore, .05f, .95f);
                _expansionArea = ExpansionField("Minimum connected candidate (km²)", _expansionArea, .01f, 2f);
            }
            HydrologyCaption("Upland protection is a hard exclusion at or above the selected position (0 = valley bottom, 1 = upland). The upper hillside contour remains a soft scoring penalty. Height penalty scale is not excavation depth or a cut limit.");
            if (ExpansionCurrent)
            {
                DrawInspectorMetric("Applied upland protection", _expansion.PreserveUplands
                    ? $"P ≥ {_expansion.UplandPosition:F2}" : "Off");
                DrawInspectorMetric("Applied soft hillside penalty", $"P > {_expansion.Input.UpperPosition:F2}");
                DrawInspectorMetric("Applied grade / rise", $"{_expansion.GradePercent:F1}% / {_expansion.RiseScale:F1} m");
                DrawInspectorMetric("Applied cutoff / area", $"{_expansion.ScoreCutoff:F2} / {_expansion.MinimumArea:F2} km²");
                if (!_expansionGrade.Equals(_expansion.GradePercent) || !_expansionRise.Equals(_expansion.RiseScale)
                    || !_expansionScore.Equals(_expansion.ScoreCutoff) || !_expansionArea.Equals(_expansion.MinimumArea)
                    || _preserveExpansionUplands != _expansion.PreserveUplands || !_expansionUplandPosition.Equals(_expansion.UplandPosition))
                    HydrologyCaption("Draft differs from applied expansion review. Reanalyse to apply.");
            }
            var error = ExpansionAdmissionError();
            if (error != null) HydrologyCaption(error);
            else DrawInspectorMetric("Estimated additional work",
                $"{ValleyExpansionPotential.EstimatedWorkingBytes(_terrainContours) / (1024d * 1024d * 1024d):F2} GiB");
            if (!string.IsNullOrEmpty(_expansionError))
                EditorGUILayout.HelpBox(_expansionError, MessageType.Warning);
            if (_derivedStatus[4] != null) DrawInspectorMetric("Checkpoint", _derivedStatus[4]);
            using (new EditorGUI.DisabledScope(IsBusy || DerivedParent(WorldPipelineCheckpoints.DerivedStage.Expansion) == null
                || error != null || EditorApplication.isPlayingOrWillChangePlaymode))
                if (HydrologyButton(ExpansionCurrent ? "Reanalyse expansion potential" : "Analyse expansion potential"))
                    QueueExpansion();
        }

        private static float ExpansionField(string label, float value, float min, float max)
        {
            var draft = EditorGUILayout.FloatField(label, value);
            return float.IsFinite(draft) ? Mathf.Clamp(draft, min, max) : value;
        }

        private void QueueExpansion()
        {
            if (IsBusy || ExpansionAdmissionError() != null
                || EditorApplication.isPlayingOrWillChangePlaymode) return;
            var input = _terrainContours;
            var grade = _expansionGrade;
            var rise = _expansionRise;
            var score = _expansionScore;
            var area = _expansionArea;
            var preserveUplands = _preserveExpansionUplands;
            var uplandPosition = _expansionUplandPosition;
            var features = _featureDocument;
            var overrides = _treatmentOverrides;
            var token = ++_actionToken;
            _morphologyPending = true;
            _viewport?.CancelInteraction();
            EditorApplication.delayCall += () =>
            {
                if (this == null || token != _actionToken) return;
                Texture2D[] views = null;
                try
                {
                    if (!_morphologyPending || !TerrainContoursCurrent || !ReferenceEquals(input, _terrainContours)
                        || !ReferenceEquals(features, _featureDocument) || !ReferenceEquals(overrides, _treatmentOverrides)
                        || !grade.Equals(_expansionGrade) || !rise.Equals(_expansionRise)
                        || !score.Equals(_expansionScore) || !area.Equals(_expansionArea)
                        || preserveUplands != _preserveExpansionUplands || !uplandPosition.Equals(_expansionUplandPosition)
                        || EditorApplication.isPlayingOrWillChangePlaymode) return;
                    var admission = ExpansionAdmissionError();
                    if (admission != null) throw new InvalidOperationException(admission);
                    features.EnsureUnchangedForTreatment();
                    overrides.EnsureUnchanged();
                    var result = ValleyExpansionPotential.Build(input, grade, rise, score, area,
                        preserveUplands, uplandPosition, out var pixels);
                    var g = input.Morphology.Input.Grid;
                    views = new Texture2D[pixels.Length];
                    for (var i = 0; i < views.Length; i++)
                    {
                        views[i] = new Texture2D(g.PreviewWidth, g.PreviewDepth, TextureFormat.RGBA32, false, true)
                        {
                            hideFlags = HideFlags.HideAndDontSave,
                            filterMode = FilterMode.Point,
                            wrapMode = TextureWrapMode.Clamp
                        };
                        views[i].SetPixels32(pixels[i]);
                        views[i].Apply(false, true);
                    }
                    features.EnsureUnchangedForTreatment();
                    overrides.EnsureUnchanged();
                    // Allocate replacement array before touching the old published views.
                    var combined = new Texture2D[TerrainContours.VIEW_COUNT + views.Length];
                    Array.Copy(_contourViews, combined, TerrainContours.VIEW_COUNT);
                    Array.Copy(views, 0, combined, TerrainContours.VIEW_COUNT, views.Length);
                    var id = SaveDerived(WorldPipelineCheckpoints.DerivedStage.Expansion, result.ResultBytes, pixels.Length,
                        writer => result.WriteCheckpoint(writer, pixels));
                    ReleaseWorldRefinement();
                    CloseNativeTerracePreview();
                    var old = _contourViews;
                    _contourViews = combined;
                    _expansion = result;
                    _terraces = null;
                    _terraceError = null;
                    _derivedIDs[4] = id; _derivedIDs[5] = null; _derivedStatus[4] = "Saved";
                    views = null;
                    _expansionError = null;
                    for (var i = TerrainContours.VIEW_COUNT; i < old.Length; i++)
                        if (old[i] != null) DestroyImmediate(old[i]);
                    _showMorphology = true;
                    _morphologyView = EXPANSION_FIRST_VIEW;
                    _hydrologySetupGroup = SETUP_EXPANSION;
                    _inspectorTab = 0;
                    _hydrologyControlPage = 1;
                    ResetInspectorScroll();
                    _showValleys = false;
                    _runoffView = -1;
                    _conditioningView = -1;
                    _showTreatmentMap = false;
                    _morphologySelection = -1;
                }
                catch (Exception e) { _expansionError = e.Message; }
                finally
                {
                    DestroyDrainageViews(views);
                    EditorUtility.ClearProgressBar();
                    _morphologyPending = false;
                    Repaint();
                }
            };
        }

        private string TerraceAdmissionError()
        {
            if (!ExpansionCurrent) return "Analyse current expansion potential first.";
            var g = _morphology.Input.Grid;
            var bytes = checked(ValleyTerraceProposal.EstimatedWorkingBytes(_expansion)
                + RetainedMorphologyBytes() + _valleys.ResultBytes
                + 4L * g.PreviewWidth * g.PreviewDepth);
            var physical = (long)SystemInfo.systemMemorySize * 1024L * 1024L;
            return bytes > 4096L * 1024L * 1024L || physical > 0 && bytes > physical / 2
                ? "Terrace proposal exceeds working memory limit including retained results." : null;
        }

        private void DrawTerraceControls()
        {
            DrawInspectorHeading("Terraced surface proposal");
            if (!ExpansionCurrent && HydrologyButton("Open expansion setup"))
            {
                _hydrologySetupGroup = SETUP_EXPANSION;
                ResetInspectorScroll();
            }
            DrawInspectorMetric("State", _terraces == null ? "Not built" : TerracesCurrent ? "Current" : "Stale");
            HydrologyCaption("Fit valley floors and gentle sandy/sheltered/lake shoreline belts together. Coastal extent is set in Coastal morphology; the cut and grade settings below apply to both. Mixed shoreline cells remain fixed in this coarse proposal.");
            using (new EditorGUI.DisabledScope(IsBusy))
            {
                _terraceCut = ExpansionField("Maximum terrain cut (m)", _terraceCut, 0f, 2000f);
                _terraceTransition = ExpansionField("Transition grade (%)", _terraceTransition,
                    ExpansionCurrent ? _expansion.GradePercent : 0f, 100f);
                _terraceWidth = 32 * Mathf.Clamp(Mathf.RoundToInt(
                    EditorGUILayout.IntField("Minimum inland floor width (m)", _terraceWidth) / 32f), 1, 32);
            }
            HydrologyCaption("Measured width statistics use this width for all land; coastal requests do not require it. Original gentle terrain may be adjusted by up to 5 m. Transition grade is percent: 60% is approximately 31 degrees.");
            if (ExpansionCurrent) DrawInspectorMetric("Applied gentle grade goal", $"{_expansion.GradePercent:F1}%");
            if (ExpansionCurrent && HydrologyButton("Open expansion settings"))
            {
                _hydrologySetupGroup = SETUP_EXPANSION;
                ResetInspectorScroll();
            }
            if (TerracesCurrent)
            {
                DrawInspectorMetric("Applied cut", $"{_terraces.MaximumCut:F0} m");
                DrawInspectorMetric("Applied transition / width", $"{_terraces.TransitionPercent:F1}% / {_terraces.MinimumWidth} m");
                if (!_terraceCut.Equals(_terraces.MaximumCut)
                    || !_terraceTransition.Equals(_terraces.TransitionPercent) || _terraceWidth != _terraces.MinimumWidth)
                    HydrologyCaption("Draft differs from applied proposal. Rebuild to apply.");
            }
            var error = TerraceAdmissionError();
            if (error != null) HydrologyCaption(error);
            else DrawInspectorMetric("Estimated additional work",
                $"{ValleyTerraceProposal.EstimatedWorkingBytes(_expansion) / (1024d * 1024d * 1024d):F2} GiB");
            if (!string.IsNullOrEmpty(_terraceError)) EditorGUILayout.HelpBox(_terraceError, MessageType.Warning);
            if (_derivedStatus[5] != null) DrawInspectorMetric("Checkpoint", _derivedStatus[5]);
            using (new EditorGUI.DisabledScope(IsBusy || DerivedParent(WorldPipelineCheckpoints.DerivedStage.Terraces) == null
                || error != null || EditorApplication.isPlayingOrWillChangePlaymode))
                if (HydrologyButton(TerracesCurrent ? "Rebuild terraced surface" : "Propose terraced surface"))
                    QueueTerraces();
        }

        private void QueueTerraces()
        {
            if (IsBusy || TerraceAdmissionError() != null || EditorApplication.isPlayingOrWillChangePlaymode) return;
            var input = _expansion;
            var cut = _terraceCut;
            var transition = _terraceTransition;
            var width = _terraceWidth;
            var features = _featureDocument;
            var overrides = _treatmentOverrides;
            var token = ++_actionToken;
            _morphologyPending = true;
            _viewport?.CancelInteraction();
            EditorApplication.delayCall += () =>
            {
                if (this == null || token != _actionToken) return;
                Texture2D[] views = null;
                try
                {
                    if (!_morphologyPending || !ExpansionCurrent || !ReferenceEquals(input, _expansion)
                        || !ReferenceEquals(features, _featureDocument) || !ReferenceEquals(overrides, _treatmentOverrides)
                        || !cut.Equals(_terraceCut)
                        || !transition.Equals(_terraceTransition) || width != _terraceWidth
                        || EditorApplication.isPlayingOrWillChangePlaymode) return;
                    var admission = TerraceAdmissionError();
                    if (admission != null) throw new InvalidOperationException(admission);
                    features.EnsureUnchangedForTreatment();
                    overrides.EnsureUnchanged();
                    var result = ValleyTerraceProposal.Build(input, cut, transition, width, out var pixels);
                    var g = input.Input.Morphology.Input.Grid;
                    views = new Texture2D[pixels.Length];
                    for (var i = 0; i < views.Length; i++)
                    {
                        views[i] = new Texture2D(g.PreviewWidth, g.PreviewDepth, TextureFormat.RGBA32, false, true)
                        {
                            hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp
                        };
                        views[i].SetPixels32(pixels[i]);
                        views[i].Apply(false, true);
                    }
                    features.EnsureUnchangedForTreatment();
                    overrides.EnsureUnchanged();
                    var retained = TerrainContours.VIEW_COUNT + ValleyExpansionPotential.VIEW_COUNT;
                    var combined = new Texture2D[retained + views.Length];
                    Array.Copy(_contourViews, combined, retained);
                    Array.Copy(views, 0, combined, retained, views.Length);
                    var id = SaveDerived(WorldPipelineCheckpoints.DerivedStage.Terraces, result.ResultBytes, pixels.Length,
                        writer => result.WriteCheckpoint(writer, pixels));
                    ReleaseWorldRefinement();
                    CloseNativeTerracePreview();
                    var old = _contourViews;
                    _contourViews = combined;
                    _terraces = result;
                    _derivedIDs[5] = id; _derivedStatus[5] = "Saved";
                    views = null;
                    _terraceError = null;
                    for (var i = retained; i < old.Length; i++)
                        if (old[i] != null) DestroyImmediate(old[i]);
                    _showMorphology = true;
                    _morphologyView = TERRACE_FIRST_VIEW;
                    _hydrologySetupGroup = SETUP_TERRACES;
                    _inspectorTab = 0;
                    _hydrologyControlPage = 1;
                    ResetInspectorScroll();
                    _showValleys = false;
                    _runoffView = -1;
                    _conditioningView = -1;
                    _showTreatmentMap = false;
                    _morphologySelection = -1;
                }
                catch (Exception e) { _terraceError = e.Message; }
                finally
                {
                    DestroyDrainageViews(views);
                    EditorUtility.ClearProgressBar();
                    _morphologyPending = false;
                    Repaint();
                }
            };
        }

        private void DrawExpansionLegend()
        {
            var v = _morphologyView - EXPANSION_FIRST_VIEW;
            DrawInspectorHeading(v switch
            {
                0 => "Terrain allocation",
                1 => "Expansion suitability",
                2 => "Terrain protection",
                _ => "Connected priority areas"
            });
            void Marker(Color32 colour, string label)
                => DrawSidebarMarker(colour, label, _inspectorContentWidth);
            switch (v)
            {
                case 0:
                    Marker(ValleyExpansionPotential.GENTLE, "Existing gentle ground — retain");
                    Marker(ValleyExpansionPotential.INTERIOR, "Valley interior — review for improvement");
                    Marker(ValleyExpansionPotential.PRIORITY, "Priority expansion");
                    Marker(ValleyExpansionPotential.CANDIDATE, "Other connected expansion candidate");
                    Marker(ValleyExpansionPotential.PROTECTED, "Protected terrain — retain");
                    Marker(ValleyExpansionPotential.OTHER, "Other terrain — no proposal");
                    Marker(ValleyExpansionPotential.UNRESOLVED, "Unresolved terrain — review");
                    break;
                case 1:
                    Marker(ValleyExpansionPotential.LOW_SCORE, "0 — unfavourable");
                    Marker(ValleyExpansionPotential.MID_SCORE, "0.5 — intermediate");
                    Marker(ValleyExpansionPotential.HIGH_SCORE, "1 — favourable");
                    HydrologyCaption($"Only connected expansion candidates are coloured. Applied priority cutoff {_expansion.ScoreCutoff:F2}; connectivity and area also matter.");
                    break;
                case 2:
                    Marker(ValleyExpansionPotential.DRAINAGE, "Protected drainage paths");
                    Marker(ValleyExpansionPotential.RIDGE, "Protected ridges and summits");
                    Marker(ValleyExpansionPotential.UPLAND, "Additional upper terrain protection");
                    Marker(ValleyExpansionPotential.SHORELINE, "Protected steep or unresolved shoreline");
                    Marker(ValleyExpansionPotential.UNRESOLVED, "Unresolved terrain — not approved");
                    HydrologyCaption("Overlapping reasons show drainage first, then ridge, shoreline and upland. Sample lists every reason.");
                    break;
                default:
                    Marker(ValleyExpansionPotential.PRIORITY, "Connected priority candidate");
                    Marker(ValleyExpansionPotential.GENTLE, "Existing gentle ground");
                    HydrologyCaption("Uniform colours identify the two categories, not individual component IDs. No new area is credited for existing gentle ground.");
                    break;
            }
            HydrologyCaption("Read-only assessment. Original terrain unchanged; no final playable-area or excavation proposal.");
        }

        private void DrawExpansionSummary()
        {
            var e = _expansion;
            var m = e.Input.Morphology;
            long Units(ValleyExpansionPotential.Classification kind) => e.AreaUnits(kind);
            string Area(long units)
                => $"{m.AreaFromUnits(units):N1} km² ({(m.TotalLandUnits > 0 ? 100d * units / m.TotalLandUnits : 0d):F1}%)";
            DrawInspectorHeading("Terrain review");
            DrawInspectorMetric("Existing gentle terrain", Area(Units(ValleyExpansionPotential.Classification.Gentle)));
            DrawInspectorMetric("Valley interior", Area(Units(ValleyExpansionPotential.Classification.Interior)));
            DrawInspectorMetric("Connected expansion", Area(Units(ValleyExpansionPotential.Classification.Candidate)
                + Units(ValleyExpansionPotential.Classification.Priority)));
            DrawInspectorMetric("Priority expansion (subset)", Area(Units(ValleyExpansionPotential.Classification.Priority)));
            DrawInspectorMetric("Protected terrain", Area(Units(ValleyExpansionPotential.Classification.Protected)));
            DrawInspectorMetric("Additional protected uplands (subset)", Area(e.AdditionalUplandProtectionUnits));
            DrawInspectorMetric("Unresolved terrain", Area(Units(ValleyExpansionPotential.Classification.Unresolved)));
            DrawInspectorMetric("Largest priority opportunity", $"{m.AreaFromUnits(e.LargestPriorityUnits):N1} km²");
            DrawInspectorMetric("Applied upland protection", e.PreserveUplands ? $"P ≥ {e.UplandPosition:F2}" : "Off");
            HydrologyCaption("Priority and additional uplands are subsets, not extra area. No terrain has been modified.");
        }

        private void DrawExpansionDiagnostics()
        {
            var e = _expansion;
            var m = e.Input.Morphology;
            string Area(long units) => $"{m.AreaFromUnits(units):N3} km²";
            DrawExpansionSummary();
            DrawInspectorHeading("Expansion diagnostics");
            DrawInspectorMetric("All terrestrial area", Area(m.TotalLandUnits));
            DrawInspectorMetric("Other land", Area(e.AreaUnits(ValleyExpansionPotential.Classification.Other)));
            DrawInspectorMetric("Gentle coastal / no regional P", $"{Area(e.CoastalGentleUnits)} / {Area(e.GentleWithoutPositionUnits)}");
            DrawInspectorMetric("Unreached hillside evidence", Area(e.UnreachedEvidenceUnits));
            DrawInspectorMetric("Above upper / priority above upper", $"{Area(e.AboveUpperUnits)} / {Area(e.AboveUpperPriorityUnits)}");
            DrawInspectorMetric("Priority / small components", $"{e.PriorityComponents:N0} / {e.SmallComponents:N0}");
            DrawInspectorMetric("Applied grade / score", $"{e.GradePercent:F1}% / {e.ScoreCutoff:F2}");
            DrawInspectorMetric("Applied height scale / min area", $"{e.RiseScale:F1} m / {e.MinimumArea:F2} km²");
            DrawInspectorMetric("Applied soft upper position", e.Input.UpperPosition.ToString("F2"));
            DrawInspectorHeading("Protection reasons — may overlap");
            DrawInspectorMetric("Drainage", Area(e.DrainageProtectionUnits));
            DrawInspectorMetric("Ridge / summit", Area(e.RidgeProtectionUnits));
            DrawInspectorMetric("Shoreline", Area(e.ShorelineProtectionUnits));
            DrawInspectorMetric("All upland threshold evidence", Area(e.UplandProtectionUnits));
            DrawInspectorMetric("Upland-only additional protection", Area(e.AdditionalUplandProtectionUnits));
            HydrologyCaption("Reason areas overlap. Only the exclusive allocation classes sum to total terrestrial area.");
            DrawInspectorMetric("Elapsed / retained", $"{e.Seconds:F2} s / {e.ResultBytes / (1024d * 1024d):N1} MiB");
        }

        private void DrawExpansionReview()
        {
            DrawExpansionSummary();
            DrawInspectorHeading("How to review");
            HydrologyCaption("Compare Terrain allocation and Terrain protection with All contours. Lower the upland protection position to preserve more upper terrain; reanalyse expansion only. Click land and open Sample to inspect original elevations, actual local grades and a measured terrain profile.");
            if (HydrologyButton("Edit expansion settings"))
            {
                _hydrologySetupGroup = SETUP_EXPANSION;
                _hydrologyControlPage = 0;
                ResetInspectorScroll();
            }
        }

        private void DrawExpansionSample(int i)
        {
            var e = _expansion;
            var b = e.Input.Morphology.GetCell(i);
            var kind = e.ClassAt(i);
            DrawInspectorHeading("Selected terrain");
            DrawSidebarMarker(ValleyExpansionPotential.AllocationColour(kind), kind.ToString(), _inspectorContentWidth);
            DrawInspectorMetric("Protection reasons", e.ProtectionAt(i).ToString());
            DrawInspectorMetric("Original elevation", float.IsFinite(b.MeanHeight) ? $"{b.MeanHeight:F2} m" : "Unavailable");
            var grade = e.GradeAt(i);
            DrawInspectorMetric("Existing local grade", double.IsFinite(grade) ? $"{100d * grade:F1}%" : "Unavailable");
            var p = e.Input.ValleyPositionAt(i);
            DrawInspectorMetric("Valley to upland position", float.IsFinite(p) ? $"{p:F3}" : "Unavailable");
            DrawInspectorMetric("Hard upland threshold", e.PreserveUplands ? $"{e.UplandPosition:F2}" : "Off");
            DrawInspectorMetric("Priority component", e.ComponentAt(i) == 0 ? "None" : e.ComponentAt(i).ToString());
            var score = e.ScoreAt(i);
            DrawInspectorMetric("Local suitability", float.IsFinite(score) ? $"{score:F3}" : "Not evaluated");
            var rise = e.RiseAt(i);
            if (float.IsFinite(rise))
            {
                DrawInspectorMetric("Height above lower reference", $"{rise:F2} m");
                HydrologyCaption("This is original land height above the local 25%-relief reference, not a proposed excavation depth.");
            }
            if (b.LandUnits > 0)
            {
                DrawExpansionProfile(i);
                HydrologyCaption("Grid transect centred on selection; nominal distance in metres. White line is original land mean; gaps indicate missing or disconnected land. Colour strip uses Terrain allocation categories.");
                DrawSidebarMarker(TerrainContours.FLOOR, "Drainage cell", _inspectorContentWidth);
                DrawSidebarMarker(TerrainContours.WALL, "Lower hillside crossing", _inspectorContentWidth);
                DrawSidebarMarker(TerrainContours.UPPER_WALL, "Upper hillside crossing", _inspectorContentWidth);
                DrawSidebarMarker(TerrainContours.RIDGE, "Coarse watershed crossing", _inspectorContentWidth);
            }
            else HydrologyCaption("Select terrestrial ground to inspect a terrain profile.");
        }

        private void DrawExpansionProfile(int selected)
        {
            DrawInspectorHeading(ShowingTerraces ? "Original and proposed terrain profile" : "Original terrain profile");
            _expansionProfileAxis = GUILayout.Toolbar(_expansionProfileAxis,
                new[] { "West–east", "South–north" });
            var e = _expansion;
            var t = e.Input;
            var m = t.Morphology;
            var horizontal = _expansionProfileAxis == 0;
            var coordinate = horizontal ? selected % m.Width : selected / m.Width;
            var extent = horizontal ? m.Width : m.Depth;
            var stride = horizontal ? 1 : m.Width;
            var dir = horizontal ? 0 : 1;
            const int PROFILE_RADIUS_METRES = 2048;
            var radius = PROFILE_RADIUS_METRES / m.CellSize;
            var first = Math.Max(-radius, -coordinate);
            var last = Math.Min(radius, extent - 1 - coordinate);
            var rect = GUILayoutUtility.GetRect(1f, 190f, GUILayout.ExpandWidth(true));
            if (Event.current.type != EventType.Repaint) return;

            var low = float.PositiveInfinity;
            var high = float.NegativeInfinity;
            for (var k = first; k <= last; k++)
            {
                var b = m.GetCell(selected + k * stride);
                if (b.LandUnits == 0 || !float.IsFinite(b.MeanHeight)) continue;
                low = Mathf.Min(low, b.MeanHeight);
                high = Mathf.Max(high, b.MeanHeight);
                if (ShowingTerraces)
                {
                    var proposed = _terraces.HeightAt(selected + k * stride);
                    if (double.IsFinite(proposed))
                    {
                        low = Mathf.Min(low, (float)proposed);
                        high = Mathf.Max(high, (float)proposed);
                    }
                }
            }
            EditorGUI.DrawRect(rect, new Color32(32, 35, 38, 255));
            if (!float.IsFinite(low))
            {
                GUI.Label(rect, "No original land elevation evidence", EditorStyles.centeredGreyMiniLabel);
                return;
            }
            var pad = Mathf.Max(1f, 0.05f * (high - low));
            var minimum = low - pad;
            var maximum = high + pad;
            var plot = new Rect(rect.x + 42f, rect.y + 13f,
                Mathf.Max(1f, rect.width - 50f), rect.height - 49f);
            var span = Mathf.Max(1, last - first);
            float X(float k) => plot.x + (k - first) / span * plot.width;
            float Y(float h) => plot.yMax - (h - minimum) / (maximum - minimum) * plot.height;
            void Label(float h)
                => GUI.Label(new Rect(rect.x + 2f, Y(h) - 8f, 40f, 16f),
                    $"{h:F0}m", EditorStyles.whiteMiniLabel);
            Label(minimum);
            Label(maximum);
            // allocation strip beneath the profile; adjacent colour bands can be
            // narrower than a pixel at overview size, not guaranteed measured widths.
            for (var k = first; k <= last; k++)
            {
                var i = selected + k * stride;
                var b = m.GetCell(i);
                if (b.LandUnits == 0) continue;
                var left = X(Mathf.Max(first, k - 0.5f));
                var right = X(Mathf.Min(last, k + 0.5f));
                EditorGUI.DrawRect(new Rect(left, plot.yMax + 5f, Mathf.Max(1f, right - left), 8f),
                    ValleyExpansionPotential.AllocationColour(e.ClassAt(i)));
            }

            var previous = Handles.color;
            Handles.BeginGUI();
            try
            {
                Handles.color = new Color(0.65f, 0.65f, 0.65f, 0.55f);
                Handles.DrawLine(new Vector3(plot.x, plot.yMax), new Vector3(plot.xMax, plot.yMax));
                for (var k = first; k < last; k++)
                {
                    var i = selected + k * stride;
                    var j = i + stride;
                    var a = m.GetCell(i);
                    var b = m.GetCell(j);
                    if (a.LandUnits == 0 || b.LandUnits == 0
                        || !float.IsFinite(a.MeanHeight) || !float.IsFinite(b.MeanHeight)
                        || !m.CanConnect(i, j, dir)) continue;
                    var start = new Vector3(X(k), Y(a.MeanHeight));
                    var end = new Vector3(X(k + 1), Y(b.MeanHeight));
                    Handles.color = new Color32(220, 225, 219, 255);
                    Handles.DrawAAPolyLine(2f, start, end);
                    if (ShowingTerraces)
                    {
                        Handles.color = new Color32(62, 211, 221, 255);
                        Handles.DrawAAPolyLine(2f, new Vector3(X(k), Y((float)_terraces.HeightAt(i))),
                            new Vector3(X(k + 1), Y((float)_terraces.HeightAt(j))));
                    }
                    var bit = 1 << dir;
                    var mid = (start + end) * 0.5f;
                    // Small vertically separated ticks preserve overlapping evidence.
                    void Tick(byte faces, Color32 colour, float offset)
                    {
                        if ((faces & bit) == 0) return;
                        Handles.color = colour;
                        var y = Mathf.Clamp(mid.y + offset, plot.y + 5f, plot.yMax - 5f);
                        Handles.DrawLine(new Vector3(mid.x, y - 4f), new Vector3(mid.x, y + 4f));
                    }
                    Tick(t.DivideAt(i), TerrainContours.RIDGE, -8f);
                    Tick(t.UpperWallAt(i), TerrainContours.UPPER_WALL, 0f);
                    Tick(t.WallAt(i), TerrainContours.WALL, 8f);
                }
                for (var k = first; k <= last; k++)
                {
                    var i = selected + k * stride;
                    var b = m.GetCell(i);
                    if (b.LandUnits == 0 || !float.IsFinite(b.MeanHeight)
                        || (!t.IsPrimaryFloor(i) && !t.IsTributaryFloor(i))) continue;
                    Handles.color = TerrainContours.FLOOR;
                    Handles.DrawLine(new Vector3(X(k), Y(b.MeanHeight) - 5f),
                        new Vector3(X(k), Y(b.MeanHeight) + 5f));
                }
                Handles.color = new Color(1f, 1f, 1f, 0.65f);
                Handles.DrawLine(new Vector3(X(0), plot.y), new Vector3(X(0), plot.yMax));
            }
            finally
            {
                Handles.color = previous;
                Handles.EndGUI();
            }
            GUI.Label(new Rect(plot.x, plot.yMax + 16f, plot.width, 16f),
                $"{first * m.CellSize} m     |     {last * m.CellSize} m",
                EditorStyles.whiteMiniLabel);
        }

        private void DrawTerraceLegend()
        {
            var view = _morphologyView - TERRACE_FIRST_VIEW;
            DrawInspectorHeading(TERRACE_MAPS[view]);
            void Marker(Color32 colour, string label) => DrawSidebarMarker(colour, label, _inspectorContentWidth);
            if (view == 1)
            {
                Marker(ValleyTerraceProposal.FLOOR, "New width-supported land");
                Marker(ValleyTerraceProposal.EXISTING, "Existing width-supported land");
                Marker(ValleyTerraceProposal.TRANSITION, "Supporting terrain cut");
            }
            else if (view == 2)
            {
                Marker(new Color32(245, 193, 80, 255), "5 m cut");
                Marker(new Color32(210, 92, 39, 255), "30 m cut");
                Marker(new Color32(113, 28, 30, 255), "120 m or more");
                HydrologyCaption("Actual mean cut; colours use fixed physical intervals.");
            }
            else if (view == 3)
            {
                Marker(ValleyTerraceProposal.LOW_GRADE, $"At or below {_expansion.GradePercent:F1}%");
                Marker(ValleyTerraceProposal.MID_GRADE, "15%");
                Marker(ValleyTerraceProposal.HIGH_GRADE, "45% or steeper");
                HydrologyCaption("Maximum connected cardinal centroid grade, shown as percent.");
            }
            else if (view == 4)
            {
                Marker(ValleyTerraceProposal.FLOOR, "Accepted width-supported floor");
                Marker(new Color32(64, 186, 211, 255), "Coastal gentle shelf — not width-supported");
                Marker(ValleyTerraceProposal.EXISTING, "Already gentle");
                Marker(ValleyTerraceProposal.HELD, "Protected");
                Marker(new Color32(230, 153, 49, 255), "Datum or cut cap");
                Marker(new Color32(202, 74, 55, 255), "Infeasible grade");
                Marker(new Color32(188, 70, 168, 255), "Work limit");
                Marker(new Color32(248, 213, 94, 255), "Insufficient width");
                Marker(new Color32(132, 132, 132, 255), "Missing evidence");
            }
            else
            {
                DrawInspectorMetric("Proposed elevation range", $"{_terraces.MinHeight:F1}–{_terraces.MaxHeight:F1} m");
                HydrologyCaption("Proposed coarse land elevations; compare original and proposed profiles.");
            }
        }

        private void DrawTerraceSummary(bool diagnostics)
        {
            var t = _terraces; var m = t.Input.Input.Morphology;
            string Area(long units) => $"{m.AreaFromUnits(units):N2} km²";
            DrawInspectorHeading("Terrace proposal review");
            DrawInspectorMetric("Candidates / modified candidates", $"{Area(t.CandidateUnits)} / {Area(t.CandidateModifiedUnits)}");
            DrawInspectorMetric("Width-supported before / after", $"{Area(t.BeforeWidthUnits)} / {Area(t.AfterWidthUnits)}");
            DrawInspectorMetric("Net gain / lost", $"{Area(t.AfterWidthUnits - t.BeforeWidthUnits)} / {Area(t.LostWidthUnits)}");
            DrawInspectorMetric("Largest region before / after", $"{Area(t.LargestBeforeUnits)} / {Area(t.LargestAfterUnits)}");
            DrawInspectorMetric("Modified / largest cut", $"{Area(t.ModifiedUnits)} / {t.LargestCut:F2} m");
            DrawInspectorMetric("Candidates newly width-supported", Area(t.CandidateGainedUnits));
            DrawInspectorMetric("Coastal gentle before / after", $"{Area(t.CoastalBeforeGentleUnits)} / {Area(t.CoastalAfterGentleUnits)}");
            DrawInspectorMetric("Coastal target / reached", $"{Area(t.CoastalTargetUnits)} / {Area(t.CoastalReachUnits)}");
            DrawInspectorMetric("Coastal newly gentle", Area(t.CoastalNewGentleUnits));
            DrawInspectorMetric("Upstream face shaping", $"{t.CurvatureState}; {t.CurvatureAccepted:N0} retained");
            HydrologyCaption("Upstream bow preference on measurable inland terrace fronts; not a new grade or drainage constraint. Some natural straight fronts remain.");
            if (t.FitUnresolved) HydrologyCaption("Valley width pruning unresolved; remaining coastal requests retained.");
            else if (t.ModifiedUnits == 0) HydrologyCaption("No terrain change was produced by these settings.");
            if (diagnostics)
            {
                DrawInspectorMetric("Measured face probes", $"{t.CurvatureProbes:N0}");
                DrawInspectorMetric("Mean concavity deficit before / after", t.CurvatureProbes == 0 ? "N/A" : $"{t.CurvatureBefore:F2} / {t.CurvatureAfter:F2} m");
                DrawInspectorMetric("Eligible terrain", Area(t.EligibleUnits));
                DrawInspectorMetric("Planned / supporting", $"{Area(t.PlannedUnits)} / {Area(t.SupportingUnits)}");
                DrawInspectorMetric("Fit state", t.FitUnresolved ? "Valley width pruning unresolved; remaining coastal requests retained." : "Evaluated");
                DrawInspectorMetric("Coastal protected / modified", $"{Area(t.CoastalProtectedUnits)} / {Area(t.CoastalModifiedUnits)}");
                DrawInspectorMetric("Coastal requested grade achieved", Area(t.CoastalPlannedUnits));
                HydrologyCaption("Coastal target area includes mixed land fractions; gentle measurements include connected full-land cells only.");
                DrawInspectorMetric("Connected regions before / after", $"{t.BeforeRegions:N0} / {t.AfterRegions:N0}");
                DrawInspectorMetric("Gentle area before / after", $"{Area(t.BeforeGentleUnits)} / {Area(t.AfterGentleUnits)}");
                DrawInspectorMetric("Cut volume proxy", $"{t.CutVolume:N0} m³");
                DrawInspectorMetric("Proposed elevation range", $"{t.MinHeight:F1}–{t.MaxHeight:F1} m");
                DrawInspectorMetric("Applied cut / transition / width", $"{t.MaximumCut:F0} m / {t.TransitionPercent:F1}% / {t.MinimumWidth} m");
                DrawInspectorMetric("Elapsed / retained", $"{t.Seconds:F2} s / {t.ResultBytes / (1024d * 1024d):N1} MiB");
                DrawInspectorMetric("Estimated workspace", $"{ValleyTerraceProposal.EstimatedWorkingBytes(t.Input) / (1024d * 1024d * 1024d):F2} GiB");
                foreach (ValleyTerraceProposal.FitReason reason in Enum.GetValues(typeof(ValleyTerraceProposal.FitReason)))
                    DrawInspectorMetric(reason.ToString(), $"{Area(t.ReasonUnits[(int)reason])} (candidates {Area(t.CandidateReasonUnits[(int)reason])}; coastal target {Area(t.CoastalReasonUnits[(int)reason])})");
                HydrologyCaption("Work limit means the fit was deferred, not that the terrain was physically infeasible.");
            }
            HydrologyCaption("Read-only coarse geometry proposal. Width and grade do not certify native terrain or playable floors.");
        }

        private void DrawTerraceReview()
        {
            DrawTerraceSummary(false);
            HydrologyCaption($"Coastal grade is measured on {_morphology.CellSize} m land centroids; exact beach slope requires later native reconstruction.");
            HydrologyCaption("Compare measured floors and expansion outcomes with original terrain. The fit is greedy and may reject a cell that another constraint order could admit.");
            if (HydrologyButton("Edit terrace settings"))
            { _hydrologySetupGroup = SETUP_TERRACES; _hydrologyControlPage = 0; ResetInspectorScroll(); }
            HydrologyCaption("Click the map to select a location, then open a native-grid comparison.");
            DrawNativeTerracePreviewButton(_morphologySelection);
        }

        private void CloseNativeTerracePreview()
        {
            if (_nativeTerracePreview != null) _nativeTerracePreview.Close();
            _nativeTerracePreview = null;
        }

        private void OpenNativeTerracePreview(int i)
        {
            if (IsBusy || !TerracesCurrent || i < 0 || EditorApplication.isPlayingOrWillChangePlaymode) return;
            CloseNativeTerracePreview();
            var proposal = _terraces;
            try
            {
                _nativeTerracePreview = NativeTerracePreviewWindow.Open(this, proposal, i,
                    () => this != null && TerracesCurrent && ReferenceEquals(proposal, _terraces)
                        && !EditorApplication.isPlayingOrWillChangePlaymode);
                _terraceError = null;
            }
            catch (Exception e) { _terraceError = e.Message; }
        }

        private void DrawNativeTerracePreviewButton(int i)
        {
            using (new EditorGUI.DisabledScope(IsBusy || i < 0 || !TerracesCurrent || EditorApplication.isPlayingOrWillChangePlaymode))
                if (HydrologyButton("Inspect selected area in 3D")) OpenNativeTerracePreview(i);
        }

        private void DrawTerraceSample(int i)
        {
            var t = _terraces; var b = t.Input.Input.Morphology.GetCell(i);
            DrawInspectorHeading("Selected terrace evidence");
            DrawInspectorMetric("Allocation", t.Input.ClassAt(i).ToString());
            DrawInspectorMetric("Protection", t.Input.ProtectionAt(i).ToString());
            DrawInspectorMetric("Fit reason", t.ReasonAt(i).ToString());
            var coast = t.Input.Input.Coast;
            var targetKind = coast.TargetKindAt(i);
            var targetName = targetKind switch { 1 => "Sandy ocean", 2 => "Rocky ocean", 4 => "Sheltered ocean", CoastalMorphology.INLAND_TARGET => "Lake shore", _ => "None" };
            DrawInspectorMetric("Coastal target", targetName);
            if (coast.TargetSeedAt(i) >= 0)
            {
                DrawInspectorMetric("Target distance", $"{coast.TargetDistanceAt(i):F1} m");
                var datum = coast.TargetDatumAt(i);
                if (float.IsFinite(datum))
                    DrawInspectorMetric(targetKind == CoastalMorphology.INLAND_TARGET ? "Local land-side shore reference" : "Applied sea reference", $"{datum:F2} m");
            }
            DrawInspectorMetric("Coastal reach", t.CoastalReachAt(i).ToString());
            DrawInspectorMetric("Floor mode", t.CoastalPlannedAt(i) ? "Coast" : t.PlannedAt(i) ? "Valley" : "None");
            DrawInspectorMetric("Mixed shoreline anchor", (b.IsMixed && t.CoastalReachAt(i)).ToString());
            DrawNativeTerracePreviewButton(i);
            if (b.LandUnits == 0 || !float.IsFinite(b.MeanHeight)) { HydrologyCaption("No terrestrial elevation evidence."); return; }
            DrawInspectorMetric("Original / proposed", $"{b.MeanHeight:F2} / {t.HeightAt(i):F2} m");
            DrawInspectorMetric("Actual cut", $"{t.CutAt(i):F2} m");
            var before = t.GradeAt(i, false); var after = t.GradeAt(i, true);
            string Grade(double value) => double.IsFinite(value) ? $"{value * 100d:F2}%" : "Unavailable";
            DrawInspectorMetric("Original / proposed grade", $"{Grade(before)} / {Grade(after)}");
            DrawInspectorMetric("Width-supported before / after", $"{t.WidthBeforeAt(i)} / {t.WidthAfterAt(i)}");
            DrawExpansionProfile(i);
            HydrologyCaption("White = original land mean; cyan = proposed. Grid transect, not a perpendicular section.");
        }

        private void DrawContourLegend()
        {
            if (ShowingFloodplain)
            {
                DrawInspectorHeading(_morphologyView == FLOODPLAIN_FIRST_VIEW
                    ? "Floodplain boundary" : "Floodplain regions");
                DrawSidebarMarker(TerrainContours.FLOODPLAIN_BOUNDARY,
                    $"Floodplain boundary — regional position {TerrainContours.FLOODPLAIN_POSITION:F2}", _inspectorContentWidth);
                if (_morphologyView == FLOODPLAIN_FIRST_VIEW + 1)
                    DrawSidebarMarker(TerrainContours.FLOODPLAIN_REGION,
                        $"Drainage-connected terrain at P <= {TerrainContours.FLOODPLAIN_POSITION:F2}", _inspectorContentWidth);
                HydrologyCaption("P is normalised regional relief, not slope gradient. "
                    + $"This is a candidate floodplain at {_morphology.CellSize} m analysis resolution, not an inundation map. "
                    + "Unresolved terrain and water are omitted. No elevations changed.");
                return;
            }
            if (ShowingTerraces) { DrawTerraceLegend(); return; }
            if (ShowingExpansion) { DrawExpansionLegend(); return; }
            if (_morphologyView == 12)
            {
                DrawInspectorHeading("Watershed assignment");
                HydrologyCaption("Original retained regions have distinct colours; consolidated narrow strips share their recipient colour. Muted blue-grey areas are shoreline fringe groups, not hydraulic basins.");
                return;
            }
            DrawInspectorHeading("Terrain contours");
            if (_morphologyView == 8 || _morphologyView == 9)
            {
                DrawSidebarMarker(TerrainContours.RIDGE, "Watershed ridge — crest supported", _inspectorContentWidth);
                DrawSidebarMarker(TerrainContours.DIVIDE, "Original watershed divide - crest unconfirmed", _inspectorContentWidth);
                DrawSidebarMarker(TerrainContours.FRINGE, "Retained watershed / coastal fringe", _inspectorContentWidth);
            }
            if (_morphologyView == 8 || _morphologyView == 10)
                DrawSidebarMarker(TerrainContours.WALL, "Lower hillside — regional position 0.25", _inspectorContentWidth);
            if (_morphologyView == 8 || _morphologyView == 13)
                DrawSidebarMarker(TerrainContours.UPPER_WALL,
                    $"Upper hillside — regional position {_terrainContours.UpperPosition:F2}",
                    _inspectorContentWidth);
            if (_morphologyView == 8 || _morphologyView == 11)
            {
                DrawSidebarMarker(TerrainContours.FLOOR, "Major valley floor / river reference", _inspectorContentWidth);
                DrawSidebarMarker(TerrainContours.TRIBUTARY, "Smaller tributary reference", _inspectorContentWidth);
            }
            if (_morphologyView == 8)
            {
                DrawSidebarMarker(TerrainContours.COINCIDENT, "Divide / hillside preview overlap", _inspectorContentWidth);
                DrawSidebarMarker(TerrainContours.HILLSIDE_OVERLAP, "Lower / upper preview overlap", _inspectorContentWidth);
            }
            HydrologyCaption($"P=0 denotes valley bottom and P=1 upland. Orange is the existing lower boundary at 0.25; red-orange is the connected upper boundary at {_terrainContours.UpperPosition:F2}. Blue is analytical drainage, not actual water. No terrain changes.");
        }

        private void DrawContourSummary(TerrainContours t)
        {
            double Area(long units) => t.Morphology.AreaFromUnits(units);
            double NativeArea(ulong units) => t.Morphology.Input.After.AreaSquareMetres(units) / 1000000d;
            double Percent(long a, long b) => b > 0 ? 100d * a / b : 0d;
            DrawInspectorMetric("All native terrestrial area", $"{NativeArea(t.NativeLandUnits):N3} km²");
            DrawInspectorMetric("Retained / shoreline fringe area",
                $"{NativeArea(t.NativeRetainedUnits):N3} / {NativeArea(t.NativeFringeUnits):N3} km²");
            DrawInspectorMetric("Original catchments", t.RawCatchments.ToString("N0"));
            DrawInspectorMetric("Retained authoring regions / fringe groups",
                $"{t.RetainedCatchments - t.ThinMerged:N0} / {t.FringeGroups:N0}");
            DrawInspectorMetric("Ocean / inland micro-catchments", $"{t.OceanMicroCatchments:N0} / {t.InlandMicroCatchments:N0}");
            DrawInspectorMetric("Thin candidates / merged", $"{t.ThinCandidates:N0} / {t.ThinMerged:N0}");
            DrawInspectorMetric("Consolidated narrow area", $"{NativeArea(t.ThinMergedUnits):N3} km²");
            DrawInspectorMetric("Suppressed narrow contacts", t.SuppressedThinFaces.ToString("N0"));
            DrawInspectorMetric("Applied coastal threshold", $"{t.MicroArea:F3} km²");
            DrawInspectorMetric("Native divide contacts", t.NativeDivideFaces.ToString("N0"));
            DrawInspectorMetric("Native crest-supported contacts", t.NativeCrestFaces.ToString("N0"));
            DrawInspectorMetric("Native fringe interfaces", t.NativeFringeFaces.ToString("N0"));
            DrawInspectorMetric("Hidden micro / micro contacts", t.SuppressedMicroFaces.ToString("N0"));
            DrawInspectorMetric("Major / minor channel nodes", $"{t.NativeMajorNodes:N0} / {t.NativeMinorNodes:N0}");
            DrawInspectorMetric("Upland reference seeds", t.UpperSeeds.ToString("N0"));
            DrawInspectorMetric("Regional position resolved / unresolved", $"{Area(t.RegionalPositionUnits):N3} / {Area(t.UnresolvedPositionUnits):N3} km²");
            DrawInspectorMetric("Lower hillside faces", t.WallFaces.ToString("N0"));
            DrawInspectorMetric("Upper hillside faces", t.UpperWallFaces.ToString("N0"));
            DrawInspectorMetric("Applied upper hillside position", $"{t.UpperPosition:F2}");
            DrawInspectorMetric("Upper below / above connected evidence", $"{Area(t.UpperBelowConnectedUnits):N3} / {Area(t.UpperAboveConnectedUnits):N3} km²");
            DrawInspectorMetric("Upper near coarse supported ridge", $"{t.UpperNearRidgeFaces:N0} ({Percent(t.UpperNearRidgeFaces, t.UpperWallFaces):F1}%)");
            DrawInspectorMetric("Lower coarse coincidence (same-region constraint)", $"{t.CoincidentFaces:N0} ({Percent(t.CoincidentFaces, t.WallFaces):F1}%)");
            DrawInspectorMetric("Lower near coarse supported ridge", $"{t.WallNearRidgeFaces:N0} ({Percent(t.WallNearRidgeFaces, t.WallFaces):F1}%)");
            DrawInspectorMetric("Lower / divide overlap pixels", t.CombinedOverlapPixels.ToString("N0"));
            DrawInspectorMetric("Upper / divide overlap pixels", t.UpperDivideOverlapPixels.ToString("N0"));
            DrawInspectorMetric("Lower / upper overlap pixels", t.HillsideOverlapPixels.ToString("N0"));
            DrawInspectorMetric("Unresolved wall-height evidence", $"{Area(t.UnresolvedUnits):N3} km²");
            DrawInspectorMetric("Negative wall-relative elevation", $"{Area(t.NegativeRelativeUnits):N3} km²");
            HydrologyCaption("Connected evidence supports analysis and is not candidate playable land. Same-region coincidence is constrained and not a geometry quality score.");
        }

        private void DrawContourReview()
        {
            if (ShowingTerraces) { DrawTerraceReview(); return; }
            if (ShowingExpansion) { DrawExpansionReview(); return; }
            if (!string.IsNullOrEmpty(_floodplainError))
                EditorGUILayout.HelpBox(_floodplainError, MessageType.Warning);
            if (ShowingFloodplain)
            {
                DrawInspectorHeading("Floodplain review");
                HydrologyCaption($"Compare the {TerrainContours.FLOODPLAIN_POSITION:F2} boundary and connected regions using the pinned map selector. "
                    + "The existing 0.25 lower hillside remains available in the same selector. "
                    + "Review broad valley floors and narrow or unresolved reaches before shaping terrain.");
                return;
            }
            DrawInspectorHeading("Contour review");
            DrawContourSummary(_terrainContours);
            DrawInspectorHeading("How to review");
            HydrologyCaption("Inspect the lower and upper hillside boundaries separately, then All contours. The intended order is drainage, lower hillside, upper hillside, and enclosing ridge. The two hillside boundaries use the same regional position field.");
            HydrologyCaption($"Where no connected upland or valley evidence exists, an upper line may be absent. At {_morphology.CellSize} m both thresholds may occupy the same face. Inspect original terrain locally. These are original contours; compare the separate proposal views when built.");
            if (HydrologyButton("Reanalyse / setup"))
            {
                _hydrologySetupGroup = SETUP_CONTOURS;
                _hydrologyControlPage = 0;
                ResetInspectorScroll();
            }
        }

        private static string ContourFaces(byte faces)
        {
            if (faces == 0) return "None";
            var names = "";
            for (var dir = 0; dir < 4; dir++)
            {
                if ((faces & (1 << dir)) == 0) continue;
                if (names.Length != 0) names += ", ";
                names += dir switch { 0 => "E", 1 => "N", 2 => "W", _ => "S" };
            }
            return names;
        }

        private void DrawContourSample()
        {
            DrawInspectorHeading("Terrain contour evidence");
            if (_morphologySelection < 0)
            {
                HydrologyCaption("Click a contour or surrounding land to inspect shared cell faces.");
                return;
            }
            var t = _terrainContours;
            var i = _morphologySelection;
            if (ShowingTerraces) { DrawTerraceSample(i); return; }
            if (ShowingExpansion)
            {
                DrawExpansionSample(i);
                return;
            }
            var b = t.Morphology.GetCell(i);
            DrawInspectorMetric("Landform", t.Coast.GetCell(i).Kind.ToString());
            DrawInspectorMetric("Original land mean", float.IsFinite(b.MeanHeight) ? $"{b.MeanHeight:F2} m" : "Unavailable");
            DrawInspectorMetric("Original slope", float.IsFinite(b.SlopeDegrees) ? $"{b.SlopeDegrees:F1}°" : "Unavailable");
            DrawInspectorMetric("Original outlet catchment", t.RawCatchmentAt(i) == 0 ? "None" : t.RawCatchmentAt(i).ToString());
            DrawInspectorMetric("Authoring region", t.WatershedAt(i) == 0 ? "None" : t.WatershedAt(i).ToString());
            DrawInspectorMetric("Region type", t.WatershedAt(i) == 0 ? "Unresolved coarse representative"
                : t.IsCoastalFringe(i) ? "Shoreline fringe" : t.IsConsolidatedStrip(i) ? "Consolidated narrow catchment" : "Original catchment");
            var native = t.ReferenceAt(i);
            if (native >= 0)
            {
                var g = t.Morphology.Input.Grid;
                DrawInspectorMetric("Wall reference",
                    $"{g.MinX + native % g.Width * (double)g.Spacing:F0}, {g.MinZ + native / g.Width * (double)g.Spacing:F0} m");
            }
            else DrawInspectorMetric("Wall reference", "None");
            var relative = t.RelativeAt(i);
            DrawInspectorMetric("Wall-relative original height", float.IsFinite(relative) ? $"{relative:F2} m" : "Unresolved");
            DrawInspectorMetric("Floor line", t.IsPrimaryFloor(i) ? "Major" : t.IsTributaryFloor(i) ? "Tributary" : "None");
            var upper = t.UpperReferenceAt(i);
            DrawInspectorMetric("Enclosing upland reference", upper >= 0 ? $"cell {upper}, {t.Morphology.GetCell(upper).MeanHeight:F2} m" : "Unresolved");
            var position = t.ValleyPositionAt(i);
            DrawInspectorMetric("Relative valley position", float.IsFinite(position) ? $"{position:F3}" : "Unresolved");
            DrawInspectorMetric("Connected bottom evidence", t.IsConnectedBottom(i) ? "Yes" : "No");
            DrawInspectorMetric("Coarse watershed faces", ContourFaces(t.DivideAt(i)));
            DrawInspectorMetric("Coarse crest-supported faces", ContourFaces(t.RidgeAt(i)));
            DrawInspectorMetric("Lower hillside faces", ContourFaces(t.WallAt(i)));
            DrawInspectorMetric("Upper hillside threshold", t.UpperPosition.ToString("F2"));
            DrawInspectorMetric("Upper hillside faces", ContourFaces(t.UpperWallAt(i)));
            DrawInspectorMetric("Shared lower / upper faces", ContourFaces((byte)(t.WallAt(i) & t.UpperWallAt(i))));
            DrawInspectorMetric("Lower / divide coarse coincident faces", ContourFaces((byte)(t.DivideAt(i) & t.WallAt(i))));
        }

        private void DrawClearContourSelection()
        {
            if (_morphologySelection >= 0 && HydrologyButton("Clear selection"))
            {
                _morphologySelection = -1;
                Repaint();
            }
        }

        private void DrawContourDiagnostics()
        {
            if (ShowingTerraces) { DrawTerraceSummary(true); return; }
            if (ShowingExpansion) { DrawExpansionDiagnostics(); return; }
            DrawInspectorHeading("Terrain contour diagnostics");
            if (_terrainContours == null)
            {
                HydrologyCaption("Analyse terrain contours in Setup first.");
                return;
            }
            DrawInspectorMetric("State", TerrainContoursCurrent ? "Current" : "Stale");
            DrawContourSummary(_terrainContours);
            DrawInspectorMetric("Elapsed / retained",
                $"{_terrainContours.Seconds:F2} s / {_terrainContours.ResultBytes / (1024d * 1024d):N1} MiB");
        }
    }
}
