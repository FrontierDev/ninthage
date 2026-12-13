using Game.Editor.WorldEditorV2.Data;
using Game.Editor.WorldEditorV2.Heightmaps;
using Game.Editor.WorldEditorV2.Viewport;
using Game.Shared;
using System;
using System.IO;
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
        private const float SIDEBAR_WIDTH = 232f;
        private const float COMPACT_SIDEBAR_WIDTH = 200f;
        private const float SIDEBAR_PADDING = 8f;
        private const float SIDEBAR_SCROLL_GUTTER = 18f;
        private GameConfiguration _configuration;
        private HeightmapTileProvider _provider;
        private HeightmapPreview _preview;
        private WorldMapViewport _viewport;
        private string _error;
        private bool _raw, _flipZ, _showHeightmap = true, _hillshade = true, _needsFrame = true;
        private bool _importPending, _previewBuildPending, _showReplacement, _sourceExists, _showCompactMapControls;
        private int _actionToken, _previewBuildToken;
        private Vector2 _leftScroll, _setupScroll;
        private bool IsBusy => _importPending || _previewBuildPending;
        private Texture2D _texture;
        private string _rawPath = "";
        private Vector2Int _sourceSize = new(2, 2), _minChunk = Vector2Int.zero, _chunks = Vector2Int.one;
        private float _minHeight, _maxHeight = 100f, _seaLevel, _contourInterval;
        private Rect _viewportRect;

        private enum PipelineStage { Import, Align, Reconstruct, Hydrology, Erosion, Refinement, Final }
        private enum StageState { Required, Ready, Complete, Locked, NotImplemented }

        private static readonly string[] STAGE_NAMES =
        {
            "Import", "Align fields", "Reconstruct", "Hydrology", "Multiscale erosion", "Refinement", "Final heightfield"
        };
        private static readonly string[] STAGE_DESCRIPTIONS =
        {
            "Import the elevation raster and binary continent mask.",
            "Represent both sources on a common physical sample grid.",
            "Condition coastlines, remove source artefacts and reconstruct elevation at appropriate scales.",
            "Establish drainage directions, accumulated flow and major valleys.",
            "Develop landforms through successive hydraulic erosion, thermal weathering and deposition.",
            "Introduce finer-scale terrain morphology without losing the underlying geography.",
            "Inspect and approve the resulting heightfield, including eventual player-scale 3D preview."
        };
        [SerializeField] private PipelineStage _selectedStage;
        private bool ImportComplete => false;
        private bool AlignmentComplete => false;

        private StageState GetStageState(PipelineStage stage)
        {
            switch (stage)
            {
                case PipelineStage.Import: return ImportComplete ? StageState.Complete : StageState.Required;
                case PipelineStage.Align: return AlignmentComplete ? StageState.Complete
                    : ImportComplete ? StageState.NotImplemented : StageState.Locked;
                case PipelineStage.Reconstruct: return AlignmentComplete ? StageState.NotImplemented : StageState.Locked;
                default: return StageState.Locked;
            }
        }

        private static string StageStateText(StageState state) => state switch
        {
            StageState.Required => "Required",
            StageState.Ready => "Ready",
            StageState.Complete => "Complete",
            StageState.Locked => "Locked",
            _ => "Not implemented"
        };

        private void SelectStage(PipelineStage stage)
        {
            if (IsBusy || _selectedStage == stage) return;
            _viewport?.CancelInteraction();
            _selectedStage = stage;
            _setupScroll = Vector2.zero;
            Repaint();
        }

        private void DrawPipelineProgress()
        {
            var columns = position.width >= 1050f ? 7 : position.width >= 720f ? 4 : position.width >= 450f ? 3 : 2;
            var width = Mathf.Max(1f, (position.width - 16f - (columns - 1) * 4f) / columns);
            using (new EditorGUI.DisabledScope(IsBusy))
            {
                for (var start = 0; start < STAGE_NAMES.Length; start += columns)
                {
                    EditorGUILayout.BeginHorizontal();
                    try
                    {
                        GUILayout.Space(8f);
                        for (var i = start; i < Mathf.Min(start + columns, STAGE_NAMES.Length); i++)
                        {
                            var stage = (PipelineStage)i;
                            var state = GetStageState(stage);
                            var style = new GUIStyle(GUI.skin.button)
                            {
                                wordWrap = true, alignment = TextAnchor.MiddleCenter, fontSize = 11
                            };
                            var selected = _selectedStage == stage;
                            var label = new GUIContent($"{i + 1}. {STAGE_NAMES[i]}\n{StageStateText(state)}", STAGE_DESCRIPTIONS[i]);
                            if (GUILayout.Toggle(selected, label, style, GUILayout.Width(width), GUILayout.Height(44f)) && !selected)
                                SelectStage(stage);
                            if (i + 1 < Mathf.Min(start + columns, STAGE_NAMES.Length)) GUILayout.Space(4f);
                        }
                        GUILayout.FlexibleSpace();
                    }
                    finally { EditorGUILayout.EndHorizontal(); }
                }
            }
        }

        private void DrawSourceDiagnostics()
        {
            EditorGUILayout.Space(12f);
            EditorGUILayout.LabelField("Source diagnostics", EditorStyles.boldLabel);
            if (_provider == null)
            {
                EditorGUILayout.LabelField("No imported heightmap.", EditorStyles.wordWrappedLabel);
                return;
            }
            var d = _provider.Definition;
            EditorGUILayout.LabelField("Height samples", $"{d.SourceWidth:N0} × {d.SourceHeight:N0}");
            EditorGUILayout.LabelField("World X × Z", $"{d.Width:N0} × {d.Depth:N0} m");
            EditorGUILayout.LabelField("X spacing", $"{d.Width / (d.SourceWidth - 1):F2} m");
            EditorGUILayout.LabelField("Z spacing", $"{d.Depth / (d.SourceHeight - 1):F2} m");
            EditorGUILayout.LabelField("Elevation range", $"{d.MinHeight:G} to {d.MaxHeight:G} m");
            EditorGUILayout.LabelField("Continent mask", "Not imported");
        }

        private void DrawSelectedStage()
        {
            var index = (int)_selectedStage;
            EditorGUILayout.LabelField($"{index + 1}. {STAGE_NAMES[index]}", EditorStyles.boldLabel);
            EditorGUILayout.LabelField(STAGE_DESCRIPTIONS[index], EditorStyles.wordWrappedLabel);
            EditorGUILayout.LabelField(StageStateText(GetStageState(_selectedStage)), EditorStyles.miniLabel);
            EditorGUILayout.Space(6f);
            if (_selectedStage == PipelineStage.Import)
                DrawSetupWorkspace();
            else
                EditorGUILayout.HelpBox(GetStageState(_selectedStage) == StageState.Locked
                    ? "Complete the preceding stages first."
                    : "This stage has not been implemented.", MessageType.Info);
            DrawSourceDiagnostics();
        }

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
            if ((int)_selectedStage < 0 || (int)_selectedStage >= STAGE_NAMES.Length) _selectedStage = PipelineStage.Import;
            wantsMouseMove = true;
            minSize = new Vector2(1000f, 540f);
            _configuration = AssetDatabase.LoadAssetAtPath<GameConfiguration>(CONFIG_PATH);
            _sourceExists = Directory.Exists(WorldAuthoringDefinition.DATA_PATH);
            if (_sourceExists) OpenWorld();
            else if (_configuration == null) _error = "GameConfiguration asset is missing.";
            if (_preview != null && !_preview.IsBuilt) QueueBuild();
        }

        private void OnDisable()
        {
            _importPending = false;
            _previewBuildPending = false;
            _previewBuildToken++;
            _actionToken++;
            ReleaseWorld();
        }

        private void ReleaseWorld()
        {
            _viewport?.CancelInteraction();
            _preview?.Dispose();
            _preview = null;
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
                _sourceSize = new Vector2Int(definition.SourceWidth, definition.SourceHeight);
                _minChunk = definition.MinChunk;
                _chunks = definition.MaxChunkExclusive - definition.MinChunk;
                _minHeight = definition.MinHeight;
                _maxHeight = definition.MaxHeight;
                _error = null;
                CreatePreview();
                _needsFrame = true;
            }
            catch (Exception exception) { _error = exception.Message; }
        }

        private void CreatePreview()
        {
            _preview?.Dispose();
            _preview = null;
            try
            {
                _preview = new HeightmapPreview(_provider, AssetDatabase.LoadAssetAtPath<ComputeShader>(REDUCTION_PATH),
                    AssetDatabase.LoadAssetAtPath<Shader>(DISPLAY_PATH));
            }
            catch (Exception exception) { _error = exception.Message; }
            _viewport = new WorldMapViewport(_provider.Definition, _preview);
        }

        private void OnGUI()
        {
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
                var columns = position.width >= 1050f ? 7 : position.width >= 720f ? 4 : position.width >= 450f ? 3 : 2;
                var available = Mathf.Max(2f, position.height - 95f - Mathf.CeilToInt(7f / columns) * 48f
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
            var status = _viewport?.Status ?? "No world loaded";
            GUILayout.Label(new GUIContent(status, _error ?? status), EditorStyles.toolbar, GUILayout.Height(22));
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
                try { if (_viewport.Draw(rect, _showHeightmap, _seaLevel, _contourInterval, _hillshade)) Repaint(); }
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
                EditorGUILayout.BeginHorizontal();
                GUILayout.Space(8f);
                _setupScroll = EditorGUILayout.BeginScrollView(_setupScroll, false, false);
                try
                {
                    if (!string.IsNullOrEmpty(_error)) EditorGUILayout.HelpBox(_error, MessageType.Error);
                    DrawSelectedStage();
                }
                finally { EditorGUILayout.EndScrollView(); GUILayout.Space(8f); EditorGUILayout.EndHorizontal(); }
            }
            finally { EditorGUIUtility.labelWidth = previous; EditorGUILayout.EndVertical(); }
        }

        private void DrawShellHeader()
        {
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            GUILayout.FlexibleSpace();
            using (new EditorGUI.DisabledScope(IsBusy))
                if (GUILayout.Button("World Management", EditorStyles.toolbarDropDown)) ShowWorldManagement();
            EditorGUILayout.EndHorizontal();
            DrawPipelineProgress();
        }

        private void ShowWorldManagement()
        {
            var menu = new GenericMenu();
            if (_provider == null && !_sourceExists) menu.AddDisabledItem(new GUIContent("Replace world source..."));
            else menu.AddItem(new GUIContent("Replace world source..."), false, () => { if (IsBusy) return; SelectStage(PipelineStage.Import); _showReplacement = true; Repaint(); });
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
            DrawSidebarHeading("World status", width);
            var complete = EditorGUIUtility.isProSkin ? new Color(0.37f, 0.75f, 0.45f) : new Color(0.18f, 0.55f, 0.25f);
            var needed = EditorGUIUtility.isProSkin ? new Color(0.85f, 0.70f, 0.38f) : new Color(0.65f, 0.43f, 0.12f);
            DrawSidebarMarker(_provider != null ? complete : needed, _provider != null ? "Heightmap: Imported" : "Heightmap: Needed", width);
            DrawSidebarMarker(needed, "Continent mask: Required", width);
            GUILayout.Space(12f);
            DrawSidebarHeading("Map navigation", width);
            using (new EditorGUI.DisabledScope(_viewport == null || IsBusy))
                if (GUILayout.Button("Frame World", GUILayout.Width(width))) { _viewport.FrameWorld(_viewportRect); Repaint(); }
            GUILayout.Space(6f);
            DrawSidebarText("Scroll: zoom\nMiddle/right drag: pan", width);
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
                var marker = GUILayoutUtility.GetRect(10f, EditorGUIUtility.singleLineHeight, GUILayout.Width(10f), GUILayout.Height(EditorGUIUtility.singleLineHeight));
                marker.y += (EditorGUIUtility.singleLineHeight - 10f) * 0.5f;
                marker.height = 10f;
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
            using (new EditorGUI.DisabledScope(_provider == null || IsBusy))
            {
                _showHeightmap = EditorGUILayout.ToggleLeft("Heightmap", _showHeightmap, GUILayout.Width(width));
                _hillshade = EditorGUILayout.ToggleLeft("Hillshade", _hillshade, GUILayout.Width(width));
                GUILayout.Space(6f);
                EditorGUI.BeginChangeCheck();
                var contour = DrawSidebarFloat(new GUIContent("Contours (m)", "Contour spacing for the map view."), _contourInterval, width);
                if (EditorGUI.EndChangeCheck() && float.IsFinite(contour)) _contourInterval = Math.Max(0f, contour);
                EditorGUI.BeginChangeCheck();
                var sea = DrawSidebarFloat(new GUIContent("Preview sea (m)", "Sea level for the original map view only."), _seaLevel, width);
                if (EditorGUI.EndChangeCheck() && float.IsFinite(sea)) _seaLevel = sea;
                if (_preview != null && !_preview.IsBuilt && GUILayout.Button("Build / Retry preview", GUILayout.Width(width))) QueueBuild();
            }
            GUILayout.Space(6f);
            DrawSidebarText("View only", width);
        }

        private void QueueBuild()
        {
            if (IsBusy || _preview == null || _preview.IsBuilt) return;
            var provider = _provider;
            var preview = _preview;
            var token = ++_previewBuildToken;
            _previewBuildPending = true;
            EditorApplication.delayCall += () =>
            {
                if (this == null || token != _previewBuildToken) return;
                try
                {
                    if (!_previewBuildPending || _importPending || _provider != provider || _preview != preview
                        || EditorApplication.isPlayingOrWillChangePlaymode) return;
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

        private void DrawSetupWorkspace()
        {
            EditorGUILayout.LabelField("World source", EditorStyles.boldLabel);
            if (_provider == null || _showReplacement)
            {
                var replace = _showReplacement || _sourceExists;
                DrawImport(replace);
                if (_provider != null && GUILayout.Button("Cancel replacement")) _showReplacement = false;
                return;
            }
            EditorGUILayout.LabelField("Heightmap imported. Continent mask import is the next implementation.", EditorStyles.wordWrappedLabel);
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
                        "Replace the imported heightmap and its coordinate mapping? The existing source is retained if import fails.",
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
                                if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Heightmap import is unavailable in Play Mode.");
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

    }
}
