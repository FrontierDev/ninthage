using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
        private static readonly string[] IMPORT_OPERATIONS = { "1. Heightmap", "2. Continent mask", "3. Environmental data" };
        private static readonly string[] RECONSTRUCTION_OPERATIONS =
        {
            "1. Coastline conditioning", "2. Dequantisation", "3. Elevation reconstruction", "4. Resampling", "5. Landform enhancement"
        };
        private static readonly string[] INSPECTOR_TABS = { "Controls", "Diagnostics" };

        private int _importOperation, _reconstructionOperation, _inspectorTab;
        private readonly Vector2[] _inspectorScroll = new Vector2[STAGE_NAMES.Length * 2];
        private bool _showSourceDiagnostics;
        private float _inspectorContentWidth;

        private int InspectorScrollIndex => (int)_selectedStage * 2 + _inspectorTab;

        private void ResetInspectorScroll()
        {
            var index = (int)_selectedStage * 2;
            _inspectorScroll[index] = Vector2.zero;
            _inspectorScroll[index + 1] = Vector2.zero;
        }

        private void DrawInspectorHeading(string label)
        {
            EditorGUILayout.Space(10f);
            EditorGUILayout.LabelField(label, EditorStyles.boldLabel, GUILayout.Width(_inspectorContentWidth));
            var rect = GUILayoutUtility.GetRect(_inspectorContentWidth, 1f, GUILayout.ExpandWidth(false));
            if (Event.current.type == EventType.Repaint)
                EditorGUI.DrawRect(rect, EditorGUIUtility.isProSkin
                    ? new Color(0.33f, 0.33f, 0.33f) : new Color(0.65f, 0.65f, 0.65f));
            EditorGUILayout.Space(5f);
        }

        private void DrawInspectorMetric(string label, string value)
        {
            var width = _inspectorContentWidth;
            if (width < 180f)
            {
                EditorGUILayout.LabelField(label, EditorStyles.wordWrappedMiniLabel, GUILayout.Width(width));
                EditorGUILayout.LabelField(value, EditorStyles.wordWrappedLabel, GUILayout.Width(width));
                EditorGUILayout.Space(3f);
                return;
            }
            const float gap = 8f;
            var labelWidth = (width - gap) * 0.53f;
            var valueWidth = width - gap - labelWidth;
            EditorGUILayout.BeginHorizontal(GUILayout.Width(width), GUILayout.ExpandWidth(false));
            try
            {
                GUILayout.Label(label, EditorStyles.wordWrappedLabel, GUILayout.Width(labelWidth));
                GUILayout.Space(gap);
                GUILayout.Label(value, EditorStyles.wordWrappedLabel, GUILayout.Width(valueWidth));
            }
            finally { EditorGUILayout.EndHorizontal(); }
            EditorGUILayout.Space(2f);
        }

        private void DrawInspectorHeader(float width)
        {
            EditorGUILayout.LabelField($"{System.Array.IndexOf(STAGE_ORDER, _selectedStage) + 1}. {STAGE_NAMES[(int)_selectedStage]}",
                EditorStyles.boldLabel, GUILayout.Width(width));
            EditorGUILayout.LabelField(StageStateText(GetStageState(_selectedStage)), EditorStyles.miniLabel);
            using (new EditorGUI.DisabledScope(IsBusy))
            {
                if (_selectedStage == PipelineStage.Import)
                {
                    var next = EditorGUILayout.Popup(_importOperation, IMPORT_OPERATIONS, GUILayout.Width(width));
                    if (next != _importOperation)
                    {
                        _importOperation = next;
                        ResetInspectorScroll();
                    }
                }
                else if (_selectedStage == PipelineStage.Reconstruct)
                {
                    var next = EditorGUILayout.Popup(_reconstructionOperation, RECONSTRUCTION_OPERATIONS, GUILayout.Width(width));
                    if (next != _reconstructionOperation)
                    {
                        _viewport?.CancelInteraction();
                        _reconstructionOperation = next;
                        ResetInspectorScroll();
                    }
                }
                var previousTab = _inspectorTab;
                _inspectorTab = GUILayout.Toolbar(_inspectorTab, INSPECTOR_TABS, GUILayout.Width(width));
                if (HydrologyStage)
                {
                    if (_inspectorTab != previousTab) ResetInspectorScroll();
                    DrawHydrologyInspectorNavigation(width);
                }
                else if (EnvironmentStage)
                {
                    if (_inspectorTab != previousTab) ResetInspectorScroll();
                    DrawEnvironmentHeader(width);
                }
                else if (GeologyStage)
                {
                    if (_inspectorTab != previousTab) ResetInspectorScroll();
                    DrawGeologyHeader(width);
                }
                else if (ZoneStage)
                {
                    if (_inspectorTab != previousTab) { ResetInspectorScroll(); DisarmZoneTool(); }
                    if (_inspectorTab == 0)
                    {
                        var page = GUILayout.Toolbar(_zonePage, ZONE_PAGES, GUILayout.Width(width));
                        if (page != _zonePage)
                        {
                            _zonePage = page;
                            ResetInspectorScroll();
                            DisarmZoneTool();
                        }
                    }
                }
                else if (TextureStage)
                {
                    if (_inspectorTab != previousTab) ResetInspectorScroll();
                    if (_inspectorTab == 0)
                    {
                        var page = GUILayout.Toolbar(_texturePage, TEXTURE_PAGES, GUILayout.Width(width));
                        if (page != _texturePage)
                        {
                            ReleaseTexturePaint();
                            _texturePage = page;
                            _textureMapPage = page;
                            ResetInspectorScroll();
                            RefreshTextureOverlay();
                        }
                    }
                }
            }
        }

        private void DrawStageInspector(float width)
        {
            EditorGUILayout.BeginVertical(GUILayout.Width(width), GUILayout.ExpandWidth(false), GUILayout.ExpandHeight(true));
            var previous = EditorGUIUtility.labelWidth;
            try
            {
                var gutter = Mathf.Min(SIDEBAR_SCROLL_GUTTER, Mathf.Max(0f, width - 1f));
                var padding = Mathf.Min(SIDEBAR_PADDING, Mathf.Max(0f, (width - gutter - 1f) * 0.5f));
                var headerWidth = Mathf.Max(1f, width - 2f * padding - 4f);
                _inspectorContentWidth = Mathf.Max(1f, width - 2f * padding - gutter - GUI.skin.scrollView.padding.horizontal - 4f);
                EditorGUIUtility.labelWidth = Mathf.Min(130f, _inspectorContentWidth * 0.45f);
                EditorGUILayout.BeginHorizontal(GUILayout.ExpandWidth(false));
                try
                {
                    GUILayout.Space(padding);
                    EditorGUILayout.BeginVertical(GUILayout.Width(headerWidth), GUILayout.ExpandWidth(false));
                    try
                    {
                        GUILayout.Space(padding);
                        DrawInspectorHeader(headerWidth);
                        GUILayout.Space(6f);
                    }
                    finally { EditorGUILayout.EndVertical(); }
                    GUILayout.Space(padding);
                }
                finally { EditorGUILayout.EndHorizontal(); }

                var index = InspectorScrollIndex;
                var scroll = _inspectorScroll[index];
                scroll.x = 0f;
                scroll = EditorGUILayout.BeginScrollView(scroll, false, false, GUIStyle.none, GUI.skin.verticalScrollbar,
                    GUI.skin.scrollView, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
                try
                {
                    scroll.x = 0f;
                    _inspectorScroll[index] = scroll;
                    EditorGUILayout.BeginHorizontal(GUILayout.ExpandWidth(false));
                    try
                    {
                        GUILayout.Space(padding);
                        EditorGUILayout.BeginVertical(GUILayout.Width(_inspectorContentWidth), GUILayout.ExpandWidth(false));
                        try
                        {
                            DrawInspectorBody();
                            GUILayout.Space(padding);
                        }
                        finally { EditorGUILayout.EndVertical(); }
                        GUILayout.Space(padding);
                    }
                    finally { EditorGUILayout.EndHorizontal(); }
                }
                finally { EditorGUILayout.EndScrollView(); }
            }
            finally
            {
                EditorGUIUtility.labelWidth = previous;
                EditorGUILayout.EndVertical();
            }
        }

        private void DrawInspectorBody()
        {
            if (!string.IsNullOrEmpty(_error)) EditorGUILayout.HelpBox(_error, MessageType.Error);
            var stageError = _selectedStage switch
            {
                PipelineStage.Import => EnvironmentStage ? null : _maskError,
                PipelineStage.Align => _alignmentError,
                PipelineStage.Reconstruct => LandformStage ? _landformError : ResamplingStage ? _resamplingError
                    : ElevationStage ? _reconstructionError
                    : DequantisationStage ? _dequantisationError : _coastError,
                PipelineStage.TerrainFeatures => _featureError,
                PipelineStage.Hydrology => _hydrologyError,
                PipelineStage.Refinement => _refinementError,
                PipelineStage.Erosion => _edenError,
                PipelineStage.Geology => _geologyError,
                PipelineStage.Zones => _zoneError,
                PipelineStage.Texturing => _textureError,
                _ => null
            };
            if (!string.IsNullOrEmpty(stageError)) EditorGUILayout.HelpBox(stageError, MessageType.Error);
            if (_selectedStage == PipelineStage.Reconstruct && _coastFields != null && !CoastCurrent)
                EditorGUILayout.HelpBox("Parameters changed. The previous applied coastline result is retained until Apply.", MessageType.Warning);
            if (DequantisationStage && _dequantisedFields != null && !DequantisationCurrent)
                EditorGUILayout.HelpBox("Dequantisation draft changed. Previous applied result retained until Apply.", MessageType.Warning);
            if (ElevationStage && _dequantisedFields != null && !DequantisationCurrent)
                EditorGUILayout.HelpBox("Dequantisation draft changed. Reapply operation 2 before reconstructing elevation.", MessageType.Warning);
            if (ElevationStage && _reconstructedFields != null && !ElevationCurrent)
                EditorGUILayout.HelpBox("Elevation reconstruction draft changed. Previous applied result retained until Apply.", MessageType.Warning);
            if (ResamplingStage && _reconstructedFields != null && !ElevationCurrent)
                EditorGUILayout.HelpBox("Elevation reconstruction draft changed. Reapply operation 3 before resampling.", MessageType.Warning);
            if (LandformStage && _landformFields != null && !LandformCurrent)
                EditorGUILayout.HelpBox("Landform draft changed. Previous applied result retained until Apply.", MessageType.Warning);
            if (ResamplingStage && _resampledFields != null && !ResamplingCurrent)
                EditorGUILayout.HelpBox("Resampling draft changed. Previous applied result retained until Apply.", MessageType.Warning);

            if (EnvironmentStage)
            {
                if (_inspectorTab == 0) DrawEnvironmentControls();
                else DrawEnvironmentDiagnostics();
                return;
            }

            if (_inspectorTab == 0)
            {
                if (!HydrologyStage)
                    EditorGUILayout.LabelField(STAGE_DESCRIPTIONS[(int)_selectedStage], EditorStyles.wordWrappedLabel);
                switch (_selectedStage)
                {
                    case PipelineStage.Import: DrawImportControls(); break;
                    case PipelineStage.Align: DrawAlignmentControls(); break;
                    case PipelineStage.Reconstruct: DrawReconstructionControls(); break;
                    case PipelineStage.TerrainFeatures: DrawTerrainFeatureControls(); break;
                    case PipelineStage.Hydrology: DrawHydrologyControls(); break;
                    case PipelineStage.Refinement: DrawRefinementControls(); break;
                    case PipelineStage.Erosion: DrawEdenControls(); break;
                    case PipelineStage.Geology: DrawGeologyControls(); break;
                    case PipelineStage.Zones: DrawZoneControls(); break;
                    case PipelineStage.Texturing: DrawTextureControls(); break;
                    case PipelineStage.Final: DrawExportControls(); break;
                    default:
                        EditorGUILayout.HelpBox(GetStageState(_selectedStage) == StageState.Locked
                            ? "Complete the preceding stages first." : "This stage has not been implemented.", MessageType.Info);
                        break;
                }
                return;
            }

            switch (_selectedStage)
            {
                case PipelineStage.Import:
                    DrawInspectorHeading("Source diagnostics");
                    DrawSourceDiagnostics();
                    return;
                case PipelineStage.Align: DrawAlignmentDiagnostics(); break;
                case PipelineStage.Reconstruct: DrawReconstructionDiagnostics(); break;
                case PipelineStage.TerrainFeatures: DrawTerrainFeatureDiagnostics(); break;
                case PipelineStage.Hydrology: DrawHydrologyDiagnostics(); return;
                case PipelineStage.Refinement: DrawRefinementDiagnostics(); return;
                case PipelineStage.Erosion: DrawEdenDiagnostics(); return;
                case PipelineStage.Geology: DrawGeologyDiagnostics(); return;
                case PipelineStage.Zones: DrawZoneDiagnostics(); return;
                case PipelineStage.Texturing: DrawTextureDiagnostics(); return;
                case PipelineStage.Final: DrawExportDiagnostics(); return;
                default:
                    EditorGUILayout.HelpBox("No result for this stage.", MessageType.Info);
                    break;
            }
            EditorGUILayout.Space(12f);
            _showSourceDiagnostics = EditorGUILayout.Foldout(_showSourceDiagnostics, "Source diagnostics", true);
            if (_showSourceDiagnostics) DrawSourceDiagnostics();
        }
    }
}
