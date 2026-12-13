using Game.Editor.WorldEditorV2.Data;
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
        private CoastlineProfiles _coastProfiles;
        private readonly List<CoastalStretch> _coastStretches = new();
        private Texture2D _coastProfileOverlay;
        private int _selectedCoastStretch = -1;
        private bool _placingCoastStretch, _showCoastProfiles = true;
        private int _coastDraftVersion, _coastAppliedVersion;
        private bool CoastProfileStage => _selectedStage == PipelineStage.Reconstruct && _reconstructionOperation == 0;
        private bool CanEditCoastProfiles => !IsBusy && !EditorApplication.isPlayingOrWillChangePlaymode;
        private bool ShowingCoastProfiles => CoastProfileStage && _showCoastProfiles && _coastProfileOverlay != null;

        private CoastalProfile DefaultCoastalProfile => new(_coastFreeboard, _coastLandWidth,
            _coastOffshoreDepth, _coastShelfWidth);

        private void ReleaseCoastProfiles()
        {
            _coastProfiles = null;
            _coastStretches.Clear();
            _selectedCoastStretch = -1;
            _placingCoastStretch = false;
            _coastDraftVersion = 0;
            _coastAppliedVersion = 0;
            if (_coastProfileOverlay != null) DestroyImmediate(_coastProfileOverlay);
            _coastProfileOverlay = null;
        }

        private static Texture2D CreateCoastProfileOverlay(CoastlineProfiles profiles, CoastalStretch[] stretches, int selected)
        {
            var source = profiles.Source;
            if (source.Width > SystemInfo.maxTextureSize || source.Depth > SystemInfo.maxTextureSize)
                throw new NotSupportedException("Native coastline authoring overlay exceeds the graphics device texture limit.");
            var texture = new Texture2D(source.Width, source.Depth, TextureFormat.RGBA32, false, true)
            {
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };
            try
            {
                texture.SetPixels32(profiles.CreateOverlay(stretches, selected));
                texture.Apply(false, true);
                return texture;
            }
            catch
            {
                DestroyImmediate(texture);
                throw;
            }
        }

        private void QueueIdentifyCoastlines()
        {
            if (!AlignmentComplete || !CanEditCoastProfiles || _coastProfiles != null) return;
            var source = _alignedFields;
            var token = ++_actionToken;
            _coastPending = true;
            EditorApplication.delayCall += () =>
            {
                if (this == null || token != _actionToken) return;
                try
                {
                    if (!_coastPending || _alignedFields != source || EditorApplication.isPlayingOrWillChangePlaymode) return;
                    var profiles = CoastlineProfiles.Build(source);
                    var overlay = CreateCoastProfileOverlay(profiles, Array.Empty<CoastalStretch>(), -1);
                    ReleaseCoastProfiles();
                    _coastProfiles = profiles;
                    _coastProfileOverlay = overlay;
                    _coastError = null;
                    _showCoastProfiles = true;
                }
                catch (Exception exception) { _coastError = exception.Message; }
                finally
                {
                    _coastPending = false;
                    Repaint();
                }
            };
        }

        // All discrete geometry edits are transactional with the authoring overlay.
        // Selection changes alone never increment the applied-data version.
        private void SetCoastStretches(CoastalStretch[] stretches, int selected, bool changed)
        {
            try
            {
                _coastProfiles.Validate(stretches, _coastSea);
                var texture = CreateCoastProfileOverlay(_coastProfiles, stretches, selected);
                if (_coastProfileOverlay != null) DestroyImmediate(_coastProfileOverlay);
                _coastProfileOverlay = texture;
                _coastStretches.Clear();
                _coastStretches.AddRange(stretches);
                _selectedCoastStretch = selected;
                if (changed) _coastDraftVersion++;
                _coastError = null;
                Repaint();
            }
            catch (Exception exception) { _coastError = exception.Message; }
        }

        // Called only on a consumed left-click while placement mode is active.
        private void OnCoastMapClick(double x, double z, double metresPerPoint)
        {
            if (!CoastProfileStage || !_placingCoastStretch || !CanEditCoastProfiles || _coastProfiles == null) return;
            var source = _coastProfiles.Source;
            if (x < source.MinX || z < source.MinZ
                || x > source.MinX + (source.Width - 1) * source.SpacingX
                || z > source.MinZ + (source.Depth - 1) * source.SpacingZ) return;
            var radius = Math.Min(512d, Math.Max(Math.Max(source.SpacingX, source.SpacingZ), 9d * metresPerPoint));
            var anchor = _coastProfiles.Pick(x, z, radius);
            if (anchor < 0)
            {
                _coastError = "No coastline within the selection radius. Zoom in and choose a shoreline.";
                Repaint();
                return;
            }
            if (_coastStretches.Count >= CoastlineProfiles.MAX_STRETCHES) return;
            var list = new List<CoastalStretch>(_coastStretches)
            {
                new CoastalStretch(anchor, 1000f, 256f, DefaultCoastalProfile)
            };
            SetCoastStretches(list.ToArray(), list.Count - 1, true);
            _placingCoastStretch = false;
        }

        private static CoastalProfile DrawCoastalProfile(CoastalProfile profile)
        {
            var preset = EditorGUILayout.Popup(0, new[] { "Choose preset…", "Sandy beach", "Rocky coast",
                "Steep coast", "Wetlands", "Mountainous inlet" });
            profile = preset switch
            {
                1 => CoastalProfile.Sandy,
                2 => CoastalProfile.Rocky,
                3 => CoastalProfile.Cliff,
                4 => CoastalProfile.Wetland,
                5 => CoastalProfile.Inlet,
                _ => profile
            };
            EditorGUILayout.LabelField("Nearshore land freeboard (m)");
            var freeboard = EditorGUILayout.Slider(profile.Freeboard, 0f, 20f);
            EditorGUILayout.LabelField("Land blend width (m)");
            var landWidth = EditorGUILayout.Slider(profile.LandWidth, 64f, 2048f);
            EditorGUILayout.LabelField("Provisional offshore depth (m)");
            var depth = EditorGUILayout.Slider(profile.Depth, 0.5f, 500f);
            EditorGUILayout.LabelField("Offshore transition width (m)");
            var shelf = EditorGUILayout.Slider(profile.ShelfWidth, 64f, 8192f);
            return new CoastalProfile(freeboard, landWidth, depth, shelf);
        }

        private void DrawCoastProfileControls()
        {
            DrawInspectorHeading("Global ocean level");
            using (new EditorGUI.DisabledScope(!CanEditCoastProfiles))
            {
                EditorGUILayout.LabelField("Ocean surface elevation (m)");
                _coastSea = EditorGUILayout.FloatField(_coastSea);
                DrawInspectorHeading("Default coastal profile");
                var baseline = DrawCoastalProfile(DefaultCoastalProfile);
                _coastFreeboard = baseline.Freeboard;
                _coastLandWidth = baseline.LandWidth;
                _coastOffshoreDepth = baseline.Depth;
                _coastShelfWidth = baseline.ShelfWidth;
            }
            DrawInspectorHeading("Local coastline profiles");
            if (_coastProfiles == null)
            {
                EditorGUILayout.LabelField("Identify connected shorelines before assigning local profiles.", EditorStyles.wordWrappedLabel);
                using (new EditorGUI.DisabledScope(!CanEditCoastProfiles))
                    if (GUILayout.Button("Identify coastlines")) QueueIdentifyCoastlines();
                return;
            }
            DrawInspectorMetric("Connected paths", $"{_coastProfiles.ChainCount:N0}");
            DrawInspectorMetric("Authored stretches", $"{_coastStretches.Count} / {CoastlineProfiles.MAX_STRETCHES}");
            _showCoastProfiles = EditorGUILayout.ToggleLeft("Show profile overlay", _showCoastProfiles);
            EditorGUILayout.LabelField("White = default; cyan = local coverage; gold = selected stretch. Later stretches override earlier ones.", EditorStyles.wordWrappedLabel);
            using (new EditorGUI.DisabledScope(!CanEditCoastProfiles))
            {
                using (new EditorGUI.DisabledScope(_coastStretches.Count >= CoastlineProfiles.MAX_STRETCHES))
                    if (GUILayout.Button(_placingCoastStretch ? "Cancel placement" : "Place coastal stretch"))
                    {
                        _viewport.CancelInteraction();
                        _placingCoastStretch = !_placingCoastStretch;
                        if (_placingCoastStretch) _showCoastProfiles = true;
                    }
                if (_placingCoastStretch)
                    EditorGUILayout.HelpBox("Click a shoreline to centre a stretch. Pan and zoom remain available.", MessageType.Info);
                var names = new string[_coastStretches.Count + 1];
                names[0] = "None";
                for (var i = 0; i < _coastStretches.Count; i++) names[i + 1] = $"Stretch {i + 1}";
                var selected = EditorGUILayout.Popup(_selectedCoastStretch + 1, names) - 1;
                if (selected != _selectedCoastStretch)
                {
                    _placingCoastStretch = false;
                    SetCoastStretches(_coastStretches.ToArray(), selected, false);
                }
                if ((uint)_selectedCoastStretch < (uint)_coastStretches.Count)
                {
                    DrawInspectorHeading($"Stretch {_selectedCoastStretch + 1}");
                    var stretch = _coastStretches[_selectedCoastStretch];
                    var p = _coastProfiles.Position(stretch.Anchor);
                    DrawInspectorMetric("Centre X / Z", $"{p.x:F0} / {p.z:F0} m");
                    DrawInspectorMetric("Path length", $"{_coastProfiles.PathLength(stretch.Anchor):F0} m");
                    EditorGUILayout.LabelField("Full-strength length (m)");
                    var length = EditorGUILayout.DelayedFloatField(stretch.Length);
                    EditorGUILayout.LabelField("Alongshore feather (m, each end)");
                    var feather = EditorGUILayout.DelayedFloatField(stretch.Feather);
                    var profile = DrawCoastalProfile(stretch.Profile);
                    if (length != stretch.Length || feather != stretch.Feather)
                    {
                        if (float.IsFinite(length) && float.IsFinite(feather))
                        {
                            var copy = _coastStretches.ToArray();
                            copy[_selectedCoastStretch] = new CoastalStretch(stretch.Anchor,
                                Mathf.Clamp(length, 1f, 2000000f), Mathf.Clamp(feather, 64f, 8192f), profile);
                            SetCoastStretches(copy, _selectedCoastStretch, true);
                        }
                    }
                    else if (!profile.Equals(stretch.Profile))
                    {
                        _coastStretches[_selectedCoastStretch] = new CoastalStretch(stretch.Anchor, stretch.Length, stretch.Feather, profile);
                        _coastDraftVersion++;
                    }
                    if (GUILayout.Button("Delete stretch…") &&
                        EditorUtility.DisplayDialog("Delete coastal stretch", "Remove this local profile assignment?",
                            "Delete", "Cancel"))
                    {
                        var copy = new List<CoastalStretch>(_coastStretches);
                        copy.RemoveAt(_selectedCoastStretch);
                        SetCoastStretches(copy.ToArray(), -1, true);
                    }
                }
            }
            EditorGUILayout.LabelField("Local profiles are retained while this aligned source is open. They are not yet saved to disk.", EditorStyles.wordWrappedLabel);
        }
    }
}
