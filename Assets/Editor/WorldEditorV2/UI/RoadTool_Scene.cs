using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Editor.WorldEditorV2.UI
{
    // The roads tab in the Scene view: roads' courses, and the nodes of the selected road.
    internal sealed partial class RoadTool
    {
        private const float HANDLE_SIZE = 0.07f;
        private const float FAR_LIFT = 0.4f;
        private const int FAR_POINTS = 16;           // points of a course to one of its line far away
        private static readonly Color LINE_COLOUR = new(1f, 0.85f, 0.55f, 1f);
        private static readonly Color DIM_LINE_COLOUR = new(1f, 0.85f, 0.55f, 0.5f);
        private static readonly Color NODE_COLOUR = new(1f, 0.85f, 0.1f, 1f);
        private static readonly Color JUNCTION_COLOUR = new(1f, 0.6f, 0.95f, 1f);
        private static readonly Color PROBLEM_COLOUR = new(1f, 0.25f, 0.2f, 1f);

        private void Frame(Road road)
        {
            var view = SceneView.lastActiveSceneView;
            if (view == null) return;
            var bounds = road.Bounds();
            var level = road.Course.Count > 0 ? road.Course[road.Course.Count / 2].Level
                : _ground != null && _ground.Height(road.Nodes[0].Position.x, road.Nodes[0].Position.y, out var height) ? height : view.pivot.y;
            view.Frame(new Bounds(new Vector3(bounds.center.x, level, bounds.center.y), new Vector3(Mathf.Max(bounds.width, 8f), 8f, Mathf.Max(bounds.height, 8f))), false);
        }

        private void Frame(RoadJunction junction)
        {
            var view = SceneView.lastActiveSceneView;
            if (view == null) return;
            var size = Mathf.Max(junction.Width, junction.Kind == RoadJunctionKind.Square ? junction.Length : 0f) + 10f;
            view.Frame(new Bounds(new Vector3(junction.Position.x, junction.Level + junction.Raise, junction.Position.y), new Vector3(size, 8f, size)), false);
        }

        internal override void OnSceneGui(SceneView view)
        {
            if (_document == null) return;
            if (_look) LookAround();
            var previousTest = Handles.zTest;
            Handles.zTest = CompareFunction.Always;
            if (Event.current.type == EventType.Repaint)
                foreach (var (colour, line) in _far)
                {
                    Handles.color = colour;
                    Handles.DrawAAPolyLine(2f, line);
                }
            foreach (var road in _near) DrawRoad(road, road.ID == _selected);
            foreach (var junction in _nearJunctions) DrawJunction(junction, junction.ID == _selected);
            if (_placing) Place(view);
            else if (SelectedJunction is { } chosen) EditJunction(chosen, view);
            else if (Selected is { } selected) Edit(selected, view);
            Handles.zTest = previousTest;
        }

        // A road seen from far away: its middle, at the height of its surface. Null without a course.
        private static Vector3[] FarLine(Road road)
        {
            if (road.Course.Count < 2) return null;
            var line = new Vector3[(road.Course.Count - 1) / FAR_POINTS + 2];
            for (var i = 0; i < line.Length; i++)
            {
                var point = road.Course[Mathf.Min(i * FAR_POINTS, road.Course.Count - 1)];
                line[i] = new Vector3(point.Position.x, point.Level + FAR_LIFT, point.Position.y);
            }
            return line;
        }

        private void DrawRoad(Road road, bool selected)
        {
            var preview = Preview(road);
            var solved = road.Course.Count > 1;
            Vector3 middle;
            if (preview != null && solved)
            {
                if (Event.current.type == EventType.Repaint) preview.Draw(selected, false);
                var point = road.Course[road.Course.Count / 2];
                middle = RoadPreview.Lay(_ground, point.Position, point.Level, IsApplied(road));
            }
            else
            {
                // No course, or it is being worked out: the old one faintly, and straight from node to node.
                var places = Places(road);
                if (Event.current.type == EventType.Repaint)
                {
                    preview?.Draw(selected, true);
                    Handles.color = _problems.ContainsKey(road.ID) ? PROBLEM_COLOUR : selected ? LINE_COLOUR : DIM_LINE_COLOUR;
                    for (var i = 0; i + 1 < places.Length; i++) Handles.DrawDottedLine(places[i], places[i + 1], 4f);
                }
                middle = (places[(places.Length - 1) / 2] + places[places.Length / 2]) * 0.5f;
            }
            Handles.color = selected ? LINE_COLOUR : DIM_LINE_COLOUR;
            Handles.Label(middle + Vector3.up * HandleUtility.GetHandleSize(middle) * 0.3f, Name(road));
            if (selected || _placing) return;
            var size = HandleUtility.GetHandleSize(middle) * HANDLE_SIZE;
            if (Handles.Button(middle, Quaternion.identity, size, size * 1.5f, Handles.SphereHandleCap)) Select(road.ID);
        }

        // A junction's edge, and for a roundabout that of its island too. A dot in its middle selects it.
        private void DrawJunction(RoadJunction junction, bool selected)
        {
            var laid = Laid(junction);
            var level = laid.Course[0].Level;
            var middle = RoadPreview.Lay(_ground, junction.Position, level, IsApplied(junction) || _ground == null);
            Handles.color = selected ? JUNCTION_COLOUR : new Color(JUNCTION_COLOUR.r, JUNCTION_COLOUR.g, JUNCTION_COLOUR.b, 0.5f);
            if (Event.current.type == EventType.Repaint)
            {
                var thick = selected ? 4f : 2f;
                Handles.DrawAAPolyLine(thick, Edge(laid, 1f));
                Handles.DrawAAPolyLine(thick, Edge(laid, -1f));
                if (laid.Shape == RoadShape.Area)
                {
                    Vector3[] left = Edge(laid, 1f), right = Edge(laid, -1f);
                    Handles.DrawAAPolyLine(thick, left[0], right[0]);
                    Handles.DrawAAPolyLine(thick, left[^1], right[^1]);
                }
            }
            Handles.Label(middle + Vector3.up * HandleUtility.GetHandleSize(middle) * 0.3f, Name(junction));
            if (selected || _placing) return;
            var size = HandleUtility.GetHandleSize(middle) * HANDLE_SIZE;
            if (Handles.Button(middle, Quaternion.identity, size, size * 1.5f, Handles.SphereHandleCap)) Select(junction.ID);
        }

        // One side of a laid road, at the height of its surface or on the ground where that is higher.
        private Vector3[] Edge(Road laid, float side)
        {
            var line = new Vector3[laid.Course.Count];
            for (var i = 0; i < line.Length; i++)
                line[i] = RoadPreview.Lay(_ground, laid.Course[i].Position + RoadPreview.Side(laid.Course, i) * (side * RoadLayout.HalfAt(laid, i)), laid.Course[i].Level, _ground == null);
            return line;
        }

        // The selected junction: drag its middle to move it.
        private void EditJunction(RoadJunction junction, SceneView view)
        {
            var place = RoadPreview.Lay(_ground, junction.Position, junction.Level + junction.Raise, IsApplied(junction) || _ground == null);
            var eye = view.camera.transform;
            Handles.color = NODE_COLOUR;
            EditorGUI.BeginChangeCheck();
            Handles.Slider2D(place, eye.forward, eye.right, eye.up, 1.9f * HandleUtility.GetHandleSize(place) * HANDLE_SIZE, Handles.CubeHandleCap, Vector2.zero);
            if (!EditorGUI.EndChangeCheck()) return;
            var spot = OnGround(Event.current.mousePosition, place.y);
            MoveJunction(junction, new Vector2(spot.x, spot.z));
        }

        // Where a road's nodes lie on the ground. Where no tile is exported, a node takes the height of the one before.
        private Vector3[] Places(Road road)
        {
            var last = SceneView.lastActiveSceneView != null ? SceneView.lastActiveSceneView.pivot.y : 0f;
            var places = new Vector3[road.Nodes.Count];
            for (var i = 0; i < places.Length; i++) places[i] = OnNode(road.Nodes[i].Position, ref last);
            return places;
        }

        private Vector3 OnNode(Vector2 node, ref float last)
        {
            if (_ground != null && _ground.Height(node.x, node.y, out var height)) last = height;
            return new Vector3(node.x, last, node.y);
        }

        // Clicks add nodes to the end of the selected road, or are the first nodes of a new one.
        private void Place(SceneView view)
        {
            var now = Event.current;
            if (now.type == EventType.Layout) HandleUtility.AddDefaultControl(GUIUtility.GetControlID(FocusType.Passive));
            var last = view.pivot.y;
            var places = Selected is { } road ? Places(road) : _first is { } first ? new[] { OnNode(first, ref last) } : new Vector3[0];
            if (places.Length > 0) last = places[^1].y;
            Handles.color = LINE_COLOUR;
            if (now.type == EventType.Repaint)
                foreach (var place in places) Handles.CubeHandleCap(0, place, Quaternion.identity, HandleUtility.GetHandleSize(place) * HANDLE_SIZE * 1.4f, EventType.Repaint);
            if (now.type == EventType.KeyDown && (now.keyCode == KeyCode.Return || now.keyCode == KeyCode.KeypadEnter || now.keyCode == KeyCode.Escape))
            {
                now.Use();
                StopPlacing();
            }
            else if (now.type == EventType.MouseMove) view.Repaint();
            else if (now.type == EventType.Repaint && places.Length > 0) Handles.DrawDottedLine(places[^1], OnGround(now.mousePosition, last), 4f);
            else if (now.type == EventType.MouseDown && now.button == 0 && !now.alt)
            {
                var spot = OnGround(now.mousePosition, last);
                now.Use();
                PlaceNode(new Vector2(spot.x, spot.z));
            }
        }

        // The selected road's nodes: drag one to move it, Ctrl-click to delete it, click a dot on the course to add one there.
        private void Edit(Road road, SceneView view)
        {
            var now = Event.current;
            var places = Places(road);
            var eye = view.camera.transform;
            for (var i = 0; i < places.Length; i++)
            {
                var size = HandleUtility.GetHandleSize(places[i]) * HANDLE_SIZE;
                if (now.control)
                {
                    Handles.color = Color.red;
                    if (Handles.Button(places[i], Quaternion.identity, size, size * 1.5f, Handles.SphereHandleCap) && road.Nodes.Count > RoadDocument.MIN_NODES)
                    {
                        DeleteNode(road, i);
                        return;
                    }
                    continue;
                }
                var exported = _ground != null && _ground.Height(road.Nodes[i].Position.x, road.Nodes[i].Position.y, out _);
                Handles.color = !exported ? Color.red : i == _node ? NODE_COLOUR : Color.white;
                Handles.Label(places[i] + eye.up * size * 3f, i == 0 ? "1 (start)" : i == places.Length - 1 ? $"{i + 1} (end)" : $"{i + 1}");
                var free = GUIUtility.hotControl == 0;
                EditorGUI.BeginChangeCheck();
                Handles.Slider2D(places[i], eye.forward, eye.right, eye.up, (i == _node ? 1.9f : 1.4f) * size, Handles.CubeHandleCap, Vector2.zero);
                if (free && GUIUtility.hotControl != 0)
                {
                    _node = i;   // taking hold of a node also picks it
                    Sync();
                }
                if (!EditorGUI.EndChangeCheck()) continue;
                var spot = OnGround(now.mousePosition, places[i].y);
                MoveNode(road, i, new Vector2(spot.x, spot.z));
            }

            if (now.control || road.Nodes.Count >= RoadDocument.MAX_NODES || road.Course.Count < 2 || _ground == null) return;
            var built = IsApplied(road);
            var at = 0;
            for (var i = 0; i + 1 < road.Nodes.Count; i++)
            {
                var next = i + 2 == road.Nodes.Count ? road.Course.Count - 1 : RoadPreview.Nearest(road.Course, road.Nodes[i + 1].Position);
                var point = road.Course[(at + next) / 2];
                at = next;
                var middle = RoadPreview.Lay(_ground, point.Position, point.Level, built);
                var size = HandleUtility.GetHandleSize(middle) * HANDLE_SIZE;
                Handles.color = LINE_COLOUR;
                if (!Handles.Button(middle, Quaternion.identity, size * 0.6f, size * 0.9f, Handles.SphereHandleCap)) continue;
                road.Nodes.Insert(i + 1, new RoadNode { Position = point.Position });
                _node = i + 1;
                Changed(road, true);
                return;
            }
        }

        // The place on the terrain under the mouse, whether its tile is open or only exported. Where there is neither, the place
        // at the given height.
        private Vector3 OnGround(Vector2 mouse, float height)
        {
            var ray = HandleUtility.GUIPointToWorldRay(mouse);
            RaycastHit? nearest = null;
            foreach (var hit in Physics.RaycastAll(ray, 20000f))
                if (hit.collider is TerrainCollider && (nearest == null || hit.distance < nearest.Value.distance)) nearest = hit;
            if (nearest != null) return nearest.Value.point;
            if (_ground != null && _ground.Look(ray, out var place)) return place;
            return new Plane(Vector3.up, new Vector3(0f, height, 0f)).Raycast(ray, out var distance) ? ray.GetPoint(Mathf.Min(distance, 6000f)) : ray.GetPoint(100f);
        }
    }
}
