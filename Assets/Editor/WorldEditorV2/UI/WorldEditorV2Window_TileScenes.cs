using System;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
        private const int TILE_SCENE_ROWS = 12;

        private string _tileSceneMessage;

        // Unity calls this when a scene opens or closes, so the list and the green tint on the map stay current.
        private void OnHierarchyChange() => Repaint();

        private void TileSceneAction(Func<string> action)
        {
            _tileSceneMessage = null;
            try { _tileSceneMessage = action(); }
            catch (Exception exception) { _tileSceneMessage = exception.Message; }
            Repaint();
        }

        private void DrawTileSceneControls()
        {
            DrawInspectorHeading("5. Tile scenes");
            HydrologyCaption("Opens exported chunk scenes in the editor so they can be inspected or edited. Open tiles are tinted green on the map.");
            ExportArea(out var x0, out var z0, out var width, out var depth);
            var loaded = TerrainTileScenes.Loaded();
            using (new EditorGUI.DisabledScope(_exportSize == EXPORT_WHOLE_WORLD))
                if (HydrologyButton($"Open scenes in the area ({width} × {depth})"))
                    TileSceneAction(() =>
                    {
                        var opened = TerrainTileScenes.Load(x0, z0, width, depth, out var missing);
                        return $"Opened {opened:N0} scenes; {missing:N0} chunks have no exported scene.";
                    });
            DrawInspectorMetric("Open tile scenes", loaded.Count.ToString("N0"));

            var unload = false;
            var unloadX = 0;
            var unloadY = 0;
            for (var i = 0; i < loaded.Count && i < TILE_SCENE_ROWS; i++)
            {
                var tile = loaded[i];
                EditorGUILayout.BeginHorizontal(GUILayout.Width(_inspectorContentWidth));
                EditorGUILayout.LabelField($"World_{tile.X}_{tile.Y}{(tile.Scene.isDirty ? " *" : "")}");
                if (GUILayout.Button("Unload", GUILayout.Width(64f)))
                {
                    unload = true;
                    unloadX = tile.X;
                    unloadY = tile.Y;
                }
                EditorGUILayout.EndHorizontal();
            }
            if (loaded.Count > TILE_SCENE_ROWS) HydrologyCaption($"…and {loaded.Count - TILE_SCENE_ROWS:N0} more.");

            using (new EditorGUI.DisabledScope(loaded.Count == 0))
                if (HydrologyButton("Unload all tile scenes"))
                    TileSceneAction(() =>
                    {
                        var closed = TerrainTileScenes.UnloadAll();
                        if (closed < 0) return "Cancelled.";
                        return closed < loaded.Count
                            ? $"Closed {closed:N0} scenes. Unity keeps at least one scene open."
                            : $"Closed {closed:N0} scenes.";
                    });
            using (new EditorGUI.DisabledScope(loaded.Count == 0))
                if (HydrologyButton("Export open tiles")) ExportOpenTiles();
            if (unload)
                TileSceneAction(() => TerrainTileScenes.Unload(unloadX, unloadY)
                    ? $"Closed World_{unloadX}_{unloadY}."
                    : $"World_{unloadX}_{unloadY} was not closed.");
            if (!string.IsNullOrEmpty(_tileSceneMessage)) HydrologyCaption(_tileSceneMessage);
        }
    }
}
