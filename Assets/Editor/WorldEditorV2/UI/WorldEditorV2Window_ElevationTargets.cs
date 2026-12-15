using System;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
        private static readonly string[] ELEVATION_TARGET_VIEWS =
        {
            "Valley longitudinal profiles", "Candidate surface elevations",
            "Proposed cut / fill", "Earthworks review"
        };
        private TerrainElevationTargets _elevationTargets;
        private Texture2D[] _elevationTargetViews;
        private double _targetGradePercent = TerrainElevationTargets.DEFAULT_GRADE_PERCENT;
        private double _targetReviewLimit = TerrainElevationTargets.DEFAULT_REVIEW_LIMIT;
        private string _elevationTargetError;
        private bool _showElevationTargetDiagnostics;
        private int _targetProfileSelection = -1;

        private TerrainElevationTargets.Settings TargetDraft => new(_targetGradePercent, _targetReviewLimit);
        private bool ElevationTargetsCurrent => CoastalMorphologyCurrent && ValleysCurrent
            && _elevationTargets != null
            && ReferenceEquals(_elevationTargets.Morphology, _morphology)
            && ReferenceEquals(_elevationTargets.Coast, _coastalMorphology)
            && ReferenceEquals(_elevationTargets.Network, _valleys)
            && _elevationTargets.Applied.Equals(TargetDraft);
        private bool ShowingElevationTargets => ElevationTargetsCurrent && _morphologyView >= 8;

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
                    _morphologyView = 9;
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
            DrawInspectorMetric("State", _elevationTargets == null ? "Not built" : ElevationTargetsCurrent ? "Current" : "Stale");
            HydrologyCaption("Read-only proposal; no terrain changes. Target grade is separate from morphology slope thresholds.");
            _targetGradePercent = MorphologyField("Maximum axis / regional grade (%)", _targetGradePercent, 0.5d, 4d);
            _targetReviewLimit = MorphologyField("Earthworks review limit (m)", _targetReviewLimit, 5d, 100d);
            if (_elevationTargets != null && !ElevationTargetsCurrent
                && ReferenceEquals(_elevationTargets.Morphology, _morphology)
                && ReferenceEquals(_elevationTargets.Coast, _coastalMorphology)
                && ReferenceEquals(_elevationTargets.Network, _valleys)
                && HydrologyButton("Use applied target settings"))
            {
                _targetGradePercent = _elevationTargets.Applied.GradePercent;
                _targetReviewLimit = _elevationTargets.Applied.ReviewLimit;
            }
            var error = ElevationTargetAdmissionError();
            if (error != null) HydrologyCaption(error);
            else DrawInspectorMetric("Estimated additional work",
                $"{TerrainElevationTargets.EstimatedWorkingBytes(_morphology, _valleys) / (1024d * 1024d * 1024d):F2} GiB");
            if (!string.IsNullOrEmpty(_elevationTargetError))
                EditorGUILayout.HelpBox(_elevationTargetError, MessageType.Warning);
            using (new EditorGUI.DisabledScope(IsBusy || error != null || EditorApplication.isPlayingOrWillChangePlaymode))
                if (HydrologyButton(_elevationTargets == null ? "Propose target elevations" : "Recalculate target elevations"))
                    QueueElevationTargets();
        }

        private void DrawElevationTargetLegend()
        {
            var t = _elevationTargets;
            HydrologyCaption("Proposed elevations only. Boundaries are not blended.");
            if (_morphologyView <= 9)
            {
                DrawSidebarMarker(new Color32(62,147,177,235), $"Low {t.MinTarget:F1} m", _inspectorContentWidth);
                DrawSidebarMarker(new Color32(190,213,144,235), $"Mid {(t.MinTarget + t.MaxTarget) * 0.5d:F1} m", _inspectorContentWidth);
                DrawSidebarMarker(new Color32(171,101,70,235), $"High {t.MaxTarget:F1} m", _inspectorContentWidth);
                HydrologyCaption(_morphologyView == 8 ? "Reference axis only; click a line to inspect."
                    : "Transparent land has no proposed broad surface.");
            }
            else if (_morphologyView == 10)
            {
                DrawSidebarMarker(new Color32(202,80,53,235), $"Cut ≥ {t.Applied.ReviewLimit:F0} m", _inspectorContentWidth);
                DrawSidebarMarker(new Color32(216,216,200,190), "No change", _inspectorContentWidth);
                DrawSidebarMarker(new Color32(50,133,216,235), $"Fill ≥ {t.Applied.ReviewLimit:F0} m", _inspectorContentWidth);
            }
            else
            {
                DrawSidebarMarker(new Color32(211,57,153,235), "Exceeds review limit", _inspectorContentWidth);
                DrawSidebarMarker(new Color32(89,169,116,165), "Within limit (not approval)", _inspectorContentWidth);
            }
        }

        private void DrawElevationTargetSample()
        {
            if (!ShowingElevationTargets || _morphologySelection < 0) return;
            var c = _elevationTargets.GetCell(_morphologySelection);
            DrawInspectorHeading("Elevation proposal");
            DrawInspectorMetric("Candidate surface", c.Kind.ToString());
            if (double.IsFinite(c.Target))
            {
                DrawInspectorMetric("Existing mean / target", $"{c.Existing:F2} / {c.Target:F2} m");
                DrawInspectorMetric("Signed cut / fill", $"{c.Target - c.Existing:+0.00;-0.00;0.00} m");
                DrawInspectorMetric("Review limit", c.Review ? "Exceeded" : "Within limit");
            }
            var slot = _morphologyView == 8 ? _targetProfileSelection : c.SourceSlot >= 0 ? c.SourceSlot : c.AxisSlot;
            if (slot < 0) return;
            var sample = _elevationTargets.GetSample(slot);
            var profile = _elevationTargets.GetProfile(sample.SegmentID);
            var segment = _valleys.GetSegment(sample.SegmentID);
            DrawInspectorHeading("Longitudinal profile");
            DrawInspectorMetric("Valley / sample", $"{sample.SegmentID} / {sample.Offset + 1} of {segment.Count}");
            DrawInspectorMetric("Distance from reach start", $"{sample.Distance:F1} m");
            DrawInspectorMetric("Axis existing / target", $"{sample.Existing:F2} / {sample.Target:F2} m");
            DrawInspectorMetric("Axis signed cut / fill", $"{sample.Target - sample.Existing:+0.00;-0.00;0.00} m");
            DrawInspectorMetric("Downstream / anchor", $"{segment.DownstreamID} / {profile.EndAnchor}");
            DrawInspectorMetric("Anchor elevation", $"{profile.EndHeight:F2} m");
            DrawInspectorMetric("Largest axis change", $"{profile.MaxChange:F2} m");
            DrawElevationProfilePlot(segment, profile, sample.Offset);
        }

        private void DrawElevationProfilePlot(ValleyNetwork.Segment segment,
            TerrainElevationTargets.Profile profile, int selectedOffset)
        {
            var rect = GUILayoutUtility.GetRect(_inspectorContentWidth, 100f);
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
        }

        private void DrawElevationTargetDiagnostics()
        {
            _showElevationTargetDiagnostics = EditorGUILayout.Foldout(
                _showElevationTargetDiagnostics, "Target elevations", true);
            if (!_showElevationTargetDiagnostics) return;
            if (_elevationTargets == null)
            {
                HydrologyCaption("Propose target elevations in Setup first.");
                return;
            }
            var t = _elevationTargets;
            DrawInspectorMetric("State", ElevationTargetsCurrent ? "Current" : "Stale");
            DrawInspectorMetric("Grade / review limit", $"{t.Applied.GradePercent:F2}% / {t.Applied.ReviewLimit:F1} m");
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
