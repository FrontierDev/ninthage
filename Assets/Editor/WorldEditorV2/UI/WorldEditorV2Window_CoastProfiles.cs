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
        private CoastalPreferenceField _coastPreferences;
        private Texture2D _preferenceOverlay;
        private Color32[] _preferencePixels;
        private bool _paintPreferences, _erasePreferences, _showPreferences = true;
        private int _preferenceKind = 1, _appliedPreferenceVersion;
        private float _preferenceRadius = 2000f, _preferenceStrength = 0.75f;

        private static readonly string[] COAST_KIND_NAMES =
        {
            "Fallback", "Sandy-like", "Rocky", "Steep coast", "Sheltered lowland", "Steep inlet"
        };

        private bool CoastProfileStage => _selectedStage == PipelineStage.Reconstruct && _reconstructionOperation == 0;
        private bool ShowingCoastProfiles => CoastProfileStage && _showCoastProfiles && _coastProfileOverlay != null;

        private void ReleaseCoastProfiles()
        {
            _coastPreferences = null;
            _appliedPreferenceVersion = 0;
            _paintPreferences = false;
            _preferencePixels = null;
            if (_preferenceOverlay != null) DestroyImmediate(_preferenceOverlay);
            _preferenceOverlay = null;
            _coastProfiles = null;
            if (_coastProfileOverlay != null) DestroyImmediate(_coastProfileOverlay);
            _coastProfileOverlay = null;
        }

        private void PaintCoastalPreference(double x, double z)
        {
            if (!CoastProfileStage || !_paintPreferences || IsBusy || EditorApplication.isPlayingOrWillChangePlaymode) return;
            try
            {
                if (_alignedFields.Width > SystemInfo.maxTextureSize || _alignedFields.Depth > SystemInfo.maxTextureSize)
                    throw new NotSupportedException("Native preference overlay exceeds graphics device texture limit.");
                var field = _coastPreferences ?? new CoastalPreferenceField(_alignedFields);
                if (!field.Paint(x, z, _preferenceRadius, _preferenceStrength, _preferenceKind, _erasePreferences)) return;
                _coastPreferences = field;
                UpdatePreferenceOverlay(x, z, _preferenceRadius);
                Repaint();
            }
            catch (Exception exception) { _coastError = exception.Message; }
        }

        private void UpdatePreferenceOverlay(double x = double.NaN, double z = double.NaN, float radius = 0f)
        {
            var source = _alignedFields;
            if (_preferenceOverlay == null)
            {
                _preferencePixels = new Color32[checked(source.Width * source.Depth)];
                _preferenceOverlay = new Texture2D(source.Width, source.Depth, TextureFormat.RGBA32, false, true)
                { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                _preferenceOverlay.SetPixels32(_preferencePixels);
            }
            var x0 = double.IsNaN(x) ? 0 : (int)Math.Clamp(Math.Floor((x - source.MinX - radius) / source.SpacingX), 0d, source.Width - 1d);
            var x1 = double.IsNaN(x) ? source.Width - 1 : (int)Math.Clamp(Math.Ceiling((x - source.MinX + radius) / source.SpacingX), 0d, source.Width - 1d);
            var z0 = double.IsNaN(z) ? 0 : (int)Math.Clamp(Math.Floor((z - source.MinZ - radius) / source.SpacingZ), 0d, source.Depth - 1d);
            var z1 = double.IsNaN(z) ? source.Depth - 1 : (int)Math.Clamp(Math.Ceiling((z - source.MinZ + radius) / source.SpacingZ), 0d, source.Depth - 1d);
            var width = x1 - x0 + 1; var depth = z1 - z0 + 1;
            if (_preferencePixels.Length != width * depth) _preferencePixels = new Color32[width * depth];
            for (var iz = z0; iz <= z1; iz++)
                for (var ix = x0; ix <= x1; ix++)
                {
                    var wx = source.MinX + ix * source.SpacingX; var wz = source.MinZ + iz * source.SpacingZ;
                    var total = 0f; var red = 0f; var green = 0f; var blue = 0f; var opacity = 0f;
                    for (var k = 1; k <= 5; k++)
                    {
                        var weight = _coastPreferences.Sample(wx, wz, k);
                        var color = CoastlineProfiles.KindColour(k);
                        total += weight; opacity = Mathf.Max(opacity, weight);
                        red += color.r * weight; green += color.g * weight; blue += color.b * weight;
                    }
                    _preferencePixels[(iz - z0) * width + ix - x0] = total > 0f
                        ? new Color32((byte)(red / total), (byte)(green / total), (byte)(blue / total), (byte)(opacity * 200f))
                        : new Color32(0, 0, 0, 0);
                }
            _preferenceOverlay.SetPixels32(x0, z0, width, depth, _preferencePixels);
            _preferenceOverlay.Apply(false, false);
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
                    "Shallow shore entry reaches swimming depth by roughly 10 m offshore. "
                    + "The main initial descent ends at up to 50 m (sooner on steep coasts); "
                    + "the local shelf continues to its existing effective width. "
                    + "Steep inlets shorten that width by up to 40%. "
                    + "The global deep-ocean target still lies at two effective widths. "
                    + "Native conditioning supplies the main profile; resampling refines "
                    + "only the first 20 m of gently sloped ocean shores.",
                    EditorStyles.wordWrappedMiniLabel);
            }
            DrawInspectorHeading("Enclosed lake beds");
            EditorGUILayout.LabelField(
                "Each four-connected enclosed lake has one estimated water surface "
                + "from its lowest adjacent land bank. Basin depth depends on lake "
                + "width and shoreline relief; geology shapes underwater gradients. "
                + "These lake depths do not use the open-ocean depth slider.",
                EditorStyles.wordWrappedLabel);
            DrawInspectorHeading("Automatic coastal character");
            EditorGUILayout.LabelField(
                "Coastal character uses elevation, relief, uphill gradient, shelter and painted preferences. "
                + "The saved geological model subtly adjusts rocky and steep underwater shorefaces "
                + "within the existing local width; it does not extend the shelf or generate marine erosion. "
                + "Morphology samples the provisional seabed; diagnostic views show dominant bedrock and blended competence at the final seabed.",
                EditorStyles.wordWrappedLabel);
            EditorGUILayout.LabelField("Morphology estimates, not actual geology or measured bathymetry.", EditorStyles.wordWrappedMiniLabel);
            DrawInspectorHeading("Coastal character preferences");
            using (new EditorGUI.DisabledScope(IsBusy || EditorApplication.isPlayingOrWillChangePlaymode))
            {
                var paint = EditorGUILayout.ToggleLeft("Paint preferences", _paintPreferences);
                if (paint != _paintPreferences) { _paintPreferences = paint; _viewport?.CancelInteraction(); }
                _preferenceKind = EditorGUILayout.Popup("Character", _preferenceKind - 1, new[] { "Sandy-like", "Rocky", "Steep coast", "Sheltered lowland", "Steep inlet" }) + 1;
                _preferenceRadius = EditorGUILayout.Slider("Radius (m)", _preferenceRadius, 64f, 16384f);
                _preferenceStrength = EditorGUILayout.Slider("Strength", _preferenceStrength, 0f, 1f);
                EditorGUILayout.LabelField("At full strength, 85% authored influence; at least 15% automatic. Overlapping preferences share the authored contribution.", EditorStyles.wordWrappedMiniLabel);
                _erasePreferences = EditorGUILayout.ToggleLeft("Erase all characters", _erasePreferences);
                _showPreferences = EditorGUILayout.ToggleLeft("Show painted preferences", _showPreferences);
                if (GUILayout.Button("Clear preferences") && _coastPreferences != null && _coastPreferences.Clear()) UpdatePreferenceOverlay();
            }
            EditorGUILayout.LabelField("Preferences are saved with this aligned source in the local checkpoint cache. Colours blend where preferences overlap.", EditorStyles.wordWrappedLabel);
            for (var kind = 1; kind <= 5; kind++)
                DrawSidebarMarker(CoastlineProfiles.KindColour(kind), COAST_KIND_NAMES[kind], _inspectorContentWidth);
            if (_coastFields == null) return;
            _coastGeologyView = EditorGUILayout.Popup("Coastline preview", _coastGeologyView,
                new[] { "Bathymetry", "Submerged bedrock", "Seabed competence" });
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
            EditorGUILayout.LabelField("Counts are contiguous runs of the dominant label; actual parameters are continuous mixtures. At weak strength, the dominant colour may remain unchanged even when parameters change.", EditorStyles.wordWrappedLabel);
        }
    }
}
