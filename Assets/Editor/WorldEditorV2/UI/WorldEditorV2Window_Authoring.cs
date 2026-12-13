using Game.Editor.WorldEditorV2.Data;
using Game.Editor.WorldEditorV2.Heightmaps;
using Game.Editor.WorldEditorV2.Scenes;
using Game.Editor.WorldEditorV2.Viewport;
using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
        private void DrawAuthoringWorkspace()
        {
            EditorGUILayout.LabelField("Terrain selection", EditorStyles.boldLabel);
            var selection = _viewport.Selection;
            var ungenerated = 0; var unloaded = 0; var clean = 0; var modified = 0; var inconsistent = 0;
            foreach (var chunk in selection)
            {
                var state = _sceneService.GetDisplayState(chunk);
                if (state.Inconsistent) inconsistent++;
                else if (!state.Generated) ungenerated++;
                else if (!state.Loaded) unloaded++;
                else if (state.Modified) modified++;
                else clean++;
            }
            EditorGUILayout.LabelField("Selected", selection.Count.ToString());
            EditorGUILayout.LabelField("Ungenerated", ungenerated.ToString());
            EditorGUILayout.LabelField("Generated, unloaded", unloaded.ToString());
            EditorGUILayout.LabelField("Loaded clean", clean.ToString());
            EditorGUILayout.LabelField("Loaded modified", modified.ToString());
            EditorGUILayout.LabelField("Inconsistent", inconsistent.ToString());
            EditorGUILayout.LabelField("Loaded scenes", $"{_cachedLoadedCount}/9");
            if (selection.Count == 1)
            {
                var chunk = selection.First(); var state = _sceneService.GetDisplayState(chunk);
                EditorGUILayout.LabelField("Chunk", $"{chunk.x}, {chunk.y}");
                if (state.Inconsistent) EditorGUILayout.HelpBox(state.Error, MessageType.Error);
            }
            var busy = IsBusy || EditorApplication.isPlayingOrWillChangePlaymode;
            var overLimit = _cachedLoadedCount + ungenerated + unloaded > 9;
            var mountainBlock = MountainGenerationBlock();
            var missingProfile = ungenerated > 0 && (mountainBlock != null || _resampler == null);
            var reason = selection.Count == 0 ? "Select chunks on the map."
                : inconsistent > 0 ? "Resolve inconsistent chunk pairs first."
                : overLimit ? "Loading would exceed nine scenes."
                : missingProfile ? mountainBlock ?? "New chunks require an applied profile on its matching device."
                : busy ? "Wait for the current action or leave Play Mode." : null;
            if (reason != null) EditorGUILayout.HelpBox(reason, MessageType.Info);
            EditorGUILayout.LabelField("New chunks are generated on demand; at most nine scenes can be loaded.", EditorStyles.wordWrappedLabel);
            using (new EditorGUI.DisabledScope(reason != null))
                if (GUILayout.Button(ungenerated > 0 ? "Load / generate selected chunks" : "Load selected chunks")) QueueLoadSelection();
            using (new EditorGUI.DisabledScope(busy || clean + modified == 0))
            {
                if (GUILayout.Button("Focus in Scene View")) QueueSceneAction(FocusSelection, false);
                if (GUILayout.Button("Save & Unload")) QueueSceneAction(SaveAndUnloadSelection, true);
            }
            using (new EditorGUI.DisabledScope(busy || selection.Count == 0 || selection.Count > 9 || clean != selection.Count || _regionalProvider == null || _resampler == null))
                if (GUILayout.Button("Reset heights...")) ConfirmResetHeights();
            if (selection.Count > 0 && (selection.Count > 9 || clean != selection.Count || _regionalProvider == null || _resampler == null))
                EditorGUILayout.LabelField("Reset requires up to nine clean loaded chunks and an applied regional profile.", EditorStyles.wordWrappedLabel);
            using (new EditorGUI.DisabledScope(busy || selection.Count == 0))
                if (GUILayout.Button("Archive selected chunks...")) ConfirmArchive(false);
            if (!busy && GUILayout.Button("Back: Terrain Generation")) SetWorkspace(Workspace.Generation);
        }

        private void QueueLoadSelection()
        {
            var service = _sceneService;
            var selection = _viewport.Selection.OrderBy(c => c.y).ThenBy(c => c.x).ToArray();
            if (service == null || selection.Length == 0) return;
            QueueSceneAction(service, selection, (owner, captured) =>
            {
                if (captured.Any(chunk => !owner.IsGenerated(chunk)))
                {
                    var block = MountainGenerationBlock();
                    if (block != null) throw new InvalidOperationException(block);
                }
                LoadSelection(owner, captured);
            }, true);
        }

        private void QueueSceneAction(Action<TerrainTileSceneService, Vector2Int[]> action, bool refresh)
        {
            var service = _sceneService;
            var selection = _viewport.Selection.OrderBy(c => c.y).ThenBy(c => c.x).ToArray();
            QueueSceneAction(service, selection, action, refresh);
        }

        private void QueueSceneAction(TerrainTileSceneService service, Vector2Int[] selection,
            Action<TerrainTileSceneService, Vector2Int[]> action, bool refresh)
        {
            var token = ++_actionToken;
            _sceneActionPending = true;
            EditorApplication.delayCall += () =>
            {
                if (this == null || token != _actionToken || !_sceneActionPending) return;
                try
                {
                    if (_sceneService != service || _importPending || _processingPending || _regionalActionPending || _previewBuildPending || _regionalPreviewActive || EditorApplication.isPlayingOrWillChangePlaymode) return;
                    action(service, selection);
                }
                catch (Exception exception) { EditorUtility.DisplayDialog("Terrain authoring", exception.Message, "OK"); }
                finally
                {
                    _sceneActionPending = false;
                    if (_sceneService == service && refresh) RequestDisplayRefresh(true, true);
                    Repaint();
                }
            };
        }

        private void ConfirmResetHeights()
        {
            var service = _sceneService;
            if (service == null || _viewport == null || _viewport.Selection.Count == 0 || _sceneActionPending
                || _importPending || _processingPending || _regionalActionPending || _previewBuildPending || _regionalPreviewActive || EditorApplication.isPlayingOrWillChangePlaymode) return;
            var selection = _viewport.Selection.OrderBy(chunk => chunk.y).ThenBy(chunk => chunk.x).ToArray();
            if (!EditorUtility.DisplayDialog("Reset Heights",
                $"Restore {selection.Length} selected chunks from the currently committed generation source? Manual height edits and erosion will be lost. "
                + "Existing assets and objects are preserved, but objects may float or become buried. Undo is available.\n\n"
                + "This can use up to approximately 144 MiB for candidate heights plus native and GPU allocations.", "Reset Heights", "Cancel")) return;
            QueueSceneAction(service, selection, (owner, captured) =>
            {
                var applied = owner.ResetHeights(captured);
                EditorUtility.DisplayDialog("Reset Heights", applied
                    ? "Heights were reset. The changes are unsaved and can be undone."
                    : "Reset canceled. No heights were changed.", "OK");
            }, true);
        }

        private void ConfirmArchive(bool resetAll)
        {
            var service = _sceneService;
            if (service == null || _viewport == null || _sceneActionPending || _importPending || _processingPending || _regionalActionPending || _previewBuildPending || _regionalPreviewActive
                || EditorApplication.isPlayingOrWillChangePlaymode) return;
            try
            {
                var chunks = resetAll ? service.GetGeneratedChunksForReset()
                    : _viewport.Selection.OrderBy(c => c.y).ThenBy(c => c.x).ToArray();
                var operation = resetAll ? "Reset All Chunks (Archive)" : "Delete Selected Chunks (Archive)";
                var message = $"{operation}: {chunks.Length} chunks. Scene objects and all authored terrain contents will be removed from the active world.\n\n"
                    + $"Active directories: {TerrainTileSceneService.SCENE_PATH} and {TerrainTileSceneService.TERRAIN_DATA_PATH}.\n"
                    + $"Backup root: {TerrainTileSceneService.ARCHIVE_PATH}.\n\n"
                    + "There is no Unity Undo or automatic restore. External references remain attached to the archived GUIDs. "
                    + "Confirm these scenes are authoring-only and not published through Addressables or other runtime systems.";
                if (!EditorUtility.DisplayDialog(operation, message, "Continue", "Cancel")) return;
                if (resetAll && !EditorUtility.DisplayDialog(operation, $"Archive all {chunks.Length} chunks and remove empty active output folders?",
                    $"Archive all {chunks.Length} chunks", "Cancel")) return;
                QueueSceneAction(service, chunks, (owner, captured) =>
                {
                    var archive = owner.ArchiveChunks(captured, resetAll);
                    if (archive != null) _viewport.ClearSelection();
                    EditorUtility.DisplayDialog(operation, archive == null ? "No active output folders or chunks to archive."
                        : $"Archive completed at '{archive}'. Check the Console for any neighbour refresh warning.", "OK");
                }, true);
            }
            catch (Exception exception)
            {
                EditorUtility.DisplayDialog("Terrain archive", $"{exception.Message}\n\nRestore or relocate the reported files before retrying.", "OK");
            }
        }

        private void LoadSelection(TerrainTileSceneService service, Vector2Int[] selection)
        {
            if (service.CountLoaded() + selection.Count(chunk => !service.IsLoaded(chunk)) > 9)
                throw new InvalidOperationException("Selection would exceed the nine-scene limit; nothing was loaded.");
            if (selection.Any(chunk => !service.IsGenerated(chunk))) service.ValidateGenerationAdmission();
            var completed = 0;
            try
            {
                foreach (var chunk in selection)
                {
                    if (EditorUtility.DisplayCancelableProgressBar("Loading terrain", $"Loaded {completed} of {selection.Length}", (float)completed / selection.Length))
                        throw new OperationCanceledException($"Canceled after loading {completed} tiles; completed tiles remain loaded.");
                    try { service.Load(chunk); }
                    catch (Exception exception) { throw new InvalidOperationException($"Loaded {completed} tiles before failure at {chunk}: {exception.Message}", exception); }
                    completed++;
                }
            }
            finally { EditorUtility.ClearProgressBar(); }
        }

        private void SaveAndUnloadSelection(TerrainTileSceneService service, Vector2Int[] selection)
        {
            foreach (var chunk in selection)
                if (!service.SaveAndUnload(chunk))
                    throw new IOException($"Could not save or unload {chunk}. The terrain data may already have been saved; the scene remains loaded if closing failed.");
        }

        private void FocusSelection(TerrainTileSceneService service, Vector2Int[] selection)
        {
            foreach (var chunk in selection)
            {
                var terrain = service.GetLoadedTerrain(chunk);
                if (terrain == null) continue;
                Selection.activeGameObject = terrain.gameObject;
                SceneView.lastActiveSceneView?.FrameSelected();
                return;
            }
        }
    }
}
