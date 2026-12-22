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
        private static readonly string[] ZONE_PAGES = { "Zones", "Subzones", "Review" };
        private int _zonePage;
        private bool _showZones = true;
        private int _zoneBrushValue = 1;
        private float _zoneBrushRadius = 512f;
        private Texture2D _zoneOverlay;
        private Color32[] _zoneBlock;
        private static readonly string[] ZONE_VIEWS = { "Zone / subzone", "Music ID", "Environment ID", "Hand-edited nodes", "Boundary strength (last estimate)" };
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
        private ZoneSolver _zoneSolver;
        private ZoneSolver.Result _zoneEstimate;
        private ZoneSolver.Settings _zoneSolverSettings = ZoneSolver.Settings.Default;
        private ZoneDocument _zoneSolverDocument;
        private int _zoneSolverVersion;
        private Texture2D _zoneEstimateOverlay;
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
            for (var i = 0; i < pixels.Length; i++) pixels[i] = ZoneNodeColour(document.Nodes, document.Locks, i % document.Width, i / document.Width, document.Width, document.Depth);
            _zoneOverlay = new Texture2D(document.Width, document.Depth, TextureFormat.RGBA32, false, true)
            { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            _zoneOverlay.SetPixels32(pixels);
            _zoneOverlay.Apply(false, false);
        }

        private Color32 ZoneNodeColour(Color32[] nodes, byte[] locks, int x, int z, int width, int depth)
        {
            var index = z * width + x;
            var node = nodes[index];
            if (_zoneView == 3) return locks[index] != 0 ? new Color32(255, 255, 255, 150) : default;
            if (_zoneView == 1) return ZoneDocument.DisplayColour(node.b, 0);
            if (_zoneView == 2) return ZoneDocument.DisplayColour(node.a, 0);
            var colour = ZoneDocument.DisplayColour(node.r, node.g);
            return ZoneEdge(nodes, x, z, width, depth) ? ZoneOutline(colour) : colour;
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
                if (_zoneEstimate != null) DiscardZoneEstimate();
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
                var selected = zone.ID == _zoneSelected;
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
                        else { _zoneError = null; _zoneSelected = added.ID; _zoneSelectedSub = 0; }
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
                        foreach (var zone in _zoneDocument.Zones)
                        {
                            if (!zone.Placed) continue;
                            var distance = (zone.MarkerX - x) * (zone.MarkerX - x) + (zone.MarkerZ - z) * (zone.MarkerZ - z);
                            if (distance > best) continue;
                            best = distance; _zoneSelected = zone.ID; _zoneSelectedSub = 0;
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
                _zoneSelected = _zoneSelectedSub = 0;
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
            if (_zoneEstimateOverlay != null) DestroyImmediate(_zoneEstimateOverlay);
            _zoneEstimateOverlay = null;
            if (_zoneView == 4) _zoneView = 0;
        }

        // The estimate preview: the proposed zones with outlines, or the grey boundary strength of the last run.
        private void RebuildZoneEstimateOverlay()
        {
            var document = _zoneDocument;
            var pixels = new Color32[document.Nodes.Length];
            if (_zoneView == 4)
            {
                for (var i = 0; i < pixels.Length; i++)
                {
                    var strength = _zoneEstimate.Boundary[i];
                    if (strength < 0f) continue;
                    var value = (byte)Mathf.RoundToInt(Mathf.Clamp01(strength) * 255f);
                    pixels[i] = new Color32(value, value, value, 180);
                }
            }
            else
            {
                var proposed = new Color32[pixels.Length];
                for (var i = 0; i < proposed.Length; i++) proposed[i].r = _zoneEstimate.Zones[i];
                for (var i = 0; i < pixels.Length; i++)
                {
                    if (proposed[i].r == 0) continue;
                    pixels[i] = ZoneDocument.DisplayColour(proposed[i].r, 0);
                    pixels[i].a = 110;
                    if (ZoneEdge(proposed, i % document.Width, i / document.Width, document.Width, document.Depth))
                        pixels[i] = ZoneOutline(pixels[i]);
                    if (_zoneView == 3 && document.Locks[i] != 0)
                        pixels[i] = Color32.Lerp(pixels[i], new Color32(255, 255, 255, 200), 0.5f);
                }
                if (_zoneEstimate.BandEdge != null)
                    for (var i = 0; i < pixels.Length; i++)
                        if (_zoneEstimate.BandEdge[i]) pixels[i] = new Color32(160, 160, 160, 200);
            }
            var overlay = new Texture2D(document.Width, document.Depth, TextureFormat.RGBA32, false, true)
            { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            overlay.SetPixels32(pixels);
            overlay.Apply(false, false);
            if (_zoneEstimateOverlay != null) DestroyImmediate(_zoneEstimateOverlay);
            _zoneEstimateOverlay = overlay;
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

        private void CancelZoneSolverForPlayMode(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.ExitingEditMode) CancelZoneSolver();
        }

        private void CancelZoneSolver()
        {
            EditorApplication.update -= TickZoneSolver;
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

        private void DisarmZoneTool()
        {
            _zoneTool = ZoneTool.None;
            _viewport?.CancelInteraction();
        }

        private void DrawZoneToolButton(string label, ZoneTool tool, bool enabled = true)
        {
            var armed = _zoneTool == tool;
            using (new EditorGUI.DisabledScope(!enabled))
            {
                var on = GUILayout.Toggle(armed, label, "Button", GUILayout.Width(_inspectorContentWidth), GUILayout.ExpandWidth(false));
                if (on == armed) return;
                _zoneTool = on ? tool : ZoneTool.None;
                _viewport?.CancelInteraction();
            }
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
            if (_zoneSelected != 0 && document.FindZone(_zoneSelected) == null) _zoneSelected = _zoneSelectedSub = 0;
            if (_zoneSelectedSub != 0 && document.FindSubzone(_zoneSelected, _zoneSelectedSub) == null) _zoneSelectedSub = 0;

            using (new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode))
            {
                HydrologyCaption(ZoneToolCaption(document));
                if (_zonePage == 0) DrawZonesPage(document);
                else if (_zonePage == 1) DrawSubzonesPage(document);
                else DrawZoneReviewPage(document);
            }
        }

        private void DrawZonesPage(ZoneDocument document)
        {
            RefreshZoneCounts(document);
            DrawInspectorHeading("1. Zones");
            if (_zoneAreaStyle == null) _zoneAreaStyle = new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleRight };
            const float swatch = 16f, area = 84f, gap = 12f;
            var nameWidth = Mathf.Max(40f, _inspectorContentWidth - swatch - area - gap);
            if (document.Zones.Count == 0) HydrologyCaption("No zones yet.");
            foreach (var zone in document.Zones)
            {
                long nodes = 0;
                if (_zoneCounts != null)
                    foreach (var pair in _zoneCounts)
                        if (pair.Key / 256 == zone.ID) nodes += pair.Value;
                EditorGUILayout.BeginHorizontal(GUILayout.Width(_inspectorContentWidth), GUILayout.ExpandWidth(false));
                DrawZoneSwatch(zone.ID, 0);
                var on = GUILayout.Toggle(_zoneSelected == zone.ID, zone.Name, "Button", GUILayout.Width(nameWidth));
                if (on && _zoneSelected != zone.ID) { _zoneSelected = zone.ID; _zoneSelectedSub = 0; }
                GUILayout.Label(zone.Placed ? ZoneArea(nodes, document) : "Not placed", _zoneAreaStyle, GUILayout.Width(area));
                EditorGUILayout.EndHorizontal();
            }

            var selected = document.FindZone(_zoneSelected);
            DrawZoneToolButton("Add zone on map", ZoneTool.PlaceZone, document.Zones.Count < ZoneDocument.MAX_ID);
            DrawZoneToolButton("Move marker", ZoneTool.MoveMarker, selected != null);
            using (new EditorGUI.DisabledScope(selected == null))
                if (HydrologyButton("Delete zone") && EditorUtility.DisplayDialog("Delete zone",
                    "Delete this zone, its subzones and all painting that uses them?", "Delete", "Cancel"))
                {
                    DisarmZoneTool();
                    document.RemoveZone(selected.ID);
                    DiscardZoneEstimate();
                    RefreshZoneOverlay();
                    _zoneSelected = _zoneSelectedSub = 0;
                    return;
                }
            using (new EditorGUI.DisabledScope(document.Zones.Count == 0))
                if (HydrologyButton("Delete all zones") && EditorUtility.DisplayDialog("Delete all zones",
                    "Delete every zone, all subzones and all painting?", "Delete all", "Cancel"))
                {
                    DisarmZoneTool();
                    foreach (var id in document.Zones.Select(zone => (int)zone.ID).ToList()) document.RemoveZone(id);
                    DiscardZoneEstimate();
                    RefreshZoneOverlay();
                    _zoneSelected = _zoneSelectedSub = 0;
                    return;
                }
            using (new EditorGUI.DisabledScope(IsBusy || AppliedEnvironment == null))
                if (HydrologyButton("Import Azgaar states…")) ImportAzgaarStates();
            if (AppliedEnvironment == null) HydrologyCaption("Import the Azgaar environment (Import stage, step 3) first.");
            HydrologyCaption("Optional. Creates a zone for each Azgaar state, or moves the zone of the same name, with its marker on the state's capital. Nothing is painted.");
            if (selected != null)
            {
                HydrologyCaption("Name");
                var name = EditorGUILayout.DelayedTextField(selected.Name, GUILayout.Width(_inspectorContentWidth));
                if (name != selected.Name) document.Rename(selected, name);
                var priority = HydrologySlider("Priority", selected.Priority, 0f, ZoneDocument.MAX_PRIORITY);
                if (priority != selected.Priority) { document.SetPriority(selected, priority); DiscardZoneEstimate(); }
                HydrologyCaption("When zones compete, a higher priority makes ground cheaper for this zone, so its border pushes into its neighbours' land. 0 is neutral.");
                DrawInspectorMetric("Marker", selected.Placed ? $"{selected.MarkerX:F0}, {selected.MarkerZ:F0}" : "Not placed");
            }

            DrawInspectorHeading("2. Estimate");
            DrawInspectorMetric("State", _zoneEstimatePending ? "Running: " + _zoneSolver?.Phase
                : !EdenCurrent ? "Needs erosion result"
                : !AnyPlacedZone(document) ? "Place a zone first"
                : ZoneSolver.AdmissionError(document) ?? (_zoneEstimate != null ? "Estimate ready — not applied" : "Ready"));
            var barrier = HydrologySlider("Barrier weight", _zoneSolverSettings.BarrierWeight, 0f, 200f);
            var ridge = HydrologySlider("Ridge sensitivity", _zoneSolverSettings.RidgeSensitivity, 0.5f, 2f);
            var smoothness = HydrologySlider("Boundary smoothness", _zoneSolverSettings.Smoothness, 0f, 4f);
            var bandKm = HydrologySlider("Border search width (km)", _zoneSolverSettings.BorderBand / 1000f, 0.25f, 8f);
            if (barrier != _zoneSolverSettings.BarrierWeight || ridge != _zoneSolverSettings.RidgeSensitivity
                || smoothness != _zoneSolverSettings.Smoothness || bandKm != _zoneSolverSettings.BorderBand / 1000f)
            {
                _zoneSolverSettings = new ZoneSolver.Settings(barrier, ridge, smoothness, bandKm * 1000f);
                DiscardZoneEstimate();
            }
            using (new EditorGUI.DisabledScope(!ZoneEstimateReady || IsBusy))
                if (HydrologyButton("Estimate zones")) StartZoneSolver();
            var refineError = ZoneSolver.AdmissionError(document, true);
            using (new EditorGUI.DisabledScope(!ZoneEstimateReady || refineError != null || IsBusy))
                if (HydrologyButton("Refine borders to terrain")) StartZoneSolver(true);
            if (ZoneEstimateReady && refineError != null) HydrologyCaption(refineError);
            HydrologyCaption("Keeps each zone's interior and moves its borders up to the search width onto the nearest ridge, summit line or cliff. Use after importing Azgaar borders or painting rough zones. Hand-edited nodes are kept.");
            using (new EditorGUI.DisabledScope(_zoneEstimate == null || IsBusy))
            {
                if (HydrologyButton("Apply estimate")) ApplyZoneEstimate();
                if (HydrologyButton("Discard estimate")) DiscardZoneEstimate();
            }
            if (_zoneEstimate != null)
            {
                DrawInspectorMetric("Iterations", $"{_zoneEstimate.RelaxIterations} relax, {_zoneEstimate.RegulariseRounds} smoothing — "
                    + (_zoneEstimate.Converged ? "converged" : "stopped at the cap, not fully converged"));
                foreach (var report in _zoneEstimate.Reports)
                {
                    var zone = document.FindZone(report.ZoneID);
                    var km2 = $"{report.Nodes * document.SpacingX * document.SpacingZ / 1000000d:F2} km²";
                    var status = !report.Valid ? "Invalid: no land near marker" : report.Snapped ? "Moved to nearest land" : null;
                    DrawInspectorMetric(zone?.Name, status == null ? km2 : $"{km2} — {status}");
                }
            }

            DrawInspectorHeading("3. Refine boundaries");
            HydrologyCaption("Fix edges by hand. Hand-edited ground is kept when you estimate again.");
            DrawZoneToolButton("Paint zone", ZoneTool.PaintZone);
            DrawZoneToolButton("Erase", ZoneTool.EraseZone);
            _zoneBrushRadius = HydrologySlider("Brush radius (m)", _zoneBrushRadius, 32f, 8192f);
            if (GUIUtility.hotControl == 0 && (!ReferenceEquals(_zoneLockDocument, document) || _zoneLockVersion != document.Version))
            {
                _zoneLockDocument = document; _zoneLockVersion = document.Version;
                _zoneLockCount = 0;
                foreach (var value in document.Locks) _zoneLockCount += value;
            }
            DrawInspectorMetric("Hand-edited nodes", $"{_zoneLockCount:N0}");
            if (HydrologyButton("Clear hand-edit locks")
                && EditorUtility.DisplayDialog("Clear hand-edit locks", "Allow later estimates to overwrite hand-set nodes?", "Clear", "Cancel")
                && document.ClearLocks())
                RefreshZoneOverlay();
        }

        private void DrawSubzonesPage(ZoneDocument document)
        {
            if (document.Zones.Count == 0)
            {
                HydrologyCaption("Add a zone first.");
                return;
            }
            if (document.FindZone(_zoneSelected) == null) _zoneSelected = document.Zones[0].ID;
            var names = new string[document.Zones.Count];
            var index = 0;
            for (var i = 0; i < names.Length; i++)
            {
                names[i] = document.Zones[i].Name;
                if (document.Zones[i].ID == _zoneSelected) index = i;
            }
            var chosen = HydrologyPopup("Zone", index, names);
            if (chosen != index) { _zoneSelected = document.Zones[chosen].ID; _zoneSelectedSub = 0; }
            var zone = document.FindZone(_zoneSelected);

            DrawInspectorHeading("1. Subzones");
            const float swatch = 16f, field = 36f, select = 24f, delete = 22f, gap = 24f;
            var nameWidth = Mathf.Max(40f, _inspectorContentWidth - swatch - 2f * field - select - delete - gap);
            EditorGUILayout.BeginHorizontal(GUILayout.Width(_inspectorContentWidth), GUILayout.ExpandWidth(false));
            GUILayout.Space(swatch + 4f);
            GUILayout.Label("Name", EditorStyles.miniLabel, GUILayout.Width(nameWidth));
            GUILayout.Label("Music", EditorStyles.miniLabel, GUILayout.Width(field));
            GUILayout.Label("Env", EditorStyles.miniLabel, GUILayout.Width(field));
            EditorGUILayout.EndHorizontal();
            var removeSubzone = 0;
            foreach (var subzone in document.Subzones)
            {
                if (subzone.ZoneID != zone.ID) continue;
                EditorGUILayout.BeginHorizontal(GUILayout.Width(_inspectorContentWidth), GUILayout.ExpandWidth(false));
                DrawZoneSwatch(subzone.ZoneID, subzone.ID);
                var name = EditorGUILayout.DelayedTextField(subzone.Name, GUILayout.Width(nameWidth));
                if (name != subzone.Name) document.Rename(subzone, name);
                var music = EditorGUILayout.IntField(subzone.MusicID, GUILayout.Width(field));
                if (music != subzone.MusicID) document.SetMusic(subzone, music);
                var environment = EditorGUILayout.IntField(subzone.EnvironmentID, GUILayout.Width(field));
                if (environment != subzone.EnvironmentID) document.SetEnvironment(subzone, environment);
                var on = GUILayout.Toggle(_zoneSelectedSub == subzone.ID, "●", "Button", GUILayout.Width(select));
                if (on && _zoneSelectedSub != subzone.ID) _zoneSelectedSub = subzone.ID;
                if (GUILayout.Button("X", GUILayout.Width(delete))) removeSubzone = subzone.ID;
                EditorGUILayout.EndHorizontal();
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

            DrawInspectorHeading("2. Paint subzones");
            HydrologyCaption("Subzones are never estimated; paint them by hand.");
            DrawZoneToolButton("Paint subzone", ZoneTool.PaintSubzone);
            DrawZoneToolButton("Paint music ID only", ZoneTool.PaintMusic);
            DrawZoneToolButton("Paint environment ID only", ZoneTool.PaintEnvironment);
            if (_zoneTool == ZoneTool.PaintMusic || _zoneTool == ZoneTool.PaintEnvironment)
                _zoneBrushValue = HydrologyIntSlider("Value", _zoneBrushValue, 0, ZoneDocument.MAX_ID);
            _zoneBrushRadius = HydrologySlider("Brush radius (m)", _zoneBrushRadius, 32f, 8192f);
        }

        private void DrawZoneReviewPage(ZoneDocument document)
        {
            DrawInspectorHeading("1. Display");
            _showZones = EditorGUILayout.ToggleLeft("Show zone overlay", _showZones, GUILayout.Width(_inspectorContentWidth));
            _showZoneLabels = EditorGUILayout.ToggleLeft("Show labels", _showZoneLabels, GUILayout.Width(_inspectorContentWidth));
            var view = HydrologyPopup("Channel", _zoneView, _zoneEstimate != null ? ZONE_VIEWS : ZONE_VIEWS[..4]);
            if (view != _zoneView)
            {
                _zoneView = view;
                if (_zoneEstimate != null) RebuildZoneEstimateOverlay();
                if (view != 4) RefreshZoneOverlay();
            }
            if (_zoneView == 3) DrawZoneLegendRow(Color.white, "Hand-edited nodes");
            else if (_zoneView == 4) DrawZoneLegendRow(Color.white, "Boundary strength (white = 1)");
            else if (_zoneView == 0)
                foreach (var zone in document.Zones) DrawZoneLegendRow(ZoneDocument.DisplayColour(zone.ID, 0), zone.Name);
            else
            {
                var ids = new SortedSet<int>();
                foreach (var subzone in document.Subzones)
                    ids.Add(_zoneView == 1 ? subzone.MusicID : subzone.EnvironmentID);
                ids.Remove(0);
                foreach (var id in ids)
                    DrawZoneLegendRow(ZoneDocument.DisplayColour(id, 0), (_zoneView == 1 ? "Music ID " : "Environment ID ") + id);
            }

            DrawInspectorHeading("2. Document");
            DrawInspectorMetric("State", ZoneDirty ? "Unsaved changes" : _zoneSaved ? "Saved" : "Not yet saved");
            if (!string.IsNullOrEmpty(_zoneStatus) && !ZoneDirty) HydrologyCaption(_zoneStatus);
            using (new EditorGUI.DisabledScope(!ZoneDirty))
                if (HydrologyButton("Save zones")) SaveZones();
            using (new EditorGUI.DisabledScope(!ZoneDirty))
                if (HydrologyButton("Revert to saved")
                    && EditorUtility.DisplayDialog("Revert zones", "Discard unsaved zone changes?", "Revert", "Cancel"))
                    OpenZones();
            using (new EditorGUI.DisabledScope(!_zoneSaved || ZoneDirty))
                if (HydrologyButton("Export RGBA raster (PNG)")) ExportZones();
            EditorGUILayout.Space(12f);
            if (HydrologyButton("Clear all painting")
                && EditorUtility.DisplayDialog("Clear all painting", "Clear every painted node?", "Clear", "Cancel")
                && document.ClearPainting())
                RefreshZoneOverlay();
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
