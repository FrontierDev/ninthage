using System;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
        private const int OPEN_AFTER_EXPORT_MAX_CHUNKS = 16;

        private bool _exportOpenAfter = true;

        // The world's chunk rectangle: its lowest chunk and how many chunks it spans each way.
        private void ExportTileCounts(out Vector2Int min, out int tilesX, out int tilesZ)
        {
            var grid = _worldEden.Grid;
            min = grid.Definition.MinChunk;
            tilesX = (grid.Width - 1) * grid.Spacing / TerrainChunkExport.CHUNK_METRES;
            tilesZ = (grid.Depth - 1) * grid.Spacing / TerrainChunkExport.CHUNK_METRES;
        }

        // Moves the export area's centre chunk, clamped to the world, and refreshes the counts.
        private void SetExportCentre(int x, int z)
        {
            ExportTileCounts(out var min, out var tilesX, out var tilesZ);
            _exportCentre = new Vector2Int(Mathf.Clamp(x, min.x, min.x + tilesX - 1), Mathf.Clamp(z, min.y, min.y + tilesZ - 1));
            _exportCentreSet = true;
            QueueExportCounts();
            Repaint();
        }

        private void MoveExportCentre(int dx, int dz)
        {
            ExportArea(out _, out _, out _, out _);
            SetExportCentre(_exportCentre.x + dx, _exportCentre.y + dz);
        }

        private void CentreExportOnSceneView()
        {
            var view = SceneView.lastActiveSceneView;
            if (view == null)
            {
                _tileSceneMessage = "Open a Scene view first.";
                return;
            }
            var pivot = view.pivot;
            SetExportCentre(Mathf.FloorToInt(pivot.x / TerrainChunkExport.CHUNK_METRES + 0.5f),
                Mathf.FloorToInt(pivot.z / TerrainChunkExport.CHUNK_METRES + 0.5f));
        }

        private void FrameExportInSceneView()
        {
            var view = SceneView.lastActiveSceneView;
            if (view == null)
            {
                _tileSceneMessage = "Open a Scene view first.";
                return;
            }
            if (_exportManifestTiles < 0) RefreshExportInfo();
            ExportArea(out var x0, out var z0, out var width, out var depth);
            const float chunk = TerrainChunkExport.CHUNK_METRES;
            var centre = new Vector3((x0 + (width - 1) * 0.5f) * chunk, (_exportHeightMin + _exportHeightMax) * 0.5f, (z0 + (depth - 1) * 0.5f) * chunk);
            var size = new Vector3(width * chunk, Mathf.Clamp(_exportHeightMax - _exportHeightMin, 1f, 256f), depth * chunk);
            view.Frame(new Bounds(centre, size), false);
        }

        private void DrawTileNavigation()
        {
            using (new EditorGUI.DisabledScope(_exportSize == EXPORT_WHOLE_WORLD))
            {
                var x = EditorGUILayout.IntField("Centre X", _exportCentre.x, GUILayout.Width(_inspectorContentWidth));
                var z = EditorGUILayout.IntField("Centre Y", _exportCentre.y, GUILayout.Width(_inspectorContentWidth));
                if (x != _exportCentre.x || z != _exportCentre.y) SetExportCentre(x, z);

                EditorGUILayout.BeginHorizontal(GUILayout.Width(_inspectorContentWidth));
                if (GUILayout.Button("X −")) MoveExportCentre(-1, 0);
                if (GUILayout.Button("X +")) MoveExportCentre(1, 0);
                if (GUILayout.Button("Y −")) MoveExportCentre(0, -1);
                if (GUILayout.Button("Y +")) MoveExportCentre(0, 1);
                EditorGUILayout.EndHorizontal();
                if (HydrologyButton("Use the tile under the Scene view")) CentreExportOnSceneView();
                if (HydrologyButton("Frame in the Scene view")) FrameExportInSceneView();
            }
        }

        private static string ExportSummary(TerrainChunkExport.Report report)
            => (report.Cancelled ? "Cancelled. " : "") + $"{report.Written:N0} written ({report.Neighbours:N0} out-of-date neighbours), {report.Unchanged:N0} unchanged, "
                + $"{report.KeptHandEdited:N0} hand-edited kept, {report.Ocean:N0} ocean, {report.StaleRemoved:N0} stale Addressables entries removed, "
                + $"{report.MapsRefreshed:N0} maps refreshed, {report.AutoPainted:N0} auto-painted, {report.Seconds:N1} s.";

        // Re-exports exactly the chunks whose scenes are open, one chunk at a time, with the same options as an area export.
        private void ExportOpenTiles()
        {
            _exportError = null;
            _exportResult = null;
            try
            {
                var paint = EnsureExportPaint();
                ExportTileCounts(out var min, out var tilesX, out var tilesZ);
                var total = new TerrainChunkExport.Report();
                var outside = 0;
                foreach (var tile in TerrainTileScenes.Loaded())
                {
                    var tx = tile.X - min.x;
                    var tz = tile.Y - min.y;
                    if (tx < 0 || tz < 0 || tx >= tilesX || tz >= tilesZ)
                    {
                        outside++;
                        continue;
                    }
                    var export = new TerrainChunkExport(_worldEden.Grid, _worldEden.GenerationID, paint);
                    var report = export.Export(tx, tz, 1, 1, _exportOverwrite, ExportGroundLayerName(), _exportAutoPaint);
                    total.Written += report.Written;
                    total.Neighbours += report.Neighbours;
                    total.Unchanged += report.Unchanged;
                    total.KeptHandEdited += report.KeptHandEdited;
                    total.Ocean += report.Ocean;
                    total.StaleRemoved += report.StaleRemoved;
                    total.MapsRefreshed += report.MapsRefreshed;
                    total.AutoPainted += report.AutoPainted;
                    total.Seconds += report.Seconds;
                    if (!report.Cancelled) continue;
                    total.Cancelled = true;
                    break;
                }
                _exportResult = ExportSummary(total);
                if (outside > 0) _exportResult += $" {outside:N0} open scenes are outside the world and were skipped.";
                if (paint == null) _exportResult += " " + EXPORT_UNBAKED_WARNING;
            }
            catch (Exception exception) { _exportError = exception.Message; }
            RefreshExportInfo();
            if (_exportSize != EXPORT_WHOLE_WORLD) QueueExportCounts();
        }
    }
}
