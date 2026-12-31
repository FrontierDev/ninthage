using System;
using System.Collections.Generic;
using System.IO;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.Editor.WorldEditorV2.UI
{
    /// <summary>
    /// The Local Terrain Editor's water tab: lakes, rivers and marshes. Editing changes the saved water only; Apply puts
    /// the water on the exported tiles and Remove takes it off again.
    /// </summary>
    internal sealed partial class WaterTool : LocalTerrainTool
    {
        private const float START_HALF_SIZE = 32f;
        private const float MARSH_REACH = 80f;       // metres a new marsh spreads to at most
        private const float NEAR = 1500f;            // metres from the Scene view within which water is listed, worked out and shown in full;
        private const float FAR = 8000f;             // up to here it is only a line
        private const float LOOK_STEP = 150f;        // metres the view moves before that is sorted out again
        private const int MAX_NOTES = 12;            // of the last run that are shown
        private const double SOLVE_DELAY = 0.2d;     // seconds without a change before the rivers' courses are worked out again
        private const string PLACEHOLDER_KEY = "NinthAge.LocalTerrainEditor.WaterPlaceholder";

        private WaterDocument _document;
        private int _savedVersion;
        private int _selected;   // ID of the selected body, LAND, or 0 for none
        private bool _onTiles;   // the exported tiles hold water
        private WaterDocument _applied;   // the bodies they hold, null when none or unreadable,
        private DateTime _appliedStamp;   // and when that was recorded
        private bool _applying;
        private AzgaarEnvironmentalFields _wind;   // the World Editor's saved wind, or null and why
        private string _windProblem;
        private string _landProblem;   // what of the biomes and the geology rivers do without, or null
        private WaterPlaceholder _placeholder;
        private bool _showPlaceholder;
        private WaterGround _ground;   // what rivers find their way over; null until needed, or when nothing is exported
        private DateTime _groundStamp;
        private bool _solve;           // some bodies are Stale and wait to be worked out
        private double _solveAt;
        private int _node;             // the node of the selected river that the panel shows
        private bool _placing;         // clicks in the Scene view add nodes to the end of the selected river
        private readonly Dictionary<int, RiverPreview> _previews = new();
        private List<WaterBody> _near = new();   // what is within NEAR of the view, and the selection
        private List<(Color Colour, Vector3[] Line)> _far = new();   // what is within FAR
        private readonly Dictionary<int, float> _distances = new();   // metres from the view, by body ID
        private Vector2 _pivot, _eye;   // where the view was when that was sorted out
        private bool _look;             // it has to be sorted out again
        private string _error, _status;

        internal override string Title => "Water";
        internal override bool Dirty => _document != null && _document.Version != _savedVersion;

        internal override void Enable()
        {
            _showPlaceholder = EditorPrefs.GetBool(PLACEHOLDER_KEY, true);
            TerrainCallbacks.heightmapChanged += OnHeightsChanged;
            Undo.undoRedoPerformed += OnUndo;
            _placeholder = new WaterPlaceholder();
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
            try { _document = WaterStore.Open(); }
            catch (InvalidDataException e)
            {
                _document = null;
                _error = e.Message;
            }
            _savedVersion = _document?.Version ?? 0;
            if (_document != null && _document.Build != TerrainTileWaterApply.BUILD)
            {
                // From before a change to how rivers are worked out.
                foreach (var body in _document.Bodies) body.Stale = true;
                _document.Build = TerrainTileWaterApply.BUILD;
            }
            _appliedStamp = default;
            _selected = 0;
            _node = 0;
            _placing = false;
            _look = true;
            SolveSoon();
            RefreshOnTiles();
            Sync();
            SceneView.RepaintAll();
        }

        // Instead of a file that can't be read.
        private void StartEmpty()
        {
            _document = new WaterDocument { Build = TerrainTileWaterApply.BUILD };
            _savedVersion = -1;
            _error = null;
            _look = true;
            UpdatePlaceholder();
            Sync();
        }

        // An export, a manual delete or the World Editor may have changed what is on the tiles.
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
                WaterStore.Save(_document);
                _savedVersion = _document.Version;
                _error = null;
                _status = null;
                Sync();
                return true;
            }
            catch (Exception e) when (e is InvalidDataException || e is IOException)
            {
                Fail(e.Message);
                return false;
            }
        }

        // After a change to the selection.
        private void Changed()
        {
            if (_document.Find(_selected) is { } body) body.Stale = true;
            else if (_selected == LAND)
                foreach (var other in _document.Bodies) other.Stale |= other.Kind != WaterKind.Lake;
            Touched();
        }

        private void Touched()
        {
            _document.Touch();
            _error = _status = null;
            SolveSoon();
            UpdatePlaceholder();
            Sync();
            SceneView.RepaintAll();
        }

        private void SolveSoon()
        {
            _solve = true;
            _solveAt = EditorApplication.timeSinceStartup + SOLVE_DELAY;
        }

        // Finds what is near the Scene view. The rest of the world is left alone: it can hold thousands of bodies.
        private void LookAround()
        {
            _look = false;
            if (Moved(out var pivot, out var eye)) (_pivot, _eye) = (pivot, eye);
            _near = new List<WaterBody>();
            _far = new List<(Color, Vector3[])>();
            _distances.Clear();
            foreach (var body in _document.Bodies)
            {
                var distance = 0f;
                if (body.Kind != WaterKind.River || body.Nodes.Count > 0)
                {
                    var bounds = body.Bounds();
                    distance = Mathf.Min(Distance(bounds, _pivot), Distance(bounds, _eye));
                }
                _distances[body.ID] = distance;
                if (distance < NEAR || body.ID == _selected) _near.Add(body);
                else if (distance < FAR && FarLine(body) is { } line) _far.Add((body.Kind == WaterKind.River ? DIM_COLOUR : Colour(body.Kind), line));
            }
            foreach (var id in new List<int>(_previews.Keys))
                if (!_near.Exists(body => body.ID == id)) _previews.Remove(id);
            if (_near.Exists(body => body.Stale)) SolveSoon();
            _relist = true;
        }

        private bool Moved(out Vector2 pivot, out Vector2 eye)
        {
            (pivot, eye) = (_pivot, _eye);
            var view = SceneView.lastActiveSceneView;
            if (view == null || view.camera == null) return false;
            var camera = view.camera.transform.position;
            pivot = new Vector2(view.pivot.x, view.pivot.z);
            eye = new Vector2(camera.x, camera.z);
            return Vector2.Distance(pivot, _pivot) > LOOK_STEP || Vector2.Distance(eye, _eye) > LOOK_STEP;
        }

        private static float Distance(Rect bounds, Vector2 place)
            => Vector2.Distance(place, new Vector2(Mathf.Clamp(place.x, bounds.xMin, bounds.xMax), Mathf.Clamp(place.y, bounds.yMin, bounds.yMax)));

        // Works out what is Stale near the view once a drag has ended or a slider rests: too slow to do for every step of it.
        // The rest waits until the view comes near, or until it is applied.
        internal override void Update()
        {
            if (_document != null && GUIUtility.hotControl == 0 && (_look || Moved(out _, out _)))
            {
                LookAround();
                UpdatePlaceholder();
                Sync();
                SceneView.RepaintAll();
            }
            if (!_solve || GUIUtility.hotControl != 0 || EditorApplication.timeSinceStartup < _solveAt || _document == null) return;
            _solve = false;
            _ground ??= WaterGround.Open(true);
            var stale = _near.FindAll(body => body.Stale);
            if (_ground != null && stale.Count > 0)
            {
                RiverCourse.Settle(_document, stale, _ground.Height, _ground.Sea, _ground.Drainage, RiverWorld.Open(_document, _ground, out _landProblem));
                _look = true;
            }
            UpdatePlaceholder();
            Sync();
            SceneView.RepaintAll();
        }

        // While a brush stroke is still on the GPU the heights can't be read; the last call of a stroke has them.
        private void OnHeightsChanged(Terrain terrain, RectInt region, bool synched)
        {
            // Roads that are being laid on the tiles change the ground too, but rivers take no notice of roads.
            if (synched && !_applying && !TerrainTileRoadApply.Laying) GroundChanged(terrain);
        }

        private void OnUndo()
        {
            foreach (var terrain in Terrain.activeTerrains) GroundChanged(terrain);
        }

        // The rivers and marshes on this tile may run and lie differently now.
        private void GroundChanged(Terrain terrain)
        {
            if (_document == null || terrain.name != TerrainChunkExport.TERRAIN_OBJECT_NAME) return;
            _ground?.Forget(terrain);
            const float C = TerrainChunkExport.CHUNK_METRES;
            var corner = terrain.transform.position;
            MarkStale(new Rect(corner.x, corner.z, C, C));
        }

        private void MarkStale(Rect area)
        {
            foreach (var body in _document.Bodies)
                if (body.Kind != WaterKind.Lake && !body.Stale && body.Bounds().Overlaps(area)) body.Stale = true;
            SolveSoon();
        }

        // The lines and figures of a river's course as it is now, or null when it has none.
        private RiverPreview Preview(WaterBody river)
        {
            if (_ground == null || river.Course.Count < 2) return null;
            if (!_previews.TryGetValue(river.ID, out var preview) || !preview.Shows(river)) _previews[river.ID] = preview = new RiverPreview(river, _ground);
            return preview;
        }

        // Whether the tiles hold this body as it is set up now.
        private bool IsApplied(WaterBody body) => !body.Stale && _applied?.Find(body.ID) is { Stale: false } other && body.SameOnTiles(other);

        // Saves first: what is put on the tiles is always what is in the file.
        private void Apply(bool everything = false)
        {
            if (!Dirty || Save()) RunOnTiles(false, everything);
        }

        // Shapes, builds and paints the tiles that changes to the water reach, or all with `everything`, or takes all water off again.
        // Tile scenes are opened, changed, saved and closed in turn.
        private void RunOnTiles(bool remove, bool everything = false)
        {
            _error = _status = null;
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            _applying = true;
            try
            {
                var report = remove ? TerrainTileWaterApply.Remove() : TerrainTileWaterApply.Apply(_document, everything);
                _status = (report.Stopped ? "Stopped before all of it was done: the rest waits for the next time.\n" : "")
                    + (remove ? $"Water removed; put the ground back on {Count(report.Tiles, "tile")}."
                        : report.Tiles == 0 ? "The tiles already hold this water: nothing had to be built."
                        : $"Built {Count(report.Tiles, "tile")}: water on {report.Built:N0}, shore shaped and painted on {report.Shaped:N0}.")
                    + (report.PaintSkipped ? "\nNothing was painted: TerrainTileAutoPaint.compute was not found." : "")
                    + (report.Notes.Count > 0 ? "\n" + string.Join("\n", report.Notes.GetRange(0, Mathf.Min(report.Notes.Count, MAX_NOTES))) : "")
                    + (report.Notes.Count > MAX_NOTES ? $"\nAnd {report.Notes.Count - MAX_NOTES:N0} more." : "");
                // Applying may have worked out rivers that had not been since they changed.
                if (!remove) WaterStore.Save(_document);
                (_applied, _appliedStamp) = (report.Applied, WaterStore.Saved(WaterStore.APPLIED_FOLDER));
                _onTiles = _applied.Bodies.Count > 0 || _applied.Unfinished.Count > 0;
                _look = true;
                var plants = TerrainTilePlantApply.Refresh();   // the ground under the wilderness changed: rebuild what no longer matches
                if (plants != null) _status += "\n" + plants;
            }
            catch (Exception e) when (e is InvalidOperationException || e is InvalidDataException || e is IOException) { _error = e.Message; }
            finally { _applying = false; }
            RefreshOnTiles();
            Sync();
            SceneView.RepaintAll();
        }

        private void RefreshOnTiles()
        {
            var recorded = WaterStore.Saved(WaterStore.APPLIED_FOLDER);
            if (recorded != _appliedStamp)
            {
                _appliedStamp = recorded;
                try
                {
                    _applied = TerrainTileWaterApply.Applied();
                    _onTiles = _applied != null;
                    // An export or a terrain edit has changed the ground under these.
                    if (_applied != null && _document != null)
                        foreach (var body in _applied.Bodies)
                            if (body.Stale && _document.Find(body.ID) is { } here) here.Stale = _solve = true;
                }
                catch (InvalidDataException e)
                {
                    _applied = null;
                    _onTiles = true;
                    _error = e.Message;
                }
            }
            _wind = WaterWind.Open(out _windProblem);
            var stamp = File.GetLastWriteTimeUtc(TerrainChunkExport.MANIFEST_PATH);
            if (stamp != _groundStamp)
            {
                // The tiles have been exported again.
                _ground = null;
                _groundStamp = stamp;
                SolveSoon();
            }
            UpdatePlaceholder();
        }

        private static string CompassText(double bearing)
        {
            var names = new[] { "north", "north-east", "east", "south-east", "south", "south-west", "west", "north-west" };
            return $"{bearing:0}° ({names[(int)Math.Round(bearing / 45d) % 8]})";
        }

        private void UpdatePlaceholder()
        {
            if (_look && _document != null) LookAround();
            _placeholder?.Show(_showPlaceholder && _document != null ? _near : null, _applied, _ground);
        }

        private void Fail(string error)
        {
            _error = error;
            Sync();
        }

        private void NewLake()
        {
            var spot = SceneCentreOnTerrain();
            var body = _document.AddLake($"Lake {_document.NextID}", new Vector2(spot.x, spot.z), Mathf.Round(spot.y * 100f) / 100f, START_HALF_SIZE);
            Select(body.ID);
            Changed();
        }

        private void NewMarsh(Vector3 spot, string name)
        {
            _ground ??= WaterGround.Open(true);
            if (_ground == null || !_ground.Height(spot.x, spot.z, out _))
            {
                Fail("There is no exported tile there, so a marsh has no ground to spread over.");
                return;
            }
            var body = _document.AddMarsh(WaterDocument.CleanName(name), MarshBed.Spread(new Vector2(spot.x, spot.z), MARSH_REACH, _ground.Height));
            Select(body.ID);
            Changed();
        }

        private void NewRiver()
        {
            var body = _document.AddRiver($"River {_document.NextID}");
            Select(body.ID);
            Changed();
            StartPlacing();
        }

        private void StartPlacing()
        {
            _placing = true;
            Sync();
            if (SceneView.lastActiveSceneView != null) SceneView.lastActiveSceneView.Focus();
        }

        // A river needs two nodes: one that was never given them goes away again.
        private void StopPlacing()
        {
            if (!_placing) return;
            _placing = false;
            var river = _document?.Find(_selected);
            if (river != null && river.Kind == WaterKind.River && river.Nodes.Count < RiverCourse.MIN_NODES)
            {
                _document.Remove(river.ID);
                _selected = 0;
                _look = true;
                Touched();
            }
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

        private void Reverse(WaterBody river)
        {
            river.Nodes.Reverse();
            _node = river.Nodes.Count - 1 - _node;
            Changed();
        }

        private void Delete(WaterBody body)
        {
            if (!EditorUtility.DisplayDialog("Local Terrain Editor", $"Delete \"{RiverCourse.Name(body)}\"?", "Delete", "Cancel")) return;
            _placing = false;
            _document.Remove(body.ID);
            _selected = 0;
            _look = true;
            _node = 0;
            Touched();
        }

        private void DeleteNode(WaterBody river, int node)
        {
            river.Nodes.RemoveAt(node);
            if (_node >= node && _node > 0) _node--;
            Changed();
        }

        private void OpenTiles(WaterBody body)
        {
            _error = null;
            try
            {
                int opened = 0, missing = 0;
                foreach (var tile in Tiles(body))
                {
                    opened += TerrainTileScenes.Load(tile.x, tile.y, 1, 1, out var absent);
                    missing += absent;
                }
                _status = $"Opened {Count(opened, "tile")}." + (missing > 0 ? $" {Count(missing, "tile")} not exported yet." : "");
            }
            catch (InvalidOperationException e) { _error = e.Message; }
            Sync();
        }

        private static HashSet<Vector2Int> Tiles(WaterBody body)
        {
            var tiles = new HashSet<Vector2Int>();
            if (body.Kind != WaterKind.River || body.Course.Count > 1) body.AddChunks(tiles, 0f);
            return tiles;
        }

        private static string Count(int count, string what) => $"{count:N0} {what}{(count == 1 ? "" : "s")}";
    }
}
