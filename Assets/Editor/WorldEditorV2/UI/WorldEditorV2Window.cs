using Game.Editor.WorldEditorV2.Data;
using Game.Editor.WorldEditorV2.Heightmaps;
using Game.Editor.WorldEditorV2.Viewport;
using Game.Shared;
using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    /// <summary>Provides the editor-only world source and map viewport.</summary>
    public sealed class WorldEditorV2Window : EditorWindow
    {
        private const string CONFIG_PATH = "Assets/Data/GameConfiguration.asset";
        private const string REDUCTION_PATH = "Assets/Shaders/WorldEditorV2HeightmapReduce.compute";
        private const string DISPLAY_PATH = "Assets/Shaders/WorldEditorV2HeightmapPreview.shader";
        private GameConfiguration _configuration;
        private HeightmapTileProvider _provider;
        private HeightmapPreview _preview;
        private WorldMapViewport _viewport;
        private string _error;
        private bool _raw, _flipZ, _showHeightmap = true, _showGrid = true, _hillshade = true, _needsFrame = true;
        private bool _showWorldSource, _importPending;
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
            _configuration = AssetDatabase.LoadAssetAtPath<GameConfiguration>(CONFIG_PATH);
            if (Directory.Exists(WorldAuthoringDefinition.DATA_PATH)) OpenWorld();
            else if (_configuration == null) _error = "GameConfiguration asset is missing.";
        }

        private void OnDisable()
        {
            _importPending = false;
            ReleaseWorld();
        }

        private void ReleaseWorld()
        {
            _preview?.Dispose();
            _preview = null;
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
                try
                {
                    var reduction = AssetDatabase.LoadAssetAtPath<ComputeShader>(REDUCTION_PATH);
                    var display = AssetDatabase.LoadAssetAtPath<Shader>(DISPLAY_PATH);
                    _preview = new HeightmapPreview(_provider, reduction, display);
                    _error = null;
                }
                catch (Exception exception)
                {
                    _error = exception.Message;
                }
                _viewport = new WorldMapViewport(_provider.Definition, _preview);
                _needsFrame = true;
            }
            catch (Exception exception)
            {
                _error = exception.Message;
            }
        }

        private void OnGUI()
        {
            DrawToolbar();
            if (!string.IsNullOrEmpty(_error)) EditorGUILayout.HelpBox(_error, MessageType.Error);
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
                if (_viewport.Draw(rect, _showHeightmap, _showGrid, _seaLevel, _contourInterval, _hillshade)) Repaint();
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
            using (new EditorGUI.DisabledScope(_preview == null || _preview.IsBuilt || _importPending))
            {
                if (GUILayout.Button("Build Preview", EditorStyles.toolbarButton)) QueueBuild();
            }
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();
        }

        private void QueueBuild()
        {
            var provider = _provider;
            var preview = _preview;
            EditorApplication.delayCall += () =>
            {
                if (this == null || _importPending || _provider != provider || _preview != preview) return;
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
            using (new EditorGUI.DisabledScope(_importPending))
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
                var seaLevel = EditorGUILayout.FloatField("Sea level (m)", _seaLevel);
                var contour = EditorGUILayout.FloatField("Contours (m)", _contourInterval);
                if (float.IsFinite(seaLevel) && float.IsFinite(contour))
                {
                    _seaLevel = seaLevel;
                    _contourInterval = Math.Max(0f, contour);
                    if (_error == "Sea level and contour interval must be finite.") _error = null;
                }
                else _error = "Sea level and contour interval must be finite.";
                _hillshade = EditorGUILayout.Toggle("Hillshade", _hillshade);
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
    }
}
