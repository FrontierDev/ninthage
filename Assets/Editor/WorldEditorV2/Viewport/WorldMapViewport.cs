using Game.Editor.WorldEditorV2.Data;
using Game.Editor.WorldEditorV2.Heightmaps;
using Game.Editor.WorldEditorV2.Scenes;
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
        private HeightmapPreview _preview;
        private readonly HashSet<Vector2Int> _selection = new();
        private double _centerX, _centerZ, _metresPerPixel = 0.125d;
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

        /// <summary>Changes the displayed raster without changing navigation or selection.</summary>
        public void SetPreview(HeightmapPreview preview) => _preview = preview;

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

        /// <summary>Draws a fitted regional preview without changing map navigation or selection.</summary>
        public void DrawRegionalPreview(Rect rect, Texture2D texture, Material material)
        {
            GUI.BeginGroup(rect);
            try
            {
                if (Event.current.type != EventType.Repaint || rect.width <= 1f || rect.height <= 1f) return;
                var local = new Rect(0, 0, rect.width, rect.height);
                EditorGUI.DrawRect(local, new Color(0.14f, 0.14f, 0.14f));
                var aspect = (texture.width - 1f) / (texture.height - 1f);
                var width = Mathf.Min(local.width, local.height * aspect);
                var height = width / aspect;
                var fitted = new Rect((local.width - width) * 0.5f, (local.height - height) * 0.5f, width, height);
                EditorGUI.DrawPreviewTexture(fitted, texture, material, ScaleMode.StretchToFill);
            }
            finally { GUI.EndGroup(); }
        }

        /// <summary>Draws the clipped map and handles navigation and selection input.</summary>
        public bool Draw(Rect rect, bool showHeightmap, bool showGrid, float seaLevel, float contourInterval, bool hillshade,
            TerrainTileSceneService sceneService = null)
        {
            GUI.BeginGroup(rect);
            try
            {
                var local = new Rect(0, 0, rect.width, rect.height);
                var changed = HandleInput(local);
                if (sceneService != null)
                {
                    if (local.Contains(Event.current.mousePosition) && TryGetChunk(local, Event.current.mousePosition, out var pointer))
                    {
                        var state = sceneService.GetDisplayState(pointer);
                        if (state.Inconsistent) Status = state.Error;
                    }
                    else
                        foreach (var selected in _selection)
                        {
                            var state = sceneService.GetDisplayState(selected);
                            if (state.Inconsistent) { Status = state.Error; break; }
                        }
                }
                if (Event.current.type == EventType.Repaint && rect.width > 1 && rect.height > 1)
                {
                    EditorGUI.DrawRect(local, new Color(0.14f, 0.14f, 0.14f));
                    if (showHeightmap && _preview != null && _preview.IsBuilt)
                        DrawHeightmap(local, seaLevel, contourInterval, hillshade);
                    var grid = showGrid && _definition.ChunkSize / _metresPerPixel >= 12d;
                    if (grid && TryGetVisibleChunks(local, out var minX, out var maxX, out var minZ, out var maxZ))
                    {
                        if (sceneService != null)
                            foreach (var chunk in sceneService.EnumerateDisplayChunks(minX, maxX, minZ, maxZ))
                                DrawState(local, chunk, sceneService.GetDisplayState(chunk));
                        DrawGrid(local, minX, maxX, minZ, maxZ);
                    }
                    foreach (var chunk in _selection)
                    {
                        if (sceneService != null && !grid)
                            DrawState(local, chunk, sceneService.GetDisplayState(chunk));
                        DrawOutline(ChunkRect(local, chunk), local, Color.yellow);
                    }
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

        private static bool TryIntersect(Rect a, Rect b, out Rect intersection)
        {
            var left = Mathf.Max(a.xMin, b.xMin);
            var top = Mathf.Max(a.yMin, b.yMin);
            var right = Mathf.Min(a.xMax, b.xMax);
            var bottom = Mathf.Min(a.yMax, b.yMax);
            intersection = Rect.MinMaxRect(left, top, right, bottom);
            return right > left && bottom > top;
        }

        private static double SourceIndex(double world, double min, double extent, int count)
            => Math.Clamp((world - min) / extent, 0d, 1d) * (count - 1d);

        private static double TileBoundary(int tile, double stride, int sourceCount)
            => Math.Clamp(tile * 256d * stride - 0.5d, 0d, sourceCount - 1d);

        private static int FirstTile(double sourceIndex, double stride, int levelCount)
            => Math.Clamp((int)Math.Floor((sourceIndex + 0.5d) / (stride * 256d)), 0, (levelCount - 1) / 256);

        private static int LastTile(double sourceIndex, double stride, int levelCount)
            => Math.Clamp((int)Math.Ceiling((sourceIndex + 0.5d) / (stride * 256d)) - 1, 0, (levelCount - 1) / 256);

        private static double TileUV(double sourceIndex, double stride, int tile)
            => ((sourceIndex - (stride - 1d) * 0.5d) / stride - tile * 256d + 1.5d) / 258d;

        private void DrawHeightmap(Rect rect, float seaLevel, float contourInterval, bool hillshade)
        {
            var a = GUIToWorld(rect, new Vector2(0, rect.height));
            var b = GUIToWorld(rect, new Vector2(rect.width, 0));
            var minX = SourceIndex(a.x, _definition.MinX, _definition.Width, _definition.SourceWidth);
            var minZ = SourceIndex(a.z, _definition.MinZ, _definition.Depth, _definition.SourceHeight);
            var maxX = SourceIndex(b.x, _definition.MinX, _definition.Width, _definition.SourceWidth);
            var maxZ = SourceIndex(b.z, _definition.MinZ, _definition.Depth, _definition.SourceHeight);
            if (minX >= maxX || minZ >= maxZ) return;
            var level = 0;
            while (level + 1 < _preview.LevelCount)
            {
                var size = _preview.GetLevelSize(level);
                var step = Math.Pow(2d, level);
                var firstX = FirstTile(minX, step, size.x);
                var lastX = LastTile(maxX, step, size.x);
                var firstZ = FirstTile(minZ, step, size.y);
                var lastZ = LastTile(maxZ, step, size.y);
                var texel = Math.Min(_definition.Width / (_definition.SourceWidth - 1d),
                    _definition.Depth / (_definition.SourceHeight - 1d)) * step / _metresPerPixel;
                if (texel >= 0.5d && (long)(lastX - firstX + 1) * (lastZ - firstZ + 1) <= 64) break;
                level++;
            }
            var dimensions = _preview.GetLevelSize(level);
            var stride = Math.Pow(2d, level);
            var x0 = FirstTile(minX, stride, dimensions.x);
            var x1 = LastTile(maxX, stride, dimensions.x);
            var z0 = FirstTile(minZ, stride, dimensions.y);
            var z1 = LastTile(maxZ, stride, dimensions.y);
            for (var z = z0; z <= z1; z++)
                for (var x = x0; x <= x1; x++)
                {
                    var left = _definition.MinX + TileBoundary(x, stride, _definition.SourceWidth) / (_definition.SourceWidth - 1d) * _definition.Width;
                    var right = _definition.MinX + TileBoundary(x + 1, stride, _definition.SourceWidth) / (_definition.SourceWidth - 1d) * _definition.Width;
                    var bottom = _definition.MinZ + TileBoundary(z, stride, _definition.SourceHeight) / (_definition.SourceHeight - 1d) * _definition.Depth;
                    var top = _definition.MinZ + TileBoundary(z + 1, stride, _definition.SourceHeight) / (_definition.SourceHeight - 1d) * _definition.Depth;
                    var p0 = WorldToGUI(rect, left, top);
                    var p1 = WorldToGUI(rect, right, bottom);
                    var tileRect = Rect.MinMaxRect(p0.x, p0.y, p1.x, p1.y);
                    if (!TryIntersect(tileRect, rect, out var clipped)) continue;
                    var lower = GUIToWorld(rect, new Vector2(clipped.xMin, clipped.yMax));
                    var upper = GUIToWorld(rect, new Vector2(clipped.xMax, clipped.yMin));
                    var u0 = TileUV(SourceIndex(lower.x, _definition.MinX, _definition.Width, _definition.SourceWidth), stride, x);
                    var u1 = TileUV(SourceIndex(upper.x, _definition.MinX, _definition.Width, _definition.SourceWidth), stride, x);
                    var v0 = TileUV(SourceIndex(lower.z, _definition.MinZ, _definition.Depth, _definition.SourceHeight), stride, z);
                    var v1 = TileUV(SourceIndex(upper.z, _definition.MinZ, _definition.Depth, _definition.SourceHeight), stride, z);
                    var uvScaleOffset = new Vector4((float)(u1 - u0), (float)(v1 - v0), (float)u0, (float)v0);
                    _preview.DrawTile(clipped, level, new Vector2Int(x, z), uvScaleOffset, seaLevel, contourInterval, hillshade);
                }
        }

        private Rect ChunkRect(Rect rect, Vector2Int chunk)
        {
            var size = _definition.ChunkSize;
            var a = WorldToGUI(rect, (chunk.x - 0.5d) * size, (chunk.y + 0.5d) * size);
            var b = WorldToGUI(rect, (chunk.x + 0.5d) * size, (chunk.y - 0.5d) * size);
            return Rect.MinMaxRect(a.x, a.y, b.x, b.y);
        }

        private bool TryGetVisibleChunks(Rect rect, out int minX, out int maxX, out int minZ, out int maxZ)
        {
            minX = maxX = minZ = maxZ = 0;
            var a = GUIToWorld(rect, new Vector2(0, rect.height));
            var b = GUIToWorld(rect, new Vector2(rect.width, 0));
            if (b.x <= _definition.MinX || a.x >= _definition.MinX + _definition.Width
                || b.z <= _definition.MinZ || a.z >= _definition.MinZ + _definition.Depth) return false;
            var size = _definition.ChunkSize;
            minX = (int)Math.Max(_definition.MinChunk.x, Math.Min(_definition.MaxChunkExclusive.x - 1d, Math.Floor((a.x + size * 0.5d) / size)));
            minZ = (int)Math.Max(_definition.MinChunk.y, Math.Min(_definition.MaxChunkExclusive.y - 1d, Math.Floor((a.z + size * 0.5d) / size)));
            maxX = (int)Math.Max(_definition.MinChunk.x, Math.Min(_definition.MaxChunkExclusive.x - 1d, Math.Ceiling((b.x + size * 0.5d) / size) - 1d));
            maxZ = (int)Math.Max(_definition.MinChunk.y, Math.Min(_definition.MaxChunkExclusive.y - 1d, Math.Ceiling((b.z + size * 0.5d) / size) - 1d));
            return minX <= maxX && minZ <= maxZ;
        }

        private void DrawGrid(Rect rect, int minX, int maxX, int minZ, int maxZ)
        {
            var size = _definition.ChunkSize;
            var a = WorldToGUI(rect, (minX - 0.5d) * size, (maxZ + 0.5d) * size);
            var b = WorldToGUI(rect, (maxX + 0.5d) * size, (minZ - 0.5d) * size);
            var color = new Color(1f, 1f, 1f, 0.25f);
            for (long x = minX; x <= (long)maxX + 1; x++)
            {
                var p = WorldToGUI(rect, (x - 0.5d) * size, 0d);
                if (TryIntersect(new Rect(p.x - 0.5f, a.y, 1f, b.y - a.y), rect, out var line)) EditorGUI.DrawRect(line, color);
            }
            for (long z = minZ; z <= (long)maxZ + 1; z++)
            {
                var p = WorldToGUI(rect, 0d, (z - 0.5d) * size);
                if (TryIntersect(new Rect(a.x, p.y - 0.5f, b.x - a.x, 1f), rect, out var line)) EditorGUI.DrawRect(line, color);
            }
        }

        private void DrawState(Rect rect, Vector2Int chunk, TerrainTileSceneService.TileDisplayState state)
        {
            if (!TryIntersect(ChunkRect(rect, chunk), rect, out var clipped)) return;
            if (state.Inconsistent)
            {
                EditorGUI.DrawRect(clipped, new Color(1f, 0f, 0.7f, 0.5f));
                return;
            }
            if (state.Generated) EditorGUI.DrawRect(clipped, new Color(0f, 0.7f, 0.15f, 0.28f));
            if (state.Loaded) EditorGUI.DrawRect(clipped, new Color(0f, 0.35f, 1f, 0.35f));
            if (state.Modified) EditorGUI.DrawRect(clipped, new Color(1f, 0.45f, 0f, 0.45f));
        }

        private static void DrawOutline(Rect rect, Rect clip, Color color)
        {
            if (TryIntersect(new Rect(rect.xMin, rect.yMin, rect.width, 1), clip, out var top)) EditorGUI.DrawRect(top, color);
            if (TryIntersect(new Rect(rect.xMin, rect.yMax - 1, rect.width, 1), clip, out var bottom)) EditorGUI.DrawRect(bottom, color);
            if (TryIntersect(new Rect(rect.xMin, rect.yMin, 1, rect.height), clip, out var left)) EditorGUI.DrawRect(left, color);
            if (TryIntersect(new Rect(rect.xMax - 1, rect.yMin, 1, rect.height), clip, out var right)) EditorGUI.DrawRect(right, color);
        }
    }
}
