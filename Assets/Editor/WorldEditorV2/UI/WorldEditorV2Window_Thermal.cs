using System;
using System.IO;
using System.Security.Cryptography;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
        private WorldThermalErosion _worldThermal;
        private Texture2D _thermalPreview;
        private bool _thermalPending, _showThermalResult = true;
        private string _thermalError, _thermalStatus;
        private int _erosionOperation;
        private int _thermalIterations = NativeThermalErosion.Settings.Default.Iterations;
        private float _thermalStrength = NativeThermalErosion.Settings.Default.Strength;
        private float _thermalTalusAngle = NativeThermalErosion.Settings.Default.TalusAngle;
        private float _thermalMaximumLowering = NativeThermalErosion.Settings.Default.MaximumLowering;
        private float _thermalMaximumRaising = NativeThermalErosion.Settings.Default.MaximumRaising;
        private ResampledHeightfields _thermalAdmissionGrid;
        private long _thermalRequiredBytes, _thermalAvailableBytes;
        private string _thermalAdmissionError;
        private bool ThermalStage => ErosionStage && _erosionOperation == 1;
        private string ThermalParentKey => HydraulicCurrent ? _worldHydraulic.GenerationID : null;
        private bool ThermalCurrent => _worldThermal != null && ThermalParentKey != null
            && ReferenceEquals(_worldThermal.Input, _worldHydraulic) && _worldThermal.ParentKey == ThermalParentKey;
        private Texture2D ThermalMapPreview => ThermalCurrent && _showThermalResult ? _thermalPreview : HydraulicCurrent ? _hydraulicPreview : RefinementMapPreview;
        private NativeThermalErosion.Settings ThermalDraft => new(_thermalIterations, _thermalStrength, _thermalTalusAngle, _thermalMaximumLowering, _thermalMaximumRaising);
        private ThermalRun _thermalRun;
        private string _thermalDiagnosticKey, _thermalRunReport, _thermalMemoryInspection;
        private NativeThermalErosion.Settings _thermalDiagnosticSettings;
        private UnityEngine.Rendering.GraphicsDeviceType _thermalDiagnosticDevice;
        private string _thermalDiagnosticDeviceName;
        private bool _thermalSinglePassed, _thermalStressPassed;
        private long _thermalDiagnosticOrigin;

        private sealed class ThermalRun
        {
            internal HydraulicMode Mode;
            internal WorldHydraulicErosion Input;
            internal AzgaarEnvironmentalFields Environment;
            internal string Key, ClimateKey, ClimatePath;
            internal TerrainFeatureDocument Features;
            internal DepressionTreatmentOverrides Overrides;
            internal NativeThermalErosion.Settings Settings;
            internal int Token;
            internal HydraulicMemoryGuard Guard;
            internal WorldPipelineCheckpoints.ThermalTransaction Transaction;
            internal WorldThermalErosion.BuildOperation Build;
            internal NativeThermalErosion Regional;
            internal float[] Baseline, Eroded;
            internal byte[] Types, Scratch;
            internal byte[][] Hashes;
            internal DiagnosticPhase Phase;
            internal int Completed, Width, Depth;
            internal bool Published;
            internal long Origin;
            internal HydraulicMemoryGuard.Sample Core32;
            internal bool SyncFailed => (Build?.SynchronizationFailed ?? false) || (Regional?.SynchronizationFailed ?? false);
            internal int CreatedBuffers => Build?.CreatedBuffers ?? Regional?.CreatedBuffers ?? 0;
            internal long GpuBytes => Build?.GpuBytes ?? Regional?.GpuBytes ?? 0;

            internal void DisposeWorkspace()
            {
                try { Build?.Dispose(); }
                finally
                {
                    try { Regional?.Dispose(); }
                    finally { Baseline = Eroded = null; Types = Scratch = null; Hashes = null; }
                }
            }
        }

        private bool ThermalDiagnosticKeyMatches => _thermalDiagnosticKey != null && _thermalDiagnosticKey == ThermalParentKey
            && _thermalDiagnosticSettings.Equals(ThermalDraft) && _thermalDiagnosticDevice == SystemInfo.graphicsDeviceType
            && _thermalDiagnosticDeviceName == SystemInfo.graphicsDeviceName;

        private void ClearThermalDiagnosticGate()
        {
            _thermalSinglePassed = _thermalStressPassed = false; _thermalDiagnosticKey = null;
        }

        private void ResetThermalDraft()
        {
            var s = NativeThermalErosion.Settings.Default;
            _thermalIterations = s.Iterations; _thermalStrength = s.Strength; _thermalTalusAngle = s.TalusAngle;
            _thermalMaximumLowering = s.MaximumLowering; _thermalMaximumRaising = s.MaximumRaising;
        }

        private void ReleaseWorldThermalErosion()
        {
            CancelThermalOperation("Thermal input released"); ClearThermalDiagnosticGate();
            if (_nativeTerracePreview != null && _nativeTerracePreview.IsThermal) CloseNativeTerracePreview();
            _worldThermal?.Dispose(); _worldThermal = null;
            if (_thermalPreview != null) DestroyImmediate(_thermalPreview);
            _thermalPreview = null; _thermalError = _thermalStatus = null;
            _thermalAdmissionGrid = null; _thermalAdmissionError = null; _showThermalResult = true;
        }

        private void CheckThermalAdmission(ResampledHeightfields grid)
        {
            _thermalAdmissionGrid = grid; _thermalAdmissionError = null;
            try
            {
                var blocks = checked((long)grid.BlocksX * grid.BlocksZ);
                _thermalRequiredBytes = checked(grid.SampleCount * 5L + (long)grid.PreviewWidth * grid.PreviewDepth * 5L + 512L * blocks + 64L * 1024 * 1024);
                if (blocks + 1 > WorldPipelineCheckpoints.RefinementMaxFiles) throw new InvalidOperationException("Thermal checkpoint exceeds catalog capacity.");
                _thermalAvailableBytes = Checkpoints.RefinementAvailableBytes;
                if (_thermalAvailableBytes < _thermalRequiredBytes) throw new InvalidOperationException("Insufficient checkpoint disk space for thermal erosion.");
            }
            catch (Exception e) { _thermalAdmissionError = "Thermal disk admission: " + e.Message; }
        }

        private void RestoreWorldThermalErosion()
        {
            var parent = ThermalParentKey; if (parent == null) return;
            WorldThermalErosion result = null; Texture2D preview = null;
            try
            {
                _featureDocument.EnsureUnchangedForTreatment(); _treatmentOverrides.EnsureUnchanged();
                var path = Checkpoints.OpenThermal(parent, out var id);
                if (path == null) { _thermalStatus = "Not saved or stale"; return; }
                float[] heights = null; byte[] types = null;
                ReadState(path, reader => result = WorldThermalErosion.ReadCheckpoint(_worldHydraulic, parent, id, path, reader, out heights, out types));
                preview = CreateResampledPreview(result.Grid, heights, types, 1);
                ReleaseWorldThermalErosion(); _worldThermal = result; _thermalPreview = preview; result = null; preview = null;
                var s = _worldThermal.Applied; _thermalIterations = s.Iterations; _thermalStrength = s.Strength; _thermalTalusAngle = s.TalusAngle;
                _thermalMaximumLowering = s.MaximumLowering; _thermalMaximumRaising = s.MaximumRaising;
                _thermalStatus = "Restored";
            }
            catch (OperationCanceledException) { _thermalStatus = "Thermal restore canceled"; }
            catch (Exception e) { _thermalStatus = "Thermal restore failed"; _thermalError = e.Message; }
            finally { result?.Dispose(); if (preview != null) DestroyImmediate(preview); EditorUtility.ClearProgressBar(); }
        }

        private void StartThermal(HydraulicMode mode)
        {
            var key = ThermalParentKey;
            if (IsBusy || key == null || EditorApplication.isPlayingOrWillChangePlaymode) return;
            if (!ThermalDiagnosticKeyMatches) ClearThermalDiagnosticGate();
            if (SessionState.GetBool(HYDRAULIC_FAULT, false)) { _thermalError = "Thermal safety fault: restart the editor before retrying."; return; }
            if (mode == HydraulicMode.Stress && !_thermalSinglePassed || mode == HydraulicMode.World && (!_thermalSinglePassed || !_thermalStressPassed)) return;
            var run = new ThermalRun
            {
                Mode = mode, Input = _worldHydraulic, Environment = AppliedEnvironment, Key = key,
                ClimateKey = AppliedEnvironmentKey, ClimatePath = _environmentPath, Features = _featureDocument,
                Overrides = _treatmentOverrides, Settings = ThermalDraft
            };
            try
            {
                run.Features.EnsureUnchangedForTreatment(); run.Overrides.EnsureUnchanged(); VerifySavedClimate(run.ClimatePath, run.ClimateKey);
                if (mode == HydraulicMode.World)
                {
                    CheckThermalAdmission(run.Input.Grid);
                    if (_thermalAdmissionError != null) throw new InvalidOperationException(_thermalAdmissionError);
                }
                run.Token = ++_actionToken; _viewport?.CancelInteraction(); CloseNativeTerracePreview();
                var grid = run.Input.Grid; var morphology = run.Input.Input.Input.Input.Input.Morphology;
                NativeThermalErosion.EstimateWorkspace(run.Input, run.Settings, out var totalBytes, out var gpu);
                run.Guard = new HydraulicMemoryGuard(totalBytes, gpu);
                _thermalRunReport = "Before: " + run.Guard.Report();
                if (mode == HydraulicMode.World)
                {
                    run.Transaction = Checkpoints.BeginThermal(key);
                    run.Build = new WorldThermalErosion.BuildOperation(run.Input, run.Settings,
                        key, run.Transaction.ID, run.Transaction.DirectoryPath, run.Guard);
                }
                else
                {
                    run.Regional = new NativeThermalErosion(run.Input, run.Settings, run.Guard);
                    run.Baseline = new float[512 * 512]; run.Eroded = new float[512 * 512]; run.Types = new byte[512 * 512];
                    run.Scratch = new byte[4 * 512 * 512]; run.Hashes = new byte[32][];
                    var nx = (grid.Width + 511L) / 512; var nz = (grid.Depth + 511L) / 512;
                    if (mode == HydraulicMode.Stress) run.Origin = _thermalDiagnosticOrigin;
                    else if (_hydraulicSelection < 0) run.Origin = (nz / 2) * nx + nx / 2;
                    else
                    {
                        var cx = _hydraulicSelection % morphology.Width; var cz = _hydraulicSelection / morphology.Width;
                        var x = Math.Min(grid.Width - 1L, ((long)cx * TerrainMorphology.CELL_SIZE + TerrainMorphology.CELL_SIZE / 2) / grid.Spacing);
                        var z = Math.Min(grid.Depth - 1L, ((long)cz * TerrainMorphology.CELL_SIZE + TerrainMorphology.CELL_SIZE / 2) / grid.Spacing);
                        run.Origin = z / 512 * nx + x / 512;
                    }
                }
                _thermalError = null; _thermalPending = true; _thermalRun = run;
                EditorApplication.update += TickThermal;
                AssemblyReloadEvents.beforeAssemblyReload += StopThermalForReload;
            }
            catch (Exception e)
            {
                try { run.DisposeWorkspace(); }
                finally
                {
                    try { run.Transaction?.Dispose(); }
                    finally
                    {
                        if (run.SyncFailed || (run.Guard?.RuntimeFault ?? false)) SessionState.SetBool(HYDRAULIC_FAULT, true);
                        run.Guard?.Dispose();
                    }
                }
                ClearThermalDiagnosticGate(); _thermalError = e.Message; Repaint();
            }
        }

        private bool ThermalRunCurrent(ThermalRun run) => this != null && run.Token == _actionToken && _thermalPending
            && ReferenceEquals(run.Input, _worldHydraulic) && ThermalParentKey == run.Key
            && ReferenceEquals(run.Environment, AppliedEnvironment) && run.ClimateKey == AppliedEnvironmentKey && run.ClimatePath == _environmentPath
            && ReferenceEquals(run.Features, _featureDocument) && ReferenceEquals(run.Overrides, _treatmentOverrides)
            && run.Settings.Equals(ThermalDraft) && !EditorApplication.isPlayingOrWillChangePlaymode;

        private void TickThermal()
        {
            var run = _thermalRun;
            if (run == null) return;
            try
            {
                if (!ThermalRunCurrent(run)) throw new OperationCanceledException("Thermal inputs changed.");
                run.Guard.Check("editor update");
                bool complete = run.Mode == HydraulicMode.World ? run.Build.Step() : StepThermalDiagnostic(run);
                if (!complete) { Repaint(); return; }
                if (run.Mode == HydraulicMode.World) PublishThermal(run); else ValidateThermalDiagnostic(run);
                EndThermal(null, false);
            }
            catch (OperationCanceledException e) { EndThermal(e.Message, true); }
            catch (Exception e) { EndThermal(e.Message, true); }
        }

        private bool StepThermalDiagnostic(ThermalRun run)
        {
            var grid = run.Input.Grid;
            switch (run.Phase)
            {
                case DiagnosticPhase.Prepare:
                    var nx = (grid.Width + 511L) / 512; var nz = (grid.Depth + 511L) / 512;
                    var index = (run.Origin + run.Completed % 32) % (nx * nz);
                    var x = (int)(index % nx) * 512; var z = (int)(index / nx) * 512;
                    run.Width = Math.Min(512, grid.Width - x); run.Depth = Math.Min(512, grid.Depth - z);
                    run.Regional.BeginRegion(x, z, run.Width, run.Depth); run.Phase = DiagnosticPhase.Advance; break;
                case DiagnosticPhase.Advance:
                    if (run.Regional.AdvanceBatch()) run.Phase = DiagnosticPhase.Crop;
                    break;
                case DiagnosticPhase.Crop:
                    run.Regional.FinishRegion(run.Baseline, run.Eroded, run.Types);
                    var count = run.Width * run.Depth;
                    Buffer.BlockCopy(run.Eroded, 0, run.Scratch, 0, count * 4);
                    using (var hash = SHA256.Create())
                    {
                        hash.TransformBlock(run.Scratch, 0, count * 4, run.Scratch, 0);
                        hash.TransformFinalBlock(run.Types, 0, count);
                        var digest = hash.Hash;
                        if (run.Completed < 32) run.Hashes[run.Completed] = digest;
                        else if (!System.Linq.Enumerable.SequenceEqual(run.Hashes[run.Completed - 32], digest))
                            throw new InvalidOperationException("Repeated thermal core hash differs.");
                    }
                    run.Completed++; run.Phase = DiagnosticPhase.Prepare; break;
            }
            run.Guard.Check("diagnostic " + run.Phase);
            if (run.Phase == DiagnosticPhase.Prepare && run.Completed > 0)
            {
                if (run.Completed == 32) run.Core32 = run.Guard.Last;
                if (run.Completed == 1 || run.Completed % 8 == 0 || run.Completed == 64)
                {
                    var line = $"Core {run.Completed}: {run.Guard.Report()}";
                    _thermalRunReport += "\n" + line; Debug.Log("Thermal diagnostic: " + line);
                }
            }
            return run.Completed == (run.Mode == HydraulicMode.SingleCore ? 1 : 64);
        }

        private static void ValidateThermalDiagnostic(ThermalRun run)
        {
            if (run.Completed != (run.Mode == HydraulicMode.SingleCore ? 1 : 64)) throw new InvalidOperationException("Incomplete thermal diagnostic.");
            if (run.Mode == HydraulicMode.Stress && (run.Guard.Last.Private - run.Core32.Private > 128 * HydraulicMemoryGuard.MIB
                || run.Guard.Last.Handles - run.Core32.Handles > 256))
                throw new InvalidOperationException("Thermal memory or handle growth exceeded the second-half limit.");
        }

        private void PublishThermal(ThermalRun run)
        {
            WorldThermalErosion result = null; Texture2D preview = null;
            try
            {
                result = run.Build.Finish(out var heights, out var types);
                run.Build.Dispose();
                if (run.SyncFailed) throw new InvalidOperationException("Thermal GPU synchronization or release failed.");
                run.Guard.Check("after workspace disposal, before preview texture");
                _thermalRunReport += "\nAfter workspace disposal: " + run.Guard.Report();
                preview = CreateResampledPreview(result.Grid, heights, types, 1);
                run.Guard.Check("after preview texture");
                if (!ThermalRunCurrent(run)) throw new OperationCanceledException("Thermal inputs changed.");
                run.Features.EnsureUnchangedForTreatment(); run.Overrides.EnsureUnchanged(); VerifySavedClimate(run.ClimatePath, run.ClimateKey);
                run.Transaction.Commit(writer => result.WriteCheckpoint(writer, heights, types), () => run.Guard.Check("checkpoint sealing"));
                run.Published = true;
                var old = _worldThermal; var oldPreview = _thermalPreview;
                _worldThermal = result; _thermalPreview = preview; result = null; preview = null;
                _thermalStatus = "Saved"; _thermalError = null; _showThermalResult = true;
                old?.Dispose(); if (oldPreview != null) DestroyImmediate(oldPreview);
                run.Transaction.Dispose(); run.Transaction = null; Checkpoints.Prune();
            }
            finally { result?.Dispose(); if (preview != null) DestroyImmediate(preview); }
        }

        private void EndThermal(string error, bool failed)
        {
            var run = _thermalRun; if (run == null) return;
            _thermalRun = null; EditorApplication.update -= TickThermal;
            AssemblyReloadEvents.beforeAssemblyReload -= StopThermalForReload;
            try
            {
                try { run.DisposeWorkspace(); }
                catch (Exception e) { failed = true; error = e.Message; }
                try { run.Transaction?.Dispose(); }
                catch (Exception e) { failed = true; error = e.Message; }
                if (!run.Published)
                {
                    try { run.Guard.Check("after workspace disposal"); }
                    catch (Exception e) { failed = true; error = e.Message; }
                }
                if (run.SyncFailed || run.Guard.RuntimeFault)
                {
                    SessionState.SetBool(HYDRAULIC_FAULT, true); failed = true;
                    if (error == null) error = "Thermal safety fault; restart the editor.";
                }
                _thermalRunReport += $"\nAfter disposal: {run.Guard.Report()} GPU {run.GpuBytes / (double)HydraulicMemoryGuard.MIB:F1} MiB, buffers {run.CreatedBuffers}.";
                Debug.Log("Thermal " + _thermalRunReport);
                if (failed) ClearThermalDiagnosticGate();
                else if (run.Mode == HydraulicMode.SingleCore)
                {
                    _thermalDiagnosticKey = run.Key; _thermalDiagnosticSettings = run.Settings; _thermalDiagnosticDevice = SystemInfo.graphicsDeviceType;
                    _thermalDiagnosticDeviceName = SystemInfo.graphicsDeviceName; _thermalDiagnosticOrigin = run.Origin; _thermalSinglePassed = true; _thermalStressPassed = false;
                }
                else if (run.Mode == HydraulicMode.Stress) _thermalStressPassed = true;
                _thermalError = error;
                if (run.Mode != HydraulicMode.World) _thermalStatus = failed ? "Diagnostic failed" : "Diagnostic passed";
            }
            finally
            {
                try { run.Guard.Dispose(); }
                finally { _thermalPending = false; Repaint(); }
            }
        }

        private void CancelThermalOperation(string reason) { if (_thermalRun != null) EndThermal(reason, true); }
        private void StopThermalForReload() => CancelThermalOperation("Assembly reload");
    }
}
