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
    /// The Cave Studio: lays out caves from a style and a seed, edits their chambers and passages as boxes in the Scene view and
    /// here, shows what breaks the camera's limits, and bakes a cave into its scene with the walk from the mouth checked.
    /// Every change can be undone with the Editor's Undo.
    /// </summary>
    internal sealed partial class CaveStudioWindow : EditorWindow
    {
        private const string TITLE = "Cave Studio";
        private const float DEPTH = 35f;   // metres below the mouth that a new cave's main level lies

        private CaveStudioState _state;
        private CaveStyle _newStyle = CaveStyle.Network;
        private int _newSeed = 1;
        private float _newDepth = DEPTH;
        private bool _placing;
        private CaveBake.Report _report;
        private List<string> _buried = new();   // what the last change lowered to keep the cave under the ground
        private string _loadError;

        private VisualElement _caveList, _cavePanel, _chamberPanel, _sectionPanel, _waterPanel, _streamEnds, _problems, _reportPanel;
        private Label _placeHint;
        private readonly List<Action> _syncs = new();

        private Cave Open => _state != null && _state.Cave >= 0 && _state.Cave < _state.Document.Caves.Count ? _state.Document.Caves[_state.Cave] : null;
        private CaveChamber SelectedChamber => Open != null && _state.Chamber >= 0 && _state.Chamber < Open.Chambers.Count ? Open.Chambers[_state.Chamber] : null;
        private CavePassage SelectedPassage => Open != null && _state.Passage >= 0 && _state.Passage < Open.Passages.Count ? Open.Passages[_state.Passage] : null;
        private CaveSection SelectedSection => SelectedPassage != null && _state.Section >= 0 && _state.Section < SelectedPassage.Sections.Count ? SelectedPassage.Sections[_state.Section] : null;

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
            Deselect();
            hasUnsavedChanges = false;
            _report = null;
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
            PreviewChanged();
            Refresh();
        }

        // Call before any change, so it can be undone.
        private void Record(string what)
        {
            Undo.RecordObject(_state, what);
            hasUnsavedChanges = true;
        }

        // Call after any change to the open cave's shape. Whatever the change brought too near the ground is lowered first.
        private void Changed()
        {
            _ground ??= WaterGround.Open();
            _buried = Open != null ? CaveBury.Bury(Open, CaveGround.Before(Open.ID, _ground)) : new List<string>();
            _report = null;
            PreviewChanged();
            Sync();
            SceneView.RepaintAll();
        }

        private void Deselect()
        {
            _state.Chamber = -1;
            _state.Passage = -1;
            _state.Section = -1;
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

            var well = LocalTerrainUI.Well();
            rootVisualElement.Add(well);

            var caves = LocalTerrainUI.Section("Caves");
            _caveList = new VisualElement();
            caves.Add(_caveList);
            var card = LocalTerrainUI.Card();
            card.Add(LocalTerrainUI.Heading("New cave"));
            var style = new EnumField("Style", _newStyle) { tooltip = "The kind of cave system to lay out. Every chamber and passage can be changed afterwards." };
            style.RegisterValueChangedCallback(changed => _newStyle = (CaveStyle)changed.newValue);
            card.Add(style);
            var seed = new IntegerField("Seed") { value = _newSeed, tooltip = "The same seed, style and mouth give the same cave." };
            seed.RegisterValueChangedCallback(changed => _newSeed = changed.newValue);
            card.Add(seed);
            LocalTerrainUI.Slider(card, "Depth", "About how far below the mouth the cave's main level lies, in metres.", 10f, 120f, DEPTH, () => _newDepth, value => _newDepth = value);
            card.Add(LocalTerrainUI.MainButton("Place the mouth", "Click the ground in the Scene view where the mouth goes. The cave heads the way the Scene view looks.", () =>
            {
                _placing = !_placing;
                Refresh();
            }));
            _placeHint = LocalTerrainUI.Muted("Click the ground in the Scene view where the mouth goes. Esc stops.");
            card.Add(_placeHint);
            caves.Add(card);
            well.Add(caves);

            _cavePanel = LocalTerrainUI.Section("Cave");
            BuildCavePanel(_cavePanel);
            well.Add(_cavePanel);

            _chamberPanel = LocalTerrainUI.Section("Chamber");
            BuildChamberPanel(_chamberPanel);
            well.Add(_chamberPanel);

            _sectionPanel = LocalTerrainUI.Section("Passage");
            BuildSectionPanel(_sectionPanel);
            well.Add(_sectionPanel);

            _waterPanel = LocalTerrainUI.Section("Water and paths");
            BuildWaterPanel(_waterPanel);
            well.Add(_waterPanel);

            var problems = LocalTerrainUI.Section("Problems");
            _problems = new VisualElement();
            problems.Add(_problems);
            well.Add(problems);

            var bake = LocalTerrainUI.Section("Bake");
            bake.Add(LocalTerrainUI.MainButton("Bake", "Save, then build the cave's shell into Assets/Scenes/caves and check the walk from the mouth.", Bake));
            _reportPanel = new VisualElement();
            bake.Add(_reportPanel);
            well.Add(bake);

            var keys = LocalTerrainUI.Section("Scene view", false);
            LocalTerrainUI.Hint(keys, "Click a dot", "Select a chamber (in its middle) or a passage section (on its floor).");
            LocalTerrainUI.Hint(keys, "Drag a box face", "Resize the chamber or section. A chamber keeps its floor.");
            LocalTerrainUI.Hint(keys, "Drag the arrows", "Move it. The ring turns a chamber.");
            LocalTerrainUI.Hint(keys, "Ctrl+Z", "Undo.");
            well.Add(keys);

            Refresh();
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
                () => Open?.Roughness ?? CaveDocument.ROUGHNESS, value =>
                {
                    if (Open == null) return;
                    Record("Change roughness");
                    Open.Roughness = value;
                    Changed();
                }));
            _syncs.Add(LocalTerrainUI.Slider(panel, "Entrance heading", "The way the entrance heads into the hill from the mouth, in degrees from north (+Z) towards east (+X). The whole cave turns about its mouth.", 0f, 360f, 0f,
                () => Open != null && Open.Mouth(out _, out var outward) ? Mathf.Repeat(Mathf.Atan2(-outward.x, -outward.z) * Mathf.Rad2Deg, 360f) : 0f, value =>
                {
                    if (Open == null || !Open.Mouth(out _, out var outward)) return;
                    var now = Mathf.Atan2(-outward.x, -outward.z) * Mathf.Rad2Deg;
                    if (Mathf.Abs(Mathf.DeltaAngle(now, value)) < 0.05f) return;
                    Record("Turn cave");
                    CaveLayout.Turn(Open, Mathf.DeltaAngle(now, value));
                    Changed();
                }));
            _syncs.Add(LocalTerrainUI.Slider(panel, "Entrance angle", $"How steeply the entrance goes down from the mouth, in degrees. 0 walks straight in, for a hillside; up to {CaveDocument.WALK_ANGLE:0} the entrance is a passage walked down. Steeper, the mouth is a hole in the ground over a shaft leaning into the hill by this angle (90 is straight down), with a ledge spiralling down its walls so the cave can still be walked.", 0f, 90f, CaveDocument.MOUTH_ANGLE,
                () => Open?.MouthAngle ?? CaveDocument.MOUTH_ANGLE, value =>
                {
                    if (Open == null || Mathf.Abs(Open.MouthAngle - value) < 0.05f) return;
                    Record("Change entrance angle");
                    CaveLayout.Pitch(Open, value);
                    Changed();
                }));
            _syncs.Add(LocalTerrainUI.Slider(panel, "Mouth lean", "How far the walls of the cut in front of the mouth lean back: metres out for each metre up.", 0f, 0.8f, 0.35f,
                () => Open?.MouthLean ?? 0.35f, value =>
                {
                    if (Open == null) return;
                    Record("Change mouth");
                    Open.MouthLean = value;
                    Changed();
                }));
            _syncs.Add(LocalTerrainUI.Slider(panel, "Mouth crag", "The most metres a crag of the local rock may rise out of the land round the mouth, to carry the rock over the opening. 0 for none: the cut in front of the mouth is then sunk until the ground alone is high enough.", 0f, CaveDocument.MOST_CRAG, 8f,
                () => Open?.MouthCrag ?? 8f, value =>
                {
                    if (Open == null) return;
                    Record("Change mouth");
                    Open.MouthCrag = value;
                    Changed();
                }));
            _syncs.Add(LocalTerrainUI.Fact(panel, "Layout", "The style and seed the cave was laid out from.", () => Open == null ? "" : $"{Open.Style}, seed {Open.Seed}"));
            _syncs.Add(LocalTerrainUI.Fact(panel, "Pieces", "How many chambers and passages it has.", () => Open == null ? "" : $"{Open.Chambers.Count} chambers, {Open.Passages.Count} passages"));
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
            row.Add(LocalTerrainUI.Button("Add chamber", "A chamber at the Scene view's pivot.", AddChamber));
            row.Add(LocalTerrainUI.Button("Lay out again", "Replace every chamber and passage with a new layout of the style and seed below, from the same mouth.", LayOutAgain));
            row.Add(LocalTerrainUI.Button("Delete", "Delete the cave, its scene and meshes, and the holes it cut in the terrain. This cannot be undone.", DeleteCave));
            panel.Add(row);
        }

        private void BuildChamberPanel(VisualElement panel)
        {
            var floor = new Vector3Field("Floor") { tooltip = "World position of the middle of the floor." };
            floor.RegisterValueChangedCallback(changed => EditChamber("Move chamber", chamber => chamber.Floor = changed.newValue));
            panel.Add(floor);
            _syncs.Add(() => floor.SetValueWithoutNotify(SelectedChamber?.Floor ?? Vector3.zero));
            var size = new Vector3Field("Size") { tooltip = "Width, height and length in metres." };
            size.RegisterValueChangedCallback(changed => EditChamber("Resize chamber", chamber => chamber.Size = Clamp(changed.newValue)));
            panel.Add(size);
            _syncs.Add(() => size.SetValueWithoutNotify(SelectedChamber?.Size ?? Vector3.zero));
            _syncs.Add(LocalTerrainUI.Slider(panel, "Turn", "Degrees about the vertical.", 0f, 360f, 0f, () => SelectedChamber?.Yaw ?? 0f, value => EditChamber("Turn chamber", chamber => chamber.Yaw = value)));
            _syncs.Add(LocalTerrainUI.Slider(panel, "Dome", "How much the walls lean in towards the roof.", 0f, 0.8f, 0.35f, () => SelectedChamber?.Dome ?? 0f, value => EditChamber("Change dome", chamber => chamber.Dome = value)));
            _syncs.Add(LocalTerrainUI.Slider(panel, "Bulge", "How much the walls bow out halfway up.", 0f, 0.4f, 0.1f, () => SelectedChamber?.Bulge ?? 0f, value => EditChamber("Change bulge", chamber => chamber.Bulge = value)));
            var row = LocalTerrainUI.Row(true);
            row.Add(LocalTerrainUI.Button("Add passage", "A passage leading 24 m out of the chamber, the way it faces. Drag its sections into place.", AddPassage));
            row.Add(LocalTerrainUI.Button("Remove", "Remove the chamber.", () =>
            {
                if (SelectedChamber == null) return;
                Record("Remove chamber");
                Open.Chambers.RemoveAt(_state.Chamber);
                Deselect();
                Changed();
            }));
            panel.Add(row);
        }

        private void BuildSectionPanel(VisualElement panel)
        {
            _syncs.Add(LocalTerrainUI.Fact(panel, "Section", "Which passage and section is selected.", () => SelectedSection == null ? "" :
                $"Passage {_state.Passage + 1}{(_state.Passage == Open.Entrance ? " (entrance)" : "")}, section {_state.Section + 1} of {SelectedPassage.Sections.Count}"));
            var floor = new Vector3Field("Floor") { tooltip = "World position of the middle of the section's floor." };
            floor.RegisterValueChangedCallback(changed => EditSection("Move section", section => section.Floor = changed.newValue));
            panel.Add(floor);
            _syncs.Add(() => floor.SetValueWithoutNotify(SelectedSection?.Floor ?? Vector3.zero));
            _syncs.Add(LocalTerrainUI.Slider(panel, "Width", $"Metres across. At least {CaveDocument.MIN_PASSAGE_WIDTH:0} m keeps the camera clear.", CaveDocument.MIN_PASSAGE_WIDTH, 30f, CaveDocument.PASSAGE_WIDTH,
                () => SelectedSection?.Width ?? CaveDocument.PASSAGE_WIDTH, value => EditSection("Widen section", section => section.Width = value)));
            _syncs.Add(LocalTerrainUI.Slider(panel, "Height", $"Metres from floor to roof. At least {CaveDocument.MIN_PASSAGE_HEIGHT:0} m.", CaveDocument.MIN_PASSAGE_HEIGHT, 40f, CaveDocument.PASSAGE_HEIGHT,
                () => SelectedSection?.Height ?? CaveDocument.PASSAGE_HEIGHT, value => EditSection("Heighten section", section => section.Height = value)));
            _syncs.Add(LocalTerrainUI.Slider(panel, "Roundness", "How round the passage's corners are.", 0.1f, 0.5f, 0.45f,
                () => SelectedPassage?.Round ?? 0.45f, value =>
                {
                    if (SelectedPassage == null) return;
                    Record("Change roundness");
                    SelectedPassage.Round = value;
                    Changed();
                }));
            var row = LocalTerrainUI.Row(true);
            row.Add(LocalTerrainUI.Button("Add after", "A new section halfway to the next one, or 8 m on past the last.", AddSection));
            row.Add(LocalTerrainUI.Button("Remove", "Remove the section. A passage keeps at least two.", () =>
            {
                if (SelectedSection == null || SelectedPassage.Sections.Count <= 2) return;
                Record("Remove section");
                SelectedPassage.Sections.RemoveAt(_state.Section);
                _state.Section = Mathf.Min(_state.Section, SelectedPassage.Sections.Count - 1);
                Changed();
            }));
            row.Add(LocalTerrainUI.Button("Remove passage", "Remove the whole passage.", () =>
            {
                if (SelectedPassage == null) return;
                Record("Remove passage");
                Open.Passages.RemoveAt(_state.Passage);
                if (Open.Entrance == _state.Passage) Open.Entrance = -1;
                else if (Open.Entrance > _state.Passage) Open.Entrance--;
                Deselect();
                Changed();
            }));
            row.Add(LocalTerrainUI.Button("Make entrance", "This passage leads out: its last section is the mouth.", () =>
            {
                if (SelectedPassage == null) return;
                Record("Choose entrance");
                Open.Entrance = _state.Passage;
                Changed();
            }));
            panel.Add(row);
        }

        private void BuildWaterPanel(VisualElement panel)
        {
            var stream = new Toggle("Stream") { tooltip = "A stream that finds its way down the floor, cuts its own bed and ends in a lake." };
            stream.RegisterValueChangedCallback(changed =>
            {
                if (Open == null) return;
                Record("Change stream");
                Open.Stream = changed.newValue;
                Changed();
            });
            panel.Add(stream);
            _syncs.Add(() => stream.SetValueWithoutNotify(Open?.Stream ?? false));
            _streamEnds = new VisualElement();
            panel.Add(_streamEnds);
            var paths = new Toggle("Paths") { tooltip = "Worn paths from the mouth to every chamber. They are only paint: they never cut the rock." };
            paths.RegisterValueChangedCallback(changed =>
            {
                if (Open == null) return;
                Record("Change paths");
                Open.Paths = changed.newValue;
                Changed();
            });
            panel.Add(paths);
            _syncs.Add(() => paths.SetValueWithoutNotify(Open?.Paths ?? false));
            _syncs.Add(LocalTerrainUI.Slider(panel, "Path width", "Metres across the worn paths.", 1.5f, 5f, 2.4f, () => Open?.PathWidth ?? 2.4f, value =>
            {
                if (Open == null) return;
                Record("Change path width");
                Open.PathWidth = value;
                Changed();
            }));
            _syncs.Add(ShowStreamEnds);
        }

        // The stream's two ends, picked from the chambers there are now.
        private void ShowStreamEnds()
        {
            _streamEnds.Clear();
            if (Open == null || !Open.Stream) return;
            var choices = new List<string> { "Chosen by height", "The mouth" };
            for (var i = 0; i < Open.Chambers.Count; i++) choices.Add($"Chamber {i + 1}");
            int Index(int value) => value == CaveDocument.MOUTH ? 1 : value >= 0 && value < Open.Chambers.Count ? value + 2 : 0;
            int Value(int index) => index == 1 ? CaveDocument.MOUTH : index >= 2 ? index - 2 : -1;
            var from = new PopupField<string>("Rises in", choices, Index(Open.StreamFrom)) { tooltip = "Chosen by height: the highest chamber. The mouth: a river from outside runs in." };
            from.RegisterValueChangedCallback(_ =>
            {
                Record("Change stream");
                Open.StreamFrom = Value(from.index);
                Changed();
            });
            _streamEnds.Add(from);
            var to = new PopupField<string>("Ends in", choices, Index(Open.StreamTo)) { tooltip = "Chosen by height: a lake in the lowest roomy chamber. The mouth: it runs out and on as a river outside." };
            to.RegisterValueChangedCallback(_ =>
            {
                Record("Change stream");
                Open.StreamTo = Value(to.index);
                Changed();
            });
            _streamEnds.Add(to);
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
                    Deselect();
                    _report = null;
                    PreviewChanged();
                    Refresh();
                    SceneView.RepaintAll();
                });
                row.style.unityTextAlign = TextAnchor.MiddleLeft;
                row.style.backgroundColor = LocalTerrainUI.RowColour(i == _state.Cave);
                _caveList.Add(row);
            }
            if (_state.Document.Caves.Count == 0) _caveList.Add(LocalTerrainUI.Muted("No caves yet. Place a mouth to lay one out."));
            LocalTerrainUI.Show(_placeHint, _placing);
            Sync();
        }

        // Shows the values of the open cave and the selection again.
        private void Sync()
        {
            if (_cavePanel == null) return;
            LocalTerrainUI.Show(_cavePanel, Open != null);
            LocalTerrainUI.Show(_chamberPanel, SelectedChamber != null);
            LocalTerrainUI.Show(_sectionPanel, SelectedSection != null);
            LocalTerrainUI.Show(_waterPanel, Open != null);
            foreach (var sync in _syncs) sync();
            _problems.Clear();
            if (Open != null)
            {
                var problems = CaveDocument.Problems(Open);
                if (problems.Count == 0)
                {
                    var fine = LocalTerrainUI.Muted("Every chamber and passage is within the camera's limits.");
                    fine.style.color = LocalTerrainUI.GoodColour;
                    _problems.Add(fine);
                }
                foreach (var problem in problems)
                {
                    var line = LocalTerrainUI.Muted(problem);
                    line.style.color = LocalTerrainUI.WarningColour;
                    line.style.whiteSpace = WhiteSpace.Normal;
                    _problems.Add(line);
                }
                foreach (var note in _buried)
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
            var head = LocalTerrainUI.Heading(_report.Passed ? "Baked: a player can walk from the mouth to everywhere." : "Bake failed.");
            head.style.color = _report.Passed ? LocalTerrainUI.GoodColour : LocalTerrainUI.WarningColour;
            head.style.whiteSpace = WhiteSpace.Normal;
            _reportPanel.Add(head);
            if (_report.Failure != null) _reportPanel.Add(LocalTerrainUI.Muted(_report.Failure));
            _reportPanel.Add(LocalTerrainUI.Muted($"{_report.Triangles:N0} triangles in {_report.Pieces} pieces, {_report.Seconds:0.0} s."));
            if (_report.Stream > 0f) _reportPanel.Add(LocalTerrainUI.Muted($"Stream {_report.Stream:0} m long{(_report.Lake > 0f ? $", ending in a lake {_report.Lake * 2f:0} m across" : "")}."));
            if (_report.Holes > 0) _reportPanel.Add(LocalTerrainUI.Muted($"The mouth cut {_report.Holes} m² of terrain."));
            if (_report.Paths > 0f) _reportPanel.Add(LocalTerrainUI.Muted($"About {_report.Paths:0} m of worn path."));
            foreach (var note in _report.Notes)
            {
                var line = LocalTerrainUI.Muted(note);
                line.style.color = LocalTerrainUI.WarningColour;
                line.style.whiteSpace = WhiteSpace.Normal;
                _reportPanel.Add(line);
            }
            if (_report.Shallow > 0) _reportPanel.Add(LocalTerrainUI.Muted($"The ground above is less than {CaveField.COVER:0} m over the roof in {_report.Shallow} places; the roof was lowered there."));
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
            Deselect();
            Undo.ClearUndo(_state);
            Changed();
            Save();
            Debug.Log($"Deleted {label}. {string.Join(" ", notes)}");
        }

        private void LayOutAgain()
        {
            if (Open == null || !Open.Mouth(out var mouth, out var outward)) return;
            if (!EditorUtility.DisplayDialog(TITLE, $"Replace every chamber and passage of {Label(Open)} with a new {_newStyle} layout, seed {_newSeed}?", "Lay out", "Cancel")) return;
            Record("Lay out cave");
            var inward = Mathf.Atan2(-outward.x, -outward.z) * Mathf.Rad2Deg;
            CaveLayout.LayOut(Open, _newStyle, _newSeed, mouth.Floor, inward, _newDepth);
            Deselect();
            Changed();
        }

        // A new cave with its mouth at a place in the world, heading into the hill the given way.
        private void Place(Vector3 mouth, float inward)
        {
            Record("New cave");
            var cave = _state.Document.Add($"Cave {_state.Document.NextID}");
            CaveLayout.LayOut(cave, _newStyle, _newSeed, mouth, inward, _newDepth);
            _state.Cave = _state.Document.Caves.Count - 1;
            Deselect();
            _placing = false;
            Changed();
            Refresh();
        }

        private void AddChamber()
        {
            if (Open == null || SceneView.lastActiveSceneView == null) return;
            Record("Add chamber");
            Open.Chambers.Add(new CaveChamber { Floor = SceneView.lastActiveSceneView.pivot, Size = new Vector3(20f, 12f, 20f), Dome = 0.35f, Bulge = 0.1f });
            Deselect();
            _state.Chamber = Open.Chambers.Count - 1;
            Changed();
        }

        private void AddPassage()
        {
            var chamber = SelectedChamber;
            if (chamber == null) return;
            Record("Add passage");
            var ahead = chamber.Turn * Vector3.forward;
            var passage = new CavePassage();
            for (var i = 0; i < 4; i++)
                passage.Sections.Add(new CaveSection { Floor = chamber.Floor + ahead * (i * 8f), Width = CaveDocument.PASSAGE_WIDTH, Height = CaveDocument.PASSAGE_HEIGHT });
            Open.Passages.Add(passage);
            Deselect();
            _state.Passage = Open.Passages.Count - 1;
            _state.Section = 3;
            Changed();
        }

        private void AddSection()
        {
            var passage = SelectedPassage;
            var section = SelectedSection;
            if (section == null) return;
            Record("Add section");
            var last = _state.Section == passage.Sections.Count - 1;
            CaveSection added;
            if (last)
            {
                var way = section.Floor - passage.Sections[_state.Section - 1].Floor;
                added = new CaveSection { Floor = section.Floor + way.normalized * 8f, Width = section.Width, Height = section.Height };
            }
            else
            {
                var next = passage.Sections[_state.Section + 1];
                added = new CaveSection { Floor = (section.Floor + next.Floor) * 0.5f, Width = (section.Width + next.Width) * 0.5f, Height = (section.Height + next.Height) * 0.5f };
            }
            passage.Sections.Insert(_state.Section + 1, added);
            _state.Section++;
            Changed();
        }

        private void EditChamber(string what, Action<CaveChamber> edit)
        {
            if (SelectedChamber == null) return;
            Record(what);
            edit(SelectedChamber);
            Changed();
        }

        private void EditSection(string what, Action<CaveSection> edit)
        {
            if (SelectedSection == null) return;
            Record(what);
            edit(SelectedSection);
            Changed();
        }

        private static Vector3 Clamp(Vector3 size) => new(
            Mathf.Clamp(size.x, CaveDocument.MIN_CHAMBER_SIDE, CaveDocument.MAX_SIZE),
            Mathf.Clamp(size.y, CaveDocument.MIN_CHAMBER_HEIGHT, CaveDocument.MAX_SIZE),
            Mathf.Clamp(size.z, CaveDocument.MIN_CHAMBER_SIDE, CaveDocument.MAX_SIZE));

        private static string Label(Cave cave) => string.IsNullOrWhiteSpace(cave.Name) ? $"Cave {cave.ID}" : $"{cave.Name} ({cave.Style})";
    }
}
