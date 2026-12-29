using System.Collections.Generic;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Editor.WorldEditorV2.UI
{
    // The water tab in the Scene view: outlines, rivers' courses, and the handles of the selected body.
    internal sealed partial class WaterTool
    {
        private const float HANDLE_SIZE = 0.07f;
        private const float DRAPE_STEP = 6f;         // metres between the points of a line laid over the ground
        private const float DRAPE_LIFT = 0.4f;
        private const int FAR_POINTS = 16;           // points of a course to one of its line far away
        private static readonly Color OUTLINE_COLOUR = new(0.25f, 0.8f, 1f, 1f);
        private static readonly Color DIM_COLOUR = new(0.25f, 0.8f, 1f, 0.45f);
        private static readonly Color MARSH_COLOUR = new(0.75f, 0.85f, 0.2f, 1f);
        private static readonly Color DIM_MARSH_COLOUR = new(0.75f, 0.85f, 0.2f, 0.5f);
        private static readonly Color NODE_COLOUR = new(1f, 0.85f, 0.1f, 1f);
        private static readonly Color WATERFALL_COLOUR = new(1f, 0.35f, 0.9f, 1f);

        /// <summary>The terrain point under the Scene view centre; the pivot when no terrain collider is there (tiles not open).</summary>
        private static Vector3 SceneCentreOnTerrain()
        {
            var view = SceneView.lastActiveSceneView;
            if (view == null) return Vector3.zero;
            var eye = view.camera.transform;
            return Physics.Raycast(eye.position, eye.forward, out var hit, 20000f) ? hit.point : view.pivot;
        }

        private void Frame(WaterBody body)
        {
            var view = SceneView.lastActiveSceneView;
            if (view == null) return;
            var bounds = body.Bounds();
            var level = body.Kind != WaterKind.River ? Height(body, body.Centre()) : body.Course.Count > 0 ? body.Course[body.Course.Count / 2].Level : view.pivot.y;
            var centre = new Vector3(bounds.center.x, level, bounds.center.y);
            view.Frame(new Bounds(centre, new Vector3(Mathf.Max(bounds.width, 8f), 8f, Mathf.Max(bounds.height, 8f))), false);
        }

        internal override void OnSceneGui(SceneView view)
        {
            if (_document == null) return;
            if (_look) LookAround();
            var previousTest = Handles.zTest;
            if (Event.current.type == EventType.Repaint) _placeholder?.DrawLines();
            Handles.zTest = CompareFunction.Always;
            if (Event.current.type == EventType.Repaint)
                foreach (var (colour, line) in _far)
                {
                    Handles.color = colour;
                    Handles.DrawAAPolyLine(2f, line);
                }
            foreach (var body in _near)
                if (body.Kind == WaterKind.River) DrawRiverLines(body, body.ID == _selected);
                else DrawBody(body, body.ID == _selected);
            var selected = _document.Find(_selected);
            if (selected != null && selected.Kind == WaterKind.River) EditRiver(selected, view);
            else if (selected != null) EditBody(selected);
            Handles.zTest = previousTest;
        }

        // A body seen from far away: a river's middle or a lake's outline at the height of its water. Null for marshes, whose ground
        // would have to be read for it, and for rivers without a course.
        private static Vector3[] FarLine(WaterBody body)
        {
            if (body.Kind == WaterKind.Marsh || body.Kind == WaterKind.River && body.Course.Count < 2) return null;
            if (body.Kind == WaterKind.Lake)
            {
                var outline = new Vector3[body.Outline.Count + 1];
                for (var i = 0; i < outline.Length; i++) outline[i] = new Vector3(body.Outline[i % body.Outline.Count].x, body.Level, body.Outline[i % body.Outline.Count].y);
                return outline;
            }
            var line = new Vector3[(body.Course.Count - 1) / FAR_POINTS + 2];
            for (var i = 0; i < line.Length; i++)
            {
                var point = body.Course[Mathf.Min(i * FAR_POINTS, body.Course.Count - 1)];
                line[i] = new Vector3(point.Position.x, point.Level + DRAPE_LIFT, point.Position.y);
            }
            return line;
        }

        // The world Y a body's outline is drawn at: a lake's surface, or the ground a marsh lies on.
        private float Height(WaterBody body, Vector2 place)
        {
            if (body.Kind != WaterKind.Marsh) return body.Level;
            if (_ground != null && _ground.Height(place.x, place.y, out var height)) return height + DRAPE_LIFT;
            return SceneView.lastActiveSceneView != null ? SceneView.lastActiveSceneView.pivot.y : 0f;
        }

        private void DrawBody(WaterBody body, bool selected)
        {
            var simple = WaterGeometry.IsSimple(body.Outline);
            var marsh = body.Kind == WaterKind.Marsh;
            var points = new List<Vector3>();
            for (var i = 0; i <= body.Outline.Count && Event.current.type == EventType.Repaint; i++)
            {
                var point = body.Outline[i % body.Outline.Count];
                points.Add(new Vector3(point.x, Height(body, point), point.y));
                if (!marsh || i == body.Outline.Count) continue;
                // A marsh's outline follows the ground between its corners.
                var next = body.Outline[(i + 1) % body.Outline.Count];
                var steps = Mathf.Clamp(Mathf.CeilToInt(Vector2.Distance(point, next) / DRAPE_STEP), 1, 64);
                for (var s = 1; s < steps; s++)
                {
                    var between = Vector2.Lerp(point, next, (float)s / steps);
                    points.Add(new Vector3(between.x, Height(body, between), between.y));
                }
            }
            Handles.color = !simple ? Color.red : marsh ? selected ? MARSH_COLOUR : DIM_MARSH_COLOUR : selected ? OUTLINE_COLOUR : DIM_COLOUR;
            if (points.Count > 1) Handles.DrawAAPolyLine(selected ? 4f : 2f, points.ToArray());
            var centre = body.Centre();
            var centre3 = new Vector3(centre.x, Height(body, centre), centre.y);
            Handles.Label(centre3 + Vector3.up * HandleUtility.GetHandleSize(centre3) * 0.3f, marsh ? body.Name : $"{body.Name}  y {body.Level:0.##}");

            if (!selected)
            {
                var size = HandleUtility.GetHandleSize(centre3) * HANDLE_SIZE;
                if (Handles.Button(centre3, Quaternion.identity, size, size * 1.5f, Handles.SphereHandleCap))
                {
                    Select(body.ID);
                }
                return;
            }

            if (Event.current.type != EventType.Repaint || marsh) return;
            // Where the lake will be split: the 256 m tile edges it crosses.
            body.ChunkRange(out var x0, out var z0, out var x1, out var z1);
            const float C = TerrainChunkExport.CHUNK_METRES;
            Handles.color = new Color(1f, 1f, 1f, 0.35f);
            for (var cx = x0; cx <= x1 + 1; cx++)
                Handles.DrawDottedLine(new Vector3((cx - 0.5f) * C, body.Level, (z0 - 0.5f) * C), new Vector3((cx - 0.5f) * C, body.Level, (z1 + 0.5f) * C), 4f);
            for (var cz = z0; cz <= z1 + 1; cz++)
                Handles.DrawDottedLine(new Vector3((x0 - 0.5f) * C, body.Level, (cz - 0.5f) * C), new Vector3((x1 + 0.5f) * C, body.Level, (cz - 0.5f) * C), 4f);
        }

        private void DrawRiverLines(WaterBody river, bool selected)
        {
            if (_ground == null || river.Course.Count < 2) return;
            var preview = Preview(river);
            if (Event.current.type == EventType.Repaint) preview.Draw(selected);
            var middle = river.Course[river.Course.Count / 2];
            var place = RiverPreview.On(_ground, middle.Position, middle.Level);
            Handles.color = selected ? OUTLINE_COLOUR : DIM_COLOUR;
            Handles.Label(place + Vector3.up * HandleUtility.GetHandleSize(place) * 0.3f, river.Name);
            if (selected || _placing) return;
            var size = HandleUtility.GetHandleSize(place) * HANDLE_SIZE;
            if (!Handles.Button(place, Quaternion.identity, size, size * 1.5f, Handles.SphereHandleCap)) return;
            Select(river.ID);
        }

        private void EditRiver(WaterBody river, SceneView view)
        {
            var nodes = river.Nodes;
            var now = Event.current;
            var last = view.pivot.y;   // for nodes where no tile is exported: the height of the one before
            var places = new Vector3[nodes.Count];
            for (var i = 0; i < places.Length; i++)
            {
                if (_ground != null && _ground.Height(nodes[i].Position.x, nodes[i].Position.y, out var height)) last = height;
                places[i] = new Vector3(nodes[i].Position.x, last, nodes[i].Position.y);
            }
            Handles.color = DIM_COLOUR;
            if (now.type == EventType.Repaint && places.Length > 1 && (_solve || river.Course.Count < 2)) Handles.DrawAAPolyLine(2f, places);

            if (_placing)
            {
                if (now.type == EventType.Layout) HandleUtility.AddDefaultControl(GUIUtility.GetControlID(FocusType.Passive));
                foreach (var place in places)
                    if (now.type == EventType.Repaint) Handles.CubeHandleCap(0, place, Quaternion.identity, HandleUtility.GetHandleSize(place) * HANDLE_SIZE * 1.4f, EventType.Repaint);
                if (now.type == EventType.KeyDown && (now.keyCode == KeyCode.Return || now.keyCode == KeyCode.KeypadEnter || now.keyCode == KeyCode.Escape))
                {
                    now.Use();
                    StopPlacing();
                }
                else if (now.type == EventType.MouseMove) view.Repaint();
                else if (now.type == EventType.Repaint && places.Length > 0) Handles.DrawDottedLine(places[^1], OnGround(now.mousePosition, last), 4f);
                else if (now.type == EventType.MouseDown && now.button == 0 && !now.alt && nodes.Count < RiverCourse.MAX_NODES)
                {
                    var spot = OnGround(now.mousePosition, last);
                    nodes.Add(new RiverNode { Position = new Vector2(spot.x, spot.z) });
                    now.Use();
                    Changed();
                }
                return;
            }

            var eye = view.camera.transform;
            for (var i = 0; i < places.Length; i++)
            {
                var size = HandleUtility.GetHandleSize(places[i]) * HANDLE_SIZE;
                if (now.control)
                {
                    Handles.color = Color.red;
                    if (Handles.Button(places[i], Quaternion.identity, size, size * 1.5f, Handles.SphereHandleCap) && nodes.Count > RiverCourse.MIN_NODES)
                    {
                        DeleteNode(river, i);
                        return;
                    }
                    continue;
                }
                // A waterfall needs river above and below it.
                if (now.shift && i > 0 && i < places.Length - 1)
                {
                    Handles.color = WATERFALL_COLOUR;
                    if (Handles.Button(places[i], Quaternion.identity, size, size * 1.5f, Handles.SphereHandleCap))
                    {
                        nodes[i].Waterfall = !nodes[i].Waterfall;
                        Changed();
                        return;
                    }
                    continue;
                }
                var exported = _ground != null && _ground.Height(nodes[i].Position.x, nodes[i].Position.y, out _);
                var waterfall = nodes[i].Waterfall && i > 0 && i < places.Length - 1;
                Handles.color = !exported ? Color.red : waterfall ? WATERFALL_COLOUR : i == _node ? NODE_COLOUR : Color.white;
                var label = i == 0 ? "1 (start)" : i == places.Length - 1 ? $"{i + 1} (end)" : waterfall ? $"{i + 1} (waterfall)" : $"{i + 1}";
                Handles.Label(places[i] + eye.up * size * 3f, nodes[i].CutBack > 0f ? $"{label}, cut back {nodes[i].CutBack:0.#}" : label);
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
                nodes[i].Position = new Vector2(spot.x, spot.z);
                Changed();
            }

            if (now.control || nodes.Count >= RiverCourse.MAX_NODES || river.Course.Count < 2 || _solve || _ground == null) return;
            var at = RiverCourse.Nearest(river.Course, nodes[0].Position);
            for (var i = 0; i + 1 < nodes.Count; i++)
            {
                var next = RiverCourse.Nearest(river.Course, nodes[i + 1].Position);
                var point = river.Course[(at + next) / 2];
                at = next;
                var middle = RiverPreview.On(_ground, point.Position, point.Level);
                var size = HandleUtility.GetHandleSize(middle) * HANDLE_SIZE;
                Handles.color = OUTLINE_COLOUR;
                if (!Handles.Button(middle, Quaternion.identity, size * 0.6f, size * 0.9f, Handles.SphereHandleCap)) continue;
                nodes.Insert(i + 1, new RiverNode { Position = point.Position });
                _node = i + 1;
                Changed();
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
            _ground ??= WaterGround.Open(true);
            if (_ground != null && _ground.Look(ray, out var place)) return place;
            return new Plane(Vector3.up, new Vector3(0f, height, 0f)).Raycast(ray, out var distance) ? ray.GetPoint(Mathf.Min(distance, 6000f)) : ray.GetPoint(100f);
        }

        private void EditBody(WaterBody body)
        {
            var outline = body.Outline;
            var changed = false;
            var deleting = Event.current.control;

            for (var i = 0; i < outline.Count; i++)
            {
                var position = new Vector3(outline[i].x, Height(body, outline[i]), outline[i].y);
                var size = HandleUtility.GetHandleSize(position) * HANDLE_SIZE;
                if (deleting)
                {
                    Handles.color = Color.red;
                    if (Handles.Button(position, Quaternion.identity, size, size * 1.5f, Handles.SphereHandleCap) && outline.Count > WaterDocument.MIN_VERTICES)
                    {
                        outline.RemoveAt(i);
                        Changed();
                        return;
                    }
                    continue;
                }
                Handles.color = Color.white;
                EditorGUI.BeginChangeCheck();
                var moved = Handles.Slider2D(position, Vector3.up, Vector3.right, Vector3.forward, size, Handles.CubeHandleCap, Vector2.zero);
                if (EditorGUI.EndChangeCheck())
                {
                    outline[i] = new Vector2(moved.x, moved.z);
                    changed = true;
                }
            }

            if (!deleting && outline.Count < WaterDocument.MAX_VERTICES)
                for (var i = 0; i < outline.Count; i++)
                {
                    var a = outline[i];
                    var b = outline[(i + 1) % outline.Count];
                    var middle = new Vector3((a.x + b.x) * 0.5f, Height(body, (a + b) * 0.5f), (a.y + b.y) * 0.5f);
                    var size = HandleUtility.GetHandleSize(middle) * HANDLE_SIZE;
                    Handles.color = OUTLINE_COLOUR;
                    if (Handles.Button(middle, Quaternion.identity, size * 0.6f, size * 0.9f, Handles.SphereHandleCap))
                    {
                        outline.Insert(i + 1, new Vector2(middle.x, middle.z));
                        Changed();
                        return;
                    }
                }

            var centre = body.Centre();
            var centre3 = new Vector3(centre.x, Height(body, centre), centre.y);
            var grip = HandleUtility.GetHandleSize(centre3);
            Handles.color = Color.yellow;
            EditorGUI.BeginChangeCheck();
            var shifted = Handles.Slider2D(centre3, Vector3.up, Vector3.right, Vector3.forward, grip * HANDLE_SIZE * 1.6f, Handles.CubeHandleCap, Vector2.zero);
            if (EditorGUI.EndChangeCheck())
            {
                var delta = new Vector2(shifted.x - centre3.x, shifted.z - centre3.z);
                for (var i = 0; i < outline.Count; i++) outline[i] += delta;
                changed = true;
            }
            if (body.Kind == WaterKind.Lake)
            {
                EditorGUI.BeginChangeCheck();
                var raised = Handles.Slider(centre3, Vector3.up, grip * 0.8f, Handles.ArrowHandleCap, 0f);
                if (EditorGUI.EndChangeCheck())
                {
                    body.Level = Mathf.Round(raised.y * 100f) / 100f;
                    changed = true;
                }
            }
            if (changed) Changed();
        }
    }
}
