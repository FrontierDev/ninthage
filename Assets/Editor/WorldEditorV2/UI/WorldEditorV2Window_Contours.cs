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
        private const int EXPANSION_FIRST_VIEW = 8 + TerrainContours.VIEW_COUNT;
        private bool ExpansionCurrent => TerrainContoursCurrent && _expansion != null
            && ReferenceEquals(_expansion.Input, _terrainContours);
        private bool ShowingExpansion => ShowingTerrainContours && ExpansionCurrent
            && _morphologyView >= EXPANSION_FIRST_VIEW;

        private TerrainContours _terrainContours;
        private Texture2D[] _contourViews;
        private string _contourError;
        private bool _showContourMorphologyDetails;

        private bool TerrainContoursCurrent => CoastalMorphologyCurrent && ValleysCurrent
            && _terrainContours != null
            && ReferenceEquals(_terrainContours.Morphology, _morphology)
            && ReferenceEquals(_terrainContours.Coast, _coastalMorphology)
            && ReferenceEquals(_terrainContours.Network, _valleys);
        private bool ShowingTerrainContours => ShowingMorphology && TerrainContoursCurrent
            && _contourViews != null && _morphologyView >= 8
            && _morphologyView < 8 + _contourViews.Length;

        private void DrawContourViewNavigation(float width)
        {
            DrawContourViewButton("All contours", "Watershed, lower and upper hillside boundaries, and valley floor", 8, width);
            DrawContourViewButton("Watershed regions", "Existing outlet catchments with shoreline micro groups", 12, width);
            DrawContourViewButton("Watershed boundaries", "Existing catchment interfaces; insignificant shore divisions omitted", 9, width);
            DrawContourViewButton("Lower hillside boundary", "Existing regional position P=0.25 contour", 10, width);
            DrawContourViewButton("Upper hillside boundary", "Connected valley-to-upland relative position contour", 13, width);
            DrawContourViewButton("Valley floor / river", "Unweighted major and minor channel paths", 11, width);
            if (ExpansionCurrent)
            {
                DrawContourViewButton("Valley expansion potential", "Connected opportunity, not proposed elevations", EXPANSION_FIRST_VIEW, width);
                DrawContourViewButton("Relative rise", "Rise above local lower-hillside reference; not cut depth", EXPANSION_FIRST_VIEW + 1, width);
                DrawContourViewButton("Connected opportunities", "Priority candidate components and existing gentle ground", EXPANSION_FIRST_VIEW + 2, width);
                DrawContourViewButton("Preserved terrain", "Protected terrain, gentle ground and unresolved evidence", EXPANSION_FIRST_VIEW + 3, width);
            }
        }

        private void ReleaseTerrainContours()
        {
            DestroyDrainageViews(_contourViews);
            _contourViews = null;
            _terrainContours = null;
            _expansion = null;
            _expansionError = null;
            _showContourMorphologyDetails = false;
            _contourError = null;
            if (_morphologyView >= 8) _morphologyView = 0;
        }

        private void DrawContourViewButton(string label, string tooltip, int index, float width)
        {
            var selected = _morphologyView == index;
            if (!GUILayout.Toggle(selected, new GUIContent(label, tooltip),
                    EditorStyles.miniButton, GUILayout.Width(width), GUILayout.Height(23f))
                || selected) return;
            _morphologyView = index;
            _hydrologySetupGroup = SETUP_CONTOURS;
            // Keep an inspected cell visible when changing comparison maps.
            if (_inspectorTab == 0 && _hydrologyControlPage == 0)
                _hydrologyControlPage = 1;
            ResetInspectorScroll();
            Repaint();
        }

        private long RetainedContourBytes()
        {
            var bytes = (_terrainContours?.ResultBytes ?? 0L) + (_expansion?.ResultBytes ?? 0L);
            if (_contourViews != null)
                foreach (var view in _contourViews) bytes += (long)view.width * view.height * 4L;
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
                    ReleaseTerrainContours();
                    _terrainContours = result;
                    _contourViews = views;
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
            using (new EditorGUI.DisabledScope(IsBusy || error != null || EditorApplication.isPlayingOrWillChangePlaymode))
                if (HydrologyButton(_terrainContours == null ? "Analyse terrain contours" : "Reanalyse terrain contours"))
                    QueueTerrainContours();
            DrawExpansionControls();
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
            DrawInspectorMetric("State", _expansion == null ? "Not built" : ExpansionCurrent ? "Current" : "Stale");
            HydrologyCaption("Read-only review of connected hillside opportunity. Contours need not be closed. No terraces or target elevations.");
            using (new EditorGUI.DisabledScope(IsBusy))
            {
                _expansionGrade = ExpansionField("Existing gentle grade (%)", _expansionGrade, 1f, 15f);
                _expansionRise = ExpansionField("Relative rise scale (m)", _expansionRise, 5f, 200f);
                _expansionScore = ExpansionField("Priority score cutoff", _expansionScore, .05f, .95f);
                _expansionArea = ExpansionField("Minimum connected candidate (km²)", _expansionArea, .01f, 2f);
            }
            HydrologyCaption("Rise scale normalises the review score, not a cut limit. The upper hillside reduces priority but does not stop growth.");
            if (ExpansionCurrent)
            {
                DrawInspectorMetric("Applied grade / rise", $"{_expansion.GradePercent:F1}% / {_expansion.RiseScale:F1} m");
                DrawInspectorMetric("Applied cutoff / area", $"{_expansion.ScoreCutoff:F2} / {_expansion.MinimumArea:F2} km²");
                if (!_expansionGrade.Equals(_expansion.GradePercent) || !_expansionRise.Equals(_expansion.RiseScale)
                    || !_expansionScore.Equals(_expansion.ScoreCutoff) || !_expansionArea.Equals(_expansion.MinimumArea))
                    HydrologyCaption("Draft differs from applied expansion review. Reanalyse to apply.");
            }
            var error = ExpansionAdmissionError();
            if (error != null) HydrologyCaption(error);
            else DrawInspectorMetric("Estimated additional work",
                $"{ValleyExpansionPotential.EstimatedWorkingBytes(_terrainContours) / (1024d * 1024d * 1024d):F2} GiB");
            if (!string.IsNullOrEmpty(_expansionError))
                EditorGUILayout.HelpBox(_expansionError, MessageType.Warning);
            using (new EditorGUI.DisabledScope(IsBusy || error != null || EditorApplication.isPlayingOrWillChangePlaymode))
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
                        || EditorApplication.isPlayingOrWillChangePlaymode) return;
                    var admission = ExpansionAdmissionError();
                    if (admission != null) throw new InvalidOperationException(admission);
                    features.EnsureUnchangedForTreatment();
                    overrides.EnsureUnchanged();
                    var result = ValleyExpansionPotential.Build(input, grade, rise, score, area, out var pixels);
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
                    var old = _contourViews;
                    _contourViews = combined;
                    _expansion = result;
                    views = null;
                    _expansionError = null;
                    for (var i = TerrainContours.VIEW_COUNT; i < old.Length; i++)
                        if (old[i] != null) DestroyImmediate(old[i]);
                    _showMorphology = true;
                    _morphologyView = EXPANSION_FIRST_VIEW;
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

        private void DrawExpansionLegend()
        {
            var v = _morphologyView - EXPANSION_FIRST_VIEW;
            DrawInspectorHeading(v switch
            {
                0 => "Valley expansion potential",
                1 => "Relative rise — not excavation",
                2 => "Connected priority opportunities",
                _ => "Preserved terrain and unresolved evidence"
            });
            void Marker(Color32 colour, string label)
                => DrawSidebarMarker(colour, label, _inspectorContentWidth);
            if (v == 0 || v == 3)
            {
                Marker(ValleyExpansionPotential.PROTECTED, "Protected drainage, ridge or frontage");
                Marker(ValleyExpansionPotential.UNRESOLVED, "Unresolved terrain evidence");
            }
            if (v == 0 || v == 2 || v == 3)
            {
                Marker(ValleyExpansionPotential.GENTLE, "Existing gentle ground — retain");
                Marker(ValleyExpansionPotential.COAST_GENTLE, "Existing gentle coastal lowland — retain");
            }
            if (v == 0)
            {
                Marker(ValleyExpansionPotential.INTERIOR, "Existing valley interior");
                Marker(ValleyExpansionPotential.OTHER, "Other land / no connected expansion");
                Marker(ValleyExpansionPotential.CANDIDATE, "Connected candidate — lower priority");
                Marker(ValleyExpansionPotential.PRIORITY, "Connected priority candidate");
            }
            if (v == 1)
            {
                Marker(ValleyExpansionPotential.LOW_RISE, "0 m relative rise");
                Marker(ValleyExpansionPotential.HIGH_RISE, $"≥ {_expansion.RiseScale:F1} m relative rise");
            }
            if (v == 2)
                HydrologyCaption("Distinct colours identify connected priority components. Existing gentle connectors remain green; they are not counted as new area.");
            HydrologyCaption("Original terrain remains unchanged. Missing contour lines do not block growth; unresolved terrain remains visible. Candidate area is not certified playable land.");
        }

        private void DrawExpansionSummary()
        {
            var e = _expansion;
            var m = e.Input.Morphology;
            double Area(long units) => m.AreaFromUnits(units);
            long Units(ValleyExpansionPotential.Classification kind) => e.AreaUnits(kind);
            DrawInspectorHeading("Expansion review");
            DrawInspectorMetric("All terrestrial area", $"{Area(m.TotalLandUnits):N3} km²");
            DrawInspectorMetric("Applied gentle grade / score", $"{e.GradePercent:F1}% / {e.ScoreCutoff:F2}");
            DrawInspectorMetric("Applied rise scale / min area", $"{e.RiseScale:F1} m / {e.MinimumArea:F2} km²");
            DrawInspectorMetric("Protected area", $"{Area(Units(ValleyExpansionPotential.Classification.Protected)):N3} km²");
            DrawInspectorMetric("Existing gentle area", $"{Area(Units(ValleyExpansionPotential.Classification.Gentle)):N3} km²");
            DrawInspectorMetric("Gentle coastal / no regional P", $"{Area(e.CoastalGentleUnits):N3} / {Area(e.GentleWithoutPositionUnits):N3} km²");
            DrawInspectorMetric("Valley interior (remaining)", $"{Area(Units(ValleyExpansionPotential.Classification.Interior)):N3} km²");
            DrawInspectorMetric("Other / unresolved", $"{Area(Units(ValleyExpansionPotential.Classification.Other)):N3} / {Area(Units(ValleyExpansionPotential.Classification.Unresolved)):N3} km²");
            DrawInspectorMetric("Unreached hillside evidence (subset)", $"{Area(e.UnreachedEvidenceUnits):N3} km²");
            var candidate = Units(ValleyExpansionPotential.Classification.Candidate);
            var priority = Units(ValleyExpansionPotential.Classification.Priority);
            DrawInspectorMetric("All connected candidate area", $"{Area(candidate + priority):N3} km²");
            DrawInspectorMetric("Priority candidate area (subset)", $"{Area(priority):N3} km²");
            DrawInspectorMetric("Above upper / priority above upper", $"{Area(e.AboveUpperUnits):N3} / {Area(e.AboveUpperPriorityUnits):N3} km²");
            DrawInspectorMetric("Priority / small components", $"{e.PriorityComponents:N0} / {e.SmallComponents:N0}");
            DrawInspectorMetric("Largest priority candidate component", $"{Area(e.LargestPriorityUnits):N3} km²");
            DrawInspectorMetric("Elapsed / retained", $"{e.Seconds:F2} s / {e.ResultBytes / (1024d * 1024d):N1} MiB");
            HydrologyCaption("Areas use actual terrestrial fractions. Priority is a screening metric, not net new playable space or a cut/fill proposal.");
        }

        private void DrawExpansionReview()
        {
            DrawExpansionSummary();
            DrawInspectorHeading("How to review");
            HydrologyCaption("Compare expansion with All contours at local zoom. Inspect broad and narrow branching valleys, high benches, ocean and inland shores, and open plains. Relative rise is a local screening proxy, not a target surface. Connected opportunity colours must follow terrain, not square seeds.");
            if (HydrologyButton("Edit expansion settings"))
            {
                _hydrologySetupGroup = SETUP_CONTOURS;
                _hydrologyControlPage = 0;
                ResetInspectorScroll();
            }
        }

        private void DrawExpansionSample(int i)
        {
            var e = _expansion;
            var rise = e.RiseAt(i);
            var score = e.ScoreAt(i);
            DrawInspectorHeading("Expansion evidence");
            DrawInspectorMetric("Classification", e.ClassAt(i).ToString());
            DrawInspectorMetric("Relative rise (proxy)", float.IsFinite(rise) ? $"{rise:F2} m" : "Unavailable");
            DrawInspectorMetric("Local favourability", float.IsFinite(score) ? $"{score:F3}" : "Unavailable");
            DrawInspectorMetric("Priority component", e.ComponentAt(i) == 0 ? "None" : e.ComponentAt(i).ToString());
            var p = e.Input.ValleyPositionAt(i);
            DrawInspectorMetric("Above upper hillside", float.IsFinite(p) ? (p > e.Input.UpperPosition ? "Yes" : "No") : "Unresolved");
            HydrologyCaption("A finite local score alone does not establish a connected opportunity. The applied classification is authoritative for this review.");
        }

        private void DrawContourLegend()
        {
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
            if (ShowingExpansion) { DrawExpansionReview(); return; }
            DrawInspectorHeading("Contour review");
            DrawContourSummary(_terrainContours);
            DrawInspectorHeading("How to review");
            HydrologyCaption("Inspect the lower and upper hillside boundaries separately, then All contours. The intended order is drainage, lower hillside, upper hillside, and enclosing ridge. The two hillside boundaries use the same regional position field.");
            HydrologyCaption("Where no connected upland or valley evidence exists, an upper line may be absent. At 32 m both thresholds may occupy the same face. Inspect original terrain locally; no valley expansion or terrace analysis has been performed.");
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
            if (ShowingExpansion) DrawExpansionSample(i);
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
            if (ExpansionCurrent) DrawExpansionSummary();
        }
    }
}
