using System;
using System.Collections.Generic;
using System.IO;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TerrainTools;

namespace Game.Editor.WorldEditorV2.UI
{
    /// <summary>Creates and edits lakes, rivers and marshes in the Scene view. Edits the saved lakes file only; touches no scene.</summary>
    internal sealed class WaterEditorWindow : EditorWindow
    {
        private const float HANDLE_SIZE = 0.07f;
        private const float START_HALF_SIZE = 32f;
        private const float MARSH_REACH = 80f;       // metres a new marsh spreads to at most
        private const float DRAPE_STEP = 6f;         // metres between the points of a line laid over the ground
        private const float DRAPE_LIFT = 0.4f;
        private static readonly Color OutlineColour = new(0.25f, 0.8f, 1f, 1f);
        private static readonly Color DimColour = new(0.25f, 0.8f, 1f, 0.45f);
        private static readonly Color MarshColour = new(0.75f, 0.85f, 0.2f, 1f);
        private static readonly Color DimMarshColour = new(0.75f, 0.85f, 0.2f, 0.5f);
        private static readonly Color WaterfallColour = new(1f, 0.35f, 0.9f, 1f);

        private WaterDocument _document;
        private int _savedVersion;
        private int _selected;   // ID of the selected body, 0 = none
        private bool _onTiles;   // the exported tiles hold water
        private WaterDocument _applied;   // the bodies they hold, null when none or unreadable
        private AzgaarEnvironmentalFields _wind;   // the World Editor's saved wind, or null and why
        private string _windProblem;
        private string _landProblem;   // what of the biomes and the geology rivers do without, or null
        private WaterPlaceholder _placeholder;
        [SerializeField] private bool _showPlaceholder = true;
        private WaterGround _ground;   // what rivers find their way over; null until needed, or when nothing is exported
        private DateTime _groundStamp;
        private bool _solve;           // a river, or something rivers depend on, has changed since their courses were worked out
        private bool _placing;         // clicks in the Scene view add nodes to the end of the selected river
        private Dictionary<int, List<string>> _problems = new();   // by river ID
        [SerializeField] private bool _showClimates;
        private readonly Dictionary<int, RiverPreview> _previews = new();
        private string _error, _status;
        private Vector2 _scroll;

        private bool Dirty => _document != null && _document.Version != _savedVersion;

        [MenuItem("Tools/Water Editor")]
        private static void OpenWindow() => GetWindow<WaterEditorWindow>("Water Editor");

        private void OnEnable()
        {
            saveChangesMessage = "The water bodies have unsaved changes. Save them?";
            SceneView.duringSceneGui += OnSceneGui;
            TerrainCallbacks.heightmapChanged += OnHeightsChanged;
            Undo.undoRedoPerformed += OnUndo;
            _placeholder = new WaterPlaceholder();
            Reload();
        }

        private void OnDisable()
        {
            SceneView.duringSceneGui -= OnSceneGui;
            TerrainCallbacks.heightmapChanged -= OnHeightsChanged;
            Undo.undoRedoPerformed -= OnUndo;
            _placeholder?.Dispose();
            _placeholder = null;
            SceneView.RepaintAll();
        }

        public override void SaveChanges()
        {
            Save();
            base.SaveChanges();
        }

        private void Reload()
        {
            _error = _status = null;
            try { _document = WaterStore.Open(); }
            catch (InvalidDataException e)
            {
                _document = null;
                _error = e.Message;
            }
            _savedVersion = _document?.Version ?? 0;
            _selected = _document != null && _document.Bodies.Count > 0 ? _document.Bodies[0].ID : 0;
            hasUnsavedChanges = false;
            _placing = false;
            _solve = true;
            RefreshOnTiles();
            SceneView.RepaintAll();
        }

        private void OnFocus() => RefreshOnTiles();   // an export, a manual delete or the World Editor may have changed it

        private void Save()
        {
            if (_document == null) return;
            try
            {
                WaterStore.Save(_document);
                _savedVersion = _document.Version;
                hasUnsavedChanges = false;
                _error = null;
                _status = "Saved.";
            }
            catch (Exception e) when (e is InvalidDataException || e is IOException)
            {
                _error = e.Message;
            }
        }

        private void Changed()
        {
            _document.Touch();
            hasUnsavedChanges = true;
            _solve = true;
            UpdatePlaceholder();
            Repaint();
            SceneView.RepaintAll();
        }

        // Works the rivers' courses out again once the mouse button is up: too slow to do for every step of a drag.
        private void Update()
        {
            if (!_solve || GUIUtility.hotControl != 0 || _document == null) return;
            _solve = false;
            _problems.Clear();
            if (!_document.Bodies.Exists(body => body.Kind != WaterKind.Lake)) return;
            _ground ??= WaterGround.Open();
            if (_ground != null)
            {
                RiverCourse.Link(_document);
                _problems = RiverCourse.SolveAll(_document, _ground.Height, _ground.Sea, _ground.Drainage, RiverWorld.Open(_document, _ground, out _landProblem));
            }
            UpdatePlaceholder();
            Repaint();
            SceneView.RepaintAll();
        }

        // While a brush stroke is still on the GPU the heights can't be read; the last call of a stroke has them.
        private void OnHeightsChanged(Terrain terrain, RectInt region, bool synched)
        {
            if (!synched) return;
            _ground?.Forget(terrain);
            _solve = true;
        }

        private void OnUndo()
        {
            foreach (var terrain in Terrain.activeTerrains) _ground?.Forget(terrain);
            _solve = true;
        }

        private void OnGUI()
        {
            if (_document == null)
            {
                EditorGUILayout.HelpBox(_error ?? "No water data loaded.", MessageType.Error);
                if (GUILayout.Button("Reload")) Reload();
                if (GUILayout.Button("Start empty (replaces the file on the next Save)"))
                {
                    _document = new WaterDocument();
                    _savedVersion = -1;
                    _error = null;
                    hasUnsavedChanges = true;
                    UpdatePlaceholder();
                }
                return;
            }

            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                using (new EditorGUI.DisabledScope(!Dirty))
                    if (GUILayout.Button("Save", EditorStyles.toolbarButton, GUILayout.Width(50))) Save();
                if (GUILayout.Button("Reload", EditorStyles.toolbarButton, GUILayout.Width(55))
                    && (!Dirty || EditorUtility.DisplayDialog("Water Editor", "Discard the unsaved changes?", "Discard", "Keep")))
                    Reload();
                GUILayout.FlexibleSpace();
                GUILayout.Label(Dirty ? "Unsaved" : "Saved", EditorStyles.miniLabel);
            }
            if (!string.IsNullOrEmpty(_error)) EditorGUILayout.HelpBox(_error, MessageType.Error);
            else if (!string.IsNullOrEmpty(_status)) EditorGUILayout.HelpBox(_status, MessageType.None);

            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("New lake at the Scene view centre")) NewLake();
                if (GUILayout.Button("New river")) NewRiver();
            }
            if (GUILayout.Button(new GUIContent("New marsh at the Scene view centre", "Spreads over the gentle ground around that place. Drag its outline afterwards."))) NewMarsh(SceneCentreOnTerrain(), $"Marsh {_document.NextID}");
            EditorGUI.BeginChangeCheck();
            _showPlaceholder = EditorGUILayout.Toggle(new GUIContent("Placeholder surface", "Shows water that is not on the tiles yet, or has changed since, as a blank surface. The orange lines are where it meets the ground: for a lake on the open tiles, for a river once its bed is cut."), _showPlaceholder);
            if (EditorGUI.EndChangeCheck())
            {
                UpdatePlaceholder();
                SceneView.RepaintAll();
            }
            EditorGUILayout.LabelField("Exported tiles", _onTiles ? "Water is on" : "No water on them");
            using (new EditorGUI.DisabledScope(Dirty || _document.Bodies.Count == 0 && !_onTiles))
                if (GUILayout.Button(Dirty ? "Apply water to exported tiles (Save first)" : "Apply water to exported tiles")) RunOnTiles(false);
            using (new EditorGUI.DisabledScope(!_onTiles))
                if (GUILayout.Button(new GUIContent("Remove water from tiles", "Takes the water and its erosion off every tile. The ground goes back to your terrain edits. The lakes and rivers stay in this window, so you can apply them again."))) RunOnTiles(true);
            EditorGUILayout.HelpBox("Order: export from the World Editor, edit the terrain, then apply water. To edit the terrain again, remove the water first.", MessageType.None);

            if (_document.Bodies.Exists(body => body.Kind != WaterKind.Lake)) DrawLand();

            _scroll = EditorGUILayout.BeginScrollView(_scroll, GUILayout.MaxHeight(180));
            foreach (var body in _document.Bodies)
                if (GUILayout.Toggle(body.ID == _selected, $"{(body.Name.Length > 0 ? body.Name : "(unnamed)")}   {(body.Kind == WaterKind.River ? "river" : body.Kind == WaterKind.Marsh ? "marsh" : $"y {body.Level:0.##}")}{(_problems.TryGetValue(body.ID, out var problems) && problems.Count > 0 ? "   (!)" : "")}", EditorStyles.miniButton) && body.ID != _selected)
                {
                    Select(body.ID);
                    SceneView.RepaintAll();
                }
            EditorGUILayout.EndScrollView();

            var selected = _document.Find(_selected);
            if (selected != null && selected.Kind == WaterKind.River) DrawRiver(selected);
            else if (selected != null && selected.Kind == WaterKind.Marsh) DrawMarsh(selected);
            else if (selected != null) DrawSelected(selected);
            else EditorGUILayout.HelpBox("Nothing selected. Create a lake, river or marsh, or pick one from the list or click its dot in the Scene view.", MessageType.Info);
        }

        // Shapes, builds and paints every tile water touches, from the saved bodies, or takes all of that off again. Tile scenes
        // are opened, changed, saved and closed in turn.
        private void RunOnTiles(bool remove)
        {
            _error = _status = null;
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            try
            {
                var report = remove ? TerrainTileWaterApply.Remove() : TerrainTileWaterApply.Run(_document);
                _status = (remove ? $"Water removed; put the ground back on {report.Shaped:N0} tiles." : $"Water on {report.Built:N0} tiles; shaped and painted the shore on {report.Shaped:N0}.")
                    + (report.PaintSkipped ? "\nNothing was painted: TerrainTileAutoPaint.compute was not found." : "")
                    + (report.Notes.Count > 0 ? "\n" + string.Join("\n", report.Notes) : "");
            }
            catch (Exception e) when (e is InvalidOperationException || e is InvalidDataException || e is IOException) { _error = e.Message; }
            RefreshOnTiles();
            SceneView.RepaintAll();
        }

        private void RefreshOnTiles()
        {
            try
            {
                _applied = TerrainTileWaterApply.Applied();
                _onTiles = _applied != null;
            }
            catch (InvalidDataException e)
            {
                _applied = null;
                _onTiles = true;
                _error = e.Message;
            }
            _wind = WaterWind.Open(out _windProblem);
            var stamp = File.GetLastWriteTimeUtc(TerrainChunkExport.MANIFEST_PATH);
            if (stamp != _groundStamp)
            {
                // The tiles have been exported again.
                _ground = null;
                _groundStamp = stamp;
                _solve = true;
            }
            UpdatePlaceholder();
        }

        private static string CompassText(double bearing)
        {
            var names = new[] { "north", "north-east", "east", "south-east", "south", "south-west", "west", "north-west" };
            return $"{bearing:0}° ({names[(int)Math.Round(bearing / 45d) % 8]})";
        }

        private void UpdatePlaceholder() => _placeholder?.Show(_showPlaceholder ? _document : null, _applied, _ground);

        private void NewLake()
        {
            var spot = SceneCentreOnTerrain();
            var body = _document.AddLake($"Lake {_document.NextID}", new Vector2(spot.x, spot.z), Mathf.Round(spot.y * 100f) / 100f, START_HALF_SIZE);
            if (body == null)
            {
                _error = $"A world holds at most {WaterDocument.MAX_BODIES} water bodies.";
                return;
            }
            Select(body.ID);
            Changed();
        }

        private void NewMarsh(Vector3 spot, string name)
        {
            _ground ??= WaterGround.Open();
            if (_ground == null || !_ground.Height(spot.x, spot.z, out _))
            {
                _error = "There is no exported tile there, so a marsh has no ground to spread over.";
                return;
            }
            var body = _document.AddMarsh(WaterDocument.CleanName(name), MarshBed.Spread(new Vector2(spot.x, spot.z), MARSH_REACH, _ground.Height));
            if (body == null)
            {
                _error = $"A world holds at most {WaterDocument.MAX_BODIES} water bodies.";
                return;
            }
            Select(body.ID);
            Changed();
        }

        private void NewRiver()
        {
            var body = _document.AddRiver($"River {_document.NextID}");
            if (body == null)
            {
                _error = $"A world holds at most {WaterDocument.MAX_BODIES} water bodies.";
                return;
            }
            Select(body.ID);
            Changed();
            StartPlacing();
        }

        private void StartPlacing()
        {
            _placing = true;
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
                Changed();
            }
            Repaint();
            SceneView.RepaintAll();
        }

        private void Select(int id)
        {
            if (id != _selected) StopPlacing();
            _selected = id;
        }

        /// <summary>The terrain point under the Scene view centre; the pivot when no terrain collider is there (tiles not open).</summary>
        private static Vector3 SceneCentreOnTerrain()
        {
            var view = SceneView.lastActiveSceneView;
            if (view == null) return Vector3.zero;
            var eye = view.camera.transform;
            return Physics.Raycast(eye.position, eye.forward, out var hit, 20000f) ? hit.point : view.pivot;
        }

        // What the land does to every river: the time of year, and the water in each biome.
        private void DrawLand()
        {
            EditorGUI.BeginChangeCheck();
            var stage = EditorGUILayout.Slider(new GUIContent("Time of year", "0 is the driest, 1 is when rivers flood. A river in a biome with strong seasons shrinks between bare gravel banks as this goes down. Apply water afterwards."), _document.Stage, 0f, 1f);
            if (EditorGUI.EndChangeCheck())
            {
                _document.Stage = stage;
                Changed();
            }
            if (_landProblem != null) EditorGUILayout.HelpBox(_landProblem, MessageType.Info);
            if (_document.Climates.Count == 0) return;
            _showClimates = EditorGUILayout.Foldout(_showClimates, new GUIContent("River water by biome", "Water: how much a river carries over a year; 1 is a temperate forest. Seasons: 0 is even all year, 1 is dry between floods."), true);
            if (!_showClimates) return;
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label("Biome", EditorStyles.miniLabel, GUILayout.Width(150));
                GUILayout.Label("Water", EditorStyles.miniLabel);
                GUILayout.Label("Seasons", EditorStyles.miniLabel);
            }
            foreach (var climate in _document.Climates)
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label(climate.Name, GUILayout.Width(150));
                    EditorGUI.BeginChangeCheck();
                    var flow = EditorGUILayout.Slider(climate.Flow, 0f, RiverClimate.MAX_FLOW);
                    var season = EditorGUILayout.Slider(climate.Season, 0f, 1f);
                    if (!EditorGUI.EndChangeCheck()) continue;
                    climate.Flow = flow;
                    climate.Season = season;
                    Changed();
                }
            if (GUILayout.Button("Put these back to their defaults"))
            {
                for (var i = 0; i < _document.Climates.Count; i++)
                    _document.Climates[i] = RiverWorld.Default(_document.Climates[i].BiomeID, _document.Climates[i].Name);
                Changed();
            }
        }

        private void DrawRiver(WaterBody river)
        {
            EditorGUILayout.Space();
            EditorGUI.BeginChangeCheck();
            var name = EditorGUILayout.TextField("Name", river.Name);
            if (EditorGUI.EndChangeCheck())
            {
                river.Name = WaterDocument.CleanName(name);
                Changed();
            }
            if (_ground == null && !_solve) EditorGUILayout.HelpBox("No tiles are exported, so there is no ground for the river to follow. Export the terrain from the World Editor first.", MessageType.Warning);
            string Water(int id) => RiverCourse.Name(_document.Find(id));
            EditorGUILayout.LabelField("Starts", river.FromID != 0 ? $"In {Water(river.FromID)}" : "On land");
            var sea = _ground?.Sea ?? float.NaN;
            var reachesSea = river.IntoID == 0 && river.Course.Count > 1 && river.Course[^1].Level <= sea + 0.01f;
            EditorGUILayout.LabelField("Ends", river.IntoID != 0 ? $"In {Water(river.IntoID)}" : reachesSea ? "In the sea" : "On land");
            if (_previews.TryGetValue(river.ID, out var preview) && preview.Shows(river)) EditorGUILayout.LabelField("Course", preview.Summary, EditorStyles.wordWrappedLabel);
            if (_problems.TryGetValue(river.ID, out var problems))
                foreach (var problem in problems) EditorGUILayout.HelpBox(problem, MessageType.Warning);
            if (_ground != null && float.IsNaN(sea) && river.IntoID == 0)
                EditorGUILayout.HelpBox("The exported tiles don't record the sea level yet, so this river can't tell where the sea is. Export any tile once more from the World Editor.", MessageType.Info);

            EditorGUILayout.Space();
            EditorGUI.BeginChangeCheck();
            var water = EditorGUILayout.Slider(new GUIContent("Water", "1 is what the biome, the altitude and the land upstream give this river. Its width and depth follow from that. Only change it for a river you want bigger or smaller than it should be."), river.Water, WaterBody.MIN_WATER, WaterBody.MAX_WATER);
            var boulders = EditorGUILayout.Slider(new GUIContent("Boulders", "1 is as many as the slope and the rock call for. 0 is none."), river.Boulders, 0f, WaterBody.MAX_BOULDERS);
            var meander = EditorGUILayout.Slider(new GUIContent("Bends", "How far the river swings from side to side. It only does on gentle ground: steep water runs straighter."), river.Meander, 0f, 1f);
            var plain = EditorGUILayout.Slider(new GUIContent("Flood plain", "Flat ground laid on each side of the water where the valley is gentle. 1 is what the river's size and the rock call for: wider in soft rock, narrower in hard. 0 is none."), river.Plain, 0f, WaterBody.MAX_PLAIN);
            var cutBack = EditorGUILayout.Slider(new GUIContent("Cut back", "How far waterfalls have worn their way upstream, leaving a gorge with calm water below them. 1 is what the river's size and the rock call for: further for big rivers and soft rock. Higher values join short waterfalls into fewer, taller ones. 0 leaves every fall where the ground drops."), river.CutBack, 0f, WaterBody.MAX_CUT_BACK);
            if (EditorGUI.EndChangeCheck())
            {
                river.CutBack = cutBack;
                river.Water = water;
                river.Boulders = boulders;
                river.Meander = meander;
                river.Plain = plain;
                Changed();
            }
            DrawErosion(river);

            var tiles = new HashSet<Vector2Int>();
            if (river.Course.Count > 1) river.AddChunks(tiles, 0f);
            var exported = 0;
            foreach (var tile in tiles)
                if (File.Exists(TerrainChunkExport.ScenePath(tile.x, tile.y))) exported++;
            EditorGUILayout.LabelField("Tiles", $"{tiles.Count:N0} crossed, {tiles.Count - exported:N0} not exported");
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(_placing ? "Stop adding nodes" : "Add nodes at the end"))
                {
                    if (_placing) StopPlacing(); else StartPlacing();
                    GUIUtility.ExitGUI();
                }
                using (new EditorGUI.DisabledScope(_placing || river.Nodes.Count < RiverCourse.MIN_NODES))
                    if (GUILayout.Button(new GUIContent("Reverse", "Makes the river run the other way.")))
                    {
                        river.Nodes.Reverse();
                        Changed();
                    }
            }
            using (new EditorGUI.DisabledScope(_placing || river.FromID != 0 || river.Nodes.Count < RiverCourse.MIN_NODES))
                if (GUILayout.Button(new GUIContent("Make a marsh at its start", "Lays a marsh over the gentle ground around the first node, for the river to gather in.")))
                {
                    var start = river.Nodes[0].Position;
                    NewMarsh(new Vector3(start.x, 0f, start.y), $"{river.Name} source");
                    GUIUtility.ExitGUI();
                }
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(river.Nodes.Count == 0))
                    if (GUILayout.Button("Frame")) Frame(river);
                using (new EditorGUI.DisabledScope(tiles.Count == 0))
                    if (GUILayout.Button("Open tiles")) OpenTiles(tiles);
                if (GUILayout.Button("Delete river") && EditorUtility.DisplayDialog("Delete river", $"Delete \"{river.Name}\"?", "Delete", "Cancel")) Delete(river);
            }
            EditorGUILayout.HelpBox(_placing
                ? "Scene view: click the terrain to add nodes, from the high end of the river to the low end. Press Enter or Escape to finish."
                : "Scene view: drag a white cube to move a node over the terrain. Click a blue dot to add a node there. Ctrl-click a node (it turns red) to delete it. "
                    + "Shift-click a node (it turns pink) to gather the drops below it into one waterfall there; again to undo that. "
                    + "Put the first node in a lake or marsh to flow out of it. Put the last in a lake, on another river or in the sea to flow into it.", MessageType.None);
        }

        private void Delete(WaterBody body)
        {
            _placing = false;
            _document.Remove(body.ID);
            Select(_document.Bodies.Count > 0 ? _document.Bodies[0].ID : 0);
            Changed();
            GUIUtility.ExitGUI();
        }

        private void DrawMarsh(WaterBody marsh)
        {
            EditorGUILayout.Space();
            EditorGUI.BeginChangeCheck();
            var name = EditorGUILayout.TextField("Name", marsh.Name);
            var pools = EditorGUILayout.Slider(new GUIContent("Pools", "How much of it is open water. 1 is what the biome calls for. 0 is wet ground without pools. Pools only form where the ground is gentler than about 1 in 15."), marsh.Pools, 0f, WaterBody.MAX_POOLS);
            if (EditorGUI.EndChangeCheck())
            {
                marsh.Name = WaterDocument.CleanName(name);
                marsh.Pools = pools;
                Changed();
            }
            if (_ground == null && !_solve) EditorGUILayout.HelpBox("No tiles are exported, so there is no ground to lay the marsh on. Export the terrain from the World Editor first.", MessageType.Warning);
            if (!WaterGeometry.IsSimple(marsh.Outline))
                EditorGUILayout.HelpBox("The outline crosses itself or has repeated points. It is drawn red and will not be built.", MessageType.Warning);
            var tiles = new HashSet<Vector2Int>();
            marsh.AddChunks(tiles, 0f);
            EditorGUILayout.LabelField("Tiles", $"{tiles.Count:N0} touched");
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Frame")) Frame(marsh);
                if (GUILayout.Button("Open tiles")) OpenTiles(tiles);
                if (GUILayout.Button("Delete marsh") && EditorUtility.DisplayDialog("Delete marsh", $"Delete \"{marsh.Name}\"?", "Delete", "Cancel")) Delete(marsh);
            }
            EditorGUILayout.HelpBox("Scene view: drag a white cube to move a corner. Click a dot on an edge to add one. Ctrl-click a corner (it turns red) to delete it. "
                + "Drag the yellow cube to move the marsh. Its pools show once you save and apply water. A river whose first node is inside begins there.", MessageType.None);
        }

        private void DrawSelected(WaterBody body)
        {
            EditorGUILayout.Space();
            EditorGUI.BeginChangeCheck();
            var name = EditorGUILayout.TextField("Name", body.Name);
            var level = EditorGUILayout.FloatField("Level (world Y)", body.Level);
            if (EditorGUI.EndChangeCheck())
            {
                body.Name = WaterDocument.CleanName(name);
                body.Level = level;
                Changed();
            }
            var centre = body.Centre();
            EditorGUI.BeginChangeCheck();
            var x = EditorGUILayout.FloatField("Position X", centre.x);
            var z = EditorGUILayout.FloatField("Position Z", centre.y);
            if (EditorGUI.EndChangeCheck())
            {
                var delta = new Vector2(x - centre.x, z - centre.y);
                for (var i = 0; i < body.Outline.Count; i++) body.Outline[i] += delta;
                Changed();
            }
            EditorGUILayout.LabelField("Vertices", body.Outline.Count.ToString());
            EditorGUILayout.LabelField(new GUIContent("Wind", _windProblem ?? "The World Editor's prevailing wind at the lake's centre. The waves take it when you apply water."),
                new GUIContent(_wind != null ? $"Blows towards {CompassText(_wind.WindBearingAt(centre.y))}" : "None from the World Editor"));

            DrawErosion(body);
            if (!WaterGeometry.IsSimple(body.Outline))
                EditorGUILayout.HelpBox("The outline crosses itself or has repeated points. It is drawn red and will not be built.", MessageType.Warning);

            body.ChunkRange(out var x0, out var z0, out var x1, out var z1);
            var tiles = new HashSet<Vector2Int>();
            body.AddChunks(tiles, 0f);
            var open = 0;
            foreach (var tile in TerrainTileScenes.Loaded())
                if (tiles.Contains(new Vector2Int(tile.X, tile.Y))) open++;
            EditorGUILayout.LabelField("Tiles", $"{tiles.Count:N0} touched (World_{x0}_{z0} to World_{x1}_{z1}), {open:N0} open");

            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Frame")) Frame(body);
                if (GUILayout.Button("Open tiles")) OpenTiles(tiles);
                if (GUILayout.Button("Delete lake") && EditorUtility.DisplayDialog("Delete lake", $"Delete \"{body.Name}\"?", "Delete", "Cancel")) Delete(body);
            }
            EditorGUILayout.HelpBox("Scene view: drag a white cube to move a vertex in X/Z. Click a blue dot on an edge to add a vertex. "
                + "Ctrl-click a vertex (it turns red) to delete it. Drag the yellow cube to move the lake in X/Z, the arrow to move it in Y.", MessageType.None);
        }

        private void DrawErosion(WaterBody body)
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Shore erosion", EditorStyles.boldLabel);
            EditorGUI.BeginChangeCheck();
            var erosionHeight = EditorGUILayout.Slider(new GUIContent("Height (m)", "How far above the water the bank is cut, and how far below it the shallow shelf reaches."),
                body.ErosionHeight, 0f, WaterBody.MAX_EROSION_HEIGHT);
            var erosionRange = EditorGUILayout.Slider(new GUIContent("Range (m)", "How far from the waterline the ground is shaped, on land and under water."),
                body.ErosionRange, 0f, WaterBody.MAX_EROSION_RANGE);
            if (EditorGUI.EndChangeCheck())
            {
                body.ErosionHeight = erosionHeight;
                body.ErosionRange = erosionRange;
                Changed();
            }
            EditorGUILayout.HelpBox("Shaping stops at whichever comes first. Set either to 0 to keep the ground as it is and only paint the shore. "
                + "Save, then Apply: applying again starts from the ground as it was before water, so it never erodes twice.", MessageType.None);
        }

        private void OpenTiles(HashSet<Vector2Int> tiles)
        {
            _error = null;
            try
            {
                int opened = 0, missing = 0;
                foreach (var tile in tiles)
                {
                    opened += TerrainTileScenes.Load(tile.x, tile.y, 1, 1, out var absent);
                    missing += absent;
                }
                _status = $"Opened {opened:N0} tile scenes; {missing:N0} of the touched tiles have no exported scene.";
            }
            catch (InvalidOperationException e) { _error = e.Message; }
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

        private void OnSceneGui(SceneView view)
        {
            if (_document == null) return;
            var previousTest = Handles.zTest;
            if (Event.current.type == EventType.Repaint) _placeholder?.DrawLines();
            Handles.zTest = CompareFunction.Always;
            foreach (var body in _document.Bodies)
                if (body.Kind == WaterKind.River) DrawRiverLines(body, body.ID == _selected);
                else DrawBody(body, body.ID == _selected);
            var selected = _document.Find(_selected);
            if (selected != null && selected.Kind == WaterKind.River) EditRiver(selected, view);
            else if (selected != null) EditBody(selected);
            Handles.zTest = previousTest;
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
            Handles.color = !simple ? Color.red : marsh ? selected ? MarshColour : DimMarshColour : selected ? OutlineColour : DimColour;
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
                    Repaint();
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
            if (!_previews.TryGetValue(river.ID, out var preview) || !preview.Shows(river))
            {
                _previews[river.ID] = preview = new RiverPreview(river, _ground);
                Repaint();
            }
            if (Event.current.type == EventType.Repaint) preview.Draw(selected);
            var middle = river.Course[river.Course.Count / 2];
            var place = RiverPreview.On(_ground, middle.Position, middle.Level);
            Handles.color = selected ? OutlineColour : DimColour;
            Handles.Label(place + Vector3.up * HandleUtility.GetHandleSize(place) * 0.3f, river.Name);
            if (selected || _placing) return;
            var size = HandleUtility.GetHandleSize(place) * HANDLE_SIZE;
            if (!Handles.Button(place, Quaternion.identity, size, size * 1.5f, Handles.SphereHandleCap)) return;
            Select(river.ID);
            Repaint();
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
            Handles.color = DimColour;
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
                        nodes.RemoveAt(i);
                        Changed();
                        return;
                    }
                    continue;
                }
                // A waterfall needs river above and below it.
                if (now.shift && i > 0 && i < places.Length - 1)
                {
                    Handles.color = WaterfallColour;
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
                Handles.color = !exported ? Color.red : waterfall ? WaterfallColour : Color.white;
                Handles.Label(places[i] + eye.up * size * 3f, i == 0 ? "1 (start)" : i == places.Length - 1 ? $"{i + 1} (end)" : waterfall ? $"{i + 1} (waterfall)" : $"{i + 1}");
                EditorGUI.BeginChangeCheck();
                Handles.Slider2D(places[i], eye.forward, eye.right, eye.up, size * 1.4f, Handles.CubeHandleCap, Vector2.zero);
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
                Handles.color = OutlineColour;
                if (!Handles.Button(middle, Quaternion.identity, size * 0.6f, size * 0.9f, Handles.SphereHandleCap)) continue;
                nodes.Insert(i + 1, new RiverNode { Position = point.Position });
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
            _ground ??= WaterGround.Open();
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
                    Handles.color = OutlineColour;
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
