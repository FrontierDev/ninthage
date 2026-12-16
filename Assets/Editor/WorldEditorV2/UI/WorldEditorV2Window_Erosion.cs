using System;
using System.IO;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
        private WorldHydraulicErosion _worldHydraulic;
        private Texture2D _hydraulicPreview;
        private bool _hydraulicPending, _showHydraulicResult = true;
        private string _hydraulicError, _hydraulicStatus;
        private int _hydraulicIterations = NativeHydraulicErosion.Settings.Default.Iterations, _hydraulicSelection = -1;
        private float _hydraulicStrength = NativeHydraulicErosion.Settings.Default.Strength;
        private float _hydraulicRainDepth = NativeHydraulicErosion.Settings.Default.RainDepth;
        private float _hydraulicPrecipitationInfluence = NativeHydraulicErosion.Settings.Default.PrecipitationInfluence;
        private float _hydraulicMaximumLowering = NativeHydraulicErosion.Settings.Default.MaximumLowering;
        private float _hydraulicMaximumRaising = NativeHydraulicErosion.Settings.Default.MaximumRaising;
        private ResampledHeightfields _hydraulicAdmissionGrid;
        private long _hydraulicRequiredBytes, _hydraulicAvailableBytes;
        private string _hydraulicAdmissionError;
        private bool ErosionStage => _selectedStage == PipelineStage.Erosion;
        private string HydraulicParentKey => RefinementCurrent && !_environmentBlocked ? _worldRefinement.GenerationID + ":" + (AppliedEnvironmentKey ?? "none") : null;
        private bool HydraulicCurrent => _worldHydraulic != null && HydraulicParentKey != null
            && ReferenceEquals(_worldHydraulic.Input, _worldRefinement) && _worldHydraulic.ParentKey == HydraulicParentKey;
        private Texture2D HydraulicMapPreview => HydraulicCurrent && _showHydraulicResult ? _hydraulicPreview : RefinementMapPreview;
        private NativeHydraulicErosion.Settings HydraulicDraft => new(_hydraulicIterations, _hydraulicStrength, _hydraulicRainDepth,
            _hydraulicPrecipitationInfluence, _hydraulicMaximumLowering, _hydraulicMaximumRaising);

        private void ResetHydraulicDraft()
        {
            var s = NativeHydraulicErosion.Settings.Default;
            _hydraulicIterations = s.Iterations; _hydraulicStrength = s.Strength; _hydraulicRainDepth = s.RainDepth;
            _hydraulicPrecipitationInfluence = s.PrecipitationInfluence; _hydraulicMaximumLowering = s.MaximumLowering; _hydraulicMaximumRaising = s.MaximumRaising;
        }

        private void ReleaseWorldHydraulicErosion()
        {
            if (_nativeTerracePreview != null && _nativeTerracePreview.IsHydraulic) CloseNativeTerracePreview();
            _worldHydraulic?.Dispose(); _worldHydraulic = null;
            if (_hydraulicPreview != null) DestroyImmediate(_hydraulicPreview);
            _hydraulicPreview = null; _hydraulicError = _hydraulicStatus = null; _hydraulicAdmissionGrid = null;
            _hydraulicAdmissionError = null; _hydraulicSelection = -1; _showHydraulicResult = true;
        }

        private void CheckHydraulicAdmission(ResampledHeightfields grid)
        {
            _hydraulicAdmissionGrid = grid; _hydraulicAdmissionError = null;
            try
            {
                var blocks = checked((long)grid.BlocksX * grid.BlocksZ);
                _hydraulicRequiredBytes = checked(grid.SampleCount * 5L + (long)grid.PreviewWidth * grid.PreviewDepth * 5L + 512L * blocks + 64L * 1024 * 1024);
                if (blocks + 1 > WorldPipelineCheckpoints.RefinementMaxFiles) throw new InvalidOperationException("Hydraulic checkpoint exceeds catalog capacity.");
                _hydraulicAvailableBytes = Checkpoints.RefinementAvailableBytes;
                if (_hydraulicAvailableBytes < _hydraulicRequiredBytes) throw new InvalidOperationException("Insufficient checkpoint disk space for hydraulic erosion.");
            }
            catch (Exception e) { _hydraulicAdmissionError = "Hydraulic disk admission: " + e.Message; }
        }

        private static void VerifySavedClimate(string path, string key)
        {
            if (string.IsNullOrEmpty(path) || (key == null ? File.Exists(path) : !File.Exists(path) || WorldPipelineCheckpoints.HashFile(path) != key))
                throw new InvalidOperationException("Saved environmental input changed; reload the saved input before hydraulic erosion.");
        }

        private void RestoreWorldHydraulicErosion()
        {
            var parent = HydraulicParentKey; if (parent == null) return;
            WorldHydraulicErosion result = null; Texture2D preview = null;
            try
            {
                _featureDocument.EnsureUnchangedForTreatment(); _treatmentOverrides.EnsureUnchanged();
                var path = Checkpoints.OpenHydraulic(parent, out var id);
                if (path == null) { _hydraulicStatus = "Not saved or stale"; return; }
                float[] heights = null; byte[] types = null;
                ReadState(path, reader => result = WorldHydraulicErosion.ReadCheckpoint(_worldRefinement, parent, id, path, reader, out heights, out types));
                preview = CreateResampledPreview(result.Grid, heights, types, 1);
                ReleaseWorldHydraulicErosion(); _worldHydraulic = result; _hydraulicPreview = preview; result = null; preview = null;
                var s = _worldHydraulic.Applied; _hydraulicIterations = s.Iterations; _hydraulicStrength = s.Strength; _hydraulicRainDepth = s.RainDepth;
                _hydraulicPrecipitationInfluence = s.PrecipitationInfluence; _hydraulicMaximumLowering = s.MaximumLowering; _hydraulicMaximumRaising = s.MaximumRaising;
                _hydraulicStatus = "Restored";
            }
            catch (OperationCanceledException) { _hydraulicStatus = "Hydraulic restore canceled"; }
            catch (Exception e) { _hydraulicStatus = "Hydraulic restore failed"; _hydraulicError = e.Message; }
            finally { result?.Dispose(); if (preview != null) DestroyImmediate(preview); EditorUtility.ClearProgressBar(); }
        }

        private void QueueWorldHydraulicErosion()
        {
            var key = HydraulicParentKey;
            if (IsBusy || key == null || EditorApplication.isPlayingOrWillChangePlaymode) return;
            var input = _worldRefinement; var settings = HydraulicDraft; var environment = AppliedEnvironment;
            var climateKey = AppliedEnvironmentKey; var climatePath = _environmentPath; var features = _featureDocument; var overrides = _treatmentOverrides;
            var token = ++_actionToken; _hydraulicPending = true; _viewport?.CancelInteraction(); CloseNativeTerracePreview();
            EditorApplication.delayCall += () =>
            {
                if (this == null || token != _actionToken) return;
                WorldHydraulicErosion result = null; Texture2D preview = null;
                try
                {
                    bool Current() => _hydraulicPending && ReferenceEquals(input, _worldRefinement) && HydraulicParentKey == key
                        && ReferenceEquals(environment, AppliedEnvironment) && climateKey == AppliedEnvironmentKey && climatePath == _environmentPath
                        && ReferenceEquals(features, _featureDocument) && ReferenceEquals(overrides, _treatmentOverrides)
                        && settings.Equals(HydraulicDraft) && !EditorApplication.isPlayingOrWillChangePlaymode;
                    if (!Current()) return;
                    features.EnsureUnchangedForTreatment(); overrides.EnsureUnchanged(); VerifySavedClimate(climatePath, climateKey);
                    CheckHydraulicAdmission(input.Grid); if (_hydraulicAdmissionError != null) throw new InvalidOperationException(_hydraulicAdmissionError);
                    using (var transaction = Checkpoints.BeginHydraulic(key))
                    {
                        result = WorldHydraulicErosion.Build(input, environment, settings, key, transaction.ID, transaction.DirectoryPath, out var heights, out var types);
                        preview = CreateResampledPreview(result.Grid, heights, types, 1);
                        if (EditorUtility.DisplayCancelableProgressBar("World hydraulic erosion", "Prepare checkpoint", 1f)) throw new OperationCanceledException();
                        if (!Current()) throw new InvalidOperationException("Hydraulic input changed during the build.");
                        features.EnsureUnchangedForTreatment(); overrides.EnsureUnchanged(); VerifySavedClimate(climatePath, climateKey);
                        transaction.Commit(writer => result.WriteCheckpoint(writer, heights, types));
                        var old = _worldHydraulic; var oldPreview = _hydraulicPreview;
                        _worldHydraulic = result; _hydraulicPreview = preview; result = null; preview = null;
                        _hydraulicStatus = "Saved"; _hydraulicError = null; _showHydraulicResult = true;
                        old?.Dispose(); if (oldPreview != null) DestroyImmediate(oldPreview);
                    }
                    Checkpoints.Prune();
                }
                catch (OperationCanceledException) { _hydraulicError = "World hydraulic erosion canceled"; }
                catch (Exception e) { _hydraulicError = e.Message; }
                finally { result?.Dispose(); if (preview != null) DestroyImmediate(preview); EditorUtility.ClearProgressBar(); if (token == _actionToken) { _hydraulicPending = false; Repaint(); } }
            };
        }

        private void HydraulicClick(double x, double z, double metresPerPixel)
        {
            if (!HydraulicCurrent) return;
            var g = _worldHydraulic.Grid; var m = _worldRefinement.Input.Input.Input.Morphology;
            if (x < g.MinX || z < g.MinZ || x > g.MinX + (g.Width - 1d) * g.Spacing || z > g.MinZ + (g.Depth - 1d) * g.Spacing) return;
            var cx = Math.Min(m.Width - 1, (int)Math.Floor((x - g.MinX) / TerrainMorphology.CELL_SIZE));
            var cz = Math.Min(m.Depth - 1, (int)Math.Floor((z - g.MinZ) / TerrainMorphology.CELL_SIZE));
            _hydraulicSelection = cz * m.Width + cx; Repaint();
        }

        private void OpenHydraulicPreview()
        {
            if (!HydraulicCurrent || _hydraulicSelection < 0 || IsBusy || EditorApplication.isPlayingOrWillChangePlaymode) return;
            CloseNativeTerracePreview(); var result = _worldHydraulic;
            try { _nativeTerracePreview = NativeTerracePreviewWindow.OpenHydraulic(this, result, _hydraulicSelection,
                () => this != null && HydraulicCurrent && ReferenceEquals(result, _worldHydraulic) && !EditorApplication.isPlayingOrWillChangePlaymode); }
            catch (Exception e) { _hydraulicError = e.Message; }
        }

        private void DrawErosionControls()
        {
            DrawInspectorHeading("Hydraulic erosion");
            if (!RefinementCurrent)
            {
                HydrologyCaption("Apply world geometric refinement first.");
                if (HydrologyButton("Open geometric refinement")) SelectStage(PipelineStage.Refinement);
            }
            if (_environmentBlocked) EditorGUILayout.HelpBox("Saved climate is unavailable; repair or reload environmental input.", MessageType.Warning);
            DrawInspectorMetric("Refinement generation", _worldRefinement?.GenerationID ?? "Not saved");
            DrawInspectorMetric("Rainfall", AppliedEnvironmentKey ?? "Uniform rainfall (no saved environmental input)");
            using (new EditorGUI.DisabledScope(IsBusy))
            {
                _hydraulicIterations = EditorGUILayout.IntSlider("Iterations", _hydraulicIterations, 8, 64);
                _hydraulicStrength = EditorGUILayout.Slider("Erosion strength", _hydraulicStrength, 0f, 1f);
                _hydraulicRainDepth = EditorGUILayout.Slider("Rain depth per step (m)", _hydraulicRainDepth, .02f, .5f);
                _hydraulicPrecipitationInfluence = EditorGUILayout.Slider("Precipitation influence", _hydraulicPrecipitationInfluence, 0f, 1f);
                _hydraulicMaximumLowering = EditorGUILayout.Slider("Maximum hydraulic lowering (m)", _hydraulicMaximumLowering, 0f, 32f);
                _hydraulicMaximumRaising = EditorGUILayout.Slider("Maximum hydraulic deposition (m)", _hydraulicMaximumRaising, 0f, 16f);
            }
            HydrologyCaption("Protected beds still convey water. Rainfall is synthetic; this finite pass is not thermal erosion or unlimited drainage.");
            if (HydraulicCurrent)
            {
                var a = _worldHydraulic.Applied;
                DrawInspectorMetric("Applied steps / strength / rain", $"{a.Iterations} / {a.Strength:F2} / {a.RainDepth:F2} m");
                DrawInspectorMetric("Applied influence / lower / deposit", $"{a.PrecipitationInfluence:F2} / {a.MaximumLowering:F1} / {a.MaximumRaising:F1} m");
                if (!a.Equals(HydraulicDraft)) HydrologyCaption("Draft differs from applied hydraulic erosion. Rebuild to apply.");
                _showHydraulicResult = GUILayout.Toolbar(_showHydraulicResult ? 1 : 0, new[] { "Refined input", "Hydraulic result" }) == 1;
                if (_hydraulicSelection >= 0 && HydrologyButton("Inspect selected area in 3D")) OpenHydraulicPreview();
                HydrologyCaption("Click the map to select a location for committed 3D comparison.");
            }
            if (HydraulicParentKey != null)
            {
                var g = _worldRefinement.Grid; if (!ReferenceEquals(_hydraulicAdmissionGrid, g)) CheckHydraulicAdmission(g);
                var cores = ((g.Width + 511L) / 512) * ((g.Depth + 511L) / 512); var s = HydraulicDraft;
                DrawInspectorMetric("Samples / spacing", $"{g.SampleCount:N0} / {g.Spacing} m");
                DrawInspectorMetric("Cores / dispatches", $"{cores:N0} / {(s.IsIdentity ? 0L : 2L * s.Iterations * cores):N0}");
                DrawInspectorMetric("Maximum patch", $"{512 + 4 * s.Iterations + 2} samples per axis");
                DrawInspectorMetric("Required / available disk", $"{_hydraulicRequiredBytes / 1073741824d:F2} / {_hydraulicAvailableBytes / 1073741824d:F2} GiB");
                if (_hydraulicAdmissionError != null)
                { EditorGUILayout.HelpBox(_hydraulicAdmissionError, MessageType.Warning); if (HydrologyButton("Retry disk admission")) CheckHydraulicAdmission(g); }
                using (new EditorGUI.DisabledScope(IsBusy || _hydraulicAdmissionError != null || !s.IsIdentity && !SystemInfo.supportsComputeShaders || EditorApplication.isPlayingOrWillChangePlaymode))
                    if (HydrologyButton(HydraulicCurrent ? "Rebuild hydraulic erosion" : "Apply hydraulic erosion")) QueueWorldHydraulicErosion();
            }
            if (_hydraulicStatus != null) DrawInspectorMetric("Checkpoint", _hydraulicStatus);
            if (!HydraulicCurrent) HydrologyCaption(RefinementCurrent ? "Map shows refined input." : "Map shows source overview.");
        }

        private void DrawErosionDiagnostics()
        {
            DrawInspectorHeading("Hydraulic diagnostics");
            if (!HydraulicCurrent) { HydrologyCaption("No current hydraulic generation."); return; }
            var r = _worldHydraulic; var g = r.Grid; var s = r.Applied;
            DrawInspectorMetric("Refinement / hydraulic generation", $"{r.Input.GenerationID} / {r.GenerationID}");
            DrawInspectorMetric("Dimensions / spacing", $"{g.Width:N0} × {g.Depth:N0} / {g.Spacing} m");
            DrawInspectorMetric("Applied steps / strength / rain", $"{s.Iterations} / {s.Strength:F2} / {s.RainDepth:F2} m");
            DrawInspectorMetric("Applied climate / lower / deposit", $"{s.PrecipitationInfluence:F2} / {s.MaximumLowering:F1} / {s.MaximumRaising:F1} m");
            DrawInspectorMetric("Saved climate", AppliedEnvironmentKey ?? "Uniform rainfall");
            DrawInspectorMetric("Changed / movable land", $"{r.ChangedLandSamples:N0} / {r.MovableLandSamples:N0}");
            DrawInspectorMetric("Missing climate", s.IsIdentity ? "Not evaluated (identity)" : r.MissingClimateSamples.ToString("N0"));
            DrawInspectorMetric("Mean / max lowering / raising", $"{r.MeanAbsoluteDisplacement:F3} / {r.MaximumLowering:F3} / {r.MaximumRaising:F3} m");
            DrawInspectorMetric("Elevation range", $"{g.MinElevation:F2}–{g.MaxElevation:F2} m");
            DrawInspectorMetric("Nominal bed removed / added", $"{r.BedRemovedVolume:N1} / {r.BedAddedVolume:N1} m³");
            DrawInspectorMetric("Nominal suspended / exported", $"{r.SuspendedVolume:N1} / {r.ExportedVolume:N1} m³");
            DrawInspectorMetric("Nominal remaining water", $"{r.RemainingWaterVolume:N1} m³");
            var total = r.BedRemovedVolume + r.BedAddedVolume + r.SuspendedVolume + r.ExportedVolume;
            DrawInspectorMetric("Sediment residual / relative", $"{r.SedimentResidualVolume:G5} m³ / {(total == 0d ? 0d : r.SedimentResidualVolume / total):P4}");
            DrawInspectorMetric("Build time / payload", $"{r.Seconds:F1} s / {g.PayloadBytes / 1073741824d:F2} GiB");
            DrawInspectorMetric("Checkpoint", _hydraulicStatus ?? "Saved");
            if (r.ChangedLandSamples == 0) HydrologyCaption("No land elevation changes were produced.");
            HydrologyCaption("Thermal erosion and final drainage conditioning are not implemented.");
        }
    }
}
