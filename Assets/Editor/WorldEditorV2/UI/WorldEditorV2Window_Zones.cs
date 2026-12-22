using Game.Editor.WorldEditorV2.Data;
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
        private static readonly string[] ZONE_PAINT_MODES =
        {
            "Subzone (all channels)", "Zone only", "Music ID only", "Environment ID only", "Erase"
        };
        private static readonly string[] ZONE_VIEWS = { "Zone / subzone", "Music ID", "Environment ID" };

        private ZoneDocument _zoneDocument;
        private string _zoneError, _zoneStatus;
        private bool _zoneBlocked, _zoneSaved, _paintZones, _showZones = true, _showZoneLabels = true;
        private int _zoneSavedVersion, _zoneSelected, _zoneSelectedSub, _zoneBrushMode, _zoneBrushValue = 1, _zoneView;
        private float _zoneBrushRadius = 512f;
        private Texture2D _zoneOverlay;
        private Color32[] _zoneBlock;
        private int _zoneLabelVersion = -1, _zoneLabelView = -1, _zoneCountVersion = -1;
        private readonly List<(double x, double z, string text, bool sub)> _zoneLabels = new();
        private Dictionary<int, int> _zoneCounts = new();

        private bool ZoneStage => _selectedStage == PipelineStage.Zones;
        private bool ZoneDirty => _zoneDocument != null && _zoneDocument.Version != _zoneSavedVersion;
        private Texture2D ZoneBasePreview => EdenCurrent ? _edenPreview : null;

        private bool ZonePaintReady
        {
            get
            {
                if (!ZoneStage || _inspectorTab != 0 || !_paintZones || _zoneDocument == null || !EdenCurrent || IsBusy
                    || EditorApplication.isPlayingOrWillChangePlaymode) return false;
                var mode = (ZoneDocument.PaintMode)_zoneBrushMode;
                return mode == ZoneDocument.PaintMode.Subzone ? _zoneDocument.FindSubzone(_zoneSelected, _zoneSelectedSub) != null
                    : mode != ZoneDocument.PaintMode.Zone || _zoneDocument.FindZone(_zoneSelected) != null;
            }
        }

        private void ReleaseZones()
        {
            if (_zoneOverlay != null) DestroyImmediate(_zoneOverlay);
            _zoneOverlay = null;
            _zoneBlock = null;
            _zoneDocument = null;
            _zoneError = _zoneStatus = null;
            _zoneBlocked = _zoneSaved = _paintZones = false;
            _zoneSelected = _zoneSelectedSub = 0;
            _zoneSavedVersion = 0;
            _zoneLabelVersion = _zoneCountVersion = -1;
            _zoneLabels.Clear();
            hasUnsavedChanges = false;
        }

        private void OpenZones()
        {
            ReleaseZones();
            if (_provider == null) return;
            try
            {
                var key = AzgaarEnvironmentalFields.TerrainKey(_provider.SourcePath);
                var saved = ZoneStore.Open(_provider.Definition, key);
                _zoneSaved = saved != null;
                _zoneDocument = saved ?? new ZoneDocument(_provider.Definition, key);
                _zoneSavedVersion = _zoneDocument.Version;
                RebuildZoneOverlay();
            }
            catch (Exception exception)
            {
                _zoneDocument = null;
                _zoneBlocked = true;
                _zoneError = exception.Message;
            }
        }

        private void SyncZoneUnsaved()
        {
            var dirty = ZoneDirty;
            if (hasUnsavedChanges != dirty) hasUnsavedChanges = dirty;
        }

        /// <summary>Saves the zone document when the editor window is closed with unsaved zone edits.</summary>
        public override void SaveChanges()
        {
            SaveZones();
            base.SaveChanges();
        }

        private void SaveZones()
        {
            if (_zoneDocument == null || !ZoneDirty) return;
            try
            {
                ZoneStore.Save(_zoneDocument);
                _zoneSavedVersion = _zoneDocument.Version;
                _zoneSaved = true;
                _zoneError = null;
                _zoneStatus = "Saved zones.";
            }
            catch (Exception exception) { _zoneError = exception.Message; }
        }

        private void ExportZoneRaster()
        {
            var document = _zoneDocument;
            var texture = new Texture2D(document.Width, document.Depth, TextureFormat.RGBA32, false, true)
            { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                texture.SetPixels32(document.Nodes);
                var path = ZoneStore.ExportPath(document.SourceKey);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllBytes(path, texture.EncodeToPNG());
                _zoneStatus = $"Exported {document.Width} x {document.Depth} RGBA raster to {path}";
                _zoneError = null;
            }
            catch (Exception exception) { _zoneError = exception.Message; }
            finally { DestroyImmediate(texture); }
        }

        private Color32 ZoneNodeColour(Color32 node)
        {
            switch (_zoneView)
            {
                case 1: return ZoneDocument.DisplayColour(node.b, 0);
                case 2: return ZoneDocument.DisplayColour(node.a, 0);
                default: return ZoneDocument.DisplayColour(node.r, node.g);
            }
        }

        private void RebuildZoneOverlay()
        {
            if (_zoneOverlay != null) DestroyImmediate(_zoneOverlay);
            _zoneOverlay = null;
            var document = _zoneDocument;
            if (document == null) return;
            if (document.Width > SystemInfo.maxTextureSize || document.Depth > SystemInfo.maxTextureSize)
                throw new NotSupportedException("Zone overlay exceeds graphics device texture limit.");
            var pixels = new Color32[document.Nodes.Length];
            for (var i = 0; i < pixels.Length; i++) pixels[i] = ZoneNodeColour(document.Nodes[i]);
            _zoneOverlay = new Texture2D(document.Width, document.Depth, TextureFormat.RGBA32, false, true)
            { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            _zoneOverlay.SetPixels32(pixels);
            _zoneOverlay.Apply(false, false);
        }

        private void UpdateZoneOverlay(int x0, int z0, int x1, int z1)
        {
            var document = _zoneDocument;
            var width = x1 - x0 + 1;
            var depth = z1 - z0 + 1;
            if (width <= 0 || depth <= 0) return;
            if (_zoneBlock == null || _zoneBlock.Length != width * depth) _zoneBlock = new Color32[width * depth];
            for (var iz = z0; iz <= z1; iz++)
                for (var ix = x0; ix <= x1; ix++)
                    _zoneBlock[(iz - z0) * width + ix - x0] = ZoneNodeColour(document.Nodes[iz * document.Width + ix]);
            _zoneOverlay.SetPixels32(x0, z0, width, depth, _zoneBlock);
            _zoneOverlay.Apply(false, false);
        }

        private void PaintZone(double x, double z)
        {
            if (!ZonePaintReady) return;
            try
            {
                if (!_zoneDocument.Paint(x, z, _zoneBrushRadius, (ZoneDocument.PaintMode)_zoneBrushMode, _zoneSelected,
                    _zoneSelectedSub, _zoneBrushValue, out var x0, out var z0, out var x1, out var z1)) return;
                UpdateZoneOverlay(x0, z0, x1, z1);
                _zoneStatus = null;
                Repaint();
            }
            catch (Exception exception) { _zoneError = exception.Message; }
        }

        private void RefreshZoneLabels()
        {
            var document = _zoneDocument;
            _zoneLabelVersion = document.Version;
            _zoneLabelView = _zoneView;
            _zoneLabels.Clear();
            var sums = new Dictionary<int, (double x, double z, int count)>();
            for (var iz = 0; iz < document.Depth; iz++)
                for (var ix = 0; ix < document.Width; ix++)
                {
                    var node = document.Nodes[iz * document.Width + ix];
                    if (node.r == 0) continue;
                    AddZoneSum(sums, node.r * 256, ix, iz);
                    if (node.g != 0) AddZoneSum(sums, node.r * 256 + node.g, ix, iz);
                }
            foreach (var pair in sums)
            {
                var zoneID = pair.Key / 256;
                var subzoneID = pair.Key % 256;
                var name = subzoneID == 0 ? document.FindZone(zoneID)?.Name : document.FindSubzone(zoneID, subzoneID)?.Name;
                if (string.IsNullOrEmpty(name)) continue;
                _zoneLabels.Add((document.MinX + pair.Value.x / pair.Value.count * document.SpacingX,
                    document.MinZ + pair.Value.z / pair.Value.count * document.SpacingZ, name, subzoneID != 0));
            }
        }

        private static void AddZoneSum(Dictionary<int, (double x, double z, int count)> sums, int key, int ix, int iz)
        {
            sums.TryGetValue(key, out var sum);
            sums[key] = (sum.x + ix, sum.z + iz, sum.count + 1);
        }

        private void DrawZoneOverlay(Func<double, double, Vector2> toGUI)
        {
            if (_zoneDocument == null || !_showZones || !_showZoneLabels) return;
            if ((_zoneLabelVersion != _zoneDocument.Version || _zoneLabelView != _zoneView)
                && Event.current.type == EventType.Repaint && GUIUtility.hotControl == 0)
                RefreshZoneLabels();
            var zoneStyle = new GUIStyle(EditorStyles.boldLabel)
            { alignment = TextAnchor.MiddleCenter, fontSize = 13, normal = { textColor = Color.white } };
            var subzoneStyle = new GUIStyle(EditorStyles.label)
            { alignment = TextAnchor.MiddleCenter, fontSize = 10, normal = { textColor = new Color(1f, 1f, 1f, 0.9f) } };
            foreach (var label in _zoneLabels)
            {
                var point = toGUI(label.x, label.z);
                var style = label.sub ? subzoneStyle : zoneStyle;
                var rect = new Rect(point.x - 100f, point.y - 10f, 200f, 20f);
                var shadow = new Rect(rect.x + 1f, rect.y + 1f, rect.width, rect.height);
                var shadowStyle = new GUIStyle(style) { normal = { textColor = Color.black } };
                GUI.Label(shadow, label.text, shadowStyle);
                GUI.Label(rect, label.text, style);
            }
        }

        private void DrawZoneSwatch(Color32 colour)
        {
            var rect = GUILayoutUtility.GetRect(12f, 12f, GUILayout.Width(12f), GUILayout.Height(18f));
            rect.y += 3f;
            rect.height = 12f;
            if (Event.current.type == EventType.Repaint) EditorGUI.DrawRect(rect, new Color32(colour.r, colour.g, colour.b, 255));
        }

        private void DrawZoneControls()
        {
            if (_zoneBlocked)
            {
                EditorGUILayout.HelpBox("The saved zone document could not be opened. Saving is disabled so it is not overwritten.", MessageType.Warning);
                if (GUILayout.Button("Discard saved zones and start empty")
                    && EditorUtility.DisplayDialog("Discard saved zones", "Start a new empty zone layer? The existing file is replaced the next time you save.", "Start empty", "Cancel")
                    && _provider != null)
                {
                    var key = AzgaarEnvironmentalFields.TerrainKey(_provider.SourcePath);
                    ReleaseZones();
                    _zoneDocument = new ZoneDocument(_provider.Definition, key);
                    _zoneSavedVersion = _zoneDocument.Version;
                    try { RebuildZoneOverlay(); }
                    catch (Exception exception) { _zoneError = exception.Message; }
                }
                return;
            }
            if (_zoneDocument == null) return;
            if (!EdenCurrent)
            {
                EditorGUILayout.HelpBox("Complete multiscale erosion before authoring zones.", MessageType.Info);
                return;
            }
            var document = _zoneDocument;
            if (document.FindZone(_zoneSelected) == null) _zoneSelected = 0;
            if (document.FindSubzone(_zoneSelected, _zoneSelectedSub) == null) _zoneSelectedSub = 0;
            if (!string.IsNullOrEmpty(_zoneStatus)) EditorGUILayout.HelpBox(_zoneStatus, MessageType.Info);

            DrawInspectorHeading("Zones");
            using (new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode))
            {
                var removeZone = 0;
                foreach (var zone in document.Zones)
                {
                    EditorGUILayout.BeginHorizontal();
                    try
                    {
                        DrawZoneSwatch(ZoneDocument.DisplayColour(zone.ID, 0));
                        EditorGUI.BeginChangeCheck();
                        var name = EditorGUILayout.TextField(zone.Name);
                        if (EditorGUI.EndChangeCheck()) document.Rename(zone, name);
                        EditorGUILayout.LabelField($"R {zone.ID}", EditorStyles.miniLabel, GUILayout.Width(40f));
                        if (GUILayout.Toggle(_zoneSelected == zone.ID, "Select", EditorStyles.miniButton, GUILayout.Width(48f))
                            && _zoneSelected != zone.ID) { _zoneSelected = zone.ID; _zoneSelectedSub = 0; }
                        if (GUILayout.Button("X", EditorStyles.miniButton, GUILayout.Width(22f))) removeZone = zone.ID;
                    }
                    finally { EditorGUILayout.EndHorizontal(); }
                }
                if (removeZone != 0 && EditorUtility.DisplayDialog("Delete zone",
                    $"Delete '{document.FindZone(removeZone).Name}', its subzones and its painted area?", "Delete", "Cancel"))
                {
                    document.RemoveZone(removeZone);
                    if (_zoneSelected == removeZone) _zoneSelected = _zoneSelectedSub = 0;
                    RebuildZoneOverlay();
                }
                if (GUILayout.Button("Add zone"))
                {
                    var zone = document.AddZone($"Zone {document.Zones.Count + 1}");
                    if (zone == null) _zoneError = "All 255 zone IDs are in use.";
                    else { _zoneSelected = zone.ID; _zoneSelectedSub = 0; }
                }

                var selected = document.FindZone(_zoneSelected);
                DrawInspectorHeading(selected == null ? "Subzones" : $"Subzones of {selected.Name}");
                if (selected == null) EditorGUILayout.LabelField("Select a zone to edit its subzones.", EditorStyles.wordWrappedMiniLabel);
                else DrawSubzoneControls(document, selected);
            }

            DrawInspectorHeading("Paint");
            using (new EditorGUI.DisabledScope(IsBusy || EditorApplication.isPlayingOrWillChangePlaymode))
            {
                var paint = EditorGUILayout.ToggleLeft("Paint zones", _paintZones);
                if (paint != _paintZones) { _paintZones = paint; _viewport?.CancelInteraction(); }
                _zoneBrushMode = EditorGUILayout.Popup("Mode", _zoneBrushMode, ZONE_PAINT_MODES);
                var mode = (ZoneDocument.PaintMode)_zoneBrushMode;
                if (mode == ZoneDocument.PaintMode.Music || mode == ZoneDocument.PaintMode.Environment)
                    _zoneBrushValue = EditorGUILayout.IntSlider(mode == ZoneDocument.PaintMode.Music ? "Music ID" : "Environment ID",
                        _zoneBrushValue, 0, ZoneDocument.MAX_ID);
                _zoneBrushRadius = EditorGUILayout.Slider("Radius (m)", _zoneBrushRadius, 32f, 8192f);
                if (_paintZones && !ZonePaintReady)
                    EditorGUILayout.HelpBox(mode == ZoneDocument.PaintMode.Subzone ? "Select a subzone to paint with."
                        : "Select a zone to paint with.", MessageType.Info);
                EditorGUILayout.LabelField("Subzone paint writes zone (R), subzone (G), then the subzone's music (B) and environment (A) IDs. "
                    + "Music and environment modes override only their own channel. Right/middle drag pans.", EditorStyles.wordWrappedMiniLabel);
            }

            DrawInspectorHeading("Display");
            var showZones = EditorGUILayout.ToggleLeft("Show zone overlay", _showZones);
            var showLabels = EditorGUILayout.ToggleLeft("Show labels", _showZoneLabels);
            var view = EditorGUILayout.Popup("Channel", _zoneView, ZONE_VIEWS);
            _showZones = showZones;
            _showZoneLabels = showLabels;
            if (view != _zoneView)
            {
                _zoneView = view;
                RebuildZoneOverlay();
            }

            DrawInspectorHeading("Document");
            EditorGUILayout.LabelField(ZoneDirty ? "Unsaved changes." : _zoneSaved ? "Saved." : "Not yet saved.", EditorStyles.miniLabel);
            using (new EditorGUI.DisabledScope(!ZoneDirty))
            {
                if (GUILayout.Button("Save zones")) SaveZones();
                if (GUILayout.Button("Revert to saved")
                    && EditorUtility.DisplayDialog("Revert zones", "Discard unsaved zone edits?", "Revert", "Cancel"))
                    OpenZones();
            }
            if (GUILayout.Button("Clear all painting")
                && EditorUtility.DisplayDialog("Clear painting", "Clear every painted node? Zone and subzone definitions are kept.", "Clear", "Cancel")
                && document.ClearPainting())
                RebuildZoneOverlay();
            using (new EditorGUI.DisabledScope(!_zoneSaved || ZoneDirty))
                if (GUILayout.Button("Export RGBA raster (PNG)")) ExportZoneRaster();
            EditorGUILayout.LabelField($"Raster {document.Width} x {document.Depth} nodes ({document.SpacingX:F1} x {document.SpacingZ:F1} m). "
                + "R zone ID, G subzone ID, B music ID, A environment profile ID; 0 means unassigned. "
                + "Saved under WorldAuthoring/Zones, independent of erosion results.", EditorStyles.wordWrappedMiniLabel);
        }

        private void DrawSubzoneControls(ZoneDocument document, ZoneDocument.Zone zone)
        {
            EditorGUILayout.BeginHorizontal();
            try
            {
                GUILayout.Space(18f);
                EditorGUILayout.LabelField("Name", EditorStyles.miniLabel);
                EditorGUILayout.LabelField("Music", EditorStyles.miniLabel, GUILayout.Width(36f));
                EditorGUILayout.LabelField("Env", EditorStyles.miniLabel, GUILayout.Width(36f));
                GUILayout.Space(76f);
            }
            finally { EditorGUILayout.EndHorizontal(); }
            var remove = 0;
            foreach (var subzone in document.Subzones)
            {
                if (subzone.ZoneID != zone.ID) continue;
                EditorGUILayout.BeginHorizontal();
                try
                {
                    DrawZoneSwatch(ZoneDocument.DisplayColour(zone.ID, subzone.ID));
                    EditorGUI.BeginChangeCheck();
                    var name = EditorGUILayout.TextField(subzone.Name);
                    if (EditorGUI.EndChangeCheck()) document.Rename(subzone, name);
                    var music = EditorGUILayout.IntField(subzone.MusicID, GUILayout.Width(36f));
                    if (music != subzone.MusicID) document.SetMusic(subzone, music);
                    var environment = EditorGUILayout.IntField(subzone.EnvironmentID, GUILayout.Width(36f));
                    if (environment != subzone.EnvironmentID) document.SetEnvironment(subzone, environment);
                    if (GUILayout.Toggle(_zoneSelectedSub == subzone.ID, "Select", EditorStyles.miniButton, GUILayout.Width(48f)))
                        _zoneSelectedSub = subzone.ID;
                    if (GUILayout.Button("X", EditorStyles.miniButton, GUILayout.Width(22f))) remove = subzone.ID;
                }
                finally { EditorGUILayout.EndHorizontal(); }
            }
            if (remove != 0 && EditorUtility.DisplayDialog("Delete subzone",
                $"Delete '{document.FindSubzone(zone.ID, remove).Name}' and unassign its painted area?", "Delete", "Cancel"))
            {
                document.RemoveSubzone(zone.ID, remove);
                if (_zoneSelectedSub == remove) _zoneSelectedSub = 0;
                RebuildZoneOverlay();
            }
            if (GUILayout.Button("Add subzone"))
            {
                var subzone = document.AddSubzone(zone.ID, $"Subzone {_zoneDocument.Subzones.Count + 1}");
                if (subzone == null) _zoneError = "All 255 subzone IDs of this zone are in use.";
                else _zoneSelectedSub = subzone.ID;
            }
        }

        private void DrawZoneDiagnostics()
        {
            var document = _zoneDocument;
            if (document == null)
            {
                EditorGUILayout.HelpBox("No zone document is open.", MessageType.Info);
                return;
            }
            if (_zoneCountVersion != document.Version && GUIUtility.hotControl == 0)
            {
                _zoneCounts = document.CountNodes();
                _zoneCountVersion = document.Version;
            }
            var area = document.SpacingX * document.SpacingZ / 1000000d;
            DrawInspectorHeading("Coverage");
            DrawInspectorMetric("Zones", $"{document.Zones.Count:N0}");
            DrawInspectorMetric("Subzones", $"{document.Subzones.Count:N0}");
            var assigned = 0;
            foreach (var count in _zoneCounts.Values) assigned += count;
            DrawInspectorMetric("Nodes with a zone", $"{assigned:N0} of {document.Nodes.Length:N0}");
            DrawInspectorHeading("Area");
            foreach (var zone in document.Zones)
            {
                var zoneTotal = 0;
                foreach (var pair in _zoneCounts)
                    if (pair.Key / 256 == zone.ID) zoneTotal += pair.Value;
                DrawInspectorMetric($"{zone.Name} (R {zone.ID})", zoneTotal == 0 ? "Not painted" : $"{zoneTotal * area:N1} km²");
                foreach (var subzone in document.Subzones)
                {
                    if (subzone.ZoneID != zone.ID) continue;
                    _zoneCounts.TryGetValue(zone.ID * 256 + subzone.ID, out var count);
                    DrawInspectorMetric($"    {subzone.Name} (G {subzone.ID}, B {subzone.MusicID}, A {subzone.EnvironmentID})",
                        count == 0 ? "Not painted" : $"{count * area:N1} km²");
                }
            }
        }
    }
}
