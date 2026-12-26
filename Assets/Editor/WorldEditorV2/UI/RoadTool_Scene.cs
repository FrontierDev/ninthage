using System.Collections.Generic;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Editor.WorldEditorV2.UI
{
    internal sealed partial class RoadTool
    {
        internal override void OnSceneGui(SceneView view)
        {
            if (_document == null) return;
            var previous = Handles.zTest;
            Handles.zTest = CompareFunction.Always;
            var now = Event.current;
            foreach (var road in Near())
            {
                var selected = road.ID == _selected;
                Draw(road, selected);
                if (!selected) Pick(road);
            }
            var road2 = Selected;
            if (_placing) Place(view);
            else if (road2 != null) Edit(road2, view);
            Handles.zTest = previous;
            if (now.type == EventType.MouseMove) view.Repaint();
        }

        // The course, or straight lines between the nodes while there is none.
        private void Draw(Road road, bool selected)
        {
            if (Event.current.type != EventType.Repaint) return;
            var colour = ColourOf(road.Kind);
            if (road.Course.Count > 1)
            {
                var line = new Vector3[road.Course.Count];
                for (var i = 0; i < line.Length; i++) line[i] = new Vector3(road.Course[i].Position.x, road.Course[i].Level + LIFT, road.Course[i].Position.y);
                Handles.color = selected ? colour : new Color(colour.r, colour.g, colour.b, 0.6f);
                Handles.DrawAAPolyLine(selected ? 5f : 3f, line);
                if (selected)
                {
                    // Hairpins, where the road turns back on itself.
                    Handles.color = Color.white;
                    for (var i = 0; i < road.Course.Count; i += 6)
                        if (road.Course[i].Hairpin > 0.5f) Handles.DrawWireDisc(line[i], Vector3.up, 1.2f);
                }
                return;
            }
            var places = Places(road);
            Handles.color = selected ? Color.red : new Color(1f, 0.3f, 0.3f, 0.6f);
            for (var i = 0; i + 1 < places.Length; i++) Handles.DrawDottedLine(places[i], places[i + 1], 4f);
        }

        // A button at the road's first node that selects it.
        private void Pick(Road road)
        {
            var places = Places(road);
            if (places.Length == 0) return;
            var size = HandleUtility.GetHandleSize(places[0]) * HANDLE_SIZE;
            Handles.color = ColourOf(road.Kind);
            if (Handles.Button(places[0], Quaternion.identity, size, size * 1.5f, Handles.SphereHandleCap)) Select(road.ID);
        }

        private Vector3[] Places(Road road)
        {
            var places = new Vector3[road.Nodes.Count];
            var last = SceneView.lastActiveSceneView != null ? SceneView.lastActiveSceneView.pivot.y : 0f;
            for (var i = 0; i < places.Length; i++)
            {
                var position = road.Nodes[i].Position;
                if (_ground != null && _ground.Height(position.x, position.y, out var height)) last = height;
                places[i] = new Vector3(position.x, last, position.y);
            }
            return places;
        }

        // Clicks add the nodes of a new road; Enter makes it and Escape drops it.
        private void Place(SceneView view)
        {
            var now = Event.current;
            _ground ??= WaterGround.Open();
            if (now.type == EventType.Layout) HandleUtility.AddDefaultControl(GUIUtility.GetControlID(FocusType.Passive));
            var last = view.pivot.y;
            var places = new List<Vector3>();
            foreach (var position in _pending)
            {
                if (_ground != null && _ground.Height(position.x, position.y, out var height)) last = height;
                places.Add(new Vector3(position.x, last, position.y));
            }
            Handles.color = ColourOf(_placeKind);
            if (now.type == EventType.Repaint)
            {
                foreach (var place in places) Handles.CubeHandleCap(0, place, Quaternion.identity, HandleUtility.GetHandleSize(place) * HANDLE_SIZE * 1.4f, EventType.Repaint);
                for (var i = 0; i + 1 < places.Count; i++) Handles.DrawAAPolyLine(3f, places[i], places[i + 1]);
                if (places.Count > 0) Handles.DrawDottedLine(places[^1], OnGround(now.mousePosition, last), 4f);
            }
            if (now.type == EventType.KeyDown && (now.keyCode == KeyCode.Return || now.keyCode == KeyCode.KeypadEnter))
            {
                now.Use();
                FinishPlacing();
            }
            else if (now.type == EventType.KeyDown && now.keyCode == KeyCode.Escape)
            {
                now.Use();
                StopPlacing();
            }
            else if (now.type == EventType.MouseDown && now.button == 0 && !now.alt && _pending.Count < RoadDocument.MAX_NODES)
            {
                var spot = OnGround(now.mousePosition, last);
                _pending.Add(new Vector2(spot.x, spot.z));
                now.Use();
                Sync();
            }
        }

        // The selected road's nodes: drag one to move it, Ctrl-click to delete it, click a dot between two to add one.
        private void Edit(Road road, SceneView view)
        {
            var now = Event.current;
            _ground ??= WaterGround.Open();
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
                var label = i == 0 ? "1 (start)" : i == places.Length - 1 ? $"{i + 1} (end)" : $"{i + 1}";
                Handles.Label(places[i] + eye.up * size * 3f, label);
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
                road.Nodes[i].Position = new Vector2(spot.x, spot.z);
                Edited(road, true);
            }

            if (now.control || road.Nodes.Count >= RoadDocument.MAX_NODES) return;
            for (var i = 0; i + 1 < places.Length; i++)
            {
                var middle = (places[i] + places[i + 1]) * 0.5f;
                var size = HandleUtility.GetHandleSize(middle) * HANDLE_SIZE;
                Handles.color = ColourOf(road.Kind);
                if (!Handles.Button(middle, Quaternion.identity, size * 0.6f, size * 0.9f, Handles.SphereHandleCap)) continue;
                road.Nodes.Insert(i + 1, new RoadNode { Position = new Vector2(middle.x, middle.z) });
                _node = i + 1;
                Edited(road, true);
                return;
            }
        }

        // The place on the terrain under the mouse, whether its tile is open or only exported. Where there is neither, the place at the given height.
        private Vector3 OnGround(Vector2 mouse, float height)
        {
            var ray = HandleUtility.GUIPointToWorldRay(mouse);
            RaycastHit? nearest = null;
            foreach (var hit in Physics.RaycastAll(ray, 20000f))
                if (hit.collider is TerrainCollider && (nearest == null || hit.distance < nearest.Value.distance)) nearest = hit;
            if (nearest != null) return nearest.Value.point;
            _ground ??= WaterGround.Open();
            if (_ground != null && _ground.Look(ray, out var place)) return place;
            return new Plane(Vector3.up, new Vector3(0f, height, 0f)).Raycast(ray, out var distance) ? ray.GetPoint(Mathf.Min(distance, 6000f)) : ray.GetPoint(100f);
        }
    }
}
