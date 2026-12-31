using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    /// <summary>
    /// The Local Terrain Editor's roads tab: dirt paths and roads of three states of repair. A road's course over the ground is
    /// worked out again by itself after every change to its nodes or its limits. Junctions are places of their own that roads join. Editing changes the saved roads only; Apply puts
    /// them on the exported tiles and Remove takes them off again.
    /// </summary>
    internal sealed partial class RoadTool : LocalTerrainTool
    {
        private const float NEAR = 1500f;            // metres from the Scene view within which roads are listed, worked out and shown in full;
        private const float FAR = 8000f;             // up to here a road is only a line
        private const float LOOK_STEP = 150f;        // metres the view moves before that is sorted out again
        private const int MAX_NOTES = 12;            // of the last run that are shown
        private const double SOLVE_DELAY = 0.2d;     // seconds without a change before courses are worked out again
        private const double BAR_AFTER = 0.5d;       // seconds of that before a bar shows that can stop it
        private const double BAR_STEP = 0.1d;        // seconds between two looks at the bar
        private const string STOPPED = "Its course was not worked out, because you stopped it. Press Solve course to try again, or change the road.";
        private const string UNSOLVED = "It was saved before its course was worked out. Press Solve course.";
        private const string PLACEHOLDER_KEY = "NinthAge.LocalTerrainEditor.RoadPlaceholder";

        private RoadDocument _document;
        private int _version, _savedVersion;
        private int _selected;           // ID of the selected road or junction, PAINT, or 0 for none
        private int _node;               // the node of the selected road that the panel shows
        private bool _placing;           // clicks in the Scene view add nodes: to the end of the selected road, or to a new one
        private RoadKind _placeKind;     // of the new one,
        private RoadJunctionKind? _placeJunction;   // or one click makes a junction of this kind instead;
        private Vector2? _first;         // of a new road also its first node: a road needs two before it can be made
        private TerrainTileRoadApply.State _applied;   // the roads the tiles hold, null when none or unreadable,
        private DateTime _appliedStamp;   // and when that was recorded
        private bool _onTiles;           // the exported tiles hold roads
        private bool _running;           // courses are worked out, or tiles are built
        private RoadPlaceholder _placeholder;
        private bool _showPlaceholder;
        private WaterGround _ground;     // the ground without roads and water, which roads are laid over; null until needed, or when nothing is exported
        private DateTime _groundStamp;
        private Func<Vector2, bool> _blocked;   // the lakes and marshes roads keep out of, or null
        private DateTime _blockedStamp;
        private List<WaterBody> _rivers;   // on the tiles: what roads cross on bridges or through fords
        private DateTime _riversStamp;
        private bool _solve;             // some roads wait for their course
        private double _solveAt;
        private readonly RoadRouter.Legs _legs = new();
        private readonly Dictionary<int, string> _problems = new();   // what the last try at a road's course had to say, by road ID
        private readonly Dictionary<int, string> _texts = new();      // what of each road goes on the tiles, by road ID
        private readonly Dictionary<int, Road> _laid = new();         // the roads as RoadLayout brings them together, by road ID,
        private readonly Dictionary<int, string> _meetings = new();   // what it had to say of them,
        private readonly HashSet<int> _edited = new();                // the roads that changed since,
        private bool _lay = true;                                     // and whether it has to be done again
        private readonly Dictionary<int, RoadPreview> _previews = new();
        private List<Road> _near = new();   // what is within NEAR of the view, and the selection
        private List<RoadJunction> _nearJunctions = new();
        private List<(Color Colour, Vector3[] Line)> _far = new();   // what is within FAR
        private readonly Dictionary<int, float> _distances = new();   // metres from the view, by the ID of a road or junction
        private Vector2 _pivot, _eye;   // where the view was when that was sorted out
        private bool _look;             // it has to be sorted out again
        private string _error, _status;

        internal override string Title => "Roads";
        internal override bool Dirty => _document != null && _version != _savedVersion;

        internal override void Enable()
        {
            _showPlaceholder = EditorPrefs.GetBool(PLACEHOLDER_KEY, true);
            TerrainCallbacks.heightmapChanged += OnHeightsChanged;
            Undo.undoRedoPerformed += OnUndo;
            _placeholder = new RoadPlaceholder();
            Reload();
        }

        internal override void Disable()
        {
            TerrainCallbacks.heightmapChanged -= OnHeightsChanged;
            Undo.undoRedoPerformed -= OnUndo;
            _placeholder?.Dispose();
            _placeholder = null;
        }

        internal override void Leave() => StopPlacing();

        internal override void Reload()
        {
            _error = _status = null;
            try { _document = RoadStore.Open(); }
            catch (InvalidDataException e)
            {
                _document = null;
                _error = e.Message;
            }
            _version = _savedVersion = 0;
            _problems.Clear();
            _texts.Clear();
            _laid.Clear();
            _lay = true;
            _previews.Clear();
            // These are not tried again by themselves: the last try may have taken a minute, and scripts reload often.
            if (_document != null)
                foreach (var road in _document.Roads)
                    if (road.Course.Count < 2) _problems[road.ID] = UNSOLVED;
                    else if (road.Solver != RoadRouter.VERSION) road.Course = new List<RoadPoint>();   // worked out in an older way: do it again
            _appliedStamp = default;
            _selected = 0;
            _node = 0;
            _placing = false;
            _placeJunction = null;
            _first = null;
            _look = true;
            RefreshOnTiles();
            Sync();
            SceneView.RepaintAll();
        }

        // An export, an Apply of the water or a manual delete may have changed the ground and what is on the tiles.
        internal override void Focus()
        {
            RefreshOnTiles();
            Sync();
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

        private Road Selected => _document?.Find(_selected);
        private RoadJunction SelectedJunction => _document?.FindJunction(_selected);

        // After a change to a road. One to its nodes or limits calls for another course; one to its surface or wear does not.
        private void Changed(Road road, bool course)
        {
            if (course)
            {
                road.Course = new List<RoadPoint>();
                road.Packed = "";
                _problems.Remove(road.ID);
                SolveSoon();
            }
            _edited.Add(road.ID);
            Touched();
        }

        // After a change to a junction. One to its place or size sets it level with the land there again.
        private void Changed(RoadJunction junction, bool place)
        {
            if (place && _ground != null) RoadLayout.Level(junction, _ground.Height);
            _edited.Add(junction.ID);
            Touched();
        }

        private void Touched()
        {
            _version++;
            _lay = true;
            _error = _status = null;
            UpdatePlaceholder();
            Sync();
            SceneView.RepaintAll();
        }

        private void SolveSoon()
        {
            _solve = true;
            _solveAt = EditorApplication.timeSinceStartup + SOLVE_DELAY;
        }

        // Finds what is near the Scene view. The rest of the world is left alone: it can hold thousands of roads.
        private void LookAround()
        {
            _look = false;
            if (Moved(out var pivot, out var eye)) (_pivot, _eye) = (pivot, eye);
            _near = new List<Road>();
            _far = new List<(Color, Vector3[])>();
            _distances.Clear();
            foreach (var road in _document.Roads)
            {
                var bounds = road.Bounds();
                var distance = Mathf.Min(Distance(bounds, _pivot), Distance(bounds, _eye));
                _distances[road.ID] = distance;
                if (distance < NEAR || road.ID == _selected) _near.Add(road);
                else if (distance < FAR && FarLine(road) is { } line) _far.Add((Colour(road.Kind), line));
            }
            _nearJunctions = new List<RoadJunction>();
            foreach (var junction in _document.Junctions)
            {
                var distance = Mathf.Min(Vector2.Distance(junction.Position, _pivot), Vector2.Distance(junction.Position, _eye));
                _distances[junction.ID] = distance;
                if (distance < NEAR || junction.ID == _selected) _nearJunctions.Add(junction);
            }
            foreach (var id in new List<int>(_previews.Keys))
                if (!_near.Exists(road => road.ID == id)) _previews.Remove(id);
            // Not between two clicks: a course that took too long was dropped, and would be tried over and over.
            if (!_placing && _near.Exists(Waits)) SolveSoon();
            _relist = true;
        }

        private bool Moved(out Vector2 pivot, out Vector2 eye)
        {
            (pivot, eye) = (_pivot, _eye);
            var view = SceneView.lastActiveSceneView;
            if (view == null) return false;
            var camera = view.camera.transform.position;
            pivot = new Vector2(view.pivot.x, view.pivot.z);
            eye = new Vector2(camera.x, camera.z);
            return Vector2.Distance(pivot, _pivot) > LOOK_STEP || Vector2.Distance(eye, _eye) > LOOK_STEP;
        }

        private static float Distance(Rect bounds, Vector2 place)
            => Vector2.Distance(place, new Vector2(Mathf.Clamp(place.x, bounds.xMin, bounds.xMax), Mathf.Clamp(place.y, bounds.yMin, bounds.yMax)));

        // Works out the courses that are missing near the view once a drag has ended or a slider rests.
        internal override void Update()
        {
            if (_running) return;
            if (_document != null && GUIUtility.hotControl == 0 && (_look || Moved(out _, out _)))
            {
                LookAround();
                UpdatePlaceholder();
                Sync();
                SceneView.RepaintAll();
            }
            if (!_solve || GUIUtility.hotControl != 0 || EditorApplication.timeSinceStartup < _solveAt || _document == null) return;
            _solve = false;
            Solve(_near.FindAll(Waits));
        }

        // Whether a road still needs a course that nothing is known to stand in the way of.
        private bool Waits(Road road) => road.Course.Count < 2 && !_problems.ContainsKey(road.ID);

        // Works out the courses of these roads. The panel says what came of it.
        private void Solve(List<Road> roads)
        {
            _ground ??= WaterGround.Open(true);
            if (_ground != null && roads.Count > 0)
            {
                _running = true;
                var clock = Stopwatch.StartNew();
                var looked = BAR_AFTER;
                var name = "";
                try
                {
                    RoadRouter.Progress = share =>
                    {
                        if (clock.Elapsed.TotalSeconds < looked) return false;
                        // Between two clicks nobody wants to wait: it is worked out when the last node is placed.
                        if (_placing) return true;
                        looked = clock.Elapsed.TotalSeconds + BAR_STEP;
                        return EditorUtility.DisplayCancelableProgressBar("Working out roads", $"{name}. A steep slope can take a minute.", share);
                    };
                    foreach (var road in roads)
                    {
                        name = Name(road);
                        if (RoadRouter.Solve(road, _ground.Height, _ground.Sea, _blocked, out var problem, _legs))
                        {
                            road.Pack();
                            _edited.Add(road.ID);
                            _lay = true;
                            _version++;
                        }
                        else if (problem == RoadRouter.STOPPED)
                        {
                            if (_placing) break;
                            foreach (var other in roads)
                                if (Waits(other)) _problems[other.ID] = STOPPED;
                            break;
                        }
                        if (problem != null) _problems[road.ID] = problem;
                    }
                }
                catch (Exception e)
                {
                    // Not tried again until something changes, and never lost: this runs from the editor's update.
                    foreach (var road in roads)
                        if (Waits(road)) _problems[road.ID] = $"Its course could not be worked out: {e.Message}";
                    UnityEngine.Debug.LogException(e);
                }
                finally
                {
                    RoadRouter.Progress = null;
                    EditorUtility.ClearProgressBar();
                    _running = false;
                }
                _look = true;
            }
            UpdatePlaceholder();
            Sync();
            SceneView.RepaintAll();
        }

        private void SolveAgain(Road road)
        {
            _problems.Remove(road.ID);
            Solve(new List<Road> { road });
        }

        // While a brush stroke is still on the GPU the heights can't be read; the last call of a stroke has them.
        private void OnHeightsChanged(Terrain terrain, RectInt region, bool synched)
        {
            if (synched && !_running) GroundChanged(terrain);
        }

        private void OnUndo()
        {
            foreach (var terrain in Terrain.activeTerrains) GroundChanged(terrain);
        }

        // Roads keep the course they have when the ground under them is sculpted, but they are cut into it differently.
        private void GroundChanged(Terrain terrain)
        {
            if (_document == null || _ground == null || terrain.name != TerrainChunkExport.TERRAIN_OBJECT_NAME) return;
            _ground.Forget(terrain);
            _legs.Clear();
            const float C = TerrainChunkExport.CHUNK_METRES;
            var corner = terrain.transform.position;
            var tile = new Rect(corner.x, corner.z, C, C);
            if (!_near.Exists(road => road.Bounds().Overlaps(tile))) return;
            LayAgain();
            UpdatePlaceholder();
            Sync();
        }

        private void LayAgain()
        {
            _previews.Clear();
            _placeholder?.Clear();
        }

        // The road as it is laid: brought together with those it meets. The road itself while it has no course.
        private Road Laid(Road road)
        {
            if (_lay) LayRoads();
            return _laid.TryGetValue(road.ID, out var laid) ? laid : road;
        }

        // Brings the roads together again after a change. Those that come out as they were keep their previews.
        private void LayRoads()
        {
            _lay = false;
            var was = new Dictionary<int, Road>(_laid);
            _laid.Clear();
            _meetings.Clear();
            var notes = new List<(int ID, string Text)>();
            foreach (var road in RoadLayout.Lay(_document.Roads, _document.Junctions, _rivers, notes))
            {
                var same = !_edited.Contains(road.ID) && was.TryGetValue(road.ID, out var old) && RoadLayout.Same(old, road);
                _laid[road.ID] = same ? was[road.ID] : road;
                if (!same) _texts.Remove(road.ID);
            }
            foreach (var (id, text) in notes) _meetings[id] = text;
            _edited.Clear();
        }

        // The lines and figures of a road's course. While it is being worked out again these are the old ones; null when there are none.
        private RoadPreview Preview(Road road)
        {
            _previews.TryGetValue(road.ID, out var preview);
            if (_ground == null || _problems.ContainsKey(road.ID) && road.Course.Count < 2) return null;
            if (road.Course.Count < 2) return preview;
            var built = IsApplied(road);
            var laid = Laid(road);
            if (preview == null || !preview.Shows(laid, built)) _previews[road.ID] = preview = new RoadPreview(laid, _ground, _rivers, built);
            return preview;
        }

        // The road that a junction is laid as.
        private Road Laid(RoadJunction junction)
        {
            if (_lay) LayRoads();
            return _laid[junction.ID];
        }

        // Whether the tiles hold this road, or this junction, as it is set up now.
        private bool IsApplied(Road road) => road.Course.Count > 1 && OnTiles(road.ID, () => Laid(road));

        private bool IsApplied(RoadJunction junction) => OnTiles(junction.ID, () => Laid(junction));

        private bool OnTiles(int id, Func<Road> lay)
        {
            if (_applied == null || !_applied.Current || !_applied.Roads.TryGetValue(id, out var there)) return false;
            var laid = lay();   // first: it drops the texts of what changed
            if (!_texts.TryGetValue(id, out var here)) _texts[id] = here = TerrainTileRoadApply.Text(laid);
            return here == there;
        }

        // Saves first: what is put on the tiles is always what is in the files.
        private void Apply(bool everything = false)
        {
            StopPlacing();
            var waiting = _document.Roads.FindAll(Waits);
            if (waiting.Count > 0) Solve(waiting);
            if (!Dirty || Save()) RunOnTiles(false, everything);
        }

        // Grades, builds and paints the tiles that changes to the roads reach, or all with `everything`, or takes all roads off again.
        // Tile scenes are opened, changed, saved and closed in turn.
        private void RunOnTiles(bool remove, bool everything = false)
        {
            _error = _status = null;
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            _running = true;
            try
            {
                var report = remove ? TerrainTileRoadApply.Remove() : TerrainTileRoadApply.Apply(_document, everything);
                _status = (report.Stopped ? "Stopped before all of it was done: the rest waits for the next time.\n" : "")
                    + (remove ? $"Roads removed; put the ground back on {Count(report.Tiles, "tile")}."
                        : report.Tiles == 0 ? "The tiles already hold these roads: nothing had to be built."
                        : $"Built {Count(report.Tiles, "tile")}: a road on {report.Built:N0}, ground graded on {report.Shaped:N0}.")
                    + (report.PaintSkipped ? "\nThe new banks were not painted: TerrainTileAutoPaint.compute was not found." : "")
                    + (report.Notes.Count > 0 ? "\n" + string.Join("\n", report.Notes.GetRange(0, Mathf.Min(report.Notes.Count, MAX_NOTES))) : "")
                    + (report.Notes.Count > MAX_NOTES ? $"\nAnd {report.Notes.Count - MAX_NOTES:N0} more." : "");
                var plants = TerrainTilePlantApply.Refresh();   // the ground under the wilderness changed: rebuild what no longer matches
                if (plants != null) _status += "\n" + plants;
            }
            catch (Exception e) when (e is InvalidOperationException || e is InvalidDataException || e is IOException) { _error = e.Message; }
            finally { _running = false; }
            _appliedStamp = default;
            RefreshOnTiles();
            Sync();
            SceneView.RepaintAll();
        }

        private void RefreshOnTiles()
        {
            var recorded = File.GetLastWriteTimeUtc(TerrainTileRoadApply.APPLIED_PATH);
            if (recorded != _appliedStamp)
            {
                _appliedStamp = recorded;
                try
                {
                    _applied = TerrainTileRoadApply.Applied();
                    _onTiles = _applied != null;
                }
                catch (InvalidDataException e)
                {
                    _applied = null;
                    _onTiles = true;
                    _error = e.Message;
                }
            }
            var stamp = File.GetLastWriteTimeUtc(TerrainChunkExport.MANIFEST_PATH);
            if (stamp != _groundStamp)
            {
                // The tiles have been exported again.
                _groundStamp = stamp;
                _ground = null;
                _legs.Clear();
                LayAgain();
            }
            RefreshWater();
            _ground ??= WaterGround.Open(true);
            UpdatePlaceholder();
        }

        // What roads need to know of the water: the saved lakes and marshes they go round, and the rivers on the tiles that they cross.
        private void RefreshWater()
        {
            var saved = WaterStore.Saved(WaterStore.FOLDER);
            if (saved != _blockedStamp)
            {
                _blockedStamp = saved;
                _legs.Clear();
                _blocked = null;
                try
                {
                    var still = WaterStore.Open().Bodies.FindAll(body => body.Kind != WaterKind.River && body.Outline.Count > 2).ConvertAll(body => (Box: body.Bounds(), body.Outline));
                    if (still.Count > 0) _blocked = place => still.Exists(body => body.Box.Contains(place) && WaterGeometry.Contains(body.Outline, place));
                }
                catch (Exception e) when (e is InvalidDataException || e is IOException) { }   // the water tab reports it
            }
            var recorded = WaterStore.Saved(WaterStore.APPLIED_FOLDER);
            if (recorded == _riversStamp) return;
            _riversStamp = recorded;
            _rivers = null;
            try { _rivers = TerrainTileWaterApply.Applied()?.Bodies.FindAll(body => body.Kind == WaterKind.River && body.Course.Count > 1); }
            catch (Exception e) when (e is InvalidDataException || e is IOException) { }   // the water tab reports it
            _lay = true;
            _previews.Clear();
        }

        private void UpdatePlaceholder()
        {
            if (_look && _document != null) LookAround();
            List<Road> shown = null;
            if (_showPlaceholder && _document != null)
            {
                shown = _near.FindAll(road => (road.Course.Count > 1 || Waits(road)) && !IsApplied(road)).ConvertAll(road => Laid(road));
                foreach (var junction in _nearJunctions)
                    if (!IsApplied(junction)) shown.Add(Laid(junction));
            }
            _placeholder?.Show(shown, _ground);
        }

        private void Fail(string error)
        {
            _error = error;
            Sync();
            SceneView.RepaintAll();
        }

        // The road itself is made when its second node is placed.
        private void NewRoad(RoadKind kind)
        {
            StopPlacing();
            Select(0);
            _placeKind = kind;
            StartPlacing();
        }

        private void NewJunction(RoadJunctionKind kind)
        {
            StopPlacing();
            Select(0);
            _placeJunction = kind;
            StartPlacing();
        }

        private void PlaceJunction(RoadJunctionKind kind, Vector2 spot)
        {
            if (_ground == null || !_ground.Height(spot.x, spot.y, out _))
            {
                Fail("There is no exported tile there, so a junction has no land to lie on.");
                return;
            }
            RoadJunction junction;
            try
            {
                RoadStore.Load(_document, RegionFiles.Of(spot));
                junction = _document.AddJunction(kind, spot);
            }
            catch (Exception e) when (e is InvalidOperationException || e is InvalidDataException)
            {
                Fail(e.Message);
                return;
            }
            _placing = false;
            _placeJunction = null;
            _selected = junction.ID;
            _look = true;
            Changed(junction, true);
        }

        private void MoveJunction(RoadJunction junction, Vector2 to)
        {
            try { RoadStore.Load(_document, RegionFiles.Of(to)); }
            catch (InvalidDataException e)
            {
                Fail(e.Message);
                return;
            }
            junction.Position = to;
            Changed(junction, true);
        }

        private void Delete(RoadJunction junction)
        {
            if (!EditorUtility.DisplayDialog("Local Terrain Editor", $"Delete \"{Name(junction)}\"? The roads that meet there stay.", "Delete", "Cancel")) return;
            _document.Junctions.Remove(junction);
            _texts.Remove(junction.ID);
            _selected = 0;
            _look = true;
            Touched();
        }

        private void StartPlacing()
        {
            _placing = true;
            Sync();
            SceneView.RepaintAll();
            if (SceneView.lastActiveSceneView != null) SceneView.lastActiveSceneView.Focus();
        }

        private void PlaceNode(Vector2 spot)
        {
            if (_placeJunction is { } junction)
            {
                PlaceJunction(junction, spot);
                return;
            }
            var road = Selected;
            var start = road != null ? road.Nodes[0].Position : _first ?? spot;
            if (Mathf.Max(Mathf.Abs(spot.x - start.x), Mathf.Abs(spot.y - start.y)) > RoadDocument.MAX_SPAN)
            {
                Fail($"A road can reach {RoadDocument.MAX_SPAN / 1000f:0} km from its first node at most. End it here and begin another.");
                return;
            }
            if (road != null)
            {
                if (road.Nodes.Count >= RoadDocument.MAX_NODES) return;
                road.Nodes.Add(new RoadNode { Position = spot });
                _node = road.Nodes.Count - 1;
                Changed(road, true);
                return;
            }
            if (_first is not { } first)
            {
                _first = spot;
                _error = null;
                Sync();
                return;
            }
            try
            {
                RoadStore.Load(_document, RegionFiles.Of(first));
                road = _document.Add(_placeKind, new[] { first, spot });
            }
            catch (Exception e) when (e is InvalidOperationException || e is InvalidDataException)
            {
                Fail(e.Message);
                return;
            }
            _first = null;
            _selected = road.ID;
            _node = 1;
            _look = true;
            Changed(road, true);
        }

        private void StopPlacing()
        {
            if (!_placing) return;
            _placing = false;
            _placeJunction = null;
            _first = null;
            SolveSoon();
            Sync();
            SceneView.RepaintAll();
        }

        private void Select(int id)
        {
            if (id != _selected)
            {
                StopPlacing();
                _node = 0;
                _error = _status = null;
            }
            _selected = id;
            _look = true;
            Sync();
            SceneView.RepaintAll();
        }

        private void Reverse(Road road)
        {
            // It is filed under its first node, which is another one now. What was set for its two ends goes with them.
            try { RoadStore.Load(_document, RegionFiles.Of(road.Nodes[^1].Position)); }
            catch (InvalidDataException e)
            {
                Fail(e.Message);
                return;
            }
            road.Nodes.Reverse();
            (road.Start, road.End) = (road.End, road.Start);
            _node = road.Nodes.Count - 1 - _node;
            Changed(road, true);
        }

        private void Delete(Road road)
        {
            if (!EditorUtility.DisplayDialog("Local Terrain Editor", $"Delete \"{Name(road)}\"?", "Delete", "Cancel")) return;
            _placing = false;
            _document.Remove(road);
            _problems.Remove(road.ID);
            _texts.Remove(road.ID);
            _selected = 0;
            _node = 0;
            _look = true;
            Touched();
        }

        private void MoveNode(Road road, int node, Vector2 to)
        {
            if (node == 0)
            {
                try { RoadStore.Load(_document, RegionFiles.Of(to)); }
                catch (InvalidDataException e)
                {
                    Fail(e.Message);
                    return;
                }
            }
            road.Nodes[node].Position = to;
            Changed(road, true);
        }

        private void DeleteNode(Road road, int node)
        {
            if (node == 0)
            {
                MoveNode(road, 0, road.Nodes[1].Position);
                node = 1;
            }
            road.Nodes.RemoveAt(node);
            if (_node >= node && _node > 0) _node--;
            Changed(road, true);
        }

        private void OpenTiles(Road road)
        {
            _error = null;
            try
            {
                int opened = 0, missing = 0;
                foreach (var tile in RoadPreview.Tiles(road))
                {
                    opened += TerrainTileScenes.Load(tile.x, tile.y, 1, 1, out var absent);
                    missing += absent;
                }
                _status = $"Opened {Count(opened, "tile")}." + (missing > 0 ? $" {Count(missing, "tile")} not exported yet." : "");
            }
            catch (InvalidOperationException e) { _error = e.Message; }
            Sync();
        }

        private static string Name(Road road) => string.IsNullOrEmpty(road.Name) ? $"{KindName(road.Kind)} {road.ID}" : road.Name;

        private static string Name(RoadJunction junction) => string.IsNullOrEmpty(junction.Name) ? $"{junction.Kind} {junction.ID}" : junction.Name;

        // What a road or junction with this ID is called, or null when there is none.
        private string NameOf(int id) => _document.Find(id) is { } road ? Name(road) : _document.FindJunction(id) is { } junction ? Name(junction) : null;

        private static string Count(int count, string what) => $"{count:N0} {what}{(count == 1 ? "" : "s")}";

        private static string KindName(RoadKind kind) => kind switch
        {
            RoadKind.DirtPath => "Dirt path",
            RoadKind.AncientRoad => "Ancient road",
            RoadKind.RuralRoad => "Rural road",
            _ => "Maintained road"
        };

        private static Color Colour(RoadKind kind) => kind switch
        {
            RoadKind.DirtPath => new Color(0.8f, 0.55f, 0.3f, 1f),
            RoadKind.AncientRoad => new Color(0.7f, 0.65f, 0.9f, 1f),
            RoadKind.RuralRoad => new Color(0.95f, 0.8f, 0.35f, 1f),
            _ => new Color(0.75f, 0.85f, 0.9f, 1f)
        };
    }
}
