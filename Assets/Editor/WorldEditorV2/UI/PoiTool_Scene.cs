using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Editor.WorldEditorV2.UI
{
    // The POI tab in the Scene view: the points near the view, placing a new one, and moving and turning the selected one.
    internal sealed partial class PoiTool
    {
        private const float HANDLE_SIZE = 0.08f;
        private const float ARROW = 4f;   // metres from a point to the tip of its facing arrow, at the least

        private bool _detailsStale;       // a drag moved or turned the point; the panel catches up when it ends

        internal override void OnSceneGui(SceneView view)
        {
            if (_document == null) return;
            if (_detailsStale && GUIUtility.hotControl == 0)
            {
                _detailsStale = false;
                Sync(true);
            }
            var pivot = new Vector2(view.pivot.x, view.pivot.z);
            if (_look || Vector2.Distance(pivot, _pivot) > LOOK_STEP)
            {
                FindNear(pivot);
                Sync(false);
            }

            var previousTest = Handles.zTest;
            var previousColour = Handles.color;
            Handles.zTest = CompareFunction.Always;
            try
            {
                var fallback = view.pivot.y;
                foreach (var point in _near)
                    if (point.ID != _selected) DrawPoint(point, fallback, false);
                if (Selected is { } selected)
                {
                    DrawPoint(selected, fallback, true);
                    if (!_placing) Edit(selected, view);
                }
                if (_placing) PlaceUnderMouse(view);
            }
            finally
            {
                Handles.zTest = previousTest;
                Handles.color = previousColour;
            }
        }

        private Vector3 Tip(PointOfInterest point, Vector3 place)
        {
            var length = Mathf.Max(ARROW, point.Radius);
            var yaw = point.Yaw * Mathf.Deg2Rad;
            return place + new Vector3(Mathf.Sin(yaw), 0f, Mathf.Cos(yaw)) * length;
        }

        // A disc for its radius, a post down to the ground, an arrow for its facing and its name. Clicking it selects it.
        private void DrawPoint(PointOfInterest point, float fallback, bool selected)
        {
            var ground = LocalTerrainScene.Place(_ground, point.Position, fallback);
            var place = ground + Vector3.up * point.Lift;
            var size = HandleUtility.GetHandleSize(place) * HANDLE_SIZE;
            var colour = KindColour(point.Kind);
            Handles.color = selected ? Color.white : colour;
            if (Event.current.type == EventType.Repaint)
            {
                if (point.Lift > 0f) Handles.DrawDottedLine(ground, place, 3f);
                if (point.Radius > 0f) Handles.DrawWireDisc(place, Vector3.up, point.Radius, selected ? 2.5f : 1.5f);
                Handles.DrawAAPolyLine(selected ? 3f : 2f, place, Tip(point, place));
                Handles.Label(place + Vector3.up * size * 4f, point.Name);
            }
            Handles.color = colour;
            if (selected)
            {
                if (Event.current.type == EventType.Repaint) Handles.SphereHandleCap(0, place, Quaternion.identity, size * 1.6f, EventType.Repaint);
                return;
            }
            if (!_placing && Handles.Button(place, Quaternion.identity, size * 1.6f, size * 2f, Handles.SphereHandleCap)) Select(point.ID);
        }

        // Drag the point over the ground, or drag the tip of its arrow to turn it.
        private void Edit(PointOfInterest point, SceneView view)
        {
            var now = Event.current;
            var eye = view.camera.transform;
            var place = LocalTerrainScene.Place(_ground, point.Position, view.pivot.y, point.Lift);
            var size = HandleUtility.GetHandleSize(place) * HANDLE_SIZE;
            Handles.color = Color.white;
            EditorGUI.BeginChangeCheck();
            Handles.Slider2D(place, eye.forward, eye.right, eye.up, size * 1.8f, Handles.CubeHandleCap, Vector2.zero);
            if (EditorGUI.EndChangeCheck())
            {
                var spot = LocalTerrainScene.OnGround(_ground, now.mousePosition, place.y);
                point.Position = new Vector2(spot.x, spot.z);
                Moved();
                return;
            }

            var tip = Tip(point, place);
            Handles.color = KindColour(point.Kind);
            EditorGUI.BeginChangeCheck();
            Handles.Slider2D(tip, eye.forward, eye.right, eye.up, size * 1.2f, Handles.SphereHandleCap, Vector2.zero);
            if (!EditorGUI.EndChangeCheck()) return;
            var aim = LocalTerrainScene.OnGround(_ground, now.mousePosition, place.y) - place;
            if (new Vector2(aim.x, aim.z).sqrMagnitude < 0.01f) return;
            point.Yaw = Mathf.Repeat(Mathf.Atan2(aim.x, aim.z) * Mathf.Rad2Deg, 360f);
            Moved();
        }

        // Placing: a click on the ground puts the new point there; Esc cancels.
        private void PlaceUnderMouse(SceneView view)
        {
            var now = Event.current;
            if (now.type == EventType.Layout) HandleUtility.AddDefaultControl(GUIUtility.GetControlID(FocusType.Passive));
            if (now.type == EventType.KeyDown && now.keyCode == KeyCode.Escape)
            {
                now.Use();
                StopPlacing();
                return;
            }
            if (now.type == EventType.MouseMove)
            {
                view.Repaint();
                return;
            }
            var spot = LocalTerrainScene.OnGround(_ground, now.mousePosition, view.pivot.y);
            if (now.type == EventType.Repaint)
            {
                Handles.color = KindColour(_newKind);
                Handles.SphereHandleCap(0, spot, Quaternion.identity, HandleUtility.GetHandleSize(spot) * HANDLE_SIZE * 1.6f, EventType.Repaint);
                return;
            }
            if (now.type != EventType.MouseDown || now.button != 0 || now.alt) return;
            now.Use();
            Place(new Vector2(spot.x, spot.z));
        }

        // The point moved or turned: the document changed; the panel's sliders and facts catch up when the drag ends.
        private void Moved()
        {
            _version++;
            _look = true;
            RaiseStateChanged();
            _detailsStale = true;
        }
    }
}
