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

        private const string HYDRAULIC_FAULT = "NinthAge.WorldEditorV2.HydraulicSafetyFault";
        private enum HydraulicMode { SingleCore, Stress, World }
        private enum DiagnosticPhase { Prepare, Advance, Crop }
        private HydraulicRun _hydraulicRun;
        private string _diagnosticKey, _hydraulicRunReport, _hydraulicMemoryInspection;
        private NativeHydraulicErosion.Settings _diagnosticSettings;
        private UnityEngine.Rendering.GraphicsDeviceType _diagnosticDevice;
        private string _diagnosticDeviceName;
        private bool _singlePassed, _stressPassed;
        private long _diagnosticOrigin;

        private sealed class HydraulicRun
        {
            internal HydraulicMode Mode;
            internal WorldTerrainRefinement Input;
            internal AzgaarEnvironmentalFields Environment;
            internal string Key, ClimateKey, ClimatePath;
            internal TerrainFeatureDocument Features;
            internal DepressionTreatmentOverrides Overrides;
            internal NativeHydraulicErosion.Settings Settings;
            internal int Token;
            internal HydraulicMemoryGuard Guard;
            internal WorldPipelineCheckpoints.HydraulicTransaction Transaction;
            internal WorldHydraulicErosion.BuildOperation Build;
            internal NativeHydraulicErosion Regional;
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

        private bool DiagnosticKeyMatches => _diagnosticKey != null && _diagnosticKey == HydraulicParentKey
            && _diagnosticSettings.Equals(HydraulicDraft) && _diagnosticDevice == SystemInfo.graphicsDeviceType
            && _diagnosticDeviceName == SystemInfo.graphicsDeviceName;

        private void ClearHydraulicDiagnosticGate()
        {
            _singlePassed = _stressPassed = false; _diagnosticKey = null;
        }

        private void ResetHydraulicDraft()
        {
            var s = NativeHydraulicErosion.Settings.Default;
            _hydraulicIterations = s.Iterations; _hydraulicStrength = s.Strength; _hydraulicRainDepth = s.RainDepth;
            _hydraulicPrecipitationInfluence = s.PrecipitationInfluence; _hydraulicMaximumLowering = s.MaximumLowering; _hydraulicMaximumRaising = s.MaximumRaising;
        }

        private void ReleaseWorldHydraulicErosion()
        {
            CancelHydraulicOperation("Hydraulic input released");
            ClearHydraulicDiagnosticGate();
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

        private void StartHydraulic(HydraulicMode mode)
        {
            var key = HydraulicParentKey;
            if (IsBusy || key == null || EditorApplication.isPlayingOrWillChangePlaymode) return;
            if (!DiagnosticKeyMatches) ClearHydraulicDiagnosticGate();
            if (SessionState.GetBool(HYDRAULIC_FAULT, false)) { _hydraulicError = "Hydraulic safety fault: restart the editor before retrying."; return; }
            if (mode == HydraulicMode.Stress && !_singlePassed || mode == HydraulicMode.World && (!_singlePassed || !_stressPassed)) return;
            var run = new HydraulicRun
            {
                Mode = mode, Input = _worldRefinement, Environment = AppliedEnvironment, Key = key,
                ClimateKey = AppliedEnvironmentKey, ClimatePath = _environmentPath, Features = _featureDocument,
                Overrides = _treatmentOverrides, Settings = HydraulicDraft
            };
            try
            {
                run.Features.EnsureUnchangedForTreatment(); run.Overrides.EnsureUnchanged(); VerifySavedClimate(run.ClimatePath, run.ClimateKey);
                if (mode == HydraulicMode.World)
                {
                    CheckHydraulicAdmission(run.Input.Grid);
                    if (_hydraulicAdmissionError != null) throw new InvalidOperationException(_hydraulicAdmissionError);
                }
                run.Token = ++_actionToken; _viewport?.CancelInteraction(); CloseNativeTerracePreview();
                var grid = run.Input.Grid; var morphology = run.Input.Input.Input.Input.Morphology;
                var k = TerrainMorphology.CELL_SIZE / grid.Spacing;
                var halo = run.Settings.IsIdentity ? 0 : 2 * run.Settings.Iterations + 1;
                var mw = Math.Min(grid.Width, 512 + 2 * halo); var md = Math.Min(grid.Depth, 512 + 2 * halo);
                var capacity = checked(mw * md);
                var cells = checked(Math.Min(morphology.Width, (mw + k - 1) / k + 5) * Math.Min(morphology.Depth, (md + k - 1) / k + 5));
                var gpu = run.Settings.IsIdentity ? 0L : checked(68L * capacity);
                var cpu = checked((run.Settings.IsIdentity ? 5L : 39L) * capacity
                    + (run.Settings.IsIdentity ? 0L : 12L * cells) + 4096L + 9L * 512 * 512 + 9L * 1024 * 1024
                    + 13L * grid.PreviewWidth * grid.PreviewDepth + 4L * (grid.PreviewWidth + (long)grid.PreviewDepth)
                    + 2 * HydraulicMemoryGuard.MIB);
                run.Guard = new HydraulicMemoryGuard(checked(cpu + gpu), gpu);
                _hydraulicRunReport = "Before: " + run.Guard.Report();
                if (mode == HydraulicMode.World)
                {
                    run.Transaction = Checkpoints.BeginHydraulic(key);
                    run.Build = new WorldHydraulicErosion.BuildOperation(run.Input, run.Environment, run.Settings,
                        key, run.Transaction.ID, run.Transaction.DirectoryPath, run.Guard);
                }
                else
                {
                    run.Regional = new NativeHydraulicErosion(run.Input, run.Environment, run.Settings, run.Guard);
                    run.Baseline = new float[512 * 512]; run.Eroded = new float[512 * 512]; run.Types = new byte[512 * 512];
                    run.Scratch = new byte[4 * 512 * 512]; run.Hashes = new byte[32][];
                    var nx = (grid.Width + 511L) / 512; var nz = (grid.Depth + 511L) / 512;
                    if (mode == HydraulicMode.Stress) run.Origin = _diagnosticOrigin;
                    else if (_hydraulicSelection < 0) run.Origin = (nz / 2) * nx + nx / 2;
                    else
                    {
                        var cx = _hydraulicSelection % morphology.Width; var cz = _hydraulicSelection / morphology.Width;
                        var x = Math.Min(grid.Width - 1L, ((long)cx * TerrainMorphology.CELL_SIZE + TerrainMorphology.CELL_SIZE / 2) / grid.Spacing);
                        var z = Math.Min(grid.Depth - 1L, ((long)cz * TerrainMorphology.CELL_SIZE + TerrainMorphology.CELL_SIZE / 2) / grid.Spacing);
                        run.Origin = z / 512 * nx + x / 512;
                    }
                }
                _hydraulicError = null; _hydraulicPending = true; _hydraulicRun = run;
                EditorApplication.update += TickHydraulic;
                AssemblyReloadEvents.beforeAssemblyReload += StopHydraulicForReload;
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
                ClearHydraulicDiagnosticGate(); _hydraulicError = e.Message; Repaint();
            }
        }

        private bool HydraulicRunCurrent(HydraulicRun run) => this != null && run.Token == _actionToken && _hydraulicPending
            && ReferenceEquals(run.Input, _worldRefinement) && HydraulicParentKey == run.Key
            && ReferenceEquals(run.Environment, AppliedEnvironment) && run.ClimateKey == AppliedEnvironmentKey && run.ClimatePath == _environmentPath
            && ReferenceEquals(run.Features, _featureDocument) && ReferenceEquals(run.Overrides, _treatmentOverrides)
            && run.Settings.Equals(HydraulicDraft) && !EditorApplication.isPlayingOrWillChangePlaymode;

        private void TickHydraulic()
        {
            var run = _hydraulicRun;
            if (run == null) return;
            try
            {
                if (!HydraulicRunCurrent(run)) throw new OperationCanceledException("Hydraulic inputs changed.");
                run.Guard.Check("editor update");
                bool complete = run.Mode == HydraulicMode.World ? run.Build.Step() : StepHydraulicDiagnostic(run);
                if (!complete) { Repaint(); return; }
                if (run.Mode == HydraulicMode.World) PublishHydraulic(run); else ValidateHydraulicDiagnostic(run);
                EndHydraulic(null, false);
            }
            catch (OperationCanceledException e) { EndHydraulic(e.Message, true); }
            catch (Exception e) { EndHydraulic(e.Message, true); }
        }

        private bool StepHydraulicDiagnostic(HydraulicRun run)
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
                            throw new InvalidOperationException("Repeated hydraulic core hash differs.");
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
                    _hydraulicRunReport += "\n" + line; Debug.Log("Hydraulic diagnostic: " + line);
                }
            }
            return run.Completed == (run.Mode == HydraulicMode.SingleCore ? 1 : 64);
        }

        private static void ValidateHydraulicDiagnostic(HydraulicRun run)
        {
            if (run.Completed != (run.Mode == HydraulicMode.SingleCore ? 1 : 64)) throw new InvalidOperationException("Incomplete hydraulic diagnostic.");
            if (run.Mode == HydraulicMode.Stress && (run.Guard.Last.Private - run.Core32.Private > 128 * HydraulicMemoryGuard.MIB
                || run.Guard.Last.Handles - run.Core32.Handles > 256))
                throw new InvalidOperationException("Hydraulic memory or handle growth exceeded the second-half limit.");
        }

        private void PublishHydraulic(HydraulicRun run)
        {
            WorldHydraulicErosion result = null; Texture2D preview = null;
            try
            {
                result = run.Build.Finish(out var heights, out var types);
                run.Build.Dispose();
                if (run.SyncFailed) throw new InvalidOperationException("Hydraulic GPU synchronization or release failed.");
                run.Guard.Check("after workspace disposal, before preview texture");
                _hydraulicRunReport += "\nAfter workspace disposal: " + run.Guard.Report();
                preview = CreateResampledPreview(result.Grid, heights, types, 1);
                run.Guard.Check("after preview texture");
                if (!HydraulicRunCurrent(run)) throw new OperationCanceledException("Hydraulic inputs changed.");
                run.Features.EnsureUnchangedForTreatment(); run.Overrides.EnsureUnchanged(); VerifySavedClimate(run.ClimatePath, run.ClimateKey);
                run.Transaction.Commit(writer => result.WriteCheckpoint(writer, heights, types), () => run.Guard.Check("checkpoint sealing"));
                run.Published = true;
                var old = _worldHydraulic; var oldPreview = _hydraulicPreview;
                _worldHydraulic = result; _hydraulicPreview = preview; result = null; preview = null;
                _hydraulicStatus = "Saved"; _hydraulicError = null; _showHydraulicResult = true;
                old?.Dispose(); if (oldPreview != null) DestroyImmediate(oldPreview);
                run.Transaction.Dispose(); run.Transaction = null; Checkpoints.Prune();
            }
            finally { result?.Dispose(); if (preview != null) DestroyImmediate(preview); }
        }

        private void EndHydraulic(string error, bool failed)
        {
            var run = _hydraulicRun; if (run == null) return;
            _hydraulicRun = null; EditorApplication.update -= TickHydraulic;
            AssemblyReloadEvents.beforeAssemblyReload -= StopHydraulicForReload;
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
                    if (error == null) error = "Hydraulic safety fault; restart the editor.";
                }
                _hydraulicRunReport += $"\nAfter disposal: {run.Guard.Report()} GPU {run.GpuBytes / (double)HydraulicMemoryGuard.MIB:F1} MiB, buffers {run.CreatedBuffers}.";
                Debug.Log("Hydraulic " + _hydraulicRunReport);
                if (failed) ClearHydraulicDiagnosticGate();
                else if (run.Mode == HydraulicMode.SingleCore)
                {
                    _diagnosticKey = run.Key; _diagnosticSettings = run.Settings; _diagnosticDevice = SystemInfo.graphicsDeviceType;
                    _diagnosticDeviceName = SystemInfo.graphicsDeviceName; _diagnosticOrigin = run.Origin; _singlePassed = true; _stressPassed = false;
                }
                else if (run.Mode == HydraulicMode.Stress) _stressPassed = true;
                _hydraulicError = error;
                if (run.Mode != HydraulicMode.World) _hydraulicStatus = failed ? "Diagnostic failed" : "Diagnostic passed";
            }
            finally
            {
                try { run.Guard.Dispose(); }
                finally { _hydraulicPending = false; Repaint(); }
            }
        }

        private void CancelHydraulicOperation(string reason) { if (_hydraulicRun != null) EndHydraulic(reason, true); }
        private void StopHydraulicForReload() => CancelHydraulicOperation("Assembly reload");
        private void HydraulicPlayModeChanged(PlayModeStateChange state)
        {
            if (state != PlayModeStateChange.ExitingEditMode) return;
            CancelEden("Leaving edit mode"); ClearEdenGate();
            CancelHydraulicOperation("Leaving edit mode"); ClearHydraulicDiagnosticGate();
        }

        private void HydraulicClick(double x, double z, double metresPerPixel)
        {
            if (!RefinementCurrent) return;
            var g = _worldRefinement.Grid; var m = _worldRefinement.Input.Input.Input.Morphology;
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
                HydrologyCaption("Click the map to choose a diagnostic core; the central core is used by default.");
                var cores = ((g.Width + 511L) / 512) * ((g.Depth + 511L) / 512); var s = HydraulicDraft;
                DrawInspectorMetric("Samples / spacing", $"{g.SampleCount:N0} / {g.Spacing} m");
                DrawInspectorMetric("Cores / dispatches", $"{cores:N0} / {(s.IsIdentity ? 0L : 2L * s.Iterations * cores):N0}");
                DrawInspectorMetric("Maximum patch", $"{512 + 4 * s.Iterations + 2} samples per axis");
                DrawInspectorMetric("Required / available disk", $"{_hydraulicRequiredBytes / 1073741824d:F2} / {_hydraulicAvailableBytes / 1073741824d:F2} GiB");
                if (_hydraulicAdmissionError != null)
                { EditorGUILayout.HelpBox(_hydraulicAdmissionError, MessageType.Warning); if (HydrologyButton("Retry disk admission")) CheckHydraulicAdmission(g); }
                if (!DiagnosticKeyMatches) ClearHydraulicDiagnosticGate();
                if (HydrologyButton("Check memory availability"))
                {
                    try
                    {
                        var sample = HydraulicMemoryGuard.Inspect();
                        _hydraulicMemoryInspection = $"Commit headroom {sample.Headroom / HydraulicMemoryGuard.MIB:N0} MiB; available RAM {sample.Available / HydraulicMemoryGuard.MIB:N0} MiB; private {sample.Private / HydraulicMemoryGuard.MIB:N0} MiB.";
                    }
                    catch (Exception e) { _hydraulicMemoryInspection = e.Message; }
                }
                if (_hydraulicMemoryInspection != null) HydrologyCaption(_hydraulicMemoryInspection);
                var unavailable = IsBusy || SessionState.GetBool(HYDRAULIC_FAULT, false)
                    || !s.IsIdentity && !SystemInfo.supportsComputeShaders || EditorApplication.isPlayingOrWillChangePlaymode;
                using (new EditorGUI.DisabledScope(unavailable))
                    if (HydrologyButton("Test selected core")) StartHydraulic(HydraulicMode.SingleCore);
                using (new EditorGUI.DisabledScope(unavailable || !_singlePassed))
                    if (HydrologyButton("Test 64 cores")) StartHydraulic(HydraulicMode.Stress);
                using (new EditorGUI.DisabledScope(unavailable || _hydraulicAdmissionError != null || !_singlePassed || !_stressPassed))
                    if (HydrologyButton(HydraulicCurrent ? "Rebuild hydraulic erosion" : "Apply hydraulic erosion")) StartHydraulic(HydraulicMode.World);
                HydrologyCaption($"Selected core: {(_singlePassed ? "passed" : "required")}; stress: {(_stressPassed ? "passed" : "required")}.");
                if (SessionState.GetBool(HYDRAULIC_FAULT, false)) EditorGUILayout.HelpBox("Hydraulic safety fault. Restart the editor before retrying.", MessageType.Error);
            }
            if (_hydraulicRun != null)
            {
                var run = _hydraulicRun;
                var completed = run.Mode == HydraulicMode.World ? run.Build.CompletedCores : run.Completed;
                var total = run.Mode == HydraulicMode.World ? run.Build.TotalCores : run.Mode == HydraulicMode.SingleCore ? 1 : 64;
                var phase = run.Mode == HydraulicMode.World ? run.Build.PhaseText : run.Phase.ToString();
                DrawInspectorMetric("Hydraulic progress", $"{completed:N0} / {total:N0} cores; {phase}");
                HydrologyCaption(run.Guard.Report());
                DrawInspectorMetric("GPU payload / buffers", $"{run.GpuBytes / (double)HydraulicMemoryGuard.MIB:F1} MiB / {run.CreatedBuffers}");
                if (HydrologyButton("Cancel hydraulic operation")) CancelHydraulicOperation("Canceled by user");
            }
            if (_hydraulicStatus != null) DrawInspectorMetric("Checkpoint", _hydraulicStatus);
            if (!HydraulicCurrent) HydrologyCaption(RefinementCurrent ? "Map shows refined input." : "Map shows source overview.");
        }

        private void DrawErosionDiagnostics()
        {
            DrawInspectorHeading("Hydraulic diagnostics");
            if (_hydraulicRunReport != null) HydrologyCaption(_hydraulicRunReport);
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
