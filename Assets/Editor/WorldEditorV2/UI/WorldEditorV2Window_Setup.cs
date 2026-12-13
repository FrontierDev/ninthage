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
        private void DrawSetupWorkspace()
        {
            EditorGUILayout.LabelField("World Setup", EditorStyles.boldLabel);
            if (_provider == null || _showReplacement)
            {
                var replace = _showReplacement || _sourceExists;
                if (_provider == null && replace) EditorGUILayout.HelpBox("The existing world could not be opened. Replace it only after reviewing the recovery error.", MessageType.Warning);
                DrawImport(replace);
                if (_provider != null && GUILayout.Button("Cancel replacement")) _showReplacement = false;
                return;
            }
            var definition = _provider.Definition;
            EditorGUILayout.LabelField("Source samples", $"{definition.SourceWidth} x {definition.SourceHeight}");
            EditorGUILayout.LabelField("World extent", $"{definition.Width:N0} x {definition.Depth:N0} m");
            EditorGUILayout.LabelField("Elevation", $"{definition.MinHeight} to {definition.MaxHeight} m");
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Base terrain", EditorStyles.boldLabel);
            DrawProcessing();
            if (_processedProvider != null)
            {
                EditorGUILayout.LabelField("Base terrain processed");
                EditorGUILayout.LabelField("Committed sea", $"{_processedProvider.Processing.SeaLevel} m");
                using (new EditorGUI.DisabledScope(IsBusy))
                    if (GUILayout.Button("Next: Terrain Generation")) SetWorkspace(Workspace.Generation);
            }
        }

        private void DrawImport(bool replaceExisting)
        {
            if (_mountainDraftDirty)
            {
                EditorGUILayout.HelpBox("Apply or revert mountain edits in Terrain Generation before replacing or processing the world.", MessageType.Info);
                return;
            }
            EditorGUILayout.LabelField("Import world source", EditorStyles.boldLabel);
            _raw = EditorGUILayout.Toggle("16-bit RAW", _raw);
            if (_raw)
            {
                EditorGUILayout.LabelField("RAW file", EditorStyles.boldLabel);
                EditorGUILayout.LabelField(_rawPath, EditorStyles.wordWrappedLabel);
                if (GUILayout.Button("Browse"))
                    _rawPath = EditorUtility.OpenFilePanel("Select 16-bit RAW heightmap", "", "raw");
                _sourceSize = EditorGUILayout.Vector2IntField("Source samples", _sourceSize);
            }
            else
            {
                EditorGUILayout.HelpBox("Texture must be readable, linear and uncompressed.", MessageType.Info);
                _texture = (Texture2D)EditorGUILayout.ObjectField("Heightmap", _texture, typeof(Texture2D), false);
                if (_texture != null) _sourceSize = new Vector2Int(_texture.width, _texture.height);
                EditorGUILayout.LabelField("Source samples", $"{_sourceSize.x} × {_sourceSize.y}");
            }
            _minChunk = EditorGUILayout.Vector2IntField("Minimum chunk", _minChunk);
            _chunks = EditorGUILayout.Vector2IntField("Chunk count", _chunks);
            _minHeight = EditorGUILayout.FloatField("Minimum elevation", _minHeight);
            _maxHeight = EditorGUILayout.FloatField("Maximum elevation", _maxHeight);
            _flipZ = EditorGUILayout.Toggle("Flip Z", _flipZ);
            EditorGUILayout.LabelField("Flip Z reverses the source's north/south direction.", EditorStyles.wordWrappedLabel);
            if (_configuration != null) EditorGUILayout.LabelField("Draft extent", $"{(long)_chunks.x * _configuration.ChunkSize:N0} x {(long)_chunks.y * _configuration.ChunkSize:N0} m");
            using (new EditorGUI.DisabledScope(IsBusy || EditorApplication.isPlayingOrWillChangePlaymode))
            {
                if (GUILayout.Button(replaceExisting ? "Replace world source" : "Import heightmap"))
                {
                    if (replaceExisting && !EditorUtility.DisplayDialog("Replace world source",
                        "Replace the base heightmap and its coordinate mapping? This is only allowed before detailed terrain authoring. The existing source is retained if import fails.",
                        "Confirm", "Cancel")) return;
                    try
                    {
                        if (_configuration == null) throw new InvalidOperationException("GameConfiguration asset is missing.");
                        var raw = _raw;
                        var rawPath = _rawPath;
                        var texture = _texture;
                        var flipZ = _flipZ;
                        if (raw && string.IsNullOrWhiteSpace(rawPath)) throw new InvalidOperationException("Choose a RAW heightmap file before importing.");
                        if (!raw && texture == null) throw new InvalidOperationException("Select a heightmap texture before importing.");
                        var definition = new WorldAuthoringDefinition(_sourceSize.x, _sourceSize.y, _minChunk, _chunks,
                            _configuration.ChunkSize, _minHeight, _maxHeight);
                        definition.Validate(_configuration);
                        var token = ++_actionToken;
                        _importPending = true;
                        EditorApplication.delayCall += () =>
                        {
                            if (this == null || token != _actionToken || !_importPending) return;
                            var buildPreview = false;
                            try
                            {
                                if (replaceExisting) ReleaseWorld();
                                if (raw) HeightmapImporter.ImportRaw16(rawPath, definition, _configuration, flipZ, replaceExisting);
                                else HeightmapImporter.ImportTexture(texture, definition, _configuration, flipZ, replaceExisting);
                                OpenWorld();
                                _showReplacement = false;
                                buildPreview = _preview != null && !_preview.IsBuilt;
                            }
                            catch (Exception exception)
                            {
                                if (Directory.Exists(WorldAuthoringDefinition.DATA_PATH)) OpenWorld();
                                _error = exception.Message;
                                EditorUtility.DisplayDialog("Heightmap import", exception.Message, "OK");
                            }
                            finally
                            {
                                _importPending = false;
                                if (buildPreview) QueueBuild();
                                Repaint();
                            }
                        };
                    }
                    catch (Exception exception)
                    {
                        _error = exception.Message;
                        EditorUtility.DisplayDialog("Heightmap import", exception.Message, "OK");
                    }
                }
            }
        }

        private void DrawProcessing()
        {
            if (_mountainDraftDirty)
            {
                EditorGUILayout.HelpBox("Apply or revert mountain edits in Terrain Generation before replacing or processing the world.", MessageType.Info);
                return;
            }
            var tiles = Path.Combine(WorldAuthoringDefinition.DATA_PATH, "Tiles");
            const string SCENES = "Assets/Scenes/WorldEditorV2";
            var authored = _sceneService != null ? _sceneService.HasAuthoredOutput
                : Directory.Exists(tiles) || File.Exists(tiles) || Directory.Exists(SCENES) || File.Exists(SCENES);
            using (new EditorGUI.DisabledScope(authored || IsBusy || EditorApplication.isPlayingOrWillChangePlaymode))
            {
                EditorGUILayout.LabelField("Align the mask to the original raster; white is land.", EditorStyles.wordWrappedLabel);
                _continentMask = (Texture2D)EditorGUILayout.ObjectField("Continent mask", _continentMask, typeof(Texture2D), false);
                _flipMaskZ = EditorGUILayout.Toggle("Flip mask Z", _flipMaskZ);
                EditorGUILayout.LabelField(_processedProvider != null ? "Stored mask available" : "Select a mask", EditorStyles.wordWrappedLabel);
                _processSea = EditorGUILayout.FloatField("Sea level (m)", _processSea);
                _freeboard = EditorGUILayout.FloatField("Freeboard (m)", _freeboard);
                _showSetupAdvanced = EditorGUILayout.Foldout(_showSetupAdvanced, "Advanced", true);
                if (_showSetupAdvanced)
                {
                    _plateaus = EditorGUILayout.Toggle("Plateaus", _plateaus);
                    if (_plateaus)
                    {
                        _plateauCount = EditorGUILayout.IntField("Bands", _plateauCount);
                        _plateauTop = EditorGUILayout.FloatField("Plateau top", _plateauTop);
                        _plateauSharpness = EditorGUILayout.FloatField("Sharpness", _plateauSharpness);
                    }
                    _smoothingPasses = EditorGUILayout.IntField("Smooth passes", _smoothingPasses);
                    _smoothingStrength = EditorGUILayout.FloatField("Smooth strength", _smoothingStrength);
                }
                if (GUILayout.Button(_processedProvider == null ? "Process world" : "Reprocess world"))
                {
                    if (_processedProvider != null && !EditorUtility.DisplayDialog("Reprocess heightmap",
                        "Replace the existing processed result? The original source remains unchanged.", "Process", "Cancel")) return;
                    try
                    {
                        var settings = new HeightmapProcessingDefinition(_processSea, _freeboard, _plateaus ? _plateauCount : 0,
                            _plateauTop, _plateauSharpness, _smoothingPasses, _smoothingStrength, "", "");
                        settings.Validate(_provider.Definition, false);
                        var original = _provider;
                        var mask = _continentMask;
                        var flip = _flipMaskZ;
                        var oldView = _showProcessed;
                        var token = ++_actionToken;
                        _processingPending = true;
                        EditorApplication.delayCall += () =>
                        {
                            if (this == null || token != _actionToken || !_processingPending) return;
                            try
                            {
                                if (_provider != original) return;
                                ReleaseTerrainService();
                                ReleaseRegional();
                                if (_showProcessed) { _preview?.Dispose(); _preview = null; _viewport.SetPreview(null); }
                                _processedProvider?.Dispose();
                                _processedProvider = null;
                                HeightmapProcessor.Process(original, mask, flip, settings, AssetDatabase.LoadAssetAtPath<ComputeShader>(PROCESS_PATH));
                                _processedProvider = HeightmapTileProvider.Open(_configuration, true);
                                _showProcessed = true;
                                _seaLevel = _processedProvider.Processing.SeaLevel;
                                _error = null;
                                CreatePreview();
                                OpenRegional();
                                OpenTerrainService();
                            }
                            catch (Exception exception)
                            {
                                _showProcessed = false;
                                try
                                {
                                    if (Directory.Exists(Path.Combine(WorldAuthoringDefinition.DATA_PATH, "Processed")))
                                    {
                                        _processedProvider = HeightmapTileProvider.Open(_configuration, true);
                                        _showProcessed = oldView;
                                    }
                                }
                                catch (Exception reopenException) { Debug.LogException(reopenException); }
                                CreatePreview();
                                OpenRegional();
                                OpenTerrainService();
                                _error = exception.Message;
                            }
                            finally
                            {
                                _processingPending = false;
                                if (_preview != null && !_preview.IsBuilt) QueueBuild();
                                Repaint();
                            }
                        };
                    }
                    catch (Exception exception) { _error = exception.Message; }
                }
            }
            if (authored) EditorGUILayout.HelpBox("Processing is locked while detailed outputs exist. Use World Management to review archive options.", MessageType.Info);
        }


    }
}
