using System;
using System.Collections.Generic;
using Game.Editor.TreeStudio;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Editor.WorldEditorV2.UI
{
    // The Wilderness tab in the Scene view: the outlines of the areas near the view laid on the ground, the brush, the corners of
    // the selected area, and dots where it will place things.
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
                if (_brushing) Brush(view);
                else
                {
                    if (Painted is { } area) Edit(area, view);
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
                // A sub-zone's outline is drawn only while its fill is selected: the Gameplay Editor shows the sub-zones.
                if (!area.Bounds().Overlaps(near) || area.FillsSubzone > 0 && area.ID != _selected) continue;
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

        // Where the selected area places things near the view, as the whole document lays them out with the saved zones: sub-zones
        // on top and painted areas above it take their share, thinned on steep ground as Bake does. Water, roads, holes and the
        // shore fringe only come in when it is baked.
        private void LayDots(SceneView view)
        {
            _dotsStale = false;
            _dotsPivot = new Vector2(view.pivot.x, view.pivot.z);
            _dots.Clear();
            _dotsProblem = null;
            var area = Selected;
            if (area == null || _ground == null || _layout == null) return;
            var window = new Rect(_dotsPivot.x - DOTS_NEAR, _dotsPivot.y - DOTS_NEAR, DOTS_NEAR * 2f, DOTS_NEAR * 2f);
            var spots = new List<(PlantArea Area, PlacementLayout.Spot Spot)>();
            var fallback = view.pivot.y;
            float Height(float x, float z) => _ground.Height(x, z, out var height) ? height : fallback;
            try { _document.Lay(window, _layout, owner => _mixes.Get(owner, _layout), spots, Height); }
            catch (ArgumentException e)
            {
                _dotsProblem = e.Message;
                return;
            }
            foreach (var (owner, spot) in spots)
            {
                if (owner != area) continue;
                if (_dots.Count >= MAX_DOTS) break;
                var item = _mixes.Get(area, _layout).Items[spot.Item];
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

        // A plain click on the ground selects the painted area on top there (sub-zones' fills are chosen in the list). A click on no area selects nothing, so the brush paints a new
        // one; with nothing selected, it is left to Unity.
        private void PickUnderMouse(SceneView view)
        {
            var now = Event.current;
            if (now.type != EventType.MouseDown || now.button != 0 || now.alt || now.control || GUIUtility.hotControl != 0) return;
            var spot = Spot(now.mousePosition, view.pivot.y);
            for (var i = _document.Areas.Count - 1; i >= 0; i--)
            {
                var area = _document.Areas[i];
                if (area.FillsSubzone > 0 || !area.Bounds().Contains(spot) || !area.Contains(spot)) continue;
                now.Use();
                Select(area.ID);
                return;
            }
            if (_selected == 0) return;
            now.Use();
            Select(0);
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
