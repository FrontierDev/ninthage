using System;
using System.Collections.Generic;
using Game.Editor.TreeStudio;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Editor.WorldEditorV2.UI
{
    // The Plants tab in the Scene view: the outlines of the areas near the view laid on the ground, the draft outline being drawn,
    // the corners of the selected area, and dots where it will place things.
    internal sealed partial class PlantTool
    {
        private const float NEAR = 3000f;          // outlines within this of the view's pivot
        private const float LOOK_STEP = 150f;      // how far the pivot moves before the near set is found again
        private const float DRAPE_STEP = 6f;       // spacing of the points that lay an outline on the ground
        private const float LIFT = 0.5f;
        private const float HANDLE_SIZE = 0.07f;
        private const float DOTS_NEAR = 300f;      // dots within this of the view's pivot
        private const int MAX_DOTS = 6000;
        private static readonly Color TREE_DOT = new(0.25f, 0.7f, 0.3f), BUSH_DOT = new(0.65f, 0.85f, 0.35f),
            ROCK_DOT = new(0.7f, 0.7f, 0.72f), LOG_DOT = new(0.6f, 0.42f, 0.25f);

        private readonly List<(PlantArea Area, Vector3[] Loop)> _outlines = new();
        private readonly List<(Vector3 Place, float Radius, Color Colour)> _dots = new();
        private bool _look = true, _dotsStale = true;
        private Vector2 _pivot, _dotsPivot;
        private string _dotsProblem;

        private void ForgetScene()
        {
            _look = true;
            _outlines.Clear();
            ForgetDots();
        }

        private void ForgetDots()
        {
            _dotsStale = true;
            _dots.Clear();
        }

        internal override void OnSceneGui(SceneView view)
        {
            if (_document == null) return;
            var pivot = new Vector2(view.pivot.x, view.pivot.z);
            if (_look || Vector2.Distance(pivot, _pivot) > LOOK_STEP) LookAround(view);
            if (_showDots && GUIUtility.hotControl == 0 && (_dotsStale || Vector2.Distance(pivot, _dotsPivot) > DOTS_NEAR * 0.5f)) LayDots(view);

            var previousTest = Handles.zTest;
            var previousColour = Handles.color;
            Handles.zTest = CompareFunction.Always;
            try
            {
                if (Event.current.type == EventType.Repaint) DrawAreas();
                if (_drawing) DrawDraft(view);
                else if (_brushing) Brush(view);
                else
                {
                    if (Selected is { } area) Edit(area, view);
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

        // Finds the areas near the view and lays their outlines on the ground.
        private void LookAround(SceneView view)
        {
            _look = false;
            _pivot = new Vector2(view.pivot.x, view.pivot.z);
            _outlines.Clear();
            var near = new Rect(_pivot.x - NEAR, _pivot.y - NEAR, NEAR * 2f, NEAR * 2f);
            var fallback = view.pivot.y;
            foreach (var area in _document.Areas)
            {
                if (!area.Bounds().Overlaps(near)) continue;
                var loop = new List<Vector3>();
                var outline = area.Outline;
                for (var i = 0; i < outline.Count; i++)
                {
                    var a = outline[i];
                    var b = outline[(i + 1) % outline.Count];
                    var steps = Mathf.Max(1, Mathf.CeilToInt(Vector2.Distance(a, b) / DRAPE_STEP));
                    for (var k = 0; k < steps; k++) loop.Add(Lay(Vector2.Lerp(a, b, (float)k / steps), fallback));
                }
                loop.Add(loop[0]);
                _outlines.Add((area, loop.ToArray()));
            }
        }

        // Where the selected area places things near the view, as the whole document lays them out: areas above it take their
        // share. Slopes, water, roads and holes are only left out when it is applied.
        private void LayDots(SceneView view)
        {
            _dotsStale = false;
            _dotsPivot = new Vector2(view.pivot.x, view.pivot.z);
            _dots.Clear();
            _dotsProblem = null;
            var area = Selected;
            if (area == null || area.Mode != PlantAreaMode.Fill || _ground == null) return;
            var window = new Rect(_dotsPivot.x - DOTS_NEAR, _dotsPivot.y - DOTS_NEAR, DOTS_NEAR * 2f, DOTS_NEAR * 2f);
            var spots = new List<(PlantArea Area, PlacementLayout.Spot Spot)>();
            try { _document.Lay(window, PresetOf, spots, new HashSet<PlantArea>()); }
            catch (ArgumentException e)
            {
                _dotsProblem = e.Message;
                return;
            }
            var fallback = view.pivot.y;
            foreach (var (owner, spot) in spots)
            {
                if (owner != area) continue;
                if (_dots.Count >= MAX_DOTS) break;
                var item = PresetOf(area.Preset).Items[spot.Item];
                var colour = item.Species switch
                {
                    TreeSpecies => TREE_DOT,
                    BushSpecies => BUSH_DOT,
                    RockSpecies => ROCK_DOT,
                    _ => LOG_DOT
                };
                _dots.Add((Lay(spot.Position, fallback), Mathf.Max(0.3f, item.Room * spot.Scale * 0.5f), colour));
            }
        }

        private void DrawAreas()
        {
            foreach (var (area, loop) in _outlines)
            {
                var selected = area.ID == _selected;
                Handles.color = selected ? Color.white : AreaColour(area);
                Handles.DrawAAPolyLine(selected ? 3.5f : 2f, loop);
            }
            if (_showDots)
                foreach (var (place, radius, colour) in _dots)
                {
                    Handles.color = colour;
                    Handles.DrawSolidDisc(place, Vector3.up, radius);
                }
            if (_dotsProblem != null && Selected is { } chosen)
            {
                Handles.color = Color.white;
                Handles.Label(Lay(chosen.Bounds().center, _pivot.y), _dotsProblem);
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
                if (_draft.Count < PlantDocument.MAX_POINTS) _draft.Add(Spot(now.mousePosition, fallback));
                return;
            }
            if (now.type != EventType.Repaint) return;
            var places = _draft.ConvertAll(point => Lay(point, fallback));
            Handles.color = _drawMode == PlantAreaMode.Clear ? CLEAR_COLOUR : Color.white;
            foreach (var place in places)
                Handles.CubeHandleCap(0, place, Quaternion.identity, HandleUtility.GetHandleSize(place) * HANDLE_SIZE * 1.4f, EventType.Repaint);
            if (places.Count > 1) Handles.DrawAAPolyLine(3f, places.ToArray());
            if (places.Count == 0) return;
            var mouse = Lay(Spot(now.mousePosition, fallback), fallback);
            Handles.DrawDottedLine(places[^1], mouse, 4f);
            if (places.Count > 1) Handles.DrawDottedLine(mouse, places[0], 4f);
        }

        // The selected area's corners: drag one to move it, Ctrl-click to delete it, click a dot on an edge to add one there.
        private void Edit(PlantArea area, SceneView view)
        {
            var now = Event.current;
            var fallback = view.pivot.y;
            var eye = view.camera.transform;
            var outline = area.Outline;
            for (var i = 0; i < outline.Count; i++)
            {
                var place = Lay(outline[i], fallback);
                var size = HandleUtility.GetHandleSize(place) * HANDLE_SIZE;
                if (now.control)
                {
                    Handles.color = Color.red;
                    if (Handles.Button(place, Quaternion.identity, size, size * 1.5f, Handles.SphereHandleCap) && outline.Count > PlantDocument.MIN_POINTS)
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
                outline[i] = Spot(now.mousePosition, place.y);
                Moved();
            }

            if (now.control || outline.Count >= PlantDocument.MAX_POINTS) return;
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

        // A plain click on the ground selects the area on top there. A click on no area is left to Unity.
        private void PickUnderMouse(SceneView view)
        {
            var now = Event.current;
            if (now.type != EventType.MouseDown || now.button != 0 || now.alt || now.control || GUIUtility.hotControl != 0) return;
            var spot = Spot(now.mousePosition, view.pivot.y);
            for (var i = _document.Areas.Count - 1; i >= 0; i--)
            {
                var area = _document.Areas[i];
                if (!area.Bounds().Contains(spot) || !area.Contains(spot)) continue;
                now.Use();
                Select(area.ID);
                return;
            }
        }

        // A corner moved: the document changed, but the panel and the dots are left alone until the drag ends.
        private void Moved()
        {
            _version++;
            _look = true;
            _dotsStale = true;
            RaiseStateChanged();
        }

        private Vector2 Spot(Vector2 mouse, float height)
        {
            var spot = LocalTerrainScene.OnGround(_ground, mouse, height);
            return new Vector2(spot.x, spot.z);
        }
    }
}
