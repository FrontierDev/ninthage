using Game.Editor.WorldEditorV2.Data;
using System;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
        private CoastlineProfiles _coastProfiles;
        private Texture2D _coastProfileOverlay;
        private bool _showCoastProfiles;
        private float _coastDeepOceanDepth = 200f;

        private static readonly string[] COAST_KIND_NAMES =
        {
            "Fallback", "Sandy-like", "Rocky", "Steep coast", "Sheltered lowland", "Steep inlet"
        };

        private bool CoastProfileStage => _selectedStage == PipelineStage.Reconstruct && _reconstructionOperation == 0;
        private bool ShowingCoastProfiles => CoastProfileStage && _showCoastProfiles && _coastProfileOverlay != null;

        private void ReleaseCoastProfiles()
        {
            _coastProfiles = null;
            if (_coastProfileOverlay != null) DestroyImmediate(_coastProfileOverlay);
            _coastProfileOverlay = null;
        }

        private static Texture2D CreateCoastProfileOverlay(CoastlineProfiles profiles, CoastlineProfiles.AutomaticPlan plan)
        {
            var source = profiles.Source;
            if (source.Width > SystemInfo.maxTextureSize || source.Depth > SystemInfo.maxTextureSize)
                throw new NotSupportedException("Native coastline overlay exceeds graphics device texture limit.");
            var texture = new Texture2D(source.Width, source.Depth, TextureFormat.RGBA32, false, true)
            {
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };
            try
            {
                texture.SetPixels32(profiles.CreateOverlay(plan));
                texture.Apply(false, true);
                return texture;
            }
            catch
            {
                DestroyImmediate(texture);
                throw;
            }
        }

        private void DrawCoastProfileControls()
        {
            DrawInspectorHeading("Global ocean");
            using (new EditorGUI.DisabledScope(IsBusy || EditorApplication.isPlayingOrWillChangePlaymode))
            {
                EditorGUILayout.LabelField("Ocean surface elevation (m)");
                _coastSea = EditorGUILayout.FloatField(_coastSea);
                EditorGUILayout.LabelField("Open-ocean reference depth (m)");
                _coastDeepOceanDepth = EditorGUILayout.Slider(_coastDeepOceanDepth, 150f, 500f);
                DrawInspectorHeading("Fallback coastal profile");
                EditorGUILayout.LabelField("Used where the original terrain gives insufficient evidence.", EditorStyles.wordWrappedLabel);
                EditorGUILayout.LabelField("Nearshore land freeboard (m)");
                _coastFreeboard = EditorGUILayout.Slider(_coastFreeboard, 0f, 20f);
                EditorGUILayout.LabelField("Land blend width (m)");
                _coastLandWidth = EditorGUILayout.Slider(_coastLandWidth, 64f, 2048f);
                EditorGUILayout.LabelField("Local shelf depth (m)");
                _coastOffshoreDepth = EditorGUILayout.Slider(_coastOffshoreDepth, 0.5f, _coastDeepOceanDepth);
                EditorGUILayout.LabelField("Local shelf width (m)");
                _coastShelfWidth = EditorGUILayout.Slider(_coastShelfWidth, 64f, CoastalProfile.MAX_SHELF_WIDTH);
                EditorGUILayout.LabelField(
                    "Shelf depth at one local width; open-ocean depth at two local widths. Automatic coastal profiles use their own blended widths. Local shelf widths are limited to 256 m.",
                    EditorStyles.wordWrappedMiniLabel);
            }
            DrawInspectorHeading("Automatic coastal character");
            EditorGUILayout.LabelField("Analyses elevation, relief, uphill gradient and shelter. Connected stretches are blended; no manual placement.", EditorStyles.wordWrappedLabel);
            EditorGUILayout.LabelField("Morphology estimates, not actual geology or measured bathymetry.", EditorStyles.wordWrappedMiniLabel);
            if (_coastFields == null) return;
            _showCoastProfiles = EditorGUILayout.ToggleLeft("Show applied character overlay", _showCoastProfiles);
        }

        private void DrawCoastCharacterDiagnostics()
        {
            DrawInspectorHeading("Applied coastal character");
            DrawInspectorMetric("Connected paths", $"{_coastProfiles.ChainCount:N0}");
            for (var i = 0; i < COAST_KIND_NAMES.Length; i++)
            {
                EditorGUILayout.BeginHorizontal();
                try
                {
                    var r = GUILayoutUtility.GetRect(10f, 10f, GUILayout.Width(10f), GUILayout.Height(10f));
                    if (Event.current.type == EventType.Repaint)
                        EditorGUI.DrawRect(r, CoastlineProfiles.KindColour(i));
                    EditorGUILayout.LabelField(COAST_KIND_NAMES[i], EditorStyles.wordWrappedLabel);
                    GUILayout.Label($"{_coastFields.Plan.GetStretchCount(i):N0}", GUILayout.Width(48f));
                }
                finally { EditorGUILayout.EndHorizontal(); }
            }
            EditorGUILayout.LabelField("Counts are contiguous runs of the dominant label; actual parameters are continuous mixtures.", EditorStyles.wordWrappedLabel);
        }
    }
}
