using Game.Editor.WorldEditorV2.Data;
using Game.Editor.WorldEditorV2.Heightmaps;
using Game.Shared;
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;

namespace Game.Editor.WorldEditorV2.UI
{
    /// <summary>Displays saved World Editor zones and subzones on exported terrain.</summary>
    internal sealed class ZonePreviewTool : LocalTerrainTool
    {
        private const string CONFIG_PATH = "Assets/Data/GameConfiguration.asset";
        private const float NEAR = 1500f;
        private const float LOOK_STEP = 150f;
        private const float LIFT = 0.6f;
        private const int MAX_RUN = 4;
        private static readonly Color ZONE_BORDER = new(0.07f, 0.09f, 0.12f, 0.95f);
        private static readonly Color SUBZONE_BORDER = new(1f, 1f, 1f, 0.75f);

        private readonly List<(int ZoneID, Color32 Colour, Vector3[] Corners)> _fills = new();
        private readonly List<(int ZoneID, bool Subzone, Vector3[] Line)> _borders = new();
        private readonly List<(string Name, double X, double Z)> _labels = new();
        private ZoneDocument _document;
        private WaterGround _ground;
        private string _zonePath, _error;
        private DateTime _zoneStamp, _groundStamp;
        private int _selectedZoneID;
        private Vector2 _pivot;
        private bool _look = true, _showFill = true, _showBorders = true, _showLabels = true;
        private ScrollView _list;
        private Label _status;
        private Button _frame;

        internal override string Title => "Zones";
        internal override bool Dirty => false;

        internal override void Enable()
        {
            TerrainCallbacks.heightmapChanged += OnHeightsChanged;
            Undo.undoRedoPerformed += OnUndo;
            Reload();
        }

        internal override void Disable()
        {
            TerrainCallbacks.heightmapChanged -= OnHeightsChanged;
            Undo.undoRedoPerformed -= OnUndo;
            _document = null;
            _ground = null;
            _fills.Clear();
            _borders.Clear();
            _labels.Clear();
        }

        internal override void Leave() { }
        internal override bool Save() => true;
        internal override void Update() { }

        internal override void Reload()
        {
            _zonePath = null;
            _document = null;
            _ground = null;
            _error = null;
            _fills.Clear();
            _borders.Clear();
            _labels.Clear();
            _look = true;

            try
            {
                var configuration = AssetDatabase.LoadAssetAtPath<GameConfiguration>(CONFIG_PATH);
                if (configuration == null)
                    throw new InvalidOperationException("GameConfiguration asset is missing.");

                using var provider = HeightmapTileProvider.Open(configuration);
                var key = AzgaarEnvironmentalFields.TerrainKey(provider.SourcePath);
                _zonePath = ZoneStore.StorePath(key);
                _document = ZoneStore.Open(provider.Definition, key);
                _zoneStamp = File.GetLastWriteTimeUtc(_zonePath);
                _groundStamp = File.GetLastWriteTimeUtc(TerrainChunkExport.MANIFEST_PATH);
                _ground = WaterGround.Open();
                if (_document != null) BuildLabels();
                if (_document?.FindZone(_selectedZoneID) == null) _selectedZoneID = 0;
            }
            catch (Exception exception)
            {
                _error = exception.Message;
                _document = null;
                _ground = null;
                _zonePath = null;
            }

            RefreshList();
            SceneView.RepaintAll();
        }

        internal override void Focus()
        {
            if (_zonePath == null || File.GetLastWriteTimeUtc(_zonePath) != _zoneStamp)
            {
                Reload();
                return;
            }

            var stamp = File.GetLastWriteTimeUtc(TerrainChunkExport.MANIFEST_PATH);
            if (stamp == _groundStamp) return;
            _groundStamp = stamp;
            _ground = WaterGround.Open();
            _look = true;
            SceneView.RepaintAll();
            RefreshList();
        }

        internal override VisualElement Build()
        {
            var root = new VisualElement();
            root.style.flexGrow = 1f;
            LocalTerrainUI.Pad(root.style, 8f, 8f);

            var header = LocalTerrainUI.Row();
            header.Add(LocalTerrainUI.Heading("Painted zones"));
            header.Add(LocalTerrainUI.Spring());
            header.Add(LocalTerrainUI.Button("Refresh", "Reload the saved World Editor zone raster.", Reload));
            root.Add(header);
            root.Add(LocalTerrainUI.Muted("Read-only preview of zones and subzones saved in World Editor V2 → Zones."));

            var options = LocalTerrainUI.Row(true);
            void Toggle(string name, bool value, Action<bool> apply)
            {
                var toggle = new Toggle(name) { value = value };
                toggle.RegisterValueChangedCallback(changed =>
                {
                    apply(changed.newValue);
                    SceneView.RepaintAll();
                });
                options.Add(toggle);
            }
            Toggle("Fill", _showFill, value => _showFill = value);
            Toggle("Borders", _showBorders, value => _showBorders = value);
            Toggle("Labels", _showLabels, value => _showLabels = value);
            root.Add(options);

            var actions = LocalTerrainUI.Row();
            _status = LocalTerrainUI.Muted("");
            _status.style.flexGrow = 1f;
            actions.Add(_status);
            _frame = LocalTerrainUI.Button("Frame", "Frame the selected painted zone.", () =>
            {
                var zone = _document?.FindZone(_selectedZoneID);
                if (zone != null) Frame(zone);
            });
            actions.Add(_frame);
            root.Add(actions);

            _list = LocalTerrainUI.Well();
            _list.style.flexGrow = 1f;
            root.Add(_list);
            RefreshList();
            return root;
        }

        private void RefreshList()
        {
            if (_list == null) return;
            _list.Clear();
            _frame.SetEnabled(_document?.FindZone(_selectedZoneID) != null);
            _status.text = _error != null ? _error
                : _document == null ? "No saved zones"
                : _ground == null ? "Export terrain tiles to view painted areas"
                : $"{_document.Zones.Count} zones · {_document.Subzones.Count} subzones";

            if (_document == null) return;
            foreach (var zone in _document.Zones)
            {
                var zoneID = (int)zone.ID;
                var selected = zoneID == _selectedZoneID;
                var row = LocalTerrainUI.Row();
                row.style.paddingTop = row.style.paddingBottom = 6f;
                row.style.paddingLeft = 6f;
                row.style.backgroundColor = LocalTerrainUI.RowColour(selected);
                row.Add(LocalTerrainUI.Dot(ZoneDocument.DisplayColour(zone.ID, 0)));
                var label = LocalTerrainUI.Heading(zone.Name);
                label.style.flexGrow = 1f;
                row.Add(label);
                row.RegisterCallback<MouseDownEvent>(click =>
                {
                    if (click.button != 0) return;
                    Select(zoneID);
                    if (click.clickCount >= 2) Frame(zone);
                });
                _list.Add(row);

                if (!selected) continue;
                foreach (var subzone in _document.Subzones)
                {
                    if (subzone.ZoneID != zone.ID) continue;
                    var sub = LocalTerrainUI.Row();
                    sub.style.paddingLeft = 24f;
                    sub.style.paddingTop = sub.style.paddingBottom = 3f;
                    sub.Add(LocalTerrainUI.Dot(ZoneDocument.DisplayColour(zone.ID, subzone.ID)));
                    sub.Add(LocalTerrainUI.Muted(subzone.Name));
                    _list.Add(sub);
                }
            }
        }

        private void Select(int zoneID)
        {
            if (_selectedZoneID == zoneID) return;
            _selectedZoneID = zoneID;
            _look = true;
            RefreshList();
            SceneView.RepaintAll();
        }

        private void Frame(ZoneDocument.Zone zone)
        {
            var view = SceneView.lastActiveSceneView;
            if (view == null || _document == null) return;
            double left = double.PositiveInfinity, right = double.NegativeInfinity;
            double bottom = double.PositiveInfinity, top = double.NegativeInfinity;
            for (var z = 0; z < _document.Depth; z++)
                for (var x = 0; x < _document.Width; x++)
                    if (_document.Nodes[z * _document.Width + x].r == zone.ID)
                    {
                        var wx = _document.MinX + x * _document.SpacingX;
                        var wz = _document.MinZ + z * _document.SpacingZ;
                        left = Math.Min(left, wx); right = Math.Max(right, wx);
                        bottom = Math.Min(bottom, wz); top = Math.Max(top, wz);
                    }

            if (double.IsPositiveInfinity(left))
            {
                if (!zone.Placed) return;
                left = right = zone.MarkerX;
                bottom = top = zone.MarkerZ;
            }

            var centreX = (left + right) * 0.5d;
            var centreZ = (bottom + top) * 0.5d;
            if (!TryPlace(centreX, centreZ, out var centre))
                centre = new Vector3((float)centreX, 0f, (float)centreZ);
            Select(zone.ID);
            view.Frame(new Bounds(centre, new Vector3(
                Mathf.Max((float)(right - left), 64f), 64f,
                Mathf.Max((float)(top - bottom), 64f))), false);
            SceneView.RepaintAll();
        }

        private void BuildLabels()
        {
            var document = _document;
            var zoneCounts = new long[256];
            var zoneX = new double[256];
            var zoneZ = new double[256];
            var subCounts = new long[256 * 256];
            var subX = new double[256 * 256];
            var subZ = new double[256 * 256];

            for (var z = 0; z < document.Depth; z++)
                for (var x = 0; x < document.Width; x++)
                {
                    var node = document.Nodes[z * document.Width + x];
                    if (node.r == 0) continue;
                    zoneCounts[node.r]++;
                    zoneX[node.r] += x; zoneZ[node.r] += z;
                    if (node.g == 0) continue;
                    var key = node.r * 256 + node.g;
                    subCounts[key]++;
                    subX[key] += x; subZ[key] += z;
                }

            foreach (var zone in document.Zones)
            {
                if (zoneCounts[zone.ID] != 0)
                    _labels.Add((zone.Name,
                        document.MinX + zoneX[zone.ID] / zoneCounts[zone.ID] * document.SpacingX,
                        document.MinZ + zoneZ[zone.ID] / zoneCounts[zone.ID] * document.SpacingZ));
                else if (zone.Placed) _labels.Add((zone.Name, zone.MarkerX, zone.MarkerZ));
            }

            foreach (var subzone in document.Subzones)
            {
                var key = subzone.ZoneID * 256 + subzone.ID;
                if (subCounts[key] == 0) continue;
                _labels.Add((subzone.Name,
                    document.MinX + subX[key] / subCounts[key] * document.SpacingX,
                    document.MinZ + subZ[key] / subCounts[key] * document.SpacingZ));
            }
        }

        private bool TryPlace(double x, double z, out Vector3 point)
        {
            point = default;
            if (_ground == null || !_ground.Height((float)x, (float)z, out var height)) return false;
            point = new Vector3((float)x, height + LIFT, (float)z);
            return true;
        }

        private void AddBorder(double x0, double z0, double x1, double z1, int zoneID, bool subzone)
        {
            if (TryPlace(x0, z0, out var a) && TryPlace(x1, z1, out var b))
                _borders.Add((zoneID, subzone, new[] { a, b }));
        }

        private void LookAround(SceneView view)
        {
            _pivot = new Vector2(view.pivot.x, view.pivot.z);
            _look = false;
            _fills.Clear();
            _borders.Clear();
            var d = _document;
            if (d == null || _ground == null
                || _pivot.x + NEAR < d.MinX || _pivot.x - NEAR > d.MinX + d.WorldWidth
                || _pivot.y + NEAR < d.MinZ || _pivot.y - NEAR > d.MinZ + d.WorldDepth) return;

            var x0 = Math.Clamp((int)Math.Floor((_pivot.x - NEAR - d.MinX) / d.SpacingX), 0, d.Width - 1);
            var x1 = Math.Clamp((int)Math.Ceiling((_pivot.x + NEAR - d.MinX) / d.SpacingX), 0, d.Width - 1);
            var z0 = Math.Clamp((int)Math.Floor((_pivot.y - NEAR - d.MinZ) / d.SpacingZ), 0, d.Depth - 1);
            var z1 = Math.Clamp((int)Math.Ceiling((_pivot.y + NEAR - d.MinZ) / d.SpacingZ), 0, d.Depth - 1);

            double X(double index) => Math.Clamp(d.MinX + index * d.SpacingX, d.MinX, d.MinX + d.WorldWidth);
            double Z(double index) => Math.Clamp(d.MinZ + index * d.SpacingZ, d.MinZ, d.MinZ + d.WorldDepth);

            for (var z = z0; z <= z1; z++)
            {
                var low = Z(z - 0.5d);
                var high = Z(z + 0.5d);
                for (var x = x0; x <= x1;)
                {
                    var node = d.Nodes[z * d.Width + x];
                    if (node.r == 0) { x++; continue; }
                    var end = x + 1;
                    while (end <= x1 && end - x < MAX_RUN)
                    {
                        var other = d.Nodes[z * d.Width + end];
                        if (other.r != node.r || other.g != node.g) break;
                        end++;
                    }

                    var left = X(x - 0.5d);
                    var right = X(end - 0.5d);
                    if (TryPlace(left, low, out var a) && TryPlace(left, high, out var b)
                        && TryPlace(right, high, out var c) && TryPlace(right, low, out var e))
                        _fills.Add((node.r, ZoneDocument.DisplayColour(node.r, node.g), new[] { a, b, c, e }));
                    x = end;
                }

                for (var x = x0; x <= x1; x++)
                {
                    var n = d.Nodes[z * d.Width + x];
                    if (n.r == 0) continue;
                    var left = X(x - 0.5d);
                    var right = X(x + 0.5d);

                    if (x == 0 || d.Nodes[z * d.Width + x - 1].r == 0)
                        AddBorder(left, low, left, high, n.r, false);
                    if (z == 0 || d.Nodes[(z - 1) * d.Width + x].r == 0)
                        AddBorder(left, low, right, low, n.r, false);

                    if (x == d.Width - 1)
                        AddBorder(right, low, right, high, n.r, false);
                    else
                    {
                        var next = d.Nodes[z * d.Width + x + 1];
                        if (next.r != n.r || next.g != n.g)
                            AddBorder(right, low, right, high, n.r, next.r == n.r);
                    }

                    if (z == d.Depth - 1)
                        AddBorder(left, high, right, high, n.r, false);
                    else
                    {
                        var next = d.Nodes[(z + 1) * d.Width + x];
                        if (next.r != n.r || next.g != n.g)
                            AddBorder(left, high, right, high, n.r, next.r == n.r);
                    }
                }
            }
        }

        internal override void OnSceneGui(SceneView view)
        {
            if (_document == null || _ground == null || Event.current.type != EventType.Repaint) return;
            var pivot = new Vector2(view.pivot.x, view.pivot.z);
            if (_look || Vector2.Distance(pivot, _pivot) > LOOK_STEP) LookAround(view);

            var oldColour = Handles.color;
            var oldZTest = Handles.zTest;
            try
            {
                Handles.zTest = CompareFunction.Always;
                if (_showFill)
                    foreach (var fill in _fills)
                    {
                        var colour = (Color)fill.Colour;
                        colour.a = _selectedZoneID == 0 || _selectedZoneID == fill.ZoneID ? 0.34f : 0.12f;
                        Handles.color = colour;
                        Handles.DrawAAConvexPolygon(fill.Corners);
                    }

                if (_showBorders)
                    foreach (var border in _borders)
                    {
                        Handles.color = border.Subzone ? SUBZONE_BORDER : ZONE_BORDER;
                        Handles.DrawAAPolyLine(border.Subzone ? 1.5f : 3f, border.Line);
                    }

                if (_showLabels)
                    foreach (var label in _labels)
                    {
                        if (Math.Abs(label.X - _pivot.x) > NEAR || Math.Abs(label.Z - _pivot.y) > NEAR
                            || !TryPlace(label.X, label.Z, out var point)) continue;
                        Handles.color = Color.white;
                        Handles.Label(point + Vector3.up * 2f, label.Name);
                    }
            }
            finally
            {
                Handles.color = oldColour;
                Handles.zTest = oldZTest;
            }
        }

        private void OnHeightsChanged(Terrain terrain, RectInt region, bool synced)
        {
            if (!synced) return;
            _ground?.Forget(terrain);
            _look = true;
            SceneView.RepaintAll();
        }

        private void OnUndo()
        {
            _ground?.Forget();
            _look = true;
            SceneView.RepaintAll();
        }
    }
}
