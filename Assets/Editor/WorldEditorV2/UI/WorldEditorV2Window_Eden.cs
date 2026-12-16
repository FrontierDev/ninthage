using System;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
        private bool ErosionStage => _selectedStage == PipelineStage.Erosion;
        private int _edenSelection = -1;
        private bool _edenPending, _edenDiagnostic;
        private NativeEdenErosion.Settings _edenDraft = NativeEdenErosion.Settings.Default;
        private EdenErosionProfile.Kind _edenProfile = EdenErosionProfile.Kind.MountainSlope, _edenRunProfile, _edenGateProfile;
        private int _edenExtent = 2048, _edenRunExtent, _edenGateExtent;
        private bool _edenDiagnosticRepeated;
        private string _edenFirstDiagnosticReport;
        private ErosionMemoryGuard.Sample _edenFirstDiagnosticSample;
        private NativeEdenErosion _edenRun;
        private ErosionMemoryGuard _edenGuard;
        private WorldTerrainRefinement _edenInput, _edenGateInput;
        private TerrainFeatureDocument _edenFeatures;
        private DepressionTreatmentOverrides _edenOverrides;
        private NativeEdenErosion.Settings _edenSettings, _edenGateSettings;
        private int _edenToken, _edenCell, _edenGateCell;
        private UnityEngine.Rendering.GraphicsDeviceType _edenGateDevice;
        private string _edenGateDeviceName, _edenError, _edenReport, _edenMemory;

        private bool EdenGateMatches => _edenGateInput != null && ReferenceEquals(_edenGateInput, _worldRefinement)
            && _edenGateCell == _edenSelection && _edenGateSettings.Equals(_edenDraft)
            && _edenGateProfile == _edenProfile && _edenGateExtent == _edenExtent
            && _edenGateDevice == SystemInfo.graphicsDeviceType && _edenGateDeviceName == SystemInfo.graphicsDeviceName;
        private void ClearEdenGate() { _edenGateInput = null; _edenGateDeviceName = null; }

        private void StartEden(bool diagnostic)
        {
            if (!RefinementCurrent || _edenSelection < 0 || IsBusy || EditorApplication.isPlayingOrWillChangePlaymode) return;
            if (SessionState.GetBool(ErosionMemoryGuard.SAFETY_FAULT, false)) { _edenError = "GPU safety fault: restart the editor before retrying."; return; }
            if (!diagnostic && !EdenGateMatches) return;
            if (diagnostic) ClearEdenGate();
            _edenInput = _worldRefinement; _edenCell = _edenSelection; _edenSettings = _edenDraft;
            _edenRunProfile = _edenProfile; _edenRunExtent = _edenExtent;
            _edenDiagnosticRepeated = false; _edenFirstDiagnosticReport = null;
            _edenFeatures = _featureDocument; _edenOverrides = _treatmentOverrides; _edenDiagnostic = diagnostic;
            try
            {
                _edenFeatures.EnsureUnchangedForTreatment(); _edenOverrides.EnsureUnchanged();
                NativeEdenErosion.Region(_edenInput, _edenCell, _edenRunExtent, out var x, out var z, out var side);
                NativeEdenErosion.EstimateWorkspace(side, out var total, out var gpu);
                _edenToken = ++_actionToken; _viewport?.CancelInteraction(); CloseNativeTerracePreview();
                _edenGuard = new ErosionMemoryGuard(total, gpu);
                _edenReport = "Before: " + _edenGuard.Report();
                _edenRun = new NativeEdenErosion(_edenInput, _edenSettings, side, _edenGuard);
                _edenRun.BeginRegion(x, z);
                if (diagnostic) _edenRun.BeginDiagnostic(); else _edenRun.BeginProfile(_edenRunProfile);
                _edenPending = true; _edenError = null;
                EditorApplication.update += TickEden; AssemblyReloadEvents.beforeAssemblyReload += StopEdenForReload;
            }
            catch (Exception e) { EndEden(e.Message, true); }
        }

        private bool EdenRunCurrent => this != null && _edenPending && _edenToken == _actionToken && RefinementCurrent
            && ReferenceEquals(_edenInput, _worldRefinement) && ReferenceEquals(_edenFeatures, _featureDocument)
            && ReferenceEquals(_edenOverrides, _treatmentOverrides) && _edenCell == _edenSelection
            && _edenSettings.Equals(_edenDraft) && _edenRunProfile == _edenProfile && _edenRunExtent == _edenExtent
            && !EditorApplication.isPlayingOrWillChangePlaymode;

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
            string diagnosticReport = null;
            if (_edenDiagnostic)
            {
                diagnosticReport = run.CompleteDiagnostic();
                if (!_edenDiagnosticRepeated)
                {
                    _edenFirstDiagnosticReport = diagnosticReport; _edenFirstDiagnosticSample = _edenGuard.Last;
                    _edenDiagnosticRepeated = true;
                    run.BeginRegion(x, z); run.BeginDiagnostic();
                    return;
                }
                if (diagnosticReport != _edenFirstDiagnosticReport)
                    throw new InvalidOperationException("Repeated EDEN workspace diagnostic differs.");
                if (_edenGuard.Last.Private - _edenFirstDiagnosticSample.Private > 128 * ErosionMemoryGuard.MIB
                    || _edenGuard.Last.Handles - _edenFirstDiagnosticSample.Handles > 256)
                    throw new InvalidOperationException("Repeated EDEN workspace diagnostic exceeded memory or handle growth limits.");
            }
            else
            {
                var count = checked(side * side);
                before = new float[count]; after = new float[count]; types = new byte[count];
                run.CopyBaseline(before, types); run.CopyResult(after);
                _edenReport += "\n" + run.ResultReport;
            }
            run.Dispose();
            if (run.SynchronizationFailed) throw new InvalidOperationException("EDEN GPU synchronization or release failed.");
            _edenGuard.Check("EDEN workspace disposed");
            if (!EdenRunCurrent) throw new OperationCanceledException("EDEN preview input changed.");
            _edenFeatures.EnsureUnchangedForTreatment(); _edenOverrides.EnsureUnchanged();
            if (_edenDiagnostic)
            {
                _edenGateInput = input; _edenGateCell = cell; _edenGateSettings = settings;
                _edenGateProfile = _edenRunProfile; _edenGateExtent = _edenRunExtent;
                _edenGateDevice = SystemInfo.graphicsDeviceType; _edenGateDeviceName = SystemInfo.graphicsDeviceName;
                _edenReport += "\n" + diagnosticReport;
            }
            else
            {
                _edenGuard.Check("before EDEN preview mesh");
                _nativeTerracePreview = NativeTerracePreviewWindow.OpenEden(this, input, cell, x, z, side, settings, _edenRunProfile, scale, before, after, types,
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
                    { SessionState.SetBool(ErosionMemoryGuard.SAFETY_FAULT, true); failed = true; error ??= "EDEN safety fault; restart the editor."; }
                    _edenReport += $"\nAfter: {_edenGuard.Report()} GPU {(_edenRun?.GpuBytes ?? 0) / (double)ErosionMemoryGuard.MIB:F1} MiB, buffers {_edenRun?.CreatedBuffers ?? 0}.";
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

        private void ErosionPlayModeChanged(PlayModeStateChange state)
        {
            if (state != PlayModeStateChange.ExitingEditMode) return;
            CancelEden("Leaving edit mode");
            ClearEdenGate();
        }

        private void EdenClick(double x, double z, double metresPerPixel)
        {
            if (!RefinementCurrent) return;
            var g = _worldRefinement.Grid;
            var m = _worldRefinement.Input.Input.Input.Morphology;
            if (x < g.MinX || z < g.MinZ || x > g.MinX + (g.Width - 1d) * g.Spacing
                || z > g.MinZ + (g.Depth - 1d) * g.Spacing) return;
            var cx = Math.Min(m.Width - 1, (int)Math.Floor((x - g.MinX) / TerrainMorphology.CELL_SIZE));
            var cz = Math.Min(m.Depth - 1, (int)Math.Floor((z - g.MinZ) / TerrainMorphology.CELL_SIZE));
            _edenSelection = cz * m.Width + cx;
            Repaint();
        }

        private void DrawEdenControls()
        {
            DrawInspectorHeading("EDEN regional preview");
            EditorGUILayout.HelpBox("Experimental regional preview; does not change saved world terrain. Select a map cell.", MessageType.Info);
            using (new EditorGUI.DisabledScope(IsBusy))
            {
                _edenProfile = (EdenErosionProfile.Kind)EditorGUILayout.EnumPopup("Profile", _edenProfile);
                var seed = EditorGUILayout.IntField("Seed", _edenDraft.Seed);
                var extents = new[] { 512, 1024, 2048, 4096 };
                var extentIndex = Array.IndexOf(extents, _edenExtent);
                extentIndex = EditorGUILayout.Popup("Extent", extentIndex, new[] { "512 m", "1024 m", "2048 m", "4096 m" });
                var percent = EditorGUILayout.IntSlider("Particles (%)", _edenDraft.ParticlePercent, 1, 100);
                var lower = EditorGUILayout.Slider("Maximum lowering (m)", _edenDraft.MaximumLowering, 0f, 64f);
                var raise = EditorGUILayout.Slider("Maximum raising (m)", _edenDraft.MaximumRaising, 0f, 64f);
                _edenExtent = extents[extentIndex];
                _edenDraft = new NativeEdenErosion.Settings(seed, percent, lower, raise);
                if (GUILayout.Button("Check memory availability"))
                {
                    try { var s = ErosionMemoryGuard.Inspect(); _edenMemory = $"Commit headroom {s.Headroom / ErosionMemoryGuard.MIB:N0} MiB; available RAM {s.Available / ErosionMemoryGuard.MIB:N0} MiB."; }
                    catch (Exception e) { _edenMemory = e.Message; }
                }
            }
            if (!string.IsNullOrEmpty(_edenMemory)) EditorGUILayout.LabelField(_edenMemory, EditorStyles.wordWrappedMiniLabel);
            var valid = false;
            if (RefinementCurrent && _edenSelection >= 0)
            {
                try
                {
                    NativeEdenErosion.Region(_worldRefinement, _edenSelection, _edenExtent, out _, out _, out var side);
                    NativeEdenErosion.EstimateWorkspace(side, out var total, out var gpu); valid = true;
                    var grid = _worldRefinement.Grid;
                    DrawInspectorMetric("Native samples", $"{side} x {side}; {(side - 1) * grid.Spacing} m");
                    DrawInspectorMetric("Normalization", $"origin {grid.MinElevation:F1} m, scale {Math.Max(1d, Math.Max((double)grid.MaxElevation - grid.MinElevation, Math.Max(_edenDraft.MaximumLowering, _edenDraft.MaximumRaising))):F1} m");
                    DrawInspectorMetric("Workspace estimate", $"{total / (double)ErosionMemoryGuard.MIB:F1} MiB; GPU {gpu / (double)ErosionMemoryGuard.MIB:F1} MiB");
                    DrawInspectorMetric("Simulation", "257 / 513 / 1025 samples; 100,000 / 200,000 / 400,000 hydraulic particles at 100%");
                    foreach (var pass in EdenErosionProfile.Create(_edenProfile))
                        if (pass.Count > 0) EditorGUILayout.LabelField($"{pass.Operation} {pass.Resolution}: {pass.Count:N0} nominal, {(pass.Count * _edenDraft.ParticlePercent + 99) / 100:N0} scaled", EditorStyles.wordWrappedMiniLabel);
                }
                catch (Exception e) { EditorGUILayout.HelpBox(e.Message, MessageType.Warning); }
            }
            using (new EditorGUI.DisabledScope(IsBusy || !valid || SessionState.GetBool(ErosionMemoryGuard.SAFETY_FAULT, false)))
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
