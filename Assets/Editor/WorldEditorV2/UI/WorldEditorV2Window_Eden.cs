using System;
using System.Threading;
using System.Threading.Tasks;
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
        private bool _edenGateSurfaceAware;
        private EdenSummitContext _edenContext;
        private Task<EdenSummitContext> _edenContextTask;
        private CancellationTokenSource _edenContextCancel;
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
        private string _edenRunParent, _edenGateParent;
        private static readonly int[] EDEN_TEST_EXTENTS = { 512, 1024, 2048, 4096 };
        private int _edenTestExtent = 1024;
        private RegionalEdenErosion.Selection? _edenTestSelection;
        private RegionalEdenErosion.BuildOperation _edenTestBuild;
        private RegionalEdenErosion _edenTestResult;
        private RegionalFloodplainErosion _floodplainErosion;
        private string _floodplainErosionError;
        private bool FloodplainErosionCurrent => EdenCurrent && _floodplainErosion != null
            && ReferenceEquals(_floodplainErosion.Input, _worldEden);
        private Texture2D[] _edenSurfaceViews;
        private string _edenSurfaceParent;
        private RegionalEdenErosion.Selection _edenSurfaceSelection;
        private WorldEdenErosion.Settings _edenSurfaceSettings;
        private int _edenSurfaceView;
        private string _edenSurfaceError;
        private static readonly string[] EDEN_SURFACE_VIEWS =
            { "Regolith thickness (0–12 m)", "Initial exposed bedrock (0–100%)", "Initial hydraulic response (0–1)" };
        private bool EdenTestCurrent => _edenTestResult != null && EdenParentKey != null
            && ReferenceEquals(_edenTestResult.Input, _worldRefinement) && _edenTestResult.ParentKey == EdenParentKey;
        private string EdenProgress => _edenContextTask != null ? "Preparing EDEN summit field…" : _edenDiagnostic ? "Automatic safety preflight: " + _edenRun.ProgressText
            : _edenTestBuild != null ? _edenTestBuild.ProgressText : _edenBuild.ProgressText;
        private string EdenParentKey => RefinementCurrent && !_geologyBlocked && !_environmentBlocked
            && _geologyApplied != null && _geologyApplied.HasRegions && _geologyHash != null
            && AppliedEnvironment != null && AppliedEnvironment.HasPrevailingWind && AppliedEnvironmentKey != null
            && _geologyApplied.SourceKey == AppliedEnvironment.SourceKey
            ? _worldRefinement.GenerationID + ":" + _geologyHash + ":" + AppliedEnvironmentKey : null;

        private static string EdenSequenceText()
        {
            var passes = EdenErosionSequence.Passes;
            var text = new System.Text.StringBuilder();
            for (var i = 0; i < passes.Length;)
            {
                var operation = passes[i].Operation;
                var count = 0;
                var resolutions = new System.Collections.Generic.List<int>();
                for (; i < passes.Length && passes[i].Operation == operation; i++)
                {
                    count += passes[i].Repetitions;
                    if (passes[i].Resolution > 0) resolutions.Add(passes[i].Resolution);
                }
                var name = operation switch
                {
                    EdenErosionSequence.Kernel.Terrace => "terrain terracing",
                    EdenErosionSequence.Kernel.Smooth => "edge-preserving weathering",
                    EdenErosionSequence.Kernel.TerraceSoften => "local terrace softening",
                    _ => operation.ToString().ToLowerInvariant()
                };
                if (text.Length > 0) text.Append(", ");
                text.Append(name);
                if (resolutions.Count > 0) text.Append(' ').Append(string.Join("/", resolutions));
                else if (count > 1) text.Append(" ×").Append(count);
            }
            return text.Append('.').ToString();
        }

        private void EnsureEdenDocumentsUnchanged()
        {
            if (EdenParentKey == null || _geologyKey == null || _environmentPath == null)
                throw new InvalidOperationException("Save valid geology and environmental registration first.");
            if (WorldPipelineCheckpoints.HashFile(GeologyStore.StorePath(_geologyKey)) != _geologyHash
                || WorldPipelineCheckpoints.HashFile(_environmentPath) != AppliedEnvironmentKey)
                throw new InvalidOperationException("Saved geology or climate changed on disk. Reload its document.");
        }
        private bool EdenCurrent => _worldEden != null && EdenParentKey != null
            && ReferenceEquals(_worldEden.Input, _worldRefinement) && _worldEden.ParentKey == EdenParentKey;
        private Texture2D EdenMapPreview => EdenCurrent && _showEdenResult ? _edenPreview : RefinementMapPreview;
        private bool EdenGateMatches => _edenGateInput != null && ReferenceEquals(_edenGateInput, _worldRefinement)
            && _edenGateSettings.Equals(_edenDraft) && _edenGateDevice == SystemInfo.graphicsDeviceType
            && _edenGateDeviceName == SystemInfo.graphicsDeviceName && _edenGateParent != null && _edenGateParent == EdenParentKey;
        private void ClearEdenGate() { _edenGateInput = null; _edenGateDeviceName = null; _edenGateParent = null; }

        private void CheckEdenDisk(ResampledHeightfields grid, WorldEdenErosion.WindowLayout layout, out long required, out long available)
        {
            var blocks = checked((long)grid.BlocksX * grid.BlocksZ);
            required = checked(layout.Count * layout.Side * layout.Side * 12L + grid.PayloadBytes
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

        private void StartEden(RegionalEdenErosion.Selection? test = null)
        {
            if (IsBusy || EdenParentKey==null || EditorApplication.isPlayingOrWillChangePlaymode)
                return;
            if (SessionState.GetBool(ErosionMemoryGuard.SAFETY_FAULT,false))
            {
                _edenError="Erosion safety fault: restart the editor before retrying.";
                return;
            }

            var surfaceAware = true;
            var needsPreflight = !EdenGateMatches || _edenGateSurfaceAware != surfaceAware;
            if (needsPreflight) ClearEdenGate();
            _edenInput=_worldRefinement;
            _edenSettings=_edenDraft;
            _edenFeatures=_featureDocument;
            _edenOverrides=_treatmentOverrides;
            _edenRunParent=EdenParentKey;
            _edenTestSelection=test;
            _edenDiagnostic=needsPreflight;
            _edenDiagnosticRepeated=_edenPublished=false;
            _edenFirstDiagnosticReport=null;
            try
            {
                _edenFeatures.EnsureUnchangedForTreatment();
                _edenOverrides.EnsureUnchanged();
                EnsureEdenDocumentsUnchanged();
                var geology=_geologyApplied;
                var grid=_edenInput.Grid;
                var layout=new WorldEdenErosion.WindowLayout(grid);
                long total, gpu;
                if (test.HasValue) RegionalEdenErosion.EstimateWorkspace(test.Value,out total,out gpu);
                else
                {
                    WorldEdenErosion.EstimateWorkspace(grid,layout,out total,out gpu);
                    CheckEdenDisk(grid,layout,out _,out _);
                }
                var regionCount = _edenInput.Input.Input.Input.Morphology.RegionCount;
                total = checked(total + 32L * (regionCount + 1L));
                _edenToken=++_actionToken;
                _viewport?.CancelInteraction();
                _edenGuard=new ErosionMemoryGuard(total,gpu);
                _edenReport="Before: "+_edenGuard.Report();

                if (ReferenceEquals(_edenContext?.Input, _edenInput) && ReferenceEquals(_edenContext.Document, geology))
                    BeginEdenRun();
                else
                {
                    var input = _edenInput;
                    _edenContextCancel = new CancellationTokenSource();
                    var token = _edenContextCancel.Token;
                    _edenContextTask = Task.Run(() => EdenSummitContext.Build(input, geology, token), token);
                }

                _edenPending=true;
                _edenError=null;
                EditorApplication.update+=TickEden;
                AssemblyReloadEvents.beforeAssemblyReload+=StopEdenForReload;
            }
            catch (Exception e) { EndEden(e.Message,true); }
        }

        private void BeginEdenRun()
        {
            var layout=new WorldEdenErosion.WindowLayout(_edenInput.Grid);
            if (_edenDiagnostic)
            {
                _edenRun = new NativeEdenErosion(_edenInput, _edenSettings.Solver,
                    layout.Side, _edenGuard, _geologyApplied, AppliedEnvironment, _edenContext, true);
                int x,z;
                if (_edenTestSelection.HasValue) _edenTestSelection.Value.GetOrigin(_edenTestSelection.Value.Count/2,out x,out z);
                else layout.GetOrigin((long)(layout.CountZ/2)*layout.CountX+layout.CountX/2,out x,out z);
                _edenRun.BeginRegion(x,z);
                _edenRun.BeginDiagnostic();
            }
            else BeginEdenBuild();
        }

        private void BeginEdenBuild()
        {
            // Called at start after admission, or after successful preflight.
            // Exactly one workspace may be live at a time.
            var grid=_edenInput.Grid;
            var layout=new WorldEdenErosion.WindowLayout(grid);
            _edenFeatures.EnsureUnchangedForTreatment();
            _edenOverrides.EnsureUnchanged();
            EnsureEdenDocumentsUnchanged();
            if (_edenRunParent!=EdenParentKey)
                throw new OperationCanceledException("EDEN input changed.");
            _edenGuard.Check("before EDEN build");
            if (_edenTestSelection.HasValue)
                _edenTestBuild=new RegionalEdenErosion.BuildOperation(_edenInput,_edenSettings,
                    _edenRunParent,_edenTestSelection.Value,_edenGuard,_geologyApplied,AppliedEnvironment,_edenContext);
            else
            {
                CheckEdenDisk(grid,layout,out _,out _);
                _edenTransaction=Checkpoints.BeginEden(_edenRunParent);
                _edenBuild=new WorldEdenErosion.BuildOperation(_edenInput,_edenSettings,
                    _edenRunParent,_edenTransaction.ID,_edenTransaction.DirectoryPath,
                    _edenGuard,_geologyApplied,AppliedEnvironment,_edenContext);
            }
            _edenDiagnostic=false;
        }

        private bool EdenRunCurrent => this != null && _edenPending && _edenToken == _actionToken && RefinementCurrent
            && ReferenceEquals(_edenInput, _worldRefinement) && ReferenceEquals(_edenFeatures, _featureDocument)
            && ReferenceEquals(_edenOverrides, _treatmentOverrides) && _edenSettings.Equals(_edenDraft)
            && _edenRunParent != null && _edenRunParent == EdenParentKey
            && !EditorApplication.isPlayingOrWillChangePlaymode;
        private void TickEden()
        {
            try
            {
                if (!EdenRunCurrent) throw new OperationCanceledException("EDEN input changed.");
                _edenGuard.Check("EDEN update");
                if (_edenContextTask != null)
                {
                    if (!_edenContextTask.IsCompleted) { Repaint(); return; }
                    var task = _edenContextTask;
                    _edenContextTask = null;
                    if (task.IsFaulted) { EndEden(task.Exception.GetBaseException().Message, true); return; }
                    if (task.IsCanceled || !ReferenceEquals(task.Result.Input, _edenInput)
                        || !ReferenceEquals(task.Result.Document, _geologyApplied))
                    { EndEden("EDEN input changed.", true); return; }
                    _edenContext = task.Result;
                    BeginEdenRun();
                    Repaint();
                    return;
                }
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
                    EnsureEdenDocumentsUnchanged(); _edenGateParent = _edenRunParent;
                    _edenGateInput = _edenInput; _edenGateSettings = _edenSettings; _edenGateDevice = SystemInfo.graphicsDeviceType;
                    _edenGateDeviceName = SystemInfo.graphicsDeviceName;
                    _edenGateSurfaceAware = true;
                    _edenReport += "\nAutomatic preflight passed: " + report
                        + $"\nPreflight GPU {_edenRun.GpuBytes / (double)ErosionMemoryGuard.MIB:F1} MiB, buffers {_edenRun.CreatedBuffers}.";
                    _edenRun = null;
                    BeginEdenBuild();
                    Repaint();
                    return;
                }
                else if (_edenTestBuild != null)
                {
                    if (!_edenTestBuild.Step()) { Repaint(); return; }
                    PublishEdenTest();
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

        private void PublishEdenTest()
        {
            var result = _edenTestBuild.Finish();
            _edenTestBuild.Dispose();
            if (_edenTestBuild.SynchronizationFailed)
                throw new InvalidOperationException("Regional EDEN GPU release failed.");
            if (!EdenRunCurrent) throw new OperationCanceledException("EDEN input changed.");
            _edenFeatures.EnsureUnchangedForTreatment();
            _edenOverrides.EnsureUnchanged();
            EnsureEdenDocumentsUnchanged();
            _edenGuard.Check("before regional EDEN preview");
            CloseNativeTerracePreview();
            NativeTerracePreviewWindow preview = null;
            var previous = _edenTestResult;
            _edenTestResult = result;
            try
            {
                // Candidate is current during its synchronous initialization.
                preview = NativeTerracePreviewWindow.OpenEdenTest(this, result,
                    () => this != null && EdenTestCurrent && ReferenceEquals(_edenTestResult, result)
                        && !EditorApplication.isPlayingOrWillChangePlaymode);
                _edenGuard.Check("after regional EDEN preview");
                _nativeTerracePreview = preview;
                preview = null;
                _edenPublished = true;
                _edenError = null;
            }
            catch { _edenTestResult = previous; throw; }
            finally { if (preview != null) preview.Close(); }
        }

        private void InspectEdenTest()
        {
            if (!EdenTestCurrent) return;
            var result = _edenTestResult;
            CloseNativeTerracePreview();
            try
            {
                _nativeTerracePreview = NativeTerracePreviewWindow.OpenEdenTest(this, result,
                    () => this != null && EdenTestCurrent && ReferenceEquals(_edenTestResult, result)
                        && !EditorApplication.isPlayingOrWillChangePlaymode);
            }
            catch (Exception e) { _edenError = e.Message; }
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
                EnsureEdenDocumentsUnchanged();
                _edenTransaction.Commit(writer => result.WriteCheckpoint(writer, heights, types), () => _edenGuard.Check("EDEN catalog"), () =>
                {
                    if (!EdenRunCurrent) throw new OperationCanceledException("EDEN input changed.");
                    _edenFeatures.EnsureUnchangedForTreatment(); _edenOverrides.EnsureUnchanged(); EnsureEdenDocumentsUnchanged();
                });
                _edenPublished = true;
                var old = _worldEden; var oldPreview = _edenPreview;
                _worldEden = result; _edenPreview = preview; result = null; preview = null;
                ReleaseFloodplainErosion();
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
            _edenContextCancel?.Cancel(); _edenContextCancel = null; _edenContextTask = null;
            try
            {
                try { _edenRun?.Dispose(); _edenBuild?.Dispose(); _edenTestBuild?.Dispose(); } catch (Exception e) { failed = true; error = e.Message; }
                try { _edenTransaction?.Dispose(); } catch (Exception e) { failed = true; error = e.Message; }
                if (_edenGuard != null)
                {
                    if (!_edenPublished)
                    {
                        try { _edenGuard.Check("after EDEN disposal"); }
                        catch (Exception e) { failed = true; error = e.Message; }
                    }
                    if ((_edenRun?.SynchronizationFailed ?? false) || (_edenBuild?.SynchronizationFailed ?? false) || (_edenTestBuild?.SynchronizationFailed ?? false) || _edenGuard.RuntimeFault)
                    { SessionState.SetBool(ErosionMemoryGuard.SAFETY_FAULT, true); failed = true; error ??= "EDEN safety fault; restart the editor."; }
                    else if (_edenGuard.PressureFault)
                    {
                        failed = true;
                        error ??= "EDEN stopped on low memory. Retry when memory frees up; no editor restart is needed.";
                    }
                    _edenReport += $"\nAfter: {_edenGuard.Report()} GPU {(_edenRun?.GpuBytes ?? _edenBuild?.GpuBytes ?? _edenTestBuild?.GpuBytes ?? 0) / (double)ErosionMemoryGuard.MIB:F1} MiB, buffers {_edenRun?.CreatedBuffers ?? _edenBuild?.CreatedBuffers ?? _edenTestBuild?.CreatedBuffers ?? 0}.";
                }
                if (failed) ClearEdenGate(); _edenError = error;
            }
            finally
            {
                try { _edenGuard?.Dispose(); }
                finally { _edenGuard = null; _edenRun = null; _edenBuild = null; _edenTestBuild = null; _edenTestSelection = null; _edenTransaction = null; _edenPending = false; _edenInput = null; _edenFeatures = null; _edenOverrides = null; _edenRunParent = null; Repaint(); }
            }
        }
        private void CancelEden(string reason) { if (_edenPending || _edenRun != null || _edenBuild != null || _edenTestBuild != null || _edenGuard != null) EndEden(reason, true); }
        private void StopEdenForReload() => CancelEden("Assembly reload");
        private void ErosionPlayModeChanged(PlayModeStateChange state)
        { if (state == PlayModeStateChange.ExitingEditMode) { CancelEden("Leaving edit mode"); ClearEdenGate(); ReleaseFloodplainErosion(); ReleaseEdenSurfaceViews(); if (_nativeTerracePreview != null && _nativeTerracePreview.IsEdenTest) CloseNativeTerracePreview(); _edenTestResult = null; } }

        private void ReleaseWorldEden()
        {
            CancelEden("EDEN input released"); ClearEdenGate();
            ReleaseFloodplainErosion();
            ReleaseEdenSurfaceViews();
            if (_nativeTerracePreview != null && _nativeTerracePreview.IsEden) CloseNativeTerracePreview();
            _edenTestResult = null;
            _worldEden?.Dispose(); _worldEden = null; if (_edenPreview != null) DestroyImmediate(_edenPreview);
            _edenPreview = null; _edenSelection = -1; _edenStatus = _edenError = null; _showEdenResult = true;
            _edenAdmissionInput = null; _edenAdmissionError = null; _edenContext = null;
        }
        private void RestoreWorldEden()
        {
            var parent = EdenParentKey; if (parent == null) return;
            WorldEdenErosion result = null; Texture2D preview = null;
            try
            {
                _featureDocument.EnsureUnchangedForTreatment(); _treatmentOverrides.EnsureUnchanged();
                EnsureEdenDocumentsUnchanged();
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
            if (EdenParentKey == null) return;
            var m = _worldRefinement.Input.Input.Input.Morphology;
            var cell = m.CellAt(x, z);
            if (cell < 0) return;
            _edenSelection = cell;
            Repaint();
        }

        private void ReleaseEdenSurfaceViews()
        {
            DestroyDrainageViews(_edenSurfaceViews);
            _edenSurfaceViews = null;
            _edenSurfaceParent = null;
            _edenSurfaceError = null;
            _edenSurfaceView = 0;
        }

        private void BuildEdenSurfaceViews(RegionalEdenErosion.Selection selection)
        {
            if (IsBusy || EdenParentKey == null || EditorApplication.isPlayingOrWillChangePlaymode)
                return;

            Texture2D[] views = null;
            try
            {
                var parent = EdenParentKey;
                var input = _worldRefinement;
                var settings = _edenDraft;
                _featureDocument.EnsureUnchangedForTreatment();
                _treatmentOverrides.EnsureUnchanged();
                EnsureEdenDocumentsUnchanged();
                using var guard = new ErosionMemoryGuard(64L * ErosionMemoryGuard.MIB, 0L);
                var grid = input.Grid;
                var geology = new GeologyField(_geologyApplied, calibrateErosion: true);
                var climate = AppliedEnvironment;
                var side = selection.Side;
                var n = checked(side * side);
                var heights = new float[n];
                var types = new byte[n];
                grid.ReadRegion(selection.X, selection.Z, side, side, heights, types);
                var pixels = new[] { new Color32[n], new Color32[n], new Color32[n] };
                var low = new Color32(38, 48, 62, 255);
                var high = new Color32(252, 206, 82, 255);

                for (var j = 0; j < side; j++)
                {
                    if ((j & 7) == 0)
                    {
                        guard.Check("EDEN surface preview");
                        if (EditorUtility.DisplayCancelableProgressBar("EDEN surface material",
                            "Sample regolith and bedrock", j / (float)side))
                            throw new OperationCanceledException("Surface material preview canceled.");
                    }
                    var gz = selection.Z + j;
                    for (var i = 0; i < side; i++)
                    {
                        var p = j * side + i;
                        if (types[p] != CoastlineConditionedFields.LAND) continue;
                        var gx = selection.X + i;
                        var slope = EdenMaterialResponse.NativeSlopeAt(heights, side, i, j, grid.Spacing);
                        var s = EdenMaterialResponse.SurfaceAt(geology, climate, settings.Solver,
                            grid.MinX + gx * (double)grid.Spacing, heights[p],
                            grid.MinZ + gz * (double)grid.Spacing, slope);
                        var cover = EdenMaterialResponse.CoverAt(s.Thickness, 0d);
                        pixels[0][p] = Color32.Lerp(low, high, s.Thickness / EdenMaterialResponse.MAX_REGOLITH_THICKNESS);
                        pixels[1][p] = Color32.Lerp(low, high, 1f - cover);
                        pixels[2][p] = Color32.Lerp(low, high, Mathf.Lerp(s.Bedrock.Hydraulic, s.Hydraulic, cover));
                    }
                }
                guard.Check("before EDEN surface preview textures");
                views = CreateDerivedViews(pixels, side, side);
                guard.Check("after EDEN surface preview textures");
                _featureDocument.EnsureUnchangedForTreatment();
                _treatmentOverrides.EnsureUnchanged();
                EnsureEdenDocumentsUnchanged();
                if (parent != EdenParentKey || !ReferenceEquals(input, _worldRefinement)
                    || !settings.Equals(_edenDraft)
                    || EditorApplication.isPlayingOrWillChangePlaymode)
                    throw new OperationCanceledException("Surface material input changed.");

                ReleaseEdenSurfaceViews();
                _edenSurfaceViews = views;
                views = null;
                _edenSurfaceParent = parent;
                _edenSurfaceSelection = selection;
                _edenSurfaceSettings = settings;
            }
            catch (Exception e) { _edenSurfaceError = e.Message; }
            finally
            {
                DestroyDrainageViews(views);
                EditorUtility.ClearProgressBar();
                Repaint();
            }
        }

        private void DrawEdenSurfaceViews(RegionalEdenErosion.Selection? selection)
        {
            if (_edenSurfaceViews != null && (!selection.HasValue
                || _edenSurfaceParent != EdenParentKey
                || _edenSurfaceSelection.Cell != selection.Value.Cell
                || _edenSurfaceSelection.Extent != selection.Value.Extent
                || !_edenSurfaceSettings.Equals(_edenDraft)))
                ReleaseEdenSurfaceViews();

            DrawInspectorHeading("Surface material review");
            using (new EditorGUI.DisabledScope(IsBusy || !selection.HasValue
                || EditorApplication.isPlayingOrWillChangePlaymode))
                if (GUILayout.Button("Review selected surface material") && selection.HasValue)
                    BuildEdenSurfaceViews(selection.Value);

            if (!string.IsNullOrEmpty(_edenSurfaceError))
                EditorGUILayout.HelpBox(_edenSurfaceError, MessageType.Warning);
            if (_edenSurfaceViews == null) return;

            _edenSurfaceView = EditorGUILayout.Popup(_edenSurfaceView, EDEN_SURFACE_VIEWS);
            var width = Mathf.Max(1f, _inspectorContentWidth);
            var rect = GUILayoutUtility.GetRect(width, width, GUILayout.Width(width));
            GUI.DrawTexture(rect, _edenSurfaceViews[_edenSurfaceView], ScaleMode.ScaleToFit, true);
            EditorGUILayout.LabelField("North at top (+Z). Dark = low, yellow = high; transparent = water. "
                + "Thickness and response are analytical estimates before erosion. "
                + "Hydraulic response includes the strength control and climate but not terrain mobility/protection.",
                EditorStyles.wordWrappedMiniLabel);
        }

        private void ReleaseFloodplainErosion()
        {
            if (_nativeTerracePreview != null && _nativeTerracePreview.IsFloodplain)
                CloseNativeTerracePreview();
            _floodplainErosion = null;
            _floodplainErosionError = null;
        }

        private void BuildFloodplainErosion(RegionalEdenErosion.Selection selection)
        {
            if (IsBusy || !EdenCurrent || EditorApplication.isPlayingOrWillChangePlaymode)
                return;
            if (SessionState.GetBool(ErosionMemoryGuard.SAFETY_FAULT, false))
            {
                _floodplainErosionError = "Erosion safety fault: restart the editor before retrying.";
                Repaint();
                return;
            }

            ErosionMemoryGuard guard = null;
            try
            {
                var input = _worldEden;
                _featureDocument.EnsureUnchangedForTreatment();
                _treatmentOverrides.EnsureUnchanged();
                EnsureEdenDocumentsUnchanged();
                guard = new ErosionMemoryGuard(RegionalFloodplainErosion.EstimateWorkspace(input, selection), 0L);
                _viewport?.CancelInteraction();
                var result = RegionalFloodplainErosion.Build(input, selection, guard);
                guard.Check("Floodplain result ready");
                _featureDocument.EnsureUnchangedForTreatment();
                _treatmentOverrides.EnsureUnchanged();
                EnsureEdenDocumentsUnchanged();
                if (!EdenCurrent || !ReferenceEquals(input, _worldEden)
                    || EditorApplication.isPlayingOrWillChangePlaymode)
                    throw new OperationCanceledException("Floodplain input changed.");

                ReleaseFloodplainErosion();
                _floodplainErosion = result;
            }
            catch (Exception e)
            {
                if (guard != null && guard.RuntimeFault)
                    SessionState.SetBool(ErosionMemoryGuard.SAFETY_FAULT, true);
                _floodplainErosionError = e.Message;
            }
            finally
            {
                guard?.Dispose();
                EditorUtility.ClearProgressBar();
                Repaint();
            }
        }

        private void InspectFloodplainErosion()
        {
            if (IsBusy || !FloodplainErosionCurrent || EditorApplication.isPlayingOrWillChangePlaymode)
                return;
            if (SessionState.GetBool(ErosionMemoryGuard.SAFETY_FAULT, false)) return;
            ErosionMemoryGuard guard = null;
            NativeTerracePreviewWindow preview = null;
            try
            {
                var result = _floodplainErosion;
                guard = new ErosionMemoryGuard(checked(200L * result.Side * result.Side
                    + 16L * ErosionMemoryGuard.MIB), 0L);
                CloseNativeTerracePreview();
                preview = NativeTerracePreviewWindow.OpenFloodplain(this, result,
                    () => this != null && FloodplainErosionCurrent
                        && ReferenceEquals(result, _floodplainErosion)
                        && !EditorApplication.isPlayingOrWillChangePlaymode);
                guard.Check("Floodplain preview ready");
                _nativeTerracePreview = preview;
                preview = null;
                _floodplainErosionError = null;
            }
            catch (Exception e)
            {
                if (guard != null && guard.RuntimeFault)
                    SessionState.SetBool(ErosionMemoryGuard.SAFETY_FAULT, true);
                _floodplainErosionError = e.Message;
            }
            finally
            {
                if (preview != null) preview.Close();
                guard?.Dispose();
                Repaint();
            }
        }

        private void DrawFloodplainErosionControls(RegionalEdenErosion.Selection? selection)
        {
            DrawInspectorHeading("Floodplain erosion test");
            EditorGUILayout.LabelField($"Lowering only inside the connected {TerrainContours.FLOODPLAIN_POSITION:F2} floodplain, "
                + "using the saved world EDEN elevations. No river channel, fill, or world checkpoint change.",
                EditorStyles.wordWrappedLabel);
            if (!EdenCurrent)
                EditorGUILayout.HelpBox("A current saved world EDEN result is required.", MessageType.Info);
            using (new EditorGUI.DisabledScope(IsBusy || !EdenCurrent || !selection.HasValue
                || SessionState.GetBool(ErosionMemoryGuard.SAFETY_FAULT, false)
                || EditorApplication.isPlayingOrWillChangePlaymode))
            {
                if (GUILayout.Button("Run selected floodplain erosion") && selection.HasValue)
                    BuildFloodplainErosion(selection.Value);
            }

            if (!string.IsNullOrEmpty(_floodplainErosionError))
                EditorGUILayout.HelpBox(_floodplainErosionError, MessageType.Warning);
            if (!FloodplainErosionCurrent) return;
            var r = _floodplainErosion;
            DrawInspectorMetric("Last floodplain test", $"Cell {r.Cell}; {r.Extent} m; {r.Seconds:F1}s");
            DrawInspectorMetric("Footprint / eligible / changed",
                $"{r.FootprintSamples:N0} / {r.EligibleSamples:N0} / {r.ChangedSamples:N0}");
            DrawInspectorMetric("Mean / maximum cut", $"{r.MeanCut:F2} / {r.MaximumCut:F2} m");
            DrawInspectorMetric("Limited ceiling samples", $"{r.LimitedSamples:N0}");
            DrawInspectorMetric("Interior grade violations",
                $"{r.BeforeGradeViolations:N0} → {r.AfterGradeViolations:N0} / {r.GradeEdges:N0}");
            EditorGUILayout.LabelField("Grade checks use interior D8 edges (4% maximum descent, no uphill). "
                + "Caps and protected or narrow margins can prevent the target ceiling; "
                + "this is not a certified continuous water surface.", EditorStyles.wordWrappedMiniLabel);
            using (new EditorGUI.DisabledScope(IsBusy || EditorApplication.isPlayingOrWillChangePlaymode
                || SessionState.GetBool(ErosionMemoryGuard.SAFETY_FAULT, false)))
                if (GUILayout.Button("Inspect floodplain erosion in 3D")) InspectFloodplainErosion();
        }

        private void DrawEdenControls()
        {
            DrawInspectorHeading("World EDEN erosion");
            DrawInspectorMetric("Refinement", RefinementCurrent ? _worldRefinement.GenerationID : "Required");
            DrawInspectorMetric("Geology", !_geologyBlocked && _geologyApplied != null && _geologyApplied.HasRegions && _geologyHash != null ? "Saved" : "Required");
            DrawInspectorMetric("Climate", !_environmentBlocked && AppliedEnvironment != null && AppliedEnvironmentKey != null ? "Saved" : "Required");
            DrawInspectorMetric("Prevailing wind", !_environmentBlocked
                && AppliedEnvironment != null && AppliedEnvironment.HasPrevailingWind
                && AppliedEnvironmentKey != null ? "Saved Azgaar bands" : "Import required");
            DrawInspectorMetric("EDEN generation", EdenCurrent ? _worldEden.GenerationID : "Not saved");
            EditorGUILayout.LabelField("Uses SAVED geology, climate and prevailing winds. Local erosion, terrace relaxation and weathering vary continuously with material and climate. Save environmental or geological edits before rebuilding.", EditorStyles.wordWrappedLabel);
            EditorGUILayout.LabelField("EDEN calibrates built-in limestone hydraulic, sandstone wind and shale weathering responses; saved geology is unchanged.", EditorStyles.wordWrappedLabel);
            if (EdenParentKey == null)
                EditorGUILayout.HelpBox(!RefinementCurrent ? "Complete geometric refinement first."
                    : _geologyBlocked || _geologyApplied == null || !_geologyApplied.HasRegions || _geologyHash == null ? "Save valid terrain-constrained geology first."
                    : _environmentBlocked || AppliedEnvironment == null || AppliedEnvironmentKey == null ? "Save environmental registration first."
                    : !AppliedEnvironment.HasPrevailingWind
                        ? "Reimport the Azgaar Full JSON and save environmental registration to include prevailing winds."
                    : "Saved geology and climate source identities differ.", MessageType.Warning);
            if (_edenStatus != null) DrawInspectorMetric("Checkpoint", _edenStatus);
            using (new EditorGUI.DisabledScope(IsBusy))
            {
                var s = _edenDraft.Solver;
                var seed = EditorGUILayout.IntField("Seed", s.Seed);
                var percent = EditorGUILayout.IntSlider("Particles (%)", s.ParticlePercent, 1, 100);
                var lower = EditorGUILayout.Slider("Maximum lowering (m)", s.MaximumLowering, 0f, 64f);
                var raise = EditorGUILayout.Slider("Maximum raising (m)", s.MaximumRaising, 0f, 64f);
                EditorGUILayout.LabelField(
                    "Maximum lowering/raising govern ordinary EDEN erosion. Qualifying high plateau shoulders can lose "
                    + "material that is deposited onto nearby gentle summit surfaces. This native "
                    + "transfer conserves local material and shares the existing 192 m reshaping "
                    + "allowance. Terrain terracing relaxes steep terrain toward its neighbouring "
                    + "surface heights, with strength influenced by geological material and climate. "
                    + "It does not impose geological contact levels or control summit uplift.",
                    EditorStyles.wordWrappedMiniLabel);
                var hydraulic = EditorGUILayout.Slider("Hydraulic strength", s.HydraulicStrength, 0f, 1f);
                var wind = EditorGUILayout.Slider("Wind strength", s.WindStrength, 0f, 1f);
                var terrace = EditorGUILayout.Slider("Terrain terracing", s.TerraceStrength, 0f, 1f);
                var smooth = EditorGUILayout.Slider("Weathering / smooth", s.SmoothStrength, 0f, 1f);
                var sharpen = EditorGUILayout.Slider("Sharpen strength", s.SharpenStrength, 0f, 1f);
                var marine = EditorGUILayout.Slider("Marine erosion strength", s.MarineStrength, 0f, 1f);
                EditorGUILayout.LabelField("Ocean only. Geology- and depth-weighted sediment redistribution and submarine slope relaxation; maximum ±8 m from the EDEN input. Land, inland lakes and immediate shoreline cells remain fixed. Zero disables marine erosion.", EditorStyles.wordWrappedMiniLabel);
                _edenDraft = new WorldEdenErosion.Settings(new NativeEdenErosion.Settings(seed, percent, lower, raise, hydraulic, wind, terrace, smooth, sharpen, marine));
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
                    valid = EdenParentKey != null;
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
                    EdenErosionSequence.Workload(_edenDraft.Solver.ParticlePercent, out var particles, out var dispatches);
                    DrawInspectorMetric("Upper-bound workload", $"{checked(particles * layout.Count):N0} particles; {checked(dispatches * layout.Count):N0} dispatches");
                    DrawInspectorMetric("Sequence", EdenSequenceText());
                }
                catch (Exception e) { EditorGUILayout.HelpBox(e.Message, MessageType.Warning); }
            }
            DrawInspectorHeading("Regional erosion test");
            DrawInspectorMetric("Selected cell", _edenSelection < 0 ? "Click the map" : _edenSelection.ToString());
            RegionalEdenErosion.Selection? test = null;
            if (RefinementCurrent)
            {
                var spacing = _worldRefinement.Grid.Spacing;
                var extents = new System.Collections.Generic.List<int>();
                var labels = new System.Collections.Generic.List<string>();
                foreach (var extent in EDEN_TEST_EXTENTS)
                    if (extent / spacing + 1 <= 513)
                    { extents.Add(extent); labels.Add(extent + " m"); }
                if (extents.Count > 0)
                {
                    var index = extents.IndexOf(_edenTestExtent);
                    if (index < 0) index = extents.Count - 1;
                    using (new EditorGUI.DisabledScope(IsBusy))
                        index = EditorGUILayout.Popup("Test extent", index, labels.ToArray());
                    _edenTestExtent = extents[index];
                    if (EdenParentKey != null && _edenSelection >= 0)
                    {
                        try
                        {
                            test = new RegionalEdenErosion.Selection(_worldRefinement, _edenSelection, _edenTestExtent);
                            RegionalEdenErosion.EstimateWorkspace(test.Value, out var total, out var gpu);
                            DrawInspectorMetric("Contributing windows", test.Value.Count.ToString("N0"));
                            DrawInspectorMetric("Test workspace", $"{total / (double)ErosionMemoryGuard.MIB:F1} MiB; GPU {gpu / (double)ErosionMemoryGuard.MIB:F1} MiB");
                        }
                        catch (Exception e)
                        {
                            test = null;
                            EditorGUILayout.HelpBox(e.Message, MessageType.Warning);
                        }
                    }
                }
            }
            using (new EditorGUI.DisabledScope(IsBusy || !test.HasValue || SessionState.GetBool(ErosionMemoryGuard.SAFETY_FAULT, false)))
                if (GUILayout.Button("Run surface-aware regional test")) StartEden(test);
            DrawEdenSurfaceViews(test);
            if (EdenTestCurrent)
            {
                var result = _edenTestResult;
                DrawInspectorMetric("Last test", $"Cell {result.Cell}; {result.Extent} m; {result.WindowCount} windows; {result.Seconds:F1}s");
                if (!result.Applied.Equals(_edenDraft))
                    EditorGUILayout.LabelField("Last test uses previous erosion settings.", EditorStyles.wordWrappedMiniLabel);
                using (new EditorGUI.DisabledScope(IsBusy))
                    if (GUILayout.Button("Inspect last regional test in 3D")) InspectEdenTest();
            }
            EditorGUILayout.LabelField("Regional tests and the world rebuild use the same surface-aware material model and EDEN sequence. "
                + "Regional tests add overlap blending over the contributing windows only.",
                EditorStyles.wordWrappedMiniLabel);
            DrawFloodplainErosionControls(test);

            using (new EditorGUI.DisabledScope(IsBusy || !valid || !diskValid || SessionState.GetBool(ErosionMemoryGuard.SAFETY_FAULT, false)))
            {
                if (GUILayout.Button("Apply / Rebuild world EDEN erosion")) StartEden();
            }
            if (_edenPending)
            {
                EditorGUILayout.LabelField(EdenProgress, EditorStyles.wordWrappedLabel);
                if (GUILayout.Button("Cancel EDEN operation")) CancelEden("EDEN operation canceled.");
            }
            if (EdenCurrent)
            {
                var applied = _worldEden.Applied;
                var s = applied.Solver;
                DrawInspectorMetric("Applied settings", $"Seed {s.Seed}; {s.ParticlePercent}%; lower / raise {s.MaximumLowering:F1} / {s.MaximumRaising:F1} m; hydraulic / wind / terrain terracing / smooth / sharpen / marine {s.HydraulicStrength:F2} / {s.WindStrength:F2} / {s.TerraceStrength:F2} / {s.SmoothStrength:F2} / {s.SharpenStrength:F2} / {s.MarineStrength:F2}");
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
            EditorGUILayout.LabelField(EdenGateMatches
                ? (_edenGateSurfaceAware ? "Safety preflight passed for regional surface-aware erosion."
                    : "Safety preflight passed for legacy world erosion.")
                : "Safety preflight will run automatically when erosion starts.",
                EditorStyles.wordWrappedLabel);
            if (EdenCurrent)
            {
                var r = _worldEden;
                DrawInspectorMetric("Generation", r.GenerationID);
                DrawInspectorMetric("Changed land samples", $"{r.ChangedLandSamples:N0}");
                DrawInspectorMetric("Changed ocean samples", $"{r.ChangedOceanSamples:N0}");
                DrawInspectorMetric("Processed windows", $"{r.ProcessedWindows:N0} / {new WorldEdenErosion.WindowLayout(r.Input.Grid).Count:N0}");
                DrawInspectorMetric("Mean / max lower / raise", $"{r.MeanAbsoluteDisplacement:F3} / {r.MaximumLowering:F3} / {r.MaximumRaising:F3} m");
                DrawInspectorMetric("Build time / payload", $"{r.Seconds:F1}s / {r.Grid.PayloadBytes / (double)ErosionMemoryGuard.MIB:F1} MiB");
            }
            if (!string.IsNullOrEmpty(_edenReport)) EditorGUILayout.LabelField(_edenReport, EditorStyles.wordWrappedLabel);
            if (_edenPending) EditorGUILayout.LabelField(EdenProgress, EditorStyles.wordWrappedLabel);
        }
    }
}
