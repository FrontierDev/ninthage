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
    public sealed partial class WorldEditorV2Window : EditorWindow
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
        private Vector2 _leftScroll;
        private bool IsBusy => _importPending || _previewBuildPending || _maskImportPending
            || _alignmentPending || _coastPending || _dequantisationPending || _reconstructionPending
            || _resamplingPending || _landformPending || _featureInspectionPending || _hydrologyPending || _inventoryPending || _treatmentPending || _conditioningPending || _environmentPending || _runoffPending || _valleysPending || _morphologyPending || _refinementPending || _edenPending || _geologyPending;
        private AlignedHeightfields _alignedFields;
        private CoastlineConditionedFields _coastFields;
        private Texture2D _coastPreview;
        private Texture2D[] _coastGeologyViews;
        private int _coastGeologyView;
        private bool _coastPending, _showCoastPreview = true;
        private float _coastSea, _coastFreeboard = 1f, _coastLandWidth = 256f,
            _coastOffshoreDepth = 50f, _coastShelfWidth = CoastalProfile.MAX_SHELF_WIDTH;
        private string _coastError;
        private CoastlineConditionedFields.Settings CoastDraft => new(_coastSea, _coastFreeboard,
            _coastLandWidth, _coastOffshoreDepth, _coastShelfWidth, _coastDeepOceanDepth);
        private bool CoastCurrent => _coastFields != null && _coastFields.Applied.Equals(CoastDraft)
            && _appliedPreferenceVersion == (_coastPreferences?.Version ?? 0);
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

        private enum PipelineStage { Import = 0, Align = 1, Reconstruct = 2, TerrainFeatures = 3, Hydrology = 4, Erosion = 5, Refinement = 6, Final = 7, Geology = 8, Zones = 9, Texturing = 10 }
        private enum StageState { Required, Ready, Complete, Locked, NotImplemented }
        private static readonly PipelineStage[] STAGE_ORDER = { PipelineStage.Import, PipelineStage.Geology, PipelineStage.Align, PipelineStage.Reconstruct,
            PipelineStage.Hydrology, PipelineStage.Refinement, PipelineStage.Erosion, PipelineStage.Zones, PipelineStage.Texturing, PipelineStage.Final };

        private static readonly string[] STAGE_NAMES =
        {
            "Import", "Align fields", "Reconstruct", "Terrain features", "Hydrology", "Multiscale erosion", "Geometric refinement", "Final heightfield", "Geology", "Zones", "Texturing"
        };
        private static readonly string[] STAGE_DESCRIPTIONS =
        {
            "Import the elevation raster and binary continent mask.",
            "Represent both sources on a common physical sample grid.",
            "Condition coastlines, remove source artefacts and reconstruct elevation at appropriate scales.",
            "Author persistent geographical feature geometry without modifying terrain.",
            "Establish drainage directions, accumulated flow and major valleys.",
            "Apply geology- and climate-dependent multiscale EDEN erosion to the refined world.",
            "Apply bounded geometric refinement to the complete native terrace reconstruction.",
            "Inspect and approve the resulting heightfield, including eventual player-scale 3D preview.",
            "Generate and save subsurface geological provinces from the imported elevation raster before coastline conditioning.",
            "Author gameplay zones and subzones, with music and environment profile IDs, on a painted raster saved independently of erosion.",
            "Assign terrain layers (albedo, normal and mask maps) to geology and biome regions. Authoring only; terrain is not painted yet."
        };
        [SerializeField] private PipelineStage _selectedStage;
        private bool ImportComplete => _provider != null && _mask != null;
        private bool AlignmentComplete => _alignedFields != null;

        private StageState GetStageState(PipelineStage stage)
        {
            switch (stage)
            {
                case PipelineStage.Import: return ImportComplete ? StageState.Complete : StageState.Required;
                case PipelineStage.Align: return !GeologySaved ? StageState.Locked
                    : AlignmentComplete ? StageState.Complete : StageState.Ready;
                case PipelineStage.Reconstruct: return !AlignmentComplete || !GeologySaved ? StageState.Locked
                    : LandformCurrent ? StageState.Complete : StageState.Ready;
                case PipelineStage.TerrainFeatures: return !LandformCurrent ? StageState.Locked
                    : _featureDocument != null ? StageState.Complete : StageState.Ready;
                case PipelineStage.Hydrology: return !LandformCurrent ? StageState.Locked
                    : HydrologyCurrent ? StageState.Complete : StageState.Ready;
                case PipelineStage.Refinement: return RefinementCurrent ? StageState.Complete : RefinementParentKey != null ? StageState.Ready : StageState.Locked;
                case PipelineStage.Geology: return !ImportComplete ? StageState.Locked : GeologySaved ? StageState.Complete : StageState.Ready;
                case PipelineStage.Erosion: return EdenCurrent ? StageState.Complete : EdenParentKey != null ? StageState.Ready : StageState.Locked;
                case PipelineStage.Zones: return !EdenCurrent ? StageState.Locked : _zoneBlocked ? StageState.Required
                    : _zoneDocument == null ? StageState.Locked
                    : _zoneSaved && _zoneDocument.Zones.Count > 0 ? StageState.Complete : StageState.Ready;
                case PipelineStage.Final: return EdenCurrent ? StageState.Ready : StageState.Locked;
                case PipelineStage.Texturing: return !GeologySaved || !EnvironmentSaved || !EdenCurrent ? StageState.Locked
                    : _textureBlocked ? StageState.Required
                    : _textureDocument == null ? StageState.Locked
                    : _textureSaved && !TextureDirty && (_textureDocument.RockSlots.Count > 0 || _textureDocument.BiomeSlots.Count > 0 || _textureDocument.Regions != null) ? StageState.Complete : StageState.Ready;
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
            DisarmZoneTool();
            _viewport?.CancelInteraction();
            _profilePlacement = 0;
            CancelFeatureDraft();
            _selectedStage = stage;
            _inspectorTab = 0;
            ResetInspectorScroll();
            Repaint();
        }

        private void DrawPipelineProgress()
        {
            var columns = position.width >= 1050f ? 8 : position.width >= 720f ? 4 : position.width >= 450f ? 3 : 2;
            var width = Mathf.Max(1f, (position.width - 16f - (columns - 1) * 4f) / columns);
            using (new EditorGUI.DisabledScope(IsBusy))
            {
                for (var start = 0; start < STAGE_ORDER.Length; start += columns)
                {
                    EditorGUILayout.BeginHorizontal();
                    try
                    {
                        GUILayout.Space(8f);
                        for (var i = start; i < Mathf.Min(start + columns, STAGE_ORDER.Length); i++)
                        {
                            var stage = STAGE_ORDER[i];
                            var state = GetStageState(stage);
                            var style = new GUIStyle(GUI.skin.button)
                            {
                                wordWrap = true, alignment = TextAnchor.MiddleCenter, fontSize = 11
                            };
                            var selected = _selectedStage == stage;
                            var label = new GUIContent($"{i + 1}. {STAGE_NAMES[(int)stage]}\n{StageStateText(state)}", STAGE_DESCRIPTIONS[(int)stage]);
                            if (GUILayout.Toggle(selected, label, style, GUILayout.Width(width), GUILayout.Height(44f)) && !selected)
                                SelectStage(stage);
                            if (i + 1 < Mathf.Min(start + columns, STAGE_ORDER.Length)) GUILayout.Space(4f);
                        }
                        GUILayout.FlexibleSpace();
                    }
                    finally { EditorGUILayout.EndHorizontal(); }
                }
            }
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
            EditorApplication.playModeStateChanged += ErosionPlayModeChanged;
            if ((int)_selectedStage < 0 || (int)_selectedStage >= STAGE_NAMES.Length)
                _selectedStage = PipelineStage.Import;
            if (_selectedStage == PipelineStage.TerrainFeatures)
                _selectedStage = PipelineStage.Zones;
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
            CancelEden("Window closed"); ClearEdenGate();
            _geologyPending = false;
            _zoneTool = ZoneTool.None;
            EditorApplication.playModeStateChanged -= ErosionPlayModeChanged;
            _refinementPending = false;
            _importPending = false;
            _maskImportPending = false;
            _alignmentPending = false;
            _coastPending = false;
            _dequantisationPending = false;
            _reconstructionPending = false;
            _resamplingPending = false;
            _landformPending = false;
            _featureInspectionPending = false;
            _hydrologyPending = false;
            _inventoryPending = false;
            _treatmentPending = false;
            _conditioningPending = false;
            _environmentPending = false;
            _runoffPending = false;
            _valleysPending = false;
            _morphologyPending = false;
            _previewBuildPending = false;
            _previewBuildToken++;
            _actionToken++;
            ReleaseWorld();
        }

        private void ReleaseWorld()
        {
            SaveCheckpointView();
            ReleaseGeology();
            ReleaseZones();
            ReleaseTextures();
            ReleaseEnvironment();
            ReleaseTerrainFeatures();
            ReleaseMask();
            _viewport?.CancelInteraction();
            _preview?.Dispose();
            _preview = null;
            _provider?.Dispose();
            _provider = null;
            _viewport = null;
            ClosePipelineCheckpoints();
        }

        private void OpenWorld()
        {
            _sourceExists = Directory.Exists(WorldAuthoringDefinition.DATA_PATH);
            ReleaseWorld();
            var timer = System.Diagnostics.Stopwatch.StartNew();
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
                OpenTerrainFeatures();
                _needsFrame = true;
                OpenEnvironment();
                OpenGeology();
                OpenZones();
                OpenTextures();
                QueueGeology(BuildSavedGeologyViews);
                var checkpointStart = timer.ElapsedMilliseconds;
                OpenPipelineCheckpoints();
                Debug.Log($"World Editor V2 open: {checkpointStart} ms documents, {timer.ElapsedMilliseconds - checkpointStart} ms checkpoints.");
            }
            catch (Exception exception) { _error = exception.Message; }
        }

        private void ReleaseCoastline()
        {
            ReleaseDequantisation();
            _coastFields = null;
            _coastError = null;
            if (_coastPreview != null) DestroyImmediate(_coastPreview);
            _coastPreview = null;
            if (_coastGeologyViews != null)
                foreach (var texture in _coastGeologyViews)
                    if (texture != null) DestroyImmediate(texture);
            _coastGeologyViews = null;
            _coastGeologyView = 0;
        }

        // Bounded, display-only shaded relief. Unlike the original heightmap shader,
        // water colour comes solely from the classified mask, not a height threshold.
        private static Texture2D CreateCoastPreview(CoastlineConditionedFields result,
            DequantisedHeightfields reconstructed = null, ReconstructedHeightfields smoothBase = null,
            GeologyField geology = null, int geologyView = 0)
        {
            var source = result.Source;
            float Elevation(int x, int z) => smoothBase != null ? smoothBase.GetElevation(x, z)
                : reconstructed != null ? reconstructed.GetElevation(x, z) : result.GetElevation(x, z);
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
                    var y = Elevation(sx, sz);
                    Color color;
                    if (type == CoastlineConditionedFields.OCEAN)
                    {
                        if (geologyView == 0)
                            color = Color.Lerp(oceanNear, oceanDeep, Mathf.Clamp01((result.Applied.Sea - y) / result.PreviewDepth));
                        else
                        {
                            var worldX = source.MinX + sx * source.SpacingX;
                            var worldZ = source.MinZ + sz * source.SpacingZ;
                            if (!geology.TrySampleAt(worldX, y, worldZ, out var rock))
                                throw new InvalidDataException("Seabed geology diagnostic sample unavailable.");
                            color = geologyView == 1
                                ? (Color)GeologyPreview.RockColour(geology.Document.GetRock(rock.RockID))
                                : Color.Lerp(new Color(.17f, .31f, .57f), new Color(.86f, .38f, .19f),
                                    (float)Math.Clamp(rock.Material.Competence, 0d, 1d));
                        }
                    }
                    else if (type == CoastlineConditionedFields.INLAND_WATER)
                    {
                        if (geologyView == 0)
                        {
                            var level = result.GetLakeSurfaceLevel(sx, sz);
                            color = Color.Lerp(lake, new Color(.13f, .31f, .48f), Mathf.Clamp01((level - y) / 100f));
                        }
                        else
                        {
                            var worldX = source.MinX + sx * source.SpacingX;
                            var worldZ = source.MinZ + sz * source.SpacingZ;
                            if (!geology.TrySampleAt(worldX, y, worldZ, out var rock))
                                throw new InvalidDataException("Lakebed geology diagnostic sample unavailable.");
                            color = geologyView == 1
                                ? (Color)GeologyPreview.RockColour(geology.Document.GetRock(rock.RockID))
                                : Color.Lerp(new Color(.17f, .31f, .57f), new Color(.86f, .38f, .19f),
                                    (float)Math.Clamp(rock.Material.Competence, 0d, 1d));
                        }
                    }
                    else
                    {
                        var l = Math.Max(0, sx - 1);
                        var r = Math.Min(source.Width - 1, sx + 1);
                        var b = Math.Max(0, sz - 1);
                        var t = Math.Min(source.Depth - 1, sz + 1);
                        // Do not introduce a false dark fringe by shading land against the
                        // invented ocean bed or unresolved inland-water elevations.
                        var hl = result.GetWaterClass(l, sz) == CoastlineConditionedFields.LAND ? Elevation(l, sz) : y;
                        var hr = result.GetWaterClass(r, sz) == CoastlineConditionedFields.LAND ? Elevation(r, sz) : y;
                        var hb = result.GetWaterClass(sx, b) == CoastlineConditionedFields.LAND ? Elevation(sx, b) : y;
                        var ht = result.GetWaterClass(sx, t) == CoastlineConditionedFields.LAND ? Elevation(sx, t) : y;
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
            if (IsBusy || !AlignmentComplete || !GeologySaved || CoastCurrent || EditorApplication.isPlayingOrWillChangePlaymode) return;
            var source = _alignedFields;
            var rockDocument = _geologyApplied;
            var geologyHash = _geologyHash;
            var draft = CoastDraft;
            var preferences = _coastPreferences;
            var preferenceVersion = preferences?.Version ?? 0;
            var token = ++_actionToken;
            _coastPending = true;
            EditorApplication.delayCall += () =>
            {
                if (this == null || token != _actionToken) return;
                Texture2D preview = null, overlay = null;
                Texture2D[] geologyViews = null;
                try
                {
                    if (!_coastPending || !GeologySaved || _alignedFields != source || _coastPreferences != preferences
                        || (preferences?.Version ?? 0) != preferenceVersion || EditorApplication.isPlayingOrWillChangePlaymode
                        || !ReferenceEquals(rockDocument, _geologyApplied)
                        || !string.Equals(geologyHash, _geologyHash, StringComparison.Ordinal)) return;
                    var profiles = _coastProfiles ?? CoastlineProfiles.Build(source);
                    var geology = new GeologyField(rockDocument);
                    var result = CoastlineConditionedFields.Build(source, draft, profiles, geology, preferences);
                    preview = CreateCoastPreview(result);
                    geologyViews = new Texture2D[2];
                    geologyViews[0] = CreateCoastPreview(result, geology: geology, geologyView: 1);
                    geologyViews[1] = CreateCoastPreview(result, geology: geology, geologyView: 2);
                    overlay = CreateCoastProfileOverlay(profiles, result.Plan);
                    Checkpoints.Save(WorldPipelineCheckpoints.COAST, writer =>
                    {
                        writer.Write(geologyHash);
                        profiles.WriteCheckpoint(writer); CoastalPreferenceField.WriteCheckpoint(preferences, writer);
                        result.WriteCheckpoint(writer);
                    });
                    ReleaseCoastline();
                    _coastGeologyViews = geologyViews;
                    geologyViews = null;
                    if (_coastProfileOverlay != null) DestroyImmediate(_coastProfileOverlay);
                    _coastProfiles = profiles;
                    _coastFields = result;
                    _coastPreview = preview;
                    _coastProfileOverlay = overlay;
                    _appliedPreferenceVersion = preferenceVersion;
                    preview = overlay = null;
                    _showCoastPreview = true;
                    _showCoastProfiles = false;
                    CheckpointPublished();
                }
                catch (Exception exception) { _coastError = exception.Message; }
                finally
                {
                    if (preview != null) DestroyImmediate(preview);
                    if (overlay != null) DestroyImmediate(overlay);
                    if (geologyViews != null)
                        foreach (var texture in geologyViews)
                            if (texture != null) DestroyImmediate(texture);
                    _coastPending = false;
                    Repaint();
                }
            };
        }

        private void ReleaseAlignedFields()
        {
            ReleaseCoastProfiles();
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
            if (IsBusy || !ImportComplete || !GeologySaved || AlignmentComplete || EditorApplication.isPlayingOrWillChangePlaymode) return;
            var source = _provider;
            var mask = _mask;
            var token = ++_actionToken;
            _alignmentPending = true;
            EditorApplication.delayCall += () =>
            {
                if (this == null || token != _actionToken) return;
                try
                {
                    if (!_alignmentPending || !GeologySaved || _provider != source || _mask != mask || EditorApplication.isPlayingOrWillChangePlaymode) return;
                    var fields = AlignedHeightfields.Build(source, mask);
                    var overlay = CreateAlignedMaskOverlay(fields);
                    try { Checkpoints.Save(WorldPipelineCheckpoints.ALIGN, fields.WriteCheckpoint); }
                    catch { DestroyImmediate(overlay); throw; }
                    ReleaseAlignedFields();
                    _alignedFields = fields;
                    _alignedMaskOverlay = overlay;
                    CheckpointPublished();
                }
                catch (Exception exception) { _alignmentError = exception.Message; }
                finally
                {
                    _alignmentPending = false;
                    Repaint();
                }
            };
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
                    SaveCheckpointView();
                    ContinentMaskSource.Import(texture, flip, replace);
                    OpenMask();
                    OpenPipelineCheckpoints();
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
            SyncZoneUnsaved();
            DrawShellHeader();
            if (!CoastProfileStage && !ZoneStage || IsBusy || EditorApplication.isPlayingOrWillChangePlaymode) _viewport?.CancelBrush();
            if (TerrainFeatureStage && (_featureDocument == null || !LandformCurrent
                || EditorApplication.isPlayingOrWillChangePlaymode)
                && (_featureEditing || _featureTool != FeatureTool.Select))
                CancelFeatureDraft();
            if (!TerrainFeatureStage || EditorApplication.isPlayingOrWillChangePlaymode)
                _profilePlacement = 0;
            var width = position.width;
            var compact = width < 900f;
            var collapsed = width < 760f;
            var stacked = width < 560f;
            var inspectorWidth = stacked ? Mathf.Max(1f, width - 8f)
                : (TerrainFeatureStage || HydrologyStage || EnvironmentStage || RefinementStage || ErosionStage || GeologyStage || ZoneStage || TextureStage) ? (compact ? 300f : 380f)
                : compact ? 280f : 320f;
            if (collapsed)
            {
                _showCompactMapControls = EditorGUILayout.Foldout(_showCompactMapControls, "Map controls", true);
                if (_showCompactMapControls) DrawLeftSidebar(Mathf.Max(1f, width - 8f), true);
            }
            if (stacked)
            {
                var columns = position.width >= 1050f ? 8 : position.width >= 720f ? 4 : position.width >= 450f ? 3 : 2;
                var available = Mathf.Max(2f, position.height - 95f - Mathf.CeilToInt((float)STAGE_ORDER.Length / columns) * 48f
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
                try
                {
                    if (_viewport.Draw(rect, _showHeightmap, _seaLevel, _contourInterval, _hillshade,
                        HydrologyStage && ShowingMorphology ? MorphologyOverlay
                            : HydrologyStage && ShowingValleys ? ValleyOverlay
                            : _selectedStage == PipelineStage.Align && _showAlignedMask ? _alignedMaskOverlay : null,
                        GeologyStage ? GeologyMapPreview : FinalStage ? EdenMapPreview : TextureStage ? ZoneBasePreview : ZoneStage ? ZoneBasePreview : ErosionStage ? EdenMapPreview
                            : RefinementStage ? RefinementMapPreview
                            : EnvironmentStage ? EnvironmentMapPreview
                            : HydrologyStage ? HydrologyMapPreview
                            : TerrainFeatureStage ? TerrainFeatureMapPreview
                            : LandformStage ? LandformMapPreview
                            : ResamplingStage ? ResamplingMapPreview
                            : ElevationStage ? ElevationMapPreview
                            : DequantisationStage ? DequantisationMapPreview : ViewingCoast
                                ? (_coastGeologyView > 0 && _coastGeologyViews != null
                                    ? _coastGeologyViews[_coastGeologyView - 1] : _coastPreview)
                                : null,
                        HydrologyStage && ShowingMorphology && _showMorphologyAxes && ValleysCurrent ? _valleyOverlay
                            : ShowingCoastProfiles && !_paintPreferences ? _coastProfileOverlay : null,
                        CoastProfileStage && (_paintPreferences || _showPreferences) ? _preferenceOverlay
                        : ZoneStage && _showZones ? _zoneOverlay : TextureStage && _showTextureOverlay ? _textureOverlay : null,
                        ZoneStage ? (ZonePaintReady ? (Action<double, double>)PaintZone : null)
                        : CoastProfileStage && _paintPreferences && !IsBusy && !EditorApplication.isPlayingOrWillChangePlaymode
                            ? (Action<double, double>)PaintCoastalPreference : null,
                        ZoneStage ? _zoneBrushRadius : _preferenceRadius,
                        FinalStage ? (ExportClickReady ? (Action<double, double, double>)ExportMapClick : null)
                            : TextureStage ? (TextureClickReady ? (Action<double, double, double>)TextureMapClick : null)
                            : ZoneStage && !ZonePaintTool ? (Action<double, double, double>)ZoneMapClick
                            : GeologyStage && (_showGeologyStructure ? StructureCurrent : GeologyPreviewCurrent) && !IsBusy && !EditorApplication.isPlayingOrWillChangePlaymode && _inspectorTab == 0
                            ? (Action<double, double, double>)GeologyClick
                            : ErosionStage && EdenParentKey != null && !IsBusy && !EditorApplication.isPlayingOrWillChangePlaymode && _inspectorTab == 0
                            ? (Action<double, double, double>)EdenClick
                            : EnvironmentStage && _environmentDraft != null && _environmentViews != null && !IsBusy && _inspectorTab == 0
                            ? (Action<double, double, double>)EnvironmentClick
                            : CanInspectHydrology && _inspectorTab == 0
                            ? (Action<double, double, double>)HydrologyClick
                            : CanInspectFeatureResult && _profilePlacement != 0 && _inspectorTab == 0
                                ? (Action<double, double, double>)FeatureProfileClick
                                : CanEditTerrainFeatures && _showTerrainFeatures && _inspectorTab == 0
                                    ? (Action<double, double, double>)FeatureMapClick : null,
                        FinalStage ? (Action<Func<double, double, Vector2>>)DrawExportOverlay
                            : TextureStage ? (Action<Func<double, double, Vector2>>)DrawTextureOverlay
                            : ZoneStage ? (Action<Func<double, double, Vector2>>)DrawZoneOverlay
                            : GeologyStage ? (Action<Func<double, double, Vector2>>)DrawGeologyOverlay
                            : EnvironmentStage ? (Action<Func<double, double, Vector2>>)DrawEnvironmentOverlay
                            : HydrologyStage ? (Action<Func<double, double, Vector2>>)DrawHydrologyOverlay
                            : TerrainFeatureStage
                                ? (Action<Func<double, double, Vector2>>)DrawFeatureInspectionOverlay : null,
                        ShowingRunoffMap || ShowingValleys || ShowingMorphology || GeologyStage || ZoneStage || TextureStage ? null : InventoryRegionalPreview, _inventoryRegionBounds)) Repaint();
                }
                catch (Exception exception) { _error = exception.Message; }
            }
        }

        private void DrawShellHeader()
        {
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            GUILayout.FlexibleSpace();
            using (new EditorGUI.DisabledScope(IsBusy))
                if (GUILayout.Button("World Management", EditorStyles.toolbarDropDown)) ShowWorldManagement();
            EditorGUILayout.EndHorizontal();
            if (_alignmentPending) EditorGUILayout.LabelField("Alignment in progress.", EditorStyles.miniLabel);
            else if (_coastPending) EditorGUILayout.LabelField("Coastline preparation in progress.", EditorStyles.miniLabel);
            if (!string.IsNullOrEmpty(_checkpointStatus))
                EditorGUILayout.LabelField(_checkpointStatus, EditorStyles.wordWrappedMiniLabel);

            DrawPipelineProgress();
        }

        private void ShowWorldManagement()
        {
            var menu = new GenericMenu();
            if (_provider == null && !_sourceExists) menu.AddDisabledItem(new GUIContent("Replace world source..."));
            else menu.AddItem(new GUIContent("Replace world source..."), false, () => { if (IsBusy) return; SelectStage(PipelineStage.Import); _importOperation = 0; _inspectorTab = 0; ResetInspectorScroll(); _showReplacement = true; Repaint(); });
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
            {
                DrawSidebarMarker(CoastCurrent ? complete : needed,
                    CoastCurrent ? "Coastline: Applied" : _coastFields != null ? "Coastline: Draft changed" : "Coastline: Required", width);
                DrawSidebarMarker(DequantisationCurrent ? complete : needed,
                    DequantisationCurrent ? "Dequantisation: Applied" : _dequantisedFields != null
                        ? "Dequantisation: Draft changed" : "Dequantisation: Required", width);
                DrawSidebarMarker(ElevationCurrent ? complete : needed,
                    ElevationCurrent ? "Elevation reconstruction: Applied" : _reconstructedFields != null
                        ? "Elevation reconstruction: Draft changed" : "Elevation reconstruction: Required", width);
                DrawSidebarMarker(ResamplingCurrent ? complete : needed,
                    ResamplingCurrent ? "Resampling: Applied" : _resampledFields != null
                        ? "Resampling: Draft changed" : "Resampling: Required", width);
                DrawSidebarMarker(LandformCurrent ? complete : needed,
                    LandformCurrent ? "Landforms: Applied" : _landformFields != null
                        ? "Landforms: Draft changed" : "Landforms: Required", width);
            }
            if (_zoneDocument != null && EdenCurrent)
                DrawSidebarMarker(_zoneSaved && !ZoneDirty ? complete : needed,
                    _zoneDocument.Zones.Count == 0 ? "Zones: None authored" : ZoneDirty ? "Zones: Unsaved changes"
                    : _zoneSaved ? "Zones: Saved" : "Zones: Not saved", width);
            if (_textureDocument != null && GeologySaved && EnvironmentSaved && EdenCurrent)
                DrawSidebarMarker(_textureSaved && !TextureDirty ? complete : needed,
                    TextureDirty ? "Textures: Unsaved changes" : _textureSaved ? "Textures: Saved" : "Textures: Not saved", width);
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
                using (new EditorGUI.DisabledScope(ViewingDerivedMap || LandformStage && LandformMapPreview != null))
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
                if (ViewingDerivedMap || LandformStage && LandformMapPreview != null)
                    DrawSidebarText(DequantisationStage || ElevationStage || ResamplingStage || LandformStage || TerrainFeatureStage || HydrologyStage
                        ? "Derived view uses fixed shading or diagnostic colours."
                        : "Conditioned view uses fixed shaded relief. Switch to original for original-map controls.", width);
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

    }
}
