using System;
using System.IO;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
        private static readonly string[] ENVIRONMENT_VIEWS = { "Base elevation", "Temperature", "Precipitation index", "Biome", "Registration check" };
        private AzgaarEnvironmentalFields _environmentApplied, _environmentDraft;
        private AzgaarEnvironmentalFields.Registration _environmentRegistration;
        private Texture2D[] _environmentViews;
        private AlignedHeightfields _environmentAlignment;
        private string _environmentKey, _environmentPath, _environmentFileHash, _environmentError;
        private bool _environmentPending, _environmentBlocked, _environmentHasSample, _showEnvironmentBiomes;
        private int _environmentView;
        private double _environmentX, _environmentZ;
        private AzgaarEnvironmentalFields.Sample _environmentSample;
        private int _environmentLand, _environmentUnknownLand, _environmentMarineLand, _environmentTerrestrialWater, _environmentNoClimate;

        private bool EnvironmentStage => _selectedStage == PipelineStage.Import && _importOperation == 2;
        private bool EnvironmentPreviewCurrent => _environmentDraft != null && _environmentViews != null
            && _environmentDraft.Mapping.Equals(_environmentRegistration)
            && ReferenceEquals(_environmentAlignment, _alignedFields);
        private bool EnvironmentSaved => _environmentApplied != null && ReferenceEquals(_environmentApplied, _environmentDraft)
            && _environmentApplied.Mapping.Equals(_environmentRegistration) && !_environmentBlocked;
        // Future workers must use these applied inputs, not the draft.
        private AzgaarEnvironmentalFields AppliedEnvironment => _environmentApplied;
        private string AppliedEnvironmentKey => _environmentApplied != null ? _environmentFileHash : null;

        private Texture2D EnvironmentMapPreview => EnvironmentStage && _environmentViews != null
            && _environmentView > 0 && _environmentView <= _environmentViews.Length
            && (_environmentView != 4 || ReferenceEquals(_environmentAlignment, _alignedFields))
            ? _environmentViews[_environmentView - 1] : null;

        private void ClearEnvironmentViews()
        {
            DestroyDrainageViews(_environmentViews);
            _environmentViews = null; _environmentAlignment = null; _environmentView = 0;
            _environmentHasSample = false;
            _environmentLand = _environmentUnknownLand = _environmentMarineLand = _environmentTerrestrialWater = _environmentNoClimate = 0;
        }

        private void ReleaseEnvironment()
        {
            ClearEnvironmentViews();
            _environmentApplied = _environmentDraft = null;
            _environmentKey = _environmentPath = _environmentFileHash = _environmentError = null;
            _environmentBlocked = false;
        }

        private void OpenEnvironment()
        {
            var previousKey = AppliedEnvironmentKey;
            ReleaseEnvironment();
            try
            {
                if (_provider == null) return;
                _environmentKey = AzgaarEnvironmentalFields.TerrainKey(_provider.SourcePath);
                _environmentPath = AzgaarEnvironmentalFields.StorePath(_environmentKey);
                var fields = AzgaarEnvironmentalFields.Open(_environmentPath, _provider.Definition, _environmentKey, out var hash);
                _environmentFileHash = hash;
                if (fields == null) return;
                _environmentApplied = _environmentDraft = fields;
                _environmentRegistration = fields.Mapping;
            }
            catch (Exception e) { _environmentBlocked = true; _environmentError = e.Message; }
            finally { if (_environmentBlocked || previousKey != AppliedEnvironmentKey) { ReleaseRunoff(); ReleaseWorldEden(); } }
        }

        private bool TryEnvironmentLand(double x, double z, out bool land)
        {
            var a = _alignedFields;
            if (a == null) { land = false; return false; }
            var ix = (int)Math.Clamp(Math.Floor((x - a.MinX) / a.SpacingX + 0.5d), 0d, a.Width - 1d);
            var iz = (int)Math.Clamp(Math.Floor((z - a.MinZ) / a.SpacingZ + 0.5d), 0d, a.Depth - 1d);
            land = a.GetLand(ix, iz) >= 0.5f;
            return true;
        }

        private static Color32 EnvironmentRamp(float value, float min, float max, Color32 low, Color32 high)
            => Color32.Lerp(low, high, Mathf.Clamp01((value - min) / Mathf.Max(0.001f, max - min)));

        private void BuildEnvironmentViews(AzgaarEnvironmentalFields fields)
        {
            var d = _provider.Definition;
            const int size = 1024;
            var pw = d.Width >= d.Depth ? size : Math.Max(2, (int)Math.Round(size * d.Width / d.Depth));
            var pd = d.Depth >= d.Width ? size : Math.Max(2, (int)Math.Round(size * d.Depth / d.Width));
            var aligned = _alignedFields;
            var views = new Texture2D[aligned == null ? 3 : 4];
            var pixels = new Color32[views.Length][];
            for (var i = 0; i < pixels.Length; i++) pixels[i] = new Color32[pw * pd];
            var landCount = 0; var unknownLand = 0; var marineLand = 0; var terrestrialWater = 0; var missing = 0;
            var unknown = new Color32(65, 65, 65, 255);
            try
            {
                for (var row = 0; row < pd; row++)
                {
                    if ((row & 15) == 0) AzgaarEnvironmentalFields.Progress("Build world-space previews", row / (double)pd);
                    var z = d.MinZ + row * d.Depth / (pd - 1d);
                    for (var col = 0; col < pw; col++)
                    {
                        var x = d.MinX + col * d.Width / (pw - 1d);
                        var s = fields.SampleAt(x, z);
                        var at = row * pw + col;
                        pixels[0][at] = s.HasClimate ? EnvironmentRamp(s.TemperatureC, fields.MinTemperature, fields.MaxTemperature,
                            new Color32(45, 93, 185, 255), new Color32(235, 113, 48, 255)) : unknown;
                        pixels[1][at] = s.HasClimate ? EnvironmentRamp(s.PrecipitationIndex, fields.MinPrecipitation, fields.MaxPrecipitation,
                            new Color32(189, 142, 72, 255), new Color32(30, 116, 211, 255)) : unknown;
                        pixels[2][at] = fields.BiomeColour(s.BiomeID);
                        if (!s.HasClimate) missing++;
                        if (aligned == null) continue;
                        TryEnvironmentLand(x, z, out var land);
                        var known = s.BiomeID != AzgaarEnvironmentalFields.UNKNOWN;
                        if (land)
                        {
                            landCount++;
                            if (!known) unknownLand++;
                            else if (s.BiomeID == 0) marineLand++;
                        }
                        else if (known && s.BiomeID != 0) terrestrialWater++;
                        pixels[3][at] = !s.HasClimate ? new Color32(120, 80, 155, 255)
                            : !known ? (land ? new Color32(235, 173, 75, 255) : unknown)
                            : land && s.BiomeID == 0 ? new Color32(224, 67, 67, 255)
                            : !land && s.BiomeID != 0 ? new Color32(226, 95, 173, 255)
                            : land ? new Color32(63, 135, 81, 255) : new Color32(55, 96, 142, 255);
                    }
                }
                for (var i = 0; i < views.Length; i++)
                {
                    var texture = new Texture2D(pw, pd, TextureFormat.RGBA32, false, true)
                    { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                    views[i] = texture;
                    texture.SetPixels32(pixels[i]); texture.Apply(false, true);
                }
            }
            catch { DestroyDrainageViews(views); throw; }
            DestroyDrainageViews(_environmentViews);
            _environmentViews = views; _environmentAlignment = aligned; _environmentHasSample = false;
            _environmentLand = landCount; _environmentUnknownLand = unknownLand; _environmentMarineLand = marineLand;
            _environmentTerrestrialWater = terrestrialWater; _environmentNoClimate = missing;
            if (_environmentView > views.Length) _environmentView = 0;
        }

        private void QueueEnvironment(Action work)
        {
            if (IsBusy || _provider == null || EditorApplication.isPlayingOrWillChangePlaymode) return;
            var provider = _provider; var token = ++_actionToken;
            _environmentPending = true; _viewport?.CancelInteraction();
            EditorApplication.delayCall += () =>
            {
                if (this == null || token != _actionToken) return;
                try
                {
                    if (!_environmentPending || !ReferenceEquals(provider, _provider)
                        || EditorApplication.isPlayingOrWillChangePlaymode) return;
                    work();
                    if (!_environmentBlocked) _environmentError = null;
                }
                catch (Exception e) { _environmentError = e.Message; }
                finally
                {
                    EditorUtility.ClearProgressBar(); _environmentPending = false; Repaint();
                }
            };
        }

        private void ChooseEnvironmentJson()
        {
            var path = EditorUtility.OpenFilePanel("Import Azgaar full JSON", "", "json");
            if (string.IsNullOrEmpty(path)) return;
            QueueEnvironment(() =>
            {
                var fields = AzgaarEnvironmentalFields.Import(path, _provider.Definition, _environmentKey);
                var saved = _environmentApplied;
                if (saved != null && saved.JsonDigest == fields.JsonDigest
                    && saved.MapWidth == fields.MapWidth && saved.MapHeight == fields.MapHeight)
                    fields = fields.WithRegistration(saved.Mapping);
                BuildEnvironmentViews(fields);
                _environmentDraft = fields; _environmentRegistration = fields.Mapping; _environmentView = 3;
            });
        }

        private void RefreshEnvironment()
        {
            var source = _environmentDraft; var mapping = _environmentRegistration;
            QueueEnvironment(() =>
            {
                var fields = source.Mapping.Equals(mapping) ? source : source.WithRegistration(mapping);
                BuildEnvironmentViews(fields);
                _environmentDraft = fields;
                if (_environmentView == 0) _environmentView = 3;
            });
        }

        private void SaveEnvironment()
        {
            if (!EnvironmentPreviewCurrent || _environmentBlocked) return;
            if (!_environmentDraft.HasPrevailingWind)
            {
                _environmentError = "Reimport Azgaar JSON with prevailing winds before saving.";
                return;
            }
            if (!EditorUtility.DisplayDialog("Save environmental registration",
                "Confirm the source alignment after inspecting recognisable regions. Only the environmental input is replaced.",
                "Save registration", "Cancel")) return;
            var fields = _environmentDraft;
            QueueEnvironment(() =>
            {
                var previousKey = AppliedEnvironmentKey;
                var hash = fields.Save(_environmentPath, _environmentFileHash);
                _environmentApplied = fields; _environmentFileHash = hash;
                if (previousKey != hash) { ReleaseRunoff(); ReleaseWorldEden(); }
            });
        }

        private void DiscardEnvironmentDraft()
        {
            var saved = _environmentApplied;
            QueueEnvironment(() =>
            {
                if (saved != null)
                {
                    BuildEnvironmentViews(saved);
                    _environmentRegistration = saved.Mapping;
                }
                else ClearEnvironmentViews();
                _environmentDraft = saved;
            });
        }

        private bool EnvironmentButton(string label)
            => GUILayout.Button(label, GUILayout.Width(_inspectorContentWidth), GUILayout.ExpandWidth(false));
        private void EnvironmentCaption(string label)
            => EditorGUILayout.LabelField(label, EditorStyles.wordWrappedMiniLabel,
                GUILayout.Width(_inspectorContentWidth), GUILayout.ExpandWidth(false));
        private double EnvironmentCoordinate(string label, double value)
        {
            EnvironmentCaption(label);
            return EditorGUILayout.DoubleField(value, GUILayout.Width(_inspectorContentWidth));
        }

        private void DrawEnvironmentHeader(float width)
        {
            if (_environmentViews == null) { _environmentView = 0; return; }
            var count = _environmentViews.Length + 1;
            if (count == 5 && !ReferenceEquals(_environmentAlignment, _alignedFields)) count = 4;
            var options = new string[count]; Array.Copy(ENVIRONMENT_VIEWS, options, count);
            _environmentView = EditorGUILayout.Popup(Math.Clamp(_environmentView, 0, count - 1), options, GUILayout.Width(width));
        }

        private void DrawEnvironmentControls()
        {
            DrawInspectorHeading("Azgaar environmental input");
            if (_provider == null || _showReplacement)
            { EnvironmentCaption("Import elevation or cancel its pending replacement first."); return; }
            if (!string.IsNullOrEmpty(_environmentError)) EditorGUILayout.HelpBox(_environmentError, MessageType.Warning);
            using (new EditorGUI.DisabledScope(IsBusy || EditorApplication.isPlayingOrWillChangePlaymode))
            {
                if (_environmentBlocked)
                {
                    EditorGUILayout.HelpBox("Saved environmental input could not be opened. Repair or move the invalid file, then reload. It will not be overwritten.", MessageType.Error);
                    if (_environmentPath != null) EnvironmentCaption(_environmentPath);
                    if (EnvironmentButton("Reload saved environmental input")) QueueEnvironment(OpenEnvironment);
                    return;
                }
                DrawInspectorMetric("Saved input", _environmentApplied == null ? "Not imported" : _environmentApplied.MapName);
                if (EnvironmentButton("Import Azgaar full JSON…")) ChooseEnvironmentJson();
                if (_environmentDraft == null) return;
                var f = _environmentDraft;
                if (!f.HasPrevailingWind)
                    EnvironmentCaption("Reimport the original Azgaar Full JSON to add prevailing wind data; saved registration is retained for identical source.");
                DrawInspectorMetric("Preview source", f.MapName);
                DrawInspectorMetric("Source map", $"{f.MapWidth:N0} × {f.MapHeight:N0}");
                DrawInspectorMetric("State", EnvironmentSaved ? "Saved" : "Unsaved preview");
                DrawInspectorHeading("Spatial registration");
                EnvironmentCaption("Azgaar Y increases downwards. Set the source rectangle corresponding to the entire terrain footprint. Values are image coordinates, not km. Outside the source image is unknown.");
                var m = _environmentRegistration;
                var left = EnvironmentCoordinate("Left (source X)", m.Left);
                var right = EnvironmentCoordinate("Right (source X)", m.Right);
                var top = EnvironmentCoordinate("Top (source Y)", m.Top);
                var bottom = EnvironmentCoordinate("Bottom (source Y)", m.Bottom);
                var north = EditorGUILayout.ToggleLeft("Map north at maximum world Z", m.NorthAtMaxZ);
                _environmentRegistration = new AzgaarEnvironmentalFields.Registration(left, top, right, bottom, north);
                if (EnvironmentButton("Reset to full source image"))
                    _environmentRegistration = new AzgaarEnvironmentalFields.Registration(0d, 0d, f.MapWidth, f.MapHeight, true);
                var valid = _environmentRegistration.Valid(f.MapWidth, f.MapHeight);
                if (!valid) EditorGUILayout.HelpBox("Invalid registration rectangle.", MessageType.Warning);
                else
                {
                    var a = _environmentRegistration; var d = _provider.Definition;
                    var sx = d.Width / (a.Right - a.Left); var sz = d.Depth / (a.Bottom - a.Top);
                    DrawInspectorMetric("World m per source X", $"{sx:F3}");
                    DrawInspectorMetric("World m per source Y", $"{sz:F3}");
                    if (Math.Abs(sx / sz - 1d) > 0.01d)
                        EnvironmentCaption("Unequal axis scale. Check export/crop and recognisable coastal landmarks before saving.");
                }
                using (new EditorGUI.DisabledScope(!valid))
                    if (EnvironmentButton("Preview / refresh registration")) RefreshEnvironment();
                if (!EnvironmentPreviewCurrent) EnvironmentCaption("Refresh the preview before saving. Existing saved input remains unchanged.");
                using (new EditorGUI.DisabledScope(!EnvironmentPreviewCurrent || EnvironmentSaved))
                    if (EnvironmentButton("Save environmental registration")) SaveEnvironment();
                if (!EnvironmentSaved && EnvironmentButton("Discard unsaved preview")) DiscardEnvironmentDraft();
                if (EnvironmentButton("Reload saved environmental input"))
                    if (EditorUtility.DisplayDialog("Reload", "Discard any unsaved preview?", "Reload", "Cancel"))
                        QueueEnvironment(OpenEnvironment);
            }
            if (_alignedFields == null) EnvironmentCaption("Registration-check map becomes available after terrain alignment; refresh after aligning.");
            DrawEnvironmentSample();
        }

        private void EnvironmentClick(double x, double z, double metresPerPoint)
        {
            if (!EnvironmentStage || IsBusy || _environmentDraft == null || _environmentViews == null
                || EditorApplication.isPlayingOrWillChangePlaymode) return;
            _environmentX = x; _environmentZ = z;
            _environmentSample = _environmentDraft.SampleAt(x, z);
            _environmentHasSample = true; Repaint();
        }

        private void DrawEnvironmentSample()
        {
            DrawInspectorHeading("Point inspection");
            EnvironmentCaption("Click the map to inspect the registered fields, not just a preview pixel.");
            if (!_environmentHasSample) return;
            var s = _environmentSample;
            DrawInspectorMetric("World X, Z", $"{_environmentX:F0}, {_environmentZ:F0} m");
            DrawInspectorMetric("Azgaar X, Y", $"{s.MapX:F2}, {s.MapY:F2}");
            DrawInspectorMetric("Temperature", s.HasClimate ? $"{s.TemperatureC:F2} °C" : "Unknown");
            DrawInspectorMetric("Precipitation index", s.HasClimate ? $"{s.PrecipitationIndex:F3}" : "Unknown");
            if (_environmentDraft.HasPrevailingWind && s.HasClimate)
            {
                DrawInspectorMetric("Latitude", $"{_environmentDraft.LatitudeAt(_environmentZ):F2}°");
                DrawInspectorMetric("Prevailing wind (toward)", $"{_environmentDraft.WindBearingAt(_environmentZ):F1}°");
            }
            else DrawInspectorMetric("Prevailing wind", "Unknown");
            DrawInspectorMetric("Source biome", _environmentDraft.BiomeName(s.BiomeID));
            DrawInspectorMetric("Biome ID", s.BiomeID == AzgaarEnvironmentalFields.UNKNOWN ? "Unknown" : s.BiomeID.ToString());
            if (TryEnvironmentLand(_environmentX, _environmentZ, out var land))
            {
                DrawInspectorMetric("Terrain mask", land ? "Land" : "Water");
                if (land && (s.BiomeID == 0 || s.BiomeID == AzgaarEnvironmentalFields.UNKNOWN))
                    EnvironmentCaption("No terrestrial source biome. Terrain land remains land.");
                else if (!land && s.BiomeID != 0 && s.BiomeID != AzgaarEnvironmentalFields.UNKNOWN)
                    EnvironmentCaption("Terrestrial source biome overlaps terrain water. Terrain mask remains authoritative.");
            }
            if (EnvironmentButton("Clear point")) _environmentHasSample = false;
        }

        private void DrawEnvironmentOverlay(Func<double, double, Vector2> project)
        {
            if (!_environmentHasSample) return;
            var p = project(_environmentX, _environmentZ);
            if (!float.IsFinite(p.x) || !float.IsFinite(p.y)) return;
            using (new Handles.DrawingScope(Color.white)) Handles.DrawSolidDisc(p, Vector3.forward, 4f);
        }

        private void DrawEnvironmentDiagnostics()
        {
            DrawInspectorHeading("Environmental source diagnostics");
            if (!string.IsNullOrEmpty(_environmentError)) EditorGUILayout.HelpBox(_environmentError, MessageType.Warning);
            if (_environmentDraft == null) { EnvironmentCaption("Import environmental JSON in Controls first."); return; }
            var f = _environmentDraft;
            DrawInspectorMetric("Result", EnvironmentSaved ? "Saved" : "Unsaved / previous preview");
            DrawInspectorMetric("Map / version", $"{f.MapName} / {f.Version}");
            DrawInspectorMetric("Source map", $"{f.MapWidth:N0} × {f.MapHeight:N0}");
            DrawInspectorMetric("Climate grid", $"{f.ClimateX:N0} × {f.ClimateY:N0}");
            DrawInspectorMetric("Climate cells", $"{f.ClimateX * f.ClimateY:N0}");
            DrawInspectorMetric("Packed source cells", f.PackedCells.ToString("N0"));
            DrawInspectorMetric("Active biome definitions", f.BiomeCount.ToString("N0"));
            DrawInspectorMetric("Raw temperature", $"{f.MinTemperature:F0} to {f.MaxTemperature:F0} °C");
            DrawInspectorMetric("Raw precipitation index", $"{f.MinPrecipitation:F0} to {f.MaxPrecipitation:F0}");
            if (f.HasPrevailingWind)
                DrawInspectorMetric("Source latitude (north / south)", $"{f.NorthLatitude:F2}° / {f.SouthLatitude:F2}°");
            DrawInspectorMetric("Prevailing winds (north to south)", f.HasPrevailingWind
                ? $"{f.WindBearing(0):F1}°, {f.WindBearing(1):F1}°, {f.WindBearing(2):F1}°, {f.WindBearing(3):F1}°, {f.WindBearing(4):F1}°, {f.WindBearing(5):F1}°"
                : "Not imported");
            DrawInspectorMetric("Uncovered biome pixels", $"{f.UnknownPixels:N0} / {(long)f.MapWidth * f.MapHeight:N0}");
            DrawInspectorMetric("Overlap references", f.OverlapReferences.ToString("N0"));
            EnvironmentCaption("Unknown is distinct from Marine. Climate values are interpolated, not monthly records or rainfall in mm/year.");
            _showEnvironmentBiomes = EditorGUILayout.Foldout(_showEnvironmentBiomes, "Biome legend", true);
            if (_showEnvironmentBiomes)
                for (var i = 0; i < f.BiomeCount; i++)
                {
                    var b = f.GetBiome(i);
                    DrawSidebarMarker(b.Colour, $"{b.ID}: {b.Name}", _inspectorContentWidth);
                }
            DrawInspectorHeading("Registration check");
            if (!EnvironmentPreviewCurrent) EnvironmentCaption("Refresh registered previews before comparing alignment.");
            else
            {
                DrawInspectorMetric("Preview cells without climate", _environmentNoClimate.ToString("N0"));
                if (_environmentAlignment != null)
                {
                    DrawInspectorMetric("Preview land samples", _environmentLand.ToString("N0"));
                    DrawInspectorMetric("Land with unknown biome", _environmentUnknownLand.ToString("N0"));
                    DrawInspectorMetric("Land with Marine biome", _environmentMarineLand.ToString("N0"));
                    DrawInspectorMetric("Water with terrestrial biome", _environmentTerrestrialWater.ToString("N0"));
                    EnvironmentCaption("Green matching land; blue matching water; orange unknown land; red Marine on land; pink terrestrial on water; purple missing climate; grey unknown water. Counts are preview samples, not areas.");
                }
            }
            DrawInspectorHeading("Provenance");
            EnvironmentCaption("JSON SHA-256: " + f.JsonDigest);
            if (_environmentApplied != null) EnvironmentCaption("Saved input SHA-256: " + _environmentFileHash);
            if (_environmentPath != null) EnvironmentCaption("Saved store: " + _environmentPath);
        }
    }
}
