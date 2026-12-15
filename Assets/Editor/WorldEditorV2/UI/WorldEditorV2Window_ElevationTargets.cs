using System;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
        private TerrainElevationTargets _sectionPlotOwner;
        private int _sectionPlotSlot = -1;
        private TerrainElevationTargets.CrossPoint[] _sectionPlotPoints;

        private TerrainElevationTargets _elevationTargets;
        private Texture2D[] _elevationTargetViews;
        private double _targetGradePercent = TerrainElevationTargets.DEFAULT_GRADE_PERCENT;
        private double _targetReviewLimit = TerrainElevationTargets.DEFAULT_REVIEW_LIMIT;
        private double _targetChangeLimit = TerrainElevationTargets.DEFAULT_CHANGE_LIMIT;
        private string _elevationTargetError;
        private bool _showTargetMorphologyDetails;
        private int _targetProfileSelection = -1;

        private double _targetTransitionPercent = TerrainElevationTargets.DEFAULT_TRANSITION_PERCENT;
        private int _targetWidthCells = TerrainElevationTargets.DEFAULT_WIDTH_CELLS;
        private int _targetSpanCells = TerrainElevationTargets.DEFAULT_SPAN_CELLS;
        private TerrainElevationTargets.Settings TargetDraft => new(_targetGradePercent, _targetReviewLimit,
            _targetChangeLimit, _targetTransitionPercent, _targetWidthCells, _targetSpanCells);
        private bool ElevationTargetsCurrent => CoastalMorphologyCurrent && ValleysCurrent
            && _elevationTargets != null
            && ReferenceEquals(_elevationTargets.Morphology, _morphology)
            && ReferenceEquals(_elevationTargets.Coast, _coastalMorphology)
            && ReferenceEquals(_elevationTargets.Network, _valleys)
            && _elevationTargets.Applied.Equals(TargetDraft);
        private bool ShowingElevationTargets => ShowingMorphology && ElevationTargetsCurrent
            && _elevationTargetViews != null && _morphologyView >= 8
            && _morphologyView < 8 + _elevationTargetViews.Length;

        private void DrawTargetViewButton(string label, string tooltip, int index, float width)
        {
            var selected = _morphologyView == index;
            if (!GUILayout.Toggle(selected, new GUIContent(label, tooltip),
                    EditorStyles.miniButton, GUILayout.Width(width), GUILayout.Height(23f))
                || selected) return;
            _morphologyView = index;
            _targetProfileSelection = -1;
            _hydrologySetupGroup = SETUP_TARGETS;
            // Keep an inspected cell visible when changing comparison maps.
            if (_inspectorTab == 0 && _hydrologyControlPage == 0)
                _hydrologyControlPage = 1;
            ResetInspectorScroll();
            Repaint();
        }

        private void DrawTargetViewNavigation(float width)
        {
            DrawTargetViewButton("Valley form", "Measured transverse valley morphology and actual band boundaries", 15, width);
            var half = Mathf.Max(1f, (width - 4f) * 0.5f);
            using (new EditorGUILayout.HorizontalScope(GUILayout.Width(width)))
            {
                DrawTargetViewButton("Original profiles", "Original longitudinal valley elevations; no fit", 8, half);
                DrawTargetViewButton("Original grades", "Original connected cardinal centroid grades", 13, half);
            }
        }

        private long RetainedElevationTargetBytes()
        {
            var bytes = _elevationTargets?.ResultBytes ?? 0L;
            if (_elevationTargetViews != null)
                foreach (var view in _elevationTargetViews) bytes += (long)view.width * view.height * 4L;
            return bytes;
        }

        private void ReleaseElevationTargets()
        {
            DestroyDrainageViews(_elevationTargetViews);
            _elevationTargetViews = null;
            _elevationTargets = null;
            _sectionPlotOwner = null;
            _sectionPlotSlot = -1;
            _sectionPlotPoints = null;
            _targetProfileSelection = -1;
            _showTargetMorphologyDetails = false;
            _elevationTargetError = null;
            if (_morphologyView >= 8) _morphologyView = 0;
        }

        private string ElevationTargetAdmissionError()
        {
            if (!CoastalMorphologyCurrent || !ValleysCurrent)
                return "Build current valleys, morphology and coastal morphology first.";
            var error = TerrainElevationTargets.AdmissionError(_morphology, _coastalMorphology, _valleys);
            if (error != null) return error;
            var g = _morphology.Input.Grid;
            var bytes = checked(TerrainElevationTargets.EstimatedWorkingBytes(_morphology, _valleys)
                + RetainedMorphologyBytes() + _valleys.ResultBytes
                + 4L * g.PreviewWidth * g.PreviewDepth);
            var physical = (long)SystemInfo.systemMemorySize * 1024L * 1024L;
            return bytes > 4096L * 1024L * 1024L || physical > 0 && bytes > physical / 2
                ? "Elevation target replacement exceeds the working memory limit including retained results." : null;
        }

        private void QueueElevationTargets()
        {
            if (IsBusy || ElevationTargetAdmissionError() != null
                || EditorApplication.isPlayingOrWillChangePlaymode) return;
            var morphology = _morphology;
            var coast = _coastalMorphology;
            var network = _valleys;
            var settings = TargetDraft;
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
                        || !settings.Equals(TargetDraft) || !ReferenceEquals(features, _featureDocument)
                        || !ReferenceEquals(overrides, _treatmentOverrides)
                        || EditorApplication.isPlayingOrWillChangePlaymode) return;
                    var admission = ElevationTargetAdmissionError();
                    if (admission != null) throw new InvalidOperationException(admission);
                    features.EnsureUnchangedForTreatment();
                    overrides.EnsureUnchanged();
                    var result = TerrainElevationTargets.Build(morphology, coast, network, settings, out var pixels);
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
                    ReleaseElevationTargets();
                    _elevationTargets = result;
                    _elevationTargetViews = views;
                    views = null;
                    _showMorphology = true;
                    _morphologyView = 15;
                    _hydrologySetupGroup = SETUP_TARGETS;
                    _inspectorTab = 0;
                    _hydrologyControlPage = 1;
                    ResetInspectorScroll();
                    _showValleys = false;
                    _runoffView = -1;
                    _conditioningView = -1;
                    _showTreatmentMap = false;
                    _morphologySelection = -1;
                }
                catch (Exception e) { _elevationTargetError = e.Message; }
                finally
                {
                    DestroyDrainageViews(views);
                    EditorUtility.ClearProgressBar();
                    _morphologyPending = false;
                    Repaint();
                }
            };
        }

        private void DrawElevationTargetControls()
        {
            DrawInspectorHeading("Valley form analysis");
            DrawInspectorMetric("State", _elevationTargets == null ? "Not built"
                : ElevationTargetsCurrent ? "Current" : "Stale");
            HydrologyCaption("Read-only transverse measurements of original conditioned terrain. Elevation fitting is suspended until valley form is accepted.");
            _targetGradePercent = MorphologyField("Original gentle-grade diagnostic (%)", _targetGradePercent, 0.5d, 4d);
            HydrologyCaption("Measures gentle ground on the original terrain only.");
            _targetWidthCells = Mathf.RoundToInt((float)(MorphologyField("Original usable-width diagnostic (m)",
                _targetWidthCells * 32d, 64d, 256d) / 32d));
            _targetSpanCells = Mathf.RoundToInt((float)(MorphologyField("Maximum along-valley band length (m)",
                _targetSpanCells * 32d, 256d, 1024d) / 32d));
            _targetSpanCells = Math.Clamp(_targetSpanCells, 8, 32);
            HydrologyCaption("Usable width measures original terrain only. Band length partitions reaches and does not set lateral valley width.");

            if (_elevationTargets != null && !ElevationTargetsCurrent
                && ReferenceEquals(_elevationTargets.Morphology, _morphology)
                && ReferenceEquals(_elevationTargets.Coast, _coastalMorphology)
                && ReferenceEquals(_elevationTargets.Network, _valleys))
            {
                DrawInspectorMetric("Applied width / band length", $"{_elevationTargets.Applied.WidthCells * 32} / {_elevationTargets.Applied.SpanCells * 32} m");
                DrawInspectorMetric("Applied gentle-grade diagnostic", $"{_elevationTargets.Applied.GradePercent:F2}%");
                if (HydrologyButton("Use applied analysis settings"))
                {
                    _targetGradePercent = _elevationTargets.Applied.GradePercent;
                    _targetReviewLimit = _elevationTargets.Applied.ReviewLimit;
                    _targetChangeLimit = _elevationTargets.Applied.ChangeLimit;
                    _targetWidthCells = _elevationTargets.Applied.WidthCells;
                    _targetSpanCells = _elevationTargets.Applied.SpanCells;
                    _targetTransitionPercent = _elevationTargets.Applied.TransitionPercent;
                }
            }

            var error = ElevationTargetAdmissionError();
            if (error != null) HydrologyCaption(error);
            else DrawInspectorMetric("Estimated additional work",
                $"{TerrainElevationTargets.EstimatedWorkingBytes(_morphology, _valleys) / (1024d * 1024d * 1024d):F2} GiB");
            if (!string.IsNullOrEmpty(_elevationTargetError))
                EditorGUILayout.HelpBox(_elevationTargetError, MessageType.Warning);
            using (new EditorGUI.DisabledScope(IsBusy || error != null || EditorApplication.isPlayingOrWillChangePlaymode))
                if (HydrologyButton(_elevationTargets == null ? "Analyse valley form" : "Reanalyse valley form"))
                    QueueElevationTargets();
        }

        private void DrawElevationTargetLegend()
        {
            var t = _elevationTargets;
            switch (_morphologyView)
            {
                case 8:
                case 9:
                    DrawInspectorHeading(_morphologyView == 8 ? "Longitudinal valley profiles" : "Proposed surface elevation");
                    if (t.MaxTarget > t.MinTarget)
                    {
                        DrawSidebarMarker(TerrainElevationTargets.ELEVATION_LOW, $"Low {t.MinTarget:F1} m", _inspectorContentWidth);
                        DrawSidebarMarker(TerrainElevationTargets.ELEVATION_MID,
                            $"{t.MinTarget + 0.25d * (t.MaxTarget - t.MinTarget):F1} m", _inspectorContentWidth);
                        DrawSidebarMarker(TerrainElevationTargets.ELEVATION_HIGH, $"High {t.MaxTarget:F1} m", _inspectorContentWidth);
                        HydrologyCaption("Square-root colour scale emphasizes low-elevation variation; values are metres, not water depth.");
                    }
                    else
                        DrawSidebarMarker(TerrainElevationTargets.ELEVATION_MID, $"{t.MinTarget:F1} m (constant range)", _inspectorContentWidth);
                    HydrologyCaption(_morphologyView == 8
                        ? "Original longitudinal heights; no elevation changes have been proposed. Click a line for its profile."
                        : "Coloured land has a proposed surface. Other land keeps its existing shaded elevation for reference. Blue water is unchanged.");
                    break;
                case 10:
                    DrawInspectorHeading("Cut / fill");
                    DrawSidebarMarker(TerrainElevationTargets.CHANGE_CUT, $"Cut ≥ {Math.Max(1d, t.MaxAbsChange):F0} m", _inspectorContentWidth);
                    DrawSidebarMarker(TerrainElevationTargets.CHANGE_ZERO, "Zero change", _inspectorContentWidth);
                    DrawSidebarMarker(TerrainElevationTargets.CHANGE_FILL, $"Fill ≥ {Math.Max(1d, t.MaxAbsChange):F0} m", _inspectorContentWidth);
                    HydrologyCaption("Orange lowers terrain; purple raises it. Saturation uses actual maximum absolute proposed change (minimum scale 1 m); warning is separate.");
                    break;
                case 11:
                    DrawInspectorHeading("Earthworks review");
                    DrawSidebarMarker(TerrainElevationTargets.REVIEW_EXCEEDED, $"Change > {t.Applied.ReviewLimit:F0} m", _inspectorContentWidth);
                    DrawSidebarMarker(TerrainElevationTargets.REVIEW_WITHIN, "Within warning threshold", _inspectorContentWidth);
                    HydrologyCaption("Highlight only: within threshold does not mean approved or playable.");
                    break;
                case 12:
                    DrawInspectorHeading("Transition limits");
                    DrawSidebarMarker(TerrainElevationTargets.SEAM_NONE, "Within limit (≤ 0.01 m excess)", _inspectorContentWidth);
                    DrawSidebarMarker(TerrainElevationTargets.SEAM_SMALL, "Small excess", _inspectorContentWidth);
                    DrawSidebarMarker(TerrainElevationTargets.SEAM_LARGE, "Excess ≥ 0.5 m", _inspectorContentWidth);
                    HydrologyCaption("Excess beyond original jump or allowed transition grade; natural usable interfaces use the gentle grade. Intentional transitions are not errors.");
                    break;
                case 13:
                    DrawInspectorHeading("Original local grade");
                    DrawSidebarMarker(TerrainElevationTargets.GRADE_GOAL, $"At or below {t.Applied.GradePercent:F2}% goal", _inspectorContentWidth);
                    DrawSidebarMarker(TerrainElevationTargets.GRADE_MODERATE, "10% grade", _inspectorContentWidth);
                    DrawSidebarMarker(TerrainElevationTargets.GRADE_STEEP, "25% grade or steeper", _inspectorContentWidth);
                    DrawSidebarMarker(TerrainElevationTargets.GRADE_UNKNOWN, "No comparable land face", _inspectorContentWidth);
                    HydrologyCaption("Original maximum connected cardinal centroid grade at 32 m, not final playable-area certification.");
                    break;
                case 14:
                    DrawInspectorHeading("Feasible terrace fit");
                    DrawSidebarMarker(TerrainElevationTargets.TERRACE_NATURAL, "Existing usable ground (held)", _inspectorContentWidth);
                    DrawSidebarMarker(TerrainElevationTargets.TERRACE_FLOOR, "New floor — width-supported", _inspectorContentWidth);
                    DrawSidebarMarker(TerrainElevationTargets.TERRACE_FLOOR_MARGIN, "New floor — margin", _inspectorContentWidth);
                    DrawSidebarMarker(TerrainElevationTargets.TERRACE_TRANSITION, "Actual edited transition", _inspectorContentWidth);
                    DrawSidebarMarker(TerrainElevationTargets.TERRACE_REJECTED, "Rejected or deferred band component", _inspectorContentWidth);
                    HydrologyCaption("Only numerical fits; rejected components do not remove the valley form. Click for area, height and gain.");
                    break;
                case 15:
                    DrawInspectorHeading("Measured valley form");
                    DrawSidebarMarker(TerrainElevationTargets.FORM_AXIS, "Original valley axis", _inspectorContentWidth);
                    DrawSidebarMarker(TerrainElevationTargets.FORM_OUTLINE, "Detected enclosing wall / shoulder", _inspectorContentWidth);
                    DrawSidebarMarker(TerrainElevationTargets.FORM_OPEN, "Open or unresolved extent", _inspectorContentWidth);
                    DrawSidebarMarker(TerrainElevationTargets.FORM_BAND, "Along-valley band boundary", _inspectorContentWidth);
                    DrawSidebarMarker(TerrainElevationTargets.FORM_MARGIN, "Internal band margin (reference only)", _inspectorContentWidth);
                    DrawSidebarMarker(TerrainElevationTargets.FORM_FLOOR, "Measured low floor", _inspectorContentWidth);
                    DrawSidebarMarker(TerrainElevationTargets.FORM_SHELF, "Raised gentle shelf", _inspectorContentWidth);
                    DrawSidebarMarker(TerrainElevationTargets.FORM_SIDE, "Lower valley side", _inspectorContentWidth);
                    DrawSidebarMarker(TerrainElevationTargets.FORM_COAST, "Matched-mouth coastal continuation", _inspectorContentWidth);
                    HydrologyCaption("Click a valley or its measured envelope to inspect the actual left/right terrain profile. Blue without coloured land is an unsupported reference. Grey is not a detected wall. No elevation fitting has run.");
                    break;
            }
            HydrologyCaption("Read-only proposal — no terrain has been modified.");
        }

        private void DrawTerraceSummary(TerrainElevationTargets t)
        {
            double Area(long units) => t.Morphology.AreaFromUnits(units);
            DrawInspectorMetric("Measured envelope", $"{Area(t.EnvelopeUnits):N3} km²");
            DrawInspectorMetric("Low floor / shelves", $"{Area(t.EnvelopeFloorUnits):N3} / {Area(t.EnvelopeShelfUnits):N3} km²");
            DrawInspectorMetric("Lower sides / matched coast", $"{Area(t.EnvelopeSideUnits):N3} / {Area(t.EnvelopeCoastalUnits):N3} km²");
            DrawInspectorMetric("Axis-only reference area", $"{Area(t.AxisReferenceUnits):N3} km²");
            DrawInspectorMetric("Disconnected sweep discarded", $"{Area(t.DisconnectedSweepUnits):N3} km²");
            DrawInspectorMetric("Axis cells measured / unsupported", $"{t.ClaimedAxisCells:N0} / {t.UnclaimedAxisCells:N0}");
            DrawInspectorMetric("Measured / invalid stations", $"{t.SectionCount:N0} / {t.InvalidSections:N0}");
            DrawInspectorMetric("Both / one / no walls", $"{t.TwoWallSections:N0} / {t.OneWallSections:N0} / {t.NoWallSections:N0}");
            DrawInspectorMetric("Search limit / mismatch sides", $"{t.LimitSides:N0} / {t.MismatchSides:N0}");
            DrawInspectorMetric("Matched sandy/sheltered mouth reaches", t.MatchedOceanReaches.ToString("N0"));
            DrawInspectorMetric("Unresolved profile bridges", t.SkippedBridges.ToString("N0"));
            DrawInspectorMetric("Longitudinal bands", t.BandCount.ToString("N0"));
            DrawInspectorMetric("Band margin (reference)", $"{Area(t.MarginUnits):N3} km²");
            DrawInspectorMetric("Original width-supported area", $"{Area(t.UsableBeforeUnits):N3} km²");
            DrawInspectorMetric("Original connected usable regions", t.UsableBeforeComponents.ToString("N0"));
            DrawInspectorMetric("Modified area", $"{Area(t.ModifiedUnits):N3} km²");
            HydrologyCaption("Wall detection, open profiles and band geometry must be accepted before terrace fitting. The original terrain is unchanged.");
        }

        private void DrawElevationTargetReview()
        {
            DrawInspectorHeading("Valley geometry review");
            DrawTerraceSummary(_elevationTargets);
            DrawInspectorHeading("How to review");
            HydrologyCaption("Zoom into a branching inland valley. Compare the blue axis, red measured wall and grey unresolved extent to the original relief.");
            HydrologyCaption("Click the axis or measured envelope to see its actual transverse profile and independent bank widths. Inspect a narrow gorge, broad valley, confluence, shelf and matched ocean mouth.");
            HydrologyCaption("Orange boundaries are longitudinal band divisions, not fitted terrace steps. Elevation fitting is suspended.");
            if (HydrologyButton("Edit analysis settings"))
            {
                _hydrologySetupGroup = SETUP_TARGETS;
                _hydrologyControlPage = 0;
                ResetInspectorScroll();
            }
        }

        private void DrawTransverseProfile(TerrainElevationTargets t, int slot)
        {
            DrawInspectorHeading("Transverse terrain profile");
            if (slot < 0)
            {
                HydrologyCaption("No measured valley station associated with this cell. Select a blue axis or its envelope.");
                return;
            }
            var s = t.GetCrossSection(slot);
            var sample = t.GetSample(slot);
            DrawInspectorMetric("Valley / station", $"{sample.SegmentID} / {sample.Offset + 1}");
            DrawInspectorMetric("Along reach", $"{sample.Distance:F1} m");
            if (!s.Valid)
            {
                HydrologyCaption("No reliable bearing or connected land at this station.");
                return;
            }
            DrawInspectorMetric("Left extent / stop", $"{s.LeftWidth:F1} m / {s.LeftStop}");
            DrawInspectorMetric("Right extent / stop", $"{s.RightWidth:F1} m / {s.RightStop}");
            DrawInspectorMetric("Observed left / right", $"{s.LeftObserved:F1} / {s.RightObserved:F1} m");
            DrawInspectorMetric("Full measured extent", $"{s.LeftWidth + s.RightWidth:F1} m");
            HydrologyCaption("Wall/Crest means enclosing-rise evidence. Other stops are open, unresolved or a barrier, not a detected wall. Extent is not a playable width.");

            if (!ReferenceEquals(_sectionPlotOwner, t) || _sectionPlotSlot != slot)
            {
                _sectionPlotPoints = t.GetCrossSectionPoints(slot);
                _sectionPlotOwner = t;
                _sectionPlotSlot = slot;
            }
            var points = _sectionPlotPoints;
            if (points.Length < 2) return;
            var min = double.PositiveInfinity;
            var max = double.NegativeInfinity;
            foreach (var p in points)
            {
                min = Math.Min(min, p.Height);
                max = Math.Max(max, p.Height);
            }
            var lo = -Math.Max(1d, s.LeftObserved);
            var hi = Math.Max(1d, s.RightObserved);
            var range = Math.Max(1d, max - min);
            var rect = GUILayoutUtility.GetRect(_inspectorContentWidth, 170f);
            float X(double d) => (float)(rect.x + rect.width * (d - lo) / (hi - lo));
            Vector3 Point(TerrainElevationTargets.CrossPoint p)
                => new(X(p.Distance), (float)(rect.yMax - rect.height * (p.Height - min) / range), 0f);

            if (Event.current.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(rect, new Color(0.10f, 0.10f, 0.10f, 0.5f));
                var left = X(-s.LeftWidth);
                var right = X(s.RightWidth);
                EditorGUI.DrawRect(new Rect(left, rect.y, right - left, rect.height),
                    new Color(0.45f, 0.62f, 0.36f, 0.20f));
                Handles.BeginGUI();
                try
                {
                    using (new Handles.DrawingScope(new Color(0.82f, 0.82f, 0.82f)))
                        for (var p = 1; p < points.Length; p++)
                            Handles.DrawLine(Point(points[p - 1]), Point(points[p]));
                    void Marker(double d, Color colour)
                    {
                        using (new Handles.DrawingScope(colour))
                            Handles.DrawLine(new Vector3(X(d), rect.y, 0f), new Vector3(X(d), rect.yMax, 0f));
                    }
                    bool Wall(TerrainElevationTargets.SideStop stop) =>
                        stop == TerrainElevationTargets.SideStop.Wall || stop == TerrainElevationTargets.SideStop.Crest;
                    Marker(-s.LeftWidth, Wall(s.LeftStop) ? Color.red : Color.gray);
                    Marker(s.RightWidth, Wall(s.RightStop) ? Color.red : Color.gray);
                    Marker(0d, new Color(0.15f, 0.55f, 0.95f));
                }
                finally { Handles.EndGUI(); }
            }
            HydrologyCaption($"Left {lo:F0} m — axis 0 — right {hi:F0} m; height {min:F1}–{max:F1} m.");
            HydrologyCaption("Grey terrain: observed 32 m land means. Green shading: proposed extent. Blue: actual axis. Red: detected wall shoulder. Grey vertical: unresolved/open extent.");
        }

        private void DrawElevationTargetSample()
        {
            if (!ShowingElevationTargets) return;
            DrawInspectorHeading("Terrain evidence");
            if (_morphologySelection < 0)
            {
                HydrologyCaption(_morphologyView == 8
                    ? "Click a coloured valley axis to inspect its longitudinal profile."
                    : "Click a location on the map to inspect its proposed elevation.");
                return;
            }

            if (_morphologyView == 15)
            {
                var target = _elevationTargets;
                var index = _morphologySelection;
                var cell = target.GetCell(index);
                var form = target.FormAt(index);
                DrawInspectorMetric("Valley form", form.ToString());
                DrawInspectorMetric("Existing mean", $"{cell.Existing:F2} m");
                var station = cell.AxisSlot >= 0 ? cell.AxisSlot : target.FormAxisSlot(index);
                if (target.FormBand(index) > 0 && form != TerrainElevationTargets.ValleyForm.AxisReference)
                    DrawInspectorMetric("Longitudinal band ID", target.FormBand(index).ToString());
                DrawTransverseProfile(target, station);
                return;
            }

            var c = _elevationTargets.GetCell(_morphologySelection);
            DrawInspectorMetric("Candidate surface", c.Kind.ToString());
            var t = _elevationTargets;
            var selected = _morphologySelection;
            var role = t.RoleAt(selected);
            DrawInspectorMetric("Valley form", t.FormAt(selected).ToString());
            var sourceSlot = t.FormAxisSlot(selected);
            if (sourceSlot >= 0)
            {
                var source = t.GetSample(sourceSlot);
                var band = t.GetSample(t.FormBand(selected) - 1);
                DrawInspectorMetric("Associated valley / rank", $"{source.SegmentID} / {_valleys.GetSegment(source.SegmentID).Kind}");
                DrawInspectorMetric("Band anchor / ID", $"{band.Distance:F1} m / {t.FormBand(selected)}");
                DrawInspectorMetric("Internal transition margin", t.IsBandMargin(selected) ? "Yes" : "No");
                var coastCell = t.Coast.GetCell(selected);
                if (t.FormAt(selected) == TerrainElevationTargets.ValleyForm.Coastal)
                    DrawInspectorMetric("Applied coast kind", coastCell.CoastKind == 4 ? "Sheltered" : "Sandy-like");
            }
            DrawInspectorMetric("Terrace role", role.ToString());
            DrawInspectorMetric("Width-supported gentle cell", t.UsableAt(selected) ? "Yes" : "No");
            var id = t.TerraceIDAt(selected);
            if (id > 0)
            {
                var terrace = t.GetTerrace(id);
                DrawInspectorHeading($"Terrace #{id}");
                DrawInspectorMetric("Floor elevation", $"{terrace.Height:F2} m");
                DrawInspectorMetric("Fitted band ID", (terrace.BandAnchorSlot + 1).ToString());
                DrawInspectorMetric("Actual floor extent (X / Z)",
                    $"{(terrace.MaxX - terrace.MinX + 1) * 32} / {(terrace.MaxZ - terrace.MinZ + 1) * 32} m");
                DrawInspectorMetric("Floor / transition area",
                    $"{t.Morphology.AreaFromUnits(terrace.FloorUnits):N4} / {t.Morphology.AreaFromUnits(terrace.TransitionUnits):N4} km²");
                DrawInspectorMetric("Usable area gained", $"{t.Morphology.AreaFromUnits(terrace.GainUnits):N4} km²");
                DrawInspectorMetric("Cut / fill proxy", $"{terrace.Cut:N0} / {terrace.Fill:N0} m³");
            }
            else if (role == TerrainElevationTargets.TerraceRole.Rejected)
                DrawInspectorMetric("Band fit disposition", t.RejectionAt(selected).ToString());
            if (c.Kind != TerrainElevationTargets.Surface.None)
            {
                DrawInspectorMetric("Held by", c.Held == TerrainElevationTargets.Hold.None ? "Not held" : c.Held.ToString());
                DrawInspectorMetric("Local grade before / after", float.IsFinite(c.BeforeGrade) && float.IsFinite(c.AfterGrade)
                    ? $"{100d * c.BeforeGrade:F2}% / {100d * c.AfterGrade:F2}%" : "N/A");
            }
            if (double.IsFinite(c.Target))
            {
                DrawInspectorMetric("Existing mean", $"{c.Existing:F2} m");
                DrawInspectorMetric("Proposed height", $"{c.Target:F2} m");
                var delta = c.Target - c.Existing;
                DrawInspectorMetric("Required change", delta < 0d ? $"Cut {Math.Abs(delta):F2} m"
                    : delta > 0d ? $"Fill {delta:F2} m" : "No change");
                DrawInspectorMetric("Warning", c.Review ? "Exceeds threshold" : "Within threshold");
            }
            else
                HydrologyCaption("This location has no proposed broad surface. Existing land or water is unchanged.");

            if (_morphologyView == 12)
            {
                var excess = _elevationTargets.MaximumSeamExcess(_morphologySelection, out var neighbour,
                    out var jump, out var allowance);
                DrawInspectorHeading("Adjacent surface change");
                if (neighbour < 0) HydrologyCaption("No connected land face to compare.");
                else
                {
                    var next = _elevationTargets.GetCell(neighbour);
                    var b = _morphology.GetCell(neighbour);
                    DrawInspectorMetric("Neighbour centroid", $"{b.LandX:F1}, {b.LandZ:F1} m");
                    DrawInspectorMetric("Neighbour surface / height", double.IsFinite(next.Target)
                        ? $"{next.Kind} / {next.Target:F2} m" : $"Unchanged / {next.Existing:F2} m");
                    DrawInspectorMetric("Absolute height jump", $"{jump:F2} m");
                    DrawInspectorMetric("Allowed transition / original jump", $"{allowance:F2} m");
                    DrawInspectorMetric("Excess", $"{excess:F2} m");
                }
            }

            var slot = _morphologyView == 8 ? _targetProfileSelection : c.AxisSlot >= 0 ? c.AxisSlot : sourceSlot;
            if (slot < 0)
            {
                if (_morphologyView == 8)
                    HydrologyCaption("No visible valley line selected. Click directly on a coloured line.");
                return;
            }
            var sample = _elevationTargets.GetSample(slot);
            var profile = _elevationTargets.GetProfile(sample.SegmentID);
            var segment = _valleys.GetSegment(sample.SegmentID);
            if (_morphologyView != 8 && c.AxisSlot < 0) DrawInspectorHeading("Associated valley reference");
            DrawInspectorHeading("Longitudinal profile");
            DrawInspectorMetric("Valley / sample", $"{sample.SegmentID} / {sample.Offset + 1} of {segment.Count}");
            DrawInspectorMetric("Distance from reach start", $"{sample.Distance:F1} m");
            DrawInspectorMetric("Axis existing / unchanged reference", $"{sample.Existing:F2} / {sample.Target:F2} m");
            DrawInspectorMetric("Axis signed cut / fill", $"{sample.Target - sample.Existing:+0.00;-0.00;0.00} m");
            DrawInspectorMetric("Downstream / reference", $"{segment.DownstreamID} / {profile.EndAnchor}");
            DrawInspectorMetric("Reference elevation", $"{profile.EndHeight:F2} m");
            DrawInspectorMetric("Largest axis change", $"{profile.MaxChange:F2} m");
            DrawElevationProfilePlot(segment, profile, sample.Offset);
            HydrologyCaption("Original canonical heights only; fitting suspended.");
        }

        private void DrawElevationProfilePlot(ValleyNetwork.Segment segment,
            TerrainElevationTargets.Profile profile, int selectedOffset)
        {
            var rect = GUILayoutUtility.GetRect(_inspectorContentWidth, 150f);
            var lo = profile.MinHeight;
            var range = Math.Max(1d, profile.MaxHeight - lo);
            var span = Math.Max(1d, segment.LengthMetres);
            Vector3 Point(double distance, double height)
                => new((float)(rect.x + rect.width * Math.Clamp(distance / span, 0d, 1d)),
                    (float)(rect.yMax - rect.height * Math.Clamp((height - lo) / range, 0d, 1d)), 0f);

            if (Event.current.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(rect, new Color(0.10f,0.10f,0.10f,0.5f));
                Handles.BeginGUI();
                try
                {
                    var count = Math.Min(128, segment.Count);
                    var previous = _elevationTargets.GetSample(segment.First);
                    for (var i = 1; i < count; i++)
                    {
                        var offset = (int)((long)i * (segment.Count - 1) / (count - 1));
                        var next = _elevationTargets.GetSample(segment.First + offset);
                        using (new Handles.DrawingScope(new Color(0.78f,0.78f,0.78f)))
                            Handles.DrawLine(Point(previous.Distance, previous.Existing), Point(next.Distance, next.Existing));
                        using (new Handles.DrawingScope(new Color(0.36f,0.8f,0.94f)))
                            Handles.DrawLine(Point(previous.Distance, previous.Target), Point(next.Distance, next.Target));
                        previous = next;
                    }
                    if (segment.DownstreamID > 0)
                    {
                        using (new Handles.DrawingScope(new Color(0.78f,0.78f,0.78f)))
                            Handles.DrawLine(Point(previous.Distance, previous.Existing), Point(segment.LengthMetres, profile.EndExisting));
                        using (new Handles.DrawingScope(new Color(0.36f,0.8f,0.94f)))
                            Handles.DrawLine(Point(previous.Distance, previous.Target), Point(segment.LengthMetres, profile.EndHeight));
                    }
                    var selected = _elevationTargets.GetSample(segment.First + selectedOffset);
                    using (new Handles.DrawingScope(Color.white))
                        Handles.DrawSolidDisc(Point(selected.Distance, selected.Target), Vector3.forward, 3f);
                }
                finally { Handles.EndGUI(); }
            }
            HydrologyCaption($"Grey existing; blue unchanged reference. {lo:F1}–{profile.MaxHeight:F1} m; reach {segment.LengthMetres:F0} m.");
            HydrologyCaption("Left: upstream reach start. Right: downstream junction or outlet.");
        }

        private void DrawClearTargetSelection()
        {
            if (_morphologySelection < 0 && _targetProfileSelection < 0) return;
            if (HydrologyButton("Clear selection"))
            {
                _morphologySelection = -1;
                _targetProfileSelection = -1;
                Repaint();
            }
        }

        private void DrawElevationTargetDiagnostics()
        {
            DrawInspectorHeading("Valley form diagnostics");
            if (_elevationTargets == null)
            {
                HydrologyCaption("Analyse valley form in Setup first.");
                return;
            }
            var t = _elevationTargets;
            DrawInspectorMetric("State", ElevationTargetsCurrent ? "Current" : "Stale");
            DrawTerraceSummary(t);
            DrawInspectorMetric("Elapsed / retained", $"{t.Seconds:F2} s / {t.ResultBytes / (1024d * 1024d):N1} MiB");
            HydrologyCaption("No numerical fit executed.");
        }
    }
}
