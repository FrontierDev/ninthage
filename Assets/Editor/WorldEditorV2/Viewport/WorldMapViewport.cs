using Game.Editor.WorldEditorV2.Data;
using Game.Editor.WorldEditorV2.Heightmaps;
using Game.Editor.WorldEditorV2.Scenes;
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Viewport
{
    /// <summary>Identifies the active map selection unit.</summary>
    public enum MapSelectionMode { None, Regions, Chunks }
    /// <summary>Owns map navigation and the window's bounded chunk selection.</summary>
    public sealed class WorldMapViewport
    {
        private readonly WorldAuthoringDefinition _definition;
        private HeightmapPreview _preview;
        private readonly HashSet<Vector2Int> _selection = new();
        private readonly HashSet<Vector2Int> _regionSelection = new();
        private double _centerX, _centerZ, _metresPerPixel = 0.125d;
        private int _control, _dragButton = -1;
        private Vector2Int _dragStart;
        private bool _rectangleDrag;
        private string _selectionError;

        /// <summary>Gets the selected chunks.</summary>
        public IReadOnlyCollection<Vector2Int> Selection => _selection;
        /// <summary>Gets the selected regional coordinates.</summary>
        public IReadOnlyCollection<Vector2Int> RegionSelection => _regionSelection;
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

        private bool TrySelectRectangle(Vector2Int first, Vector2Int last, bool additive, MapSelectionMode mode)
        {
            var region = mode == MapSelectionMode.Regions;
            var selection = region ? _regionSelection : _selection;
            var limit = region ? 4 : 64;
            var minX = Math.Min(first.x, last.x); var minZ = Math.Min(first.y, last.y);
            var maxX = Math.Max(first.x, last.x); var maxZ = Math.Max(first.y, last.y);
            var width = (long)maxX - minX + 1;
            var depth = (long)maxZ - minZ + 1;
            if (width <= 0 || depth <= 0 || width > limit || depth > limit || width * depth > limit)
                return false;
            var next = additive ? new HashSet<Vector2Int>(selection) : new HashSet<Vector2Int>();
            for (var z = minZ; z <= maxZ; z++)
                for (var x = minX; x <= maxX; x++)
                    next.Add(new Vector2Int(x, z));
            if (next.Count > limit)
                return false;
            selection.Clear();
            selection.UnionWith(next);
            return true;
        }

        /// <summary>Clears the current selection.</summary>
        public void ClearSelection() { _selection.Clear(); _selectionError = null; }
        /// <summary>Clears the selected regions.</summary>
        public void ClearRegionSelection() { _regionSelection.Clear(); _selectionError = null; }
        /// <summary>Releases this viewport's active drag without affecting other controls.</summary>
        public void CancelInteraction()
        {
            if (GUIUtility.hotControl == _control && _control != 0) GUIUtility.hotControl = 0;
            _rectangleDrag = false; _dragButton = -1; _selectionError = null;
        }

        private bool TryGetSelectionCell(Rect rect, Vector2 point, MapSelectionMode mode, out Vector2Int cell)
        {
            cell = default;
            if (mode == MapSelectionMode.None || !TryGetChunk(rect, point, out var chunk)) return false;
            cell = mode == MapSelectionMode.Regions ? RegionalHeightmapProvider.GetRegion(_definition, chunk) : chunk;
            return true;
        }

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
            MapSelectionMode mode, TerrainTileSceneService sceneService = null,
            IReadOnlyList<AuthoredMountain> mountains = null, int selectedMountainId = 0,
            Action<int, double, double> mountainClick = null)
        {
            GUI.BeginGroup(rect);
            try
            {
                var local = new Rect(0, 0, rect.width, rect.height);
                var changed = TryHandleMountainClick(local, mountains, mountainClick) || HandleInput(local, mode);
                if (mode == MapSelectionMode.Chunks && sceneService != null)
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
                    var grid = mode == MapSelectionMode.Chunks && showGrid && _definition.ChunkSize / _metresPerPixel >= 12d;
                    if (grid && TryGetVisibleChunks(local, out var minX, out var maxX, out var minZ, out var maxZ))
                    {
                        if (sceneService != null)
                            foreach (var chunk in sceneService.EnumerateDisplayChunks(minX, maxX, minZ, maxZ))
                                DrawState(local, chunk, sceneService.GetDisplayState(chunk));
                        DrawGrid(local, minX, maxX, minZ, maxZ);
                    }
                    if (mode == MapSelectionMode.Regions)
                    {
                        if (showGrid && _definition.ChunkSize * (double)RegionalHeightmapProvider.REGION_CHUNKS / _metresPerPixel >= 12d)
                            DrawRegionGrid(local);
                    }
                    DrawAuthoredMountains(local, mountains, selectedMountainId);
                    if (mode == MapSelectionMode.Regions)
                    {
                        foreach (var region in _regionSelection) DrawOutline(RegionRect(local, region), local, Color.yellow);
                    }
                    if (mode == MapSelectionMode.Chunks) foreach (var chunk in _selection)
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

        private bool TryHandleMountainClick(Rect rect, IReadOnlyList<AuthoredMountain> mountains,
            Action<int, double, double> click)
        {
            var e = Event.current;
            if (click == null || e.type != EventType.MouseDown || e.button != 0
                || GUIUtility.hotControl != 0 || !rect.Contains(e.mousePosition)) return false;
            var point = e.mousePosition;
            var world = GUIToWorld(rect, point);
            var hit = 0;
            var best = 81f;
            if (mountains != null)
                for (var i = 0; i < mountains.Count; i++)
                {
                    var m = mountains[i];
                    var p = WorldToGUI(rect, _definition.MinX + m.X, _definition.MinZ + m.Z);
                    var distance = (p - point).sqrMagnitude;
                    if (distance < best || (distance == best && (hit == 0 || m.Id < hit)))
                    {
                        best = distance;
                        hit = m.Id;
                    }
                }
            e.Use();
            click(hit, world.x, world.z);
            return true;
        }

        private void DrawAuthoredMountains(Rect rect, IReadOnlyList<AuthoredMountain> mountains, int selectedId)
        {
            if (mountains == null) return;
            var marker = new Color(0.98f, 0.82f, 0.44f, 1f);
            var outline = new Color(0.98f, 0.82f, 0.44f, 0.8f);
            var dark = new Color(0.18f, 0.14f, 0.08f, 1f);
            for (var i = 0; i < mountains.Count; i++)
            {
                var m = mountains[i];
                var p = WorldToGUI(rect, _definition.MinX + m.X, _definition.MinZ + m.Z);
                if (m.Id == selectedId)
                {
                    var previous = Handles.color;
                    Handles.BeginGUI();
                    try
                    {
                        Handles.color = outline;
                        var first = m.BoundaryPoint(0f);
                        var a = WorldToGUI(rect, _definition.MinX + first.x, _definition.MinZ + first.y);
                        for (var k = 1; k <= 64; k++)
                        {
                            var boundary = m.BoundaryPoint(2f * Mathf.PI * k / 64f);
                            var b = WorldToGUI(rect, _definition.MinX + boundary.x, _definition.MinZ + boundary.y);
                            if (ClipMountainLine(rect, a, b, out var from, out var to))
                                Handles.DrawLine(from, to);
                            a = b;
                        }
                    }
                    finally
                    {
                        Handles.color = previous;
                        Handles.EndGUI();
                    }
                }
                var size = m.Id == selectedId ? 9f : 5f;
                if (TryIntersect(new Rect(p.x - size * 0.5f - 1f, p.y - size * 0.5f - 1f, size + 2f, size + 2f),
                    rect, out var outer)) EditorGUI.DrawRect(outer, dark);
                if (TryIntersect(new Rect(p.x - size * 0.5f, p.y - size * 0.5f, size, size),
                    rect, out var inner)) EditorGUI.DrawRect(inner, marker);
            }
        }

        private static bool ClipMountainLine(Rect rect, Vector2 a, Vector2 b, out Vector2 from, out Vector2 to)
        {
            var d = b - a;
            var lo = 0f;
            var hi = 1f;
            from = to = default;
            if (!ClipMountainEdge(-d.x, a.x - rect.xMin, ref lo, ref hi)
                || !ClipMountainEdge(d.x, rect.xMax - a.x, ref lo, ref hi)
                || !ClipMountainEdge(-d.y, a.y - rect.yMin, ref lo, ref hi)
                || !ClipMountainEdge(d.y, rect.yMax - a.y, ref lo, ref hi))
                return false;
            from = a + d * lo;
            to = a + d * hi;
            return true;
        }

        private static bool ClipMountainEdge(float p, float q, ref float lo, ref float hi)
        {
            if (p == 0f) return q >= 0f;
            var t = q / p;
            if (p < 0f)
            {
                if (t > hi) return false;
                lo = Mathf.Max(lo, t);
            }
            else
            {
                if (t < lo) return false;
                hi = Mathf.Min(hi, t);
            }
            return true;
        }

        private bool HandleInput(Rect rect, MapSelectionMode mode)
        {
            var e = Event.current;
            var point = e.mousePosition;
            var inside = rect.Contains(point);
            _control = GUIUtility.GetControlID(FocusType.Passive);
            if (inside)
            {
                var world = GUIToWorld(rect, point);
                Status = TryGetSelectionCell(rect, point, mode, out var underPointer)
                    ? $"X {world.x:F1}  Z {world.z:F1}  {(mode == MapSelectionMode.Regions ? "Region" : "Chunk")} {underPointer.x}, {underPointer.y}  |  {_metresPerPixel:F3} m/pt"
                    : $"Outside world  |  {_metresPerPixel:F3} m/pt";
                if (mode == MapSelectionMode.None && TryGetChunk(rect, point, out _)) Status = $"X {world.x:F1}  Z {world.z:F1}  |  {_metresPerPixel:F3} m/pt";
                if (mode == MapSelectionMode.Regions && _definition.ChunkSize * (double)RegionalHeightmapProvider.REGION_CHUNKS / _metresPerPixel < 12d)
                    Status += "  |  Zoom in for region precision";
                if (!string.IsNullOrEmpty(_selectionError)) Status += "  |  " + _selectionError;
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
                if (e.button == 0 && TryGetSelectionCell(rect, point, mode, out var chunk))
                {
                    _selectionError = null;
                    if (e.shift)
                    {
                        _dragStart = chunk;
                        _rectangleDrag = true;
                        _dragButton = 0;
                        GUIUtility.hotControl = _control;
                    }
                    else if (e.control || e.command)
                    {
                        var selection = mode == MapSelectionMode.Regions ? _regionSelection : _selection;
                        var limit = mode == MapSelectionMode.Regions ? 4 : 64;
                        if (!selection.Remove(chunk))
                        {
                            if (selection.Count < limit) selection.Add(chunk);
                            else Status = _selectionError = $"Selection limit is {limit}.";
                        }
                    }
                    else TrySelectRectangle(chunk, chunk, false, mode);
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
                    var last = new Vector2Int(x, z);
                    if (mode == MapSelectionMode.Regions) last = RegionalHeightmapProvider.GetRegion(_definition, last);
                    if (!TrySelectRectangle(_dragStart, last, true, mode)) Status = _selectionError = $"Selection limit is {(mode == MapSelectionMode.Regions ? 4 : 64)}.";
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

        private Rect RegionRect(Rect rect, Vector2Int region)
        {
            var extent = _definition.ChunkSize * (double)RegionalHeightmapProvider.REGION_CHUNKS;
            var x0 = _definition.MinX + region.x * extent; var z0 = _definition.MinZ + region.y * extent;
            var x1 = Math.Min(x0 + extent, _definition.MinX + _definition.Width);
            var z1 = Math.Min(z0 + extent, _definition.MinZ + _definition.Depth);
            var a = WorldToGUI(rect, x0, z1); var b = WorldToGUI(rect, x1, z0);
            return Rect.MinMaxRect(a.x, a.y, b.x, b.y);
        }

        private void DrawRegionGrid(Rect rect)
        {
            var a = GUIToWorld(rect, new Vector2(0, rect.height));
            var b = GUIToWorld(rect, new Vector2(rect.width, 0));
            var minX = Math.Max(a.x, _definition.MinX); var maxX = Math.Min(b.x, _definition.MinX + _definition.Width);
            var minZ = Math.Max(a.z, _definition.MinZ); var maxZ = Math.Min(b.z, _definition.MinZ + _definition.Depth);
            if (minX >= maxX || minZ >= maxZ) return;
            var extent = _definition.ChunkSize * (double)RegionalHeightmapProvider.REGION_CHUNKS;
            var chunks = RegionalHeightmapProvider.REGION_CHUNKS;
            var countX = ((long)_definition.MaxChunkExclusive.x - _definition.MinChunk.x + chunks - 1) / chunks;
            var countZ = ((long)_definition.MaxChunkExclusive.y - _definition.MinChunk.y + chunks - 1) / chunks;
            var firstX = Math.Max(0L, (long)Math.Floor((minX - _definition.MinX) / extent));
            var lastX = Math.Min(countX - 1, (long)Math.Ceiling((maxX - _definition.MinX) / extent) - 1);
            var firstZ = Math.Max(0L, (long)Math.Floor((minZ - _definition.MinZ) / extent));
            var lastZ = Math.Min(countZ - 1, (long)Math.Ceiling((maxZ - _definition.MinZ) / extent) - 1);
            var top = WorldToGUI(rect, 0, Math.Min(_definition.MinZ + (lastZ + 1) * extent, _definition.MinZ + _definition.Depth)).y;
            var bottom = WorldToGUI(rect, 0, _definition.MinZ + firstZ * extent).y;
            var left = WorldToGUI(rect, _definition.MinX + firstX * extent, 0).x;
            var right = WorldToGUI(rect, Math.Min(_definition.MinX + (lastX + 1) * extent, _definition.MinX + _definition.Width), 0).x;
            var color = new Color(1, 1, 1, 0.25f);
            for (var x = firstX; x <= lastX + 1; x++)
            {
                var px = WorldToGUI(rect, Math.Min(_definition.MinX + x * extent, _definition.MinX + _definition.Width), 0).x;
                if (TryIntersect(new Rect(px - 0.5f, top, 1, bottom - top), rect, out var line)) EditorGUI.DrawRect(line, color);
            }
            for (var z = firstZ; z <= lastZ + 1; z++)
            {
                var py = WorldToGUI(rect, 0, Math.Min(_definition.MinZ + z * extent, _definition.MinZ + _definition.Depth)).y;
                if (TryIntersect(new Rect(left, py - 0.5f, right - left, 1), rect, out var line)) EditorGUI.DrawRect(line, color);
            }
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
