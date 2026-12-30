using System.Collections.Generic;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    // The Plants tab's brush: drag on the ground to paint the selected area larger, or a new area when none is selected; drag with
    // Shift held to rub it out. Each stroke is turned into an outline when the mouse button is let go (PlantBrush).
    internal sealed partial class PlantTool
    {
        private const float STROKE_STEP = 0.3f;   // radii the mouse moves before the stroke gets another point

        private bool _brushing;
        private float _brushRadius = 12f;
        private readonly List<Vector2> _stroke = new();
        private bool _erasing;

        private void StartBrushing()
        {
            if (_document == null) return;
            StopDrawing(false);
            _brushing = true;
            _stroke.Clear();
            Sync(true);
            SceneView.RepaintAll();
        }

        private void StopBrushing()
        {
            if (!_brushing) return;
            _brushing = false;
            _stroke.Clear();
            Sync(true);
            SceneView.RepaintAll();
        }

        // Called from OnSceneGui while brushing, in place of corner editing and picking.
        private void Brush(SceneView view)
        {
            var now = Event.current;
            if (now.type == EventType.Layout) HandleUtility.AddDefaultControl(GUIUtility.GetControlID(FocusType.Passive));
            var fallback = view.pivot.y;
            if (now.type == EventType.KeyDown && now.keyCode == KeyCode.Escape)
            {
                now.Use();
                StopBrushing();
                return;
            }
            if (now.type == EventType.MouseMove)
            {
                view.Repaint();
                return;
            }
            if (now.alt || now.button != 0) return;
            switch (now.type)
            {
                case EventType.MouseDown:
                    now.Use();
                    _stroke.Clear();
                    _erasing = now.shift;
                    _stroke.Add(Spot(now.mousePosition, fallback));
                    return;
                case EventType.MouseDrag when _stroke.Count > 0:
                {
                    now.Use();
                    var spot = Spot(now.mousePosition, fallback);
                    if (Vector2.Distance(spot, _stroke[^1]) >= _brushRadius * STROKE_STEP) _stroke.Add(spot);
                    view.Repaint();
                    return;
                }
                case EventType.MouseUp when _stroke.Count > 0:
                    now.Use();
                    Finish();
                    return;
                case EventType.Repaint:
                {
                    var mouse = Lay(Spot(now.mousePosition, fallback), fallback);
                    Handles.color = now.shift || _erasing && _stroke.Count > 0 ? CLEAR_COLOUR : Color.white;
                    Handles.DrawWireDisc(mouse, Vector3.up, _brushRadius, 2f);
                    foreach (var point in _stroke) Handles.DrawWireDisc(Lay(point, fallback), Vector3.up, _brushRadius, 1f);
                    return;
                }
            }
        }

        // The stroke changes the selected area, or makes a new one.
        private void Finish()
        {
            var area = Selected;
            var outline = PlantBrush.Paint(area?.Outline, _stroke, _brushRadius, _erasing);
            _stroke.Clear();
            _status = null;
            if (outline == null)
            {
                if (area != null && _erasing) _status = "That would rub out the whole area. Delete it instead.";
                Sync(false);
                SceneView.RepaintAll();
                return;
            }
            var bounds = Rect.MinMaxRect(float.MaxValue, float.MaxValue, float.MinValue, float.MinValue);
            foreach (var point in outline) bounds = Rect.MinMaxRect(Mathf.Min(bounds.xMin, point.x), Mathf.Min(bounds.yMin, point.y), Mathf.Max(bounds.xMax, point.x), Mathf.Max(bounds.yMax, point.y));
            if (bounds.width > PlantDocument.MAX_SPAN || bounds.height > PlantDocument.MAX_SPAN)
            {
                _status = $"An area can be at most {PlantDocument.MAX_SPAN:0} m across; paint another one beside it.";
                Sync(false);
                return;
            }
            if (area == null)
            {
                Make(PlantAreaMode.Fill, outline);
                return;
            }
            area.Outline = outline;
            Changed();
        }
    }
}
