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
    public sealed partial class WorldEditorV2Window : EditorWindow
    {
        private const string CONFIG_PATH = "Assets/Data/GameConfiguration.asset";
        private const string REDUCTION_PATH = "Assets/Shaders/WorldEditorV2HeightmapReduce.compute";
        private const string DISPLAY_PATH = "Assets/Shaders/WorldEditorV2HeightmapPreview.shader";
        private const string PROCESS_PATH = "Assets/Shaders/WorldEditorV2HeightmapProcess.compute";
        private const float SIDEBAR_WIDTH = 232f;
        private const float COMPACT_SIDEBAR_WIDTH = 200f;
        private const float SIDEBAR_PADDING = 8f;
        private const float SIDEBAR_SCROLL_GUTTER = 18f;
        private GameConfiguration _configuration;
        private HeightmapTileProvider _provider;
        private HeightmapTileProvider _processedProvider;
        private RegionalHeightmapProvider _regionalProvider;
        private RegionalSynthesisDefinition _regionalSettings;
        private bool _regionalActionPending, _regionalPreviewActive;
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
        private bool _importPending;
        private bool _showProcessed, _processingPending, _flipMaskZ, _plateaus;
        private Texture2D _continentMask;
        private float _processSea, _freeboard = 1f, _plateauTop = 0.4f, _plateauSharpness = 3f, _smoothingStrength = 0.15f;
        private int _plateauCount = 5, _smoothingPasses;
        private enum Workspace { Setup, Generation, Authoring }
        private Workspace _workspace;
        private Vector2 _leftScroll, _setupScroll, _generationScroll, _authoringScroll;
        private bool _previewBuildPending, _showReplacement, _showSetupAdvanced, _sourceExists, _showCompactMapControls;
        private int _previewBuildToken, _actionToken, _cachedLoadedCount;
        private bool IsBusy => _importPending || _processingPending || _regionalActionPending || _sceneActionPending || _previewBuildPending;
        private Texture2D _texture;
        private string _rawPath = "";
        private Vector2Int _sourceSize = new(2, 2), _minChunk = Vector2Int.zero, _chunks = Vector2Int.one;
        private float _minHeight, _maxHeight = 100f, _seaLevel, _contourInterval;
        private Rect _viewportRect, _stageToolbarRect;

        [MenuItem("Tools/World Editor V2")]
        private static void ShowWindow()
        {
            var window = GetWindow<WorldEditorV2Window>();
            window.titleContent = new GUIContent("World Editor V2");
            window.minSize = new Vector2(1000f, 540f);
            window.Show();
        }

        private void OnEnable()
        {
            wantsMouseMove = true;
            minSize = new Vector2(1000f, 540f);
            EditorSceneManager.sceneOpened += OnSceneOpened;
            EditorSceneManager.sceneClosed += OnSceneClosed;
            EditorSceneManager.sceneSaved += OnSceneSaved;
            EditorApplication.hierarchyChanged += OnHierarchyChanged;
            EditorApplication.projectChanged += OnProjectChanged;
            EditorApplication.update += OnEditorUpdate;
            Undo.undoRedoPerformed += OnUndoRedo;
            TerrainCallbacks.heightmapChanged += OnTerrainHeightChanged;
            _configuration = AssetDatabase.LoadAssetAtPath<GameConfiguration>(CONFIG_PATH);
            _sourceExists = Directory.Exists(WorldAuthoringDefinition.DATA_PATH);
            if (_sourceExists) OpenWorld();
            else if (_configuration == null) _error = "GameConfiguration asset is missing.";
            _workspace = _regionalSettings != null || (_sceneService != null && _sceneService.HasAuthoredOutput) ? Workspace.Authoring
                : _processedProvider != null ? Workspace.Generation : Workspace.Setup;
            if (_preview != null && !_preview.IsBuilt) QueueBuild();
        }

        private void OnDisable()
        {
            _importPending = false;
            _processingPending = false;
            _sceneActionPending = false;
            _regionalActionPending = false;
            _previewBuildPending = false; _previewBuildToken++; _actionToken++;
            _viewport?.CancelInteraction();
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
                    if (refreshScenes) { service.RefreshDisplayScenes(); _cachedLoadedCount = service.CountLoaded(); _displayDirtyPollFailed = false; }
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
            _cachedLoadedCount = 0;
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
            try { _sceneService.RefreshDisplayScenes(); _cachedLoadedCount = _sceneService.CountLoaded(); }
            catch (Exception exception) { _error = exception.Message; }
        }

        private void ClearRegionalPreview()
        {
            _viewport?.CancelInteraction();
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
            _mountainOpenError = null;
            ResetMountainDraft(null);
        }

        private void OpenRegional()
        {
            ReleaseRegional();
            if (_processedProvider == null) return;
            try
            {
                var settings = RegionalSynthesisDefinition.Read(_processedProvider);
                if (settings == null) return;
                var shader = AssetDatabase.LoadAssetAtPath<ComputeShader>(settings.ComputeShaderPath);
                _regionalProvider = new RegionalHeightmapProvider(_processedProvider, settings, shader);
                _regionalSettings = settings;
                ResetMountainDraft(settings);
            }
            catch (Exception exception)
            {
                _mountainOpenError = exception.Message;
                _error = $"Regional profile: {exception.Message}";
            }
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
            _sourceExists = Directory.Exists(WorldAuthoringDefinition.DATA_PATH);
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

        private void SetWorkspace(Workspace next)
        {
            if (IsBusy || (next == Workspace.Generation && _processedProvider == null)
                || (next == Workspace.Authoring && _sceneService == null)) return;
            _viewport?.CancelInteraction();
            if (_workspace == Workspace.Generation && next != Workspace.Generation)
            {
                ClearRegionalPreview();
                _mountainTool = MountainTool.Regions;
            }
            _workspace = next;
            Repaint();
        }

        private void OnGUI()
        {
            if ((_workspace == Workspace.Authoring && _sceneService == null)
                || (_workspace == Workspace.Generation && _processedProvider == null))
            {
                _viewport?.CancelInteraction();
                if (_workspace == Workspace.Generation) ClearRegionalPreview();
                _workspace = _processedProvider != null ? Workspace.Generation : Workspace.Setup;
                _error = "Required world data is unavailable; returned to an available workspace.";
            }
            DrawShellHeader();
            var width = position.width;
            var compact = width < 900f;
            var collapsed = width < 760f;
            var stacked = width < 560f;
            var inspectorWidth = stacked ? Mathf.Max(1f, width - 8f) : compact ? 280f : 320f;
            if (collapsed)
            {
                _showCompactMapControls = EditorGUILayout.Foldout(_showCompactMapControls, "Map controls", true);
                if (_showCompactMapControls) DrawLeftSidebar(Mathf.Max(1f, width - 8f), true);
            }
            if (stacked)
            {
                var available = Mathf.Max(2f, position.height - 95f
                    - (collapsed && _showCompactMapControls ? Mathf.Min(180f, position.height * 0.35f) : 0f));
                EditorGUILayout.BeginVertical();
                try { DrawMap(available * 0.45f); DrawStageInspector(inspectorWidth); }
                finally { EditorGUILayout.EndVertical(); }
            }
            else
            {
                EditorGUILayout.BeginHorizontal();
                try
                {
                    if (!collapsed) DrawLeftSidebar(compact ? COMPACT_SIDEBAR_WIDTH : SIDEBAR_WIDTH, false);
                    DrawMap(0f);
                    DrawStageInspector(inspectorWidth);
                }
                finally { EditorGUILayout.EndHorizontal(); }
            }
            var count = _viewport == null || _workspace == Workspace.Setup ? 0 : _workspace == Workspace.Generation ? _viewport.RegionSelection.Count : _viewport.Selection.Count;
            var status = _regionalPreviewActive
                ? $"Region {_regionalPreviewRegion} | 2 m spacing | {(_regionalTexture.width - 1) * 2} x {(_regionalTexture.height - 1) * 2} m"
                : _viewport?.Status ?? "No world loaded";
            var unit = _workspace == Workspace.Setup ? "Selection disabled" : $"{(_workspace == Workspace.Generation ? "Regions" : "Chunks")} {count}";
            var text = $"{_workspace} | {unit} | Loaded {_cachedLoadedCount}/9 | {status}";
            if (_workspace != Workspace.Setup && !string.IsNullOrEmpty(_error)) text += " | " + _error;
            GUILayout.Label(new GUIContent(text, _error ?? status), EditorStyles.toolbar, GUILayout.Height(22));
        }

        private void DrawMap(float height)
        {
            var rect = height > 0f ? GUILayoutUtility.GetRect(1f, 100000f, height, height, GUILayout.ExpandWidth(true))
                : GUILayoutUtility.GetRect(1f, 100000f, 1f, 100000f, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            if (_provider == null || _viewport == null)
            {
                if (Event.current.type == EventType.Repaint) EditorGUI.HelpBox(rect, "Import a heightmap to begin.", MessageType.Info);
            }
            else
            {
                if (Event.current.type != EventType.Layout && rect.width > 1 && rect.height > 1)
                {
                    _viewportRect = new Rect(0, 0, rect.width, rect.height);
                    if (_needsFrame) { _viewport.FrameWorld(_viewportRect); _needsFrame = false; }
                }
                try
                {
                    if (_regionalPreviewActive) _viewport.DrawRegionalPreview(rect, _regionalTexture, _regionalMaterial);
                    else
                    {
                        var mode = _workspace == Workspace.Setup ? MapSelectionMode.None
                            : _workspace == Workspace.Generation ? MapSelectionMode.Regions : MapSelectionMode.Chunks;
                        if (_viewport.Draw(rect, _showHeightmap, _showGrid,
                            _showProcessed ? _processedProvider.Processing.SeaLevel : _seaLevel, _contourInterval, _hillshade,
                            mode, _sceneService,
                            mountains: _workspace == Workspace.Generation ? _mountainDraft : null,
                            selectedMountainId: _selectedMountainId,
                            mountainClick: _workspace == Workspace.Generation && _mountainTool != MountainTool.Regions
                                ? OnMountainMapClick : (Action<int, double, double>)null)) Repaint();
                    }
                }
                catch (Exception exception) { _error = exception.Message; }
            }
        }

        private void DrawStageInspector(float width)
        {
            EditorGUILayout.BeginVertical(GUILayout.Width(width), GUILayout.ExpandWidth(false));
            var previous = EditorGUIUtility.labelWidth;
            try
            {
                EditorGUIUtility.labelWidth = Mathf.Min(145f, width * 0.45f);
                if (_workspace == Workspace.Setup)
                {
                    _setupScroll = EditorGUILayout.BeginScrollView(_setupScroll, false, false);
                    try
                    {
                        if (!string.IsNullOrEmpty(_error)) EditorGUILayout.HelpBox(_error, MessageType.Error);
                        DrawSetupWorkspace();
                    }
                    finally { EditorGUILayout.EndScrollView(); }
                }
                else if (_workspace == Workspace.Generation)
                {
                    _generationScroll = EditorGUILayout.BeginScrollView(_generationScroll, false, false);
                    try { DrawGenerationWorkspace(); } finally { EditorGUILayout.EndScrollView(); }
                }
                else
                {
                    _authoringScroll = EditorGUILayout.BeginScrollView(_authoringScroll, false, false);
                    try { DrawAuthoringWorkspace(); } finally { EditorGUILayout.EndScrollView(); }
                }
            }
            finally { EditorGUIUtility.labelWidth = previous; EditorGUILayout.EndVertical(); }
        }

        private void DrawShellHeader()
        {
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            GUILayout.Label("World Editor V2", EditorStyles.boldLabel);
            if (_provider != null) GUILayout.Label($"{_provider.Definition.Width:N0} x {_provider.Definition.Depth:N0} m", EditorStyles.miniLabel);
            GUILayout.FlexibleSpace();
            using (new EditorGUI.DisabledScope(IsBusy))
                if (GUILayout.Button("World Management", EditorStyles.toolbarDropDown)) ShowWorldManagement();
            EditorGUILayout.EndHorizontal();
            using (new EditorGUI.DisabledScope(IsBusy))
            {
                var stages = new[] { new GUIContent("1. World Setup"),
                    new GUIContent("2. Terrain Generation", _processedProvider == null ? "Process the world first." : "Select regional terrain."),
                    new GUIContent("3. World Authoring", _sceneService == null ? "A processed world is required." : "Author terrain chunks.") };
                var current = Event.current;
                if (_stageToolbarRect.width > 0 && _stageToolbarRect.Contains(current.mousePosition)
                    && (current.type == EventType.MouseDown || current.type == EventType.MouseUp))
                {
                    var index = (int)((current.mousePosition.x - _stageToolbarRect.x) * 3f / _stageToolbarRect.width);
                    if ((index == 1 && _processedProvider == null) || (index == 2 && _sceneService == null)) current.Use();
                }
                var chosen = GUILayout.Toolbar((int)_workspace, stages);
                if (Event.current.type == EventType.Repaint)
                {
                    _stageToolbarRect = GUILayoutUtility.GetLastRect();
                    var width = _stageToolbarRect.width / 3f;
                    for (var i = 1; i < stages.Length; i++)
                    {
                        if ((i == 1 && _processedProvider != null) || (i == 2 && _sceneService != null)) continue;
                        using (new EditorGUI.DisabledScope(true))
                            GUI.skin.button.Draw(new Rect(_stageToolbarRect.x + width * i, _stageToolbarRect.y, width, _stageToolbarRect.height), stages[i], false, false, false, false);
                    }
                }
                if (chosen != (int)_workspace) SetWorkspace((Workspace)chosen);
            }
            var hint = _workspace == Workspace.Setup ? "Import and process the global heightmap."
                : _workspace == Workspace.Generation ? "Apply a profile and select regions to generate or inspect."
                : "Select chunks to load and edit in Scene View.";
            EditorGUILayout.LabelField(IsBusy ? "An action is pending or running; wait for it to finish." : hint, EditorStyles.miniLabel);
        }

        private void ShowWorldManagement()
        {
            var menu = new GenericMenu();
            if (_provider == null && !_sourceExists) menu.AddDisabledItem(new GUIContent("Replace world source..."));
            else menu.AddItem(new GUIContent("Replace world source..."), false, () => { if (IsBusy) return; SetWorkspace(Workspace.Setup); _showReplacement = true; });
            if (_sceneService == null || IsBusy || EditorApplication.isPlayingOrWillChangePlaymode || _regionalPreviewActive)
                menu.AddDisabledItem(new GUIContent("Archive all generated chunks..."));
            else menu.AddItem(new GUIContent("Archive all generated chunks..."), false, () => ConfirmArchive(true));
            if (_sceneService == null || IsBusy) menu.AddDisabledItem(new GUIContent("Refresh terrain states"));
            else menu.AddItem(new GUIContent("Refresh terrain states"), false, () => RequestDisplayRefresh(true, true));
            menu.ShowAsContext();
        }

        private void DrawLeftSidebar(float panelWidth, bool bounded)
        {
            if (bounded) EditorGUILayout.BeginVertical(GUILayout.Width(panelWidth), GUILayout.Height(Mathf.Min(180f, Mathf.Max(1f, position.height * 0.35f))), GUILayout.ExpandWidth(false));
            else EditorGUILayout.BeginVertical(GUILayout.Width(panelWidth), GUILayout.ExpandWidth(false), GUILayout.ExpandHeight(true));
            try
            {
                _leftScroll.x = 0f;
                _leftScroll = EditorGUILayout.BeginScrollView(_leftScroll, false, false, GUIStyle.none, GUI.skin.verticalScrollbar, GUI.skin.scrollView,
                    GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
                try
                {
                    _leftScroll.x = 0f;
                    var gutter = Mathf.Min(SIDEBAR_SCROLL_GUTTER, Mathf.Max(0f, panelWidth - 1f));
                    var padding = Mathf.Min(SIDEBAR_PADDING, Mathf.Max(0f, (panelWidth - gutter - 1f) * 0.5f));
                    var contentWidth = Mathf.Max(1f, panelWidth - 2f * padding - gutter - GUI.skin.scrollView.padding.horizontal);
                    EditorGUILayout.BeginHorizontal(GUILayout.ExpandWidth(false));
                    try
                    {
                        GUILayout.Space(padding);
                        EditorGUILayout.BeginVertical(GUILayout.Width(contentWidth), GUILayout.ExpandWidth(false));
                        try { GUILayout.Space(padding); DrawLeftSidebarContent(contentWidth); GUILayout.Space(padding); }
                        finally { EditorGUILayout.EndVertical(); }
                        GUILayout.Space(padding);
                    }
                    finally { EditorGUILayout.EndHorizontal(); }
                }
                finally { EditorGUILayout.EndScrollView(); }
            }
            finally { EditorGUILayout.EndVertical(); }
        }

        private void DrawLeftSidebarContent(float width)
        {
            if (_workspace == Workspace.Setup)
            {
                DrawSidebarHeading("World status", width);
                var complete = EditorGUIUtility.isProSkin ? new Color(0.37f, 0.75f, 0.45f) : new Color(0.18f, 0.55f, 0.25f);
                var needed = EditorGUIUtility.isProSkin ? new Color(0.85f, 0.70f, 0.38f) : new Color(0.65f, 0.43f, 0.12f);
                var neutral = EditorGUIUtility.isProSkin ? Color.gray : new Color(0.4f, 0.4f, 0.4f);
                DrawSidebarMarker(_provider != null ? complete : needed, _provider != null ? "Source: Imported" : "Source: Needed", width);
                DrawSidebarMarker(_processedProvider != null ? complete : needed, _processedProvider != null ? "Base processing: Complete" : "Base processing: Needed", width);
                DrawSidebarMarker(_regionalSettings != null ? complete : neutral, _regionalSettings != null ? "Terrain generation: Initialized" : "Terrain generation: Not initialized", width);
                var next = _provider == null ? "Next: Import a heightmap in the right panel."
                    : _processedProvider == null ? "Next: Process world in the right panel."
                    : _regionalSettings == null ? "Next: Select regions in Terrain Generation." : "Next: Continue with terrain authoring.";
                DrawSidebarText(next, width);
                GUILayout.Space(12f);
            }
            else
            {
                DrawSidebarHeading(_workspace == Workspace.Generation ? "Region selection" : "Terrain selection", width);
                using (new EditorGUI.DisabledScope(IsBusy || _regionalPreviewActive))
                    _showGrid = EditorGUILayout.ToggleLeft(_workspace == Workspace.Generation ? "Region grid" : "Chunk grid", _showGrid, GUILayout.Width(width));
                if (_workspace == Workspace.Generation)
                    DrawSidebarText($"Selected: {_viewport.RegionSelection.Count}/4", width);
                else
                {
                    DrawSidebarMarker(new Color(0f, 0.7f, 0.15f), "Generated", width);
                    DrawSidebarMarker(new Color(0f, 0.35f, 1f), "Loaded", width);
                    DrawSidebarMarker(new Color(1f, 0.45f, 0f), "Modified", width);
                    DrawSidebarMarker(new Color(1f, 0f, 0.7f), "Inconsistent", width);
                    DrawSidebarMarker(Color.yellow, "Selected outline", width);
                }
                if (_workspace == Workspace.Generation) DrawMountainTools();
                else DrawSidebarText("Click: select. Ctrl/Cmd: toggle. Shift-drag: add.", width);
                GUILayout.Space(12f);
            }
            DrawSidebarHeading("Map navigation", width);
            using (new EditorGUI.DisabledScope(_viewport == null || IsBusy || _regionalPreviewActive))
            {
                if (GUILayout.Button("Frame World", GUILayout.Width(width))) { _viewport.FrameWorld(_viewportRect); Repaint(); }
                if (_workspace == Workspace.Generation && GUILayout.Button("Clear Regions", GUILayout.Width(width))) _viewport.ClearRegionSelection();
                if (_workspace == Workspace.Authoring && GUILayout.Button("Clear Chunks", GUILayout.Width(width))) _viewport.ClearSelection();
            }
            GUILayout.Space(6f);
            DrawSidebarText("Scroll: zoom\nMiddle/right drag: pan", width);
            if (_regionalPreviewActive && GUILayout.Button("Back to World Map", GUILayout.Width(width))) ClearRegionalPreview();
            GUILayout.Space(12f);
            DrawMapDisplayControls(width);
        }

        private static void DrawSidebarHeading(string title, float width)
        {
            EditorGUILayout.LabelField(title, EditorStyles.boldLabel, GUILayout.Width(width));
            var line = GUILayoutUtility.GetRect(width, 1f, GUILayout.Width(width));
            if (Event.current.type == EventType.Repaint) EditorGUI.DrawRect(line, EditorGUIUtility.isProSkin ? new Color(0.4f, 0.4f, 0.4f) : new Color(0.7f, 0.7f, 0.7f));
            GUILayout.Space(6f);
        }

        private static void DrawSidebarText(string value, float width)
            => EditorGUILayout.LabelField(value, EditorStyles.wordWrappedLabel, GUILayout.Width(width));

        private static void DrawSidebarMarker(Color color, string value, float width)
        {
            if (width < 24f) { DrawSidebarText(value, width); return; }
            EditorGUILayout.BeginHorizontal(GUILayout.Width(width));
            try
            {
                var marker = GUILayoutUtility.GetRect(10f, 10f, GUILayout.Width(10f), GUILayout.Height(10f));
                if (Event.current.type == EventType.Repaint) EditorGUI.DrawRect(marker, color);
                GUILayout.Space(6f);
                EditorGUILayout.LabelField(value, EditorStyles.wordWrappedLabel, GUILayout.Width(Mathf.Max(1f, width - 16f)));
            }
            finally { EditorGUILayout.EndHorizontal(); }
        }

        private static float DrawSidebarFloat(GUIContent label, float value, float width)
        {
            var fieldWidth = Mathf.Clamp(width * 0.34f, 56f, 76f);
            var captionWidth = width - fieldWidth - 6f;
            if (width < 156f || EditorStyles.label.CalcSize(label).x > captionWidth)
            {
                EditorGUILayout.LabelField(label, EditorStyles.wordWrappedLabel, GUILayout.Width(width));
                return EditorGUILayout.FloatField(value, GUILayout.Width(width));
            }
            var row = EditorGUILayout.GetControlRect(false, EditorGUIUtility.singleLineHeight, GUILayout.Width(width));
            var field = new Rect(row.xMax - fieldWidth, row.y, fieldWidth, row.height);
            EditorGUI.LabelField(new Rect(row.x, row.y, Mathf.Max(0f, captionWidth), row.height), label);
            return EditorGUI.FloatField(field, value);
        }

        private void DrawMapDisplayControls(float width)
        {
            DrawSidebarHeading("Map display", width);
            using (new EditorGUI.DisabledScope(_provider == null || IsBusy || _regionalPreviewActive))
            {
                _showHeightmap = EditorGUILayout.ToggleLeft("Heightmap", _showHeightmap, GUILayout.Width(width));
                _hillshade = EditorGUILayout.ToggleLeft("Hillshade", _hillshade, GUILayout.Width(width));
                GUILayout.Space(6f);
                DrawSidebarText("Heightmap source", width);
                if (GUILayout.Toggle(!_showProcessed, "Original", EditorStyles.radioButton, GUILayout.Width(width)) && _showProcessed)
                { _showProcessed = false; CreatePreview(); if (_preview != null && !_preview.IsBuilt) QueueBuild(); }
                using (new EditorGUI.DisabledScope(_processedProvider == null))
                    if (GUILayout.Toggle(_showProcessed, "Processed", EditorStyles.radioButton, GUILayout.Width(width)) && !_showProcessed)
                    { _showProcessed = true; CreatePreview(); if (_preview != null && !_preview.IsBuilt) QueueBuild(); }
                if (_processedProvider == null) DrawSidebarText("Process world to unlock.", width);
                GUILayout.Space(6f);
                EditorGUI.BeginChangeCheck();
                var contour = DrawSidebarFloat(new GUIContent("Contours (m)", "Contour spacing for the map view."), _contourInterval, width);
                if (EditorGUI.EndChangeCheck() && float.IsFinite(contour)) _contourInterval = Math.Max(0f, contour);
                if (!_showProcessed)
                {
                    EditorGUI.BeginChangeCheck();
                    var sea = DrawSidebarFloat(new GUIContent("Preview sea (m)", "Sea level for the original map view only."), _seaLevel, width);
                    if (EditorGUI.EndChangeCheck() && float.IsFinite(sea)) _seaLevel = sea;
                }
                else DrawSidebarText($"Committed sea: {_processedProvider.Processing.SeaLevel} m", width);
                if (_preview != null && !_preview.IsBuilt && GUILayout.Button("Build / Retry preview", GUILayout.Width(width))) QueueBuild();
            }
            GUILayout.Space(6f);
            DrawSidebarText("View only", width);
        }

        private void QueueBuild()
        {
            if (IsBusy || _preview == null || _preview.IsBuilt || _regionalPreviewActive) return;
            var provider = _showProcessed ? _processedProvider : _provider;
            var preview = _preview;
            var token = ++_previewBuildToken;
            _previewBuildPending = true;
            EditorApplication.delayCall += () =>
            {
                if (this == null || token != _previewBuildToken) return;
                try
                {
                    if (!_previewBuildPending || _importPending || _processingPending || _sceneActionPending || _regionalActionPending
                        || _regionalPreviewActive || (_showProcessed ? _processedProvider : _provider) != provider || _preview != preview) return;
                    preview.Build();
                    _error = null;
                }
                catch (Exception exception) { _error = exception.Message; }
                finally
                {
                    if (token == _previewBuildToken) _previewBuildPending = false;
                    EditorUtility.ClearProgressBar();
                    Repaint();
                }
            };
        }
    }
}
