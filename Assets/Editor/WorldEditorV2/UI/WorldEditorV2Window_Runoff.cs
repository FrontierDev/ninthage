using System;
using System.IO;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
        private static readonly string[] RUNOFF_MAPS = { "After: precipitation-weighted accumulation", "After: upstream missing climate area" };
        private RunoffFields _runoffFields;
        private Texture2D[] _runoffViews;
        private bool _runoffPending, _showRunoffDiagnostics;
        private string _runoffError;
        private int _runoffView = -1, _runoffSample = -1;
        private RunoffFields.Sample _runoffPoint;
        private DrainageFields.Sample _runoffDrainagePoint;
        private AzgaarEnvironmentalFields.Sample _runoffClimatePoint;
        private bool RunoffCurrent => ConditioningCurrent && _runoffFields != null && !_environmentBlocked && !HasFeatureDraft
            && ReferenceEquals(_runoffFields.Input, _localConditioning) && _runoffFields.EnvironmentKey == AppliedEnvironmentKey
            && _checkpoints != null && _runoffFields.ConditioningKey == Checkpoints.LastTerrainKey;
        private bool ShowingRunoffMap => RunoffCurrent && _runoffViews != null && _runoffView >= 0 && _runoffView < RUNOFF_MAPS.Length;

        private void ReleaseRunoff()
        {
            ReleaseValleyClimate();
            DestroyDrainageViews(_runoffViews); _runoffViews = null; _runoffFields = null;
            _runoffView = _runoffSample = -1; _runoffError = null;
        }

        private static Texture2D[] CreateRunoffViews(RunoffFields result, Color32[][] pixels)
        {
            var g = result.Input.Grid; var views = new Texture2D[2];
            try
            {
                for (var i = 0; i < views.Length; i++)
                {
                    views[i] = new Texture2D(g.PreviewWidth, g.PreviewDepth, TextureFormat.RGBA32, false, true)
                    { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                    views[i].SetPixels32(pixels[i]); views[i].Apply(false, true);
                }
                return views;
            }
            catch { DestroyDrainageViews(views); throw; }
        }

        private void QueueRunoff()
        {
            if (IsBusy || !ConditioningCurrent || HasFeatureDraft || _checkpoints == null || AppliedEnvironment == null
                || AppliedEnvironmentKey == null || _environmentBlocked || RunoffFields.AdmissionError(_localConditioning.Grid) != null
                || EditorApplication.isPlayingOrWillChangePlaymode) return;
            var input = _localConditioning; var environment = AppliedEnvironment; var environmentKey = AppliedEnvironmentKey;
            var checkpoints = _checkpoints; var conditioningKey = checkpoints.LastTerrainKey;
            var features = _featureDocument; var overrides = _treatmentOverrides; var token = ++_actionToken;
            _runoffPending = true; _viewport?.CancelInteraction();
            EditorApplication.delayCall += () =>
            {
                if (this == null || token != _actionToken) return;
                Texture2D[] views = null;
                try
                {
                    if (!_runoffPending || !ConditioningCurrent || HasFeatureDraft || !ReferenceEquals(input, _localConditioning)
                        || !ReferenceEquals(environment, AppliedEnvironment) || environmentKey != AppliedEnvironmentKey
                        || !ReferenceEquals(checkpoints, _checkpoints) || conditioningKey != Checkpoints.LastTerrainKey
                        || !ReferenceEquals(features, _featureDocument) || !ReferenceEquals(overrides, _treatmentOverrides)
                        || _environmentBlocked || EditorApplication.isPlayingOrWillChangePlaymode) return;
                    void VerifyInputs()
                    {
                        features.EnsureUnchangedForTreatment(); overrides.EnsureUnchanged();
                        if (!File.Exists(_environmentPath) || WorldPipelineCheckpoints.HashFile(_environmentPath) != environmentKey)
                            throw new IOException("Saved environmental input changed on disk. Reload it before building runoff.");
                    }
                    VerifyInputs();
                    using var checkpoint = Checkpoints.Begin(WorldPipelineCheckpoints.RUNOFF);
                    var result = RunoffFields.Build(input, environment, conditioningKey, environmentKey, checkpoint.DirectoryPath, out var pixels);
                    views = CreateRunoffViews(result, pixels);
                    VerifyInputs();
                    checkpoint.Commit(w => result.WriteCheckpoint(w, pixels));
                    ReleaseRunoff(); _runoffFields = result; _runoffViews = views; views = null;
                    _runoffView = 0; _conditioningView = -1; _showTreatmentMap = false; CheckpointPublished();
                }
                catch (Exception e) { _runoffError = e.Message; }
                finally { DestroyDrainageViews(views); EditorUtility.ClearProgressBar(); _runoffPending = false; Repaint(); }
            };
        }

        private void DrawRunoffControls()
        {
            DrawInspectorHeading("5. Climate-weighted runoff");
            DrawInspectorMetric("State", _runoffFields == null ? "Not built" : RunoffCurrent ? "Current" : "Stale");
            DrawInspectorMetric("Conditioning", _localConditioning == null ? "Not applied" : ConditioningCurrent ? "Current" : "Stale");
            DrawInspectorMetric("Saved climate", AppliedEnvironment?.MapName ?? "Not saved");
            if (_environmentBlocked) HydrologyCaption("Saved environmental input is unavailable; reload it in Import.");
            else if (AppliedEnvironment == null) HydrologyCaption("Save environmental registration before building runoff.");
            if (!ConditioningCurrent) HydrologyCaption("Apply current local conditioning first.");
            if (!string.IsNullOrEmpty(_runoffError)) EditorGUILayout.HelpBox(_runoffError, MessageType.Warning);
            var admission = RunoffFields.AdmissionError(_localConditioning?.Grid);
            if (_localConditioning != null) DrawInspectorMetric("Estimated working set", $"{RunoffFields.EstimatedWorkingBytes(_localConditioning.Grid) / (1024d * 1024d * 1024d):F2} GiB");
            if (admission != null) HydrologyCaption(admission);
            using (new EditorGUI.DisabledScope(IsBusy || !ConditioningCurrent || HasFeatureDraft || _checkpoints == null
                || AppliedEnvironment == null || AppliedEnvironmentKey == null || _environmentBlocked || admission != null
                || EditorApplication.isPlayingOrWillChangePlaymode))
                if (HydrologyButton(_runoffFields == null ? "Build climate-weighted runoff" : "Rebuild climate-weighted runoff")) QueueRunoff();
            HydrologyCaption("Precipitation index is uncalibrated. Missing climate contributes zero to a lower bound, not a measured zero.");
            if (_runoffFields != null && _runoffFields.MissingLandUnits > 0)
                HydrologyCaption($"Missing climate covers {100d * _runoffFields.MissingLandUnits / _runoffFields.Input.After.LandAreaUnits:F2}% of land area.");
        }

        private void InspectRunoffSample(double x, double z)
        {
            var g = _localConditioning.Grid;
            var u = (int)Math.Clamp(Math.Floor((x - g.MinX) / g.Spacing + 0.5d), 0d, g.Width - 1d);
            var v = (int)Math.Clamp(Math.Floor((z - g.MinZ) / g.Spacing + 0.5d), 0d, g.Depth - 1d);
            var index = v * g.Width + u;
            try
            {
                var runoff = _runoffFields.ReadSample(index); var drainage = _localConditioning.After.ReadSample(index);
                var climate = AppliedEnvironment.SampleAt(g.MinX + u * (double)g.Spacing, g.MinZ + v * (double)g.Spacing);
                _runoffPoint = runoff; _runoffDrainagePoint = drainage; _runoffClimatePoint = climate; _runoffSample = index; _runoffError = null;
            }
            catch (Exception e) { _runoffError = e.Message; }
            Repaint();
        }

        private void DrawRunoffSample()
        {
            DrawInspectorHeading("Runoff sample");
            if (!string.IsNullOrEmpty(_runoffError)) EditorGUILayout.HelpBox(_runoffError, MessageType.Warning);
            if (_runoffSample < 0) { HydrologyCaption("Click the map to inspect a canonical sample."); return; }
            var s = _runoffDrainagePoint; var p = _runoffPoint; var after = _localConditioning.After;
            DrawInspectorMetric("Position", DrainagePositionText(_runoffSample));
            DrawInspectorMetric("Receiver", DrainageFields.DirectionName(s.Direction));
            if (s.Direction > DrainageFields.EDGE_OUTLET) HydrologyCaption("Water is excluded from runoff accumulation.");
            else
            {
                DrawInspectorMetric("Local precipitation index", _runoffClimatePoint.HasClimate ? $"{_runoffClimatePoint.PrecipitationIndex:F3}" : "Unknown");
                DrawInspectorMetric("Contributing area", $"{after.AreaSquareMetres(s.AreaUnits) / 1000000d:N6} km²");
                DrawInspectorMetric("Weighted accumulation", $"{_runoffFields.WeightedSquareKilometres(p.WeightedUnits):N6} index·km²");
                DrawInspectorMetric("Upstream missing area", $"{after.AreaSquareMetres(p.MissingUnits) / 1000000d:N6} km²");
                DrawInspectorMetric("Known coverage", $"{100d * (1d - p.MissingUnits / (double)s.AreaUnits):F2}%");
                if (p.MissingUnits != 0) HydrologyCaption("Incomplete climate coverage: weighted accumulation is a lower bound.");
            }
            if (HydrologyButton("Clear runoff sample")) _runoffSample = -1;
        }

        private void DrawRunoffDiagnostics()
        {
            _showRunoffDiagnostics = EditorGUILayout.Foldout(_showRunoffDiagnostics, "Climate-weighted runoff", true);
            if (!_showRunoffDiagnostics) return;
            var r = _runoffFields;
            if (r == null) { HydrologyCaption("Build runoff in Setup first."); return; }
            var g = r.Input.Grid; var after = r.Input.After;
            string Area(ulong units) => $"{after.AreaSquareMetres(units) / 1000000d:N6} km²";
            string Weight(double units) => $"{r.WeightedSquareKilometres(units):N6} index·km²";
            DrawInspectorMetric("State", RunoffCurrent ? "Current" : "Stale");
            HydrologyCaption("Conditioning key: " + r.ConditioningKey); HydrologyCaption("Environmental digest: " + r.EnvironmentKey);
            DrawInspectorMetric("Grid / spacing", $"{g.Width:N0} × {g.Depth:N0} / {g.Spacing} m");
            DrawInspectorMetric("Known / missing land samples", $"{g.LandSamples - r.MissingLandSamples:N0} / {r.MissingLandSamples:N0}");
            DrawInspectorMetric("Known / missing land area", $"{Area(after.LandAreaUnits - r.MissingLandUnits)} / {Area(r.MissingLandUnits)}");
            DrawInspectorMetric("Weighted input", Weight(r.InputWeightedUnits));
            DrawInspectorMetric("Ocean / lake / edge", $"{Weight(r.OceanWeightedUnits)} / {Weight(r.LakeWeightedUnits)} / {Weight(r.EdgeWeightedUnits)}");
            DrawInspectorMetric("Maximum accumulation", Weight(r.MaxWeightedUnits));
            DrawInspectorMetric("Missing ocean / lake / edge", $"{Area(r.OceanMissingUnits)} / {Area(r.LakeMissingUnits)} / {Area(r.EdgeMissingUnits)}");
            DrawInspectorMetric("Max upstream missing area", Area(r.MaxMissingUnits));
            DrawInspectorMetric("Conservation residual", Weight(r.InputWeightedUnits - r.OceanWeightedUnits - r.LakeWeightedUnits - r.EdgeWeightedUnits));
            DrawInspectorMetric("Calculation / payload", $"{r.Seconds:F2} s / {12d * g.SampleCount / (1024d * 1024d):N1} MiB");
            HydrologyCaption("Relative index only; no rainfall calibration or physical discharge. Missing climate yields a lower bound.");
        }
    }
}
