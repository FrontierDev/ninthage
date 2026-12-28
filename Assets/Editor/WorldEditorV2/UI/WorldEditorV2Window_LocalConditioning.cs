using System;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
        private static readonly string[] CONDITIONING_MAPS = { "Conditioned elevation", "Elevation change",
            "After: contributing area", "After: depression fill depth", "After: flow direction",
            "After: outlet catchments", "After: filled depression IDs" };
        private LocalConditionedFields _localConditioning;
        private Texture2D[] _conditioningViews;
        private bool _conditioningPending, _showConditioningControls, _showConditioningDiagnostics;
        private string _conditioningError;
        private int _conditioningView = -1;
        private int _conditioningSample = -1;
        private float _conditionedHeight, _originalHeight;
        private DrainageFields.Sample _beforeConditioningSample, _afterConditioningSample;

        private bool ConditioningCurrent => TreatmentCurrent && _localConditioning != null
            && ReferenceEquals(_localConditioning.Input, _treatmentPlan);
        private bool ShowingConditionedMap => _conditioningViews != null
            && _conditioningView >= 0 && _conditioningView < _conditioningViews.Length;

        private void ReleaseLocalConditioning()
        {
            ReleaseMorphology();
            ReleaseValleys();
            ReleaseRunoff();
            DestroyDrainageViews(_conditioningViews);
            _conditioningViews = null;
            _localConditioning?.Dispose();
            _localConditioning = null;
            _conditioningView = -1;
            _conditioningSample = -1;
            _conditioningError = null;
        }

        private static Texture2D[] CreateConditioningViews(LocalConditionedFields result, float[] heights,
            byte[] types, float[] delta, Color32[][] pixels)
        {
            var views = new Texture2D[2 + DrainageFields.VIEW_COUNT];
            try
            {
                views[0] = CreateResampledPreview(result.Grid, heights, types, 1);
                var colours = new Color32[delta.Length];
                var scale = Math.Max(0.001d, Math.Max(result.Modified.MaxRaise, result.Modified.MaxCut));
                for (var i = 0; i < colours.Length; i++)
                {
                    // Show changed footprints even when the nearest base
                    // preview sample is not itself changed.
                    var v = delta[i];
                    if (v != 0f)
                    {
                        var strength = Mathf.Sqrt(Mathf.Clamp01((float)(Math.Abs(v) / scale)));
                        colours[i] = Color32.Lerp(new Color32(48, 52, 48, 255),
                            v > 0f ? new Color32(115, 220, 135, 255) : new Color32(255, 155, 65, 255), strength);
                    }
                    else colours[i] = types[i] == CoastlineConditionedFields.LAND
                        ? new Color32(48, 52, 48, 255) : new Color32(67, 102, 132, 255);
                }
                var texture = new Texture2D(result.Grid.PreviewWidth, result.Grid.PreviewDepth, TextureFormat.RGBA32, false, true)
                {
                    hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp
                };
                views[1] = texture;
                texture.SetPixels32(colours);
                texture.Apply(false, true);
                var drainage = CreateDrainageViews(result.After, pixels);
                for (var i = 0; i < drainage.Length; i++) views[i + 2] = drainage[i];
                return views;
            }
            catch
            {
                DestroyDrainageViews(views);
                throw;
            }
        }

        private void QueueLocalConditioning()
        {
            if (IsBusy || !TreatmentCurrent || HasFeatureDraft || _checkpoints == null
                || EditorApplication.isPlayingOrWillChangePlaymode) return;
            if (_featureDocument == null || _treatmentPlan.FeatureKey != _featureDocument.ContentKey)
            {
                _conditioningError = "Terrain features changed since depression treatments were analysed. "
                    + "Reanalyse treatments before rebuilding local conditioning. Previously applied terrain remains available.";
                return;
            }
            var input = _treatmentPlan;
            var features = _featureDocument;
            var overrides = _treatmentOverrides;
            var token = ++_actionToken;
            _conditioningPending = true;
            _viewport?.CancelInteraction();
            EditorApplication.delayCall += () =>
            {
                if (this == null || token != _actionToken) return;
                LocalConditionedFields result = null;
                Texture2D[] views = null;
                try
                {
                    if (!_conditioningPending || !TreatmentCurrent || !ReferenceEquals(input, _treatmentPlan)
                        || !ReferenceEquals(features, _featureDocument) || !ReferenceEquals(overrides, _treatmentOverrides)
                        || HasFeatureDraft || EditorApplication.isPlayingOrWillChangePlaymode) return;
                    features.EnsureUnchangedForTreatment();
                    overrides.EnsureUnchanged();
                    using var checkpoint = Checkpoints.Begin(WorldPipelineCheckpoints.LOCAL_CONDITIONING);
                    result = LocalConditionedFields.Build(input, features, checkpoint.DirectoryPath,
                        out var heights, out var types, out var delta, out var pixels);
                    views = CreateConditioningViews(result, heights, types, delta, pixels);
                    features.EnsureUnchangedForTreatment();
                    overrides.EnsureUnchanged();
                    checkpoint.Commit(w => result.WriteCheckpoint(w, heights, types, delta));
                    ReleaseLocalConditioning();
                    _localConditioning = result; result = null;
                    _conditioningViews = views; views = null;
                    _showTreatmentMap = false;
                    _conditioningView = 1;
                    _showConditioningControls = true;
                    CheckpointPublished();
                }
                catch (Exception e) { _conditioningError = e.Message; }
                finally
                {
                    DestroyDrainageViews(views);
                    result?.Dispose();
                    EditorUtility.ClearProgressBar();
                    _conditioningPending = false;
                    Repaint();
                }
            };
        }

        // All maps use a single selector. The existing base view remains
        // in 0..5 for view.bin; derived selection is session-local.
        private void DrawCombinedHydrologyMapSelector(float width)
        {
            var baseCount = HYDROLOGY_VIEWS.Length;
            var treatmentCount = _treatmentPreview != null ? 1 : 0;
            var derivedCount = _conditioningViews != null ? CONDITIONING_MAPS.Length : 0;
            var runoffCount = RunoffCurrent && _runoffViews != null ? RUNOFF_MAPS.Length : 0;
            var derivedStart = baseCount + treatmentCount;
            var runoffStart = derivedStart + derivedCount;
            var valleyIndex = runoffStart + runoffCount;
            var valleyCount = ValleysCurrent && _valleyOverlay != null ? 1 : 0;
            var morphologyIndex = valleyIndex + valleyCount;
            var morphologyCount = MorphologyCurrent && _morphologyViews != null ? 1 : 0;
            var contourIndex = morphologyIndex + morphologyCount;
            var contourCount = TerrainContoursCurrent && _contourViews != null ? 1 : 0;
            var expansionIndex = contourIndex + contourCount;
            var expansionCount = ExpansionCurrent && _contourViews != null ? 1 : 0;
            var terraceIndex = expansionIndex + expansionCount;
            var terraceCount = TerracesCurrent && _contourViews != null ? 1 : 0;
            var options = new string[terraceIndex + terraceCount];

            Array.Copy(HYDROLOGY_VIEWS, options, baseCount);
            if (treatmentCount != 0) options[baseCount] = "Treatment proposals";
            if (derivedCount != 0) Array.Copy(CONDITIONING_MAPS, 0, options, derivedStart, derivedCount);
            if (runoffCount != 0) Array.Copy(RUNOFF_MAPS, 0, options, runoffStart, runoffCount);
            if (valleyCount != 0) options[valleyIndex] = "Valley hierarchy";
            if (morphologyCount != 0) options[morphologyIndex] = "Terrain morphology";
            if (contourCount != 0) options[contourIndex] = "Watershed & hillsides";
            if (expansionCount != 0) options[expansionIndex] = "Expansion assessment";
            if (terraceCount != 0) options[terraceIndex] = "Terraced surface";

            var current = ShowingTerraces ? terraceIndex
                : ShowingExpansion ? expansionIndex
                : ShowingTerrainContours ? contourIndex
                : ShowingMorphology ? morphologyIndex
                : ShowingValleys ? valleyIndex
                : ShowingRunoffMap ? runoffStart + _runoffView
                : ShowingConditionedMap ? derivedStart + _conditioningView
                : ShowingTreatmentMap ? baseCount : _hydrologyView;
            var next = EditorGUILayout.Popup(current, options, GUILayout.Width(width));
            if (next == current) return;

            var contours = contourCount != 0 && next == contourIndex;
            var expansion = expansionCount != 0 && next == expansionIndex;
            var terraces = terraceCount != 0 && next == terraceIndex;
            var morphology = morphologyCount != 0 && next == morphologyIndex;
            _showMorphology = morphology || contours || expansion || terraces;
            _showValleys = valleyCount != 0 && next == valleyIndex;
            _runoffView = next >= runoffStart && next < valleyIndex ? next - runoffStart : -1;
            _conditioningView = next >= derivedStart && next < runoffStart ? next - derivedStart : -1;
            _showTreatmentMap = treatmentCount != 0 && next == baseCount;
            if (next < baseCount) _hydrologyView = next;

            if (contours || expansion || terraces)
            {
                _morphologyView = terraces ? TERRACE_FIRST_VIEW : expansion ? EXPANSION_FIRST_VIEW : 8;
                _hydrologySetupGroup = terraces ? SETUP_TERRACES : expansion ? SETUP_EXPANSION : SETUP_CONTOURS;
                _inspectorTab = 0;
                _hydrologyControlPage = 1;
            }
            else if (morphology)
            {
                if (_morphologyView >= 8) _morphologyView = 0;
                _hydrologySetupGroup = _morphologyView >= 6 ? SETUP_COASTAL : SETUP_MORPHOLOGY;
                _inspectorTab = 0;
                _hydrologyControlPage = 1;
            }
            else if (_showValleys) _hydrologySetupGroup = SETUP_VALLEYS;
            else if (_runoffView >= 0) _hydrologySetupGroup = SETUP_RUNOFF;
            else if (_conditioningView >= 0) _hydrologySetupGroup = SETUP_CONDITIONING;
            else if (_showTreatmentMap) _hydrologySetupGroup = SETUP_TREATMENTS;
            else if (next < baseCount) _hydrologySetupGroup = SETUP_DRAINAGE;

            ResetInspectorScroll();
            Repaint();
        }

        private void InspectConditionedSample(double x, double z)
        {
            var c = _localConditioning;
            var g = c.Grid;
            var u = (int)Math.Clamp(Math.Floor((x - g.MinX) / g.Spacing + 0.5d), 0d, g.Width - 1d);
            var v = (int)Math.Clamp(Math.Floor((z - g.MinZ) / g.Spacing + 0.5d), 0d, g.Depth - 1d);
            var index = v * g.Width + u;
            try
            {
                var before = c.Before.ReadSample(index);
                var after = c.After.ReadSample(index);
                var h = new float[1];
                var t = new byte[1];
                c.Before.Input.ReadRegion(u, v, 1, 1, h, t);
                var original = h[0];
                g.ReadRegion(u, v, 1, 1, h, t);
                _beforeConditioningSample = before;
                _afterConditioningSample = after;
                _originalHeight = original;
                _conditionedHeight = h[0];
                _conditioningSample = index;
                _conditioningError = null;
            }
            catch (Exception e) { _conditioningError = e.Message; }
            Repaint();
        }

        private void DrawConditioningControls()
        {
            DrawInspectorHeading("4. Local conditioning");
            DrawInspectorMetric("State", _localConditioning == null ? "Not applied" : ConditioningCurrent ? "Current" : "Stale");
            if (!string.IsNullOrEmpty(_conditioningError)) EditorGUILayout.HelpBox(_conditioningError, MessageType.Warning);
            using (new EditorGUI.DisabledScope(IsBusy || !TreatmentCurrent || HasFeatureDraft || _checkpoints == null
                || EditorApplication.isPlayingOrWillChangePlaymode))
                if (GUILayout.Button(_localConditioning == null ? "Apply local conditioning" : "Rebuild local conditioning"))
                    QueueLocalConditioning();
            if (!TreatmentCurrent)
                EditorGUILayout.LabelField("Analyse current treatment proposals first.", EditorStyles.wordWrappedMiniLabel);
            _showConditioningControls = EditorGUILayout.Foldout(_showConditioningControls, "Conditioning information", true);
            if (!_showConditioningControls) return;
            EditorGUILayout.LabelField("Only local fills and local notches are applied. The original foundation, drainage, proposals and authored overrides remain unchanged. Every rebuild starts from the original terrain, not the previous conditioned result.",
                EditorStyles.wordWrappedMiniLabel);
            if (_localConditioning == null) return;
            if (!ConditioningCurrent) EditorGUILayout.HelpBox("Displayed conditioned result is stale.", MessageType.Warning);
            EditorGUILayout.LabelField("Select a conditioned map in the map selector. Change map: green raises, orange cuts; strongest absolute change in each preview footprint.",
                EditorStyles.wordWrappedMiniLabel);
            DrawConditioningSample();
        }

        private void DrawConditioningSample()
        {
            if (_localConditioning == null || _conditioningSample < 0)
            {
                EditorGUILayout.LabelField("Click a conditioned map to inspect a before/after sample.", EditorStyles.wordWrappedMiniLabel);
                return;
            }
            var c = _localConditioning;
            var a = _beforeConditioningSample;
            var b = _afterConditioningSample;
            DrawInspectorHeading("Conditioned sample comparison");
            DrawInspectorMetric("Position", DrainagePositionText(_conditioningSample));
            DrawInspectorMetric("Original / conditioned height", $"{_originalHeight:F3} / {_conditionedHeight:F3} m");
            DrawInspectorMetric("Height change", $"{(double)_conditionedHeight - _originalHeight:F3} m");
            DrawInspectorMetric("Original / residual fill depth", $"{a.Depth:F3} / {b.Depth:F3} m");
            DrawInspectorMetric("Original / residual depression ID", $"{a.Depression} / {b.Depression}");
            DrawInspectorMetric("Before contributing area", $"{c.Before.AreaSquareMetres(a.AreaUnits) / 1000000d:N6} km²");
            DrawInspectorMetric("After contributing area", $"{c.After.AreaSquareMetres(b.AreaUnits) / 1000000d:N6} km²");
            EditorGUILayout.LabelField("Depression IDs are independent per analysis. Review and overrides still refer to the original inventory.", EditorStyles.wordWrappedMiniLabel);
            if (GUILayout.Button("Clear conditioned sample")) _conditioningSample = -1;
        }

        private void DrawConditioningDiagnostics()
        {
            _showConditioningDiagnostics = EditorGUILayout.Foldout(_showConditioningDiagnostics, "Local conditioning comparison", true);
            if (!_showConditioningDiagnostics) return;
            var c = _localConditioning;
            if (c == null)
            {
                EditorGUILayout.LabelField("Apply local conditioning in Controls first.", EditorStyles.wordWrappedMiniLabel);
                return;
            }
            DrawInspectorMetric("State", ConditioningCurrent ? "Current" : "Stale");
            var a = c.Before;
            var b = c.After;
            var m = c.Modified;
            var q = c.Residual;
            string Area(ulong units) => $"{a.AreaSquareMetres(units) / 1000000d:N4}";
            DrawInspectorHeading("Original → conditioned");
            DrawInspectorMetric("Depressions", $"{a.DepressionCount:N0} → {b.DepressionCount:N0}");
            DrawInspectorMetric("Analytically raised samples", $"{a.RaisedSamples:N0} → {b.RaisedSamples:N0}");
            DrawInspectorMetric("Depression member area (km²)", $"{Area(q.BeforeArea)} → {Area(q.AfterArea)}");
            DrawInspectorMetric("Analytical fill volume (m³)", $"{a.FillVolume:N0} → {b.FillVolume:N0}");
            DrawInspectorMetric("Maximum fill depth (m)", $"{a.MaxDepth:F2} → {b.MaxDepth:F2}");
            DrawInspectorMetric("Max contributing area (km²)", $"{Area(a.MaxAreaUnits)} → {Area(b.MaxAreaUnits)}");
            DrawInspectorMetric("To ocean shores (km²)", $"{Area(a.OceanAreaUnits)} → {Area(b.OceanAreaUnits)}");
            DrawInspectorMetric("To inland water (km²)", $"{Area(a.LakeAreaUnits)} → {Area(b.LakeAreaUnits)}");
            DrawInspectorMetric("To world edges (km²)", $"{Area(a.EdgeAreaUnits)} → {Area(b.EdgeAreaUnits)}");
            DrawInspectorMetric("Contributing land (km²)", Area(b.LandAreaUnits));
            DrawInspectorHeading("Local footprint outcome");
            DrawInspectorMetric("Applied local fills", m.FillProposals.ToString("N0"));
            DrawInspectorMetric("Applied local notches", m.NotchProposals.ToString("N0"));
            DrawInspectorMetric("Fully cleared original footprints", q.FullyResolved.ToString("N0"));
            DrawInspectorMetric("Partly cleared footprints", q.PartlyResolved.ToString("N0"));
            DrawInspectorMetric("All original members still raised", q.StillRaised.ToString("N0"));
            DrawInspectorMetric("Newly raised samples", q.NewRaisedSamples.ToString("N0"));
            DrawInspectorMetric("Newly raised area", $"{Area(q.NewRaisedArea)} km²");
            DrawInspectorHeading("Actual unique height changes");
            DrawInspectorMetric("Raised / lowered samples", $"{m.Raised:N0} / {m.Lowered:N0}");
            DrawInspectorMetric("Shared path sample references", m.SharedPathSamples.ToString("N0"));
            DrawInspectorMetric("Deposited volume", $"{m.Deposited:N1} m³");
            DrawInspectorMetric("Excavated volume", $"{m.Excavated:N1} m³");
            DrawInspectorMetric("Max raise / cut", $"{m.MaxRaise:F3} / {m.MaxCut:F3} m");
            DrawInspectorMetric("RMS (all land samples)", $"{c.LandRms:F4} m");
            DrawInspectorMetric("RMS (changed samples)", $"{c.ChangedRms:F4} m");
            DrawInspectorMetric("Hard-protected samples changed", "0 (admission enforced)");
            DrawInspectorMetric("Conditioning + reassessment", $"{c.Seconds:F2} s");
            DrawInspectorMetric("Reassessment only", $"{b.BuildSeconds:F2} s");
            DrawInspectorMetric("Derived grid + drainage", $"{(c.Grid.PayloadBytes + b.PayloadBytes) / (1024d * 1024d):N1} MiB");
            EditorGUILayout.LabelField("No automatic iteration or acceptance. A cleared footprint means no original member remains analytically raised, not that every nearby obstruction disappeared.",
                EditorStyles.wordWrappedMiniLabel);
        }
    }
}
