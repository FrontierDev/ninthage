using System;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
        private int _erosionOperation;
        private bool EdenStage => ErosionStage && _erosionOperation == 1;
        private bool _edenPending, _edenDiagnostic;
        private NativeEdenErosion.Settings _edenDraft = NativeEdenErosion.Settings.Default;
        private NativeEdenErosion _edenRun;
        private HydraulicMemoryGuard _edenGuard;
        private WorldTerrainRefinement _edenInput, _edenGateInput;
        private TerrainFeatureDocument _edenFeatures;
        private DepressionTreatmentOverrides _edenOverrides;
        private NativeEdenErosion.Settings _edenSettings, _edenGateSettings;
        private int _edenToken, _edenCell, _edenGateCell;
        private UnityEngine.Rendering.GraphicsDeviceType _edenGateDevice;
        private string _edenGateDeviceName, _edenError, _edenReport, _edenMemory;

        private bool EdenGateMatches => _edenGateInput != null && ReferenceEquals(_edenGateInput, _worldRefinement)
            && _edenGateCell == _hydraulicSelection && _edenGateSettings.Equals(_edenDraft)
            && _edenGateDevice == SystemInfo.graphicsDeviceType && _edenGateDeviceName == SystemInfo.graphicsDeviceName;
        private void ClearEdenGate() { _edenGateInput = null; _edenGateDeviceName = null; }

        private void StartEden(bool diagnostic)
        {
            if (!RefinementCurrent || _hydraulicSelection < 0 || IsBusy || EditorApplication.isPlayingOrWillChangePlaymode) return;
            if (SessionState.GetBool(HYDRAULIC_FAULT, false)) { _edenError = "GPU safety fault: restart the editor before retrying."; return; }
            if (!diagnostic && !EdenGateMatches) return;
            if (diagnostic) ClearEdenGate();
            _edenInput = _worldRefinement; _edenCell = _hydraulicSelection; _edenSettings = _edenDraft;
            _edenFeatures = _featureDocument; _edenOverrides = _treatmentOverrides; _edenDiagnostic = diagnostic;
            try
            {
                _edenFeatures.EnsureUnchangedForTreatment(); _edenOverrides.EnsureUnchanged();
                NativeEdenErosion.Region(_edenInput, _edenCell, _edenSettings, out _, out _, out var side);
                NativeEdenErosion.EstimateWorkspace(side, out var total, out var gpu);
                _edenToken = ++_actionToken; _viewport?.CancelInteraction(); CloseNativeTerracePreview();
                _edenGuard = new HydraulicMemoryGuard(total, gpu);
                _edenReport = "Before: " + _edenGuard.Report();
                _edenRun = new NativeEdenErosion(_edenInput, _edenCell, _edenSettings, _edenGuard, diagnostic);
                _edenPending = true; _edenError = null;
                EditorApplication.update += TickEden; AssemblyReloadEvents.beforeAssemblyReload += StopEdenForReload;
            }
            catch (Exception e) { EndEden(e.Message, true); }
        }

        private bool EdenRunCurrent => this != null && _edenPending && _edenToken == _actionToken && RefinementCurrent
            && ReferenceEquals(_edenInput, _worldRefinement) && ReferenceEquals(_edenFeatures, _featureDocument)
            && ReferenceEquals(_edenOverrides, _treatmentOverrides) && _edenCell == _hydraulicSelection
            && _edenSettings.Equals(_edenDraft) && !EditorApplication.isPlayingOrWillChangePlaymode;

        private void TickEden()
        {
            try
            {
                if (!EdenRunCurrent) throw new OperationCanceledException("EDEN preview input changed.");
                _edenGuard.Check("EDEN update");
                if (!_edenRun.Step()) { Repaint(); return; }
                CompleteEden();
            }
            catch (Exception e) { EndEden(e.Message, true); }
        }

        private void CompleteEden()
        {
            float[] before = null, after = null; byte[] types = null;
            var run = _edenRun; var input = _edenInput; var cell = _edenCell; var settings = _edenSettings;
            var x = run.X; var z = run.Z; var side = run.Side; var scale = run.HeightScale;
            if (!_edenDiagnostic) run.Finish(out before, out after, out types);
            if (!_edenDiagnostic) _edenReport += "\n" + run.ResultReport;
            var diagnosticReport = run.DiagnosticReport;
            run.Dispose();
            if (run.SynchronizationFailed) throw new InvalidOperationException("EDEN GPU synchronization or release failed.");
            _edenGuard.Check("EDEN workspace disposed");
            if (!EdenRunCurrent) throw new OperationCanceledException("EDEN preview input changed.");
            _edenFeatures.EnsureUnchangedForTreatment(); _edenOverrides.EnsureUnchanged();
            if (_edenDiagnostic)
            {
                _edenGateInput = input; _edenGateCell = cell; _edenGateSettings = settings;
                _edenGateDevice = SystemInfo.graphicsDeviceType; _edenGateDeviceName = SystemInfo.graphicsDeviceName;
                _edenReport += "\n" + diagnosticReport;
            }
            else
            {
                _edenGuard.Check("before EDEN preview mesh");
                _nativeTerracePreview = NativeTerracePreviewWindow.OpenEden(this, input, cell, x, z, side, settings, scale, before, after, types,
                    () => this != null && RefinementCurrent && ReferenceEquals(input, _worldRefinement) && !EditorApplication.isPlayingOrWillChangePlaymode);
                _edenGuard.Check("after EDEN preview mesh");
                if (!EdenRunCurrent) throw new OperationCanceledException("EDEN preview input changed.");
                _edenFeatures.EnsureUnchangedForTreatment(); _edenOverrides.EnsureUnchanged();
            }
            EndEden(null, false);
        }

        private void EndEden(string error, bool failed)
        {
            EditorApplication.update -= TickEden; AssemblyReloadEvents.beforeAssemblyReload -= StopEdenForReload;
            try
            {
                try { _edenRun?.Dispose(); } catch (Exception e) { failed = true; error = e.Message; }
                if (_edenGuard != null)
                {
                    try { _edenGuard.Check("after EDEN disposal"); } catch (Exception e) { failed = true; error = e.Message; }
                    if ((_edenRun?.SynchronizationFailed ?? false) || _edenGuard.RuntimeFault)
                    { SessionState.SetBool(HYDRAULIC_FAULT, true); failed = true; error ??= "EDEN safety fault; restart the editor."; }
                    _edenReport += $"\nAfter: {_edenGuard.Report()} GPU {(_edenRun?.GpuBytes ?? 0) / (double)HydraulicMemoryGuard.MIB:F1} MiB, buffers {_edenRun?.CreatedBuffers ?? 0}.";
                }
                if (failed) { ClearEdenGate(); if (_nativeTerracePreview != null && _nativeTerracePreview.IsEden) CloseNativeTerracePreview(); }
                _edenError = error;
            }
            finally
            {
                try { _edenGuard?.Dispose(); }
                finally { _edenGuard = null; _edenRun = null; _edenPending = false; _edenInput = null; _edenFeatures = null; _edenOverrides = null; Repaint(); }
            }
        }
        private void CancelEden(string reason) { if (_edenPending || _edenRun != null || _edenGuard != null) EndEden(reason, true); }
        private void StopEdenForReload() => CancelEden("Assembly reload");

        private void DrawEdenControls()
        {
            DrawInspectorHeading("EDEN regional preview");
            EditorGUILayout.HelpBox("Experimental regional preview; does not change saved world terrain. Select a map cell.", MessageType.Info);
            using (new EditorGUI.DisabledScope(IsBusy))
            {
                var profile = (EdenErosionProfile.Kind)EditorGUILayout.EnumPopup("Profile", _edenDraft.Profile);
                var seed = EditorGUILayout.IntField("Seed", _edenDraft.Seed);
                var extents = new[] { 512, 1024, 2048, 4096 };
                var extentIndex = Array.IndexOf(extents, _edenDraft.Extent);
                extentIndex = EditorGUILayout.Popup("Extent", extentIndex, new[] { "512 m", "1024 m", "2048 m", "4096 m" });
                var percent = EditorGUILayout.IntSlider("Particles (%)", _edenDraft.ParticlePercent, 1, 100);
                var lower = EditorGUILayout.Slider("Maximum lowering (m)", _edenDraft.MaximumLowering, 0f, 64f);
                var raise = EditorGUILayout.Slider("Maximum raising (m)", _edenDraft.MaximumRaising, 0f, 64f);
                _edenDraft = new NativeEdenErosion.Settings(profile, seed, extents[extentIndex], percent, lower, raise);
                if (GUILayout.Button("Check memory availability"))
                {
                    try { var s = HydraulicMemoryGuard.Inspect(); _edenMemory = $"Commit headroom {s.Headroom / HydraulicMemoryGuard.MIB:N0} MiB; available RAM {s.Available / HydraulicMemoryGuard.MIB:N0} MiB."; }
                    catch (Exception e) { _edenMemory = e.Message; }
                }
            }
            if (!string.IsNullOrEmpty(_edenMemory)) EditorGUILayout.LabelField(_edenMemory, EditorStyles.wordWrappedMiniLabel);
            var valid = false;
            if (RefinementCurrent && _hydraulicSelection >= 0)
            {
                try
                {
                    NativeEdenErosion.Region(_worldRefinement, _hydraulicSelection, _edenDraft, out _, out _, out var side);
                    NativeEdenErosion.EstimateWorkspace(side, out var total, out var gpu); valid = true;
                    var grid = _worldRefinement.Grid;
                    DrawInspectorMetric("Native samples", $"{side} x {side}; {(side - 1) * grid.Spacing} m");
                    DrawInspectorMetric("Normalization", $"origin {grid.MinElevation:F1} m, scale {Math.Max(1d, Math.Max((double)grid.MaxElevation - grid.MinElevation, Math.Max(_edenDraft.MaximumLowering, _edenDraft.MaximumRaising))):F1} m");
                    DrawInspectorMetric("Workspace estimate", $"{total / (double)HydraulicMemoryGuard.MIB:F1} MiB; GPU {gpu / (double)HydraulicMemoryGuard.MIB:F1} MiB");
                    DrawInspectorMetric("Simulation", "257 / 513 / 1025 samples; 100,000 / 200,000 / 400,000 hydraulic particles at 100%");
                    foreach (var pass in EdenErosionProfile.Create(_edenDraft.Profile))
                        if (pass.Count > 0) EditorGUILayout.LabelField($"{pass.Operation} {pass.Resolution}: {pass.Count:N0} nominal, {(pass.Count * _edenDraft.ParticlePercent + 99) / 100:N0} scaled", EditorStyles.wordWrappedMiniLabel);
                }
                catch (Exception e) { EditorGUILayout.HelpBox(e.Message, MessageType.Warning); }
            }
            using (new EditorGUI.DisabledScope(IsBusy || !valid || SessionState.GetBool(HYDRAULIC_FAULT, false)))
            {
                if (GUILayout.Button("Test EDEN workspace")) StartEden(true);
                using (new EditorGUI.DisabledScope(!EdenGateMatches)) if (GUILayout.Button("Run profile preview")) StartEden(false);
            }
            if (_edenPending)
            {
                EditorGUILayout.LabelField(_edenRun.ProgressText, EditorStyles.wordWrappedLabel);
                if (GUILayout.Button("Cancel")) CancelEden("EDEN preview canceled.");
            }
        }
        private void DrawEdenDiagnostics()
        {
            DrawInspectorHeading("EDEN diagnostics");
            EditorGUILayout.LabelField(EdenGateMatches ? "Workspace gate passed for current selection." : "Workspace test required for current selection.", EditorStyles.wordWrappedLabel);
            if (!string.IsNullOrEmpty(_edenReport)) EditorGUILayout.LabelField(_edenReport, EditorStyles.wordWrappedLabel);
            if (_edenPending) EditorGUILayout.LabelField(_edenRun.ProgressText, EditorStyles.wordWrappedLabel);
        }
    }
}
