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
        private void DrawGenerationWorkspace()
        {
            if (_regionalPreviewActive)
            {
                EditorGUILayout.LabelField($"Region {_regionalPreviewRegion}; 2 m spacing", EditorStyles.boldLabel);
                var x = _processedProvider.Definition.MinX + (double)_regionalPreviewRegion.x * 2048d;
                var z = _processedProvider.Definition.MinZ + (double)_regionalPreviewRegion.y * 2048d;
                EditorGUILayout.LabelField($"X {x:N0} to {x + (_regionalTexture.width - 1) * 2:N0} m\nZ {z:N0} to {z + (_regionalTexture.height - 1) * 2:N0} m", EditorStyles.wordWrappedLabel);
                EditorGUILayout.LabelField($"Committed revision: {_regionalSettings?.Revision}", EditorStyles.wordWrappedLabel);
                if (GUILayout.Button("Back to World Map")) ClearRegionalPreview();
                return;
            }
            DrawMountainAuthoring();
            using (new EditorGUI.DisabledScope(IsBusy))
            {
                if (GUILayout.Button("Back: World Setup")) SetWorkspace(Workspace.Setup);
                using (new EditorGUI.DisabledScope(_sceneService == null || (_regionalSettings == null && !_sceneService.HasAuthoredOutput)))
                    if (GUILayout.Button("Next: World Authoring")) SetWorkspace(Workspace.Authoring);
            }
        }

        private void QueueRegionalAction(Action action)
        {
            var source = _processedProvider; var service = _sceneService; var regional = _regionalProvider; var settings = _regionalSettings;
            var token = ++_actionToken;
            _regionalActionPending = true;
            EditorApplication.delayCall += () =>
            {
                if (this == null || token != _actionToken || !_regionalActionPending) return;
                try
                {
                    if (_processedProvider != source || _sceneService != service || _regionalProvider != regional || _regionalSettings != settings
                        || _importPending || _processingPending || _sceneActionPending || _previewBuildPending || EditorApplication.isPlayingOrWillChangePlaymode) return;
                    action();
                }
                catch (OperationCanceledException exception) { EditorUtility.DisplayDialog("Regional terrain", exception.Message, "OK"); }
                catch (Exception exception) { _error = exception.Message; EditorUtility.DisplayDialog("Regional terrain", exception.Message, "OK"); }
                finally { EditorUtility.ClearProgressBar(); _regionalActionPending = false; RequestDisplayRefresh(true, true); Repaint(); }
            };
        }


    }
}
