using System;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
        private bool ErosionStage => _selectedStage == PipelineStage.Erosion;
        private int _edenSelection = -1, _edenToken;
        private bool _edenPending, _edenDiagnostic, _edenDiagnosticRepeated, _edenPublished, _showEdenResult = true;
        private WorldEdenErosion.Settings _edenDraft = WorldEdenErosion.Settings.Default, _edenSettings, _edenGateSettings;
        private WorldEdenErosion _worldEden;
        private Texture2D _edenPreview;
        private WorldEdenErosion.BuildOperation _edenBuild;
        private WorldPipelineCheckpoints.EdenTransaction _edenTransaction;
        private NativeEdenErosion _edenRun;
        private ErosionMemoryGuard _edenGuard;
        private WorldTerrainRefinement _edenInput, _edenGateInput;
        private TerrainFeatureDocument _edenFeatures;
        private DepressionTreatmentOverrides _edenOverrides;
        private ErosionMemoryGuard.Sample _edenFirstDiagnosticSample;
        private UnityEngine.Rendering.GraphicsDeviceType _edenGateDevice;
        private string _edenGateDeviceName, _edenError, _edenReport, _edenMemory, _edenStatus, _edenFirstDiagnosticReport;
        private WorldTerrainRefinement _edenAdmissionInput;
        private WorldEdenErosion.Settings _edenAdmissionSettings;
        private long _edenRequiredBytes, _edenAvailableBytes;
        private string _edenAdmissionError;
        private string EdenParentKey => RefinementCurrent ? _worldRefinement.GenerationID : null;
        private bool EdenCurrent => _worldEden != null && EdenParentKey != null
            && ReferenceEquals(_worldEden.Input, _worldRefinement) && _worldEden.ParentKey == EdenParentKey;
        private Texture2D EdenMapPreview => EdenCurrent && _showEdenResult ? _edenPreview : RefinementMapPreview;
        private bool EdenGateMatches => _edenGateInput != null && ReferenceEquals(_edenGateInput, _worldRefinement)
            && _edenGateSettings.Equals(_edenDraft) && _edenGateDevice == SystemInfo.graphicsDeviceType
            && _edenGateDeviceName == SystemInfo.graphicsDeviceName;
        private void ClearEdenGate() { _edenGateInput = null; _edenGateDeviceName = null; }

        private void CheckEdenDisk(ResampledHeightfields grid, WorldEdenErosion.WindowLayout layout, out long required, out long available)
        {
            var blocks = checked((long)grid.BlocksX * grid.BlocksZ);
            required = checked(layout.Count * layout.Side * layout.Side * 4L + grid.PayloadBytes
                + 5L * grid.PreviewWidth * grid.PreviewDepth + 512L * blocks + 64L * 1024 * 1024);
            available = Checkpoints.RefinementAvailableBytes;
            if (blocks + 1 > WorldPipelineCheckpoints.RefinementMaxFiles) throw new InvalidOperationException("EDEN checkpoint exceeds catalog capacity.");
            if (available < required) throw new InvalidOperationException("Insufficient disk space for EDEN scratch and output.");
        }
        private void CheckEdenAdmission(WorldTerrainRefinement input, WorldEdenErosion.WindowLayout layout)
        {
            _edenAdmissionInput = input; _edenAdmissionSettings = _edenDraft; _edenAdmissionError = null;
            try { CheckEdenDisk(input.Grid, layout, out _edenRequiredBytes, out _edenAvailableBytes); }
            catch (Exception e) { _edenAdmissionError = e.Message; }
        }

        private void StartEden(bool diagnostic)
        {
            if (IsBusy || EdenParentKey == null || EditorApplication.isPlayingOrWillChangePlaymode) return;
            if (SessionState.GetBool(ErosionMemoryGuard.SAFETY_FAULT, false)) { _edenError = "Erosion safety fault: restart the editor before retrying."; return; }
            if (!diagnostic && !EdenGateMatches) return;
            if (diagnostic) ClearEdenGate();
            _edenInput = _worldRefinement; _edenSettings = _edenDraft; _edenFeatures = _featureDocument; _edenOverrides = _treatmentOverrides;
            _edenDiagnostic = diagnostic; _edenDiagnosticRepeated = _edenPublished = false; _edenFirstDiagnosticReport = null;
            try
            {
                _edenFeatures.EnsureUnchangedForTreatment(); _edenOverrides.EnsureUnchanged();
                var grid = _edenInput.Grid; var layout = new WorldEdenErosion.WindowLayout(grid);
                WorldEdenErosion.EstimateWorkspace(grid, layout, out var total, out var gpu);
                if (!diagnostic) CheckEdenDisk(grid, layout, out _, out _);
                _edenToken = ++_actionToken; _viewport?.CancelInteraction();
                _edenGuard = new ErosionMemoryGuard(total, gpu); _edenReport = "Before: " + _edenGuard.Report();
                if (diagnostic)
                {
                    _edenRun = new NativeEdenErosion(_edenInput, _edenSettings.Solver, layout.Side, _edenGuard);
                    layout.GetOrigin((long)(layout.CountZ / 2) * layout.CountX + layout.CountX / 2, out var x, out var z);
                    _edenRun.BeginRegion(x, z); _edenRun.BeginDiagnostic();
                }
                else
                {
                    _edenTransaction = Checkpoints.BeginEden(EdenParentKey);
                    _edenBuild = new WorldEdenErosion.BuildOperation(_edenInput, _edenSettings, EdenParentKey,
                        _edenTransaction.ID, _edenTransaction.DirectoryPath, _edenGuard);
                }
                _edenPending = true; _edenError = null;
                EditorApplication.update += TickEden; AssemblyReloadEvents.beforeAssemblyReload += StopEdenForReload;
            }
            catch (Exception e) { EndEden(e.Message, true); }
        }

        private bool EdenRunCurrent => this != null && _edenPending && _edenToken == _actionToken && RefinementCurrent
            && ReferenceEquals(_edenInput, _worldRefinement) && ReferenceEquals(_edenFeatures, _featureDocument)
            && ReferenceEquals(_edenOverrides, _treatmentOverrides) && _edenSettings.Equals(_edenDraft)
            && !EditorApplication.isPlayingOrWillChangePlaymode;
        private void TickEden()
        {
            try
            {
                if (!EdenRunCurrent) throw new OperationCanceledException("EDEN input changed.");
                _edenGuard.Check("EDEN update");
                if (_edenDiagnostic)
                {
                    if (!_edenRun.Step()) { Repaint(); return; }
                    var report = _edenRun.CompleteDiagnostic();
                    if (!_edenDiagnosticRepeated)
                    {
                        _edenFirstDiagnosticReport = report; _edenFirstDiagnosticSample = _edenGuard.Last; _edenDiagnosticRepeated = true;
                        var x = _edenRun.X; var z = _edenRun.Z; _edenRun.BeginRegion(x, z); _edenRun.BeginDiagnostic(); return;
                    }
                    if (report != _edenFirstDiagnosticReport || _edenGuard.Last.Private - _edenFirstDiagnosticSample.Private > 128 * ErosionMemoryGuard.MIB
                        || _edenGuard.Last.Handles - _edenFirstDiagnosticSample.Handles > 256)
                        throw new InvalidOperationException("Repeated EDEN diagnostic failed hash or growth checks.");
                    _edenRun.Dispose(); if (_edenRun.SynchronizationFailed) throw new InvalidOperationException("EDEN GPU release failed.");
                    _edenGuard.Check("EDEN diagnostic disposed");
                    if (!EdenRunCurrent) throw new OperationCanceledException("EDEN input changed.");
                    _edenFeatures.EnsureUnchangedForTreatment(); _edenOverrides.EnsureUnchanged();
                    _edenGateInput = _edenInput; _edenGateSettings = _edenSettings; _edenGateDevice = SystemInfo.graphicsDeviceType;
                    _edenGateDeviceName = SystemInfo.graphicsDeviceName; _edenReport += "\n" + report;
                }
                else
                {
                    if (!_edenBuild.Step()) { Repaint(); return; }
                    PublishEden();
                }
                EndEden(null, false);
            }
            catch (Exception e) { EndEden(e.Message, true); }
        }

        private void PublishEden()
        {
            WorldEdenErosion result = null; Texture2D preview = null;
            try
            {
                result = _edenBuild.Finish(out var heights, out var types); _edenBuild.Dispose();
                if (_edenBuild.SynchronizationFailed) throw new InvalidOperationException("EDEN GPU synchronization or release failed.");
                _edenGuard.Check("before EDEN preview texture"); preview = CreateResampledPreview(result.Grid, heights, types, 1);
                _edenGuard.Check("after EDEN preview texture");
                if (!EdenRunCurrent) throw new OperationCanceledException("EDEN input changed.");
                _edenFeatures.EnsureUnchangedForTreatment(); _edenOverrides.EnsureUnchanged();
                _edenTransaction.Commit(writer => result.WriteCheckpoint(writer, heights, types), () => _edenGuard.Check("EDEN catalog"));
                _edenPublished = true;
                var old = _worldEden; var oldPreview = _edenPreview;
                _worldEden = result; _edenPreview = preview; result = null; preview = null;
                if (_nativeTerracePreview != null && _nativeTerracePreview.IsEden) CloseNativeTerracePreview();
                _edenError = null; _edenStatus = "Saved"; _showEdenResult = true;
                old?.Dispose(); if (oldPreview != null) DestroyImmediate(oldPreview);
                _edenTransaction.Dispose(); _edenTransaction = null; Checkpoints.Prune();
            }
            finally { result?.Dispose(); if (preview != null) DestroyImmediate(preview); }
        }

        private void EndEden(string error, bool failed)
        {
            EditorApplication.update -= TickEden; AssemblyReloadEvents.beforeAssemblyReload -= StopEdenForReload;
            try
            {
                try { _edenRun?.Dispose(); _edenBuild?.Dispose(); } catch (Exception e) { failed = true; error = e.Message; }
                try { _edenTransaction?.Dispose(); } catch (Exception e) { failed = true; error = e.Message; }
                if (_edenGuard != null)
                {
                    if (!_edenPublished)
                    {
                        try { _edenGuard.Check("after EDEN disposal"); }
                        catch (Exception e) { failed = true; error = e.Message; }
                    }
                    if ((_edenRun?.SynchronizationFailed ?? false) || (_edenBuild?.SynchronizationFailed ?? false) || _edenGuard.RuntimeFault)
                    { SessionState.SetBool(ErosionMemoryGuard.SAFETY_FAULT, true); failed = true; error ??= "EDEN safety fault; restart the editor."; }
                    _edenReport += $"\nAfter: {_edenGuard.Report()} GPU {(_edenRun?.GpuBytes ?? _edenBuild?.GpuBytes ?? 0) / (double)ErosionMemoryGuard.MIB:F1} MiB, buffers {_edenRun?.CreatedBuffers ?? _edenBuild?.CreatedBuffers ?? 0}.";
                }
                if (failed) ClearEdenGate(); _edenError = error;
            }
            finally
            {
                try { _edenGuard?.Dispose(); }
                finally { _edenGuard = null; _edenRun = null; _edenBuild = null; _edenTransaction = null; _edenPending = false; _edenInput = null; _edenFeatures = null; _edenOverrides = null; Repaint(); }
            }
        }
        private void CancelEden(string reason) { if (_edenPending || _edenRun != null || _edenBuild != null || _edenGuard != null) EndEden(reason, true); }
        private void StopEdenForReload() => CancelEden("Assembly reload");
        private void ErosionPlayModeChanged(PlayModeStateChange state)
        { if (state == PlayModeStateChange.ExitingEditMode) { CancelEden("Leaving edit mode"); ClearEdenGate(); } }

        private void ReleaseWorldEden()
        {
            CancelEden("Refinement released"); ClearEdenGate();
            if (_nativeTerracePreview != null && _nativeTerracePreview.IsEden) CloseNativeTerracePreview();
            _worldEden?.Dispose(); _worldEden = null; if (_edenPreview != null) DestroyImmediate(_edenPreview);
            _edenPreview = null; _edenSelection = -1; _edenStatus = _edenError = null; _showEdenResult = true;
            _edenAdmissionInput = null; _edenAdmissionError = null;
        }
        private void RestoreWorldEden()
        {
            var parent = EdenParentKey; if (parent == null) return;
            WorldEdenErosion result = null; Texture2D preview = null;
            try
            {
                _featureDocument.EnsureUnchangedForTreatment(); _treatmentOverrides.EnsureUnchanged();
                var directory = Checkpoints.OpenEden(parent, out var id); if (directory == null) { _edenStatus = "Not saved or stale"; return; }
                float[] heights = null; byte[] types = null;
                ReadState(directory, reader => result = WorldEdenErosion.ReadCheckpoint(_worldRefinement, parent, id, directory, reader, out heights, out types));
                preview = CreateResampledPreview(result.Grid, heights, types, 1); ReleaseWorldEden();
                _worldEden = result; _edenPreview = preview; result = null; preview = null; _edenDraft = _worldEden.Applied; _edenStatus = "Restored";
            }
            catch (Exception e) { _edenStatus = "EDEN restore failed"; _edenError = e.Message; }
            finally { result?.Dispose(); if (preview != null) DestroyImmediate(preview); EditorUtility.ClearProgressBar(); }
        }

        private void EdenClick(double x, double z, double metresPerPixel)
        {
            if (!EdenCurrent) return;
            var g = _worldRefinement.Grid; var m = _worldRefinement.Input.Input.Input.Morphology;
            if (x < g.MinX || z < g.MinZ || x > g.MinX + (g.Width - 1d) * g.Spacing || z > g.MinZ + (g.Depth - 1d) * g.Spacing) return;
            var cx = Math.Min(m.Width - 1, (int)Math.Floor((x - g.MinX) / TerrainMorphology.CELL_SIZE));
            var cz = Math.Min(m.Depth - 1, (int)Math.Floor((z - g.MinZ) / TerrainMorphology.CELL_SIZE));
            _edenSelection = cz * m.Width + cx; Repaint();
        }

        private void DrawEdenControls()
        {
            DrawInspectorHeading("World EDEN erosion");
            DrawInspectorMetric("Refinement", EdenParentKey ?? "Not available");
            DrawInspectorMetric("EDEN generation", EdenCurrent ? _worldEden.GenerationID : "Not saved");
            if (_edenStatus != null) DrawInspectorMetric("Checkpoint", _edenStatus);
            using (new EditorGUI.DisabledScope(IsBusy))
            {
                var s = _edenDraft.Solver;
                var seed = EditorGUILayout.IntField("Seed", s.Seed);
                var percent = EditorGUILayout.IntSlider("Particles (%)", s.ParticlePercent, 1, 100);
                var lower = EditorGUILayout.Slider("Maximum lowering (m)", s.MaximumLowering, 0f, 64f);
                var raise = EditorGUILayout.Slider("Maximum raising (m)", s.MaximumRaising, 0f, 64f);
                var mountain = EditorGUILayout.Slider("Mountain height (m)", _edenDraft.MountainHeight, 0f, 8000f);
                var peak = EditorGUILayout.Slider("Peak height (m)", Mathf.Max(_edenDraft.PeakHeight, mountain + 50f), mountain + 50f, 10000f);
                var slope = EditorGUILayout.Slider("Mountain slope (°)", _edenDraft.MountainSlope, 0f, 60f);
                var peakSlope = EditorGUILayout.Slider("Peak slope (°)", Mathf.Max(_edenDraft.PeakSlope, slope + 5f), slope + 5f, 85f);
                _edenDraft = new WorldEdenErosion.Settings(new NativeEdenErosion.Settings(seed, percent, lower, raise), mountain, peak, slope, peakSlope);
                if (GUILayout.Button("Check memory availability"))
                {
                    try { var m = ErosionMemoryGuard.Inspect(); _edenMemory = $"Commit headroom {m.Headroom / ErosionMemoryGuard.MIB:N0} MiB; available RAM {m.Available / ErosionMemoryGuard.MIB:N0} MiB."; }
                    catch (Exception e) { _edenMemory = e.Message; }
                }
            }
            if (!string.IsNullOrEmpty(_edenMemory)) EditorGUILayout.LabelField(_edenMemory, EditorStyles.wordWrappedMiniLabel);
            var valid = false; var diskValid = false;
            if (RefinementCurrent)
            {
                try
                {
                    var grid = _worldRefinement.Grid; var layout = new WorldEdenErosion.WindowLayout(grid);
                    WorldEdenErosion.EstimateWorkspace(grid, layout, out var total, out var gpu);
                    valid = true;
                    DrawInspectorMetric("Native grid", $"{grid.Width:N0} × {grid.Depth:N0}; {grid.Spacing} m spacing");
                    DrawInspectorMetric("Windows", $"{layout.Count:N0}; {(layout.Side - 1) * grid.Spacing:N0} m extent; {layout.Stride * grid.Spacing:N0} m stride");
                    DrawInspectorMetric("Workspace", $"{total / (double)ErosionMemoryGuard.MIB:F1} MiB; GPU {gpu / (double)ErosionMemoryGuard.MIB:F1} MiB");
                    if (!ReferenceEquals(_edenAdmissionInput, _worldRefinement) || !_edenAdmissionSettings.Equals(_edenDraft))
                        CheckEdenAdmission(_worldRefinement, layout);
                    diskValid = _edenAdmissionError == null;
                    DrawInspectorMetric("Disk required / available", $"{_edenRequiredBytes / (double)ErosionMemoryGuard.MIB:N0} / {_edenAvailableBytes / (double)ErosionMemoryGuard.MIB:N0} MiB");
                    if (!diskValid) EditorGUILayout.HelpBox(_edenAdmissionError, MessageType.Warning);
                    using (new EditorGUI.DisabledScope(IsBusy))
                        if (GUILayout.Button("Retry disk admission")) CheckEdenAdmission(_worldRefinement, layout);
                    long particles = 0, dispatches = 0;
                    for (var kind = 0; kind < 3; kind++) foreach (var pass in EdenErosionProfile.Create((EdenErosionProfile.Kind)kind))
                    {
                        if (pass.Count > 0) { var count = (pass.Count * _edenDraft.Solver.ParticlePercent + 99L) / 100; particles += count; dispatches += 3 * ((count + 255) / 256); }
                        else dispatches += pass.Repetitions;
                    }
                    DrawInspectorMetric("Upper-bound workload", $"{checked(particles * layout.Count):N0} particles; {checked(dispatches * layout.Count):N0} dispatches");
                    DrawInspectorMetric("Profiles", "Peak, mountain slope and basin slope; 257 / 513 / 1025 hydraulic levels, original terrace, wind, smoothing and sharpening.");
                }
                catch (Exception e) { EditorGUILayout.HelpBox(e.Message, MessageType.Warning); }
            }
            using (new EditorGUI.DisabledScope(IsBusy || !valid || SessionState.GetBool(ErosionMemoryGuard.SAFETY_FAULT, false)))
            {
                if (GUILayout.Button("Test EDEN workspace")) StartEden(true);
                using (new EditorGUI.DisabledScope(!EdenGateMatches || !diskValid)) if (GUILayout.Button("Apply / Rebuild world EDEN erosion")) StartEden(false);
            }
            if (_edenPending)
            {
                EditorGUILayout.LabelField(_edenDiagnostic ? _edenRun.ProgressText : _edenBuild.ProgressText, EditorStyles.wordWrappedLabel);
                if (GUILayout.Button("Cancel EDEN operation")) CancelEden("EDEN operation canceled.");
            }
            if (EdenCurrent)
            {
                var applied = _worldEden.Applied;
                DrawInspectorMetric("Applied settings", $"Seed {applied.Solver.Seed}; {applied.Solver.ParticlePercent}%; lower / raise {applied.Solver.MaximumLowering:F1} / {applied.Solver.MaximumRaising:F1} m; mountain / peak {applied.MountainHeight:F0} / {applied.PeakHeight:F0} m, {applied.MountainSlope:F1} / {applied.PeakSlope:F1}°");
                _showEdenResult = GUILayout.Toolbar(_showEdenResult ? 1 : 0, new[] { "Refined input", "EDEN result" }) == 1;
                using (new EditorGUI.DisabledScope(IsBusy || _edenSelection < 0))
                    if (GUILayout.Button("Inspect selected area in 3D"))
                    {
                        CloseNativeTerracePreview(); var result = _worldEden;
                        try { _nativeTerracePreview = NativeTerracePreviewWindow.OpenEden(this, result, _edenSelection,
                            () => this != null && EdenCurrent && ReferenceEquals(result, _worldEden) && !EditorApplication.isPlayingOrWillChangePlaymode); }
                        catch (Exception e) { _edenError = e.Message; }
                    }
            }
        }
        private void DrawEdenDiagnostics()
        {
            DrawInspectorHeading("EDEN diagnostics");
            EditorGUILayout.LabelField(EdenGateMatches ? "Workspace diagnostic passed for current settings." : "Workspace diagnostic required for current settings.", EditorStyles.wordWrappedLabel);
            if (EdenCurrent)
            {
                var r = _worldEden;
                DrawInspectorMetric("Generation", r.GenerationID);
                DrawInspectorMetric("Changed land samples", $"{r.ChangedLandSamples:N0}");
                DrawInspectorMetric("Peak / mountain / basin windows", $"{r.PeakWindows:N0} / {r.MountainWindows:N0} / {r.BasinWindows:N0}");
                DrawInspectorMetric("Mean / max lower / raise", $"{r.MeanAbsoluteDisplacement:F3} / {r.MaximumLowering:F3} / {r.MaximumRaising:F3} m");
                DrawInspectorMetric("Build time / payload", $"{r.Seconds:F1}s / {r.Grid.PayloadBytes / (double)ErosionMemoryGuard.MIB:F1} MiB");
            }
            if (!string.IsNullOrEmpty(_edenReport)) EditorGUILayout.LabelField(_edenReport, EditorStyles.wordWrappedLabel);
            if (_edenPending) EditorGUILayout.LabelField(_edenDiagnostic ? _edenRun.ProgressText : _edenBuild.ProgressText, EditorStyles.wordWrappedLabel);
        }
    }
}
