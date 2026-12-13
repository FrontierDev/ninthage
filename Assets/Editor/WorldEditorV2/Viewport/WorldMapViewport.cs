using Game.Editor.WorldEditorV2.Data;
using Game.Editor.WorldEditorV2.Heightmaps;
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Viewport
{
    /// <summary>Owns map navigation and the window's bounded chunk selection.</summary>
    public sealed class WorldMapViewport
    {
        private readonly WorldAuthoringDefinition _definition;
        private readonly HeightmapPreview _preview;
        private readonly HashSet<Vector2Int> _selection = new();
        private double _centerX, _centerZ, _metresPerPixel;
        private int _control, _dragButton = -1;
        private Vector2Int _dragStart;
        private bool _rectangleDrag;

        /// <summary>Gets the selected chunks.</summary>
        public IReadOnlyCollection<Vector2Int> Selection => _selection;
        /// <summary>Gets the pointer and scale status for the viewport.</summary>
        public string Status { get; private set; } = "";

        /// <summary>Initializes a viewport for a validated world source.</summary>
        public WorldMapViewport(WorldAuthoringDefinition definition, HeightmapPreview preview)
        {
            _definition = definition;
            _preview = preview;
        }

        private Vector2 WorldToGUI(Rect rect, double x, double z) => new(
            rect.center.x + (float)((x - _centerX) / _metresPerPixel),
            rect.center.y - (float)((z - _centerZ) / _metresPerPixel));

        private (double x, double z) GUIToWorld(Rect rect, Vector2 point) => (
            _centerX + (point.x - rect.center.x) * _metresPerPixel,
            _centerZ - (point.y - rect.center.y) * _metresPerPixel);

        private void ClampCenter()
        {
            _centerX = Math.Clamp(_centerX, _definition.MinX, _definition.MinX + _definition.Width);
            _centerZ = Math.Clamp(_centerZ, _definition.MinZ, _definition.MinZ + _definition.Depth);
        }

        private double FitScale(Rect rect) => Math.Max(_definition.Width / Math.Max(1, rect.width),
            _definition.Depth / Math.Max(1, rect.height));

        /// <summary>Frames the configured map without loading terrain.</summary>
        public void FrameWorld(Rect rect)
        {
            _centerX = _definition.MinX + _definition.Width * 0.5d;
            _centerZ = _definition.MinZ + _definition.Depth * 0.5d;
            _metresPerPixel = Math.Max(0.125d, FitScale(rect));
        }

        private void Zoom(Rect rect, Vector2 point, float wheelDelta)
        {
            var before = GUIToWorld(rect, point);
            _metresPerPixel = Math.Clamp(_metresPerPixel * Math.Pow(1.15d, wheelDelta),
                0.125d, Math.Max(0.125d, FitScale(rect) * 4d));
            var after = GUIToWorld(rect, point);
            _centerX += before.x - after.x;
            _centerZ += before.z - after.z;
            ClampCenter();
        }

        private bool TryGetChunk(Rect rect, Vector2 point, out Vector2Int chunk)
        {
            var world = GUIToWorld(rect, point);
            if (world.x < _definition.MinX || world.x >= _definition.MinX + _definition.Width
                || world.z < _definition.MinZ || world.z >= _definition.MinZ + _definition.Depth)
            {
                chunk = default;
                return false;
            }
            chunk = _definition.GetChunk(world.x, world.z);
            return true;
        }

        private bool TrySelectRectangle(Vector2Int first, Vector2Int last, bool additive)
        {
            var minX = Math.Max(Math.Min(first.x, last.x), _definition.MinChunk.x);
            var minZ = Math.Max(Math.Min(first.y, last.y), _definition.MinChunk.y);
            var maxX = Math.Min(Math.Max(first.x, last.x), _definition.MaxChunkExclusive.x - 1);
            var maxZ = Math.Min(Math.Max(first.y, last.y), _definition.MaxChunkExclusive.y - 1);
            var width = (long)maxX - minX + 1;
            var depth = (long)maxZ - minZ + 1;
            if (width <= 0 || depth <= 0 || width > 64 || depth > 64 || width * depth > 64)
                return false;
            var next = additive ? new HashSet<Vector2Int>(_selection) : new HashSet<Vector2Int>();
            for (var z = minZ; z <= maxZ; z++)
                for (var x = minX; x <= maxX; x++)
                    next.Add(new Vector2Int(x, z));
            if (next.Count > 64)
                return false;
            _selection.Clear();
            _selection.UnionWith(next);
            return true;
        }

        /// <summary>Clears the current selection.</summary>
        public void ClearSelection() => _selection.Clear();

        /// <summary>Draws the clipped map and handles navigation and selection input.</summary>
        public bool Draw(Rect rect, bool showHeightmap, bool showGrid, float seaLevel, float contourInterval, bool hillshade)
        {
            GUI.BeginGroup(rect);
            try
            {
                var local = new Rect(0, 0, rect.width, rect.height);
                var changed = HandleInput(local);
                if (Event.current.type == EventType.Repaint)
                {
                    EditorGUI.DrawRect(local, new Color(0.14f, 0.14f, 0.14f));
                    if (showHeightmap && _preview != null && _preview.IsBuilt)
                        DrawHeightmap(local, seaLevel, contourInterval, hillshade);
                    if (showGrid && _definition.ChunkSize / _metresPerPixel >= 12d)
                        DrawGrid(local);
                    foreach (var chunk in _selection)
                        DrawOutline(ChunkRect(local, chunk), Color.yellow);
                }
                return changed;
            }
            finally { GUI.EndGroup(); }
        }

        private bool HandleInput(Rect rect)
        {
            var e = Event.current;
            var point = e.mousePosition;
            var inside = rect.Contains(point);
            _control = GUIUtility.GetControlID(FocusType.Passive);
            if (inside)
            {
                var world = GUIToWorld(rect, point);
                Status = TryGetChunk(rect, point, out var underPointer)
                    ? $"X {world.x:F1}  Z {world.z:F1}  Chunk {underPointer.x}, {underPointer.y}  |  {_metresPerPixel:F3} m/pt"
                    : $"Outside world  |  {_metresPerPixel:F3} m/pt";
                if (e.type == EventType.MouseMove) return true;
            }
            if (inside && e.type == EventType.ScrollWheel)
            {
                Zoom(rect, point, e.delta.y);
                e.Use();
                return true;
            }
            if (inside && e.type == EventType.MouseDown && GUIUtility.hotControl == 0)
            {
                if (e.button == 1 || e.button == 2)
                {
                    _dragButton = e.button;
                    GUIUtility.hotControl = _control;
                    e.Use();
                    return true;
                }
                if (e.button == 0 && TryGetChunk(rect, point, out var chunk))
                {
                    if (e.shift)
                    {
                        _dragStart = chunk;
                        _rectangleDrag = true;
                        _dragButton = 0;
                        GUIUtility.hotControl = _control;
                    }
                    else if (e.control || e.command)
                    {
                        if (!_selection.Remove(chunk) && _selection.Count < 64) _selection.Add(chunk);
                    }
                    else TrySelectRectangle(chunk, chunk, false);
                    e.Use();
                    return true;
                }
            }
            if (GUIUtility.hotControl == _control && e.type == EventType.MouseDrag)
            {
                if (_dragButton == 1 || _dragButton == 2)
                {
                    _centerX -= e.delta.x * _metresPerPixel;
                    _centerZ += e.delta.y * _metresPerPixel;
                    ClampCenter();
                }
                e.Use();
                return true;
            }
            if (GUIUtility.hotControl == _control && (e.type == EventType.MouseUp || e.type == EventType.Ignore))
            {
                if (_rectangleDrag && e.type == EventType.MouseUp)
                {
                    var world = GUIToWorld(rect, point);
                    var size = _definition.ChunkSize;
                    var x = (int)Math.Clamp(Math.Floor((world.x + size * 0.5d) / size),
                        _definition.MinChunk.x, (double)_definition.MaxChunkExclusive.x - 1);
                    var z = (int)Math.Clamp(Math.Floor((world.z + size * 0.5d) / size),
                        _definition.MinChunk.y, (double)_definition.MaxChunkExclusive.y - 1);
                    TrySelectRectangle(_dragStart, new Vector2Int(x, z), true);
                }
                _rectangleDrag = false;
                _dragButton = -1;
                GUIUtility.hotControl = 0;
                if (e.type != EventType.Ignore) e.Use();
                return true;
            }
            return false;
        }

        private void DrawHeightmap(Rect rect, float seaLevel, float contourInterval, bool hillshade)
        {
            var a = GUIToWorld(rect, new Vector2(0, rect.height));
            var b = GUIToWorld(rect, new Vector2(rect.width, 0));
            var minX = Math.Clamp((a.x - _definition.MinX) / _definition.Width, 0d, 1d);
            var minZ = Math.Clamp((a.z - _definition.MinZ) / _definition.Depth, 0d, 1d);
            var maxX = Math.Clamp((b.x - _definition.MinX) / _definition.Width, 0d, 1d);
            var maxZ = Math.Clamp((b.z - _definition.MinZ) / _definition.Depth, 0d, 1d);
            if (minX >= maxX || minZ >= maxZ) return;
            var level = 0;
            while (level + 1 < _preview.LevelCount)
            {
                var size = _preview.GetLevelSize(level);
                var firstX = (long)Math.Floor(minX * size.x) / 256;
                var lastX = ((long)Math.Ceiling(maxX * size.x) - 1) / 256;
                var firstZ = (long)Math.Floor(minZ * size.y) / 256;
                var lastZ = ((long)Math.Ceiling(maxZ * size.y) - 1) / 256;
                var texel = Math.Min(_definition.Width / size.x, _definition.Depth / size.y) / _metresPerPixel;
                if (texel >= 0.5d && (lastX - firstX + 1) * (lastZ - firstZ + 1) <= 64) break;
                level++;
            }
            var dimensions = _preview.GetLevelSize(level);
            var x0 = (int)((long)Math.Floor(minX * dimensions.x) / 256);
            var x1 = (int)(((long)Math.Ceiling(maxX * dimensions.x) - 1) / 256);
            var z0 = (int)((long)Math.Floor(minZ * dimensions.y) / 256);
            var z1 = (int)(((long)Math.Ceiling(maxZ * dimensions.y) - 1) / 256);
            for (var z = z0; z <= z1; z++)
                for (var x = x0; x <= x1; x++)
                {
                    var left = _definition.MinX + (long)x * 256d / dimensions.x * _definition.Width;
                    var right = _definition.MinX + Math.Min((long)(x + 1) * 256, dimensions.x) / (double)dimensions.x * _definition.Width;
                    var bottom = _definition.MinZ + (long)z * 256d / dimensions.y * _definition.Depth;
                    var top = _definition.MinZ + Math.Min((long)(z + 1) * 256, dimensions.y) / (double)dimensions.y * _definition.Depth;
                    var p0 = WorldToGUI(rect, left, top);
                    var p1 = WorldToGUI(rect, right, bottom);
                    var tileRect = Rect.MinMaxRect(p0.x, p0.y, p1.x, p1.y);
                    var matrix = GUI.matrix;
                    try
                    {
                        GUIUtility.ScaleAroundPivot(new Vector2(1, -1), tileRect.center);
                        _preview.DrawTile(tileRect, level, new Vector2Int(x, z), seaLevel, contourInterval, hillshade);
                    }
                    finally { GUI.matrix = matrix; }
                }
        }

        private Rect ChunkRect(Rect rect, Vector2Int chunk)
        {
            var size = _definition.ChunkSize;
            var a = WorldToGUI(rect, (chunk.x - 0.5d) * size, (chunk.y + 0.5d) * size);
            var b = WorldToGUI(rect, (chunk.x + 0.5d) * size, (chunk.y - 0.5d) * size);
            return Rect.MinMaxRect(a.x, a.y, b.x, b.y);
        }

        private void DrawGrid(Rect rect)
        {
            var a = GUIToWorld(rect, new Vector2(0, rect.height));
            var b = GUIToWorld(rect, new Vector2(rect.width, 0));
            var size = _definition.ChunkSize;
            var minX = (int)Math.Max(_definition.MinChunk.x, Math.Min(_definition.MaxChunkExclusive.x - 1d, Math.Floor((a.x + size * 0.5d) / size)));
            var minZ = (int)Math.Max(_definition.MinChunk.y, Math.Min(_definition.MaxChunkExclusive.y - 1d, Math.Floor((a.z + size * 0.5d) / size)));
            var maxX = (int)Math.Max(_definition.MinChunk.x, Math.Min(_definition.MaxChunkExclusive.x - 1d, Math.Floor((b.x + size * 0.5d) / size)));
            var maxZ = (int)Math.Max(_definition.MinChunk.y, Math.Min(_definition.MaxChunkExclusive.y - 1d, Math.Floor((b.z + size * 0.5d) / size)));
            for (var z = minZ; z <= maxZ; z++)
                for (var x = minX; x <= maxX; x++)
                    DrawOutline(ChunkRect(rect, new Vector2Int(x, z)), new Color(1, 1, 1, 0.25f));
        }

        private static void DrawOutline(Rect rect, Color color)
        {
            EditorGUI.DrawRect(new Rect(rect.xMin, rect.yMin, rect.width, 1), color);
            EditorGUI.DrawRect(new Rect(rect.xMin, rect.yMax - 1, rect.width, 1), color);
            EditorGUI.DrawRect(new Rect(rect.xMin, rect.yMin, 1, rect.height), color);
            EditorGUI.DrawRect(new Rect(rect.xMax - 1, rect.yMin, 1, rect.height), color);
        }
    }
}
