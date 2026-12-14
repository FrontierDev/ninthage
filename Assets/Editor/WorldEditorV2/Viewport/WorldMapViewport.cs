using Game.Editor.WorldEditorV2.Data;
using Game.Editor.WorldEditorV2.Heightmaps;
using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Viewport
{
    /// <summary>Owns map navigation and clipped heightmap display.</summary>
    public sealed class WorldMapViewport
    {
        private readonly WorldAuthoringDefinition _definition;
        private readonly HeightmapPreview _preview;
        private double _centerX, _centerZ, _metresPerPixel = 0.125d;
        private int _control, _dragButton = -1;
        private (double x, double z) _brushLast;
        private bool _brushing;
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

        internal void WriteCheckpointView(BinaryWriter writer)
        {
            writer.Write(_centerX); writer.Write(_centerZ); writer.Write(_metresPerPixel);
        }

        internal void RestoreCheckpointView(double x, double z, double scale)
        {
            if (!double.IsFinite(x) || !double.IsFinite(z) || !double.IsFinite(scale) || scale < 0.125d)
                throw new InvalidDataException("Invalid saved map framing.");
            _centerX = x; _centerZ = z;
            _metresPerPixel = Math.Min(scale, Math.Max(_definition.Width, _definition.Depth) * 4d);
            ClampCenter();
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

        /// <summary>Draws the original heightmap and handles map navigation.</summary>
        public bool Draw(Rect rect, bool showHeightmap, float seaLevel, float contourInterval, bool hillshade,
            Texture2D maskOverlay = null, Texture2D conditionedPreview = null,
            Texture2D coastProfileOverlay = null, Texture2D preferenceOverlay = null,
            Action<double, double> brush = null, float brushRadius = 0f,
            Action<double, double, double> featureClick = null,
            Action<Func<double, double, Vector2>> featureOverlay = null,
            Texture2D regionalPreview = null, Rect regionalBounds = default)
        {
            GUI.BeginGroup(rect);
            try
            {
                var local = new Rect(0, 0, rect.width, rect.height);
                _control = GUIUtility.GetControlID(FocusType.Passive);
                var changed = HandleBrush(local, brush, brushRadius)
                    || HandleFeatureClick(local, featureClick) || HandleInput(local);
                if (Event.current.type == EventType.Repaint && rect.width > 1f && rect.height > 1f)
                {
                    EditorGUI.DrawRect(local, new Color(0.14f, 0.14f, 0.14f));
                    if (showHeightmap)
                    {
                        if (conditionedPreview != null) DrawMaskOverlay(local, conditionedPreview);
                        else if (_preview != null && _preview.IsBuilt) DrawHeightmap(local, seaLevel, contourInterval, hillshade);
                        if (regionalPreview != null) DrawWorldTexture(local, regionalPreview, regionalBounds.xMin,
                            regionalBounds.yMin, regionalBounds.width, regionalBounds.height);
                    }
                    if (maskOverlay != null) DrawMaskOverlay(local, maskOverlay);
                    if (coastProfileOverlay != null) DrawMaskOverlay(local, coastProfileOverlay);
                    if (preferenceOverlay != null) DrawMaskOverlay(local, preferenceOverlay);
                    if (featureOverlay != null)
                    {
                        Handles.BeginGUI();
                        try { featureOverlay((x, z) => WorldToGUI(local, x, z)); }
                        finally { Handles.EndGUI(); }
                    }
                    if (brush != null && local.Contains(Event.current.mousePosition))
                    {
                        var p = Event.current.mousePosition;
                        Handles.BeginGUI();
                        try { using (new Handles.DrawingScope(Color.white)) Handles.DrawWireDisc(p, Vector3.forward, (float)(brushRadius / _metresPerPixel)); }
                        finally { Handles.EndGUI(); }
                    }
                }
                return changed;
            }
            finally { GUI.EndGroup(); }
        }

        private void DrawMaskOverlay(Rect rect, Texture2D texture)
        {
            DrawWorldTexture(rect, texture, _definition.MinX, _definition.MinZ, _definition.Width, _definition.Depth);
        }

        private void DrawWorldTexture(Rect rect, Texture2D texture, double minX, double minZ, double width, double depth)
        {
            var a = WorldToGUI(rect, minX, minZ + depth);
            var b = WorldToGUI(rect, minX + width, minZ);
            if (!TryIntersect(Rect.MinMaxRect(a.x, a.y, b.x, b.y), rect, out var clipped)) return;
            var lower = GUIToWorld(rect, new Vector2(clipped.xMin, clipped.yMax));
            var upper = GUIToWorld(rect, new Vector2(clipped.xMax, clipped.yMin));
            var u0 = (0.5d + Math.Clamp((lower.x - minX) / width, 0d, 1d) * (texture.width - 1)) / texture.width;
            var u1 = (0.5d + Math.Clamp((upper.x - minX) / width, 0d, 1d) * (texture.width - 1)) / texture.width;
            var v0 = (0.5d + Math.Clamp((lower.z - minZ) / depth, 0d, 1d) * (texture.height - 1)) / texture.height;
            var v1 = (0.5d + Math.Clamp((upper.z - minZ) / depth, 0d, 1d) * (texture.height - 1)) / texture.height;
            GUI.DrawTextureWithTexCoords(clipped, texture, new Rect((float)u0, (float)v0, (float)(u1 - u0), (float)(v1 - v0)), true);
        }

        /// <summary>Returns the current clipped world footprint of the local viewport rectangle.</summary>
        public Rect GetVisibleWorldBounds(Rect rect)
        {
            var a = GUIToWorld(rect, new Vector2(rect.xMin, rect.yMax));
            var b = GUIToWorld(rect, new Vector2(rect.xMax, rect.yMin));
            var x0 = Math.Clamp(a.x, _definition.MinX, _definition.MinX + _definition.Width);
            var z0 = Math.Clamp(a.z, _definition.MinZ, _definition.MinZ + _definition.Depth);
            var x1 = Math.Clamp(b.x, _definition.MinX, _definition.MinX + _definition.Width);
            var z1 = Math.Clamp(b.z, _definition.MinZ, _definition.MinZ + _definition.Depth);
            return Rect.MinMaxRect((float)x0, (float)z0, (float)x1, (float)z1);
        }

        private bool HandleFeatureClick(Rect rect, Action<double, double, double> click)
        {
            var e = Event.current;
            if (click == null || e.type != EventType.MouseDown || e.button != 0
                || GUIUtility.hotControl != 0 || !rect.Contains(e.mousePosition)) return false;
            var world = GUIToWorld(rect, e.mousePosition);
            click(world.x, world.z, _metresPerPixel);
            e.Use();
            return true;
        }

        private bool HandleBrush(Rect rect, Action<double, double> brush, float radius)
        {
            var e = Event.current;
            if (brush == null) { CancelBrush(); return false; }
            if (e.type == EventType.MouseDown && e.button == 0 && GUIUtility.hotControl == 0 && rect.Contains(e.mousePosition))
            {
                _brushing = true; GUIUtility.hotControl = _control;
                _brushLast = GUIToWorld(rect, e.mousePosition);
                brush(_brushLast.x, _brushLast.z); e.Use(); return true;
            }
            if (_brushing && GUIUtility.hotControl == _control)
            {
                if ((e.type == EventType.MouseDrag || e.type == EventType.MouseUp) && rect.Contains(e.mousePosition))
                {
                    var current = GUIToWorld(rect, e.mousePosition);
                    var dx = current.x - _brushLast.x; var dz = current.z - _brushLast.z;
                    var steps = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(dx * dx + dz * dz) / (radius * 0.25d)));
                    for (var i = 1; i <= steps; i++) brush(_brushLast.x + dx * i / steps, _brushLast.z + dz * i / steps);
                    _brushLast = current;
                    if (e.type == EventType.MouseUp) CancelBrush();
                    e.Use(); return true;
                }
                if (e.type == EventType.MouseUp || e.type == EventType.Ignore)
                {
                    CancelBrush(); if (e.type != EventType.Ignore) e.Use(); return true;
                }
            }
            return false;
        }

        public void CancelBrush()
        {
            if (_brushing && GUIUtility.hotControl == _control) GUIUtility.hotControl = 0;
            _brushing = false;
        }

        private bool HandleInput(Rect rect)
        {
            var e = Event.current;
            var point = e.mousePosition;
            var inside = rect.Contains(point);
            if (inside)
            {
                var world = GUIToWorld(rect, point);
                Status = $"X {world.x:F1}  Z {world.z:F1}  |  {_metresPerPixel:F3} m/pt";
                if (e.type == EventType.MouseMove) return true;
            }
            if (inside && e.type == EventType.ScrollWheel)
            {
                Zoom(rect, point, e.delta.y);
                e.Use();
                return true;
            }
            if (inside && e.type == EventType.MouseDown && GUIUtility.hotControl == 0
                && (e.button == 1 || e.button == 2))
            {
                _dragButton = e.button;
                GUIUtility.hotControl = _control;
                e.Use();
                return true;
            }
            if (GUIUtility.hotControl == _control && _dragButton >= 0)
            {
                if (e.type == EventType.MouseDrag)
                {
                    _centerX -= e.delta.x * _metresPerPixel;
                    _centerZ += e.delta.y * _metresPerPixel;
                    ClampCenter();
                    e.Use();
                    return true;
                }
                if (e.type == EventType.MouseUp || e.type == EventType.Ignore)
                {
                    CancelInteraction();
                    if (e.type != EventType.Ignore) e.Use();
                    return true;
                }
            }
            return false;
        }

        /// <summary>Releases the viewport's navigation capture.</summary>
        public void CancelInteraction()
        {
            CancelBrush();
            if (_control != 0 && GUIUtility.hotControl == _control) GUIUtility.hotControl = 0;
            _dragButton = -1;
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

    }
}
