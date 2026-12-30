using System.Collections.Generic;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Editor.WorldEditorV2.UI
{
    // The Zones tab in the Scene view: sub-zones near the view filled and outlined on the ground, the draft outline being drawn,
    // and the corners of the selected sub-zone.
    internal sealed partial class ZoneTool
    {
        private const float NEAR = 3000f;          // outlines and labels within this of the view's pivot
        private const float FILL_NEAR = 1500f;     // fill within this
        private const float FILL_CELL = 24f;       // side of one fill square
        private const int MAX_RUN = 16;            // fill squares joined into one strip
        private const float LOOK_STEP = 150f;      // how far the pivot moves before the near set is found again
        private const float DRAPE_STEP = 8f;       // spacing of the points that lay an outline on the ground
        private const float LIFT = 0.6f;
        private const float HANDLE_SIZE = 0.07f;
        private const float SNAP_PIXELS = 10f;     // a corner this close on screen to another outline's corner takes its place
        private static readonly Color OTHER_BORDER = new(0.07f, 0.09f, 0.12f, 0.95f);

        private readonly List<(LayoutZone Zone, LayoutSubzone Subzone)> _near = new();
        private readonly List<(int ZoneID, Color Colour, Vector3[] Corners)> _fills = new();
        private readonly List<(int ZoneID, int SubzoneID, Vector3[] Loop)> _outlines = new();
        private bool _look = true, _fillStale;
        private Vector2 _pivot;

        private void ForgetScene()
        {
            _look = true;
            _near.Clear();
            _outlines.Clear();
        }

        internal override void OnSceneGui(SceneView view)
        {
            if (_layout == null) return;
            var pivot = new Vector2(view.pivot.x, view.pivot.z);
            if (_fillStale && GUIUtility.hotControl == 0)
            {
                _look = true;
                Sync(true);   // a drag has ended: the corners and area shown in the panel are out of date
            }
            if (_look || Vector2.Distance(pivot, _pivot) > LOOK_STEP) LookAround(view);

            var previousTest = Handles.zTest;
            var previousColour = Handles.color;
            Handles.zTest = CompareFunction.Always;
            try
            {
                if (Event.current.type == EventType.Repaint) DrawLayout(view);
                if (_drawing) DrawDraft(view);
                else
                {
                    if (SelectedSubzone is { } subzone) Edit(subzone, view);
                    PickUnderMouse(view);
                }
            }
            finally
            {
                Handles.zTest = previousTest;
                Handles.color = previousColour;
            }
        }

        private Vector3 Lay(Vector2 place, float fallback) => LocalTerrainScene.Place(_ground, place, fallback, LIFT);

        // Finds the sub-zones near the view, lays their outlines on the ground and, unless a corner is being dragged, works out the fill.
        private void LookAround(SceneView view)
        {
            _look = false;
            _pivot = new Vector2(view.pivot.x, view.pivot.z);
            var fallback = view.pivot.y;
            _near.Clear();
            _outlines.Clear();
            var near = new Rect(_pivot.x - NEAR, _pivot.y - NEAR, NEAR * 2f, NEAR * 2f);
            foreach (var zone in _layout.Zones)
                foreach (var subzone in zone.Subzones)
                    if (subzone.Outline.Count >= ZoneLayout.MIN_POINTS && subzone.Bounds().Overlaps(near)) _near.Add((zone, subzone));

            foreach (var (zone, subzone) in _near)
            {
                var loop = new List<Vector3>();
                var outline = subzone.Outline;
                for (var i = 0; i < outline.Count; i++)
                {
                    var a = outline[i];
                    var b = outline[(i + 1) % outline.Count];
                    var steps = Mathf.Max(1, Mathf.CeilToInt(Vector2.Distance(a, b) / DRAPE_STEP));
                    for (var k = 0; k < steps; k++) loop.Add(Lay(Vector2.Lerp(a, b, (float)k / steps), fallback));
                }
                loop.Add(loop[0]);
                _outlines.Add((zone.ID, subzone.ID, loop.ToArray()));
            }

            if (GUIUtility.hotControl != 0)
            {
                _fillStale = true;   // the old fill stays until the drag ends
                return;
            }
            _fillStale = false;
            _fills.Clear();
            if (_ground == null || _near.Count == 0) return;
            var x0 = Mathf.Floor((_pivot.x - FILL_NEAR) / FILL_CELL) * FILL_CELL;
            var z0 = Mathf.Floor((_pivot.y - FILL_NEAR) / FILL_CELL) * FILL_CELL;
            var cells = Mathf.CeilToInt(FILL_NEAR * 2f / FILL_CELL);
            for (var row = 0; row < cells; row++)
            {
                var low = z0 + row * FILL_CELL;
                var high = low + FILL_CELL;
                for (var column = 0; column < cells;)
                {
                    var left = x0 + column * FILL_CELL;
                    var hit = Under(new Vector2(left + FILL_CELL * 0.5f, low + FILL_CELL * 0.5f));
                    if (hit.Subzone == null)
                    {
                        column++;
                        continue;
                    }
                    var end = column + 1;
                    while (end < cells && end - column < MAX_RUN
                        && Under(new Vector2(x0 + end * FILL_CELL + FILL_CELL * 0.5f, low + FILL_CELL * 0.5f)).Subzone == hit.Subzone) end++;
                    var right = x0 + end * FILL_CELL;
                    if (_ground.Height(left, low, out var h0) && _ground.Height(left, high, out var h1)
                        && _ground.Height(right, high, out var h2) && _ground.Height(right, low, out var h3))
                        _fills.Add((hit.Zone.ID, SubzoneColour(hit.Zone.ID, hit.Subzone.ID), new[]
                        {
                            new Vector3(left, h0 + LIFT, low), new Vector3(left, h1 + LIFT, high),
                            new Vector3(right, h2 + LIFT, high), new Vector3(right, h3 + LIFT, low)
                        }));
                    column = end;
                }
            }
        }

        // The sub-zone on top at a place, among those near the view.
        private (LayoutZone Zone, LayoutSubzone Subzone) Under(Vector2 place)
        {
            for (var i = _near.Count - 1; i >= 0; i--)
            {
                var subzone = _near[i].Subzone;
                if (subzone.Bounds().Contains(place) && subzone.Contains(place)) return _near[i];
            }
            return default;
        }

        private void DrawLayout(SceneView view)
        {
            if (_showFill)
                foreach (var (zoneID, colour, corners) in _fills)
                {
                    var shade = colour;
                    shade.a = _zoneID == 0 ? 0.3f : zoneID == _zoneID ? 0.38f : 0.12f;
                    Handles.color = shade;
                    Handles.DrawAAConvexPolygon(corners);
                }
            if (_showBorders)
                foreach (var (zoneID, subzoneID, loop) in _outlines)
                {
                    var selected = subzoneID == _subzoneID;
                    Handles.color = selected ? Color.white : zoneID == _zoneID ? ZoneColour(zoneID) : OTHER_BORDER;
                    Handles.DrawAAPolyLine(selected ? 3.5f : 2f, loop);
                }
            if (_showLabels)
            {
                var fallback = view.pivot.y;
                foreach (var (zone, subzone) in _near)
                {
                    var centre = Vector2.zero;
                    foreach (var point in subzone.Outline) centre += point;
                    centre /= subzone.Outline.Count;
                    var place = Lay(centre, fallback);
                    Handles.color = Color.white;
                    Handles.Label(place + Vector3.up * HandleUtility.GetHandleSize(place) * 0.3f, $"{zone.Name} › {subzone.Name} ({Levels(subzone)})");
                }
            }
        }

        // Drawing a new outline: clicks add corners, Backspace takes the last away, Enter finishes and Esc cancels.
        private void DrawDraft(SceneView view)
        {
            var now = Event.current;
            if (now.type == EventType.Layout) HandleUtility.AddDefaultControl(GUIUtility.GetControlID(FocusType.Passive));
            var fallback = view.pivot.y;
            if (now.type == EventType.KeyDown)
            {
                if (now.keyCode == KeyCode.Return || now.keyCode == KeyCode.KeypadEnter)
                {
                    now.Use();
                    StopDrawing(true);
                }
                else if (now.keyCode == KeyCode.Escape)
                {
                    now.Use();
                    StopDrawing(false);
                }
                else if (now.keyCode == KeyCode.Backspace && _draft.Count > 0)
                {
                    now.Use();
                    _draft.RemoveAt(_draft.Count - 1);
                    Sync(true);
                    view.Repaint();
                }
                return;
            }
            if (now.type == EventType.MouseMove)
            {
                view.Repaint();
                return;
            }
            if (now.type == EventType.MouseDown && now.button == 0 && !now.alt)
            {
                now.Use();
                if (_draft.Count >= ZoneLayout.MAX_POINTS) return;
                _draft.Add(Snap(Spot(now.mousePosition, fallback), now.mousePosition, null, -1, fallback));
                Sync(true);
                return;
            }
            if (now.type != EventType.Repaint) return;
            var places = _draft.ConvertAll(point => Lay(point, fallback));
            Handles.color = Color.white;
            foreach (var place in places)
                Handles.CubeHandleCap(0, place, Quaternion.identity, HandleUtility.GetHandleSize(place) * HANDLE_SIZE * 1.4f, EventType.Repaint);
            if (places.Count > 1) Handles.DrawAAPolyLine(3f, places.ToArray());
            if (places.Count == 0) return;
            var mouse = Lay(Snap(Spot(now.mousePosition, fallback), now.mousePosition, null, -1, fallback), fallback);
            Handles.DrawDottedLine(places[^1], mouse, 4f);
            if (places.Count > 1) Handles.DrawDottedLine(mouse, places[0], 4f);
        }

        // The selected sub-zone's corners: drag one to move it, Ctrl-click to delete it, click a dot on an edge to add one there.
        private void Edit(LayoutSubzone subzone, SceneView view)
        {
            var now = Event.current;
            var fallback = view.pivot.y;
            var eye = view.camera.transform;
            var outline = subzone.Outline;
            for (var i = 0; i < outline.Count; i++)
            {
                var place = Lay(outline[i], fallback);
                var size = HandleUtility.GetHandleSize(place) * HANDLE_SIZE;
                if (now.control)
                {
                    Handles.color = Color.red;
                    if (Handles.Button(place, Quaternion.identity, size, size * 1.5f, Handles.SphereHandleCap) && outline.Count > ZoneLayout.MIN_POINTS)
                    {
                        outline.RemoveAt(i);
                        Changed();
                        return;
                    }
                    continue;
                }
                Handles.color = Color.white;
                EditorGUI.BeginChangeCheck();
                Handles.Slider2D(place, eye.forward, eye.right, eye.up, size * 1.4f, Handles.CubeHandleCap, Vector2.zero);
                if (!EditorGUI.EndChangeCheck()) continue;
                outline[i] = Snap(Spot(now.mousePosition, place.y), now.mousePosition, subzone, i, fallback);
                Moved();
            }

            if (now.control || outline.Count >= ZoneLayout.MAX_POINTS) return;
            for (var i = 0; i < outline.Count; i++)
            {
                var middle = Lay((outline[i] + outline[(i + 1) % outline.Count]) * 0.5f, fallback);
                var size = HandleUtility.GetHandleSize(middle) * HANDLE_SIZE;
                Handles.color = Color.white;
                if (!Handles.Button(middle, Quaternion.identity, size * 0.6f, size * 0.9f, Handles.SphereHandleCap)) continue;
                outline.Insert(i + 1, new Vector2(middle.x, middle.z));
                Changed();
                return;
            }
        }

        // A plain click on the ground selects the sub-zone there. A click on no sub-zone is left to Unity.
        private void PickUnderMouse(SceneView view)
        {
            var now = Event.current;
            if (now.type != EventType.MouseDown || now.button != 0 || now.alt || now.control || GUIUtility.hotControl != 0) return;
            var found = _layout.Locate(Spot(now.mousePosition, view.pivot.y), out var zone);
            if (found == null) return;
            now.Use();
            Select(zone.ID, found.ID);
        }

        // A corner moved: the layout changed, but the panel is left alone until the drag ends.
        private void Moved()
        {
            _version++;
            _look = true;
            RaiseStateChanged();
        }

        private Vector2 Spot(Vector2 mouse, float height)
        {
            var spot = LocalTerrainScene.OnGround(_ground, mouse, height);
            return new Vector2(spot.x, spot.z);
        }

        // The corner of an outline near the view that lies within SNAP_PIXELS of the mouse on screen, or the spot itself. The
        // excluded corner is the one being moved.
        private Vector2 Snap(Vector2 spot, Vector2 mouse, LayoutSubzone excluded, int excludedIndex, float fallback)
        {
            var best = SNAP_PIXELS;
            var found = spot;
            foreach (var (_, subzone) in _near)
                for (var i = 0; i < subzone.Outline.Count; i++)
                {
                    if (subzone == excluded && i == excludedIndex) continue;
                    var distance = Vector2.Distance(HandleUtility.WorldToGUIPoint(Lay(subzone.Outline[i], fallback)), mouse);
                    if (distance >= best) continue;
                    best = distance;
                    found = subzone.Outline[i];
                }
            return found;
        }
    }
}
