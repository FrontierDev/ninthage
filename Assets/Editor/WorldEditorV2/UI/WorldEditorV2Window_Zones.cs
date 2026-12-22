using System;
using System.Collections.Generic;
using System.IO;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
        private ZoneDocument _zoneDocument;
        private string _zoneError, _zoneStatus;
        private bool _zoneBlocked, _zoneSaved;
        private int _zoneSavedVersion, _zoneSelected, _zoneSelectedSub;
        private static readonly string[] ZONE_PAINT_MODES = { "Subzone (all channels)", "Zone only", "Music ID only", "Environment ID only", "Erase" };
        private bool _paintZones, _showZones = true;
        private int _zoneBrushMode, _zoneBrushValue = 1;
        private float _zoneBrushRadius = 512f;
        private Texture2D _zoneOverlay;
        private Color32[] _zoneBlock;
        private static readonly string[] ZONE_VIEWS = { "Zone / subzone", "Music ID", "Environment ID", "Hand-edited nodes" };
        private int _zoneView;
        private bool _showZoneLabels = true;
        private readonly List<(string Name, bool IsZone, double X, double Z)> _zoneLabels = new();
        private ZoneDocument _zoneLabelDocument, _zoneCountDocument;
        private int _zoneLabelVersion = -1, _zoneCountVersion = -1;
        private Dictionary<int, int> _zoneCounts;
        private GUIStyle _zoneZoneStyle, _zoneSubzoneStyle;
        private enum ZoneTool { None, AddMarker, SelectMarker, MoveMarker }
        private ZoneTool _zoneTool;
        private ZoneDocument.Marker _zoneSelectedMarker;
        private ZoneDocument _zoneLockDocument;
        private int _zoneLockVersion = -1, _zoneLockCount;
        private bool _zoneEstimatePending;
        private float _zoneBarrierStrength = 1f;
        private int _zoneSmoothing = 2;
        private ZoneEstimator.Result _zoneEstimate;
        private Texture2D _zoneEstimateOverlay;
        private int _zoneEstimateToken;
        private bool ZoneEstimateReady => ZoneStage && _zoneDocument != null && EdenCurrent && MorphologyCurrent
            && _morphology != null && _zoneDocument.Markers.Count > 0;

        private bool ZoneStage => _selectedStage == PipelineStage.Zones;
        private bool ZoneDirty => _zoneDocument != null && _zoneDocument.Version != _zoneSavedVersion;
        private Texture2D ZoneBasePreview => EdenCurrent ? _edenPreview : null;
        private bool ZonePaintReady => ZoneStage && _inspectorTab == 0 && _paintZones && _zoneDocument != null
            && EdenCurrent && !IsBusy && !EditorApplication.isPlayingOrWillChangePlaymode
            && (_zoneBrushMode == (int)ZoneDocument.PaintMode.Subzone ? _zoneDocument.FindSubzone(_zoneSelected, _zoneSelectedSub) != null
                : _zoneBrushMode != (int)ZoneDocument.PaintMode.Zone || _zoneDocument.FindZone(_zoneSelected) != null);

        private void ReleaseZones()
        {
            if (_zoneOverlay != null) DestroyImmediate(_zoneOverlay);
            _zoneOverlay = null; _zoneBlock = null; _paintZones = false;
            _zoneTool = ZoneTool.None; _zoneSelectedMarker = null;
            DiscardZoneEstimate();
            _zoneDocument = null;
            _zoneError = _zoneStatus = null;
            _zoneBlocked = _zoneSaved = false;
            _zoneSavedVersion = _zoneSelected = _zoneSelectedSub = 0;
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
            }
            catch (Exception exception)
            {
                _zoneDocument = null;
                _zoneBlocked = true;
                _zoneError = exception.Message;
            }
            RefreshZoneOverlay();
        }

        private void RefreshZoneOverlay()
        {
            try { RebuildZoneOverlay(); }
            catch (Exception exception) { _zoneError = exception.Message; }
        }

        private void RebuildZoneOverlay()
        {
            if (_zoneOverlay != null) DestroyImmediate(_zoneOverlay);
            _zoneOverlay = null;
            if (_zoneDocument == null) return;
            var document = _zoneDocument;
            if (document.Width > SystemInfo.maxTextureSize || document.Depth > SystemInfo.maxTextureSize)
                throw new NotSupportedException("Zone overlay exceeds graphics device texture limit.");
            var pixels = new Color32[document.Nodes.Length];
            for (var i = 0; i < pixels.Length; i++) pixels[i] = ZoneNodeColour(document.Nodes[i], document.Locks[i]);
            _zoneOverlay = new Texture2D(document.Width, document.Depth, TextureFormat.RGBA32, false, true)
            { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            _zoneOverlay.SetPixels32(pixels);
            _zoneOverlay.Apply(false, false);
        }

        private Color32 ZoneNodeColour(Color32 node, byte locked)
            => _zoneView == 3 ? (locked != 0 ? new Color32(255, 255, 255, 150) : default)
                : _zoneView == 1 ? ZoneDocument.DisplayColour(node.b, 0)
                : _zoneView == 2 ? ZoneDocument.DisplayColour(node.a, 0)
                : ZoneDocument.DisplayColour(node.r, node.g);

        private void UpdateZoneOverlay(int x0, int z0, int x1, int z1)
        {
            var document = _zoneDocument;
            var width = x1 - x0 + 1; var height = z1 - z0 + 1;
            if (_zoneBlock == null || _zoneBlock.Length != width * height) _zoneBlock = new Color32[width * height];
            for (var z = z0; z <= z1; z++)
                for (var x = x0; x <= x1; x++)
                {
                    var node = document.Nodes[z * document.Width + x];
                    _zoneBlock[(z - z0) * width + x - x0] = ZoneNodeColour(node, document.Locks[z * document.Width + x]);
                }
            _zoneOverlay.SetPixels32(x0, z0, width, height, _zoneBlock);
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

        private void SyncZoneUnsaved()
        {
            if (hasUnsavedChanges != ZoneDirty) hasUnsavedChanges = ZoneDirty;
        }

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

        private void DrawZoneOverlay(Func<double, double, Vector2> toGUI)
        {
            var document = _zoneDocument;
            if (document == null) return;
            if (_showZoneLabels && Event.current.type == EventType.Repaint && GUIUtility.hotControl == 0
                && (!ReferenceEquals(_zoneLabelDocument, document) || _zoneLabelVersion != document.Version))
            {
                _zoneLabelDocument = document; _zoneLabelVersion = document.Version;
                RebuildZoneLabels(document);
            }
            if (Event.current.type != EventType.Repaint) return;
            _zoneZoneStyle ??= new GUIStyle(EditorStyles.boldLabel)
            { fontSize = 13, alignment = TextAnchor.MiddleCenter, normal = { textColor = Color.white } };
            _zoneSubzoneStyle ??= new GUIStyle(EditorStyles.label)
            { fontSize = 10, alignment = TextAnchor.MiddleCenter, normal = { textColor = Color.white } };
            if (_showZoneLabels)
            foreach (var label in _zoneLabels)
            {
                var p = toGUI(label.X, label.Z);
                if (!float.IsFinite(p.x) || !float.IsFinite(p.y)) continue;
                var style = label.IsZone ? _zoneZoneStyle : _zoneSubzoneStyle;
                var rect = new Rect(p.x - 100f, p.y - 10f, 200f, 20f);
                var colour = style.normal.textColor;
                style.normal.textColor = Color.black;
                GUI.Label(new Rect(rect.x + 1f, rect.y + 1f, rect.width, rect.height), label.Name, style);
                style.normal.textColor = colour;
                GUI.Label(rect, label.Name, style);
            }
            if (_showZones) DrawZoneMarkers(toGUI);
        }

        private void DrawZoneMarkers(Func<double, double, Vector2> toGUI)
        {
            foreach (var marker in _zoneDocument.Markers)
            {
                var p = toGUI(marker.X, marker.Z);
                if (!float.IsFinite(p.x) || !float.IsFinite(p.y)) continue;
                var size = marker == _zoneSelectedMarker ? 12f : 8f;
                var diamond = new[]
                {
                    new Vector3(p.x, p.y - size), new Vector3(p.x + size, p.y),
                    new Vector3(p.x, p.y + size), new Vector3(p.x - size, p.y)
                };
                var fill = (Color)ZoneDocument.DisplayColour(marker.ZoneID, 0);
                fill.a = 1f;
                using (new Handles.DrawingScope(fill)) Handles.DrawAAConvexPolygon(diamond);
                using (new Handles.DrawingScope(Color.white))
                    Handles.DrawAAPolyLine(2f, diamond[0], diamond[1], diamond[2], diamond[3], diamond[0]);
            }
        }

        private void ZoneMapClick(double x, double z, double metresPerPoint)
        {
            if (_zoneDocument == null || !EdenCurrent || IsBusy || EditorApplication.isPlayingOrWillChangePlaymode
                || _inspectorTab != 0) return;
            try
            {
                switch (_zoneTool)
                {
                    case ZoneTool.AddMarker:
                        if (_zoneDocument.FindZone(_zoneSelected) == null) return;
                        var added = _zoneDocument.AddMarker(_zoneSelected, x, z);
                        if (added == null) _zoneError = "All " + ZoneDocument.MAX_MARKERS + " markers are in use.";
                        else { _zoneError = null; _zoneSelectedMarker = added; DiscardZoneEstimate(); }
                        break;
                    case ZoneTool.SelectMarker:
                        _zoneSelectedMarker = null;
                        var best = 12d * metresPerPoint; best *= best;
                        foreach (var marker in _zoneDocument.Markers)
                        {
                            var distance = (marker.X - x) * (marker.X - x) + (marker.Z - z) * (marker.Z - z);
                            if (distance > best) continue;
                            best = distance; _zoneSelectedMarker = marker;
                        }
                        break;
                    case ZoneTool.MoveMarker:
                        if (_zoneSelectedMarker == null) return;
                        _zoneDocument.MoveMarker(_zoneSelectedMarker, x, z);
                        DiscardZoneEstimate();
                        _zoneTool = ZoneTool.SelectMarker;
                        break;
                }
                Repaint();
            }
            catch (Exception exception) { _zoneError = exception.Message; }
        }

        private void RebuildZoneLabels(ZoneDocument document)
        {
            _zoneLabels.Clear();
            var count = new long[256 * 256];
            var sumX = new double[256 * 256];
            var sumZ = new double[256 * 256];
            var zoneCount = new long[256];
            var zoneX = new double[256];
            var zoneZ = new double[256];
            var nodes = document.Nodes;
            for (var z = 0; z < document.Depth; z++)
                for (var x = 0; x < document.Width; x++)
                {
                    var node = nodes[z * document.Width + x];
                    if (node.r == 0) continue;
                    zoneCount[node.r]++; zoneX[node.r] += x; zoneZ[node.r] += z;
                    if (node.g == 0) continue;
                    var key = node.r * 256 + node.g;
                    count[key]++; sumX[key] += x; sumZ[key] += z;
                }
            foreach (var zone in document.Zones)
                if (zoneCount[zone.ID] > 0)
                    _zoneLabels.Add((zone.Name, true, document.MinX + zoneX[zone.ID] / zoneCount[zone.ID] * document.SpacingX,
                        document.MinZ + zoneZ[zone.ID] / zoneCount[zone.ID] * document.SpacingZ));
            foreach (var subzone in document.Subzones)
            {
                var key = subzone.ZoneID * 256 + subzone.ID;
                if (count[key] > 0)
                    _zoneLabels.Add((subzone.Name, false, document.MinX + sumX[key] / count[key] * document.SpacingX,
                        document.MinZ + sumZ[key] / count[key] * document.SpacingZ));
            }
        }

        private static string ZoneArea(long nodes, ZoneDocument document)
            => nodes == 0 ? "Not painted" : $"{nodes * document.SpacingX * document.SpacingZ / 1000000d:F2} km²";

        private void DrawZoneDiagnostics()
        {
            var document = _zoneDocument;
            if (document == null)
            {
                EditorGUILayout.HelpBox("No zone document is open.", MessageType.Info);
                return;
            }
            if (GUIUtility.hotControl == 0
                && (!ReferenceEquals(_zoneCountDocument, document) || _zoneCountVersion != document.Version || _zoneCounts == null))
            {
                _zoneCountDocument = document; _zoneCountVersion = document.Version;
                _zoneCounts = document.CountNodes();
            }
            if (_zoneCounts == null) return;
            long withZone = 0;
            foreach (var pair in _zoneCounts) withZone += pair.Value;
            DrawInspectorHeading("Coverage");
            DrawInspectorMetric("Zones", $"{document.Zones.Count:N0}");
            DrawInspectorMetric("Subzones", $"{document.Subzones.Count:N0}");
            DrawInspectorMetric("Nodes with a zone", $"{withZone:N0} of {document.Nodes.Length:N0}");
            DrawInspectorHeading("Area");
            foreach (var zone in document.Zones)
            {
                long total = 0;
                foreach (var pair in _zoneCounts)
                    if (pair.Key / 256 == zone.ID) total += pair.Value;
                DrawInspectorMetric($"{zone.Name} (R {zone.ID})", ZoneArea(total, document));
                EditorGUI.indentLevel++;
                foreach (var subzone in document.Subzones)
                {
                    if (subzone.ZoneID != zone.ID) continue;
                    _zoneCounts.TryGetValue(zone.ID * 256 + subzone.ID, out var nodes);
                    DrawInspectorMetric($"{subzone.Name} (G {subzone.ID}, B {subzone.MusicID}, A {subzone.EnvironmentID})",
                        ZoneArea(nodes, document));
                }
                EditorGUI.indentLevel--;
            }
        }

        private void ExportZones()
        {
            var document = _zoneDocument;
            Texture2D texture = null;
            try
            {
                texture = new Texture2D(document.Width, document.Depth, TextureFormat.RGBA32, false, true);
                texture.SetPixels32(document.Nodes);
                var path = ZoneStore.ExportPath(document.SourceKey);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllBytes(path, texture.EncodeToPNG());
                _zoneError = null;
                _zoneStatus = $"Exported {document.Width} × {document.Depth} raster to {path}.";
            }
            catch (Exception exception) { _zoneError = exception.Message; }
            finally { if (texture != null) DestroyImmediate(texture); }
        }
        private static void DrawZoneSwatch(int zoneID, int subzoneID)
        {
            var rect = GUILayoutUtility.GetRect(16f, 16f, GUILayout.Width(16f), GUILayout.Height(16f));
            var colour = (Color)ZoneDocument.DisplayColour(zoneID, subzoneID);
            colour.a = 1f;
            EditorGUI.DrawRect(rect, colour);
        }

        private void DiscardZoneEstimate()
        {
            _zoneEstimateToken++;
            _zoneEstimate = null;
            if (_zoneEstimateOverlay != null) DestroyImmediate(_zoneEstimateOverlay);
            _zoneEstimateOverlay = null;
        }

        private void QueueZoneEstimate()
        {
            if (!ZoneEstimateReady || IsBusy || EditorApplication.isPlayingOrWillChangePlaymode) return;
            var document = _zoneDocument;
            var morphology = _morphology;
            var settings = new ZoneEstimator.Settings(_zoneBarrierStrength, _zoneSmoothing);
            var version = document.Version;
            var token = ++_zoneEstimateToken;
            _zoneEstimatePending = true;
            _viewport?.CancelInteraction();
            EditorApplication.delayCall += () =>
            {
                if (this == null) return;
                try
                {
                    if (!_zoneEstimatePending || token != _zoneEstimateToken || !ReferenceEquals(document, _zoneDocument)
                        || !ReferenceEquals(morphology, _morphology) || document.Version != version
                        || EditorApplication.isPlayingOrWillChangePlaymode) return;
                    var result = ZoneEstimator.Estimate(morphology, document, settings);
                    var pixels = new Color32[result.Zones.Length];
                    for (var i = 0; i < pixels.Length; i++)
                    {
                        if (result.Zones[i] == 0) continue;
                        pixels[i] = ZoneDocument.DisplayColour(result.Zones[i], 0);
                        pixels[i].a = 110;
                    }
                    var overlay = new Texture2D(document.Width, document.Depth, TextureFormat.RGBA32, false, true)
                    { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                    overlay.SetPixels32(pixels);
                    overlay.Apply(false, false);
                    if (_zoneEstimateOverlay != null) DestroyImmediate(_zoneEstimateOverlay);
                    _zoneEstimate = result;
                    _zoneEstimateOverlay = overlay;
                    _zoneError = null;
                }
                catch (Exception exception) { _zoneError = exception.Message; }
                finally { _zoneEstimatePending = false; Repaint(); }
            };
        }

        private void ApplyZoneEstimate()
        {
            var document = _zoneDocument;
            var zones = _zoneEstimate.Zones;
            var hasMarker = new bool[ZoneDocument.MAX_ID + 1];
            foreach (var marker in document.Markers) hasMarker[marker.ZoneID] = true;
            var kept = 0;
            for (var i = 0; i < zones.Length; i++)
                if (document.Locks[i] != 0 && zones[i] != document.Nodes[i].r && (zones[i] != 0 || hasMarker[document.Nodes[i].r]))
                    kept++;
            var before = (Color32[])document.Nodes.Clone();
            var changedNodes = 0;
            if (document.ApplyEstimate(zones, out var x0, out var z0, out var x1, out var z1))
            {
                UpdateZoneOverlay(x0, z0, x1, z1);
                for (var i = 0; i < before.Length; i++)
                    if (before[i].r != document.Nodes[i].r) changedNodes++;
            }
            DiscardZoneEstimate();
            _zoneError = null;
            _zoneStatus = $"Applied estimate: {changedNodes:N0} nodes changed, {kept:N0} locked nodes kept.";
        }

        private void DrawZoneToolButton(string label, ZoneTool tool)
        {
            var on = GUILayout.Toggle(_zoneTool == tool, label, "Button");
            if (on == (_zoneTool == tool)) return;
            _zoneTool = on ? tool : ZoneTool.None;
            if (on) _paintZones = false;
            _viewport?.CancelInteraction();
        }

        private void DrawZoneControls()
        {
            if (_zoneBlocked)
            {
                EditorGUILayout.HelpBox("The saved zone document could not be opened. Saving is disabled.", MessageType.Warning);
                if (GUILayout.Button("Discard saved zones and start empty")
                    && EditorUtility.DisplayDialog("Discard saved zones",
                        "Discard the saved zone file and start with an empty document?", "Discard", "Cancel"))
                {
                    ReleaseZones();
                    var key = AzgaarEnvironmentalFields.TerrainKey(_provider.SourcePath);
                    _zoneDocument = new ZoneDocument(_provider.Definition, key);
                    _zoneSavedVersion = _zoneDocument.Version;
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
            if (_zoneSelected != 0 && document.FindZone(_zoneSelected) == null) _zoneSelected = _zoneSelectedSub = 0;
            if (_zoneSelectedSub != 0 && document.FindSubzone(_zoneSelected, _zoneSelectedSub) == null) _zoneSelectedSub = 0;
            if (_zoneSelectedMarker != null)
            {
                var present = false;
                foreach (var marker in document.Markers) present |= marker == _zoneSelectedMarker;
                if (!present) _zoneSelectedMarker = null;
            }

            using (new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode))
            {
                DrawInspectorHeading("Zones");
                var removeZone = 0;
                for (var i = 0; i < document.Zones.Count; i++)
                {
                    var zone = document.Zones[i];
                    EditorGUILayout.BeginHorizontal();
                    DrawZoneSwatch(zone.ID, 0);
                    var name = EditorGUILayout.DelayedTextField(zone.Name);
                    if (name != zone.Name) document.Rename(zone, name);
                    EditorGUILayout.LabelField("R " + zone.ID, GUILayout.Width(40f));
                    var selected = GUILayout.Toggle(_zoneSelected == zone.ID, "Select", "Button", GUILayout.Width(52f));
                    if (selected && _zoneSelected != zone.ID) { _zoneSelected = zone.ID; _zoneSelectedSub = 0; }
                    if (GUILayout.Button("X", GUILayout.Width(22f))) removeZone = zone.ID;
                    EditorGUILayout.EndHorizontal();
                }
                if (removeZone != 0 && EditorUtility.DisplayDialog("Delete zone",
                    "Delete this zone, its subzones and all painting that uses them?", "Delete", "Cancel"))
                {
                    document.RemoveZone(removeZone);
                    DiscardZoneEstimate();
                    RefreshZoneOverlay();
                    if (_zoneSelected == removeZone) _zoneSelected = _zoneSelectedSub = 0;
                }
                if (GUILayout.Button("Add zone"))
                {
                    var added = document.AddZone("Zone " + (document.Zones.Count + 1));
                    if (added == null) _zoneError = "All 255 zone IDs are in use.";
                    else { _zoneError = null; _zoneSelected = added.ID; _zoneSelectedSub = 0; }
                }

                var selectedZone = document.FindZone(_zoneSelected);
                if (selectedZone == null)
                {
                    DrawInspectorHeading("Subzones");
                    EditorGUILayout.LabelField("Select a zone to edit its subzones.", EditorStyles.wordWrappedMiniLabel);
                }
                else
                {
                    DrawInspectorHeading("Subzones of " + selectedZone.Name);
                    EditorGUILayout.BeginHorizontal();
                    GUILayout.Space(20f);
                    EditorGUILayout.LabelField("Name");
                    EditorGUILayout.LabelField("Music", GUILayout.Width(44f));
                    EditorGUILayout.LabelField("Env", GUILayout.Width(44f));
                    GUILayout.Space(78f);
                    EditorGUILayout.EndHorizontal();
                    var removeSubzone = 0;
                    for (var i = 0; i < document.Subzones.Count; i++)
                    {
                        var subzone = document.Subzones[i];
                        if (subzone.ZoneID != selectedZone.ID) continue;
                        EditorGUILayout.BeginHorizontal();
                        DrawZoneSwatch(subzone.ZoneID, subzone.ID);
                        var name = EditorGUILayout.DelayedTextField(subzone.Name);
                        if (name != subzone.Name) document.Rename(subzone, name);
                        var music = EditorGUILayout.IntField(subzone.MusicID, GUILayout.Width(44f));
                        if (music != subzone.MusicID) document.SetMusic(subzone, music);
                        var environment = EditorGUILayout.IntField(subzone.EnvironmentID, GUILayout.Width(44f));
                        if (environment != subzone.EnvironmentID) document.SetEnvironment(subzone, environment);
                        var selected = GUILayout.Toggle(_zoneSelectedSub == subzone.ID, "Select", "Button", GUILayout.Width(52f));
                        if (selected && _zoneSelectedSub != subzone.ID) _zoneSelectedSub = subzone.ID;
                        if (GUILayout.Button("X", GUILayout.Width(22f))) removeSubzone = subzone.ID;
                        EditorGUILayout.EndHorizontal();
                    }
                    if (removeSubzone != 0 && EditorUtility.DisplayDialog("Delete subzone",
                        "Delete this subzone and all painting that uses it?", "Delete", "Cancel"))
                    {
                        document.RemoveSubzone(selectedZone.ID, removeSubzone);
                        RefreshZoneOverlay();
                        if (_zoneSelectedSub == removeSubzone) _zoneSelectedSub = 0;
                    }
                    if (GUILayout.Button("Add subzone"))
                    {
                        var added = document.AddSubzone(selectedZone.ID, "Subzone " + (document.Subzones.Count + 1));
                        if (added == null) _zoneError = "All 255 subzone IDs of this zone are in use.";
                        else { _zoneError = null; _zoneSelectedSub = added.ID; }
                    }
                }

                DrawInspectorHeading("Markers");
                if (selectedZone == null)
                    EditorGUILayout.LabelField("Select a zone to place markers for it.", EditorStyles.wordWrappedMiniLabel);
                else
                {
                    EditorGUILayout.BeginHorizontal();
                    DrawZoneToolButton("Add", ZoneTool.AddMarker);
                    DrawZoneToolButton("Select", ZoneTool.SelectMarker);
                    DrawZoneToolButton("Move", ZoneTool.MoveMarker);
                    EditorGUILayout.EndHorizontal();
                    ZoneDocument.Marker removeMarker = null;
                    var index = 0;
                    foreach (var marker in document.Markers)
                    {
                        if (marker.ZoneID != selectedZone.ID) continue;
                        EditorGUILayout.BeginHorizontal();
                        EditorGUILayout.LabelField($"{++index}: {marker.X:F0}, {marker.Z:F0}", GUILayout.Width(110f));
                        var reach = GUILayout.HorizontalSlider(marker.Reach, ZoneDocument.MIN_REACH, ZoneDocument.MAX_REACH);
                        if (reach != marker.Reach) { document.SetReach(marker, reach); DiscardZoneEstimate(); }
                        EditorGUILayout.LabelField($"{marker.Reach:F0} m", GUILayout.Width(60f));
                        if (GUILayout.Toggle(_zoneSelectedMarker == marker, "Select", "Button", GUILayout.Width(52f)))
                            _zoneSelectedMarker = marker;
                        if (GUILayout.Button("X", GUILayout.Width(22f))) removeMarker = marker;
                        EditorGUILayout.EndHorizontal();
                    }
                    if (removeMarker != null)
                    {
                        document.RemoveMarker(removeMarker);
                        DiscardZoneEstimate();
                        if (_zoneSelectedMarker == removeMarker) _zoneSelectedMarker = null;
                    }
                }
                EditorGUILayout.LabelField("Markers drive the zone estimate; reach limits how far the estimate travels over flat ground from the marker.", EditorStyles.wordWrappedMiniLabel);

                DrawInspectorHeading("Estimate");
                if (!MorphologyCurrent)
                    EditorGUILayout.HelpBox("Build morphology in the Hydrology stage first.", MessageType.Info);
                else if (document.Markers.Count == 0)
                    EditorGUILayout.HelpBox("Place at least one marker to estimate zones.", MessageType.Info);
                var barrier = EditorGUILayout.Slider("Barrier strength", _zoneBarrierStrength, 0.25f, 4f);
                var smoothing = EditorGUILayout.IntSlider("Smoothing (cells)", _zoneSmoothing, 0, 4);
                if (barrier != _zoneBarrierStrength || smoothing != _zoneSmoothing)
                {
                    _zoneBarrierStrength = barrier; _zoneSmoothing = smoothing;
                    DiscardZoneEstimate();
                }
                using (new EditorGUI.DisabledScope(!ZoneEstimateReady || IsBusy))
                    if (GUILayout.Button("Estimate zones")) QueueZoneEstimate();
                using (new EditorGUI.DisabledScope(_zoneEstimate == null || IsBusy))
                {
                    if (GUILayout.Button("Apply estimate")) ApplyZoneEstimate();
                    if (GUILayout.Button("Discard estimate")) DiscardZoneEstimate();
                }
                if (_zoneEstimate != null && _zoneEstimate.Markers.Count == document.Markers.Count)
                    for (var i = 0; i < document.Markers.Count; i++)
                    {
                        var report = _zoneEstimate.Markers[i];
                        var zone = document.FindZone(document.Markers[i].ZoneID);
                        var area = report.Nodes * document.SpacingX * document.SpacingZ / 1000000d;
                        var status = !report.Valid ? "Invalid: no land near marker"
                            : report.Snapped ? "Moved to nearest land"
                            : report.ReachLimited ? "Stopped at reach — raise reach to extend"
                            : "Bounded by terrain or neighbouring zones";
                        DrawInspectorMetric($"{zone?.Name} (marker {i + 1}): {area:F2} km²", status);
                    }
                EditorGUILayout.LabelField("Subzones are never estimated. Fine-tune edges with Zone only and Erase; hand-edited nodes are kept when you re-estimate.", EditorStyles.wordWrappedMiniLabel);

                DrawInspectorHeading("Paint");
                var painting = EditorGUILayout.Toggle("Paint zones", _paintZones);
                if (painting != _paintZones)
                {
                    _paintZones = painting;
                    if (painting) _zoneTool = ZoneTool.None;
                    _viewport?.CancelInteraction();
                }
                _zoneBrushMode = EditorGUILayout.Popup("Mode", _zoneBrushMode, ZONE_PAINT_MODES);
                if (_zoneBrushMode == (int)ZoneDocument.PaintMode.Music || _zoneBrushMode == (int)ZoneDocument.PaintMode.Environment)
                    _zoneBrushValue = EditorGUILayout.IntSlider(_zoneBrushMode == (int)ZoneDocument.PaintMode.Music ? "Music ID" : "Environment ID",
                        _zoneBrushValue, 0, ZoneDocument.MAX_ID);
                _zoneBrushRadius = EditorGUILayout.Slider("Radius (m)", _zoneBrushRadius, 32f, 8192f);
                if (_paintZones && !ZonePaintReady)
                    EditorGUILayout.HelpBox(_zoneBrushMode == (int)ZoneDocument.PaintMode.Subzone ? "Select a subzone to paint with." : "Select a zone to paint with.", MessageType.Info);
                EditorGUILayout.LabelField("Subzone writes zone, subzone, music and environment IDs; Zone sets the zone and clears the subzone; Music and Environment write one ID; Erase clears every channel.", EditorStyles.wordWrappedMiniLabel);
                DrawInspectorHeading("Display");
                _showZones = EditorGUILayout.ToggleLeft("Show zone overlay", _showZones);
                var view = EditorGUILayout.Popup("Channel", _zoneView, ZONE_VIEWS);
                if (view != _zoneView) { _zoneView = view; RefreshZoneOverlay(); }
                _showZoneLabels = EditorGUILayout.ToggleLeft("Show labels", _showZoneLabels);

                DrawInspectorHeading("Document");
                if (GUIUtility.hotControl == 0 && (!ReferenceEquals(_zoneLockDocument, document) || _zoneLockVersion != document.Version))
                {
                    _zoneLockDocument = document; _zoneLockVersion = document.Version;
                    _zoneLockCount = 0;
                    foreach (var value in document.Locks) _zoneLockCount += value;
                }
                EditorGUILayout.LabelField(ZoneDirty ? "Unsaved changes." : _zoneSaved ? "Saved." : "Not yet saved.");
                if (!string.IsNullOrEmpty(_zoneStatus) && !ZoneDirty)
                    EditorGUILayout.LabelField(_zoneStatus, EditorStyles.wordWrappedMiniLabel);
                if (GUILayout.Button("Clear all painting")
                    && EditorUtility.DisplayDialog("Clear all painting", "Clear every painted node?", "Clear", "Cancel")
                    && document.ClearPainting())
                    RefreshZoneOverlay();
                if (GUILayout.Button("Clear hand-edit locks")
                    && EditorUtility.DisplayDialog("Clear hand-edit locks", "Allow later estimates to overwrite hand-set nodes?", "Clear", "Cancel"))
                    if (document.ClearLocks()) RefreshZoneOverlay();
                EditorGUILayout.LabelField($"Hand-edit locked nodes: {_zoneLockCount:N0}", EditorStyles.wordWrappedMiniLabel);
                using (new EditorGUI.DisabledScope(!_zoneSaved || ZoneDirty))
                    if (GUILayout.Button("Export RGBA raster (PNG)")) ExportZones();
                using (new EditorGUI.DisabledScope(!ZoneDirty))
                {
                    if (GUILayout.Button("Save zones")) SaveZones();
                    if (GUILayout.Button("Revert to saved")
                        && EditorUtility.DisplayDialog("Revert zones", "Discard unsaved zone changes?", "Revert", "Cancel"))
                        OpenZones();
                }
                EditorGUILayout.LabelField($"Raster: {document.Width} × {document.Depth} nodes, {document.SpacingX:F1} × {document.SpacingZ:F1} m. "
                    + "Channels: R zone, G subzone, B music ID, A environment ID; 0 is unassigned. "
                    + "Saved to " + ZoneStore.StorePath(document.SourceKey) + ".", EditorStyles.wordWrappedMiniLabel);
            }
        }
    }
}
