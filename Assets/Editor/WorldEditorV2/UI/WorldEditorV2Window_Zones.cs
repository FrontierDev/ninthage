using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
        private readonly List<int> _zoneMultiSelection = new();
        private int _zoneMergeKeep;
        private static readonly string[] ZONE_PAGES = { "Zones", "Subzones", "Review" };
        private int _zonePage;
        private bool _showZones = true;
        private int _zoneBrushValue = 1;
        private float _zoneBrushRadius = 512f;
        private float _zoneOverlayOpacity = 0.6f;
        private bool _zoneOverlayOpacityDirty;
        private Texture2D _zoneOverlay;
        private Color32[] _zoneBlock;
        private static readonly string[] ZONE_VIEWS = { "Zone / subzone", "Music ID", "Environment ID", "Hand-edited nodes", "Boundary strength (last estimate)", "Walkable ground" };
        private int _zoneView;
        private bool _showZoneLabels = true;
        private readonly List<(string Name, bool IsZone, double X, double Z)> _zoneLabels = new();
        private ZoneDocument _zoneLabelDocument, _zoneCountDocument;
        private int _zoneLabelVersion = -1, _zoneCountVersion = -1;
        private Dictionary<int, int> _zoneCounts;
        private GUIStyle _zoneZoneStyle, _zoneSubzoneStyle, _zoneAreaStyle;
        private enum ZoneTool { None, PlaceZone, MoveMarker, PaintZone, EraseZone, PaintSubzone, PaintMusic, PaintEnvironment }
        private ZoneTool _zoneTool;
        private ZoneDocument _zoneLockDocument;
        private int _zoneLockVersion = -1, _zoneLockCount;
        private bool _zoneEstimatePending;
        private bool _showZoneSolverSettings, _showZoneReport, _showZoneLegend = true;
        private Vector2 _zoneListScroll, _subzoneListScroll, _zoneLegendScroll;
        private string _zoneFilter = "";
        private int _zoneGenerateMode;
        private ZoneSolver _zoneSolver;
        private WalkableZoning _walkableJob;
        private WalkableZoning.Result _zoneWalkable;
        private WalkableZoning.Settings _walkableSettings = WalkableZoning.Settings.Default;
        private ZoneSolver.Result _zoneEstimate;
        private ZoneSolver.Settings _zoneSolverSettings = ZoneSolver.Settings.Default;
        private ZoneDocument _zoneSolverDocument;
        private int _zoneSolverVersion;
        private Texture2D _zoneEstimateOverlay;
        private Color32[] _zoneEstimateProposed, _zoneEstimatePixels;
        private bool ZoneEstimateReady => ZoneStage && _zoneDocument != null && EdenCurrent
            && AnyPlacedZone(_zoneDocument) && ZoneSolver.AdmissionError(_zoneDocument) == null;

        private bool ZoneStage => _selectedStage == PipelineStage.Zones;
        private bool ZoneDirty => _zoneDocument != null && _zoneDocument.Version != _zoneSavedVersion;
        private Texture2D ZoneBasePreview => EdenCurrent ? _edenPreview : null;
        private bool ZonePaintReady => ZoneStage && _inspectorTab == 0 && ZonePaintTool && _zoneDocument != null
            && EdenCurrent && !IsBusy && !EditorApplication.isPlayingOrWillChangePlaymode
            && (_zoneTool == ZoneTool.PaintSubzone ? _zoneDocument.FindSubzone(_zoneSelected, _zoneSelectedSub) != null
                : _zoneTool != ZoneTool.PaintZone || _zoneDocument.FindZone(_zoneSelected) != null);

        private void ReleaseZones()
        {
            CancelZoneSolver();
            if (_zoneOverlay != null) DestroyImmediate(_zoneOverlay);
            _zoneOverlay = null; _zoneBlock = null;
            _zoneTool = ZoneTool.None;
            DiscardZoneEstimate();
            _zoneDocument = null;
            _zoneError = _zoneStatus = null;
            _zoneBlocked = _zoneSaved = false;
            _zoneSavedVersion = _zoneSelected = _zoneSelectedSub = 0;
            _zoneMultiSelection.Clear();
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
                _zoneGenerateMode = HasZonePainting(_zoneDocument) ? 2 : 0;
                _zoneOverlayOpacity = Mathf.Clamp01(EditorPrefs.GetFloat("WorldEditorV2.ZoneOverlayOpacity", 0.6f));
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
            for (var i = 0; i < pixels.Length; i++) pixels[i] = ZoneNodeColour(document.Nodes, document.Locks, i % document.Width, i / document.Width, document.Width, document.Depth);
            _zoneOverlay = new Texture2D(document.Width, document.Depth, TextureFormat.RGBA32, false, true)
            { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            _zoneOverlay.SetPixels32(pixels);
            _zoneOverlay.Apply(false, false);
        }

        private byte ZoneFill(byte baseAlpha) => (byte)Mathf.Clamp(Mathf.RoundToInt(baseAlpha * _zoneOverlayOpacity / 0.6f), 0, 255);

        private Color32 ZoneNodeColour(Color32[] nodes, byte[] locks, int x, int z, int width, int depth)
        {
            var index = z * width + x;
            var node = nodes[index];
            if (_zoneView == 3) return locks[index] != 0 ? new Color32(255, 255, 255, ZoneFill(150)) : default;
            Color32 colour;
            if (_zoneView == 1) colour = ZoneDocument.DisplayColour(node.b, 0);
            else if (_zoneView == 2) colour = ZoneDocument.DisplayColour(node.a, 0);
            else
            {
                colour = ZoneDocument.DisplayColour(node.r, node.g);
                if (ZoneEdge(nodes, x, z, width, depth)) return ZoneOutline(colour);
            }
            colour.a = ZoneFill(colour.a);
            return colour;
        }

        // An edge node has a zone and a 4-neighbour inside the grid with a different zone.
        private static bool ZoneEdge(Color32[] nodes, int x, int z, int width, int depth)
        {
            var r = nodes[z * width + x].r;
            if (r == 0) return false;
            return x > 0 && nodes[z * width + x - 1].r != r || x < width - 1 && nodes[z * width + x + 1].r != r
                || z > 0 && nodes[(z - 1) * width + x].r != r || z < depth - 1 && nodes[(z + 1) * width + x].r != r;
        }

        private static Color32 ZoneOutline(Color32 colour)
            => new Color32((byte)(colour.r * 0.6f), (byte)(colour.g * 0.6f), (byte)(colour.b * 0.6f), 255);

        private void UpdateZoneOverlay(int x0, int z0, int x1, int z1)
        {
            var document = _zoneDocument;
            x0 = Math.Max(0, x0 - 1); z0 = Math.Max(0, z0 - 1);
            x1 = Math.Min(document.Width - 1, x1 + 1); z1 = Math.Min(document.Depth - 1, z1 + 1);
            var width = x1 - x0 + 1; var height = z1 - z0 + 1;
            if (_zoneBlock == null || _zoneBlock.Length != width * height) _zoneBlock = new Color32[width * height];
            for (var z = z0; z <= z1; z++)
                for (var x = x0; x <= x1; x++)
                {
                    _zoneBlock[(z - z0) * width + x - x0] = ZoneNodeColour(document.Nodes, document.Locks, x, z, document.Width, document.Depth);
                }
            _zoneOverlay.SetPixels32(x0, z0, width, height, _zoneBlock);
            _zoneOverlay.Apply(false, false);
        }

        private void PaintZone(double x, double z)
        {
            if (!ZonePaintReady) return;
            try
            {
                if (!_zoneDocument.Paint(x, z, _zoneBrushRadius, ZoneBrushMode, _zoneSelected,
                    _zoneSelectedSub, _zoneBrushValue, out var x0, out var z0, out var x1, out var z1)) return;
                UpdateZoneOverlay(x0, z0, x1, z1);
                if (_zoneEstimate != null) PaintIntoZoneEstimate(x0, z0, x1, z1);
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
                DrawShadowedLabel(rect, label.Name, style);
            }
            if (_showZones) DrawZoneMarkers(toGUI);
        }

        private static bool AnyPlacedZone(ZoneDocument document)
        {
            foreach (var zone in document.Zones)
                if (zone.Placed) return true;
            return false;
        }

        private static void DrawShadowedLabel(Rect rect, string text, GUIStyle style)
        {
            var colour = style.normal.textColor;
            style.normal.textColor = Color.black;
            GUI.Label(new Rect(rect.x + 1f, rect.y + 1f, rect.width, rect.height), text, style);
            style.normal.textColor = colour;
            GUI.Label(rect, text, style);
        }

        private void DrawZoneMarkers(Func<double, double, Vector2> toGUI)
        {
            foreach (var zone in _zoneDocument.Zones)
            {
                if (!zone.Placed) continue;
                var p = toGUI(zone.MarkerX, zone.MarkerZ);
                if (!float.IsFinite(p.x) || !float.IsFinite(p.y)) continue;
                var selected = _zoneMultiSelection.Contains(zone.ID);
                var size = selected ? 12f : 8f;
                var diamond = new[]
                {
                    new Vector3(p.x, p.y - size), new Vector3(p.x + size, p.y),
                    new Vector3(p.x, p.y + size), new Vector3(p.x - size, p.y)
                };
                var fill = (Color)ZoneDocument.DisplayColour(zone.ID, 0);
                fill.a = 1f;
                using (new Handles.DrawingScope(fill)) Handles.DrawAAConvexPolygon(diamond);
                using (new Handles.DrawingScope(Color.white))
                    Handles.DrawAAPolyLine(2f, diamond[0], diamond[1], diamond[2], diamond[3], diamond[0]);
                if (zone.ID == _zoneSelected)
                {
                    var o = size + 2f;
                    using (new Handles.DrawingScope(Color.white))
                        Handles.DrawAAPolyLine(2f, new Vector3(p.x, p.y - o), new Vector3(p.x + o, p.y),
                            new Vector3(p.x, p.y + o), new Vector3(p.x - o, p.y), new Vector3(p.x, p.y - o));
                }
                DrawShadowedLabel(new Rect(p.x - 100f, p.y - size - 22f, 200f, 20f), zone.Name, _zoneZoneStyle);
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
                    case ZoneTool.PlaceZone:
                        var added = _zoneDocument.AddZone("Zone " + (_zoneDocument.Zones.Count + 1), x, z);
                        if (added == null) _zoneError = "All 255 zone IDs are in use.";
                        else { _zoneError = null; SelectOnlyZone(added.ID); }
                        _zoneTool = ZoneTool.None;
                        DiscardZoneEstimate();
                        break;
                    case ZoneTool.MoveMarker:
                        var moving = _zoneDocument.FindZone(_zoneSelected);
                        if (moving == null) return;
                        _zoneDocument.MoveZone(moving, x, z);
                        _zoneTool = ZoneTool.None;
                        DiscardZoneEstimate();
                        break;
                    default:
                        var best = 12d * metresPerPoint; best *= best;
                        var hit = 0;
                        foreach (var zone in _zoneDocument.Zones)
                        {
                            if (!zone.Placed) continue;
                            var distance = (zone.MarkerX - x) * (zone.MarkerX - x) + (zone.MarkerZ - z) * (zone.MarkerZ - z);
                            if (distance > best) continue;
                            best = distance; hit = zone.ID;
                        }
                        if (hit != 0)
                        {
                            if (EditorGUI.actionKey || Event.current != null && Event.current.shift) ToggleZone(hit);
                            else SelectOnlyZone(hit);
                        }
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

        private void ImportAzgaarStates()
        {
            var document = _zoneDocument;
            var path = EditorUtility.OpenFilePanel("Azgaar full JSON", Path.GetDirectoryName(_provider.SourcePath), "json");
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                var capitals = AzgaarStateImport.Read(path, AppliedEnvironment, _provider.Definition);
                var moves = new List<(ZoneDocument.Zone Zone, AzgaarStateImport.Capital Capital)>();
                var creations = new List<AzgaarStateImport.Capital>();
                var outside = 0; var overLimit = 0;
                var room = ZoneDocument.MAX_ID - document.Zones.Count;
                foreach (var capital in capitals)
                {
                    if (!capital.InsideWorld) { outside++; continue; }
                    ZoneDocument.Zone match = null;
                    foreach (var zone in document.Zones)
                        if (string.Equals(zone.Name.Trim(), capital.StateName.Trim(), StringComparison.OrdinalIgnoreCase)) { match = zone; break; }
                    if (match != null) moves.Add((match, capital));
                    else if (creations.Count < room) creations.Add(capital);
                    else overLimit++;
                }
                var counts = $"Move {moves.Count} existing zone markers.\nCreate {creations.Count} new zones.\n"
                    + $"Skip {outside} outside the world and {overLimit} over the 255-zone limit.";
                var choice = EditorUtility.DisplayDialogComplex("Import Azgaar states",
                    $"{capitals.Count} states found.\n{counts}\n"
                    + "Markers and borders also paints each state's Azgaar territory as its zone, replacing unlocked zone painting. Hand-edited nodes are kept.",
                    "Markers and borders", "Cancel", "Markers only");
                if (choice == 1) return;
                var zoneOfState = new Dictionary<int, byte>();
                foreach (var move in moves)
                {
                    document.MoveZone(move.Zone, move.Capital.X, move.Capital.Z);
                    zoneOfState[move.Capital.StateID] = move.Zone.ID;
                }
                foreach (var capital in creations)
                    zoneOfState[capital.StateID] = document.AddZone(capital.StateName, capital.X, capital.Z).ID;
                DiscardZoneEstimate();
                SelectOnlyZone(0);
                _zoneError = null;
                _zoneStatus = $"Imported Azgaar states: {counts.Replace("\n", " ")}";
                if (choice != 0) return;

                var stateNodes = AzgaarStateImport.ReadStateNodes(path, AppliedEnvironment, _provider.Definition, document, out var unknown);
                var zones = new byte[stateNodes.Length];
                for (var i = 0; i < zones.Length; i++)
                    zones[i] = zoneOfState.TryGetValue(stateNodes[i], out var zoneID) ? zoneID : (byte)0;
                var kept = 0;
                for (var i = 0; i < zones.Length; i++)
                    if (document.Locks[i] != 0 && zones[i] != document.Nodes[i].r) kept++;
                var before = (Color32[])document.Nodes.Clone();
                var painted = 0;
                if (document.ApplyEstimate(zones, out var x0, out var z0, out var x1, out var z1))
                {
                    UpdateZoneOverlay(x0, z0, x1, z1);
                    for (var i = 0; i < before.Length; i++)
                        if (before[i].r != document.Nodes[i].r) painted++;
                }
                _zoneStatus += $" {painted:N0} nodes painted from Azgaar borders, {kept:N0} locked nodes kept, {unknown:N0} cells with unknown states ignored.";
            }
            catch (Exception exception) { _zoneError = exception.Message; }
        }

        private void DiscardZoneEstimate()
        {
            _zoneEstimate = null;
            _zoneWalkable = null;
            if (_zoneEstimateOverlay != null) DestroyImmediate(_zoneEstimateOverlay);
            _zoneEstimateOverlay = null;
            _zoneEstimateProposed = _zoneEstimatePixels = null;
            if (_zoneView >= 4) _zoneView = 0;
        }

        private Color32 ZoneEstimatePixel(Color32[] proposed, int i)
        {
            var document = _zoneDocument;
            if (_zoneEstimate.BandEdge != null && _zoneEstimate.BandEdge[i]) return new Color32(160, 160, 160, 200);
            if (proposed[i].r == 0) return default;
            var pixel = ZoneDocument.DisplayColour(proposed[i].r, 0);
            pixel.a = ZoneFill(110);
            if (_zoneWalkable != null && !_zoneWalkable.Walkable[i])
                pixel = Color32.Lerp(pixel, new Color32(0, 0, 0, pixel.a), 0.6f);
            if (ZoneEdge(proposed, i % document.Width, i / document.Width, document.Width, document.Depth))
                return ZoneOutline(pixel);
            if (_zoneView == 3 && document.Locks[i] != 0)
                return Color32.Lerp(pixel, new Color32(255, 255, 255, ZoneFill(200)), 0.5f);
            return pixel;
        }

        // Painting keeps the unapplied estimate: hand-edited nodes take their painted zone in the preview,
        // exactly as Apply would leave them.
        private void PaintIntoZoneEstimate(int x0, int z0, int x1, int z1)
        {
            if (_zoneWalkable != null) return;
            var document = _zoneDocument;
            var zones = _zoneEstimate.Zones;
            var changed = false;
            for (var z = z0; z <= z1; z++)
                for (var x = x0; x <= x1; x++)
                {
                    var i = z * document.Width + x;
                    var painted = document.Nodes[i].r;
                    if (document.Locks[i] == 0 || zones[i] == painted) continue;
                    foreach (var report in _zoneEstimate.Reports)
                    {
                        if (report.ZoneID == zones[i]) report.Nodes--;
                        if (report.ZoneID == painted) report.Nodes++;
                    }
                    zones[i] = painted;
                    if (_zoneEstimateProposed != null) _zoneEstimateProposed[i].r = painted;
                    changed = true;
                }
            if (!changed || _zoneView >= 4) return;
            var rx0 = Math.Max(0, x0 - 1); var rz0 = Math.Max(0, z0 - 1);
            var rx1 = Math.Min(document.Width - 1, x1 + 1); var rz1 = Math.Min(document.Depth - 1, z1 + 1);
            var width = rx1 - rx0 + 1;
            var block = new Color32[width * (rz1 - rz0 + 1)];
            for (var z = rz0; z <= rz1; z++)
                for (var x = rx0; x <= rx1; x++)
                {
                    var i = z * document.Width + x;
                    _zoneEstimatePixels[i] = ZoneEstimatePixel(_zoneEstimateProposed, i);
                    block[(z - rz0) * width + x - rx0] = _zoneEstimatePixels[i];
                }
            _zoneEstimateOverlay.SetPixels32(rx0, rz0, width, rz1 - rz0 + 1, block);
            _zoneEstimateOverlay.Apply(false, false);
        }

        // The estimate preview: the proposed zones with outlines, or the grey boundary strength of the last run.
        private void RebuildZoneEstimateOverlay()
        {
            var document = _zoneDocument;
            var pixels = new Color32[document.Nodes.Length];
            if (_zoneView == 5)
            {
                for (var i = 0; i < pixels.Length; i++)
                {
                    if (_zoneWalkable.Labels[i] == 0) continue;
                    pixels[i] = _zoneWalkable.Walkable[i] ? new Color32(110, 150, 125, ZoneFill(180)) : new Color32(25, 25, 30, ZoneFill(180));
                }
            }
            else if (_zoneView == 4)
            {
                for (var i = 0; i < pixels.Length; i++)
                {
                    var strength = _zoneEstimate.Boundary[i];
                    if (strength < 0f) continue;
                    var value = (byte)Mathf.RoundToInt(Mathf.Clamp01(strength) * 255f);
                    pixels[i] = new Color32(value, value, value, ZoneFill(180));
                }
            }
            else
            {
                var proposed = new Color32[pixels.Length];
                for (var i = 0; i < proposed.Length; i++) proposed[i].r = _zoneEstimate.Zones[i];
                _zoneEstimateProposed = proposed;
                for (var i = 0; i < pixels.Length; i++) pixels[i] = ZoneEstimatePixel(proposed, i);
            }
            var overlay = new Texture2D(document.Width, document.Depth, TextureFormat.RGBA32, false, true)
            { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            overlay.SetPixels32(pixels);
            overlay.Apply(false, false);
            if (_zoneEstimateOverlay != null) DestroyImmediate(_zoneEstimateOverlay);
            _zoneEstimateOverlay = overlay;
            _zoneEstimatePixels = pixels;
        }

        private void StartZoneSolver(bool refine = false)
        {
            if (!ZoneEstimateReady || refine && ZoneSolver.AdmissionError(_zoneDocument, true) != null || IsBusy || EditorApplication.isPlayingOrWillChangePlaymode) return;
            try
            {
                DiscardZoneEstimate();
                _zoneSolver = new ZoneSolver(_worldEden.Grid, _zoneDocument, _zoneSolverSettings, refine);
                _zoneSolverDocument = _zoneDocument;
                _zoneSolverVersion = _zoneDocument.Version;
                _zoneEstimatePending = true;
                _viewport?.CancelInteraction();
                EditorApplication.update += TickZoneSolver;
                EditorApplication.playModeStateChanged += CancelZoneSolverForPlayMode;
                AssemblyReloadEvents.beforeAssemblyReload += CancelZoneSolver;
            }
            catch (Exception exception)
            {
                _zoneError = exception.Message;
                CancelZoneSolver();
            }
        }

        private void TickZoneSolver()
        {
            try
            {
                if (!ZoneStage || !EdenCurrent || EditorApplication.isPlayingOrWillChangePlaymode
                    || !ReferenceEquals(_zoneSolverDocument, _zoneDocument) || _zoneDocument.Version != _zoneSolverVersion)
                {
                    CancelZoneSolver();
                    return;
                }
                if (_zoneSolver.Step())
                {
                    var result = _zoneSolver.Finish();
                    CancelZoneSolver();
                    _zoneEstimate = result;
                    RebuildZoneEstimateOverlay();
                    _zoneError = null;
                }
                else EditorUtility.DisplayProgressBar("Zone solver", _zoneSolver.Phase, _zoneSolver.Progress);
            }
            catch (Exception exception)
            {
                _zoneError = exception.Message;
                CancelZoneSolver();
            }
            Repaint();
        }

        private void StartWalkableZoning()
        {
            if (!ZoneStage || !EdenCurrent || IsBusy || EditorApplication.isPlayingOrWillChangePlaymode) return;
            try
            {
                DiscardZoneEstimate();
                _walkableJob = new WalkableZoning(_worldEden.Grid, _zoneDocument, _walkableSettings);
                _zoneSolverDocument = _zoneDocument;
                _zoneSolverVersion = _zoneDocument.Version;
                _zoneEstimatePending = true;
                _viewport?.CancelInteraction();
                EditorApplication.update += TickWalkableZoning;
                EditorApplication.playModeStateChanged += CancelZoneSolverForPlayMode;
                AssemblyReloadEvents.beforeAssemblyReload += CancelZoneSolver;
            }
            catch (Exception exception)
            {
                _zoneError = exception.Message;
                CancelZoneSolver();
            }
        }

        private void TickWalkableZoning()
        {
            try
            {
                if (!ZoneStage || !EdenCurrent || EditorApplication.isPlayingOrWillChangePlaymode
                    || !ReferenceEquals(_zoneSolverDocument, _zoneDocument) || _zoneDocument.Version != _zoneSolverVersion)
                {
                    CancelZoneSolver();
                    return;
                }
                if (_walkableJob.Step())
                {
                    var result = _walkableJob.Finish();
                    CancelZoneSolver();
                    var zones = new byte[result.Labels.Length];
                    for (var i = 0; i < zones.Length; i++) zones[i] = (byte)result.Labels[i];
                    var reports = new List<ZoneSolver.ZoneReport>();
                    for (var k = 0; k < result.Regions.Count; k++)
                        reports.Add(new ZoneSolver.ZoneReport { ZoneID = (byte)(k + 1), Valid = true, Nodes = result.Regions[k].Nodes });
                    _zoneEstimate = new ZoneSolver.Result(zones, null, reports, 0, 0, true, null);
                    _zoneWalkable = result;
                    RebuildZoneEstimateOverlay();
                    _zoneError = null;
                }
                else EditorUtility.DisplayProgressBar("Walkable zones", _walkableJob.Phase, _walkableJob.Progress);
            }
            catch (Exception exception)
            {
                _zoneError = exception.Message;
                CancelZoneSolver();
            }
            Repaint();
        }

        // Replaces every zone with the generated ones. A new zone keeps the name of the first existing zone whose marker lies inside it.
        private void ApplyWalkableZones()
        {
            var document = _zoneDocument;
            var result = _zoneWalkable;
            var regions = result.Regions;
            if (!EditorUtility.DisplayDialog("Replace zones",
                $"Replace all {document.Zones.Count} zones, their subzones and hand edits with {regions.Count} generated zones? Use Revert to saved to undo.",
                "Replace", "Cancel")) return;
            DisarmZoneTool();
            var names = new string[regions.Count];
            foreach (var zone in document.Zones)
            {
                if (!zone.Placed) continue;
                var x = Mathf.Clamp((int)Math.Round((zone.MarkerX - document.MinX) / document.SpacingX), 0, document.Width - 1);
                var z = Mathf.Clamp((int)Math.Round((zone.MarkerZ - document.MinZ) / document.SpacingZ), 0, document.Depth - 1);
                var label = result.Labels[z * document.Width + x];
                if (label > 0 && names[label - 1] == null) names[label - 1] = zone.Name;
            }
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in names) if (name != null) used.Add(name);
            var created = new List<(string Name, double X, double Z)>(regions.Count);
            for (var k = 0; k < regions.Count; k++)
            {
                var name = names[k];
                if (name == null)
                {
                    var suffix = k + 1;
                    while (!used.Add("Zone " + suffix)) suffix++;
                    name = "Zone " + suffix;
                }
                var peak = regions[k].PeakNode;
                created.Add((name, document.MinX + peak % document.Width * document.SpacingX,
                    document.MinZ + peak / document.Width * document.SpacingZ));
            }
            var labels = new byte[result.Labels.Length];
            for (var i = 0; i < labels.Length; i++) labels[i] = (byte)result.Labels[i];
            var replaced = document.Zones.Count;
            document.ReplaceZones(labels, created);
            DiscardZoneEstimate();
            RefreshZoneOverlay();
            SelectOnlyZone(0);
            _zoneError = null;
            _zoneStatus = $"Replaced {replaced} zones with {created.Count} generated from walkable ground.";
        }

        private void DrawWalkableSettings()
        {
            var s = _walkableSettings;
            var slope = HydrologySlider("Max walkable slope (°)", s.MaxSlope, 20f, 60f);
            HydrologyCaption("45° matches the NavMesh agent");
            var split = HydrologySlider("Split at passes narrower than (%)", s.SplitRatio * 100f, 30f, 90f);
            var area = HydrologySlider("Minimum zone area (km²)", s.MinZoneArea, 0.5f, 100f);
            if (slope != s.MaxSlope || split != s.SplitRatio * 100f || area != s.MinZoneArea)
            {
                _walkableSettings = new WalkableZoning.Settings(slope, split / 100f, area);
                DiscardZoneEstimate();
            }
            if (HydrologyButton("Reset to defaults"))
            {
                _walkableSettings = WalkableZoning.Settings.Default;
                DiscardZoneEstimate();
            }
        }

        private void DrawWalkableReport(ZoneDocument document)
        {
            var smallest = long.MaxValue; var largest = 0L;
            foreach (var region in _zoneWalkable.Regions)
            {
                smallest = Math.Min(smallest, region.Nodes);
                largest = Math.Max(largest, region.Nodes);
            }
            DrawInspectorMetric("Zones", _zoneWalkable.Regions.Count.ToString());
            if (_zoneWalkable.Regions.Count > 0)
            {
                DrawInspectorMetric("Smallest", ZoneArea(smallest, document));
                DrawInspectorMetric("Largest", ZoneArea(largest, document));
            }
            if (_zoneWalkable.Note != null) HydrologyCaption(_zoneWalkable.Note);
        }

        private void CancelZoneSolverForPlayMode(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.ExitingEditMode) CancelZoneSolver();
        }

        private void CancelZoneSolver()
        {
            EditorApplication.update -= TickZoneSolver;
            EditorApplication.update -= TickWalkableZoning;
            _walkableJob = null;
            EditorApplication.playModeStateChanged -= CancelZoneSolverForPlayMode;
            AssemblyReloadEvents.beforeAssemblyReload -= CancelZoneSolver;
            _zoneSolver?.Dispose();
            _zoneSolver = null;
            _zoneSolverDocument = null;
            if (!_zoneEstimatePending) return;
            _zoneEstimatePending = false;
            EditorUtility.ClearProgressBar();
        }

        private void ApplyZoneEstimate()
        {
            if (_zoneWalkable != null) { ApplyWalkableZones(); return; }
            var document = _zoneDocument;
            var zones = _zoneEstimate.Zones;
            var kept = 0;
            for (var i = 0; i < zones.Length; i++)
                if (document.Locks[i] != 0 && zones[i] != document.Nodes[i].r && (zones[i] != 0 || document.FindZone(document.Nodes[i].r) is { Placed: true }))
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

        private bool ZonePaintTool => _zoneTool >= ZoneTool.PaintZone;

        private ZoneDocument.PaintMode ZoneBrushMode => _zoneTool switch
        {
            ZoneTool.PaintZone => ZoneDocument.PaintMode.Zone,
            ZoneTool.EraseZone => ZoneDocument.PaintMode.Erase,
            ZoneTool.PaintSubzone => ZoneDocument.PaintMode.Subzone,
            ZoneTool.PaintMusic => ZoneDocument.PaintMode.Music,
            _ => ZoneDocument.PaintMode.Environment
        };

        // Selection: _zoneSelected is the primary zone and is always in _zoneMultiSelection when that is not empty.
        private void SelectOnlyZone(int id)
        {
            _zoneMultiSelection.Clear();
            if (id != 0) _zoneMultiSelection.Add(id);
            _zoneSelected = id;
            _zoneSelectedSub = 0;
            _zoneMergeKeep = 0;
        }

        private void ToggleZone(int id)
        {
            if (!_zoneMultiSelection.Remove(id))
            {
                _zoneMultiSelection.Add(id);
                _zoneSelected = id;
            }
            else if (_zoneSelected == id)
                _zoneSelected = _zoneMultiSelection.Count > 0 ? _zoneMultiSelection[_zoneMultiSelection.Count - 1] : 0;
            _zoneSelectedSub = 0;
            _zoneMergeKeep = 0;
        }

        private void SelectZoneRange(List<ZoneDocument.Zone> rows, int id)
        {
            var from = rows.FindIndex(zone => zone.ID == _zoneSelected);
            var to = rows.FindIndex(zone => zone.ID == id);
            if (from < 0) from = to;
            for (var i = Math.Min(from, to); i <= Math.Max(from, to); i++)
                if (!_zoneMultiSelection.Contains(rows[i].ID)) _zoneMultiSelection.Add(rows[i].ID);
            _zoneSelected = id;
            _zoneSelectedSub = 0;
            _zoneMergeKeep = 0;
        }

        private void DisarmZoneTool()
        {
            _zoneTool = ZoneTool.None;
            _viewport?.CancelInteraction();
        }

        private bool ZoneButtonRow(string left, bool leftEnabled, string right, bool rightEnabled, out bool rightPressed)
        {
            var width = (_inspectorContentWidth - 4f) / 2f;
            bool leftPressed;
            EditorGUILayout.BeginHorizontal(GUILayout.Width(_inspectorContentWidth), GUILayout.ExpandWidth(false));
            using (new EditorGUI.DisabledScope(!leftEnabled)) leftPressed = GUILayout.Button(left, GUILayout.Width(width));
            GUILayout.Space(4f);
            using (new EditorGUI.DisabledScope(!rightEnabled)) rightPressed = GUILayout.Button(right, GUILayout.Width(width));
            EditorGUILayout.EndHorizontal();
            return leftPressed;
        }

        private void DrawZoneToolRow(params (string Label, ZoneTool Tool, bool Enabled)[] tools)
        {
            var width = (_inspectorContentWidth - 4f * (tools.Length - 1)) / tools.Length;
            EditorGUILayout.BeginHorizontal(GUILayout.Width(_inspectorContentWidth), GUILayout.ExpandWidth(false));
            for (var i = 0; i < tools.Length; i++)
            {
                if (i > 0) GUILayout.Space(4f);
                var armed = _zoneTool == tools[i].Tool;
                using (new EditorGUI.DisabledScope(!tools[i].Enabled))
                {
                    var on = GUILayout.Toggle(armed, tools[i].Label, "Button", GUILayout.Width(width));
                    if (on == armed) continue;
                    _zoneTool = on ? tools[i].Tool : ZoneTool.None;
                    _viewport?.CancelInteraction();
                }
            }
            EditorGUILayout.EndHorizontal();
        }

        private void DrawZoneToolButton(string label, ZoneTool tool, bool enabled = true)
            => DrawZoneToolRow((label, tool, enabled));

        private bool ZoneFoldout(ref bool open, string label)
        {
            var rect = GUILayoutUtility.GetRect(_inspectorContentWidth, EditorGUIUtility.singleLineHeight, GUILayout.ExpandWidth(false));
            open = EditorGUI.Foldout(rect, open, label, true);
            return open;
        }

        // Relabels the unapplied estimate the same way, so merging moves no border in the preview.
        private void MergeZoneEstimate(int keepID, HashSet<int> sources)
        {
            var zones = _zoneEstimate.Zones;
            for (var i = 0; i < zones.Length; i++)
                if (sources.Contains(zones[i])) zones[i] = (byte)keepID;
            var reports = new List<ZoneSolver.ZoneReport>();
            ZoneSolver.ZoneReport kept = null;
            foreach (var report in _zoneEstimate.Reports)
            {
                if (report.ZoneID == keepID)
                {
                    kept = new ZoneSolver.ZoneReport
                    {
                        ZoneID = report.ZoneID, Valid = report.Valid, Snapped = report.Snapped,
                        NarrowOnly = report.NarrowOnly, Nodes = report.Nodes
                    };
                    reports.Add(kept);
                }
                else if (!sources.Contains(report.ZoneID)) reports.Add(report);
            }
            if (kept != null)
                foreach (var report in _zoneEstimate.Reports)
                    if (sources.Contains(report.ZoneID)) { kept.Nodes += report.Nodes; kept.Valid |= report.Valid; }
            _zoneEstimate = new ZoneSolver.Result(zones, _zoneEstimate.Boundary, reports, _zoneEstimate.RelaxIterations,
                _zoneEstimate.RegulariseRounds, _zoneEstimate.Converged, _zoneEstimate.BandEdge);
            RebuildZoneEstimateOverlay();
        }

        // Returns true when the document changed and the page must be redrawn.
        private bool DrawZoneMergeCard(ZoneDocument document, long[] totals)
        {
            var count = _zoneMultiSelection.Count;
            var outer = _inspectorContentWidth;
            EditorGUILayout.BeginVertical(EditorStyles.helpBox, GUILayout.Width(outer));
            _inspectorContentWidth = outer - 14f;
            HydrologyCaption($"{count} zones selected. Ctrl/Cmd-click to add or remove, Shift-click for a range.");
            for (var i = 0; i < Math.Min(count, 8); i++)
            {
                EditorGUILayout.BeginHorizontal();
                DrawZoneSwatch(_zoneMultiSelection[i], 0);
                GUILayout.Label(document.FindZone(_zoneMultiSelection[i]).Name);
                EditorGUILayout.EndHorizontal();
            }
            if (count > 8) HydrologyCaption($"and {count - 8} more");

            if (!_zoneMultiSelection.Contains(_zoneMergeKeep))
            {
                _zoneMergeKeep = _zoneSelected;
                foreach (var id in _zoneMultiSelection)
                    if (totals[id] > totals[_zoneMergeKeep]) _zoneMergeKeep = id;
            }
            var names = new string[count];
            var index = 0;
            for (var i = 0; i < count; i++)
            {
                names[i] = document.FindZone(_zoneMultiSelection[i]).Name;
                if (_zoneMultiSelection[i] == _zoneMergeKeep) index = i;
            }
            var chosen = HydrologyPopup("Keep name and marker of", index, names);
            if (chosen != index) _zoneMergeKeep = _zoneMultiSelection[chosen];

            var merged = false;
            using (new EditorGUI.DisabledScope(IsBusy || EditorApplication.isPlayingOrWillChangePlaymode))
                if (HydrologyButton($"Merge {count} zones"))
                {
                    var keep = document.FindZone(_zoneMergeKeep);
                    if (EditorUtility.DisplayDialog("Merge zones",
                        $"Merge {count} zones into \"{keep.Name}\"? Their painting and subzones move to it and the other zones are deleted. Use Revert to saved to undo.",
                        "Merge", "Cancel"))
                    {
                        DisarmZoneTool();
                        var sources = new HashSet<int>();
                        foreach (var id in _zoneMultiSelection)
                            if (id != keep.ID && document.FindZone(id) != null) sources.Add(id);
                        if (!document.MergeZones(keep.ID, _zoneMultiSelection.ToArray(), out var error)) _zoneError = error;
                        else
                        {
                            _zoneError = null;
                            var hadEstimate = _zoneEstimate != null && _zoneWalkable == null;
                            if (hadEstimate) MergeZoneEstimate(keep.ID, sources);
                            RefreshZoneOverlay();
                            SelectOnlyZone(keep.ID);
                            _zoneStatus = $"Merged {count} zones into {keep.Name}."
                                + (hadEstimate ? " The unapplied estimate was kept and merged too." : "");
                            merged = true;
                        }
                    }
                }
            var clear = GUILayout.Button("Clear selection", EditorStyles.miniButton, GUILayout.Width(110f));
            _inspectorContentWidth = outer;
            EditorGUILayout.EndVertical();
            if (clear) SelectOnlyZone(0);
            return merged || clear;
        }

        private string ZoneToolCaption(ZoneDocument document)
        {
            var zone = document.FindZone(_zoneSelected);
            switch (_zoneTool)
            {
                case ZoneTool.PlaceZone: return "Click the map to place a zone marker.";
                case ZoneTool.MoveMarker: return $"Click the map to move {zone?.Name}'s marker.";
                case ZoneTool.PaintZone: return zone == null ? "Select a zone first." : $"Drag on the map to paint {zone.Name}.";
                case ZoneTool.EraseZone: return "Drag on the map to erase painting.";
                case ZoneTool.PaintSubzone:
                    var subzone = document.FindSubzone(_zoneSelected, _zoneSelectedSub);
                    return subzone == null ? "Select a subzone first." : $"Drag on the map to paint {subzone.Name}.";
                case ZoneTool.PaintMusic: return $"Drag on the map to paint music ID {_zoneBrushValue}.";
                case ZoneTool.PaintEnvironment: return $"Drag on the map to paint environment ID {_zoneBrushValue}.";
                default: return "No tool — click a marker on the map to select its zone.";
            }
        }

        private void RefreshZoneCounts(ZoneDocument document)
        {
            if (GUIUtility.hotControl != 0
                || (ReferenceEquals(_zoneCountDocument, document) && _zoneCountVersion == document.Version && _zoneCounts != null)) return;
            _zoneCountDocument = document; _zoneCountVersion = document.Version;
            _zoneCounts = document.CountNodes();
        }

        private void DrawZoneControls()
        {
            var keyEvent = Event.current;
            if (keyEvent.type == EventType.KeyDown && keyEvent.keyCode == KeyCode.Escape && _zoneTool != ZoneTool.None)
            {
                DisarmZoneTool();
                keyEvent.Use();
            }
            if (_zoneBlocked)
            {
                HydrologyCaption("The saved zone document could not be opened. Saving is disabled.");
                if (HydrologyButton("Discard saved zones and start empty")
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
                HydrologyCaption("Complete multiscale erosion before authoring zones.");
                return;
            }

            var document = _zoneDocument;
            _zoneMultiSelection.RemoveAll(id => document.FindZone(id) == null);
            if (_zoneSelected != 0 && !_zoneMultiSelection.Contains(_zoneSelected))
            {
                _zoneSelected = _zoneMultiSelection.Count > 0 ? _zoneMultiSelection[_zoneMultiSelection.Count - 1] : 0;
                _zoneSelectedSub = 0;
            }
            if (_zoneSelectedSub != 0 && document.FindSubzone(_zoneSelected, _zoneSelectedSub) == null) _zoneSelectedSub = 0;

            using (new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode))
            {
                if (DrawZoneDocumentBar(document)) return;
                if (_zonePage == 0) DrawZonesPage(document);
                else if (_zonePage == 1) DrawSubzonesPage(document);
                else DrawZoneReviewPage(document);
            }
        }

        // Save state, Save / Revert, the active tool and the last status, on every page. Returns true after a revert.
        private bool DrawZoneDocumentBar(ZoneDocument document)
        {
            const float button = 64f;
            var reverted = false;
            EditorGUILayout.BeginHorizontal(GUILayout.Width(_inspectorContentWidth), GUILayout.ExpandWidth(false));
            GUILayout.Label(ZoneDirty ? "Unsaved changes" : _zoneSaved ? "Saved" : "Not yet saved",
                GUILayout.Width(Mathf.Max(40f, _inspectorContentWidth - 2f * button - 8f)));
            using (new EditorGUI.DisabledScope(!ZoneDirty))
            {
                if (GUILayout.Button("Save", EditorStyles.miniButton, GUILayout.Width(button))) SaveZones();
                if (GUILayout.Button("Revert", EditorStyles.miniButton, GUILayout.Width(button))
                    && EditorUtility.DisplayDialog("Revert zones", "Discard unsaved zone changes?", "Revert", "Cancel"))
                {
                    OpenZones();
                    reverted = true;
                }
            }
            EditorGUILayout.EndHorizontal();
            if (reverted) return true;

            EditorGUILayout.BeginHorizontal(GUILayout.Width(_inspectorContentWidth), GUILayout.ExpandWidth(false));
            _showZones = EditorGUILayout.ToggleLeft("Overlay", _showZones, GUILayout.Width(70f));
            using (new EditorGUI.DisabledScope(!_showZones))
            {
                var fieldWidth = EditorGUIUtility.fieldWidth;
                try
                {
                    EditorGUIUtility.fieldWidth = 40f;
                    var opacity = EditorGUILayout.Slider(_zoneOverlayOpacity, 0f, 1f, GUILayout.Width(Mathf.Max(40f, _inspectorContentWidth - 74f)));
                    if (opacity != _zoneOverlayOpacity)
                    {
                        _zoneOverlayOpacity = opacity;
                        EditorPrefs.SetFloat("WorldEditorV2.ZoneOverlayOpacity", opacity);
                        _zoneOverlayOpacityDirty = true;
                    }
                }
                finally { EditorGUIUtility.fieldWidth = fieldWidth; }
            }
            EditorGUILayout.EndHorizontal();
            if (_zoneOverlayOpacityDirty && GUIUtility.hotControl == 0)
            {
                _zoneOverlayOpacityDirty = false;
                RefreshZoneOverlay();
                if (_zoneEstimate != null) RebuildZoneEstimateOverlay();
            }

            if (_zoneTool != ZoneTool.None)
            {
                EditorGUILayout.BeginHorizontal(GUILayout.Width(_inspectorContentWidth), GUILayout.ExpandWidth(false));
                EditorGUILayout.HelpBox(ZoneToolCaption(document), MessageType.None);
                if (GUILayout.Button("Stop (Esc)", EditorStyles.miniButton, GUILayout.Width(button))) DisarmZoneTool();
                EditorGUILayout.EndHorizontal();
            }
            else HydrologyCaption("Click a marker on the map to select its zone.");
            if (!string.IsNullOrEmpty(_zoneStatus) && !ZoneDirty) HydrologyCaption(_zoneStatus);
            return false;
        }

        private static bool HasZonePainting(ZoneDocument document)
        {
            foreach (var node in document.Nodes)
                if (node.r != 0) return true;
            return false;
        }

        private void DrawZonesPage(ZoneDocument document)
        {
            RefreshZoneCounts(document);
            DrawInspectorHeading("1. Start");
            var half = (_inspectorContentWidth - 4f) / 2f;
            bool import;
            EditorGUILayout.BeginHorizontal(GUILayout.Width(_inspectorContentWidth), GUILayout.ExpandWidth(false));
            using (new EditorGUI.DisabledScope(IsBusy || AppliedEnvironment == null))
                import = GUILayout.Button("Import Azgaar states…", GUILayout.Width(half));
            GUILayout.Space(4f);
            var addArmed = _zoneTool == ZoneTool.PlaceZone;
            using (new EditorGUI.DisabledScope(document.Zones.Count >= ZoneDocument.MAX_ID))
            {
                var addOn = GUILayout.Toggle(addArmed, "Add zone on map", "Button", GUILayout.Width(half));
                if (addOn != addArmed)
                {
                    _zoneTool = addOn ? ZoneTool.PlaceZone : ZoneTool.None;
                    _viewport?.CancelInteraction();
                }
            }
            EditorGUILayout.EndHorizontal();
            if (import) ImportAzgaarStates();
            if (AppliedEnvironment == null) HydrologyCaption("Import the Azgaar environment (Import stage, step 3) to import states.");
            else if (document.Zones.Count == 0)
                HydrologyCaption("Import states from Azgaar (markers on capitals, optionally their borders), or click the map to add zones one by one.");

            DrawInspectorHeading("2. Zones");
            if (_zoneAreaStyle == null) _zoneAreaStyle = new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleRight };
            var filtering = document.Zones.Count > 12;
            if (filtering)
            {
                HydrologyCaption("Filter");
                _zoneFilter = EditorGUILayout.TextField(_zoneFilter ?? "", GUILayout.Width(_inspectorContentWidth));
            }
            var filter = filtering ? _zoneFilter.Trim() : "";
            var totals = new long[256];
            if (_zoneCounts != null)
                foreach (var pair in _zoneCounts) totals[pair.Key / 256] += pair.Value;
            var ctrl = EditorGUI.actionKey; var shift = Event.current.shift;
            var rows = new List<ZoneDocument.Zone>();
            foreach (var zone in document.Zones)
                if (filter.Length == 0 || zone.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0) rows.Add(zone);
            if (rows.Count == 0) HydrologyCaption(document.Zones.Count == 0 ? "No zones yet." : "No zone matches the filter.");
            else
            {
                const float swatch = 16f, area = 84f, gap = 12f, scrollbar = 18f;
                var nameWidth = Mathf.Max(40f, _inspectorContentWidth - scrollbar - swatch - area - gap);
                _zoneListScroll = EditorGUILayout.BeginScrollView(_zoneListScroll, GUILayout.Width(_inspectorContentWidth),
                    GUILayout.Height(Mathf.Min(rows.Count, 10) * 20f + 4f));
                foreach (var zone in rows)
                {
                    EditorGUILayout.BeginHorizontal(GUILayout.Width(_inspectorContentWidth - scrollbar), GUILayout.ExpandWidth(false));
                    DrawZoneSwatch(zone.ID, 0);
                    var inSelection = _zoneMultiSelection.Contains(zone.ID);
                    if (GUILayout.Toggle(inSelection, zone.Name, "Button", GUILayout.Width(nameWidth)) != inSelection)
                    {
                        if (ctrl) ToggleZone(zone.ID);
                        else if (shift) SelectZoneRange(rows, zone.ID);
                        else SelectOnlyZone(zone.ID);
                    }
                    GUILayout.Label(zone.Placed ? ZoneArea(totals[zone.ID], document) : "Not placed", _zoneAreaStyle, GUILayout.Width(area));
                    EditorGUILayout.EndHorizontal();
                }
                EditorGUILayout.EndScrollView();
            }

            if (_zoneMultiSelection.Count > 1 && (_zoneTool == ZoneTool.MoveMarker || _zoneTool == ZoneTool.PaintZone)) DisarmZoneTool();
            var multiple = _zoneMultiSelection.Count >= 2;
            var selected = document.FindZone(_zoneSelected);
            if (multiple)
            {
                if (DrawZoneMergeCard(document, totals)) return;
            }
            else if (selected == null) HydrologyCaption("Select a zone in the list or click its marker.");
            else
            {
                var delete = false;
                var outer = _inspectorContentWidth;
                EditorGUILayout.BeginVertical(EditorStyles.helpBox, GUILayout.Width(outer));
                _inspectorContentWidth = outer - 14f;
                HydrologyCaption("Name");
                var name = EditorGUILayout.DelayedTextField(selected.Name, GUILayout.Width(_inspectorContentWidth));
                if (name != selected.Name) document.Rename(selected, name);
                DrawInspectorMetric("Marker", selected.Placed ? $"{selected.MarkerX:F0}, {selected.MarkerZ:F0}" : "Not placed");
                DrawZoneToolRow(("Move marker", ZoneTool.MoveMarker, true), ("Paint", ZoneTool.PaintZone, true));
                delete = HydrologyButton("Delete zone") && EditorUtility.DisplayDialog("Delete zone",
                    "Delete this zone, its subzones and all painting that uses them?", "Delete", "Cancel");
                _inspectorContentWidth = outer;
                EditorGUILayout.EndVertical();
                if (delete)
                {
                    DisarmZoneTool();
                    document.RemoveZone(selected.ID);
                    DiscardZoneEstimate();
                    RefreshZoneOverlay();
                    SelectOnlyZone(0);
                    return;
                }
            }

            DrawInspectorHeading("3. Generate borders");
            _zoneGenerateMode = GUILayout.Toolbar(_zoneGenerateMode, new[] { "From walkable ground", "From markers", "Refine current borders" },
                GUILayout.Width(_inspectorContentWidth));
            var walkable = _zoneGenerateMode == 0;
            var refine = _zoneGenerateMode == 2;
            HydrologyCaption(walkable
                ? "Builds zones from ground players can walk on (slopes up to the limit). Cliffs, steep faces and water become borders; large walkable areas split at narrow passes. Replaces all zones."
                : refine
                ? "Keeps each zone's interior and moves its borders up to the search width onto the nearest ridge, summit line or cliff. Use after importing Azgaar borders or painting rough zones. Hand-edited nodes are kept."
                : "Grows every zone from its marker; borders settle on ridges, summit lines and cliffs. Hand-edited ground is kept.");
            if (walkable)
            {
                DrawInspectorMetric("State", _zoneEstimatePending ? "Running: " + _walkableJob?.Phase
                    : !EdenCurrent ? "Needs erosion result"
                    : _zoneEstimate != null ? "Estimate ready — not applied" : "Ready");
                using (new EditorGUI.DisabledScope(!ZoneStage || !EdenCurrent || IsBusy))
                    if (HydrologyButton("Generate zones")) StartWalkableZoning();
                if (ZoneFoldout(ref _showZoneSolverSettings, "Solver settings")) DrawWalkableSettings();
            }
            else
            {
            DrawInspectorMetric("State", _zoneEstimatePending ? "Running: " + _zoneSolver?.Phase
                : !EdenCurrent ? "Needs erosion result"
                : !AnyPlacedZone(document) ? "Place a zone first"
                : ZoneSolver.AdmissionError(document) ?? (_zoneEstimate != null ? "Estimate ready — not applied" : "Ready"));
            var refineError = ZoneSolver.AdmissionError(document, true);
            if (refine && ZoneEstimateReady && refineError != null) HydrologyCaption(refineError);
            using (new EditorGUI.DisabledScope(!ZoneEstimateReady || refine && refineError != null || IsBusy))
                if (HydrologyButton(refine ? "Refine borders to terrain" : "Estimate zones")) StartZoneSolver(refine);

            if (ZoneFoldout(ref _showZoneSolverSettings, "Solver settings"))
            {
                var barrier = HydrologySlider("Barrier weight", _zoneSolverSettings.BarrierWeight, 0f, 200f);
                var ridge = HydrologySlider("Ridge sensitivity", _zoneSolverSettings.RidgeSensitivity, 0.5f, 2f);
                var smoothness = HydrologySlider("Boundary smoothness", _zoneSolverSettings.Smoothness, 0f, 4f);
                var bandKm = _zoneSolverSettings.BorderBand / 1000f;
                var stiffness = _zoneSolverSettings.Stiffness;
                var gapArea = _zoneSolverSettings.MaxGapArea;
                if (refine)
                {
                    bandKm = HydrologySlider("Border search width (km)", bandKm, 0.25f, 4f);
                    stiffness = HydrologySlider("Border stiffness", stiffness, 0f, 50f);
                    HydrologyCaption("How strongly borders keep their imported position. Higher keeps the Azgaar shape; lower lets borders travel further to reach a ridge or cliff. Takes effect with the shader update.");
                    gapArea = HydrologySlider("Fill gaps up to (km²)", gapArea, 0f, 200f);
                    HydrologyCaption("Unassigned pockets up to this size are filled by the surrounding zones. Larger neutral areas only change near their edges.");
                }
                if (barrier != _zoneSolverSettings.BarrierWeight || ridge != _zoneSolverSettings.RidgeSensitivity
                    || smoothness != _zoneSolverSettings.Smoothness || bandKm != _zoneSolverSettings.BorderBand / 1000f
                    || stiffness != _zoneSolverSettings.Stiffness || gapArea != _zoneSolverSettings.MaxGapArea)
                {
                    _zoneSolverSettings = new ZoneSolver.Settings(barrier, ridge, smoothness, bandKm * 1000f, stiffness, gapArea);
                    DiscardZoneEstimate();
                }
                if (HydrologyButton("Reset to defaults"))
                {
                    _zoneSolverSettings = ZoneSolver.Settings.Default;
                    DiscardZoneEstimate();
                }
            }
            }

            if (_zoneEstimate != null)
            {
                EditorGUILayout.HelpBox("Previewing estimate. Not applied yet.", MessageType.Info);
                var apply = ZoneButtonRow("Apply estimate", !IsBusy, "Discard", !IsBusy, out var discard);
                if (apply) ApplyZoneEstimate();
                else if (discard) DiscardZoneEstimate();
            }
            if (_zoneEstimate != null)
            {
                if (_zoneWalkable != null) DrawWalkableReport(document);
                else DrawInspectorMetric("Iterations", $"{_zoneEstimate.RelaxIterations} relax, {_zoneEstimate.RegulariseRounds} smoothing — "
                    + (_zoneEstimate.Converged ? "converged" : "stopped at the cap, not fully converged"));
                if (_zoneWalkable == null) foreach (var report in _zoneEstimate.Reports)
                {
                    if (report.NarrowOnly)
                        DrawInspectorMetric(document.FindZone(report.ZoneID)?.Name, "Narrow: kept from its thickest part");
                    if (report.Valid && !report.Snapped) continue;
                    DrawInspectorMetric("⚠ " + document.FindZone(report.ZoneID)?.Name,
                        !report.Valid ? (_zoneEstimate.BandEdge != null ? "Invalid: no imported land" : "Invalid: no land near marker") : "Moved to nearest land");
                }
                if (ZoneFoldout(ref _showZoneReport, $"Zone areas ({_zoneEstimate.Reports.Count})"))
                    foreach (var report in _zoneEstimate.Reports)
                        DrawInspectorMetric(_zoneWalkable != null ? "Zone " + report.ZoneID : document.FindZone(report.ZoneID)?.Name,
                            $"{report.Nodes * document.SpacingX * document.SpacingZ / 1000000d:F2} km²");
            }

            DrawInspectorHeading("4. Fine-tune by hand");
            HydrologyCaption("Paint or erase to correct borders. Hand-edited ground is kept by every later estimate or refine.");
            DrawZoneToolRow(("Paint zone", ZoneTool.PaintZone, selected != null && !multiple), ("Erase", ZoneTool.EraseZone, true));
            if (selected == null || multiple) HydrologyCaption("Select one zone to paint it.");
            _zoneBrushRadius = HydrologySlider("Brush radius (m)", _zoneBrushRadius, 32f, 8192f);
            if (GUIUtility.hotControl == 0 && (!ReferenceEquals(_zoneLockDocument, document) || _zoneLockVersion != document.Version))
            {
                _zoneLockDocument = document; _zoneLockVersion = document.Version;
                _zoneLockCount = 0;
                foreach (var value in document.Locks) _zoneLockCount += value;
            }
            DrawInspectorMetric("Hand-edited nodes", $"{_zoneLockCount:N0}");
        }

        private void DrawSubzonesPage(ZoneDocument document)
        {
            if (document.Zones.Count == 0)
            {
                HydrologyCaption("Add a zone first.");
                return;
            }
            if (document.FindZone(_zoneSelected) == null) SelectOnlyZone(document.Zones[0].ID);
            var names = new string[document.Zones.Count];
            var index = 0;
            for (var i = 0; i < names.Length; i++)
            {
                names[i] = document.Zones[i].Name;
                if (document.Zones[i].ID == _zoneSelected) index = i;
            }
            var chosen = HydrologyPopup("Zone", index, names);
            if (chosen != index) SelectOnlyZone(document.Zones[chosen].ID);
            else if (_zoneMultiSelection.Count != 1) SelectOnlyZone(_zoneSelected);
            var zone = document.FindZone(_zoneSelected);

            DrawInspectorHeading("1. Subzones");
            const float swatch = 16f, field = 36f, paint = 40f, delete = 22f, gap = 28f, scrollbar = 18f;
            var nameWidth = Mathf.Max(40f, _inspectorContentWidth - scrollbar - swatch - 2f * field - paint - delete - gap);
            EditorGUILayout.BeginHorizontal(GUILayout.Width(_inspectorContentWidth), GUILayout.ExpandWidth(false));
            GUILayout.Space(swatch + 4f);
            GUILayout.Label("Name", EditorStyles.miniLabel, GUILayout.Width(nameWidth));
            GUILayout.Label("Music", EditorStyles.miniLabel, GUILayout.Width(field));
            GUILayout.Label("Env", EditorStyles.miniLabel, GUILayout.Width(field));
            EditorGUILayout.EndHorizontal();
            var count = 0;
            foreach (var subzone in document.Subzones)
                if (subzone.ZoneID == zone.ID) count++;
            if (count == 0) HydrologyCaption("No subzones yet.");
            var removeSubzone = 0;
            if (count > 0)
            {
                _subzoneListScroll = EditorGUILayout.BeginScrollView(_subzoneListScroll, GUILayout.Width(_inspectorContentWidth),
                    GUILayout.Height(Mathf.Min(count, 10) * 22f + 4f));
                foreach (var subzone in document.Subzones)
                {
                    if (subzone.ZoneID != zone.ID) continue;
                    EditorGUILayout.BeginHorizontal(GUILayout.Width(_inspectorContentWidth - scrollbar), GUILayout.ExpandWidth(false));
                    var swatchRect = GUILayoutUtility.GetRect(swatch, swatch, GUILayout.Width(swatch), GUILayout.Height(swatch));
                    if (_zoneSelectedSub == subzone.ID)
                        EditorGUI.DrawRect(new Rect(swatchRect.x - 1f, swatchRect.y - 1f, swatchRect.width + 2f, swatchRect.height + 2f), Color.white);
                    var colour = (Color)ZoneDocument.DisplayColour(subzone.ZoneID, subzone.ID);
                    colour.a = 1f;
                    EditorGUI.DrawRect(swatchRect, colour);
                    if (Event.current.type == EventType.MouseDown && swatchRect.Contains(Event.current.mousePosition))
                    {
                        _zoneSelectedSub = subzone.ID;
                        Event.current.Use();
                    }
                    var name = EditorGUILayout.DelayedTextField(subzone.Name, GUILayout.Width(nameWidth));
                    if (name != subzone.Name) document.Rename(subzone, name);
                    var music = EditorGUILayout.IntField(subzone.MusicID, GUILayout.Width(field));
                    if (music != subzone.MusicID) document.SetMusic(subzone, music);
                    var environment = EditorGUILayout.IntField(subzone.EnvironmentID, GUILayout.Width(field));
                    if (environment != subzone.EnvironmentID) document.SetEnvironment(subzone, environment);
                    var armed = _zoneTool == ZoneTool.PaintSubzone && _zoneSelectedSub == subzone.ID;
                    var on = GUILayout.Toggle(armed, "Paint", "Button", GUILayout.Width(paint));
                    if (on != armed)
                    {
                        _zoneSelectedSub = subzone.ID;
                        _zoneTool = on ? ZoneTool.PaintSubzone : ZoneTool.None;
                        _viewport?.CancelInteraction();
                    }
                    if (GUILayout.Button("✕", GUILayout.Width(delete))) removeSubzone = subzone.ID;
                    EditorGUILayout.EndHorizontal();
                }
                EditorGUILayout.EndScrollView();
            }
            if (removeSubzone != 0 && EditorUtility.DisplayDialog("Delete subzone",
                "Delete this subzone and all painting that uses it?", "Delete", "Cancel"))
            {
                DisarmZoneTool();
                document.RemoveSubzone(zone.ID, removeSubzone);
                RefreshZoneOverlay();
                if (_zoneSelectedSub == removeSubzone) _zoneSelectedSub = 0;
            }
            if (HydrologyButton("Add subzone"))
            {
                var added = document.AddSubzone(zone.ID, "Subzone " + (document.Subzones.Count + 1));
                if (added == null) _zoneError = "All 255 subzone IDs of this zone are in use.";
                else { _zoneError = null; _zoneSelectedSub = added.ID; }
            }

            DrawInspectorHeading("2. Paint");
            DrawZoneToolRow(("Subzone", ZoneTool.PaintSubzone, document.FindSubzone(_zoneSelected, _zoneSelectedSub) != null),
                ("Music ID", ZoneTool.PaintMusic, true), ("Environment ID", ZoneTool.PaintEnvironment, true));
            if (_zoneTool == ZoneTool.PaintMusic || _zoneTool == ZoneTool.PaintEnvironment)
                _zoneBrushValue = HydrologyIntSlider("Value", _zoneBrushValue, 0, ZoneDocument.MAX_ID);
            _zoneBrushRadius = HydrologySlider("Brush radius (m)", _zoneBrushRadius, 32f, 8192f);
            HydrologyCaption("Subzones are never estimated; paint them by hand.");
        }

        private void DrawZoneReviewPage(ZoneDocument document)
        {
            DrawInspectorHeading("1. Display");
            _showZoneLabels = EditorGUILayout.ToggleLeft("Show labels", _showZoneLabels, GUILayout.Width(_inspectorContentWidth));
            var options = _zoneEstimate?.Boundary != null ? ZONE_VIEWS[..5]
                : _zoneWalkable != null ? new[] { ZONE_VIEWS[0], ZONE_VIEWS[1], ZONE_VIEWS[2], ZONE_VIEWS[3], ZONE_VIEWS[5] }
                : ZONE_VIEWS[..4];
            var chosen = HydrologyPopup("Channel", _zoneView == 5 ? 4 : _zoneView, options);
            var view = _zoneWalkable != null && chosen == 4 ? 5 : chosen;
            if (view != _zoneView)
            {
                _zoneView = view;
                if (_zoneEstimate != null) RebuildZoneEstimateOverlay();
                if (view < 4) RefreshZoneOverlay();
            }
            if (ZoneFoldout(ref _showZoneLegend, "Legend"))
            {
                var legend = new List<(Color Colour, string Label)>();
                if (_zoneView == 3) legend.Add((Color.white, "Hand-edited nodes"));
                else if (_zoneView == 4) legend.Add((Color.white, "Boundary strength (white = 1)"));
                else if (_zoneView == 5)
                {
                    legend.Add((new Color32(110, 150, 125, 255), "Walkable"));
                    legend.Add((new Color32(25, 25, 30, 255), "Not walkable"));
                }
                else if (_zoneView == 0)
                    foreach (var zone in document.Zones) legend.Add((ZoneDocument.DisplayColour(zone.ID, 0), zone.Name));
                else
                {
                    var ids = new SortedSet<int>();
                    foreach (var subzone in document.Subzones)
                        ids.Add(_zoneView == 1 ? subzone.MusicID : subzone.EnvironmentID);
                    ids.Remove(0);
                    foreach (var id in ids)
                        legend.Add((ZoneDocument.DisplayColour(id, 0), (_zoneView == 1 ? "Music ID " : "Environment ID ") + id));
                }
                var scrolling = legend.Count > 12;
                if (scrolling)
                    _zoneLegendScroll = EditorGUILayout.BeginScrollView(_zoneLegendScroll, GUILayout.Width(_inspectorContentWidth),
                        GUILayout.Height(10 * 20f + 4f));
                foreach (var entry in legend) DrawZoneLegendRow(entry.Colour, entry.Label);
                if (scrolling) EditorGUILayout.EndScrollView();
            }

            DrawInspectorHeading("2. Export");
            using (new EditorGUI.DisabledScope(!_zoneSaved || ZoneDirty))
                if (HydrologyButton("Export RGBA raster (PNG)")) ExportZones();

            DrawInspectorHeading("3. Reset");
            HydrologyCaption("These cannot be undone except by Revert to saved.");
            var tint = GUI.backgroundColor;
            GUI.backgroundColor = new Color(1f, 0.7f, 0.7f);
            try
            {
                if (HydrologyButton("Clear hand-edit locks")
                    && EditorUtility.DisplayDialog("Clear hand-edit locks", "Allow later estimates to overwrite hand-set nodes?", "Clear", "Cancel")
                    && document.ClearLocks())
                    RefreshZoneOverlay();
                if (HydrologyButton("Clear all painting")
                    && EditorUtility.DisplayDialog("Clear all painting", "Clear every painted node?", "Clear", "Cancel")
                    && document.ClearPainting())
                    RefreshZoneOverlay();
                using (new EditorGUI.DisabledScope(document.Zones.Count == 0))
                    if (HydrologyButton("Delete all zones") && EditorUtility.DisplayDialog("Delete all zones",
                        "Delete every zone, all subzones and all painting?", "Delete all", "Cancel"))
                    {
                        DisarmZoneTool();
                        foreach (var id in document.Zones.Select(zone => (int)zone.ID).ToList()) document.RemoveZone(id);
                        DiscardZoneEstimate();
                        RefreshZoneOverlay();
                        SelectOnlyZone(0);
                    }
            }
            finally { GUI.backgroundColor = tint; }
        }

        private void DrawZoneLegendRow(Color colour, string label)
        {
            EditorGUILayout.BeginHorizontal(GUILayout.Width(_inspectorContentWidth), GUILayout.ExpandWidth(false));
            var rect = GUILayoutUtility.GetRect(16f, 16f, GUILayout.Width(16f), GUILayout.Height(16f));
            colour.a = 1f;
            EditorGUI.DrawRect(rect, colour);
            GUILayout.Label(label, GUILayout.Width(Mathf.Max(1f, _inspectorContentWidth - 20f)));
            EditorGUILayout.EndHorizontal();
        }
    }
}
