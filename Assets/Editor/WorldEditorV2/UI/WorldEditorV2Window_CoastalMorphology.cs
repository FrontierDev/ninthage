using System;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
        private static readonly string[] COASTAL_MORPHOLOGY_VIEWS = { "Coast-aware landforms", "Coastal extent / context" };
        private CoastalMorphology _coastalMorphology;
        private Texture2D[] _coastalMorphologyViews;
        private string _coastalMorphologyError;
        private bool _showCoastalMorphologyDiagnostics;
        private float _coastalFreeboard = float.NaN;
        private int _coastalFrontageKind = -1, _coastalMouthKind = -1, _coastalAssociatedKind = -1;
        private int _coastalSandy = 256, _coastalSheltered = 512, _coastalRocky = 64, _coastalInland = 256;
        private CoastalMorphology.Settings CoastalDraft => new(_coastalSandy, _coastalSheltered, _coastalRocky, _coastalInland);
        private bool CoastalMorphologyCurrent => MorphologyCurrent && CoastCurrent && _coastalMorphology != null
            && ReferenceEquals(_coastalMorphology.Base, _morphology) && ReferenceEquals(_coastalMorphology.Coast, _coastFields)
            && ReferenceEquals(_coastalMorphology.Profiles, _coastProfiles);
        private void ReleaseCoastalMorphology()
        {
            _derivedIDs[2] = null;
            _derivedStatus[2] = null;
            ReleaseTerrainContours();
            DestroyDrainageViews(_coastalMorphologyViews); _coastalMorphologyViews = null; _coastalMorphology = null;
            _coastalMorphologyError = null; _coastalFreeboard = float.NaN;
            if (_morphologyView >= 6) _morphologyView = 0;
        }
        private string CoastalMorphologyAdmissionError()
        {
            var error = CoastalMorphology.AdmissionError(_morphology, _coastFields, _coastProfiles);
            if (error != null) return error;
            var g = _morphology.Input.Grid;
            var baseBytes = _morphology.ResultBytes + 24L * g.PreviewWidth * g.PreviewDepth;
            var bytes = checked(CoastalMorphology.EstimatedWorkingBytes(_morphology, _coastProfiles.CrossingCount)
                + baseBytes + (_coastalMorphology?.ResultBytes ?? 0L)
                + (_coastalMorphologyViews == null ? 0L : 8L * g.PreviewWidth * g.PreviewDepth)
                + RetainedContourBytes());
            var physical = (long)SystemInfo.systemMemorySize * 1024L * 1024L;
            return bytes > 4096L * 1024L * 1024L || physical > 0 && bytes > physical / 2
                ? "Coastal morphology replacement exceeds the working memory limit including retained results."
                : null;
        }
        private void QueueCoastalMorphology()
        {
            if (IsBusy || !MorphologyCurrent || !CoastCurrent || _coastFields == null || _coastProfiles == null
                || CoastalMorphologyAdmissionError() != null || EditorApplication.isPlayingOrWillChangePlaymode) return;
            var source = _morphology; var coast = _coastFields; var profiles = _coastProfiles;
            var settings = CoastalDraft;
            var features = _featureDocument; var overrides = _treatmentOverrides; var token = ++_actionToken;
            _morphologyPending = true; _viewport?.CancelInteraction();
            EditorApplication.delayCall += () =>
            {
                if (this == null || token != _actionToken) return;
                Texture2D[] views = null;
                try
                {
                    if (!_morphologyPending || !MorphologyCurrent || !CoastCurrent || !ReferenceEquals(source, _morphology)
                        || !ReferenceEquals(coast, _coastFields) || !ReferenceEquals(profiles, _coastProfiles)
                        || !ReferenceEquals(features, _featureDocument) || !ReferenceEquals(overrides, _treatmentOverrides)
                        || !settings.Equals(CoastalDraft)
                        || EditorApplication.isPlayingOrWillChangePlaymode) return;
                    var admission = CoastalMorphologyAdmissionError();
                    if (admission != null) throw new InvalidOperationException(admission);
                    features.EnsureUnchangedForTreatment(); overrides.EnsureUnchanged();
                    var result = CoastalMorphology.Build(source, coast, profiles, settings, out var pixels); var g = source.Input.Grid;
                    views = new Texture2D[2];
                    for (var i = 0; i < views.Length; i++)
                    {
                        views[i] = new Texture2D(g.PreviewWidth, g.PreviewDepth, TextureFormat.RGBA32, false, true)
                        { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                        views[i].SetPixels32(pixels[i]); views[i].Apply(false, true);
                    }
                    features.EnsureUnchangedForTreatment(); overrides.EnsureUnchanged();
                    if (!settings.Equals(CoastalDraft)) throw new System.InvalidOperationException("Coastal extent settings changed during analysis.");
                    var id = SaveDerived(WorldPipelineCheckpoints.DerivedStage.Coastal, result.ResultBytes, 2,
                        writer => result.WriteCheckpoint(writer, pixels));
                    ReleaseCoastalMorphology(); _coastalMorphology = result; _coastalMorphologyViews = views; views = null;
                    _derivedIDs[2] = id; _derivedStatus[2] = "Saved";
                    _showMorphology = true; _morphologyView = 6; _showValleys = false; _runoffView = -1; _conditioningView = -1;
                    _showTreatmentMap = false; _morphologySelection = -1;
                }
                catch (Exception e) { _coastalMorphologyError = e.Message; }
                finally { DestroyDrainageViews(views); EditorUtility.ClearProgressBar(); _morphologyPending = false; Repaint(); }
            };
        }
        private void DrawCoastalMorphologyControls()
        {
            DrawInspectorHeading("Coastal morphology");
            DrawInspectorMetric("State", _coastalMorphology == null ? "Not built" : CoastalMorphologyCurrent ? "Current" : "Stale");
            int WidthField(string label, int value) => 32 * Mathf.Clamp(
                Mathf.RoundToInt(EditorGUILayout.IntField(label, value) / 32f), 1, 64);
            using (new EditorGUI.DisabledScope(IsBusy))
            {
                _coastalSandy = WidthField("Sandy extent (m)", _coastalSandy);
                _coastalSheltered = WidthField("Sheltered extent (m)", _coastalSheltered);
                _coastalRocky = WidthField("Rocky extent (m)", _coastalRocky);
                _coastalInland = WidthField("Lake extent (m)", _coastalInland);
            }
            HydrologyCaption("Extents are maximum connected land distances, including the frontage cell; they are not height caps.");
            if (CoastalMorphologyCurrent)
            {
                var applied = _coastalMorphology.Applied;
                DrawInspectorMetric("Applied sandy / sheltered", $"{applied.Sandy} / {applied.Sheltered} m");
                DrawInspectorMetric("Applied rocky / lake", $"{applied.Rocky} / {applied.Inland} m");
                if (!CoastalDraft.Equals(applied)) HydrologyCaption("Draft differs from applied extents. Reanalyse to apply.");
            }
            if (_coastFields != null) DrawInspectorMetric("Applied ocean sea level", $"{_coastFields.Applied.Sea:F2} m");
            HydrologyCaption("Ocean caps use applied sea level. Inland shoreline analysis uses local land-side shoreline elevation, not global sea level.");
            var error = CoastalMorphologyAdmissionError();
            if (error != null) HydrologyCaption(error);
            else DrawInspectorMetric("Estimated additional work", $"{CoastalMorphology.EstimatedWorkingBytes(_morphology, _coastProfiles.CrossingCount) / (1024d * 1024d * 1024d):F2} GiB");
            if (!string.IsNullOrEmpty(_coastalMorphologyError)) EditorGUILayout.HelpBox(_coastalMorphologyError, MessageType.Warning);
            if (_checkpoints == null) HydrologyCaption("Reopen the world to restore checkpoint storage.");
            if (_derivedStatus[2] != null) DrawInspectorMetric("Checkpoint", _derivedStatus[2]);
            using (new EditorGUI.DisabledScope(IsBusy || _checkpoints == null || !MorphologyCurrent || !CoastCurrent || error != null || EditorApplication.isPlayingOrWillChangePlaymode))
                if (HydrologyButton(_coastalMorphology == null ? "Analyse coastal morphology" : "Reanalyse coastal morphology")) QueueCoastalMorphology();
        }
        private void CaptureCoastalInspection()
        {
            _coastalFreeboard = float.NaN;
            _coastalFrontageKind = _coastalMouthKind = _coastalAssociatedKind = -1;
            if (!CoastalMorphologyCurrent || _morphologySelection < 0) return;
            var cell = _coastalMorphology.GetCell(_morphologySelection);
            if (cell.CrossingIndex >= 0)
            {
                _coastProfiles.GetAppliedCrossing(_coastFields.Plan, cell.CrossingIndex, out _, out _, out _, out var profile);
                _coastalFreeboard = profile.Freeboard;
            }
            var frontage = _coastalMorphology.GetFrontageCrossing(_morphologySelection);
            if (frontage >= 0) { _coastProfiles.GetAppliedCrossing(_coastFields.Plan, frontage, out _, out _, out var kind, out _); _coastalFrontageKind = kind; }
            if (cell.MouthCrossingIndex >= 0) { _coastProfiles.GetAppliedCrossing(_coastFields.Plan, cell.MouthCrossingIndex, out _, out _, out var kind, out _); _coastalMouthKind = kind; }
            if (cell.MouthFrontage >= 0)
            {
                var match = _coastalMorphology.GetFrontageCrossing(cell.MouthFrontage);
                if (match >= 0)
                {
                    _coastProfiles.GetAppliedCrossing(_coastFields.Plan, match, out _, out _, out var kind, out _); _coastalAssociatedKind = kind;
                }
            }
        }
        private void DrawCoastalMorphologyLegend()
        {
            if (_morphologyView == 6)
            {
                DrawSidebarMarker(new Color32(48,187,190,205), "Coastal lowland", _inspectorContentWidth);
                HydrologyCaption("Other colours use the base landform legend; coastal lowland is terrestrial.");
            }
            else
            {
                DrawSidebarMarker(new Color32(92,184,169,205), "Sandy coastal lowland (12 m cap)", _inspectorContentWidth);
                DrawSidebarMarker(new Color32(45,177,195,205), "Sheltered coastal lowland (24 m cap)", _inspectorContentWidth);
                DrawSidebarMarker(new Color32(150,150,150,190), "Unregistered frontage", _inspectorContentWidth);
                for (var i = 0; i <= 5; i++) DrawSidebarMarker(CoastlineProfiles.KindColour(i), $"Applied coast type {i} frontage", _inspectorContentWidth);
                DrawSidebarMarker(new Color32(104,173,206,205), "Inland coastal lowland", _inspectorContentWidth);
                DrawSidebarMarker(new Color32(134,184,214,205), "Inland gentle / sheltered frontage", _inspectorContentWidth);
                DrawSidebarMarker(new Color32(160,122,102,205), "Original steep / unresolved lake frontage — gentle target where connected", _inspectorContentWidth);
                DrawSidebarMarker(new Color32(235, 186, 98, 220), "Sandy target only", _inspectorContentWidth);
                DrawSidebarMarker(new Color32(53, 122, 151, 220), "Sheltered target only", _inspectorContentWidth);
                DrawSidebarMarker(new Color32(145, 145, 155, 220), "Rocky target context", _inspectorContentWidth);
                DrawSidebarMarker(new Color32(193, 145, 231, 220), "Lake gentle target only", _inspectorContentWidth);
                DrawSidebarMarker(Color.white, "Potential shoreline outlet ≥1 km²", _inspectorContentWidth);
                var applied = _coastalMorphology.Applied;
                HydrologyCaption($"Maximum connected extents: sandy {applied.Sandy} m, sheltered {applied.Sheltered} m, rocky {applied.Rocky} m, lake {applied.Inland} m. Target-only colours are not observed lowland.");
                HydrologyCaption("Original steep / unresolved lake frontage is a gentle target when a target is present.");
            }
            HydrologyCaption($"Frontage and outlet association are approximate at {_morphology.CellSize} m; white markers do not imply a river or playable floor.");
            HydrologyCaption("Coastal colours cover the terrestrial fraction only; outlet markers are separate.");
        }
        private void DrawCoastalMorphologySample()
        {
            if (!CoastalMorphologyCurrent || _morphologySelection < 0) return;
            var c = _coastalMorphology.GetCell(_morphologySelection); var b = _morphology.GetCell(_morphologySelection);
            DrawInspectorHeading("Coastal context");
            DrawInspectorMetric("Base / final landform", $"{b.Kind} / {c.Kind}");
            var targetKind = _coastalMorphology.TargetKindAt(_morphologySelection);
            var targetName = targetKind switch { 1 => "Sandy", 2 => "Rocky context", 4 => "Sheltered", CoastalMorphology.INLAND_TARGET => "Lake gentle", _ => "None" };
            DrawInspectorMetric("Target kind", targetName);
            if (targetKind != 255)
            {
                DrawInspectorMetric("Connected inland distance, incl. frontage cell", $"{_coastalMorphology.TargetDistanceAt(_morphologySelection)} m");
                DrawInspectorMetric("Applied target width", $"{_coastalMorphology.Applied.Width(targetKind)} m");
                var reference = _coastalMorphology.TargetDatumAt(_morphologySelection);
                if (float.IsFinite(reference))
                    DrawInspectorMetric(targetKind == CoastalMorphology.INLAND_TARGET ? "Land-side shoreline reference" : "Applied sea reference", $"{reference:F2} m");
            }
            DrawInspectorMetric("Shore coverage", b.IsMixed
                ? b.HasOcean ? "Mixed ocean/land" : "Mixed inland-water/land"
                : b.LandUnits > 0 ? "Full land" : "No land");
            DrawInspectorMetric("Base / final region", $"{b.RegionID} / {c.RegionID}");
            if (c.RegionID > 0)
            { var region = _coastalMorphology.GetRegion(c.RegionID); DrawInspectorMetric("Final region area", $"{_morphology.AreaFromUnits(region.LandAreaUnits):N3} km²"); }
            DrawInspectorMetric("Ocean frontage", c.Frontage ? "Yes" : "No");
            var frontageCrossing = _coastalMorphology.GetFrontageCrossing(_morphologySelection);
            DrawInspectorMetric("Frontage crossing / type", frontageCrossing >= 0 ? $"{frontageCrossing} / {_coastalFrontageKind}" : "Unmatched / not frontage");
            DrawInspectorMetric("Origin crossing / type", c.CrossingIndex < 0 ? "Unmatched" : $"{c.CrossingIndex} / {c.CoastKind}");
            if (float.IsFinite(_coastalFreeboard)) DrawInspectorMetric("Applied profile freeboard", $"{_coastalFreeboard:F2} m (context only)");
            if ((c.Frontage || c.CrossingIndex >= 0) && float.IsFinite(b.MeanHeight)) DrawInspectorMetric("Mean above sea", $"{b.MeanHeight - _coastalMorphology.Coast.Applied.Sea:F2} m");
            DrawInspectorMetric("Ocean profile allowance", c.CoastKind == 1 ? "12 m" : c.CoastKind == 4 ? "24 m" : "No promotion");
            var inland = _coastalMorphology.InlandKindAt(_morphologySelection);
            var datum = _coastalMorphology.InlandDatumAt(_morphologySelection);
            if (inland == CoastalMorphology.InlandShoreKind.SteepOrUnresolved
                && targetKind == CoastalMorphology.INLAND_TARGET
                && float.IsFinite(_morphology.InlandShoreHeightAt(_morphologySelection)))
                HydrologyCaption("Original steep / unresolved lake frontage — gentle target.");
            DrawInspectorMetric("Inland frontage", float.IsFinite(_morphology.InlandShoreHeightAt(_morphologySelection)) ? "Yes" : "No");
            if (float.IsFinite(datum))
            {
                DrawInspectorMetric("Inland shoreline context", inland.ToString());
                DrawInspectorMetric("Local shoreline reference", $"{datum:F2} m");
                DrawInspectorMetric("Land above local shoreline", $"{b.MeanHeight - datum:F2} m");
            }
            if (float.IsFinite(datum))
                DrawInspectorMetric("Inland allowance", inland == CoastalMorphology.InlandShoreKind.Sheltered ? "24 m" : inland == CoastalMorphology.InlandShoreKind.Gentle ? "12 m" : "No promotion");
            if (c.MouthIndex >= 0)
            {
                var g = _morphology.Input.Grid; var x = g.MinX + c.MouthIndex % g.Width * (double)g.Spacing; var z = g.MinZ + c.MouthIndex / g.Width * (double)g.Spacing;
                DrawInspectorMetric("Potential outlet (X, Z)", $"{x:F0}, {z:F0} m");
                DrawInspectorMetric("Ordinary upstream area", $"{_morphology.Input.After.AreaSquareMetres(c.MouthAreaUnits) / 1000000d:N3} km²");
                var mouthType = _coastalMorphology.MouthTypeAt(_morphologySelection);
                DrawInspectorMetric("Outlet type", mouthType == DrainageFields.LAKE_OUTLET ? "Inland water" : "Ocean");
                if (mouthType == DrainageFields.LAKE_OUTLET)
                {
                    if (c.MouthFrontage >= 0)
                        DrawInspectorMetric("Associated inland frontage", $"cell {c.MouthFrontage}, {_coastalMorphology.InlandKindAt(c.MouthFrontage)}");
                    else HydrologyCaption("Inland outlet frontage association unmatched.");
                    return;
                }
                DrawInspectorMetric("Outlet crossing / type", c.MouthCrossingIndex < 0 ? "Unmatched" : $"{c.MouthCrossingIndex} / {_coastalMouthKind}");
                if (c.MouthFrontage >= 0)
                {
                    var associated = _coastalMorphology.GetCell(c.MouthFrontage);
                    DrawInspectorMetric("Associated frontage", $"cell {c.MouthFrontage}, type {_coastalAssociatedKind}, {associated.Kind}, region {associated.RegionID}");
                }
                else HydrologyCaption("Outlet frontage association unmatched.");
            }
        }
        private void DrawCoastalMorphologyDiagnostics()
        {
            _showCoastalMorphologyDiagnostics = EditorGUILayout.Foldout(_showCoastalMorphologyDiagnostics, "Coastal morphology", true);
            if (!_showCoastalMorphologyDiagnostics) return;
            if (_coastalMorphology == null) { HydrologyCaption("Analyse coastal morphology in Setup first."); return; }
            var c = _coastalMorphology; DrawInspectorMetric("State", CoastalMorphologyCurrent ? "Current" : "Stale");
            for (var i = (int)TerrainMorphology.Landform.ValleyLowland;
                 i <= (int)TerrainMorphology.Landform.CoastalLowland; i++)
            {
                var kind = (TerrainMorphology.Landform)i;
                DrawInspectorMetric(kind.ToString(),
                    $"{c.Count(kind):N0} / {_morphology.AreaFromUnits(c.ClassAreaUnits(kind)):N3} km²");
            }
            DrawInspectorMetric("Ocean sandy / sheltered lowland",
                $"{_morphology.AreaFromUnits(c.SandyAreaUnits):N3} / {_morphology.AreaFromUnits(c.ShelteredAreaUnits):N3} km²");
            DrawInspectorMetric("Sandy / sheltered target area", $"{_morphology.AreaFromUnits(c.TargetAreaUnits(1)):N3} / {_morphology.AreaFromUnits(c.TargetAreaUnits(4)):N3} km²");
            DrawInspectorMetric("Rocky / lake target area", $"{_morphology.AreaFromUnits(c.TargetAreaUnits(2)):N3} / {_morphology.AreaFromUnits(c.TargetAreaUnits(CoastalMorphology.INLAND_TARGET)):N3} km²");
            DrawInspectorMetric("Frontage / unmatched", $"{c.FrontageCells:N0} / {c.UnmatchedFrontageCells:N0}");
            DrawInspectorMetric("Ocean / inland raw outlets", $"{c.RawOceanOutlets:N0} / {c.RawInlandOutlets:N0}");
            DrawInspectorMetric("All shoreline representatives / matched", $"{c.MouthCells:N0} / {c.MatchedMouthCells:N0}");
            DrawInspectorMetric("Inland matched / frontage cells", $"{c.InlandMatchedMouthCells:N0} / {c.InlandFrontageCells:N0}");
            DrawInspectorMetric("Inland lowland area", $"{_morphology.AreaFromUnits(c.InlandLowlandUnits):N3} km²");
            DrawInspectorMetric("Final regions", c.RegionCount.ToString("N0"));
            DrawInspectorMetric("Elapsed / retained", $"{c.Seconds:F2} s / {c.ResultBytes / (1024d * 1024d):N1} MiB");
            HydrologyCaption("Observed lowlands use existing terrain; target extents do not imply terrain alteration or lake water elevation.");
        }
    }
}
