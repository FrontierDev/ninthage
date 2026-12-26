using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.Editor.WorldEditorV2.UI
{
    /// <summary>
    /// The Local Terrain Editor's roads tab: dirt paths and roads of three states of repair. Editing changes the saved roads only;
    /// Apply puts them on the exported tiles and Remove takes them off again. Only the roads within NEAR of the Scene view are open,
    /// and more are opened as the view moves, so the world can hold any number.
    /// </summary>
    internal sealed partial class RoadTool : LocalTerrainTool
    {
        private const float NEAR = 1500f;           // metres from the Scene view within which roads are listed and drawn in full
        private const float LOOK_STEP = 500f;       // metres the view moves before more regions are opened
        private const float HANDLE_SIZE = 0.09f;
        private const float LIFT = 0.4f;            // metres a drawn course floats above the surface
        private const int MAX_NOTES = 12;

        private static readonly Color DIRT_COLOUR = new(0.78f, 0.56f, 0.3f), ANCIENT_COLOUR = new(0.72f, 0.72f, 0.85f),
            RURAL_COLOUR = new(0.92f, 0.82f, 0.4f), MAINTAINED_COLOUR = new(0.4f, 0.82f, 1f), NODE_COLOUR = new(1f, 0.55f, 0.1f);

        private RoadDocument _document;
        private int _version, _savedVersion;
        private int _selected;                      // ID of the selected road, or 0
        private int _node;                          // the node of the selected road that was touched last
        private bool _placing;                      // clicks in the Scene view add nodes to a new road
        private RoadKind _placeKind;
        private readonly List<Vector2> _pending = new();
        private WaterGround _ground;                // what roads are routed over; null until needed, or when nothing is exported
        private Vector2 _centre;                    // where the view was when regions were last opened
        private bool _onTiles;                      // the exported tiles hold roads
        private bool _busy;
        private string _error, _status;
        private readonly List<string> _notes = new();

        internal override string Title => "Roads";
        internal override bool Dirty => _document != null && _version != _savedVersion;

        internal override void Enable()
        {
            _placeKind = RoadKind.RuralRoad;
            Reload();
        }

        internal override void Disable() { }

        internal override void Leave() => StopPlacing();

        internal override void Reload()
        {
            _error = _status = null;
            _notes.Clear();
            _centre = View();
            try { _document = RoadStore.OpenNear(new Rect(_centre.x, _centre.y, 0f, 0f)); }
            catch (InvalidDataException e)
            {
                _document = null;
                _error = e.Message;
            }
            _version = _savedVersion = 0;
            _selected = 0;
            _node = 0;
            _placing = false;
            _pending.Clear();
            RefreshOnTiles();
            Sync();
            SceneView.RepaintAll();
        }

        // An export or a manual delete may have changed the ground and what is on the tiles.
        internal override void Focus()
        {
            _ground = null;
            RefreshOnTiles();
            Sync();
        }

        internal override void Update()
        {
            if (_document == null || _busy) return;
            if (Vector2.Distance(View(), _centre) < LOOK_STEP) return;
            _centre = View();
            try
            {
                var low = RegionFiles.Of(_centre - Vector2.one * RoadDocument.MAX_SPAN);
                var high = RegionFiles.Of(_centre + Vector2.one * RoadDocument.MAX_SPAN);
                for (var z = low.y; z <= high.y; z++)
                    for (var x = low.x; x <= high.x; x++) RoadStore.Load(_document, new Vector2Int(x, z));
                Sync();
            }
            catch (InvalidDataException e) { Fail(e.Message); }
        }

        internal override bool Save()
        {
            if (_document == null) return false;
            try
            {
                RoadStore.Save(_document);
                _savedVersion = _version;
                _error = _status = null;
                Sync();
                return true;
            }
            catch (Exception e) when (e is InvalidDataException || e is IOException || e is InvalidOperationException)
            {
                Fail(e.Message);
                return false;
            }
        }

        // Where the Scene view looks, as X and Z.
        private static Vector2 View()
        {
            var view = SceneView.lastActiveSceneView;
            return view != null ? new Vector2(view.pivot.x, view.pivot.z) : Vector2.zero;
        }

        private void RefreshOnTiles()
        {
            try { _onTiles = TerrainTileRoadApply.IsApplied(); }
            catch (InvalidDataException e)
            {
                _onTiles = false;
                Fail(e.Message);
            }
        }

        private void Fail(string message)
        {
            _error = message;
            Sync();
            SceneView.RepaintAll();
        }

        private Road Selected => _document?.Find(_selected);

        // The roads within NEAR of the view, nearest first.
        private List<Road> Near()
        {
            if (_document == null) return new List<Road>();
            var eye = View();
            float Distance(Road road)
            {
                var box = road.Bounds();
                var dx = Mathf.Max(box.xMin - eye.x, 0f, eye.x - box.xMax);
                var dz = Mathf.Max(box.yMin - eye.y, 0f, eye.y - box.yMax);
                return Mathf.Sqrt(dx * dx + dz * dz);
            }
            return _document.Roads.Where(road => road.ID == _selected || Distance(road) <= NEAR).OrderBy(Distance).ThenBy(road => road.ID).ToList();
        }

        // After an edit. A change to the nodes or the limits makes the course stale; one to the wear or the surface does not.
        private void Edited(Road road, bool course)
        {
            if (course)
            {
                road.Course = new List<RoadPoint>();
                road.Pack();
            }
            _version++;
            _status = null;
            RaiseStateChanged();
            Sync();
            SceneView.RepaintAll();
        }

        private void Select(int id)
        {
            if (_selected == id) return;
            _selected = id;
            _node = 0;
            Sync();
            SceneView.RepaintAll();
        }

        private void StartPlacing(RoadKind kind)
        {
            if (_document == null) return;
            _placeKind = kind;
            _placing = true;
            _pending.Clear();
            _selected = 0;
            Sync();
            SceneView.RepaintAll();
        }

        private void StopPlacing()
        {
            if (!_placing) return;
            _placing = false;
            _pending.Clear();
            Sync();
            SceneView.RepaintAll();
        }

        // Makes a road of the pending nodes, then works out its course.
        private void FinishPlacing()
        {
            var positions = _pending.ToList();
            _placing = false;
            _pending.Clear();
            if (positions.Count < RoadDocument.MIN_NODES)
            {
                Sync();
                return;
            }
            try
            {
                RoadStore.Load(_document, RegionFiles.Of(positions[0]));
                var road = _document.Add(_placeKind, positions);
                _selected = road.ID;
                _node = 0;
                Edited(road, false);
                Solve(new[] { road });
            }
            catch (Exception e) when (e is InvalidOperationException || e is ArgumentException || e is InvalidDataException) { Fail(e.Message); }
        }

        private void Delete(Road road)
        {
            if (!EditorUtility.DisplayDialog("Roads", $"Delete {Label(road)}? It stays on the tiles until you apply.", "Delete", "Keep")) return;
            _document.Remove(road);
            _selected = 0;
            Edited(road, false);
        }

        private void DeleteNode(Road road, int index)
        {
            if (road.Nodes.Count <= RoadDocument.MIN_NODES) return;
            road.Nodes.RemoveAt(index);
            _node = Mathf.Clamp(_node, 0, road.Nodes.Count - 1);
            Edited(road, true);
        }

        // Works out the courses of these roads over the exported ground, with a bar that can stop it.
        private void Solve(IEnumerable<Road> roads)
        {
            var ground = _ground ??= WaterGround.Open();
            if (ground == null)
            {
                Fail($"{TerrainChunkExport.MANIFEST_PATH} is missing: roads are routed over the exported ground, so export the terrain first.");
                return;
            }
            var blocked = Lakes();
            _busy = true;
            _notes.Clear();
            try
            {
                foreach (var road in roads)
                {
                    var name = Label(road);
                    EditorUtility.DisplayProgressBar("Solving roads", name, 0f);
                    RoadRouter.Progress = share => EditorUtility.DisplayCancelableProgressBar("Solving roads", $"{name}. This can take a while on a steep slope.", share);
                    var found = RoadRouter.Solve(road, ground.Height, ground.Sea, blocked, out var problem);
                    if (found)
                    {
                        road.Pack();
                        _version++;
                    }
                    if (problem != null) _notes.Add($"{name}: {problem}");
                    if (problem == "Stopped.") break;
                }
            }
            catch (Exception e) when (e is InvalidOperationException || e is ArgumentException) { _error = e.Message; }
            finally
            {
                RoadRouter.Progress = null;
                EditorUtility.ClearProgressBar();
                _busy = false;
            }
            RaiseStateChanged();
            Sync();
            SceneView.RepaintAll();
        }

        // Where a road cannot go: inside a saved lake or marsh. Null when there is no water.
        private static Func<Vector2, bool> Lakes()
        {
            WaterDocument water;
            try { water = WaterStore.Open(); }
            catch (Exception e) when (e is InvalidDataException || e is IOException) { return null; }
            var lakes = water.Bodies.Where(body => body.Kind != WaterKind.River && body.Outline.Count > 2).Select(body => (Box: body.Bounds(), body.Outline)).ToList();
            if (lakes.Count == 0) return null;
            return place => lakes.Exists(lake => lake.Box.Contains(place) && WaterGeometry.Contains(lake.Outline, place));
        }

        // Puts the saved roads on the exported tiles, or takes them off. Works from the saved roads of the whole world, not only those open.
        private void ApplyToTiles(bool remove)
        {
            if (_document == null || _busy) return;
            if (Dirty && !Save()) return;
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            _busy = true;
            _notes.Clear();
            try
            {
                var report = remove ? TerrainTileRoadApply.Remove() : TerrainTileRoadApply.Apply(RoadStore.Open());
                _notes.AddRange(report.Notes);
                _status = remove
                    ? $"Roads taken off {report.Tiles:N0} tiles."
                    : $"{report.Shaped:N0} tiles graded, {report.Built:N0} hold a road mesh{(report.Stopped ? "; stopped, apply again to go on" : "")}.";
                if (report.PaintSkipped) _notes.Add("Auto-Paint is missing, so no tile was painted.");
                _error = null;
            }
            catch (Exception e) when (e is InvalidOperationException || e is InvalidDataException || e is IOException) { _error = e.Message; }
            finally { _busy = false; }
            RefreshOnTiles();
            Sync();
        }

        private static string Label(Road road) => string.IsNullOrEmpty(road.Name) ? $"{KindName(road.Kind)} {road.ID}" : road.Name;

        private static string KindName(RoadKind kind) => kind switch
        {
            RoadKind.DirtPath => "Dirt path",
            RoadKind.AncientRoad => "Ancient road",
            RoadKind.RuralRoad => "Rural road",
            _ => "Maintained road"
        };

        private static Color ColourOf(RoadKind kind) => kind switch
        {
            RoadKind.DirtPath => DIRT_COLOUR,
            RoadKind.AncientRoad => ANCIENT_COLOUR,
            RoadKind.RuralRoad => RURAL_COLOUR,
            _ => MAINTAINED_COLOUR
        };
    }
}
