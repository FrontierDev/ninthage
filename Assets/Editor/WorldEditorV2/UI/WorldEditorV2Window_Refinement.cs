using System;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
        private WorldTerrainRefinement _worldRefinement;
        private Texture2D _refinementPreview;
        private bool _refinementPending;
        private string _refinementError, _refinementStatus;
        private float _refinementStrength = NativeTerrainRefinement.Settings.Default.Strength;
        private float _refinementRadius = NativeTerrainRefinement.Settings.Default.Radius;
        private float _refinementDisplacement = NativeTerrainRefinement.Settings.Default.MaximumDisplacement;
        private float _cliffStrength = NativeTerrainRefinement.Settings.Default.CliffStrength;
        private float _cliffPeriod = NativeTerrainRefinement.Settings.Default.CliffPeriod;
        private float _cliffSlope = NativeTerrainRefinement.Settings.Default.CliffSlope;
        private ResampledHeightfields _refinementAdmissionGrid;
        private long _refinementRequiredBytes, _refinementAvailableBytes;
        private string _refinementAdmissionError;
        private bool RefinementStage => _selectedStage == PipelineStage.Refinement;
        private string RefinementParentKey => _checkpoints != null && ConditioningCurrent && TerracesCurrent && !HasFeatureDraft
            && _derivedIDs[5] != null ? Checkpoints.LastTerrainKey + ":" + _derivedIDs[5] : null;
        private bool RefinementCurrent => _worldRefinement != null && RefinementParentKey != null
            && ReferenceEquals(_worldRefinement.Input, _terraces) && _worldRefinement.ParentKey == RefinementParentKey;
        private Texture2D RefinementMapPreview => RefinementCurrent ? _refinementPreview : null;
        private NativeTerrainRefinement.Settings RefinementDraft => new(_refinementStrength, _refinementRadius, _refinementDisplacement,
            _cliffStrength, _cliffPeriod, _cliffSlope);

        private void ReleaseWorldRefinement()
        {
            ClearGeologyViews();
            ReleaseWorldEden();
            _worldRefinement?.Dispose(); _worldRefinement = null;
            if (_refinementPreview != null) DestroyImmediate(_refinementPreview);
            _refinementPreview = null; _refinementError = _refinementStatus = null;
            _refinementAdmissionGrid = null; _refinementAdmissionError = null;
        }

        private void CheckRefinementAdmission(ResampledHeightfields grid)
        {
            _refinementAdmissionGrid = grid; _refinementAdmissionError = null;
            try
            {
                var blocks = checked((long)grid.BlocksX * grid.BlocksZ);
                _refinementRequiredBytes = checked(grid.SampleCount * 5L + (long)grid.PreviewWidth * grid.PreviewDepth * 5L
                    + 512L * blocks + 64L * 1024 * 1024);
                if (blocks + 1 > WorldPipelineCheckpoints.RefinementMaxFiles)
                    throw new InvalidOperationException("World refinement exceeds checkpoint catalog capacity.");
                _refinementAvailableBytes = Checkpoints.RefinementAvailableBytes;
                if (_refinementAvailableBytes < _refinementRequiredBytes)
                    throw new InvalidOperationException("Insufficient checkpoint disk space for a new refinement generation.");
            }
            catch (Exception e) { _refinementAdmissionError = "Refinement disk admission: " + e.Message; }
        }

        private void RestoreWorldRefinement()
        {
            var parent = RefinementParentKey;
            if (parent == null) return;
            WorldTerrainRefinement result = null; Texture2D preview = null;
            try
            {
                _featureDocument.EnsureUnchangedForTreatment(); _treatmentOverrides.EnsureUnchanged();
                var directory = Checkpoints.OpenRefinement(parent, out var id);
                if (directory == null) { _refinementStatus = "Not saved or stale"; return; }
                float[] heights = null; byte[] types = null;
                ReadState(directory, reader => result = WorldTerrainRefinement.ReadCheckpoint(_terraces, parent, id, directory, reader, out heights, out types));
                preview = CreateResampledPreview(result.Grid, heights, types, 1);
                ReleaseWorldRefinement();
                _worldRefinement = result; _refinementPreview = preview; result = null; preview = null;
                var applied = _worldRefinement.Applied;
                _refinementStrength = applied.Strength; _refinementRadius = applied.Radius; _refinementDisplacement = applied.MaximumDisplacement;
                _cliffStrength = applied.CliffStrength; _cliffPeriod = applied.CliffPeriod; _cliffSlope = applied.CliffSlope;
                _refinementStatus = "Restored";
            }
            catch (OperationCanceledException) { _refinementStatus = "Refinement restore canceled"; }
            catch (Exception e) { _refinementStatus = "Refinement restore failed"; _refinementError = e.Message; }
            finally { result?.Dispose(); if (preview != null) DestroyImmediate(preview); EditorUtility.ClearProgressBar(); }
        }

        private void QueueWorldRefinement()
        {
            var parentKey = RefinementParentKey;
            if (IsBusy || parentKey == null || EditorApplication.isPlayingOrWillChangePlaymode) return;
            var parent = _terraces; var settings = RefinementDraft;
            var features = _featureDocument; var overrides = _treatmentOverrides; var token = ++_actionToken;
            _refinementPending = true; _viewport?.CancelInteraction();
            if (_nativeTerracePreview != null && !_nativeTerracePreview.IsEden) CloseNativeTerracePreview();
            EditorApplication.delayCall += () =>
            {
                if (this == null || token != _actionToken) return;
                WorldTerrainRefinement result = null; Texture2D preview = null;
                try
                {
                    if (!_refinementPending || !ReferenceEquals(parent, _terraces) || RefinementParentKey != parentKey
                        || !ReferenceEquals(features, _featureDocument) || !ReferenceEquals(overrides, _treatmentOverrides)
                        || !settings.Equals(RefinementDraft) || EditorApplication.isPlayingOrWillChangePlaymode) return;
                    features.EnsureUnchangedForTreatment(); overrides.EnsureUnchanged();
                    var grid = parent.Input.Input.Morphology.Input.Grid;
                    CheckRefinementAdmission(grid);
                    if (_refinementAdmissionError != null) throw new InvalidOperationException(_refinementAdmissionError);
                    using (var transaction = Checkpoints.BeginRefinement(parentKey))
                    {
                        result = WorldTerrainRefinement.Build(parent, settings, parentKey, transaction.ID, transaction.DirectoryPath,
                            out var heights, out var types);
                        preview = CreateResampledPreview(result.Grid, heights, types, 1);
                        if (EditorUtility.DisplayCancelableProgressBar("World terrain refinement", "Prepare checkpoint", 1f))
                            throw new OperationCanceledException("World refinement canceled.");
                        if (RefinementParentKey != parentKey || !ReferenceEquals(parent, _terraces)
                            || !ReferenceEquals(features, _featureDocument) || !ReferenceEquals(overrides, _treatmentOverrides)
                            || EditorApplication.isPlayingOrWillChangePlaymode)
                            throw new InvalidOperationException("Refinement parent changed during the build.");
                        features.EnsureUnchangedForTreatment(); overrides.EnsureUnchanged();
                        transaction.Commit(writer => result.WriteCheckpoint(writer, heights, types));
                        ClearGeologyViews();
                        ReleaseWorldEden();
                        var old = _worldRefinement; var oldPreview = _refinementPreview;
                        _worldRefinement = result; _refinementPreview = preview; result = null; preview = null;
                        _refinementError = null; _refinementStatus = "Saved";
                        old?.Dispose(); if (oldPreview != null) DestroyImmediate(oldPreview);
                    }
                    Checkpoints.Prune();
                }
                catch (OperationCanceledException) { _refinementError = "World refinement canceled"; }
                catch (Exception e) { _refinementError = e.Message; }
                finally
                {
                    result?.Dispose(); if (preview != null) DestroyImmediate(preview);
                    EditorUtility.ClearProgressBar(); _refinementPending = false; Repaint();
                }
            };
        }

        private void DrawRefinementControls()
        {
            DrawInspectorHeading("Geometric terrain refinement");
            DrawInspectorMetric("State", RefinementCurrent ? "Current" : _worldRefinement == null ? "Not applied" : "Stale");
            DrawInspectorMetric("Terrace generation", _derivedIDs[5] ?? "Not saved");
            if (RefinementParentKey == null)
            {
                HydrologyCaption("Complete and save the terraced surface proposal in Hydrology first.");
                if (HydrologyButton("Open terrace setup"))
                { SelectStage(PipelineStage.Hydrology); _hydrologySetupGroup = SETUP_TERRACES; _hydrologyControlPage = 0; ResetInspectorScroll(); }
            }
            using (new EditorGUI.DisabledScope(IsBusy))
            {
                _refinementStrength = EditorGUILayout.Slider("Refinement strength", _refinementStrength, 0f, 1f);
                _refinementRadius = EditorGUILayout.Slider("Refinement radius (m)", _refinementRadius, 8f, 32f);
                _refinementDisplacement = EditorGUILayout.Slider("Maximum refinement displacement (m)", _refinementDisplacement, 0f, 8f);
                _cliffStrength = EditorGUILayout.Slider("Cliff terrace strength", _cliffStrength, 0f, 1f);
                _cliffPeriod = EditorGUILayout.Slider("Vertical terrace spacing (m)", _cliffPeriod, 96f, 192f);
                _cliffSlope = EditorGUILayout.Slider("Minimum cliff slope (°)", _cliffSlope, 30f, 55f);
            }
            HydrologyCaption("Smooth valley transitions and shape broad natural cliff terraces. Protected floors, coasts and relief remain fixed.");
            HydrologyCaption("Terracing is disabled when the vertical spacing is below 12 native grid spacings.");
            if (RefinementCurrent)
            {
                var a = _worldRefinement.Applied;
                DrawInspectorMetric("Applied smoothing strength / radius / displacement", $"{a.Strength:F2} / {a.Radius:F1} m / {a.MaximumDisplacement:F1} m");
                DrawInspectorMetric("Applied cliff strength / spacing / slope", $"{a.CliffStrength:F2} / {a.CliffPeriod:F1} m / {a.CliffSlope:F1}°");
                if (!a.Equals(RefinementDraft)) HydrologyCaption("Draft differs from applied refinement. Rebuild to apply.");
            }
            if (RefinementParentKey != null)
            {
                var grid = _terraces.Input.Input.Morphology.Input.Grid;
                if (!ReferenceEquals(_refinementAdmissionGrid, grid)) CheckRefinementAdmission(grid);
                DrawInspectorMetric("Samples / spacing", $"{grid.SampleCount:N0} / {grid.Spacing} m");
                DrawInspectorMetric("Cores", $"{((grid.Width + 511L) / 512) * ((grid.Depth + 511L) / 512):N0}");
                DrawInspectorMetric("Required / available disk", $"{_refinementRequiredBytes / 1073741824d:F2} / {_refinementAvailableBytes / 1073741824d:F2} GiB");
                if (_refinementAdmissionError != null) EditorGUILayout.HelpBox(_refinementAdmissionError, MessageType.Warning);
                var requiresGPU = RefinementDraft.SmoothActive(grid.Spacing) || RefinementDraft.CliffActive(grid.Spacing);
                if (requiresGPU && !SystemInfo.supportsComputeShaders)
                    EditorGUILayout.HelpBox("The selected refinement settings require compute shader support.", MessageType.Warning);
                using (new EditorGUI.DisabledScope(IsBusy || _refinementAdmissionError != null
                    || requiresGPU && !SystemInfo.supportsComputeShaders || EditorApplication.isPlayingOrWillChangePlaymode))
                    if (HydrologyButton(RefinementCurrent ? "Rebuild world refinement" : "Apply world refinement")) QueueWorldRefinement();
            }
            if (!RefinementCurrent) HydrologyCaption("The map shows the source overview until a refinement is committed.");
            HydrologyCaption("The result is a saved native-grid heightfield, not erosion or Unity Terrain assets.");
            if (_refinementStatus != null) DrawInspectorMetric("Checkpoint", _refinementStatus);
            if (RefinementCurrent) HydrologyCaption("Geometric refinement complete. Open Geology or Multiscale erosion to continue.");
        }

        private void DrawRefinementDiagnostics()
        {
            DrawInspectorHeading("World refinement diagnostics");
            if (!RefinementCurrent) { HydrologyCaption("No current committed refinement."); return; }
            var r = _worldRefinement; var g = r.Grid; var a = r.Applied;
            DrawInspectorMetric("Generation", r.GenerationID);
            DrawInspectorMetric("Applied smoothing strength / radius / displacement", $"{a.Strength:F2} / {a.Radius:F1} m / {a.MaximumDisplacement:F1} m");
            DrawInspectorMetric("Applied cliff strength / spacing / slope", $"{a.CliffStrength:F2} / {a.CliffPeriod:F1} m / {a.CliffSlope:F1}°");
            DrawInspectorMetric("Dimensions / spacing", $"{g.Width:N0} × {g.Depth:N0} / {g.Spacing} m");
            DrawInspectorMetric("Elevation range", $"{g.MinElevation:F2}–{g.MaxElevation:F2} m");
            DrawInspectorMetric("Changed land samples", r.ChangedLandSamples.ToString("N0"));
            DrawInspectorMetric("Mean absolute displacement", $"{r.MeanAbsoluteDisplacement:F3} m");
            DrawInspectorMetric("Maximum lowering / raising", $"{r.MaximumLowering:F3} / {r.MaximumRaising:F3} m");
            DrawInspectorMetric("Build time / payload", $"{r.Seconds:F1} s / {g.PayloadBytes / 1073741824d:F2} GiB");
            DrawInspectorMetric("Checkpoint", _refinementStatus ?? "Saved");
        }
    }
}
