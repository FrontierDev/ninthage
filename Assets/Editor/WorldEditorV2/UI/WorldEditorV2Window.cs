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
        private RegionalHeightmapProvider _regionalProvider;
        private RegionalSynthesisDefinition _regionalSettings;
        private bool _regionalActionPending, _showRegional, _showRegionalAdvanced, _regionalPreviewActive;
        private int _regionalSeed = 12345, _regionalWaterIterations = 24, _regionalThermalIterations = 12;
        private float _regionalDirection = 35f, _regionalRidge = 55f, _regionalValley = 35f, _regionalRelief = 80f;
        private float _regionalRain = 0.025f, _regionalEvaporation = 0.1f, _regionalCapacity = 2f;
        private float _regionalErosion = 0.25f, _regionalDeposition = 0.25f, _regionalTalus = 0.65f, _regionalThermal = 0.2f;
        private Texture2D _regionalTexture;
        private Material _regionalMaterial;
        private Vector2Int _regionalPreviewRegion;
        private HeightmapPreview _preview;
        private WorldMapViewport _viewport;
        private TerrainHeightmapResampler _resampler;
        private TerrainTileSceneService _sceneService;
        private bool _sceneActionPending;
        private bool _displayAssetsPending, _displayScenesPending, _displayCallbackPending;
        private bool _displayDirtyPollFailed;
        private double _nextDisplayDirtyPoll;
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
            EditorApplication.hierarchyChanged += OnHierarchyChanged;
            EditorApplication.projectChanged += OnProjectChanged;
            EditorApplication.update += OnEditorUpdate;
            Undo.undoRedoPerformed += OnUndoRedo;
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
            _regionalActionPending = false;
            EditorSceneManager.sceneOpened -= OnSceneOpened;
            EditorSceneManager.sceneClosed -= OnSceneClosed;
            EditorSceneManager.sceneSaved -= OnSceneSaved;
            EditorApplication.hierarchyChanged -= OnHierarchyChanged;
            EditorApplication.projectChanged -= OnProjectChanged;
            EditorApplication.update -= OnEditorUpdate;
            Undo.undoRedoPerformed -= OnUndoRedo;
            TerrainCallbacks.heightmapChanged -= OnTerrainHeightChanged;
            ReleaseWorld();
        }

        private static bool IsV2Scene(Scene scene)
            => string.Equals(Path.GetDirectoryName(scene.path)?.Replace('\\', '/'), TerrainTileSceneService.SCENE_PATH, StringComparison.Ordinal);

        private void OnSceneOpened(Scene scene, OpenSceneMode mode) { if (IsV2Scene(scene)) RequestDisplayRefresh(false, true); Repaint(); }
        private void OnSceneClosed(Scene scene) { if (IsV2Scene(scene)) RequestDisplayRefresh(false, true); Repaint(); }
        private void OnSceneSaved(Scene scene) { if (IsV2Scene(scene)) RequestDisplayRefresh(true, true); Repaint(); }
        private void OnHierarchyChanged() { RequestDisplayRefresh(false, true); Repaint(); }
        private void OnProjectChanged() => RequestDisplayRefresh(true, true);
        private void OnUndoRedo() { RequestDisplayRefresh(false, true); Repaint(); }

        private void RequestDisplayRefresh(bool assets, bool scenes)
        {
            var service = _sceneService;
            if (service == null) return;
            _displayAssetsPending |= assets;
            _displayScenesPending |= scenes;
            if (_displayCallbackPending || _sceneActionPending || _importPending || _processingPending || _regionalActionPending) return;
            _displayCallbackPending = true;
            EditorApplication.delayCall += () =>
            {
                if (this == null || _sceneService != service) return;
                _displayCallbackPending = false;
                if (_sceneActionPending || _importPending || _processingPending || _regionalActionPending) return;
                var refreshAssets = _displayAssetsPending;
                var refreshScenes = _displayScenesPending;
                _displayAssetsPending = false;
                _displayScenesPending = false;
                try
                {
                    if (refreshAssets) service.RefreshDisplayAssets();
                    if (refreshScenes) { service.RefreshDisplayScenes(); _displayDirtyPollFailed = false; }
                }
                catch (Exception exception) { _error = exception.Message; }
                Repaint();
            };
        }

        private void OnEditorUpdate()
        {
            if (_sceneService == null || _sceneActionPending || _importPending || _processingPending || _regionalActionPending) return;
            if (_displayAssetsPending || _displayScenesPending) RequestDisplayRefresh(false, false);
            if (_displayDirtyPollFailed) return;
            if (EditorApplication.timeSinceStartup < _nextDisplayDirtyPoll) return;
            _nextDisplayDirtyPoll = EditorApplication.timeSinceStartup + 0.25d;
            try { if (_sceneService.RefreshDisplayDirtyStates()) Repaint(); }
            catch (Exception exception) { _displayDirtyPollFailed = true; _error = exception.Message; Repaint(); }
        }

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
            _displayAssetsPending = false;
            _displayScenesPending = false;
            _displayCallbackPending = false;
            _displayDirtyPollFailed = false;
            _nextDisplayDirtyPoll = 0d;
            _resampler?.Dispose();
            _resampler = null;
        }

        private void OpenTerrainService()
        {
            ReleaseTerrainService();
            if (_processedProvider == null) return;
            var compute = AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/Shaders/WorldEditorV2TerrainResample.compute");
            var pack = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Shaders/WorldEditorV2TerrainPack.shader");
            if (_regionalProvider != null && compute != null && pack != null) _resampler = new TerrainHeightmapResampler(_regionalProvider, compute, pack);
            _sceneService = new TerrainTileSceneService(_processedProvider, _regionalProvider, _regionalSettings, _resampler,
                AssetDatabase.LoadAssetAtPath<Material>("Assets/Materials/EditorWaterMaterial.mat"));
            try { _sceneService.RefreshNeighbors(); }
            catch (Exception exception) { _error = exception.Message; }
            try { _sceneService.RefreshDisplayAssets(); }
            catch (Exception exception) { _error = exception.Message; }
            try { _sceneService.RefreshDisplayScenes(); }
            catch (Exception exception) { _error = exception.Message; }
        }

        private void ClearRegionalPreview()
        {
            _regionalPreviewActive = false;
            if (_regionalTexture != null) DestroyImmediate(_regionalTexture);
            if (_regionalMaterial != null) DestroyImmediate(_regionalMaterial);
            _regionalTexture = null; _regionalMaterial = null;
        }

        private void ReleaseRegional()
        {
            ClearRegionalPreview();
            _regionalProvider?.Dispose();
            _regionalProvider = null; _regionalSettings = null;
        }

        private void OpenRegional()
        {
            ReleaseRegional();
            if (_processedProvider == null) return;
            try
            {
                var settings = RegionalSynthesisDefinition.Read(_processedProvider);
                if (settings == null) return;
                var shader = AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/Shaders/WorldEditorV2RegionalSynthesis.compute");
                _regionalProvider = new RegionalHeightmapProvider(_processedProvider, settings, shader);
                _regionalSettings = settings;
                SetRegionalDraft(settings);
            }
            catch (Exception exception) { _error = $"Regional profile: {exception.Message}"; }
        }

        private void SetRegionalDraft(RegionalSynthesisDefinition settings)
        {
            _regionalSeed = settings.Seed; _regionalDirection = settings.DirectionDegrees;
            _regionalRidge = settings.RidgeAmplitude; _regionalValley = settings.ValleyAmplitude; _regionalRelief = settings.ReliefLimit;
            _regionalWaterIterations = settings.WaterIterations; _regionalThermalIterations = settings.ThermalIterations;
            _regionalRain = settings.Rain; _regionalEvaporation = settings.Evaporation; _regionalCapacity = settings.Capacity;
            _regionalErosion = settings.ErosionRate; _regionalDeposition = settings.DepositionRate;
            _regionalTalus = settings.Talus; _regionalThermal = settings.ThermalRate;
        }

        private void ReleaseWorld()
        {
            ReleaseTerrainService();
            ReleaseRegional();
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
                OpenRegional();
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
                if (_regionalPreviewActive) _viewport.DrawRegionalPreview(rect, _regionalTexture, _regionalMaterial);
                else if (_viewport.Draw(rect, _showHeightmap, _showGrid,
                    _showProcessed ? _processedProvider.Processing.SeaLevel : _seaLevel, _contourInterval, _hillshade,
                    _sceneService)) Repaint();
            }
            catch (Exception exception)
            {
                _error = exception.Message;
            }
            DrawInspector();
            EditorGUILayout.EndHorizontal();
            var minX = _provider.Definition.MinX + (double)_regionalPreviewRegion.x * 2048d;
            var minZ = _provider.Definition.MinZ + (double)_regionalPreviewRegion.y * 2048d;
            var status = _regionalPreviewActive ? $"Region {_regionalPreviewRegion} | 2 m spacing | revision {_regionalSettings.Revision} | X {minX:N0}..{minX + (_regionalTexture.width - 1) * 2:N0} m, Z {minZ:N0}..{minZ + (_regionalTexture.height - 1) * 2:N0} m"
                : $"Selected: {_viewport.Selection.Count}  |  {_viewport.Status}";
            GUILayout.Label(status, EditorStyles.toolbar, GUILayout.Height(22));
        }

        private void DrawToolbar()
        {
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar, GUILayout.Height(24));
            using (new EditorGUI.DisabledScope(_viewport == null || _needsFrame || _regionalPreviewActive || _regionalActionPending))
            {
                if (GUILayout.Button("Frame World", EditorStyles.toolbarButton)) { _viewport.FrameWorld(_viewportRect); Repaint(); }
                if (GUILayout.Button("Clear Selection", EditorStyles.toolbarButton)) { _viewport.ClearSelection(); Repaint(); }
            }
            using (new EditorGUI.DisabledScope(_preview == null || _preview.IsBuilt || _importPending || _processingPending || _regionalActionPending || _sceneActionPending || _regionalPreviewActive))
            {
                if (GUILayout.Button("Build Preview", EditorStyles.toolbarButton)) QueueBuild();
            }
            using (new EditorGUI.DisabledScope(_sceneService == null || _viewport == null || _viewport.Selection.Count == 0
                || _importPending || _processingPending || _sceneActionPending || _regionalActionPending || _regionalPreviewActive || EditorApplication.isPlayingOrWillChangePlaymode))
            {
                if (GUILayout.Button("Load Selection", EditorStyles.toolbarButton)) QueueSceneAction(LoadSelection, true);
                if (GUILayout.Button("Save & Unload", EditorStyles.toolbarButton)) QueueSceneAction(SaveAndUnloadSelection, true);
                if (GUILayout.Button("Focus Selection", EditorStyles.toolbarButton)) QueueSceneAction(FocusSelection, false);
            }
            using (new EditorGUI.DisabledScope(_sceneService == null || _importPending || _processingPending || _sceneActionPending || _regionalActionPending))
            {
                if (GUILayout.Button("Refresh tile states", EditorStyles.toolbarButton)) RequestDisplayRefresh(true, true);
            }
            using (new EditorGUI.DisabledScope(_sceneService == null || _viewport == null || _importPending || _processingPending
                || _sceneActionPending || _regionalActionPending || _regionalPreviewActive || EditorApplication.isPlayingOrWillChangePlaymode))
            {
                if (GUILayout.Button("Chunk actions", EditorStyles.toolbarDropDown))
                {
                    var menu = new GenericMenu();
                    if (_viewport.Selection.Count == 0) menu.AddDisabledItem(new GUIContent("Delete Selected Chunks (Archive)"));
                    else menu.AddItem(new GUIContent("Delete Selected Chunks (Archive)"), false, () => ConfirmArchive(false));
                    menu.AddItem(new GUIContent("Reset All Chunks (Archive)"), false, () => ConfirmArchive(true));
                    if (_viewport.Selection.Count == 0) menu.AddDisabledItem(new GUIContent("Reset Heights"));
                    else
                    {
                        var hint = _viewport.Selection.Any(chunk =>
                        {
                            var state = _sceneService.GetDisplayState(chunk);
                            return !state.Loaded || state.Modified || state.Inconsistent;
                        }) ? "Selected chunks must be loaded and saved before resetting." : "Restore selected terrain heights.";
                        menu.AddItem(new GUIContent("Reset Heights", hint), false, ConfirmResetHeights);
                    }
                    menu.ShowAsContext();
                }
            }
            if (_regionalPreviewActive && GUILayout.Button("Return to World Map", EditorStyles.toolbarButton)) ClearRegionalPreview();
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();
        }

        private void QueueBuild()
        {
            var provider = _showProcessed ? _processedProvider : _provider;
            var preview = _preview;
            EditorApplication.delayCall += () =>
            {
                if (this == null || _importPending || _processingPending || _sceneActionPending || _regionalActionPending || _regionalPreviewActive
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
            using (new EditorGUI.DisabledScope(_importPending || _processingPending || _sceneActionPending || _regionalActionPending || _regionalPreviewActive))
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
            using (new EditorGUI.DisabledScope(_processingPending || _importPending || _sceneActionPending || _regionalActionPending))
            {
                if (GUILayout.Toggle(!_showProcessed, "Original (global/coarse)", EditorStyles.radioButton) && _showProcessed)
                {
                    _showProcessed = false;
                    CreatePreview();
                    if (_preview != null && !_preview.IsBuilt) QueueBuild();
                }
                using (new EditorGUI.DisabledScope(_processedProvider == null))
                {
                    if (GUILayout.Toggle(_showProcessed, "Processed (global/coarse)", EditorStyles.radioButton) && !_showProcessed)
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
                    if (_sceneService != null)
                    {
                        var state = _sceneService.GetDisplayState(chunk);
                        if (state.Inconsistent) EditorGUILayout.HelpBox(state.Error, MessageType.Error);
                    }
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
                _showRegional = EditorGUILayout.Foldout(_showRegional, "Regional Terrain", true);
                if (_showRegional) DrawRegional();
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
            var authored = _sceneService != null ? _sceneService.HasAuthoredOutput
                : Directory.Exists(tiles) || File.Exists(tiles) || Directory.Exists(SCENES) || File.Exists(SCENES);
            using (new EditorGUI.DisabledScope(authored || _importPending || _processingPending || _sceneActionPending || _regionalActionPending || _regionalPreviewActive))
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
            if (authored) EditorGUILayout.HelpBox("Processing is unavailable after detailed terrain authoring begins.", MessageType.Info);
        }

        private void DrawRegional()
        {
            EditorGUILayout.LabelField("Committed revision", _regionalSettings?.Revision ?? "None", EditorStyles.wordWrappedLabel);
            var locked = _sceneService != null && _sceneService.HasAuthoredOutput;
            EditorGUILayout.HelpBox(locked ? "Detailed outputs lock the profile. Archive all chunks explicitly to change it."
                : "Commit a profile before creating new terrain. Legacy chunks are never migrated automatically.", MessageType.Info);
            if (locked && _regionalSettings == null)
                EditorGUILayout.HelpBox("Existing scenes remain available, but regional terrain cannot be generated or linked until its matching profile is recovered. Legacy scenes require a legacy-only session.", MessageType.Warning);
            if (_regionalSettings != null && !_regionalSettings.DeviceMatches)
                EditorGUILayout.HelpBox("The graphics device differs from the committed profile; new generation is disabled.", MessageType.Warning);
            using (new EditorGUI.DisabledScope(_processedProvider == null || _regionalActionPending || _importPending || _processingPending
                || _sceneActionPending || _regionalPreviewActive || EditorApplication.isPlayingOrWillChangePlaymode))
            {
                using (new EditorGUI.DisabledScope(locked))
                {
                    if (GUILayout.Button("Interpolation only")) { _regionalRidge = _regionalValley = 0f; _regionalWaterIterations = _regionalThermalIterations = 0; }
                    if (GUILayout.Button("Alpine prototype"))
                    {
                        _regionalSeed = 12345; _regionalDirection = 35f; _regionalRidge = 55f; _regionalValley = 35f; _regionalRelief = 80f;
                        _regionalWaterIterations = 24; _regionalThermalIterations = 12; _regionalRain = 0.025f; _regionalEvaporation = 0.1f;
                        _regionalCapacity = 2f; _regionalErosion = 0.25f; _regionalDeposition = 0.25f; _regionalTalus = 0.65f; _regionalThermal = 0.2f;
                    }
                    _regionalSeed = EditorGUILayout.IntField("Seed", _regionalSeed);
                    _regionalDirection = EditorGUILayout.FloatField("Direction (deg)", _regionalDirection);
                    _regionalRidge = EditorGUILayout.FloatField("Ridge (m)", _regionalRidge);
                    _regionalValley = EditorGUILayout.FloatField("Valley (m)", _regionalValley);
                    _regionalRelief = EditorGUILayout.FloatField("Relief limit (m)", _regionalRelief);
                    _showRegionalAdvanced = EditorGUILayout.Foldout(_showRegionalAdvanced, "Advanced erosion", true);
                    if (_showRegionalAdvanced)
                    {
                        _regionalWaterIterations = EditorGUILayout.IntField("Water iterations", _regionalWaterIterations);
                        _regionalThermalIterations = EditorGUILayout.IntField("Thermal iterations", _regionalThermalIterations);
                        _regionalRain = EditorGUILayout.FloatField("Rain (m/iter)", _regionalRain);
                        _regionalEvaporation = EditorGUILayout.FloatField("Evaporation (fraction)", _regionalEvaporation);
                        _regionalCapacity = EditorGUILayout.FloatField("Capacity", _regionalCapacity);
                        _regionalErosion = EditorGUILayout.FloatField("Erosion rate", _regionalErosion);
                        _regionalDeposition = EditorGUILayout.FloatField("Deposition rate", _regionalDeposition);
                        _regionalTalus = EditorGUILayout.FloatField("Talus (rise/run)", _regionalTalus);
                        _regionalThermal = EditorGUILayout.FloatField("Thermal rate", _regionalThermal);
                    }
                    if (GUILayout.Button("Commit generation settings")) CommitRegionalSettings();
                }
                using (new EditorGUI.DisabledScope(_regionalProvider == null || _viewport.Selection.Count == 0))
                {
                    if (GUILayout.Button("Build selected regions")) QueueRegionalBuild();
                    if (GUILayout.Button("Preview selected region")) QueueRegionalPreview();
                }
            }
        }

        private void CommitRegionalSettings()
        {
            if (!EditorUtility.DisplayDialog("Commit generation settings", "Commit a new generation revision and cache namespace? Settings become immutable while detailed terrain outputs exist.", "Commit", "Cancel")) return;
            var draft = (seed: _regionalSeed, direction: _regionalDirection, ridge: _regionalRidge, valley: _regionalValley,
                relief: _regionalRelief, water: _regionalWaterIterations, thermal: _regionalThermalIterations, rain: _regionalRain,
                evaporation: _regionalEvaporation, capacity: _regionalCapacity, erosion: _regionalErosion,
                deposition: _regionalDeposition, talus: _regionalTalus, thermalRate: _regionalThermal);
            QueueRegionalAction(() =>
            {
                var settings = RegionalSynthesisDefinition.Commit(_processedProvider, draft.seed, draft.direction, draft.ridge,
                    draft.valley, draft.relief, draft.water, draft.thermal, draft.rain, draft.evaporation, draft.capacity,
                    draft.erosion, draft.deposition, draft.talus, draft.thermalRate);
                var shader = AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/Shaders/WorldEditorV2RegionalSynthesis.compute");
                var next = new RegionalHeightmapProvider(_processedProvider, settings, shader);
                ReleaseTerrainService();
                ReleaseRegional();
                _regionalSettings = settings; _regionalProvider = next;
                SetRegionalDraft(settings);
                _error = null;
                OpenTerrainService();
            });
        }

        private Vector2Int[] GetSelectedRegions()
            => _viewport.Selection.Select(chunk => RegionalHeightmapProvider.GetRegion(_processedProvider.Definition, chunk))
                .Distinct().OrderBy(region => region.y).ThenBy(region => region.x).ToArray();

        private void QueueRegionalBuild()
        {
            var regions = GetSelectedRegions();
            if (regions.Length == 0 || regions.Length > 4)
            {
                EditorUtility.DisplayDialog("Regional terrain", "Select chunks in one to four regions per build.", "OK");
                return;
            }
            QueueRegionalAction(() =>
            {
                _regionalSettings.ValidateCurrent(_processedProvider);
                using var verifier = new RegionalHeightmapProvider(_processedProvider, _regionalSettings, null);
                for (var i = 0; i < regions.Length; i++)
                {
                    if (EditorUtility.DisplayCancelableProgressBar("Regional terrain", $"Building region {regions[i]}", (float)i / regions.Length))
                        throw new OperationCanceledException("Regional build canceled; completed cores remain available.");
                    _regionalProvider.GetOrBuild(regions[i], out _);
                    var path = Path.Combine(RegionalSynthesisDefinition.DATA_PATH, "regions", _regionalSettings.Revision,
                        FormattableString.Invariant($"Region_{regions[i].x}_{regions[i].y}.bin"));
                    if (!File.Exists(path) || !verifier.TryRead(regions[i], out _, out _))
                        throw new IOException($"Regional core is missing; recover '{path}'.");
                }
                EditorUtility.DisplayDialog("Regional terrain", $"Built or reused {regions.Length} regions.", "OK");
            });
        }

        private void QueueRegionalPreview()
        {
            var regions = GetSelectedRegions();
            if (regions.Length != 1) { EditorUtility.DisplayDialog("Regional terrain", "Select chunks in exactly one region.", "OK"); return; }
            QueueRegionalAction(() =>
            {
                _regionalSettings.ValidateCurrent(_processedProvider);
                var path = Path.Combine(RegionalSynthesisDefinition.DATA_PATH, "regions", _regionalSettings.Revision,
                    FormattableString.Invariant($"Region_{regions[0].x}_{regions[0].y}.bin"));
                if (!File.Exists(path)) throw new IOException($"Regional core is missing; build or recover '{path}'.");
                using var reader = new RegionalHeightmapProvider(_processedProvider, _regionalSettings, null);
                if (!reader.TryRead(regions[0], out var core, out var size))
                    throw new InvalidOperationException($"Region {regions[0]} has not been built.");
                var shader = AssetDatabase.LoadAssetAtPath<Shader>(DISPLAY_PATH);
                if (shader == null || !shader.isSupported) throw new NotSupportedException("The regional preview shader is unavailable.");
                Texture2D texture = null; Material material = null;
                try
                {
                    texture = new Texture2D(size.x, size.y, TextureFormat.RFloat, false, true)
                    { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
                    texture.SetPixelData(core, 0); texture.Apply(false, false);
                    material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                    material.SetFloat("_MinHeight", _processedProvider.Definition.MinHeight);
                    material.SetFloat("_HeightRange", _processedProvider.Definition.MaxHeight - _processedProvider.Definition.MinHeight);
                    material.SetFloat("_SeaLevel", _processedProvider.Processing.SeaLevel);
                    material.SetFloat("_ContourInterval", 0f); material.SetFloat("_Hillshade", 1f);
                    material.SetVector("_SampleStep", new Vector4(1f / size.x, 1f / size.y, 2f, 2f));
                    material.SetVector("_UVScaleOffset", new Vector4((size.x - 1f) / size.x, (size.y - 1f) / size.y, 0.5f / size.x, 0.5f / size.y));
                    ClearRegionalPreview();
                    _regionalTexture = texture; _regionalMaterial = material; _regionalPreviewRegion = regions[0];
                    _regionalPreviewActive = true; texture = null; material = null;
                }
                finally { if (texture != null) DestroyImmediate(texture); if (material != null) DestroyImmediate(material); }
            });
        }

        private void QueueRegionalAction(Action action)
        {
            var source = _processedProvider; var service = _sceneService; var regional = _regionalProvider;
            _regionalActionPending = true;
            EditorApplication.delayCall += () =>
            {
                if (this == null || !_regionalActionPending) return;
                try
                {
                    if (_processedProvider != source || _sceneService != service || _regionalProvider != regional
                        || _importPending || _processingPending || _sceneActionPending || EditorApplication.isPlayingOrWillChangePlaymode) return;
                    action();
                }
                catch (OperationCanceledException exception) { EditorUtility.DisplayDialog("Regional terrain", exception.Message, "OK"); }
                catch (Exception exception) { _error = exception.Message; EditorUtility.DisplayDialog("Regional terrain", exception.Message, "OK"); }
                finally { EditorUtility.ClearProgressBar(); _regionalActionPending = false; RequestDisplayRefresh(true, true); Repaint(); }
            };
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
            _sceneActionPending = true;
            EditorApplication.delayCall += () =>
            {
                if (this == null || !_sceneActionPending) return;
                try
                {
                    if (_sceneService != service || _importPending || _processingPending || _regionalActionPending || _regionalPreviewActive || EditorApplication.isPlayingOrWillChangePlaymode) return;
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
                || _importPending || _processingPending || _regionalActionPending || _regionalPreviewActive || EditorApplication.isPlayingOrWillChangePlaymode) return;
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
            if (service == null || _viewport == null || _sceneActionPending || _importPending || _processingPending || _regionalActionPending || _regionalPreviewActive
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
