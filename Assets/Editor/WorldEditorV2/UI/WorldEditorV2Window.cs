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
        private bool IsBusy => _importPending || _previewBuildPending || _maskImportPending || _alignmentPending || _coastPending;
        private AlignedHeightfields _alignedFields;
        private CoastlineConditionedFields _coastFields;
        private Texture2D _coastPreview;
        private bool _coastPending, _showCoastPreview = true;
        private float _coastSea, _coastFreeboard = 1f, _coastLandWidth = 256f,
            _coastOffshoreDepth = 50f, _coastShelfWidth = 1024f;
        private string _coastError;
        private CoastlineConditionedFields.Settings CoastDraft => new(_coastSea, _coastFreeboard,
            _coastLandWidth, _coastOffshoreDepth, _coastShelfWidth);
        private bool CoastCurrent => _coastFields != null && _coastFields.Applied.Equals(CoastDraft);
        private bool ViewingCoast => _selectedStage == PipelineStage.Reconstruct && _showCoastPreview && _coastPreview != null;
        private Texture2D _alignedMaskOverlay;
        private bool _alignmentPending, _showAlignedMask = true;
        private string _alignmentError;
        private ContinentMaskSource _mask;
        private Texture2D _maskTexture, _maskThumbnail;
        private bool _maskFlipZ, _maskImportPending, _maskExists;
        private string _maskError;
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
        private bool ImportComplete => _provider != null && _mask != null;
        private bool AlignmentComplete => _alignedFields != null;

        private StageState GetStageState(PipelineStage stage)
        {
            switch (stage)
            {
                case PipelineStage.Import: return ImportComplete ? StageState.Complete : StageState.Required;
                case PipelineStage.Align: return AlignmentComplete ? StageState.Complete
                    : ImportComplete ? StageState.Ready : StageState.Locked;
                case PipelineStage.Reconstruct: return AlignmentComplete ? StageState.Ready : StageState.Locked;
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
            if (_mask == null)
                EditorGUILayout.LabelField("Continent mask", _maskError != null ? "Invalid" : "Not imported");
            else
            {
                EditorGUILayout.LabelField("Mask samples", $"{_mask.Width:N0} × {_mask.Height:N0}");
                EditorGUILayout.LabelField("Mask land samples", $"{_mask.LandFraction:P1}");
                var same = _mask.Width == d.SourceWidth && _mask.Height == d.SourceHeight;
                EditorGUILayout.LabelField("Source grids", same ? "Same dimensions" : "Different dimensions");
                EditorGUILayout.LabelField("Alignment", AlignmentComplete ? "Aligned" : "Not built");
            }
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
            else if (_selectedStage == PipelineStage.Align)
                DrawAlignmentStage();
            else if (_selectedStage == PipelineStage.Reconstruct)
                DrawReconstructionStage();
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
            _maskImportPending = false;
            _alignmentPending = false;
            _coastPending = false;
            _previewBuildPending = false;
            _previewBuildToken++;
            _actionToken++;
            ReleaseWorld();
        }

        private void ReleaseWorld()
        {
            ReleaseMask();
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
                OpenMask();
                _needsFrame = true;
            }
            catch (Exception exception) { _error = exception.Message; }
        }

        private void ReleaseCoastline()
        {
            _coastFields = null;
            _coastError = null;
            if (_coastPreview != null) DestroyImmediate(_coastPreview);
            _coastPreview = null;
        }

        // Bounded, display-only shaded relief. Unlike the original heightmap shader,
        // water colour comes solely from the classified mask, not a height threshold.
        private static Texture2D CreateCoastPreview(CoastlineConditionedFields result)
        {
            var source = result.Source;
            var limit = Math.Min(2048, SystemInfo.maxTextureSize);
            if (limit < 2) throw new NotSupportedException("Coastline preview texture unavailable.");
            var scale = Math.Min(1d, (double)limit / Math.Max(source.Width, source.Depth));
            var width = Math.Max(2, (int)Math.Round(source.Width * scale));
            var depth = Math.Max(2, (int)Math.Round(source.Depth * scale));
            var pixels = new Color32[width * depth];
            var low = new Color(0.24f, 0.40f, 0.23f);
            var high = new Color(0.84f, 0.82f, 0.72f);
            var oceanNear = new Color(0.29f, 0.53f, 0.64f);
            var oceanDeep = new Color(0.13f, 0.29f, 0.40f);
            var lake = new Color(0.30f, 0.54f, 0.76f);
            var light = new Vector3(-0.5f, 1f, 0.5f).normalized;
            var range = Mathf.Max(1f, source.MaxElevation - source.MinElevation);

            for (var z = 0; z < depth; z++)
                for (var x = 0; x < width; x++)
                {
                    var sx = (int)Math.Floor((double)x * (source.Width - 1) / (width - 1) + 0.5d);
                    var sz = (int)Math.Floor((double)z * (source.Depth - 1) / (depth - 1) + 0.5d);
                    var type = result.GetWaterClass(sx, sz);
                    var y = result.GetElevation(sx, sz);
                    Color color;
                    if (type == CoastlineConditionedFields.OCEAN)
                        color = Color.Lerp(oceanNear, oceanDeep, Mathf.Clamp01((result.Applied.Sea - y) / result.Applied.OffshoreDepth));
                    else if (type == CoastlineConditionedFields.INLAND_WATER)
                        color = lake;
                    else
                    {
                        var l = Math.Max(0, sx - 1);
                        var r = Math.Min(source.Width - 1, sx + 1);
                        var b = Math.Max(0, sz - 1);
                        var t = Math.Min(source.Depth - 1, sz + 1);
                        // Do not introduce a false dark fringe by shading land against the
                        // invented ocean bed or unresolved inland-water elevations.
                        var hl = result.GetWaterClass(l, sz) == CoastlineConditionedFields.LAND ? result.GetElevation(l, sz) : y;
                        var hr = result.GetWaterClass(r, sz) == CoastlineConditionedFields.LAND ? result.GetElevation(r, sz) : y;
                        var hb = result.GetWaterClass(sx, b) == CoastlineConditionedFields.LAND ? result.GetElevation(sx, b) : y;
                        var ht = result.GetWaterClass(sx, t) == CoastlineConditionedFields.LAND ? result.GetElevation(sx, t) : y;
                        var dx = (float)((hr - hl) / ((r - l) * source.SpacingX));
                        var dz = (float)((ht - hb) / ((t - b) * source.SpacingZ));
                        var normal = new Vector3(-dx, 1f, -dz).normalized;
                        var shade = 0.55f + 0.45f * Mathf.Clamp01(Vector3.Dot(normal, light));
                        color = Color.Lerp(low, high, Mathf.Clamp01((y - source.MinElevation) / range)) * shade;
                    }
                    color.a = 1f;
                    pixels[z * width + x] = color;
                }

            var texture = new Texture2D(width, depth, TextureFormat.RGBA32, false, true)
            {
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };
            try
            {
                texture.SetPixels32(pixels);
                texture.Apply(false, true);
                return texture;
            }
            catch
            {
                DestroyImmediate(texture);
                throw;
            }
        }

        private void QueueCoastline()
        {
            if (IsBusy || !AlignmentComplete || CoastCurrent || EditorApplication.isPlayingOrWillChangePlaymode) return;
            var source = _alignedFields;
            var draft = CoastDraft;
            var token = ++_actionToken;
            _coastPending = true;
            EditorApplication.delayCall += () =>
            {
                if (this == null || token != _actionToken) return;
                try
                {
                    if (!_coastPending || _alignedFields != source || EditorApplication.isPlayingOrWillChangePlaymode) return;
                    var result = CoastlineConditionedFields.Build(source, draft);
                    var preview = CreateCoastPreview(result);
                    ReleaseCoastline();
                    _coastFields = result;
                    _coastPreview = preview;
                    _showCoastPreview = true;
                }
                catch (Exception exception) { _coastError = exception.Message; }
                finally
                {
                    _coastPending = false;
                    Repaint();
                }
            };
        }

        private void DrawReconstructionStage()
        {
            if (!AlignmentComplete)
            {
                EditorGUILayout.HelpBox("Build aligned fields first.", MessageType.Info);
                return;
            }
            EditorGUILayout.LabelField("1. Coastline conditioning", EditorStyles.boldLabel);
            EditorGUILayout.LabelField("Preserve the land mask and high coastal relief; prepare ocean bed and coastal distances.", EditorStyles.wordWrappedLabel);
            using (new EditorGUI.DisabledScope(IsBusy || EditorApplication.isPlayingOrWillChangePlaymode))
            {
                EditorGUILayout.LabelField("Ocean surface elevation (m)");
                _coastSea = EditorGUILayout.FloatField(_coastSea);
                EditorGUILayout.LabelField("Nearshore land freeboard (m)");
                _coastFreeboard = EditorGUILayout.Slider(_coastFreeboard, 0f, 20f);
                EditorGUILayout.LabelField("Land blend width (m)");
                _coastLandWidth = EditorGUILayout.Slider(_coastLandWidth, 64f, 2048f);
                EditorGUILayout.LabelField("Provisional offshore depth (m)");
                _coastOffshoreDepth = EditorGUILayout.Slider(_coastOffshoreDepth, 0.5f, 500f);
                EditorGUILayout.LabelField("Offshore transition width (m)");
                _coastShelfWidth = EditorGUILayout.Slider(_coastShelfWidth, 64f, 8192f);
                using (new EditorGUI.DisabledScope(CoastCurrent))
                    if (GUILayout.Button("Apply coastline conditioning")) QueueCoastline();
            }

            if (_coastError != null) EditorGUILayout.HelpBox(_coastError, MessageType.Error);
            if (_coastFields != null)
            {
                EditorGUILayout.Space(8f);
                EditorGUILayout.LabelField("Coastline diagnostics", EditorStyles.boldLabel);
                if (!CoastCurrent)
                    EditorGUILayout.HelpBox("Parameters changed. Showing previous applied result until Apply.", MessageType.Warning);
                var r = _coastFields;
                EditorGUILayout.LabelField("Applied sea level", $"{r.Applied.Sea:F1} m");
                EditorGUILayout.LabelField("Ocean samples", $"{r.OceanSamples:N0}");
                EditorGUILayout.LabelField("Enclosed water samples", $"{r.InlandWaterSamples:N0}");
                EditorGUILayout.LabelField("Land samples (unchanged)", $"{r.Source.LandSamples:N0}");
                EditorGUILayout.LabelField("Land samples raised", $"{r.RaisedLandSamples:N0}");
                EditorGUILayout.LabelField("Maximum land uplift", $"{r.MaxLandUplift:F2} m");
                EditorGUILayout.LabelField("Land at/below sea", $"{r.LowLandSamples:N0}");
                EditorGUILayout.LabelField("Conditioned bed range", $"{r.MinElevation:F1}–{r.MaxElevation:F1} m");
                _showCoastPreview = EditorGUILayout.ToggleLeft("Show conditioned preview", _showCoastPreview);
                EditorGUILayout.LabelField("Dark/light teal: ocean depth. Blue: enclosed water (unresolved). Land colour and shading use conditioned elevations.", EditorStyles.wordWrappedLabel);
                EditorGUILayout.LabelField("Coastal distance is approximate at native sample spacing. Ocean depth is synthetic; enclosed water elevations are untouched.", EditorStyles.wordWrappedLabel);
            }
            EditorGUILayout.Space(12f);
            EditorGUILayout.HelpBox("Reconstruction is not complete. Dequantisation and elevation reconstruction are later operations.", MessageType.Info);
        }

        private void ReleaseAlignedFields()
        {
            ReleaseCoastline();
            _alignedFields = null;
            _alignmentError = null;
            if (_alignedMaskOverlay != null) DestroyImmediate(_alignedMaskOverlay);
            _alignedMaskOverlay = null;
        }

        private static Texture2D CreateAlignedMaskOverlay(AlignedHeightfields fields)
        {
            // Bounded display-only representation, never used for field computation.
            var limit = Math.Min(2048, SystemInfo.maxTextureSize);
            if (limit < 2) throw new NotSupportedException("Mask preview texture size is unavailable.");
            var scale = Math.Min(1d, (double)limit / Math.Max(fields.Width, fields.Depth));
            var width = Math.Max(2, (int)Math.Round(fields.Width * scale));
            var depth = Math.Max(2, (int)Math.Round(fields.Depth * scale));
            var pixels = new Color32[width * depth];
            var water = new Color32(40, 125, 185, 175);
            var land = new Color32(0, 0, 0, 0);
            for (var z = 0; z < depth; z++)
                for (var x = 0; x < width; x++)
                {
                    var sx = (int)Math.Floor((double)x * (fields.Width - 1) / (width - 1) + 0.5d);
                    var sz = (int)Math.Floor((double)z * (fields.Depth - 1) / (depth - 1) + 0.5d);
                    pixels[z * width + x] = fields.GetLand(sx, sz) > 0.5f ? land : water;
                }
            var texture = new Texture2D(width, depth, TextureFormat.RGBA32, false, true)
            {
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };
            try
            {
                texture.SetPixels32(pixels);
                texture.Apply(false, true);
                return texture;
            }
            catch
            {
                DestroyImmediate(texture);
                throw;
            }
        }

        private void QueueAlignment()
        {
            if (IsBusy || !ImportComplete || AlignmentComplete || EditorApplication.isPlayingOrWillChangePlaymode) return;
            var source = _provider;
            var mask = _mask;
            var token = ++_actionToken;
            _alignmentPending = true;
            EditorApplication.delayCall += () =>
            {
                if (this == null || token != _actionToken) return;
                try
                {
                    if (!_alignmentPending || _provider != source || _mask != mask || EditorApplication.isPlayingOrWillChangePlaymode) return;
                    var fields = AlignedHeightfields.Build(source, mask);
                    var overlay = CreateAlignedMaskOverlay(fields);
                    ReleaseAlignedFields();
                    _alignedFields = fields;
                    _alignedMaskOverlay = overlay;
                }
                catch (Exception exception) { _alignmentError = exception.Message; }
                finally
                {
                    _alignmentPending = false;
                    Repaint();
                }
            };
        }

        private void DrawAlignmentStage()
        {
            if (!ImportComplete)
            {
                EditorGUILayout.HelpBox("Import both original sources first.", MessageType.Info);
                return;
            }
            var d = _provider.Definition;
            EditorGUILayout.LabelField("Target grid", $"{d.SourceWidth:N0} × {d.SourceHeight:N0}");
            EditorGUILayout.LabelField("Elevation", "Metres");
            EditorGUILayout.LabelField("Land mask", "0 = water, 1 = land");
            EditorGUILayout.LabelField("Native elevation grid. No elevation resampling or coastline conditioning.", EditorStyles.wordWrappedLabel);
            if (_mask.Width != d.SourceWidth || _mask.Height != d.SourceHeight)
                EditorGUILayout.HelpBox("Mask dimensions differ. Nearest-neighbour alignment assumes the same physical extent and orientation.", MessageType.Warning);
            if (_alignmentError != null) EditorGUILayout.HelpBox(_alignmentError, MessageType.Error);
            using (new EditorGUI.DisabledScope(IsBusy || AlignmentComplete || EditorApplication.isPlayingOrWillChangePlaymode))
                if (GUILayout.Button("Build aligned fields")) QueueAlignment();
            if (!AlignmentComplete) return;
            EditorGUILayout.Space(8f);
            EditorGUILayout.LabelField("Aligned field diagnostics", EditorStyles.boldLabel);
            EditorGUILayout.LabelField("Samples per field", $"{(long)_alignedFields.Width * _alignedFields.Depth:N0}");
            EditorGUILayout.LabelField("X spacing", $"{_alignedFields.SpacingX:F2} m");
            EditorGUILayout.LabelField("Z spacing", $"{_alignedFields.SpacingZ:F2} m");
            EditorGUILayout.LabelField("Observed elevation", $"{_alignedFields.MinElevation:F1}–{_alignedFields.MaxElevation:F1} m");
            EditorGUILayout.LabelField("Aligned land samples", $"{_alignedFields.LandFraction:P1}");
            EditorGUILayout.LabelField("Mask mapping", _alignedFields.MaskResampled ? "Nearest neighbour" : "Exact native grid");
            _showAlignedMask = EditorGUILayout.ToggleLeft("Show water mask overlay", _showAlignedMask);
            if (_alignedMaskOverlay.width != _alignedFields.Width || _alignedMaskOverlay.height != _alignedFields.Depth)
                EditorGUILayout.LabelField($"Display only: {_alignedMaskOverlay.width} × {_alignedMaskOverlay.height} preview", EditorStyles.wordWrappedLabel);
            EditorGUILayout.LabelField("Blue overlay = mask water; transparent = mask land. Original elevations are unchanged.", EditorStyles.wordWrappedLabel);
        }

        private void ReleaseMask()
        {
            ReleaseAlignedFields();
            _mask = null;
            _maskExists = false;
            _maskError = null;
            if (_maskThumbnail != null) DestroyImmediate(_maskThumbnail);
            _maskThumbnail = null;
        }

        private void OpenMask()
        {
            ReleaseMask();
            var path = Path.Combine(WorldAuthoringDefinition.DATA_PATH, ContinentMaskSource.FILE_NAME);
            _maskExists = File.Exists(path) || Directory.Exists(path);
            try
            {
                _mask = ContinentMaskSource.Open();
                if (_mask != null) _maskThumbnail = CreateMaskThumbnail(_mask);
            }
            catch (Exception exception)
            {
                _mask = null;
                _maskError = exception.Message;
            }
        }

        private static Texture2D CreateMaskThumbnail(ContinentMaskSource mask)
        {
            var scale = Math.Min(1d, 256d / Math.Max(mask.Width, mask.Height));
            var width = Math.Max(2, (int)Math.Round(mask.Width * scale));
            var height = Math.Max(2, (int)Math.Round(mask.Height * scale));
            var pixels = new Color32[width * height];
            for (var z = 0; z < height; z++)
                for (var x = 0; x < width; x++)
                {
                    var sx = (int)Math.Round((double)x * (mask.Width - 1) / (width - 1));
                    var sz = (int)Math.Round((double)z * (mask.Height - 1) / (height - 1));
                    var value = (byte)(mask.GetSample(sx, sz) * 255);
                    pixels[z * width + x] = new Color32(value, value, value, 255);
                }
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false, true)
            {
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };
            try
            {
                texture.SetPixels32(pixels);
                texture.Apply(false, true);
                return texture;
            }
            catch
            {
                DestroyImmediate(texture);
                throw;
            }
        }

        private void DrawMaskImport()
        {
            EditorGUILayout.Space(12f);
            EditorGUILayout.LabelField("Continent mask", EditorStyles.boldLabel);
            EditorGUILayout.LabelField("White = land. Black = water. Use the same geographic extent as the heightmap.", EditorStyles.wordWrappedLabel);
            if (_maskError != null) EditorGUILayout.HelpBox(_maskError, MessageType.Error);
            if (_maskThumbnail != null)
            {
                var rect = GUILayoutUtility.GetRect(1f, 100000f, 120f, 120f, GUILayout.ExpandWidth(true));
                if (Event.current.type == EventType.Repaint)
                    GUI.DrawTexture(rect, _maskThumbnail, ScaleMode.ScaleToFit);
                EditorGUILayout.LabelField("Imported mask (native orientation)", EditorStyles.miniLabel);
            }
            using (new EditorGUI.DisabledScope(IsBusy || EditorApplication.isPlayingOrWillChangePlaymode))
            {
                _maskTexture = (Texture2D)EditorGUILayout.ObjectField("Mask texture", _maskTexture, typeof(Texture2D), false);
                _maskFlipZ = EditorGUILayout.Toggle("Flip mask Z", _maskFlipZ);
                EditorGUILayout.LabelField("Flip Z independently if needed to match the imported heightmap.", EditorStyles.wordWrappedLabel);
                if (_maskTexture != null)
                {
                    EditorGUILayout.LabelField("Draft samples", $"{_maskTexture.width} × {_maskTexture.height}");
                    if (_maskTexture.width != _provider.Definition.SourceWidth || _maskTexture.height != _provider.Definition.SourceHeight)
                        EditorGUILayout.HelpBox("Different sample dimensions. Both sources will share the same world extent; alignment is a separate stage.", MessageType.Info);
                }
                using (new EditorGUI.DisabledScope(_maskTexture == null))
                    if (GUILayout.Button(_maskExists ? "Replace continent mask…" : "Import continent mask"))
                        QueueMaskImport();
            }
        }

        private void QueueMaskImport()
        {
            if (IsBusy || _provider == null || _maskTexture == null || EditorApplication.isPlayingOrWillChangePlaymode) return;
            if (_maskExists && !EditorUtility.DisplayDialog("Replace mask",
                "Replace the imported continent mask? The elevation raster is unchanged.", "Replace", "Cancel")) return;
            var provider = _provider;
            var texture = _maskTexture;
            var flip = _maskFlipZ;
            var replace = _maskExists;
            var token = ++_actionToken;
            _maskImportPending = true;
            EditorApplication.delayCall += () =>
            {
                if (this == null || token != _actionToken) return;
                try
                {
                    if (!_maskImportPending || _provider != provider || EditorApplication.isPlayingOrWillChangePlaymode) return;
                    ContinentMaskSource.Import(texture, flip, replace);
                    OpenMask();
                }
                catch (Exception exception)
                {
                    _maskError = exception.Message;
                }
                finally
                {
                    _maskImportPending = false;
                    Repaint();
                }
            };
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
                try { if (_viewport.Draw(rect, _showHeightmap, _seaLevel, _contourInterval, _hillshade,
                    _selectedStage == PipelineStage.Align && _showAlignedMask ? _alignedMaskOverlay : null,
                    ViewingCoast ? _coastPreview : null)) Repaint(); }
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
            if (_alignmentPending) EditorGUILayout.LabelField("Alignment in progress.", EditorStyles.miniLabel);
            else if (_coastPending) EditorGUILayout.LabelField("Coastline conditioning in progress.", EditorStyles.miniLabel);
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
            DrawSidebarMarker(_mask != null ? complete : needed, _mask != null ? "Mask: Imported" : _maskError != null ? "Mask: Error" : "Mask: Required", width);
            if (ImportComplete) DrawSidebarMarker(AlignmentComplete ? complete : needed, AlignmentComplete ? "Aligned fields: Ready" : "Aligned fields: Required", width);
            if (AlignmentComplete)
                DrawSidebarMarker(CoastCurrent ? complete : needed,
                    CoastCurrent ? "Coastline: Applied" : _coastFields != null ? "Coastline: Draft changed" : "Coastline: Required", width);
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
                using (new EditorGUI.DisabledScope(ViewingCoast))
                {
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
                if (ViewingCoast) DrawSidebarText("Conditioned view uses fixed shaded relief. Switch to original for original-map controls.", width);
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
            EditorGUILayout.LabelField("Heightmap imported", EditorStyles.wordWrappedLabel);
            DrawMaskImport();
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
                        "Replace the imported heightmap and its coordinate mapping? This also removes the imported continent mask. The existing sources are retained if import fails.",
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
