using System;
using System.Collections.Generic;
using System.IO;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.Editor.WorldEditorV2.UI
{
    /// <summary>
    /// The Cave Studio: caves built node by node like rivers, from a mouth on the ground inwards. Nodes are placed, moved, inserted,
    /// removed and branched in the Scene view; each node's section (width, height, roundness, lean) shapes the passage round it,
    /// and a node can be made a chamber, a box resized by its faces. An automatic layout can be grown from the end of the way in
    /// placed by hand, as nodes that can then be edited. Each mouth can be left to choose, or made a hole or a walked-in mouth.
    /// Shows what breaks the camera's limits and what comes too near the ground, and bakes a cave into its scene with the walk
    /// from the land outside its mouths checked. Every change can be undone.
    /// </summary>
    internal sealed partial class CaveStudioWindow : EditorWindow
    {
        private const string TITLE = "Cave Studio";
        private const float DESCENT = 15f;   // degrees a new node goes down from the one it is built on from, at first

        private CaveStudioState _state;
        private bool _placing;
        private bool _adding;
        private float _descent = DESCENT;
        private CaveStyle _style = CaveStyle.Network;
        private int _layoutSeed = 1;
        private CaveBake.Report _report;
        private List<string> _notes = new();   // what the last build found near the ground
        private string _loadError;

        private VisualElement _caveList, _cavePanel, _buildPanel, _nodePanel, _sectionFields, _chamberFields, _mouthFields, _waterPanel, _streamEnds, _problems, _reportPanel;
        private Label _placeHint, _addHint, _noNode;
        private Button _addButton;
        private readonly List<Action> _syncs = new();

        // The window's pages, one tab each, in the order a cave is made: pick or start it, shape it, fine-tune a node, water, bake.
        private enum Page { Cave, Shape, Node, Water, Bake }
        private Page _page = Page.Cave;
        private readonly List<(Page Page, Button Tab, VisualElement Body)> _pages = new();
        private readonly List<Label> _needCave = new();

        private Cave Open => _state != null && _state.Cave >= 0 && _state.Cave < _state.Document.Caves.Count ? _state.Document.Caves[_state.Cave] : null;
        private CaveNode SelectedNode => Open != null && _state.Node >= 0 && _state.Node < Open.Nodes.Count ? Open.Nodes[_state.Node] : null;

        [MenuItem("Tools/Cave Studio")]
        private static void OpenWindow() => GetWindow<CaveStudioWindow>(TITLE);

        private void OnEnable()
        {
            minSize = new Vector2(340f, 420f);
            saveChangesMessage = "The Cave Studio has unsaved changes. Save them?";
            _state = CreateInstance<CaveStudioState>();
            _state.hideFlags = HideFlags.HideAndDontSave;
            Load();
            SceneView.duringSceneGui += OnSceneGui;
            Undo.undoRedoPerformed += OnUndo;
            EditorApplication.update += UpdatePreview;
        }

        private void OnDisable()
        {
            SceneView.duringSceneGui -= OnSceneGui;
            Undo.undoRedoPerformed -= OnUndo;
            EditorApplication.update -= UpdatePreview;
            Undo.ClearUndo(_state);
            DestroyImmediate(_state);
            ClearPreview();
            SceneView.RepaintAll();
        }

        public override void SaveChanges()
        {
            Save();
            base.SaveChanges();
        }

        private void Load()
        {
            try
            {
                _state.Document = CaveStore.Open();
                _loadError = null;
            }
            catch (InvalidDataException exception)
            {
                _state.Document = new CaveDocument();
                _loadError = exception.Message;
            }
            _state.Cave = _state.Document.Caves.Count > 0 ? 0 : -1;
            _state.Node = -1;
            hasUnsavedChanges = false;
            _report = null;
            Rebuild();
            PreviewChanged();
        }

        private void Save()
        {
            CaveStore.Save(_state.Document);
            hasUnsavedChanges = false;
            Refresh();
        }

        private void OnUndo()
        {
            hasUnsavedChanges = true;
            Rebuild();
            PreviewChanged();
            Refresh();
        }

        // Call before any change, so it can be undone.
        private void Record(string what)
        {
            Undo.RecordObject(_state, what);
            hasUnsavedChanges = true;
        }

        // Call after any change to the open cave's nodes: builds its chambers, passages and mouths from them again.
        private void Changed()
        {
            Rebuild();
            _report = null;
            PreviewChanged();
            Sync();
            SceneView.RepaintAll();
        }

        // Builds the open cave from its nodes, on the land as it was before the cave.
        private void Rebuild()
        {
            _notes = Open != null ? CaveGraph.Build(Open, Before()) : new List<string>();
        }

        private GroundAt Before()
        {
            if (Open == null) return null;
            _ground ??= WaterGround.Open();
            return CaveGround.Before(Open.ID, _ground);
        }

        private void CreateGUI()
        {
            rootVisualElement.Clear();
            _syncs.Clear();

            var bar = new Toolbar();
            bar.style.height = 26f;
            bar.style.flexShrink = 0f;
            bar.Add(LocalTerrainUI.Spring());
            bar.Add(LocalTerrainUI.BarButton("Revert", "Throw away the changes since the last save.", () =>
            {
                if (!hasUnsavedChanges || EditorUtility.DisplayDialog(TITLE, "Throw away the changes since the last save?", "Revert", "Cancel")) Load();
                Refresh();
            }));
            bar.Add(LocalTerrainUI.BarButton("Save", "Write the caves to WorldAuthoring/Caves.", Save));
            rootVisualElement.Add(bar);

            bar.Insert(0, LocalTerrainUI.BarButton("Bake", "Save, then build the open cave's shell into Assets/Scenes/caves and check the walk from its mouths.", Bake));

            var tabs = LocalTerrainUI.Row();
            tabs.style.flexShrink = 0f;
            rootVisualElement.Add(tabs);
            var well = LocalTerrainUI.Well();
            rootVisualElement.Add(well);
            _pages.Clear();
            _needCave.Clear();
            VisualElement AddPage(Page page, string title)
            {
                var body = new VisualElement();
                var tab = LocalTerrainUI.Tab(title, () =>
                {
                    _page = page;
                    ShowPage();
                });
                tabs.Add(tab);
                well.Add(body);
                _pages.Add((page, tab, body));
                return body;
            }
            void NeedCave(VisualElement page)
            {
                var need = LocalTerrainUI.Muted("Open a cave on the Cave page, or place the mouth of a new one there.");
                need.style.whiteSpace = WhiteSpace.Normal;
                page.Add(need);
                _needCave.Add(need);
            }

            // Cave: the caves there are, a new one, and the open one's settings.
            var cavePage = AddPage(Page.Cave, "Cave");
            var caves = LocalTerrainUI.Section("Caves");
            _caveList = new VisualElement();
            caves.Add(_caveList);
            var card = LocalTerrainUI.Card();
            card.Add(LocalTerrainUI.Heading("New cave"));
            card.Add(LocalTerrainUI.MainButton("Place the mouth", "Click the ground in the Scene view where the cave opens. Then click on inwards to add its nodes.", () =>
            {
                _placing = !_placing;
                Refresh();
            }));
            _placeHint = LocalTerrainUI.Muted("Click the ground in the Scene view where the cave opens, then go to Shape. Esc stops.");
            _placeHint.style.whiteSpace = WhiteSpace.Normal;
            card.Add(_placeHint);
            caves.Add(card);
            cavePage.Add(caves);
            _cavePanel = LocalTerrainUI.Section("Open cave");
            BuildCavePanel(_cavePanel);
            cavePage.Add(_cavePanel);

            // Shape: grow a layout, or draw nodes by hand.
            var shapePage = AddPage(Page.Shape, "Shape");
            NeedCave(shapePage);
            _buildPanel = new VisualElement();
            var layout = LocalTerrainUI.Section("Grow a layout");
            BuildLayoutPanel(layout);
            _buildPanel.Add(layout);
            var hand = LocalTerrainUI.Section("By hand");
            BuildNodesPanel(hand);
            _buildPanel.Add(hand);
            var keys = LocalTerrainUI.Section("Scene view keys", false);
            LocalTerrainUI.Hint(keys, "Click a node", "Select it. Drag the arrows to move it, up and down too.");
            LocalTerrainUI.Hint(keys, "Add nodes, then click", "Build a node on from the selected one, where you click. From a node that already has one, it branches.");
            LocalTerrainUI.Hint(keys, "Click a small dot", "Insert a node halfway between two.");
            LocalTerrainUI.Hint(keys, "Ctrl+click a node", "Remove it. What was built on from it joins the node before.");
            LocalTerrainUI.Hint(keys, "Drag a box face", "Change the node's section, or its chamber.");
            LocalTerrainUI.Hint(keys, "Esc", "Stop placing or adding.");
            LocalTerrainUI.Hint(keys, "Ctrl+Z", "Undo.");
            _buildPanel.Add(keys);
            shapePage.Add(_buildPanel);

            // Node: the selected node's section, chamber and mouth.
            var nodePage = AddPage(Page.Node, "Node");
            NeedCave(nodePage);
            _noNode = LocalTerrainUI.Muted("Click a node in the Scene view to select it.");
            nodePage.Add(_noNode);
            _nodePanel = new VisualElement();
            BuildNodePanel(_nodePanel);
            nodePage.Add(_nodePanel);

            // Water: the stream, its lake and the worn paths.
            var waterPage = AddPage(Page.Water, "Water");
            NeedCave(waterPage);
            _waterPanel = LocalTerrainUI.Section("Water and paths");
            BuildWaterPanel(_waterPanel);
            waterPage.Add(_waterPanel);

            // Bake: what is wrong now, the bake and what it found.
            var bakePage = AddPage(Page.Bake, "Bake");
            NeedCave(bakePage);
            var problems = LocalTerrainUI.Section("Before baking");
            _problems = new VisualElement();
            problems.Add(_problems);
            bakePage.Add(problems);
            var bake = LocalTerrainUI.Section("Bake");
            bake.Add(LocalTerrainUI.MainButton("Bake", "Save, then build the cave's shell into Assets/Scenes/caves and check the walk from its mouths.", Bake));
            _reportPanel = new VisualElement();
            bake.Add(_reportPanel);
            bakePage.Add(bake);

            ShowPage();
            Refresh();
        }

        // Shows the open page only, and marks its tab.
        private void ShowPage()
        {
            foreach (var (page, tab, body) in _pages)
            {
                LocalTerrainUI.MarkTab(tab, page == _page);
                LocalTerrainUI.Show(body, page == _page);
            }
        }

        private void BuildCavePanel(VisualElement panel)
        {
            var name = new TextField("Name") { isDelayed = true };
            name.RegisterValueChangedCallback(changed =>
            {
                if (Open == null) return;
                Record("Rename cave");
                Open.Name = changed.newValue;
                Refresh();
            });
            panel.Add(name);
            _syncs.Add(() => name.SetValueWithoutNotify(Open?.Name ?? ""));
            _syncs.Add(LocalTerrainUI.Slider(panel, "Roughness", "Metres the walls and roof are pushed in and out. Floors stay smooth.", 0f, 4f, CaveDocument.ROUGHNESS,
                () => Open?.Roughness ?? CaveDocument.ROUGHNESS, value => EditCave("Change roughness", cave => cave.Roughness = value)));
            _syncs.Add(LocalTerrainUI.Slider(panel, "Wetness", "How wet the cave is: 0 dry, dusty rock; about 0.4 damp; 1 wet, glistening walls and mud spreading from the water.", 0f, 1f, CaveDocument.WETNESS,
                () => Open?.Wetness ?? CaveDocument.WETNESS, value => EditCave("Change wetness", cave => cave.Wetness = value)));
            _syncs.Add(LocalTerrainUI.Slider(panel, "Debris", "How much loose rock lies on the floors: most at the foot of the walls and in rough chambers, none on the paths or in the water.", 0f, 1f, CaveDocument.DEBRIS,
                () => Open?.Debris ?? CaveDocument.DEBRIS, value => EditCave("Change debris", cave => cave.Debris = value)));
            _syncs.Add(LocalTerrainUI.Fact(panel, "Nodes", "How many nodes, chambers and mouths it has.", () => Open == null ? "" :
                $"{Open.Nodes.Count} nodes, {Open.Chambers.Count} chambers, {Open.Entrances.Count} mouth{(Open.Entrances.Count == 1 ? "" : "s")}"));
            var shell = new Toggle("Show the shell") { value = _showShell, tooltip = "Draw a rough shell of the cave in the Scene view, rebuilt a moment after each change." };
            shell.RegisterValueChangedCallback(changed =>
            {
                _showShell = changed.newValue;
                PreviewChanged();
                if (!_showShell) ClearPreview();
                SceneView.RepaintAll();
            });
            panel.Add(shell);
            var row = LocalTerrainUI.Row(true);
            row.Add(LocalTerrainUI.Button("Frame", "Show the whole cave in the Scene view.", () =>
            {
                if (Open != null && SceneView.lastActiveSceneView != null) SceneView.lastActiveSceneView.Frame(Open.Extent(), false);
            }));
            row.Add(LocalTerrainUI.Button("Delete", "Delete the cave, its scene and meshes, and the holes it cut in the terrain. This cannot be undone.", DeleteCave));
            panel.Add(row);
        }

        private void BuildNodesPanel(VisualElement panel)
        {
            _addButton = LocalTerrainUI.MainButton("Add nodes", "Click in the Scene view to build nodes on from the selected one, one after another. Esc stops.", () =>
            {
                _adding = !_adding && Open != null;
                _placing = false;
                Refresh();
                SceneView.RepaintAll();
            });
            panel.Add(_addButton);
            _addHint = LocalTerrainUI.Muted("Click where the next node goes. It is built on from the selected node and becomes the selected one. Esc stops.");
            _addHint.style.whiteSpace = WhiteSpace.Normal;
            panel.Add(_addHint);
            LocalTerrainUI.Slider(panel, "Descent", "Degrees a new node goes down from the node it is built on from. Negative climbs. Drag the node up or down after, to change it.", -30f, 80f, DESCENT,
                () => _descent, value => _descent = value);

        }

        // Automatic layouts, grown from the end of the way in.
        private void BuildLayoutPanel(VisualElement panel)
        {
            var layoutHint = LocalTerrainUI.Muted("Add a node or two from the mouth to where the first chamber should be (By hand, below), select the last one, then grow a layout from it. The layout is ordinary nodes: edit them as you like.");
            layoutHint.style.whiteSpace = WhiteSpace.Normal;
            panel.Add(layoutHint);
            var style = new EnumField("Layout", _style) { tooltip = "Network: chambers joined at different levels. Hall: one great hall with galleries. Tube: a long winding lava tube. Shaft: levels round a deep shaft with a spiral ramp. Rift: tall narrow fissures. Grotto: broad low chambers, each lower than the last." };
            style.RegisterValueChangedCallback(changed => _style = (CaveStyle)changed.newValue);
            panel.Add(style);
            var seed = new IntegerField("Seed") { value = _layoutSeed, tooltip = "The same seed grows the same layout." };
            seed.RegisterValueChangedCallback(changed => _layoutSeed = changed.newValue);
            panel.Add(seed);
            var row = LocalTerrainUI.Row(true);
            row.Add(LocalTerrainUI.MainButton("Grow layout", "Grow the layout from the selected node, which becomes its first chamber (or the start of its tube or ramp).", () => GrowLayout(false)));
            row.Add(LocalTerrainUI.Button("Grow again", "Remove everything built on from the selected node and grow the layout there again with the next seed.", () =>
            {
                _layoutSeed++;
                seed.SetValueWithoutNotify(_layoutSeed);
                GrowLayout(true);
            }));
            panel.Add(row);
        }

        private void GrowLayout(bool again)
        {
            if (Open == null || SelectedNode == null) return;
            if (SelectedNode.Parent < 0)
            {
                EditorUtility.DisplayDialog(TITLE, "Select the last node of the way in, not the mouth. Add a node or two from the mouth first, to where the first chamber should be.", "OK");
                return;
            }
            Record(again ? "Grow layout again" : "Grow layout");
            if (again) CaveLayout.Clear(Open, _state.Node);
            CaveLayout.Grow(Open, _state.Node, _style, _layoutSeed, Before());
            Changed();
        }

        private void BuildNodePanel(VisualElement panel)
        {
            _syncs.Add(LocalTerrainUI.Fact(panel, "Node", "Which node is selected.", () => SelectedNode == null ? "" : Describe(_state.Node)));
            var floor = new Vector3Field("Floor") { tooltip = "World position of the middle of the floor." };
            floor.RegisterValueChangedCallback(changed => EditNode("Move node", node => node.Floor = changed.newValue));
            panel.Add(floor);
            _syncs.Add(() => floor.SetValueWithoutNotify(SelectedNode?.Floor ?? Vector3.zero));
            _sectionFields = new VisualElement();
            panel.Add(_sectionFields);
            _syncs.Add(LocalTerrainUI.Slider(_sectionFields, "Width", $"Metres across the passage here. At least {CaveDocument.MIN_PASSAGE_WIDTH:0} m keeps the camera clear.", CaveDocument.MIN_PASSAGE_WIDTH, 40f, CaveDocument.PASSAGE_WIDTH,
                () => SelectedNode?.Width ?? CaveDocument.PASSAGE_WIDTH, value => EditNode("Widen passage", node => node.Width = value)));
            _syncs.Add(LocalTerrainUI.Slider(_sectionFields, "Height", $"Metres from floor to roof here. At least {CaveDocument.MIN_PASSAGE_HEIGHT:0} m.", CaveDocument.MIN_PASSAGE_HEIGHT, 60f, CaveDocument.PASSAGE_HEIGHT,
                () => SelectedNode?.Height ?? CaveDocument.PASSAGE_HEIGHT, value => EditNode("Heighten passage", node => node.Height = value)));
            _syncs.Add(LocalTerrainUI.Slider(_sectionFields, "Roundness", "How round the passage's corners are here: 0.1 is nearly square, 0.5 a tube.", 0.1f, 0.5f, 0.45f,
                () => SelectedNode?.Round ?? 0.45f, value => EditNode("Change roundness", node => node.Round = value)));
            _syncs.Add(LocalTerrainUI.Slider(_sectionFields, "Lean", "Degrees the passage leans over here, to the right of the way in (negative: to the left), as a rift does.", -CaveDocument.MOST_LEAN, CaveDocument.MOST_LEAN, 0f,
                () => SelectedNode?.Lean ?? 0f, value => EditNode("Lean passage", node => node.Lean = value)));
            _syncs.Add(LocalTerrainUI.Slider(panel, "Irregularity", "How irregular the cave is round this node: 0 even; higher, the passage swells, narrows, leans and winds from side to side more and in shorter bumps, and a chamber's walls bulge in and out of its box in lobes and bays.", 0f, 1f, CaveDocument.IRREGULAR,
                () => SelectedNode?.Irregular ?? CaveDocument.IRREGULAR, value => EditNode("Change irregularity", node => node.Irregular = value)));
            var cover = new EnumField("Ground", CaveFloorCover.Auto) { tooltip = "What covers the floor round this node. Auto: dirt along the paths and in patches on smooth floors, gravel on the stream's banks, mud by the water in a wet cave. Rock: bare rock. Dirt, Gravel, Mud: that, all over." };
            cover.RegisterValueChangedCallback(changed => EditNode("Change ground", node => node.Cover = (CaveFloorCover)changed.newValue));
            panel.Add(cover);
            _syncs.Add(() => cover.SetValueWithoutNotify(SelectedNode?.Cover ?? CaveFloorCover.Auto));
            var chamber = new Toggle("Chamber") { tooltip = "Make the node a chamber: a box standing on its floor, which passages join." };
            chamber.RegisterValueChangedCallback(changed => EditNode(changed.newValue ? "Make chamber" : "Remove chamber", node => node.Chamber = changed.newValue));
            panel.Add(chamber);
            _syncs.Add(() => chamber.SetValueWithoutNotify(SelectedNode?.Chamber ?? false));
            _chamberFields = new VisualElement();
            var size = new Vector3Field("Size") { tooltip = "The chamber's width, height and length in metres." };
            size.RegisterValueChangedCallback(changed => EditNode("Resize chamber", node => node.Size = Clamp(changed.newValue)));
            _chamberFields.Add(size);
            _syncs.Add(() => size.SetValueWithoutNotify(SelectedNode?.Size ?? Vector3.zero));
            _syncs.Add(LocalTerrainUI.Slider(_chamberFields, "Turn", "Degrees about the vertical.", 0f, 360f, 0f, () => SelectedNode?.Yaw ?? 0f, value => EditNode("Turn chamber", node => node.Yaw = value)));
            _syncs.Add(LocalTerrainUI.Slider(_chamberFields, "Dome", "How much the walls lean in towards the roof.", 0f, 0.8f, 0.3f, () => SelectedNode?.Dome ?? 0f, value => EditNode("Change dome", node => node.Dome = value)));
            _syncs.Add(LocalTerrainUI.Slider(_chamberFields, "Bulge", "How much the walls bow out halfway up.", 0f, 0.4f, 0.12f, () => SelectedNode?.Bulge ?? 0f, value => EditNode("Change bulge", node => node.Bulge = value)));
            var finish = new EnumField("Floor", CaveFloorFinish.Smooth) { tooltip = "Smooth: a level floor, smoothed flat. Rough: broken rock, jagged blocks a little lower than a step, which still walk." };
            finish.RegisterValueChangedCallback(changed => EditNode("Change floor", node => node.Finish = (CaveFloorFinish)changed.newValue));
            _chamberFields.Add(finish);
            _syncs.Add(() => finish.SetValueWithoutNotify(SelectedNode?.Finish ?? CaveFloorFinish.Smooth));
            panel.Add(_chamberFields);
            _mouthFields = LocalTerrainUI.Card();
            _mouthFields.Add(LocalTerrainUI.Heading("Mouth"));
            var mouth = new EnumField("Mouth", CaveMouthKind.Auto) { tooltip = "Auto: a hole in the ground, unless the land rises steeply into a hillside and the way in can be walked: then walked in through a face. Hole: always a hole. Walk-in: always walked in through a face." };
            mouth.RegisterValueChangedCallback(changed => EditNode("Change mouth", node => node.Mouth = (CaveMouthKind)changed.newValue));
            _mouthFields.Add(mouth);
            _syncs.Add(() => mouth.SetValueWithoutNotify(SelectedNode?.Mouth ?? CaveMouthKind.Auto));
            var walkIn = LocalTerrainUI.Muted("For every walked-in mouth of the cave:");
            _mouthFields.Add(walkIn);
            _syncs.Add(LocalTerrainUI.Slider(_mouthFields, "Cut lean", "How far the walls of the cut in front of a walked-in mouth lean back: metres out for each metre up.", 0f, 0.8f, 0.35f,
                () => Open?.MouthLean ?? 0.35f, value => EditCave("Change mouth", cave => cave.MouthLean = value)));
            _syncs.Add(LocalTerrainUI.Slider(_mouthFields, "Crag", "The most metres a crag of the local rock may rise out of the land round a walked-in mouth, to carry the rock over the opening. 0 for none: the cut in front of the mouth is then sunk until the ground alone is high enough.", 0f, CaveDocument.MOST_CRAG, 8f,
                () => Open?.MouthCrag ?? 8f, value => EditCave("Change mouth", cave => cave.MouthCrag = value)));
            panel.Add(_mouthFields);
            var row = LocalTerrainUI.Row(true);
            row.Add(LocalTerrainUI.Button("Insert before", "Add a node halfway between this one and the node it was built on from.", () =>
            {
                if (SelectedNode == null || SelectedNode.Parent < 0) return;
                Record("Insert node");
                _state.Node = CaveGraph.Insert(Open, _state.Node);
                Changed();
            }));
            row.Add(LocalTerrainUI.Button("Remove", "Remove the node. What was built on from it joins the node before.", () => RemoveNode(_state.Node)));
            panel.Add(row);
        }

        private void BuildWaterPanel(VisualElement panel)
        {
            var stream = new Toggle("Stream") { tooltip = "A stream that finds its way down the floor, cuts its own bed and ends in a lake." };
            stream.RegisterValueChangedCallback(changed => EditCave("Change stream", cave => cave.Stream = changed.newValue));
            panel.Add(stream);
            _syncs.Add(() => stream.SetValueWithoutNotify(Open?.Stream ?? false));
            _streamEnds = new VisualElement();
            panel.Add(_streamEnds);
            var paths = new Toggle("Paths") { tooltip = "Worn paths from the first mouth to every chamber. They are only paint: they never cut the rock." };
            paths.RegisterValueChangedCallback(changed => EditCave("Change paths", cave => cave.Paths = changed.newValue));
            panel.Add(paths);
            _syncs.Add(() => paths.SetValueWithoutNotify(Open?.Paths ?? false));
            _syncs.Add(LocalTerrainUI.Slider(panel, "Path width", "Metres across the worn paths.", 1.5f, 5f, 2.4f, () => Open?.PathWidth ?? 2.4f,
                value => EditCave("Change path width", cave => cave.PathWidth = value)));
            _syncs.Add(ShowStreamEnds);
        }

        // The stream's two ends, picked from the chambers there are now.
        private void ShowStreamEnds()
        {
            _streamEnds.Clear();
            if (Open == null || !Open.Stream) return;
            var choices = new List<string> { "Chosen by height", "The first mouth" };
            foreach (var chamber in Open.Chambers) choices.Add($"The chamber at node {chamber.Node + 1}");
            int Index(int value) => value == CaveDocument.MOUTH ? 1 : value >= 0 && value < Open.Chambers.Count ? value + 2 : 0;
            int Value(int index) => index == 1 ? CaveDocument.MOUTH : index >= 2 ? index - 2 : -1;
            var from = new PopupField<string>("Rises in", choices, Index(Open.StreamFrom)) { tooltip = "Chosen by height: the highest chamber. The first mouth: a river from outside runs in." };
            from.RegisterValueChangedCallback(_ => EditCave("Change stream", cave => cave.StreamFrom = Value(from.index)));
            _streamEnds.Add(from);
            var to = new PopupField<string>("Ends in", choices, Index(Open.StreamTo)) { tooltip = "Chosen by height: a lake in the lowest roomy chamber. The first mouth: it runs out and on as a river outside." };
            to.RegisterValueChangedCallback(_ => EditCave("Change stream", cave => cave.StreamTo = Value(to.index)));
            _streamEnds.Add(to);

            // More springs: each sends a stream of its own down the floor to join the main one.
            var springChoices = choices.GetRange(1, choices.Count - 1);
            int SpringIndex(int value) => value == CaveDocument.MOUTH ? 0 : value >= 0 && value < Open.Chambers.Count ? value + 1 : 0;
            int SpringValue(int index) => index == 0 ? CaveDocument.MOUTH : index - 1;
            Open.Springs ??= new List<int>();
            for (var i = 0; i < Open.Springs.Count; i++)
            {
                var at = i;
                var row = LocalTerrainUI.Row(true);
                var spring = new PopupField<string>("Also rises in", springChoices, SpringIndex(Open.Springs[at])) { tooltip = "Another spring: its stream runs down the floor until it joins the main one." };
                spring.RegisterValueChangedCallback(_ => EditCave("Change spring", cave => cave.Springs[at] = SpringValue(spring.index)));
                row.Add(spring);
                row.Add(LocalTerrainUI.Button("Remove", "Take this spring away.", () => EditCave("Remove spring", cave => cave.Springs.RemoveAt(at))));
                _streamEnds.Add(row);
            }
            if (Open.Chambers.Count > 1)
                _streamEnds.Add(LocalTerrainUI.Button("Add a spring", "Another chamber the stream also rises in: its own stream runs down to join the main one.", () =>
                    EditCave("Add spring", cave => cave.Springs.Add(Mathf.Min(cave.Chambers.Count - 1, cave.Springs.Count + 1)))));
        }

        // Shows everything again from the state.
        private void Refresh()
        {
            if (_caveList == null) return;
            _caveList.Clear();
            if (_loadError != null) _caveList.Add(LocalTerrainUI.Muted($"The caves could not be read: {_loadError}"));
            for (var i = 0; i < _state.Document.Caves.Count; i++)
            {
                var index = i;
                var row = LocalTerrainUI.Button(Label(_state.Document.Caves[i]), "Open this cave.", () =>
                {
                    _state.Cave = index;
                    _state.Node = -1;
                    _adding = false;
                    _report = null;
                    Rebuild();
                    PreviewChanged();
                    Refresh();
                    SceneView.RepaintAll();
                });
                row.style.unityTextAlign = TextAnchor.MiddleLeft;
                row.style.backgroundColor = LocalTerrainUI.RowColour(i == _state.Cave);
                _caveList.Add(row);
            }
            if (_state.Document.Caves.Count == 0) _caveList.Add(LocalTerrainUI.Muted("No caves yet. Place a mouth to start one."));
            LocalTerrainUI.Show(_placeHint, _placing);
            Sync();
        }

        // Shows the values of the open cave and the selected node again.
        private void Sync()
        {
            if (_cavePanel == null) return;
            if (Open == null) _adding = false;
            LocalTerrainUI.Show(_cavePanel, Open != null);
            foreach (var need in _needCave) LocalTerrainUI.Show(need, Open == null);
            LocalTerrainUI.Show(_buildPanel, Open != null);
            LocalTerrainUI.Show(_noNode, Open != null && SelectedNode == null);
            LocalTerrainUI.Show(_nodePanel, SelectedNode != null);
            LocalTerrainUI.Show(_sectionFields, SelectedNode != null && !SelectedNode.Chamber);
            LocalTerrainUI.Show(_chamberFields, SelectedNode != null && SelectedNode.Chamber);
            LocalTerrainUI.Show(_mouthFields, SelectedNode != null && Open.Entrances.Exists(entrance => entrance.Node == _state.Node));
            LocalTerrainUI.Show(_waterPanel, Open != null);
            var count = Open != null ? CaveDocument.Problems(Open).Count : 0;
            foreach (var (page, tab, _) in _pages)
                if (page == Page.Bake) tab.text = count > 0 ? $"Bake ({count})" : "Bake";
            LocalTerrainUI.Show(_addHint, _adding);
            _addButton.text = _adding ? "Stop adding nodes" : "Add nodes";
            foreach (var sync in _syncs) sync();
            _problems.Clear();
            if (Open != null)
            {
                var problems = CaveDocument.Problems(Open);
                if (problems.Count == 0 && _notes.Count == 0)
                {
                    var fine = LocalTerrainUI.Muted("Every node is within the camera's limits, and the cave keeps clear of the ground but at its mouths.");
                    fine.style.color = LocalTerrainUI.GoodColour;
                    fine.style.whiteSpace = WhiteSpace.Normal;
                    _problems.Add(fine);
                }
                foreach (var problem in problems)
                {
                    var line = LocalTerrainUI.Muted(problem);
                    line.style.color = LocalTerrainUI.WarningColour;
                    line.style.whiteSpace = WhiteSpace.Normal;
                    _problems.Add(line);
                }
                foreach (var note in _notes)
                {
                    var line = LocalTerrainUI.Muted(note);
                    line.style.whiteSpace = WhiteSpace.Normal;
                    _problems.Add(line);
                }
            }
            ShowReport();
        }

        private void ShowReport()
        {
            _reportPanel.Clear();
            if (_report == null) return;
            var everywhere = _report.Passed && _report.Unreachable.Count == 0;
            var head = LocalTerrainUI.Heading(!_report.Passed ? "Bake failed." : everywhere ? "Baked: a player can walk from the land outside to every node."
                : "Baked. These nodes can't be walked to from the land outside:");
            head.style.color = everywhere ? LocalTerrainUI.GoodColour : LocalTerrainUI.WarningColour;
            head.style.whiteSpace = WhiteSpace.Normal;
            _reportPanel.Add(head);
            if (_report.Failure != null)
            {
                var failure = LocalTerrainUI.Muted(_report.Failure);
                failure.style.whiteSpace = WhiteSpace.Normal;
                _reportPanel.Add(failure);
            }
            _reportPanel.Add(LocalTerrainUI.Muted($"{_report.Triangles:N0} triangles in {_report.Pieces} pieces, {_report.Seconds:0.0} s."));
            if (_report.Stream > 0f) _reportPanel.Add(LocalTerrainUI.Muted($"Stream {_report.Stream:0} m long{(_report.Lake > 0f ? $", ending in a lake {_report.Lake * 2f:0} m across" : "")}."));
            if (_report.Holes > 0) _reportPanel.Add(LocalTerrainUI.Muted($"The mouths cut {_report.Holes} m² of terrain."));
            if (_report.Paths > 0f) _reportPanel.Add(LocalTerrainUI.Muted($"About {_report.Paths:0} m of worn path."));
            foreach (var note in _report.Notes)
            {
                var line = LocalTerrainUI.Muted(note);
                line.style.whiteSpace = WhiteSpace.Normal;
                _reportPanel.Add(line);
            }
            foreach (var (name, place) in _report.Unreachable)
                _reportPanel.Add(LocalTerrainUI.Button($"Can't reach {name}", "Show it in the Scene view.", () =>
                {
                    if (SceneView.lastActiveSceneView != null) SceneView.lastActiveSceneView.Frame(new Bounds(place, Vector3.one * 20f), false);
                }));
        }

        private void Bake()
        {
            if (Open == null) return;
            Save();
            try
            {
                _report = CaveBake.Bake(Open);
                Save();   // the bake may have linked the cave to a road or river on the land
            }
            catch (Exception exception) when (exception is IOException || exception is InvalidOperationException)
            {
                _report = new CaveBake.Report { Failure = exception.Message };
            }
            Refresh();
            SceneView.RepaintAll();
        }

        // Takes the open cave away completely: its bake (scene, meshes, terrain holes, the road and river it made), then the cave
        // itself. None of that can be undone, so the document is saved at once and the Undo history is dropped.
        private void DeleteCave()
        {
            if (Open == null) return;
            var label = Label(Open);
            if (!EditorUtility.DisplayDialog(TITLE, $"Delete {label}?\n\nIts scene, meshes and water are deleted, the holes it cut in the terrain are filled in, and the road and river it made are taken back. This cannot be undone, and the Cave Studio is saved.", "Delete", "Cancel")) return;
            List<string> notes;
            try
            {
                notes = CaveBake.Remove(Open);
            }
            catch (InvalidOperationException exception)
            {
                EditorUtility.DisplayDialog(TITLE, exception.Message, "OK");
                return;
            }
            _state.Document.Caves.RemoveAt(_state.Cave);
            _state.Cave = Mathf.Min(_state.Cave, _state.Document.Caves.Count - 1);
            _state.Node = -1;
            Undo.ClearUndo(_state);
            Changed();
            Save();
            Debug.Log($"Deleted {label}. {string.Join(" ", notes)}");
        }

        // A new cave whose first node, its mouth, is on the ground at a place. Nodes are then added on from it.
        private void NewCave(Vector3 mouth)
        {
            Record("New cave");
            var cave = _state.Document.Add($"Cave {_state.Document.NextID}");
            cave.Nodes.Add(new CaveNode { Floor = mouth });
            _state.Cave = _state.Document.Caves.Count - 1;
            _state.Node = 0;
            _placing = false;
            _adding = true;
            Changed();
            Refresh();
        }

        // Builds a node on from the selected one at a place seen from above, and selects it.
        private void AddNode(Vector3 place)
        {
            if (SelectedNode == null) return;
            Record("Add node");
            _state.Node = CaveGraph.Extend(Open, _state.Node, place, _descent);
            Changed();
        }

        private void RemoveNode(int index)
        {
            if (Open == null || index < 0 || index >= Open.Nodes.Count) return;
            Record("Remove node");
            if (!CaveGraph.Remove(Open, index))
            {
                Debug.LogWarning("The first node can only be removed when one node is built on from it.");
                return;
            }
            _state.Node = Mathf.Min(index, Open.Nodes.Count - 1);
            Changed();
        }

        private void EditCave(string what, Action<Cave> edit)
        {
            if (Open == null) return;
            Record(what);
            edit(Open);
            Changed();
        }

        private void EditNode(string what, Action<CaveNode> edit)
        {
            if (SelectedNode == null) return;
            Record(what);
            edit(SelectedNode);
            Changed();
        }

        // "Node 3, a mouth" and the like.
        private string Describe(int index)
        {
            var node = Open.Nodes[index];
            var parts = new List<string>();
            if (Open.Entrances.Exists(entrance => entrance.Node == index)) parts.Add("a mouth");
            if (node.Chamber) parts.Add("a chamber");
            parts.Add(node.Parent < 0 ? "the first node" : $"built on from node {node.Parent + 1}");
            return $"Node {index + 1}, {string.Join(", ", parts)}";
        }

        private static Vector3 Clamp(Vector3 size) => new(
            Mathf.Clamp(size.x, CaveDocument.MIN_CHAMBER_SIDE, CaveDocument.MAX_SIZE),
            Mathf.Clamp(size.y, CaveDocument.MIN_CHAMBER_HEIGHT, CaveDocument.MAX_SIZE),
            Mathf.Clamp(size.z, CaveDocument.MIN_CHAMBER_SIDE, CaveDocument.MAX_SIZE));

        private static string Label(Cave cave) => string.IsNullOrWhiteSpace(cave.Name) ? $"Cave {cave.ID}" : cave.Name;
    }
}
