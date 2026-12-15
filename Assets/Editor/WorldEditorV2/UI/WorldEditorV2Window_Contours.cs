using System;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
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
            DrawContourViewButton("All contours", "Watershed, valley walls and valley floor", 8, width);
            DrawContourViewButton("Watershed boundaries", "Drainage divides; bright where crest-supported", 9, width);
            DrawContourViewButton("Valley wall slopes", "Observed lower break of rising hillside", 10, width);
            DrawContourViewButton("Valley floor / river", "Unweighted major and minor channel paths", 11, width);
        }

        private void ReleaseTerrainContours()
        {
            DestroyDrainageViews(_contourViews);
            _contourViews = null;
            _terrainContours = null;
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
            var bytes = _terrainContours?.ResultBytes ?? 0L;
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
                        || !ReferenceEquals(features, _featureDocument)
                        || !ReferenceEquals(overrides, _treatmentOverrides)
                        || EditorApplication.isPlayingOrWillChangePlaymode) return;
                    var admission = ContourAdmissionError();
                    if (admission != null) throw new InvalidOperationException(admission);
                    features.EnsureUnchangedForTreatment();
                    overrides.EnsureUnchanged();
                    var result = TerrainContours.Build(morphology, coast, network, out var pixels);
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
            HydrologyCaption("Three independent line families on original terrain. All land is considered; no terraces or target elevations are calculated.");
            DrawInspectorMetric("Supplementary drainage threshold", $"{TerrainContours.MIN_CHANNEL_AREA:F2} km²");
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
        }

        private void DrawContourLegend()
        {
            DrawInspectorHeading("Terrain contours");
            if (_morphologyView == 8 || _morphologyView == 9)
            {
                DrawSidebarMarker(TerrainContours.RIDGE, "Watershed ridge — crest supported", _inspectorContentWidth);
                DrawSidebarMarker(TerrainContours.DIVIDE, "Analytical divide — crest unconfirmed", _inspectorContentWidth);
            }
            if (_morphologyView == 8 || _morphologyView == 10)
                DrawSidebarMarker(TerrainContours.WALL, "Valley wall — lower slope break", _inspectorContentWidth);
            if (_morphologyView == 8 || _morphologyView == 11)
            {
                DrawSidebarMarker(TerrainContours.FLOOR, "Major valley floor / river reference", _inspectorContentWidth);
                DrawSidebarMarker(TerrainContours.TRIBUTARY, "Smaller tributary reference", _inspectorContentWidth);
            }
            if (_morphologyView == 8)
                DrawSidebarMarker(TerrainContours.COINCIDENT, "Divide / wall preview overlap", _inspectorContentWidth);
            HydrologyCaption("Purple divides and orange slope breaks are independent. Blue channels are terrain-driven, not actual water. Original terrain unchanged.");
        }

        private void DrawContourSummary(TerrainContours t)
        {
            double Area(long units) => t.Morphology.AreaFromUnits(units);
            double Percent(long a, long b) => b > 0 ? 100d * a / b : 0d;
            DrawInspectorMetric("All terrestrial area", $"{Area(t.LandUnits):N3} km²");
            DrawInspectorMetric("Channel / terminal reference", $"{Area(t.ChannelReferenceUnits):N3} / {Area(t.TerminalReferenceUnits):N3} km²");
            DrawInspectorMetric("Unresolved coarse evidence", $"{Area(t.UnresolvedUnits):N3} km²");
            DrawInspectorMetric("Negative relative elevation", $"{Area(t.NegativeRelativeUnits):N3} km²");
            DrawInspectorMetric("Channel reaches", t.ReachCount.ToString("N0"));
            DrawInspectorMetric("Major / minor channel nodes", $"{t.NativeMajorNodes:N0} / {t.NativeMinorNodes:N0}");
            DrawInspectorMetric("Watershed faces", t.DivideFaces.ToString("N0"));
            DrawInspectorMetric("Crest-supported faces", $"{t.RidgeFaces:N0} ({Percent(t.RidgeFaces, t.DivideFaces):F1}%)");
            DrawInspectorMetric("Junction cuts excluded", t.JunctionCuts.ToString("N0"));
            DrawInspectorMetric("Valley wall faces", t.WallFaces.ToString("N0"));
            DrawInspectorMetric("Exact divide / wall coincidence", $"{t.CoincidentFaces:N0} ({Percent(t.CoincidentFaces, t.WallFaces):F1}%)");
            DrawInspectorMetric("Wall near supported ridge", $"{t.WallNearRidgeFaces:N0} ({Percent(t.WallNearRidgeFaces, t.WallFaces):F1}%)");
            DrawInspectorMetric("Preview overlap pixels", t.CombinedOverlapPixels.ToString("N0"));
            HydrologyCaption("Counts are shared 32 m faces, not surveyed contour length. No terrace calculation.");
        }

        private void DrawContourReview()
        {
            DrawInspectorHeading("Contour review");
            DrawContourSummary(_terrainContours);
            DrawInspectorHeading("How to review");
            HydrologyCaption("Inspect the three layers independently, then together. The watershed ridge generally lies above and outside the orange lower slope break; blue follows the valley bottom.");
            HydrologyCaption("Open plains or unresolved terrain may lack wall evidence; this is not lost land. Compare samples with existing morphology and contributing-area maps.");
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
            var b = t.Morphology.GetCell(i);
            DrawInspectorMetric("Landform", t.Coast.GetCell(i).Kind.ToString());
            DrawInspectorMetric("Original land mean", float.IsFinite(b.MeanHeight) ? $"{b.MeanHeight:F2} m" : "Unavailable");
            DrawInspectorMetric("Original slope", float.IsFinite(b.SlopeDegrees) ? $"{b.SlopeDegrees:F1}°" : "Unavailable");
            DrawInspectorMetric("Drainage partition", t.WatershedAt(i) == 0 ? "Unresolved" : t.WatershedAt(i).ToString());
            var native = t.ReferenceAt(i);
            if (native >= 0)
            {
                var g = t.Morphology.Input.Grid;
                DrawInspectorMetric("Downstream reference",
                    $"{g.MinX + native % g.Width * (double)g.Spacing:F0}, {g.MinZ + native / g.Width * (double)g.Spacing:F0} m");
            }
            else DrawInspectorMetric("Downstream reference", "None");
            var relative = t.RelativeAt(i);
            DrawInspectorMetric("Relative original height", float.IsFinite(relative) ? $"{relative:F2} m" : "Unresolved");
            DrawInspectorMetric("Floor line", t.IsPrimaryFloor(i) ? "Major" : t.IsTributaryFloor(i) ? "Tributary" : "None");
            DrawInspectorMetric("Near-bottom support", t.HasLowSupport(i) ? "Yes" : "No");
            DrawInspectorMetric("Watershed faces", ContourFaces(t.DivideAt(i)));
            DrawInspectorMetric("Crest-supported faces", ContourFaces(t.RidgeAt(i)));
            DrawInspectorMetric("Valley wall faces", ContourFaces(t.WallAt(i)));
            DrawInspectorMetric("Coincident faces", ContourFaces((byte)(t.DivideAt(i) & t.WallAt(i))));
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
        }
    }
}
