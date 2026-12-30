using System;
using System.IO;
using Game.Editor.WorldEditorV2.Data;
using Game.Editor.WorldEditorV2.Heightmaps;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
        private WorldPipelineCheckpoints _checkpoints;
        private string _checkpointStatus;
        private readonly string[] _derivedIDs = new string[6];
        private readonly string[] _derivedStatus = new string[6];
        private WorldPipelineCheckpoints Checkpoints => _checkpoints
            ?? throw new InvalidOperationException("Terrain checkpoint storage unavailable; reopen world.");

        private string DerivedParent(WorldPipelineCheckpoints.DerivedStage stage)
        {
            if (_checkpoints == null || Checkpoints.Count <= WorldPipelineCheckpoints.LOCAL_CONDITIONING
                || !ConditioningCurrent) return null;
            var key = Checkpoints.LastTerrainKey;
            switch (stage)
            {
                case WorldPipelineCheckpoints.DerivedStage.Valleys:
                case WorldPipelineCheckpoints.DerivedStage.Morphology:
                    return key;
                case WorldPipelineCheckpoints.DerivedStage.Coastal:
                    return MorphologyCurrent && _derivedIDs[1] != null ? key + ":" + _derivedIDs[1] : null;
                case WorldPipelineCheckpoints.DerivedStage.Contours:
                    return ValleysCurrent && CoastalMorphologyCurrent && _derivedIDs[0] != null
                        && _derivedIDs[1] != null && _derivedIDs[2] != null
                        ? key + ":" + _derivedIDs[0] + ":" + _derivedIDs[1] + ":" + _derivedIDs[2] : null;
                case WorldPipelineCheckpoints.DerivedStage.Expansion:
                    return TerrainContoursCurrent && _derivedIDs[3] != null ? key + ":" + _derivedIDs[3] : null;
                case WorldPipelineCheckpoints.DerivedStage.Terraces:
                    return ExpansionCurrent && _derivedIDs[4] != null ? key + ":" + _derivedIDs[4] : null;
                default:
                    throw new ArgumentOutOfRangeException(nameof(stage));
            }
        }

        private string SaveDerived(WorldPipelineCheckpoints.DerivedStage stage, long retainedBytes,
            int previewCount, Action<BinaryWriter> write)
        {
            var parent = DerivedParent(stage);
            if (parent == null) throw new InvalidOperationException("Current saved parent checkpoints are required.");
            var grid = _localConditioning.Grid;
            var limit = checked(retainedBytes + 4L * grid.PreviewWidth * grid.PreviewDepth * previewCount + 1048576L);
            return Checkpoints.SaveDerived(stage, parent, limit, write);
        }

        private void OpenPipelineCheckpoints()
        {
            ClosePipelineCheckpoints();
            _landformDraft = PreHydrologyRelief.Settings.Default;
            _edenDraft = WorldEdenErosion.Settings.Default; _edenSelection = -1;
            var refinementDefaults = NativeTerrainRefinement.Settings.Default;
            _refinementStrength = refinementDefaults.Strength; _refinementRadius = refinementDefaults.Radius;
            _refinementDisplacement = refinementDefaults.MaximumDisplacement;
            var coastalDefaults = CoastalMorphology.DEFAULT_SETTINGS;
            _coastalSandy = coastalDefaults.Sandy; _coastalSheltered = coastalDefaults.Sheltered;
            _coastalRocky = coastalDefaults.Rocky; _coastalInland = coastalDefaults.Inland;
            _checkpointStatus = null;
            if (!ImportComplete) return;
            try
            {
                _checkpoints = new WorldPipelineCheckpoints(WorldAuthoringDefinition.DATA_PATH, ContinentMaskSource.FILE_NAME);
                RestorePipelineCheckpoints();
            }
            catch (Exception exception) { _checkpointStatus = "Checkpoint open failed: " + exception.Message; }
            finally { EditorUtility.ClearProgressBar(); }
        }

        private void ClosePipelineCheckpoints()
        {
            ReleaseWorldRefinement();
            ReleaseRunoff();
            Array.Clear(_derivedIDs, 0, _derivedIDs.Length);
            Array.Clear(_derivedStatus, 0, _derivedStatus.Length);
            if (_checkpoints == null) return;
            _checkpoints.Prune(); _checkpoints.Dispose(); _checkpoints = null;
        }

        private bool RestoreStage(int stage, Action<string> restore, Action release)
        {
            try
            {
                var path = Checkpoints.OpenNext(stage);
                if (path == null) return false;
                restore(path); Checkpoints.Accept(stage); return true;
            }
            catch (Exception exception)
            {
                release();
                _checkpointStatus = $"Checkpoint {stage + 1} not restored: {exception.Message}";
                return false;
            }
        }

        private static void ReadState(string path, Action<BinaryReader> read)
            => WorldPipelineCheckpoints.ReadFile(Path.Combine(path, "state.bin"), read);

        private void RestorePipelineCheckpoints()
        {
            _checkpointStatus = Checkpoints.Warning;
            try
            {
                if (!RestoreStage(0, path =>
                {
                    ReadState(path, reader => _alignedFields = AlignedHeightfields.ReadCheckpoint(_provider.Definition, reader));
                    _alignedMaskOverlay = CreateAlignedMaskOverlay(_alignedFields);
                }, ReleaseAlignedFields)) return;
                if (!RestoreStage(WorldPipelineCheckpoints.COAST, path =>
                {
                    ReadState(path, reader =>
                    {
                        var storedHash = WorldPipelineCheckpoints.ReadDerivedHeaderString(reader, 64);
                        if (!GeologySaved || !string.Equals(storedHash, _geologyHash, StringComparison.Ordinal))
                            throw new InvalidDataException("Coastline geology changed. Reapply coastline conditioning.");
                        _coastProfiles = CoastlineProfiles.ReadCheckpoint(_alignedFields, reader);
                        _coastPreferences = CoastalPreferenceField.ReadCheckpoint(_alignedFields, reader);
                        _coastFields = CoastlineConditionedFields.ReadCheckpoint(_alignedFields, _coastProfiles, reader);
                    });
                    SetCoastDraft(_coastFields.Applied);
                    _appliedPreferenceVersion = _coastPreferences?.Version ?? 0;
                    _coastPreview = CreateCoastPreview(_coastFields);
                    var geology = new GeologyField(_geologyApplied);
                    _coastGeologyViews = new Texture2D[2];
                    _coastGeologyViews[0] = CreateCoastPreview(_coastFields, geology: geology, geologyView: 1);
                    _coastGeologyViews[1] = CreateCoastPreview(_coastFields, geology: geology, geologyView: 2);
                    _coastProfileOverlay = CreateCoastProfileOverlay(_coastProfiles, _coastFields.Plan);
                    if (_coastPreferences != null) UpdatePreferenceOverlay();
                }, () => { ReleaseCoastProfiles(); ReleaseCoastline(); }))
                {
                    try
                    {
                        var path = Checkpoints.OpenCoastlinePreferences(out var hasGeologyHash);
                        if (path != null)
                        {
                            // Recover only the version-independent authoring prefix, not generated elevations.
                            using var reader = new BinaryReader(File.OpenRead(Path.Combine(path, "state.bin")));
                            if (hasGeologyHash)
                                _ = WorldPipelineCheckpoints.ReadDerivedHeaderString(reader, 64);
                            var recoveredProfiles = CoastlineProfiles.ReadCheckpoint(_alignedFields, reader);
                            var recoveredPreferences = CoastalPreferenceField.ReadCheckpoint(_alignedFields, reader);
                            _coastProfiles = recoveredProfiles;
                            _coastPreferences = recoveredPreferences;
                            if (_coastPreferences != null) UpdatePreferenceOverlay();
                        }
                    }
                    catch (Exception exception)
                    {
                        ReleaseCoastProfiles();
                        _checkpointStatus += " Coastal preferences not recovered: " + exception.Message;
                    }
                    return;
                }
                if (!RestoreStage(2, path =>
                {
                    ReadState(path, reader => _dequantisedFields = DequantisedHeightfields.ReadCheckpoint(_coastFields, reader));
                    _dequantisationStrength = _dequantisedFields.Strength;
                    _dequantisedPreview = CreateCoastPreview(_coastFields, _dequantisedFields);
                    _dequantisedDifference = CreateDequantisationOverlay(_dequantisedFields, false);
                    _dequantisedTerraces = CreateDequantisationOverlay(_dequantisedFields, true);
                }, ReleaseDequantisation)) return;
                if (!RestoreStage(3, path =>
                {
                    ReadState(path, reader => _reconstructedFields = ReconstructedHeightfields.ReadCheckpoint(_dequantisedFields, reader));
                    _reconstructionScale = _reconstructedFields.Scale;
                    _reconstructionStrength = _reconstructedFields.Strength;
                    _reconstructionLimit = _reconstructedFields.CorrectionLimit;
                    _reconstructedPreview = CreateCoastPreview(_coastFields, _dequantisedFields, _reconstructedFields);
                    _reconstructedDifference = CreateElevationDifference(_reconstructedFields);
                }, ReleaseElevationReconstruction)) return;
                if (!RestoreStage(4, path =>
                {
                    ReadState(path, reader =>
                    {
                        _resampledFields = ResampledHeightfields.ReadCheckpoint(_reconstructedFields, _provider.Definition,
                            path, reader, out var heights, out var types);
                        _resampledOverviewElevation = heights;
                        _resampledPreview = CreateResampledPreview(_resampledFields, heights, types, 1);
                        _resampledWater = CreateResampledPreview(_resampledFields, heights, types, 2);
                        _resampledBlocks = CreateResampledPreview(_resampledFields, heights, types, 3);
                    });
                    _resamplingSpacing = _resampledFields.Spacing; _resamplingMethod = _resampledFields.Cubic ? 1 : 0;
                }, ReleaseResampling)) return;
                if (!RestoreStage(WorldPipelineCheckpoints.LANDFORMS, path =>
                {
                    ReadState(path, reader =>
                    {
                        var settings = PreHydrologyRelief.Settings
                            .ReadCheckpoint(reader);
                        var grid = ResampledHeightfields.ReadCheckpoint(
                            _reconstructedFields, _provider.Definition,
                            path, reader, out var heights, out var types);
                        if (grid.Width != _resampledFields.Width
                            || grid.Depth != _resampledFields.Depth
                            || grid.Spacing != _resampledFields.Spacing
                            || grid.Cubic != _resampledFields.Cubic)
                            throw new InvalidDataException(
                                "Landform checkpoint grid differs from resampling.");
                        _landformFields = grid;
                        _landformApplied = settings;
                        _landformDraft = settings;
                        _landformPreview = CreateResampledPreview(
                            grid, heights, types, 1);
                        _landformWater = CreateResampledPreview(
                            grid, heights, types, 2);
                        _landformDifference = CreateLandformDifference(
                            _resampledOverviewElevation, heights,
                            grid.PreviewWidth, grid.PreviewDepth);
                    });
                }, ReleaseLandforms)) return;
                if (!RestoreStage(WorldPipelineCheckpoints.HYDROLOGY, path =>
                {
                    ReadState(path, reader => _drainageFields = DrainageFields.ReadCheckpoint(
                        _landformFields, path, reader));
                    _drainageViews = CreateDrainageViews(_drainageFields, _drainageFields.ReadOverview());
                    _hydrologyView = 1;
                }, ReleaseHydrology)) return;
                if (!RestoreStage(WorldPipelineCheckpoints.INVENTORY, path =>
                {
                    ReadState(path, reader => _depressionInventory = DepressionInventory.ReadCheckpoint(_drainageFields, reader));
                    RefreshInventoryMatches();
                }, ReleaseDepressionInventory)) return;
                OpenTreatmentOverrides();
                if (_treatmentOverrides == null) return;
                if (!RestoreStage(WorldPipelineCheckpoints.TREATMENTS, path =>
                {
                    ReadState(path, reader =>
                    {
                        _treatmentPlan = DepressionTreatmentPlan.ReadCheckpoint(_depressionInventory,
                            _treatmentOverrides, reader, out var pixels);
                        _treatmentPreview = CreateTreatmentPreview(_treatmentPlan, pixels);
                        _treatmentCounts = TreatmentCounts(_treatmentPlan, out _treatmentLimited);
                        _treatmentSettings = _treatmentPlan.Applied;
                    });
                }, ReleaseTreatmentPlan)) return;
                if (!RestoreStage(WorldPipelineCheckpoints.LOCAL_CONDITIONING, path =>
                {
                    ReadState(path, reader =>
                    {
                        _localConditioning = LocalConditionedFields.ReadCheckpoint(_treatmentPlan, path, reader,
                            out var heights, out var types, out var delta);
                        _conditioningViews = CreateConditioningViews(_localConditioning, heights, types, delta,
                            _localConditioning.After.ReadOverview());
                    });
                }, ReleaseLocalConditioning)) return;
                if (AppliedEnvironmentKey != null && !_environmentBlocked)
                    RestoreStage(WorldPipelineCheckpoints.RUNOFF, path =>
                    {
                        RunoffFields result = null; Color32[][] pixels = null;
                        ReadState(path, reader => result = RunoffFields.ReadCheckpoint(_localConditioning,
                            Checkpoints.LastTerrainKey, AppliedEnvironmentKey, path, reader, out pixels));
                        var views = CreateRunoffViews(result, pixels);
                        _runoffFields = result; _runoffViews = views;
                    }, ReleaseRunoff);
                RestoreDerivedPipeline();
                RestoreWorldRefinement();
                RestoreWorldEden();
            }
            finally
            {
                RestoreCheckpointView();
                if (string.IsNullOrEmpty(_checkpointStatus)) _checkpointStatus = $"{Math.Min(Checkpoints.Count, 10)}/10 checkpoints restored.";
            }
        }

        private static Texture2D[] CreateDerivedViews(Color32[][] pixels, int width, int depth)
        {
            var views = new Texture2D[pixels.Length];
            try
            {
                for (var i = 0; i < views.Length; i++)
                {
                    views[i] = new Texture2D(width, depth, TextureFormat.RGBA32, false, true)
                    { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                    views[i].SetPixels32(pixels[i]);
                    views[i].Apply(false, true);
                }
                return views;
            }
            catch
            {
                DestroyDrainageViews(views);
                throw;
            }
        }

        private void RestoreDerivedPipeline()
        {
            if (!ConditioningCurrent) return;
            var grid = _localConditioning.Grid;
            var previewBytes = 4L * grid.PreviewWidth * grid.PreviewDepth;
            var k = TerrainMorphology.AnalysisCellSize(grid) / grid.Spacing;
            var cellWidth = (grid.Width - 1) / k;
            var cellDepth = (grid.Depth - 1) / k;
            var cells = (long)cellWidth * cellDepth;
            void Restore(WorldPipelineCheckpoints.DerivedStage stage, long limit,
                Action<BinaryReader> decode, Action publish, Action cleanup)
            {
                var index = (int)stage;
                var parent = DerivedParent(stage);
                if (parent == null) { _derivedStatus[index] = "Parent unavailable"; return; }
                try
                {
                    var required = checked(limit + cells + RetainedMorphologyBytes() + (_valleys?.ResultBytes ?? 0L)
                        + 7L * previewBytes + 1048576L
                        + (stage == WorldPipelineCheckpoints.DerivedStage.Morphology
                            ? WorldDerivedPlaneStore.MAX_CACHE_BYTES - 56L * cells : 0L));
                    var physical = (long)SystemInfo.systemMemorySize * 1024L * 1024L;
                    if (required > 4096L * 1024L * 1024L || physical > 0 && required > physical / 2)
                        throw new InvalidOperationException("Derived checkpoint exceeds restore memory limit.");
                    var id = Checkpoints.ReadDerived(stage, parent, limit, decode);
                    if (id == null) { cleanup(); _derivedStatus[index] = "Not saved or stale"; return; }
                    _treatmentOverrides.EnsureUnchanged();
                    publish();
                    _derivedIDs[index] = id;
                    _derivedStatus[index] = "Restored";
                }
                catch (OperationCanceledException)
                {
                    cleanup();
                    throw;
                }
                catch (Exception exception)
                {
                    cleanup();
                    _derivedStatus[index] = "Not restored: " + exception.Message;
                }
            }

            ValleyNetwork valleys = null; Texture2D[] valleyViews = null;
            Restore(WorldPipelineCheckpoints.DerivedStage.Valleys,
                4L * ValleyNetwork.MAX_SELECTED_SAMPLES + 40L * ValleyNetwork.MAX_SEGMENTS + 3L * previewBytes + 1048576L,
                reader =>
                {
                    valleys = ValleyNetwork.ReadCheckpoint(_localConditioning, reader, out var pixels);
                    valleyViews = CreateDerivedViews(new[] { pixels }, grid.PreviewWidth, grid.PreviewDepth);
                },
                () => { _valleys = valleys; _valleyOverlay = valleyViews[0]; valleyViews = null; _valleyMinimumArea = valleys.MinimumArea; },
                () => DestroyDrainageViews(valleyViews));

            TerrainMorphology morphology = null; Texture2D[] morphologyViews = null;
            WorldPipelineCheckpoints.DerivedScratch morphologyScratch = null;
            Restore(WorldPipelineCheckpoints.DerivedStage.Morphology,
                136L * cells + 48L * TerrainMorphology.MAX_REGIONS + 7L * previewBytes + 1048576L,
                reader =>
                {
                    morphologyScratch = Checkpoints.BeginDerivedScratch();
                    morphology = TerrainMorphology.ReadCheckpoint(_localConditioning, reader, morphologyScratch, out var pixels);
                    morphologyScratch = null;
                    morphologyViews = CreateDerivedViews(pixels, grid.PreviewWidth, grid.PreviewDepth);
                },
                () =>
                {
                    var a = morphology.Applied;
                    ReleaseMorphology();
                    _morphology = morphology; morphology = null; _morphologyViews = morphologyViews; morphologyViews = null;
                    _morphologyGentle = a.GentleDegrees; _morphologySteep = a.SteepDegrees;
                    _morphologyPosition = a.PositionStrength; _morphologyRelief = a.MinimumRelief;
                },
                () => { try { morphology?.Dispose(); } finally { morphologyScratch?.Dispose(); DestroyDrainageViews(morphologyViews); } });

            if (MorphologyCurrent)
            {
                CoastalMorphology coastal = null; Texture2D[] coastalViews = null;
                Restore(WorldPipelineCheckpoints.DerivedStage.Coastal,
                    43L * cells + 48L * TerrainMorphology.MAX_REGIONS + 2L * previewBytes + 1048576L,
                    reader =>
                    {
                        coastal = CoastalMorphology.ReadCheckpoint(_morphology, _coastFields, _coastProfiles, reader, out var pixels);
                        coastalViews = CreateDerivedViews(pixels, grid.PreviewWidth, grid.PreviewDepth);
                    },
                    () =>
                    {
                        _coastalMorphology = coastal; _coastalMorphologyViews = coastalViews; coastalViews = null;
                        _coastalSandy = coastal.Applied.Sandy; _coastalSheltered = coastal.Applied.Sheltered;
                        _coastalRocky = coastal.Applied.Rocky; _coastalInland = coastal.Applied.Inland;
                    },
                    () => DestroyDrainageViews(coastalViews));
            }

            if (ValleysCurrent && CoastalMorphologyCurrent)
            {
                TerrainContours contours = null; Texture2D[] contourViews = null;
                Restore(WorldPipelineCheckpoints.DerivedStage.Contours,
                    31L * cells + 6L * previewBytes + 1048576L,
                    reader =>
                    {
                        contours = TerrainContours.ReadCheckpoint(_morphology, _coastalMorphology, _valleys, reader, out var pixels);
                        contourViews = CreateDerivedViews(pixels, grid.PreviewWidth, grid.PreviewDepth);
                    },
                    () =>
                    {
                        _terrainContours = contours; _contourViews = contourViews; contourViews = null;
                        _microCatchmentArea = contours.MicroArea; _upperHillsidePosition = contours.UpperPosition;
                    },
                    () => DestroyDrainageViews(contourViews));
            }

            if (TerrainContoursCurrent)
            {
                ValleyExpansionPotential expansion = null; Texture2D[] expansionViews = null; Texture2D[] combined = null;
                Restore(WorldPipelineCheckpoints.DerivedStage.Expansion,
                    14L * cells + 4L * previewBytes + 1048576L,
                    reader =>
                    {
                        expansion = ValleyExpansionPotential.ReadCheckpoint(_terrainContours, reader, out var pixels);
                        expansionViews = CreateDerivedViews(pixels, grid.PreviewWidth, grid.PreviewDepth);
                        combined = new Texture2D[TerrainContours.VIEW_COUNT + expansionViews.Length];
                        Array.Copy(_contourViews, combined, TerrainContours.VIEW_COUNT);
                        Array.Copy(expansionViews, 0, combined, TerrainContours.VIEW_COUNT, expansionViews.Length);
                    },
                    () =>
                    {
                        _expansion = expansion; _contourViews = combined; expansionViews = null;
                        _expansionGrade = expansion.GradePercent; _expansionRise = expansion.RiseScale;
                        _expansionScore = expansion.ScoreCutoff; _expansionArea = expansion.MinimumArea;
                        _preserveExpansionUplands = expansion.PreserveUplands; _expansionUplandPosition = expansion.UplandPosition;
                    },
                    () => DestroyDrainageViews(expansionViews));
            }

            if (ExpansionCurrent)
            {
                ValleyTerraceProposal terraces = null; Texture2D[] terraceViews = null; Texture2D[] combined = null;
                Restore(WorldPipelineCheckpoints.DerivedStage.Terraces,
                    17L * cells + ValleyTerraceProposal.VIEW_COUNT * previewBytes + 1048576L,
                    reader =>
                    {
                        terraces = ValleyTerraceProposal.ReadCheckpoint(_expansion, reader, out var pixels);
                        terraceViews = CreateDerivedViews(pixels, grid.PreviewWidth, grid.PreviewDepth);
                        var retained = TerrainContours.VIEW_COUNT + ValleyExpansionPotential.VIEW_COUNT;
                        combined = new Texture2D[retained + terraceViews.Length];
                        Array.Copy(_contourViews, combined, retained);
                        Array.Copy(terraceViews, 0, combined, retained, terraceViews.Length);
                    },
                    () =>
                    {
                        _terraces = terraces; _contourViews = combined; terraceViews = null;
                        _terraceCut = terraces.MaximumCut; _terraceTransition = terraces.TransitionPercent;
                        _terraceWidth = terraces.MinimumWidth;
                    },
                    () => DestroyDrainageViews(terraceViews));
            }
            for (var i = 0; i < _derivedStatus.Length; i++)
                if (_derivedStatus[i] == null) _derivedStatus[i] = "Parent unavailable";
        }

        private void SetCoastDraft(CoastlineConditionedFields.Settings value)
        {
            _coastSea = value.Sea; _coastFreeboard = value.Freeboard; _coastLandWidth = value.LandWidth;
            _coastOffshoreDepth = value.OffshoreDepth; _coastShelfWidth = value.ShelfWidth;
            _coastDeepOceanDepth = value.DeepOceanDepth;
        }

        private void SaveCheckpointView()
        {
            if (_checkpoints == null || _viewport == null) return;
            try
            {
                Checkpoints.SaveView(writer =>
                {
                    writer.Write(4); writer.Write(Checkpoints.AlignmentKey); writer.Write(Checkpoints.LastTerrainKey);
                    writer.Write((int)_selectedStage); writer.Write(_reconstructionOperation); writer.Write(_inspectorTab);
                    _viewport.WriteCheckpointView(writer);
                    CoastlineConditionedFields.WriteSettings(writer, CoastDraft);
                    writer.Write(_dequantisationStrength);
                    writer.Write(_reconstructionScale); writer.Write(_reconstructionStrength); writer.Write(_reconstructionLimit);
                    writer.Write(_resamplingSpacing); writer.Write(_resamplingMethod); writer.Write(false); // Reserved legacy solver flag
                    writer.Write(_preferenceKind); writer.Write(_preferenceRadius);
                    writer.Write(_preferenceStrength); writer.Write(_erasePreferences);
                    writer.Write(_dequantisationView); writer.Write(_elevationView); writer.Write(_resamplingView); writer.Write(_featureMapView);
                    CoastalPreferenceField.WriteCheckpoint(_coastPreferences, writer);
                    var mapGroup = _showMorphology ? 1 : _showValleys ? 2 : ShowingConditionedMap ? 3
                        : ShowingRunoffMap ? 4 : ShowingTreatmentMap ? 5 : 0;
                    var mapView = mapGroup == 1
                        ? (_morphologyView >= FLOODPLAIN_FIRST_VIEW ? 8 : _morphologyView)
                        : mapGroup == 3 ? _conditioningView
                        : mapGroup == 4 ? _runoffView : _hydrologyView;
                    writer.Write(mapGroup); writer.Write(mapView); writer.Write(_hydrologySetupGroup);
                    writer.Write(_hydrologyControlPage); writer.Write(_hydrologyDiagnosticPage); writer.Write(_morphologySelection);
                    writer.Write(_valleyMinimumArea);
                    writer.Write(_morphologyGentle); writer.Write(_morphologySteep); writer.Write(_morphologyPosition); writer.Write(_morphologyRelief);
                    writer.Write(_microCatchmentArea); writer.Write(_upperHillsidePosition);
                    writer.Write(_expansionGrade); writer.Write(_expansionRise); writer.Write(_expansionScore); writer.Write(_expansionArea);
                    writer.Write(_preserveExpansionUplands); writer.Write(_expansionUplandPosition);
                    writer.Write(_terraceCut); writer.Write(_terraceTransition); writer.Write(_terraceWidth);
                    writer.Write(Checkpoints.LastTerrainKey);
                    foreach (var id in _derivedIDs) writer.Write(id ?? "");
                    writer.Write(_coastalSandy); writer.Write(_coastalSheltered); writer.Write(_coastalRocky); writer.Write(_coastalInland);
                    _landformDraft.WriteCheckpoint(writer);
                });
            }
            catch (Exception exception) { Debug.LogWarning("Could not save terrain editor view: " + exception.Message); }
        }

        private void RestoreCheckpointView()
        {
            try
            {
                Checkpoints.ReadView(reader =>
                {
                    var version = reader.ReadInt32();
                    if (version != 1 && version != 2 && version != 3 && version != 4) throw new InvalidDataException("Unknown terrain view format.");
                    var alignment = reader.ReadString(); var last = reader.ReadString();
                    var stage = reader.ReadInt32(); var operation = reader.ReadInt32(); var tab = reader.ReadInt32();
                    var x = reader.ReadDouble(); var z = reader.ReadDouble(); var metres = reader.ReadDouble();
                    var settings = CoastlineConditionedFields.ReadSettings(reader, false);
                    var dequant = reader.ReadSingle(); var scale = reader.ReadSingle();
                    var strength = reader.ReadSingle(); var limit = reader.ReadSingle();
                    var spacing = reader.ReadInt32(); var method = reader.ReadInt32();
                    reader.ReadBoolean(); // Reserved legacy solver flag
                    var brushKind = reader.ReadInt32(); var brushRadius = reader.ReadSingle();
                    var brushStrength = reader.ReadSingle(); var brushErase = reader.ReadBoolean();
                    var dv = reader.ReadInt32(); var ev = reader.ReadInt32(); var rv = reader.ReadInt32(); var fv = reader.ReadInt32();
                    var sameAlignment = _alignedFields != null && alignment == Checkpoints.AlignmentKey;
                    var preferences = sameAlignment ? CoastalPreferenceField.ReadCheckpoint(_alignedFields, reader) : null;
                    if (sameAlignment && version >= 2)
                    {
                        var group = reader.ReadInt32(); var map = reader.ReadInt32(); var setup = reader.ReadInt32();
                        var page = reader.ReadInt32(); var diagnostic = reader.ReadInt32(); var selection = reader.ReadInt32();
                        var valley = reader.ReadDouble();
                        var gentle = reader.ReadDouble(); var steep = reader.ReadDouble();
                        var position = reader.ReadDouble(); var relief = reader.ReadDouble();
                        var micro = reader.ReadDouble(); var upper = reader.ReadSingle();
                        var grade = reader.ReadSingle(); var rise = reader.ReadSingle(); var score = reader.ReadSingle(); var area = reader.ReadSingle();
                        var preserve = reader.ReadBoolean(); var upland = reader.ReadSingle();
                        var cut = reader.ReadSingle(); var transition = reader.ReadSingle(); var width = reader.ReadInt32();
                        var terrain = WorldPipelineCheckpoints.ReadDerivedHeaderString(reader, 32); var ids = new string[6];
                        for (var i = 0; i < ids.Length; i++) ids[i] = WorldPipelineCheckpoints.ReadDerivedHeaderString(reader, 32);
                        var coastalDraft = version >= 3
                            ? new CoastalMorphology.Settings(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32())
                            : CoastalMorphology.DEFAULT_SETTINGS;
                        if (version >= 4) _landformDraft = PreHydrologyRelief.Settings.ReadCheckpoint(reader);
                        bool Match(int i) => string.Equals(ids[i], _derivedIDs[i] ?? "", StringComparison.Ordinal);
                        if (terrain == Checkpoints.LastTerrainKey)
                        {
                            if (Match(0) && double.IsFinite(valley)) _valleyMinimumArea = Math.Clamp(valley, .1d, 100d);
                            if (Match(1) && double.IsFinite(gentle) && double.IsFinite(steep) && double.IsFinite(position) && double.IsFinite(relief))
                            {
                                _morphologyGentle = Math.Clamp(gentle, 3d, 15d); _morphologySteep = Math.Clamp(steep, 16d, 45d);
                                _morphologyPosition = Math.Clamp(position, .3d, 1.2d); _morphologyRelief = Math.Clamp(relief, 2d, 32d);
                            }
                            if (version >= 3)
                            {
                                var restored = Match(1) && coastalDraft.Valid ? coastalDraft : CoastalMorphology.DEFAULT_SETTINGS;
                                _coastalSandy = restored.Sandy; _coastalSheltered = restored.Sheltered;
                                _coastalRocky = restored.Rocky; _coastalInland = restored.Inland;
                            }
                            var coastalInvalidation = _derivedIDs[0] != null && _derivedIDs[1] != null && Match(0) && Match(1)
                                && _derivedIDs[2] == null && _derivedIDs[3] == null && _derivedIDs[4] == null && _derivedIDs[5] == null;
                            if ((coastalInvalidation || _derivedIDs[0] != null && _derivedIDs[1] != null && _derivedIDs[2] != null
                                && Match(0) && Match(1) && Match(2) && Match(3)) && double.IsFinite(micro) && float.IsFinite(upper))
                            { _microCatchmentArea = Math.Clamp(micro, 0d, 2d); _upperHillsidePosition = Mathf.Clamp(upper, TerrainContours.MIN_UPPER_POSITION, TerrainContours.MAX_UPPER_POSITION); }
                            if ((coastalInvalidation || _derivedIDs[3] != null && Match(3)
                                && (_derivedIDs[4] == null || Match(4))) && float.IsFinite(grade)
                                && float.IsFinite(rise) && float.IsFinite(score) && float.IsFinite(area) && float.IsFinite(upland))
                            {
                                _expansionGrade = Mathf.Clamp(grade, 1f, 15f); _expansionRise = Mathf.Clamp(rise, 5f, 200f);
                                _expansionScore = Mathf.Clamp(score, .05f, .95f); _expansionArea = Mathf.Clamp(area, .01f, 2f);
                                _preserveExpansionUplands = preserve; _expansionUplandPosition = Mathf.Clamp(upland, ValleyExpansionPotential.MIN_UPLAND_POSITION, ValleyExpansionPotential.MAX_UPLAND_POSITION);
                            }
                            if ((coastalInvalidation || _derivedIDs[3] != null && Match(3)
                                && _derivedIDs[4] == null && _derivedIDs[5] == null
                                || _derivedIDs[4] != null && Match(4)
                                && (_derivedIDs[5] == null || Match(5)))
                                && float.IsFinite(cut) && float.IsFinite(transition))
                            { _terraceCut = Mathf.Clamp(cut, 0f, 2000f); _terraceTransition = Mathf.Clamp(transition, _expansionGrade, 100f); _terraceWidth = 32 * Mathf.Clamp(Mathf.RoundToInt(width / 32f), 1, 32); }
                            _hydrologySetupGroup = Mathf.Clamp(setup, 0, HYDROLOGY_SETUP_GROUPS.Length - 1);
                            _hydrologyControlPage = Mathf.Clamp(page, 0, HYDROLOGY_CONTROL_PAGES.Length - 1);
                            _hydrologyDiagnosticPage = Mathf.Clamp(diagnostic, 0, HYDROLOGY_DIAGNOSTIC_PAGES.Length - 1);
                            if (group == 1 && map >= 6 && !CoastalMorphologyCurrent && MorphologyCurrent)
                            {
                                map = 0;
                                _hydrologySetupGroup = SETUP_COASTAL;
                                _hydrologyControlPage = 0;
                            }
                            if (group == 1 && map >= EXPANSION_FIRST_VIEW && !ExpansionCurrent && TerrainContoursCurrent)
                            {
                                map = 8;
                                _hydrologySetupGroup = SETUP_EXPANSION;
                                _hydrologyControlPage = 0;
                            }
                            if (group == 1 && map >= TERRACE_FIRST_VIEW)
                            {
                                if (TerracesCurrent && map == TERRACE_FIRST_VIEW + 5)
                                    map = TERRACE_FIRST_VIEW + 4;
                                else if (!TerracesCurrent && ExpansionCurrent)
                                {
                                    map = EXPANSION_FIRST_VIEW;
                                    _hydrologySetupGroup = SETUP_TERRACES;
                                    _hydrologyControlPage = 0;
                                }
                            }
                            if (group == 1 && MorphologyCurrent && map >= 0
                                && (map < 6 || map < 8 && CoastalMorphologyCurrent
                                    || map >= 8 && map < EXPANSION_FIRST_VIEW && TerrainContoursCurrent
                                    || map >= EXPANSION_FIRST_VIEW && map < TERRACE_FIRST_VIEW && ExpansionCurrent
                                    || map >= TERRACE_FIRST_VIEW && TerracesCurrent)
                                && (map < 8 || _contourViews != null && map - 8 < _contourViews.Length))
                            {
                                _showMorphology = true; _showValleys = false; _morphologyView = map;
                                _runoffView = -1; _conditioningView = -1; _showTreatmentMap = false;
                                _morphologySelection = selection >= 0 && selection < (long)_morphology.Width * _morphology.Depth ? selection : -1;
                            }
                            else if (group == 2 && ValleysCurrent)
                            { _showValleys = true; _showMorphology = false; _runoffView = -1; _conditioningView = -1; _showTreatmentMap = false; }
                            else if (group == 3 && ConditioningCurrent && _conditioningViews != null && (uint)map < (uint)_conditioningViews.Length)
                            { _showValleys = false; _showMorphology = false; _runoffView = -1; _conditioningView = map; _showTreatmentMap = false; }
                            else if (group == 4 && RunoffCurrent && _runoffViews != null && (uint)map < (uint)_runoffViews.Length)
                            { _showValleys = false; _showMorphology = false; _runoffView = map; _conditioningView = -1; _showTreatmentMap = false; }
                            else if (group == 5 && TreatmentCurrent && _treatmentPreview != null)
                            { _showValleys = false; _showMorphology = false; _runoffView = -1; _conditioningView = -1; _showTreatmentMap = true; }
                            else if (group == 0 && (uint)map < (uint)HYDROLOGY_VIEWS.Length)
                            { _showValleys = false; _showMorphology = false; _runoffView = -1; _conditioningView = -1; _showTreatmentMap = false; _hydrologyView = map; }
                            else if ((group == 1 || group == 2) && _conditioningViews != null)
                            {
                                _showMorphology = false; _showValleys = false; _runoffView = -1;
                                _conditioningView = 0; _showTreatmentMap = false; _morphologySelection = -1;
                            }
                            ResetInspectorScroll();
                        }
                    }
                    if (!sameAlignment) reader.BaseStream.Position = reader.BaseStream.Length;
                    if (reader.BaseStream.Position != reader.BaseStream.Length) throw new InvalidDataException("Invalid saved view.");
                    _viewport.RestoreCheckpointView(x, z, metres); _needsFrame = false;
                    if ((uint)stage < (uint)STAGE_NAMES.Length)
                        _selectedStage = stage == RETIRED_ZONES_STAGE || (PipelineStage)stage == PipelineStage.TerrainFeatures
                            ? PipelineStage.Texturing : (PipelineStage)stage;
                    _reconstructionOperation = Mathf.Clamp(operation, 0, 4); _inspectorTab = Mathf.Clamp(tab, 0, 1);
                    _dequantisationView = Mathf.Clamp(dv, 0, 3); _elevationView = Mathf.Clamp(ev, 0, 2);
                    _resamplingView = Mathf.Clamp(rv, 0, 3); _featureMapView = fv == 1 ? 1 : 0;
                    if (last == Checkpoints.LastTerrainKey || Checkpoints.Count == 5
                        && Checkpoints.RetiredFeatureKey != null && last == Checkpoints.RetiredFeatureKey)
                    {
                        SetCoastDraft(settings);
                        _dequantisationStrength = Mathf.Clamp01(dequant);
                        _reconstructionScale = Mathf.Clamp(scale, 100f, 800f);
                        _reconstructionStrength = Mathf.Clamp01(strength); _reconstructionLimit = Mathf.Clamp(limit, 25f, 300f);
                        if (Array.IndexOf(RESAMPLING_SPACINGS, spacing) >= 0) _resamplingSpacing = spacing;
                        _resamplingMethod = Mathf.Clamp(method, 0, 1);
                        _preferenceKind = Mathf.Clamp(brushKind, 1, 5);
                        _preferenceRadius = Mathf.Clamp(brushRadius, 64f, 16384f);
                        _preferenceStrength = Mathf.Clamp01(brushStrength); _erasePreferences = brushErase;
                    }
                    if (sameAlignment && preferences != null && preferences.Version >= (_coastPreferences?.Version ?? 0))
                    {
                        _coastPreferences = preferences; UpdatePreferenceOverlay();
                    }
                });
            }
            catch (Exception exception) { Debug.LogWarning("Could not restore terrain editor view: " + exception.Message); }
        }

        private void CheckpointPublished()
        {
            _checkpointStatus = $"{Math.Min(Checkpoints.Count, 10)}/10 terrain checkpoints saved.";
            Checkpoints.Prune();
        }


    }
}
