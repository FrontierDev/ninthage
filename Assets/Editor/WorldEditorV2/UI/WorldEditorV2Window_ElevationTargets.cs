using System;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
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
            var half = Mathf.Max(1f, (width - 4f) * 0.5f);
            using (new EditorGUILayout.HorizontalScope(GUILayout.Width(width)))
            {
                DrawTargetViewButton("Elevations", "Absolute proposed land elevation in metres", 9, half);
                DrawTargetViewButton("Cut / fill", "Signed height change: orange excavation, purple filling", 10, half);
            }
            using (new EditorGUILayout.HorizontalScope(GUILayout.Width(width)))
            {
                DrawTargetViewButton("Profiles", "Click a valley axis to view its existing and proposed longitudinal elevation", 8, half);
                DrawTargetViewButton("Review limits", "Areas exceeding the earthworks review threshold", 11, half);
            }
            using (new EditorGUILayout.HorizontalScope(GUILayout.Width(width)))
            {
                DrawTargetViewButton("Transition limits", "Height jump beyond allowed transition or original relief", 12, half);
                DrawTargetViewButton("Local grades", "Maximum proposed connected cardinal slope at 32 m", 13, half);
            }
            using (new EditorGUILayout.HorizontalScope(GUILayout.Width(width)))
            {
                DrawTargetViewButton("Valley form", "Axis-led valley envelope, terrain shelves and transverse bands", 15, half);
                DrawTargetViewButton("Terrace fit", "Feasible irregular fitted bands and actual transition edits", 14, half);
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
            DrawInspectorHeading("Target elevations");
            DrawInspectorMetric("State", _elevationTargets == null ? "Not built"
                : ElevationTargetsCurrent ? "Current" : "Stale");
            HydrologyCaption("Read-only terrain proposal. Recalculate to apply these settings.");
            _targetGradePercent = MorphologyField("Maximum gentle grade (%)", _targetGradePercent, 0.5d, 4d);
            HydrologyCaption("Measures actual gentle interiors. Only feasible local bands may receive a horizontal fit; shape follows existing relief.");
            _targetWidthCells = Mathf.RoundToInt((float)(MorphologyField("Minimum usable width (m)",
                _targetWidthCells * 32d, 64d, 256d) / 32d));
            _targetSpanCells = Mathf.RoundToInt((float)(MorphologyField("Maximum along-valley band length (m)",
                _targetSpanCells * 32d, 256d, 1024d) / 32d));
            _targetSpanCells = Math.Clamp(_targetSpanCells, 8, 32);
            HydrologyCaption($"Width {_targetWidthCells * 32} m is a usability test, not footprint geometry. Bands follow valley reaches and relief, at most {_targetSpanCells * 32} m along the axis. Lateral extent follows connected terrain.");
            _targetTransitionPercent = MorphologyField("Transition grade (%)", _targetTransitionPercent, 10d, 45d);
            HydrologyCaption($"{Math.Atan(_targetTransitionPercent / 100d) * 180d / Math.PI:F1}°; existing steeper faces cannot steepen. Up to 128 m of connected internal band margin may be used, not a ring around every floor.");
            _targetChangeLimit = MorphologyField("Maximum cut or fill (m)", _targetChangeLimit, 5d, 60d);
            HydrologyCaption("Hard mean-height change limit. Natural usable land, shorelines and terminals are held.");
            _targetReviewLimit = MorphologyField("Flag cut or fill greater than (m)", _targetReviewLimit, 5d, 100d);
            HydrologyCaption("Warning only; independent of fitting and cut/fill colour scale.");
            if (_targetReviewLimit >= _targetChangeLimit)
                HydrologyCaption("Warning at or above the change cap cannot demonstrate success. Review actual usable gain.");

            if (_elevationTargets != null && !ElevationTargetsCurrent
                && ReferenceEquals(_elevationTargets.Morphology, _morphology)
                && ReferenceEquals(_elevationTargets.Coast, _coastalMorphology)
                && ReferenceEquals(_elevationTargets.Network, _valleys))
            {
                DrawInspectorMetric("Applied width / band length", $"{_elevationTargets.Applied.WidthCells * 32} / {_elevationTargets.Applied.SpanCells * 32} m");
                DrawInspectorMetric("Applied gentle / transition grade", $"{_elevationTargets.Applied.GradePercent:F2}% / {_elevationTargets.Applied.TransitionPercent:F1}%");
                DrawInspectorMetric("Applied cap / warning", $"{_elevationTargets.Applied.ChangeLimit:F0} / {_elevationTargets.Applied.ReviewLimit:F0} m");
                if (HydrologyButton("Use applied target settings"))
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
                if (HydrologyButton(_elevationTargets == null ? "Propose valley form and fit" : "Recalculate valley form and fit"))
                    QueueElevationTargets();

            if (ElevationTargetsCurrent && HydrologyButton("Review cut / fill"))
            {
                _showMorphology = true;
                _showValleys = false;
                _runoffView = -1;
                _conditioningView = -1;
                _showTreatmentMap = false;
                _morphologyView = 10;
                _targetProfileSelection = -1;
                _hydrologyControlPage = 1;
                ResetInspectorScroll();
            }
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
                        ? "Original canonical height + accepted terrace/transition correction (zero elsewhere); not a solved river grade."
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
                    DrawInspectorHeading("Proposed local grade");
                    DrawSidebarMarker(TerrainElevationTargets.GRADE_GOAL, $"At or below {t.Applied.GradePercent:F2}% goal", _inspectorContentWidth);
                    DrawSidebarMarker(TerrainElevationTargets.GRADE_MODERATE, "10% grade", _inspectorContentWidth);
                    DrawSidebarMarker(TerrainElevationTargets.GRADE_STEEP, "25% grade or steeper", _inspectorContentWidth);
                    DrawSidebarMarker(TerrainElevationTargets.GRADE_UNKNOWN, "No comparable land face", _inspectorContentWidth);
                    HydrologyCaption("Maximum connected cardinal centroid gradient at 32 m, including unmodified neighbours. Not a native-resolution slope or final playable-area mask. Green grade alone is not a usable terrace: full-land width support is also required.");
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
                    DrawInspectorHeading("Valley form — geographical proposal");
                    DrawSidebarMarker(TerrainElevationTargets.FORM_AXIS, "Existing valley axis", _inspectorContentWidth);
                    DrawSidebarMarker(TerrainElevationTargets.FORM_OUTLINE, "Enclosing valley boundary", _inspectorContentWidth);
                    DrawSidebarMarker(TerrainElevationTargets.FORM_BAND, "Transverse / branching band boundary", _inspectorContentWidth);
                    DrawSidebarMarker(TerrainElevationTargets.FORM_MARGIN, "Internal transition allowance", _inspectorContentWidth);
                    DrawSidebarMarker(TerrainElevationTargets.FORM_FLOOR, "Valley lowland", _inspectorContentWidth);
                    DrawSidebarMarker(TerrainElevationTargets.FORM_SHELF, "Elevated valley shelf", _inspectorContentWidth);
                    DrawSidebarMarker(TerrainElevationTargets.FORM_SIDE, "Lower valley side (context only)", _inspectorContentWidth);
                    DrawSidebarMarker(TerrainElevationTargets.FORM_COAST, "Applied coastal continuation", _inspectorContentWidth);
                    HydrologyCaption("Shape follows axis connectivity and original terrain evidence, not square seeds or fixed valley widths. Blue lines without an envelope are unsupported here. Switch to Terrace fit to inspect feasible numerical changes.");
                    break;
            }
            HydrologyCaption("Read-only proposal — no terrain has been modified.");
        }

        private void DrawTerraceSummary(TerrainElevationTargets t)
        {
            double Area(long units) => t.Morphology.AreaFromUnits(units);
            string Height(double value) => double.IsFinite(value) ? $"{value:F2} m" : "N/A";
            var gain = t.UsableAfterUnits - t.UsableBeforeUnits;
            DrawInspectorMetric("Valley envelope", $"{Area(t.EnvelopeUnits):N3} km²");
            DrawInspectorMetric("Main floor / shelves", $"{Area(t.EnvelopeFloorUnits):N3} / {Area(t.EnvelopeShelfUnits):N3} km²");
            DrawInspectorMetric("Lower sides / coast", $"{Area(t.EnvelopeSideUnits):N3} / {Area(t.EnvelopeCoastalUnits):N3} km²");
            DrawInspectorMetric("Admitted but unclaimed land", $"{Area(t.UnclaimedFormUnits):N3} km²");
            DrawInspectorMetric("Axis cells claimed / unsupported", $"{t.ClaimedAxisCells:N0} / {t.UnclaimedAxisCells:N0}");
            DrawInspectorMetric("Longitudinal bands", t.BandCount.ToString("N0"));
            DrawInspectorMetric("Internal margin area", $"{Area(t.MarginUnits):N3} km²");
            DrawInspectorMetric("Editable band components", t.BandComponents.ToString("N0"));
            DrawInspectorMetric("Deferred small / workspace limit", $"{t.DeferredSmall:N0} / {t.DeferredLarge:N0}");
            DrawInspectorMetric("Attempted fits", t.AttemptedBands.ToString("N0"));
            DrawInspectorMetric("Minimum usable width", $"{t.Applied.WidthCells * 32} m");
            DrawInspectorMetric("Gentle / transition grade", $"{t.Applied.GradePercent:F2}% / {t.Applied.TransitionPercent:F1}%");
            DrawInspectorMetric("Accepted / rejected fits", $"{t.TerraceCount:N0} / {t.RejectedBands:N0}");
            DrawInspectorMetric("Usable area before / after", $"{Area(t.UsableBeforeUnits):N3} / {Area(t.UsableAfterUnits):N3} km²");
            DrawInspectorMetric("Net usable area gained", $"{Area(gain):+0.000;-0.000;0.000} km²");
            DrawInspectorMetric("Usable regions before / after", $"{t.UsableBeforeComponents:N0} / {t.UsableAfterComponents:N0}");
            DrawInspectorMetric("Largest usable region before / after", $"{Area(t.LargestBeforeUnits):N3} / {Area(t.LargestAfterUnits):N3} km²");
            string Mean(long units, int count) => count > 0 ? (Area(units) / count).ToString("N4") : "N/A";
            DrawInspectorMetric("Mean usable region before / after",
                $"{Mean(t.UsableBeforeUnits, t.UsableBeforeComponents)} / {Mean(t.UsableAfterUnits, t.UsableAfterComponents)} km²");
            DrawInspectorMetric("Fitted floor / edited transition area", $"{Area(t.FloorUnits):N3} / {Area(t.TransitionUnits):N3} km²");
            DrawInspectorMetric("Mean new floor area", $"{Mean(t.FloorUnits, t.TerraceCount)} km²");
            DrawInspectorMetric("Earthworks per usable km² gained", gain > 0
                ? $"{(t.CutVolumeProxy + t.FillVolumeProxy) / Area(gain):N0} m³/km²" : "N/A");
            DrawInspectorMetric("Candidate / held area", $"{Area(t.CandidateUnits):N3} / {Area(t.HeldUnits):N3} km²");
            DrawInspectorMetric("Modified area (> 1 mm)", $"{Area(t.ModifiedUnits):N3} km²");
            DrawInspectorMetric("At grade goal before / after", $"{Area(t.GentleBeforeUnits):N3} / {Area(t.GentleAfterUnits):N3} km²");
            DrawInspectorMetric("Transition constraint excess > 0.01 m", $"{Area(t.NewExcessUnits):N3} km²");
            DrawInspectorMetric("Largest change", $"{t.MaxAbsChange:F2} m");
            DrawInspectorMetric("Minimum surface / axis", $"{Height(t.MinSurface)} / {Height(t.MinAxis)}");
            DrawInspectorMetric("Below sea land before / after", $"{Area(t.BelowSeaBeforeUnits):N3} / {Area(t.BelowSeaAfterUnits):N3} km²");
            DrawInspectorMetric("Below sea axis before / after", $"{t.AxisBelowSeaBefore:N0} / {t.AxisBelowSeaAfter:N0}");
            DrawInspectorMetric("Axis uphill edges before / after", $"{t.UphillBefore:N0} / {t.UphillAfter:N0}");
            DrawInspectorMetric("Axis over-goal edges before / after", $"{t.OverGradeBefore:N0} / {t.OverGradeAfter:N0}");
            HydrologyCaption("Usable area is a coarse full-land width/grade proxy. Region count can fall when useful regions join.");
            if (t.TerraceCount == 0) HydrologyCaption("No feasible band fit with positive usable gain; geometry is available independently, elevations remain unchanged.");
        }

        private void DrawElevationTargetReview()
        {
            var t = _elevationTargets;
            DrawInspectorHeading("Proposal summary");
            DrawTerraceSummary(t);
            DrawInspectorMetric("Applied warning", $"{t.Applied.ReviewLimit:F0} m");
            DrawInspectorMetric("Area exceeding warning", t.CandidateUnits > 0
                ? $"{t.Morphology.AreaFromUnits(t.ReviewUnits):N3} km² ({t.ReviewUnits / (double)t.CandidateUnits:P1})"
                : "N/A — no proposed land");
            DrawInspectorMetric("Axis samples exceeding warning", t.ReviewAxisSamples.ToString("N0"));
            DrawInspectorMetric("Cut volume proxy", $"{t.CutVolumeProxy:N0} m³");
            DrawInspectorMetric("Fill volume proxy", $"{t.FillVolumeProxy:N0} m³");
            HydrologyCaption("Volume estimates use 32 m land mean differences and actual land fraction; not surveyed or final excavation volumes.");
            DrawInspectorHeading("How to review");
            HydrologyCaption("Valley form: inspect the enclosing shape and cross-valley bands before judging elevation changes.");
            HydrologyCaption("Terrace fit: inspect accepted and deferred/rejected components.");
            HydrologyCaption("Local grades: inspect actual gentle interiors.");
            HydrologyCaption("Cut / fill and Transition limits: inspect changes and constraint violations.");
            HydrologyCaption("Profiles: inspect original relief and terrace corrections.");
            if (HydrologyButton("Edit target settings"))
            {
                _hydrologySetupGroup = SETUP_TARGETS;
                _hydrologyControlPage = 0;
                ResetInspectorScroll();
            }
        }

        private void DrawElevationTargetSample()
        {
            if (!ShowingElevationTargets) return;
            DrawInspectorHeading("Elevation proposal");
            if (_morphologySelection < 0)
            {
                HydrologyCaption(_morphologyView == 8
                    ? "Click a coloured valley axis to inspect its longitudinal profile."
                    : "Click a location on the map to inspect its proposed elevation.");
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
            DrawInspectorMetric("Axis existing / target", $"{sample.Existing:F2} / {sample.Target:F2} m");
            DrawInspectorMetric("Axis signed cut / fill", $"{sample.Target - sample.Existing:+0.00;-0.00;0.00} m");
            DrawInspectorMetric("Downstream / reference", $"{segment.DownstreamID} / {profile.EndAnchor}");
            DrawInspectorMetric("Reference elevation", $"{profile.EndHeight:F2} m");
            DrawInspectorMetric("Largest axis change", $"{profile.MaxChange:F2} m");
            DrawElevationProfilePlot(segment, profile, sample.Offset);
            HydrologyCaption("Original canonical height + accepted terrace/transition correction; not a river-grade guarantee.");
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
            HydrologyCaption($"Grey existing; blue target. {lo:F1}–{profile.MaxHeight:F1} m; reach {segment.LengthMetres:F0} m.");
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
            DrawInspectorHeading("Target elevation diagnostics");
            if (_elevationTargets == null)
            {
                HydrologyCaption("Propose target elevations in Setup first.");
                return;
            }
            var t = _elevationTargets;
            DrawInspectorMetric("State", ElevationTargetsCurrent ? "Current" : "Stale");
            DrawTerraceSummary(t);
            DrawInspectorMetric("Applied warning", $"{t.Applied.ReviewLimit:F1} m");
            for (var i = 1; i <= (int)TerrainElevationTargets.Surface.ElevatedBench; i++)
            {
                var kind = (TerrainElevationTargets.Surface)i;
                DrawInspectorMetric(kind.ToString(), $"{t.Morphology.AreaFromUnits(t.AreaUnits(kind)):N3} km²");
            }
            DrawInspectorMetric("Candidate / review area",
                $"{t.Morphology.AreaFromUnits(t.CandidateUnits):N3} / {t.Morphology.AreaFromUnits(t.ReviewUnits):N3} km²");
            DrawInspectorMetric("Axis samples exceeding limit", t.ReviewAxisSamples.ToString("N0"));
            DrawInspectorMetric("Cut / fill volume proxy", $"{t.CutVolumeProxy:N0} / {t.FillVolumeProxy:N0} m³");
            DrawInspectorMetric("Elapsed / retained", $"{t.Seconds:F2} s / {t.ResultBytes / (1024d * 1024d):N1} MiB");
            HydrologyCaption("Volume is 32 m land mean difference × actual land area, not final earthworks.");
        }
    }
}
