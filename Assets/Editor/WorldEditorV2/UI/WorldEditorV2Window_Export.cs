using System;
using System.IO;
using Game.Client.Rendering;
using Game.Editor.WorldEditorV2.Data;
using Game.Shared;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
        private static readonly string[] EXPORT_SIZES = { "1 chunk (256 m)", "1 km (4 × 4 chunks)", "4 km (16 × 16 chunks)", "16 km (64 × 64 chunks)", "Whole world" };
        private static readonly int[] EXPORT_SIDES = { 1, 4, 16, 64, 0 };
        private const int EXPORT_WHOLE_WORLD = 4;
        private const float EXPORT_BYTES_PER_TILE = 132f * 1024f;

        private bool FinalStage => _selectedStage == PipelineStage.Final;
        private bool ExportClickReady => FinalStage && EdenCurrent && !IsBusy && !EditorApplication.isPlayingOrWillChangePlaymode && _inspectorTab == 0;

        private int _exportSize = 2;
        private Vector2Int _exportCentre;
        private bool _exportCentreSet, _exportOverwrite, _exportAutoPaint = true;
        private TerrainDetailSettings? _exportDetail;
        private CliffMeshSettings? _exportCliffs;
        private TerrainChunkExport.Counts? _exportCounts;
        private string _exportError, _exportResult;
        private float _exportHeightMin, _exportHeightMax;
        private int _exportManifestTiles = -1;
        private long _exportDataBytes;
        private TerrainChunkExport.PaintInputs _exportPaint;
        private string _exportPaintStatus, _exportPaintKey, _exportCountsPaintKey;

        // The chunk rectangle (in chunk coordinates) the export covers, kept inside the world.
        private void ExportArea(out int x0, out int z0, out int width, out int depth)
        {
            var grid = _worldEden.Grid;
            var min = grid.Definition.MinChunk;
            var tilesX = (grid.Width - 1) * grid.Spacing / TerrainChunkExport.CHUNK_METRES;
            var tilesZ = (grid.Depth - 1) * grid.Spacing / TerrainChunkExport.CHUNK_METRES;
            var side = EXPORT_SIDES[_exportSize];
            if (side == 0)
            {
                x0 = min.x; z0 = min.y; width = tilesX; depth = tilesZ;
                return;
            }
            if (!_exportCentreSet)
            {
                _exportCentre = new Vector2Int(min.x + tilesX / 2, min.y + tilesZ / 2);
                _exportCentreSet = true;
            }
            width = Math.Min(side, tilesX);
            depth = Math.Min(side, tilesZ);
            x0 = Math.Clamp(_exportCentre.x - (width - 1) / 2, min.x, min.x + tilesX - width);
            z0 = Math.Clamp(_exportCentre.y - (depth - 1) / 2, min.y, min.y + tilesZ - depth);
        }

        private void ExportMapClick(double x, double z, double metresPerPoint)
        {
            if (!ExportClickReady) return;
            var grid = _worldEden.Grid;
            var min = grid.Definition.MinChunk;
            var cx = (int)Math.Floor(x / TerrainChunkExport.CHUNK_METRES + 0.5d);
            var cz = (int)Math.Floor(z / TerrainChunkExport.CHUNK_METRES + 0.5d);
            if (cx < min.x || cz < min.y
                || cx >= min.x + (grid.Width - 1) * grid.Spacing / TerrainChunkExport.CHUNK_METRES
                || cz >= min.y + (grid.Depth - 1) * grid.Spacing / TerrainChunkExport.CHUNK_METRES) return;
            _exportCentre = new Vector2Int(cx, cz);
            _exportCentreSet = true;
            QueueExportCounts();
            Repaint();
        }

        private const string EXPORT_UNBAKED_WARNING =
            "Rule inputs are not baked or are out of date: tiles will be grey. Bake them in Texturing > Diagnostics.";

        // The saved texture document, its current rule bake and its palette; null (with a status) unless the bake is up to date.
        // Cached by the files that decide it, so it is cheap to ask every repaint.
        private TerrainChunkExport.PaintInputs EnsureExportPaint()
        {
            var sourceKey = AzgaarEnvironmentalFields.TerrainKey(_provider.SourcePath);
            var palettePath = TerrainMaterialArrayBuilder.PalettePath(sourceKey);
            var key = string.Join("|", _worldEden.GenerationID, _geologyHash, _ruleStamp,
                File.GetLastWriteTimeUtc(Path.Combine(TerrainRuleBake.Folder(sourceKey), "manifest.bin")).Ticks,
                File.GetLastWriteTimeUtc(TerrainTextureStore.StorePath(sourceKey)).Ticks,
                File.GetLastWriteTimeUtc(palettePath).Ticks);
            if (key == _exportPaintKey) return _exportPaint;
            _exportPaintKey = key;
            _exportPaint = null;
            _exportPaintStatus = "not baked";
            try
            {
                var document = TerrainTextureStore.Open(sourceKey);
                var data = document == null ? null : TerrainRuleBake.Open(sourceKey);
                if (data == null) return null;
                _exportPaintStatus = "out of date";
                var palette = AssetDatabase.LoadAssetAtPath<TerrainMaterialPalette>(palettePath);
                if (palette == null || palette.ContentHash != data.PaletteHash || RuleInputsMissing(document) != null) return null;
                var status = TerrainRuleBake.GetStatus(sourceKey, TerrainRuleBake.InputKey(_worldEden, _drainageFields, _geologyHash, document),
                    TerrainRuleBake.TablesKey(document, palette.ContentHash));
                if (status != TerrainRuleBake.BakeStatus.UpToDate) return null;
                _exportPaintStatus = "up to date";
                _exportPaint = new TerrainChunkExport.PaintInputs { Data = data, Palette = palette, Rules = document.Rules };
            }
            catch (Exception exception) { _exportError = exception.Message; }
            return _exportPaint;
        }

        // Rewrites only the global paint tables asset, so rule changes reach the game without a re-export.
        private void UpdatePaintTables()
        {
            _exportError = null;
            try
            {
                TerrainChunkExport.WriteTablesAsset(_exportPaint);
                _exportResult = "Updated the paint tables.";
            }
            catch (Exception exception) { _exportError = exception.Message; }
        }

        private void QueueExportCounts()
        {
            _exportCountsPaintKey = _exportPaintKey;
            _exportCounts = null;
            EditorApplication.delayCall += ComputeExportCounts;
        }

        private void ComputeExportCounts()
        {
            if (this == null || !FinalStage || !EdenCurrent || _exportSize == EXPORT_WHOLE_WORLD) return;
            try
            {
                var export = new TerrainChunkExport(_worldEden.Grid, _worldEden.GenerationID, EnsureExportPaint());
                ExportArea(out var x0, out var z0, out var width, out var depth);
                var min = export.MinChunk;
                if (export.Count(x0 - min.x, z0 - min.y, width, depth, out var counts)) _exportCounts = counts;
            }
            catch (Exception exception) { _exportError = exception.Message; }
            Repaint();
        }

        private void RefreshExportInfo()
        {
            var export = new TerrainChunkExport(_worldEden.Grid, _worldEden.GenerationID);
            _exportHeightMin = export.HeightMin;
            _exportHeightMax = export.HeightMax;
            _exportManifestTiles = export.ManifestTileCount;
            _exportDataBytes = TerrainChunkExport.DataBytesOnDisk();
        }

        private static string ExportGroundLayerName()
        {
            var guids = AssetDatabase.FindAssets("t:GameConfiguration");
            var configuration = guids.Length > 0 ? AssetDatabase.LoadAssetAtPath<GameConfiguration>(AssetDatabase.GUIDToAssetPath(guids[0])) : null;
            return configuration != null && !string.IsNullOrWhiteSpace(configuration.GroundDetectionMaskName)
                ? configuration.GroundDetectionMaskName : TerrainChunkExport.TERRAIN_OBJECT_NAME;
        }

        private void RunExport()
        {
            _exportError = null;
            _exportResult = null;
            try
            {
                var export = new TerrainChunkExport(_worldEden.Grid, _worldEden.GenerationID, EnsureExportPaint());
                ExportArea(out var x0, out var z0, out var width, out var depth);
                var min = export.MinChunk;
                if (_exportSize == EXPORT_WHOLE_WORLD)
                {
                    var land = export.CountLand(0, 0, width, depth);
                    if (land < 0) return;
                    if (!EditorUtility.DisplayDialog("Export the whole world",
                        $"{land:N0} land chunks will be exported, using about {land * EXPORT_BYTES_PER_TILE / (1024f * 1024f):N0} MB of disk.", "Export", "Cancel")) return;
                }
                var report = export.Export(x0 - min.x, z0 - min.y, width, depth, _exportOverwrite, ExportGroundLayerName(), _exportAutoPaint);
                _exportResult = ExportSummary(report);
                if (_exportPaint == null) _exportResult += " " + EXPORT_UNBAKED_WARNING;
                if (_exportOpenAfter && !report.Cancelled && _exportSize != EXPORT_WHOLE_WORLD && width * depth <= OPEN_AFTER_EXPORT_MAX_CHUNKS)
                    TerrainTileScenes.Load(x0, z0, width, depth, out _);
            }
            catch (Exception exception) { _exportError = exception.Message; }
            RefreshExportInfo();
            if (_exportSize != EXPORT_WHOLE_WORLD) QueueExportCounts();
        }

        private void DrawExportControls()
        {
            if (!EdenCurrent)
            {
                EditorGUILayout.HelpBox("Run the Erosion stage first.", MessageType.Info);
                return;
            }
            using (new EditorGUI.DisabledScope(IsBusy || EditorApplication.isPlayingOrWillChangePlaymode))
            {
                DrawInspectorHeading("1. Area");
                HydrologyCaption("Click the map to choose the area to export.");
                var size = HydrologyPopup("Size", _exportSize, EXPORT_SIZES);
                if (size != _exportSize)
                {
                    _exportSize = size;
                    QueueExportCounts();
                }
                ExportArea(out var x0, out var z0, out var width, out var depth);
                DrawInspectorMetric("Chunks", $"X {x0}..{x0 + width - 1}, Y {z0}..{z0 + depth - 1}");
                DrawTileNavigation();
                if (_exportSize == EXPORT_WHOLE_WORLD) HydrologyCaption("Status is checked during export.");
                else if (_exportCounts is { } counts)
                {
                    DrawInspectorMetric("Land chunks", counts.Land.ToString("N0"));
                    DrawInspectorMetric("New", counts.New.ToString("N0"));
                    DrawInspectorMetric("Out of date", counts.OutOfDate.ToString("N0"));
                    DrawInspectorMetric("Up to date", counts.UpToDate.ToString("N0"));
                    DrawInspectorMetric("Hand-edited", counts.HandEdited.ToString("N0"));
                    DrawInspectorMetric("Ocean", counts.Ocean.ToString("N0"));
                    if (_exportPaint != null) DrawInspectorMetric("Paint maps to refresh", counts.MapsOutOfDate.ToString("N0"));
                }
                else HydrologyCaption("Checking the area…");
                EnsureExportPaint();
                DrawInspectorMetric("Paint data", _exportPaintStatus);
                if (_exportCountsPaintKey != _exportPaintKey && _exportSize != EXPORT_WHOLE_WORLD) QueueExportCounts();

                DrawCliffDetailControls();
                DrawCliffMeshControls();

                DrawInspectorHeading("4. Export");
                _exportOverwrite = EditorGUILayout.ToggleLeft("Overwrite hand-edited tiles", _exportOverwrite, GUILayout.Width(_inspectorContentWidth));
                using (new EditorGUI.DisabledScope(_exportPaint == null))
                    _exportAutoPaint = EditorGUILayout.ToggleLeft("Auto-Paint new tiles", _exportAutoPaint, GUILayout.Width(_inspectorContentWidth));
                _exportOpenAfter = EditorGUILayout.ToggleLeft($"Open exported scenes (up to {OPEN_AFTER_EXPORT_MAX_CHUNKS} chunks)", _exportOpenAfter, GUILayout.Width(_inspectorContentWidth));
                if (_exportPaint == null) EditorGUILayout.HelpBox(EXPORT_UNBAKED_WARNING, MessageType.Warning);
                if (HydrologyButton("Export")) RunExport();
                using (new EditorGUI.DisabledScope(_exportPaint == null))
                    if (HydrologyButton("Update paint tables")) UpdatePaintTables();

                DrawTileSceneControls();
            }
            if (!string.IsNullOrEmpty(_exportResult)) HydrologyCaption(_exportResult);
            if (!string.IsNullOrEmpty(_exportError)) EditorGUILayout.HelpBox(_exportError, MessageType.Error);
        }

        // Cliff detail settings: saved on change, and the counts refreshed because they change every tile's source hash.
        private void DrawCliffDetailControls()
        {
            DrawInspectorHeading("2. Cliff detail");
            HydrologyCaption("Carves gullies and spurs into sloping ground, adds rock ledges and roughness to steep ground, squares off rock where it rounds over, and adds scree aprons at cliff feet, in the exported 1 m heights.");
            var detail = _exportDetail ??= TerrainDetailSettings.Load();
            EditorGUI.BeginChangeCheck();
            detail.Enabled = EditorGUILayout.ToggleLeft("Add cliff detail", detail.Enabled, GUILayout.Width(_inspectorContentWidth));
            using (new EditorGUI.DisabledScope(!detail.Enabled))
            {
                detail.CliffSlopeStart = HydrologySlider("Cliff starts (°)", detail.CliffSlopeStart, 20f, 70f);
                detail.CliffSlopeFull = HydrologySlider("Full cliff (°)", detail.CliffSlopeFull, 21f, 80f);
                detail.GullySpacing = HydrologySlider("Gully spacing (m)", detail.GullySpacing, 8f, 64f);
                detail.GullyDepth = HydrologySlider("Gully depth (m)", detail.GullyDepth, 0f, 16f);
                detail.StrataHeight = HydrologySlider("Ledge spacing (m)", detail.StrataHeight, 2f, 16f);
                detail.StrataStrength = HydrologySlider("Ledge strength", detail.StrataStrength, 0f, 1f);
                detail.RockRoughness = HydrologySlider("Rock roughness (m)", detail.RockRoughness, 0f, 4f);
                detail.ShoulderHeight = HydrologySlider("Max square edge height (m)", detail.ShoulderHeight, 0f, 20f);
                detail.ApronHeight = HydrologySlider("Scree apron height (m)", detail.ApronHeight, 0f, 12f);
                detail.ApronAngle = HydrologySlider("Scree angle (°)", detail.ApronAngle, 28f, 40f);
            }
            if (!EditorGUI.EndChangeCheck()) return;
            detail.CliffSlopeFull = Mathf.Max(detail.CliffSlopeFull, detail.CliffSlopeStart + 1f);
            detail.Save();
            _exportDetail = detail;
            QueueExportCounts();
        }

        // Cliff mesh settings: saved on change, and the counts refreshed because they change every tile's source hash.
        private void DrawCliffMeshControls()
        {
            DrawInspectorHeading("3. Cliff meshes");
            HydrologyCaption("Covers the steepest ground with a rock mesh standing just outside the terrain: broken blocks and the odd overhanging ledge, which a heightmap cannot hold. 1 m by default; the fine 0.5 m mesh has four times the triangles.");
            var cliffs = _exportCliffs ??= CliffMeshSettings.Load();
            EditorGUI.BeginChangeCheck();
            cliffs.Enabled = EditorGUILayout.ToggleLeft("Add cliff meshes", cliffs.Enabled, GUILayout.Width(_inspectorContentWidth));
            using (new EditorGUI.DisabledScope(!cliffs.Enabled))
            {
                cliffs.Fine = EditorGUILayout.ToggleLeft("Fine mesh (0.5 m)", cliffs.Fine, GUILayout.Width(_inspectorContentWidth));
                cliffs.Slope = HydrologySlider("Mesh from slope (°)", cliffs.Slope, 35f, 75f);
                cliffs.StrataBand = HydrologySlider("Rock band height (m)", cliffs.StrataBand, 1f, 12f);
                cliffs.LipDepth = HydrologySlider("Ledge overhang (m)", cliffs.LipDepth, 0f, 3f);
                cliffs.FractureCell = HydrologySlider("Block size (m)", cliffs.FractureCell, 1f, 12f);
                cliffs.FractureDepth = HydrologySlider("Block relief (m)", cliffs.FractureDepth, 0f, 2f);
            }
            if (!EditorGUI.EndChangeCheck()) return;
            cliffs.Save();
            _exportCliffs = cliffs;
            QueueExportCounts();
        }

        private void DrawExportDiagnostics()
        {
            if (!EdenCurrent)
            {
                EditorGUILayout.HelpBox("No result for this stage.", MessageType.Info);
                return;
            }
            if (_exportManifestTiles < 0) RefreshExportInfo();
            var grid = _worldEden.Grid;
            DrawInspectorHeading("Heightfield");
            DrawInspectorMetric("Spacing", $"{grid.Spacing} m");
            DrawInspectorMetric("Height range", $"{_exportHeightMin:N0} to {_exportHeightMax:N0} m");
            DrawInspectorMetric("Precision", $"{(_exportHeightMax - _exportHeightMin) / 65535f:N3} m");
            DrawInspectorHeading("Output");
            DrawInspectorMetric("Folder", TerrainChunkExport.SCENE_FOLDER);
            DrawInspectorMetric("Manifest tiles", _exportManifestTiles.ToString("N0"));
            DrawInspectorMetric("TerrainData size", $"{_exportDataBytes / (1024d * 1024d):N1} MB");
        }

        private void DrawExportOverlay(Func<double, double, Vector2> toGUI)
        {
            if (Event.current.type != EventType.Repaint || !EdenCurrent) return;
            ExportArea(out var x0, out var z0, out var width, out var depth);
            const float chunk = TerrainChunkExport.CHUNK_METRES;
            double left = (x0 - 0.5d) * chunk, bottom = (z0 - 0.5d) * chunk, right = left + width * chunk, top = bottom + depth * chunk;
            var a = toGUI(left, bottom);
            var b = toGUI(right, top);
            if (!float.IsFinite(a.x) || !float.IsFinite(a.y) || !float.IsFinite(b.x) || !float.IsFinite(b.y)) return;
            foreach (var tile in TerrainTileScenes.Loaded())
            {
                var p = toGUI((tile.X - 0.5d) * chunk, (tile.Y - 0.5d) * chunk);
                var q = toGUI((tile.X + 0.5d) * chunk, (tile.Y + 0.5d) * chunk);
                if (!float.IsFinite(p.x) || !float.IsFinite(p.y) || !float.IsFinite(q.x) || !float.IsFinite(q.y)) continue;
                EditorGUI.DrawRect(Rect.MinMaxRect(Mathf.Min(p.x, q.x), Mathf.Min(p.y, q.y), Mathf.Max(p.x, q.x), Mathf.Max(p.y, q.y)),
                    new Color(0.2f, 0.9f, 0.3f, 0.3f));
            }
            var chunkPoints = Mathf.Abs(toGUI(chunk, 0d).x - toGUI(0d, 0d).x);
            if (chunkPoints > 6f)
                using (new Handles.DrawingScope(new Color(1f, 1f, 1f, 0.3f)))
                {
                    for (var i = 1; i < width; i++)
                    {
                        var p = toGUI(left + i * chunk, bottom);
                        var q = toGUI(left + i * chunk, top);
                        Handles.DrawLine(p, q);
                    }
                    for (var i = 1; i < depth; i++)
                    {
                        var p = toGUI(left, bottom + i * chunk);
                        var q = toGUI(right, bottom + i * chunk);
                        Handles.DrawLine(p, q);
                    }
                }
            using (new Handles.DrawingScope(Color.white))
                Handles.DrawAAPolyLine(2f, new Vector3(a.x, a.y), new Vector3(b.x, a.y), new Vector3(b.x, b.y), new Vector3(a.x, b.y), new Vector3(a.x, a.y));
        }
    }
}
