using Game.Editor.WorldEditorV2.Data;
using Game.Editor.WorldEditorV2.Heightmaps;
using Game.Editor.WorldEditorV2.Scenes;
using Game.Editor.WorldEditorV2.Viewport;
using Game.Shared;
using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Game.Editor.WorldEditorV2.UI
{
    /// <summary>Provides the editor-only world source and map viewport.</summary>
    public sealed class WorldEditorV2Window : EditorWindow
    {
        private const string CONFIG_PATH = "Assets/Data/GameConfiguration.asset";
        private const string REDUCTION_PATH = "Assets/Shaders/WorldEditorV2HeightmapReduce.compute";
        private const string DISPLAY_PATH = "Assets/Shaders/WorldEditorV2HeightmapPreview.shader";
        private const string PROCESS_PATH = "Assets/Shaders/WorldEditorV2HeightmapProcess.compute";
        private GameConfiguration _configuration;
        private HeightmapTileProvider _provider;
        private HeightmapTileProvider _processedProvider;
        private HeightmapPreview _preview;
        private WorldMapViewport _viewport;
        private TerrainHeightmapResampler _resampler;
        private TerrainTileSceneService _sceneService;
        private bool _sceneActionPending;
        private string _error;
        private bool _raw, _flipZ, _showHeightmap = true, _showGrid = true, _hillshade = true, _needsFrame = true;
        private bool _showWorldSource, _importPending;
        private bool _showProcessed, _processingPending, _showProcessing, _flipMaskZ, _plateaus;
        private Texture2D _continentMask;
        private float _processSea, _freeboard = 1f, _plateauTop = 0.4f, _plateauSharpness = 3f, _smoothingStrength = 0.15f;
        private int _plateauCount = 5, _smoothingPasses;
        private Vector2 _inspectorScroll;
        private Texture2D _texture;
        private string _rawPath = "";
        private Vector2Int _sourceSize = new(2, 2), _minChunk = Vector2Int.zero, _chunks = Vector2Int.one;
        private float _minHeight, _maxHeight = 100f, _seaLevel, _contourInterval;
        private Rect _viewportRect;

        [MenuItem("Tools/World Editor V2")]
        private static void ShowWindow()
        {
            var window = GetWindow<WorldEditorV2Window>();
            window.titleContent = new GUIContent("World Editor V2");
            window.minSize = new Vector2(800f, 400f);
            window.Show();
        }

        private void OnEnable()
        {
            wantsMouseMove = true;
            EditorSceneManager.sceneOpened += OnSceneOpened;
            EditorSceneManager.sceneClosed += OnSceneClosed;
            EditorSceneManager.sceneSaved += OnSceneSaved;
            EditorApplication.hierarchyChanged += Repaint;
            Undo.undoRedoPerformed += Repaint;
            TerrainCallbacks.heightmapChanged += OnTerrainHeightChanged;
            _configuration = AssetDatabase.LoadAssetAtPath<GameConfiguration>(CONFIG_PATH);
            if (Directory.Exists(WorldAuthoringDefinition.DATA_PATH)) OpenWorld();
            else if (_configuration == null) _error = "GameConfiguration asset is missing.";
        }

        private void OnDisable()
        {
            _importPending = false;
            _processingPending = false;
            _sceneActionPending = false;
            EditorSceneManager.sceneOpened -= OnSceneOpened;
            EditorSceneManager.sceneClosed -= OnSceneClosed;
            EditorSceneManager.sceneSaved -= OnSceneSaved;
            EditorApplication.hierarchyChanged -= Repaint;
            Undo.undoRedoPerformed -= Repaint;
            TerrainCallbacks.heightmapChanged -= OnTerrainHeightChanged;
            ReleaseWorld();
        }

        private void OnSceneOpened(Scene scene, OpenSceneMode mode) => Repaint();
        private void OnSceneClosed(Scene scene) => Repaint();
        private void OnSceneSaved(Scene scene) => Repaint();

        private void OnTerrainHeightChanged(Terrain terrain, RectInt region, bool synched)
        {
            if (_sceneService == null || _sceneActionPending || terrain == null || terrain.transform.parent == null) return;
            var tile = terrain.transform.parent.GetComponent<Game.Shared.Components.TerrainTileComponent>();
            if (tile == null) return;
            var chunk = new Vector2Int(tile.TileX, tile.TileZ);
            if (terrain.gameObject.scene.path != TerrainTileSceneService.GetScenePath(chunk)) return;
            var end = WorldAuthoringDefinition.HEIGHTMAP_RESOLUTION;
            if (region.xMin <= 0) WarnMissingNeighbour(chunk, Vector2Int.left);
            if (region.xMax >= end) WarnMissingNeighbour(chunk, Vector2Int.right);
            if (region.yMin <= 0) WarnMissingNeighbour(chunk, Vector2Int.down);
            if (region.yMax >= end) WarnMissingNeighbour(chunk, Vector2Int.up);
        }

        private void WarnMissingNeighbour(Vector2Int chunk, Vector2Int direction)
        {
            var neighbour = chunk + direction;
            if (_processedProvider.Definition.ContainsChunk(neighbour) && !_sceneService.IsLoaded(neighbour))
                Debug.LogWarning($"Tile {chunk} edge was edited with neighbour {neighbour} unloaded; load both tiles for edge editing.");
        }

        private void ReleaseTerrainService()
        {
            _sceneService = null;
            _resampler?.Dispose();
            _resampler = null;
        }

        private void OpenTerrainService()
        {
            ReleaseTerrainService();
            if (_processedProvider == null) return;
            var compute = AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/Shaders/WorldEditorV2TerrainResample.compute");
            var pack = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Shaders/WorldEditorV2TerrainPack.shader");
            if (compute != null && pack != null) _resampler = new TerrainHeightmapResampler(_processedProvider, compute, pack);
            _sceneService = new TerrainTileSceneService(_processedProvider, _resampler,
                AssetDatabase.LoadAssetAtPath<Material>("Assets/Materials/EditorWaterMaterial.mat"));
            try { _sceneService.RefreshNeighbors(); }
            catch (Exception exception) { _error = exception.Message; }
        }

        private void ReleaseWorld()
        {
            ReleaseTerrainService();
            _preview?.Dispose();
            _preview = null;
            _processedProvider?.Dispose();
            _processedProvider = null;
            _provider?.Dispose();
            _provider = null;
            _viewport = null;
        }

        private void OpenWorld()
        {
            ReleaseWorld();
            try
            {
                _provider = HeightmapTileProvider.Open(_configuration);
                var definition = _provider.Definition;
                _minChunk = definition.MinChunk;
                _chunks = definition.MaxChunkExclusive - definition.MinChunk;
                _minHeight = definition.MinHeight;
                _maxHeight = definition.MaxHeight;
                var range = (double)definition.MaxHeight - definition.MinHeight;
                _processSea = definition.MinHeight < 10f && definition.MaxHeight > 10f
                    ? 10f : (float)(definition.MinHeight + 0.005d * range);
                _freeboard = _processSea + 1d < definition.MaxHeight ? 1f : (float)(0.001d * range);
                _showProcessed = false;
                _error = null;
                try
                {
                    if (Directory.Exists(Path.Combine(WorldAuthoringDefinition.DATA_PATH, "Processed"))
                        || File.Exists(Path.Combine(WorldAuthoringDefinition.DATA_PATH, "Processed")))
                    {
                        _processedProvider = HeightmapTileProvider.Open(_configuration, true);
                        _showProcessed = true;
                        _seaLevel = _processedProvider.Processing.SeaLevel;
                        _processSea = _seaLevel;
                        _freeboard = _processedProvider.Processing.LandFreeboard;
                        _plateauCount = _processedProvider.Processing.PlateauCount == 0 ? 5 : _processedProvider.Processing.PlateauCount;
                        _plateaus = _processedProvider.Processing.PlateauCount != 0;
                        _plateauTop = _processedProvider.Processing.PlateauTop;
                        _plateauSharpness = _processedProvider.Processing.PlateauSharpness;
                        _smoothingPasses = _processedProvider.Processing.SmoothingPasses;
                        _smoothingStrength = _processedProvider.Processing.SmoothingStrength;
                    }
                }
                catch (Exception exception)
                {
                    _error = exception.Message;
                }
                CreatePreview();
                OpenTerrainService();
                if (_sceneService == null && string.IsNullOrEmpty(_error)) _error = "Process Heightmap before loading terrain.";
                _needsFrame = true;
            }
            catch (Exception exception)
            {
                _error = exception.Message;
            }
        }

        private void CreatePreview()
        {
            _preview?.Dispose();
            _preview = null;
            var selected = _showProcessed ? _processedProvider : _provider;
            try
            {
                _preview = new HeightmapPreview(selected, AssetDatabase.LoadAssetAtPath<ComputeShader>(REDUCTION_PATH),
                    AssetDatabase.LoadAssetAtPath<Shader>(DISPLAY_PATH));
            }
            catch (Exception exception) { _error = exception.Message; }
            if (_viewport == null) _viewport = new WorldMapViewport(_provider.Definition, _preview);
            else _viewport.SetPreview(_preview);
        }

        private void OnGUI()
        {
            DrawToolbar();
            if (!string.IsNullOrEmpty(_error)) EditorGUILayout.HelpBox(_error, MessageType.Error);
            else if (_provider != null && _sceneService == null)
                EditorGUILayout.HelpBox("Process Heightmap before loading terrain.", MessageType.Info);
            if (_provider == null)
            {
                DrawImport(Directory.Exists(WorldAuthoringDefinition.DATA_PATH));
                return;
            }
            EditorGUILayout.BeginHorizontal();
            DrawLayers();
            var rect = GUILayoutUtility.GetRect(1f, 100000f, 1f, 100000f, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            if (Event.current.type != EventType.Layout && rect.width > 1 && rect.height > 1)
            {
                _viewportRect = new Rect(0, 0, rect.width, rect.height);
                if (_needsFrame)
                {
                    _viewport.FrameWorld(_viewportRect);
                    _needsFrame = false;
                }
            }
            try
            {
                if (_viewport.Draw(rect, _showHeightmap, _showGrid,
                    _showProcessed ? _processedProvider.Processing.SeaLevel : _seaLevel, _contourInterval, _hillshade,
                    _sceneService == null ? null : GetTileState)) Repaint();
            }
            catch (Exception exception)
            {
                _error = exception.Message;
            }
            DrawInspector();
            EditorGUILayout.EndHorizontal();
            GUILayout.Label($"Selected: {_viewport.Selection.Count}  |  {_viewport.Status}", EditorStyles.toolbar, GUILayout.Height(22));
        }

        private void DrawToolbar()
        {
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar, GUILayout.Height(24));
            using (new EditorGUI.DisabledScope(_viewport == null || _needsFrame))
            {
                if (GUILayout.Button("Frame World", EditorStyles.toolbarButton)) { _viewport.FrameWorld(_viewportRect); Repaint(); }
                if (GUILayout.Button("Clear Selection", EditorStyles.toolbarButton)) { _viewport.ClearSelection(); Repaint(); }
            }
            using (new EditorGUI.DisabledScope(_preview == null || _preview.IsBuilt || _importPending || _processingPending))
            {
                if (GUILayout.Button("Build Preview", EditorStyles.toolbarButton)) QueueBuild();
            }
            using (new EditorGUI.DisabledScope(_sceneService == null || _viewport == null || _viewport.Selection.Count == 0
                || _importPending || _processingPending || _sceneActionPending || EditorApplication.isPlayingOrWillChangePlaymode))
            {
                if (GUILayout.Button("Load Selection", EditorStyles.toolbarButton)) QueueSceneAction(LoadSelection);
                if (GUILayout.Button("Save & Unload", EditorStyles.toolbarButton)) QueueSceneAction(SaveAndUnloadSelection);
                if (GUILayout.Button("Focus Selection", EditorStyles.toolbarButton)) QueueSceneAction(FocusSelection);
            }
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();
        }

        private void QueueBuild()
        {
            var provider = _showProcessed ? _processedProvider : _provider;
            var preview = _preview;
            EditorApplication.delayCall += () =>
            {
                if (this == null || _importPending || _processingPending || _sceneActionPending
                    || (_showProcessed ? _processedProvider : _provider) != provider || _preview != preview) return;
                try
                {
                    preview.Build();
                    _error = null;
                }
                catch (Exception exception)
                {
                    _error = exception.Message;
                }
                Repaint();
            };
        }

        private void DrawImport(bool replaceExisting)
        {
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
                _texture = (Texture2D)EditorGUILayout.ObjectField("Heightmap", _texture, typeof(Texture2D), false);
                if (_texture != null) _sourceSize = new Vector2Int(_texture.width, _texture.height);
                EditorGUILayout.LabelField("Source samples", $"{_sourceSize.x} × {_sourceSize.y}");
            }
            _minChunk = EditorGUILayout.Vector2IntField("Minimum chunk", _minChunk);
            _chunks = EditorGUILayout.Vector2IntField("Chunk count", _chunks);
            _minHeight = EditorGUILayout.FloatField("Minimum elevation", _minHeight);
            _maxHeight = EditorGUILayout.FloatField("Maximum elevation", _maxHeight);
            _flipZ = EditorGUILayout.Toggle("Flip Z", _flipZ);
            using (new EditorGUI.DisabledScope(_importPending || _processingPending || _sceneActionPending))
            {
                if (GUILayout.Button(replaceExisting ? "Replace world source" : "Import"))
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
                        var definition = new WorldAuthoringDefinition(_sourceSize.x, _sourceSize.y, _minChunk, _chunks,
                            _configuration.ChunkSize, _minHeight, _maxHeight);
                        definition.Validate(_configuration);
                        _importPending = true;
                        EditorApplication.delayCall += () =>
                        {
                            if (this == null || !_importPending) return;
                            var buildPreview = false;
                            try
                            {
                                if (replaceExisting) ReleaseWorld();
                                if (raw) HeightmapImporter.ImportRaw16(rawPath, definition, _configuration, flipZ, replaceExisting);
                                else HeightmapImporter.ImportTexture(texture, definition, _configuration, flipZ, replaceExisting);
                                OpenWorld();
                                _showWorldSource = false;
                                buildPreview = _preview != null && !_preview.IsBuilt;
                            }
                            catch (Exception exception)
                            {
                                if (Directory.Exists(WorldAuthoringDefinition.DATA_PATH)) OpenWorld();
                                _error = exception.Message;
                            }
                            finally
                            {
                                _importPending = false;
                                if (buildPreview) QueueBuild();
                                Repaint();
                            }
                        };
                    }
                    catch (Exception exception) { _error = exception.Message; }
                }
            }
        }

        private void DrawLayers()
        {
            EditorGUILayout.BeginVertical(GUILayout.Width(180));
            EditorGUILayout.LabelField("Reference Layers", EditorStyles.boldLabel);
            _showHeightmap = EditorGUILayout.ToggleLeft("Heightmap", _showHeightmap);
            using (new EditorGUI.DisabledScope(_processingPending || _importPending))
            {
                if (GUILayout.Toggle(!_showProcessed, "Original", EditorStyles.radioButton) && _showProcessed)
                {
                    _showProcessed = false;
                    CreatePreview();
                    if (_preview != null && !_preview.IsBuilt) QueueBuild();
                }
                using (new EditorGUI.DisabledScope(_processedProvider == null))
                {
                    if (GUILayout.Toggle(_showProcessed, "Processed", EditorStyles.radioButton) && !_showProcessed)
                    {
                        _showProcessed = true;
                        CreatePreview();
                        if (_preview != null && !_preview.IsBuilt) QueueBuild();
                    }
                }
            }
            using (new EditorGUI.DisabledScope(true)) EditorGUILayout.ToggleLeft("Azgaar", false);
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Authoring Layers", EditorStyles.boldLabel);
            _showGrid = EditorGUILayout.ToggleLeft("Tile grid", _showGrid);
            EditorGUILayout.LabelField("Selection");
            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUILayout.ToggleLeft("Zones", false);
                EditorGUILayout.ToggleLeft("Biomes", false);
                EditorGUILayout.ToggleLeft("Locations", false);
            }
            EditorGUILayout.EndVertical();
        }

        private void DrawInspector()
        {
            EditorGUILayout.BeginVertical(GUILayout.Width(260));
            _inspectorScroll = EditorGUILayout.BeginScrollView(_inspectorScroll);
            var previousLabelWidth = EditorGUIUtility.labelWidth;
            try
            {
                EditorGUIUtility.labelWidth = 105f;
                var definition = _provider.Definition;
                EditorGUILayout.LabelField("World", EditorStyles.boldLabel);
                EditorGUILayout.LabelField($"Dimensions: {definition.Width:N0} × {definition.Depth:N0} m", EditorStyles.wordWrappedLabel);
                EditorGUILayout.LabelField($"Elevation: {definition.MinHeight} to {definition.MaxHeight} m", EditorStyles.wordWrappedLabel);
                EditorGUILayout.LabelField("Selected", _viewport.Selection.Count.ToString());
                if (_viewport.Selection.Count == 1)
                {
                    var chunk = _viewport.Selection.First();
                    EditorGUILayout.LabelField("Chunk", $"{chunk.x}, {chunk.y}");
                }
                var seaLevel = _seaLevel;
                using (new EditorGUI.DisabledScope(_showProcessed))
                    seaLevel = EditorGUILayout.FloatField(_showProcessed ? "Committed sea (m)" : "Preview sea (m)",
                        _showProcessed ? _processedProvider.Processing.SeaLevel : _seaLevel);
                var contour = EditorGUILayout.FloatField("Contours (m)", _contourInterval);
                if (float.IsFinite(seaLevel) && float.IsFinite(contour))
                {
                    if (!_showProcessed) _seaLevel = seaLevel;
                    _contourInterval = Math.Max(0f, contour);
                    if (_error == "Sea level and contour interval must be finite.") _error = null;
                }
                else _error = "Sea level and contour interval must be finite.";
                _hillshade = EditorGUILayout.Toggle("Hillshade", _hillshade);
                _showProcessing = EditorGUILayout.Foldout(_showProcessing, "Heightmap Processing", true);
                if (_showProcessing) DrawProcessing();
                _showWorldSource = EditorGUILayout.Foldout(_showWorldSource, "World Source", true);
                if (_showWorldSource) DrawImport(true);
            }
            finally
            {
                EditorGUIUtility.labelWidth = previousLabelWidth;
                EditorGUILayout.EndScrollView();
                EditorGUILayout.EndVertical();
            }
        }

        private void DrawProcessing()
        {
            var tiles = Path.Combine(WorldAuthoringDefinition.DATA_PATH, "Tiles");
            const string SCENES = "Assets/Scenes/WorldEditorV2";
            var authored = Directory.Exists(tiles) || File.Exists(tiles) || Directory.Exists(SCENES) || File.Exists(SCENES);
            using (new EditorGUI.DisabledScope(authored || _importPending || _processingPending || _sceneActionPending))
            {
                EditorGUILayout.LabelField("Align the mask to the original raster; white is land.", EditorStyles.wordWrappedLabel);
                _continentMask = (Texture2D)EditorGUILayout.ObjectField("Continent mask", _continentMask, typeof(Texture2D), false);
                _flipMaskZ = EditorGUILayout.Toggle("Flip mask Z", _flipMaskZ);
                EditorGUILayout.LabelField(_processedProvider != null ? "Stored mask available" : "Select a mask", EditorStyles.wordWrappedLabel);
                _processSea = EditorGUILayout.FloatField("Sea level (m)", _processSea);
                _freeboard = EditorGUILayout.FloatField("Freeboard (m)", _freeboard);
                _plateaus = EditorGUILayout.Toggle("Plateaus", _plateaus);
                if (_plateaus)
                {
                    _plateauCount = EditorGUILayout.IntField("Bands", _plateauCount);
                    _plateauTop = EditorGUILayout.FloatField("Plateau top", _plateauTop);
                    _plateauSharpness = EditorGUILayout.FloatField("Sharpness", _plateauSharpness);
                }
                _smoothingPasses = EditorGUILayout.IntField("Smooth passes", _smoothingPasses);
                _smoothingStrength = EditorGUILayout.FloatField("Smooth strength", _smoothingStrength);
                if (GUILayout.Button("Process Heightmap"))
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
                        _processingPending = true;
                        EditorApplication.delayCall += () =>
                        {
                            if (this == null || !_processingPending || _provider != original) return;
                            try
                            {
                                ReleaseTerrainService();
                                if (_showProcessed) { _preview?.Dispose(); _preview = null; _viewport.SetPreview(null); }
                                _processedProvider?.Dispose();
                                _processedProvider = null;
                                HeightmapProcessor.Process(original, mask, flip, settings, AssetDatabase.LoadAssetAtPath<ComputeShader>(PROCESS_PATH));
                                _processedProvider = HeightmapTileProvider.Open(_configuration, true);
                                _showProcessed = true;
                                _seaLevel = _processedProvider.Processing.SeaLevel;
                                _error = null;
                                CreatePreview();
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
            if (authored) EditorGUILayout.HelpBox("Processing is unavailable after detailed terrain authoring begins.", MessageType.Info);
        }

        private (bool generated, bool loaded, bool modified) GetTileState(Vector2Int chunk)
            => (_sceneService.IsGenerated(chunk), _sceneService.IsLoaded(chunk), _sceneService.IsModified(chunk));

        private void QueueSceneAction(Action<TerrainTileSceneService, Vector2Int[]> action)
        {
            var service = _sceneService;
            var selection = _viewport.Selection.OrderBy(c => c.y).ThenBy(c => c.x).ToArray();
            _sceneActionPending = true;
            EditorApplication.delayCall += () =>
            {
                if (this == null || !_sceneActionPending) return;
                try
                {
                    if (_sceneService != service || _importPending || _processingPending || EditorApplication.isPlayingOrWillChangePlaymode) return;
                    action(service, selection);
                }
                catch (Exception exception) { EditorUtility.DisplayDialog("Terrain authoring", exception.Message, "OK"); }
                finally { _sceneActionPending = false; Repaint(); }
            };
        }

        private void LoadSelection(TerrainTileSceneService service, Vector2Int[] selection)
        {
            if (service.CountLoaded() + selection.Count(chunk => !service.IsLoaded(chunk)) > 9)
                throw new InvalidOperationException("Selection would exceed the nine-scene limit; nothing was loaded.");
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
