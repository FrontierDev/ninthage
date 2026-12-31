using System;
using System.Collections.Generic;
using Game.Editor.WorldEditorV2.Data;
using System.Linq;
using Game.Editor.WorldEditorV2.UI;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.Editor.TreeStudio
{
    /// <summary>
    /// Makes what grows and lies about in the world. On the left is the library, in the middle a view of what is selected, on the
    /// right its settings. Each kind of thing is a <see cref="StudioKind"/>.
    /// </summary>
    internal sealed class TreeStudioWindow : EditorWindow
    {
        private const string TITLE = "Tree Studio";
        private const float WIDE = 780f;                 // pixels from which the three parts lie beside each other
        private const float LIBRARY_WIDTH = 240f, SETTINGS_WIDTH = 330f;
        private const float LIBRARY_HEIGHT = 210f, VIEW_HEIGHT = 280f;   // when they lie below each other
        private const long VIEW_DELAY_MS = 80;           // a dragged slider rebuilds the models at most this often
        private const long SCENE_DELAY_MS = 400;         // and those in the scene once it rests
        private const int NAME_LENGTH = 40;
        private const string DELETE_WARNING = "Its saved prefabs are deleted too, and any of them placed in a scene will be missing there. The files go to the recycle bin.";
        private const string DELETE_WARNING_TABLE = "It disappears from the world. The file goes to the recycle bin.";
        private static readonly string[] LEVELS = { "Near", "Middle", "Far" };
        private static readonly string[] SORTS = { "Sorted by kind", "Sorted by biome", "Sorted by zone" };   // by LibrarySort

        private enum LibrarySort { Kind, Biome, Zone }

        [SerializeField] private ScriptableObject _selected;
        [SerializeField] private LibrarySort _sort;
        [SerializeField] private string _search = "";
        [SerializeField] private int _form;
        [SerializeField] private int _model = StudioViewport.ALL;
        [SerializeField] private int _level;
        [SerializeField] private bool _wind;
        [SerializeField] private bool _inScene;
        [SerializeField] private SceneLayout _layout;
        [SerializeField] private Vector3 _spot;

        private readonly StudioKind[] _kinds = { new TreeKind(), new BushKind(), new FlowerKind(), new WaterKind(), new GroundKind(), new RockKind(), new LogKind() };
        private readonly StudioFields _fields = new();
        private readonly List<Action> _rows = new();                 // show the library's lines again
        private List<string> _zones = new();                         // the names of the Gameplay Editor's zones
        private StudioKind _kind;                                    // the kind of what is selected
        private StudioViewport _view;
        private VisualElement _body, _library, _middle, _side, _forms, _bar, _settings, _dot, _sceneRow;
        private ScrollView _list;
        private Label _message, _facts, _state;
        private Button _saveAll, _save, _clear;
        private IVisualElementScheduledItem _viewLater, _sceneLater;

        [MenuItem("Tools/Tree Studio")]
        private static void OpenWindow() => GetWindow<TreeStudioWindow>(TITLE);

        #region Lifecycle

        private void OnEnable()
        {
            minSize = new Vector2(360f, 600f);
            Undo.undoRedoPerformed += OnUndo;
            _fields.ShapeChanged += OnShapeChanged;
            _fields.LookChanged += OnLookChanged;
            _fields.HomesChanged += OnHomesChanged;
        }

        // Also runs before scripts reload. CreateGUI then shows everything again.
        private void OnDisable()
        {
            Undo.undoRedoPerformed -= OnUndo;
            _fields.ShapeChanged -= OnShapeChanged;
            _fields.LookChanged -= OnLookChanged;
            _fields.HomesChanged -= OnHomesChanged;
            _view?.Dispose();
            _view = null;
            foreach (var kind in _kinds) kind.ClearScene();
        }

        private void CreateGUI()
        {
            _zones = ZoneLayoutStore.AllNames();
            BuildFrame();
            foreach (var kind in _kinds) kind.Find();
            Select(_selected);
            if (_inScene && _selected != null) ShowInScene();
        }

        // Zones may have been added or renamed in the Gameplay Editor.
        private void OnFocus()
        {
            if (_view == null) return;
            var zones = ZoneLayoutStore.AllNames();
            if (string.Join("\n", zones) == string.Join("\n", _zones)) return;
            _zones = zones;
            Select(_selected);
        }

        private void OnUndo()
        {
            if (_selected == null || _view == null) return;
            _fields.Sync();
            ListItems();
            OnShapeChanged();
        }

        // Entries may have been added, renamed or deleted in the Project window.
        private void OnProjectChange()
        {
            if (_view == null) return;
            var before = Names();
            foreach (var kind in _kinds) kind.Find();
            if (Names() != before) Select(_selected);
        }

        private string Names()
        {
            var names = "";
            foreach (var kind in _kinds)
                foreach (var item in kind.Items) names += item != null ? $"{item.GetInstanceID()} {item.name}\n" : "gone\n";
            return names;
        }

        private void OnShapeChanged()
        {
            _viewLater?.Pause();
            _viewLater = rootVisualElement.schedule.Execute(ShowModels).StartingIn(VIEW_DELAY_MS);
            if (_inScene)
            {
                _sceneLater?.Pause();
                _sceneLater = rootVisualElement.schedule.Execute(ShowInScene).StartingIn(SCENE_DELAY_MS);
            }
            SyncState();
        }

        private void OnLookChanged()
        {
            _kind.Recolour(_selected);
            _view.Repaint();
            SyncState();
        }

        private void OnHomesChanged()
        {
            ListItems();
            SyncState();
        }

        #endregion

        #region Frame

        private void BuildFrame()
        {
            _view?.Dispose();
            rootVisualElement.Clear();
            _body = new VisualElement();
            _body.style.flexGrow = 1f;
            LocalTerrainUI.Pad(_body.style, 8f, 8f);
            _body.Add(BuildLibrary());
            _body.Add(BuildMiddle());
            _body.Add(BuildSide());
            rootVisualElement.Add(_body);
            _body.RegisterCallback<GeometryChangedEvent>(changed => Arrange(changed.newRect.width >= WIDE));
            Arrange(true);
        }

        private void Arrange(bool wide)
        {
            _body.style.flexDirection = wide ? FlexDirection.Row : FlexDirection.Column;
            _library.style.width = wide ? new StyleLength(LIBRARY_WIDTH) : new StyleLength(StyleKeyword.Auto);
            _library.style.height = wide ? new StyleLength(StyleKeyword.Auto) : new StyleLength(LIBRARY_HEIGHT);
            _library.style.marginRight = wide ? 8f : 0f;
            _library.style.marginBottom = wide ? 0f : 8f;
            _middle.style.flexGrow = wide ? 1f : 0f;
            _middle.style.flexBasis = wide ? new StyleLength(0f) : new StyleLength(StyleKeyword.Auto);
            _middle.style.height = wide ? new StyleLength(StyleKeyword.Auto) : new StyleLength(VIEW_HEIGHT);
            _side.style.width = wide ? new StyleLength(SETTINGS_WIDTH) : new StyleLength(StyleKeyword.Auto);
            _side.style.flexGrow = wide ? 0f : 1f;
            _side.style.flexBasis = wide ? new StyleLength(StyleKeyword.Auto) : new StyleLength(0f);
            _side.style.marginLeft = wide ? 8f : 0f;
            _side.style.marginTop = wide ? 0f : 8f;
        }

        private VisualElement BuildLibrary()
        {
            _library = new VisualElement();
            _library.style.flexShrink = 0f;
            var search = new ToolbarSearchField { value = _search, tooltip = "Finds entries by their name, kind, biomes and zones." };
            search.style.width = new StyleLength(StyleKeyword.Auto);
            search.style.marginLeft = search.style.marginRight = 0f;
            search.style.flexShrink = 0f;
            search.RegisterValueChangedCallback(changed =>
            {
                _search = changed.newValue ?? "";
                ListItems();
            });
            _library.Add(search);
            var sort = new DropdownField(new List<string>(SORTS), (int)_sort) { tooltip = "An entry shows under each of its biomes or zones." };
            sort.style.marginLeft = sort.style.marginRight = 0f;
            sort.style.marginTop = 4f;
            sort.style.marginBottom = 4f;
            sort.style.flexShrink = 0f;
            sort.RegisterValueChangedCallback(changed =>
            {
                _sort = (LibrarySort)Array.IndexOf(SORTS, changed.newValue);
                ListItems();
            });
            _library.Add(sort);
            _list = LocalTerrainUI.Well();
            _list.style.flexGrow = 1f;
            _library.Add(_list);
            var buttons = LocalTerrainUI.Row();
            buttons.style.marginTop = 4f;
            Button add = null;
            add = LocalTerrainUI.Button("Add", "Makes a new entry: one to start from, or one nobody planned.", () => ShowAddMenu(add.worldBound));
            buttons.Add(add);
            buttons.Add(LocalTerrainUI.Button("Duplicate", "Makes a new entry from the one that is selected.", () =>
            {
                if (_selected != null) Select(_kind.Duplicate(_selected));
            }));
            buttons.Add(LocalTerrainUI.Button("Delete", "Deletes the entry that is selected, with its saved prefabs if it has any.", DeleteSelected));
            _saveAll = LocalTerrainUI.Button("Save all", "Saves every entry that has changed since it was last saved, with its prefabs.", SaveAll);
            buttons.Add(_saveAll);
            _library.Add(buttons);
            return _library;
        }

        private VisualElement BuildMiddle()
        {
            _middle = new VisualElement();
            _middle.style.flexShrink = 0f;
            _forms = new Toolbar();
            _forms.style.height = 26f;
            _forms.style.flexShrink = 0f;
            _middle.Add(_forms);
            _view = new StudioViewport();
            _view.style.flexGrow = 1f;
            _view.style.flexBasis = 0f;
            _view.tooltip = "Drag to turn, scroll to come closer, drag with the right button to move, double-click to go back.";
            _middle.Add(_view);
            _bar = new Toolbar();
            _bar.style.height = 24f;
            _bar.style.flexShrink = 0f;
            _middle.Add(_bar);

            var under = LocalTerrainUI.Row(true);
            under.style.marginTop = 4f;
            var scene = _sceneRow = LocalTerrainUI.Row(true);
            var where = LocalTerrainUI.Muted("In the open scene:");
            where.style.marginRight = 6f;
            scene.Add(where);
            scene.Add(LocalTerrainUI.Button("Side by side", "Stands every form of what is selected round the middle of the Scene view, on your ground and in your light. It is not saved with the scene.", () => ShowHere(SceneLayout.Row)));
            scene.Add(LocalTerrainUI.Button("Groups", "Stands loose groups there, with open ground between them: of what is selected and everything of its kind that shares a biome or zone with it.", () => ShowHere(SceneLayout.Groups)));
            _clear = LocalTerrainUI.Button("Clear", "Takes them away again.", ClearScene);
            scene.Add(_clear);
            _facts = LocalTerrainUI.Muted("");
            under.Add(scene);
            under.Add(LocalTerrainUI.Spring());
            under.Add(_facts);
            _middle.Add(under);
            _message = LocalTerrainUI.Muted("");
            _message.style.color = LocalTerrainUI.WarningColour;
            _middle.Add(_message);
            Say(null);
            return _middle;
        }

        private VisualElement BuildSide()
        {
            _side = new VisualElement();
            _side.style.flexShrink = 0f;
            var scroll = new ScrollView();
            scroll.style.flexGrow = 1f;
            scroll.style.flexBasis = 0f;
            _settings = scroll.contentContainer;
            _settings.style.paddingRight = 6f;
            _side.Add(scroll);

            var card = LocalTerrainUI.Card();
            card.style.marginTop = 8f;
            var row = LocalTerrainUI.Row();
            _dot = LocalTerrainUI.Dot(LocalTerrainUI.GoodColour);
            _state = new Label();
            _state.style.flexShrink = 1f;
            _state.style.whiteSpace = WhiteSpace.Normal;
            row.Add(_dot);
            row.Add(_state);
            row.Add(LocalTerrainUI.Spring());
            _save = LocalTerrainUI.MainButton("Save prefabs", "Writes every form with its distance levels, shadow mesh and colliders. Saving again updates the same prefabs, and everything already placed from them.", () => Save(_kind, _selected, true));
            _save.style.marginRight = 0f;
            _save.style.flexShrink = 0f;
            row.Add(_save);
            card.Add(row);
            _side.Add(card);
            return _side;
        }

        #endregion

        #region Library

        private void Select(ScriptableObject item)
        {
            _selected = null;
            foreach (var kind in _kinds)
                foreach (var entry in kind.Items)
                    if (_selected == null || entry == item)
                    {
                        _selected = entry;
                        _kind = kind;
                    }
            ListItems();
            var any = _selected != null;
            _middle.visible = any;
            _side.visible = any;
            if (!any) return;
            _form = Mathf.Clamp(_form, 0, _kind.Forms.Count - 1);
            BuildSettings();
            ShowModels();
        }

        private void ListItems()
        {
            _list.Clear();
            _rows.Clear();
            switch (_sort)
            {
                case LibrarySort.Biome:
                    foreach (var biome in StudioHomes.BIOMES) ListGroup(biome, (_, homes) => homes.Biomes.Contains(biome));
                    ListGroup("No biome yet", (_, homes) => homes.Biomes.Count == 0);
                    break;
                case LibrarySort.Zone:
                    foreach (var zone in AllZones()) ListGroup(zone, (_, homes) => homes.Zones.Contains(zone));
                    ListGroup("No zone yet", (kind, homes) => kind.KnowsZones && homes.Zones.Count == 0);
                    break;
                default:
                    foreach (var kind in _kinds)
                    {
                        var group = ListGroup(kind.Title, (other, _) => other == kind);
                        if (kind.Items.Count == 0) group?.Add(BuildEmpty(kind));
                        else if (_search.Length == 0 && kind.NotAdded.Count > 0) group.Add(BuildMissing(kind));
                    }
                    break;
            }
        }

        // A heading that folds, and under it the entries that belong there. While something is searched for, empty ones are left out.
        private VisualElement ListGroup(string title, Func<StudioKind, StudioHomes, bool> belongs)
        {
            var rows = new List<VisualElement>();
            foreach (var kind in _kinds)
                foreach (var item in kind.Items)
                    if (belongs(kind, kind.Homes(item)) && Found(kind, item)) rows.Add(BuildItem(kind, item));
            if (rows.Count == 0 && _search.Length > 0) return null;
            var group = LocalTerrainUI.Section(title, _sort == LibrarySort.Kind || rows.Count > 0);
            group.text = $"{title}  {rows.Count}";
            foreach (var row in rows) group.Add(row);
            _list.Add(group);
            return group;
        }

        private bool Found(StudioKind kind, ScriptableObject item)
        {
            bool Has(string text) => text.IndexOf(_search, StringComparison.OrdinalIgnoreCase) >= 0;
            var homes = kind.Homes(item);
            return _search.Length == 0 || Has(item.name) || Has(kind.Title) || homes.Biomes.Exists(Has) || homes.Zones.Exists(Has);
        }

        // Those of the Gameplay Editor, and those that entries name although they are gone or renamed there.
        private IEnumerable<string> AllZones()
        {
            var zones = new SortedSet<string>(_zones);
            foreach (var kind in _kinds)
                foreach (var item in kind.Items) zones.UnionWith(kind.Homes(item).Zones);
            return zones;
        }

        private VisualElement BuildEmpty(StudioKind kind)
        {
            var empty = LocalTerrainUI.Card();
            empty.Add(LocalTerrainUI.Muted("Nothing here yet."));
            empty.Add(LocalTerrainUI.MainButton($"Add starting {kind.Noun}", "Makes the ones to start from.", () =>
            {
                kind.AddMissing();
                Select(kind.Items[0]);
            }));
            return empty;
        }

        private VisualElement BuildMissing(StudioKind kind)
        {
            var names = kind.NotAdded;
            return LocalTerrainUI.Button($"Add missing {kind.Noun}  ({names.Count})", $"Makes the ones to start from that you don't have: {string.Join(", ", names)}.", () =>
            {
                kind.AddMissing();
                Select(kind.Items.First(item => item.name == names[0]));
            });
        }

        private void DeleteSelected()
        {
            if (_selected == null) return;
            if (!EditorUtility.DisplayDialog($"Delete {_selected.name}?", _kind.HasPrefabs ? DELETE_WARNING : DELETE_WARNING_TABLE, "Delete", "Cancel")) return;
            if (_inScene) ClearScene();
            var kind = _kind;
            var place = kind.Items.ToList().IndexOf(_selected);
            var problem = kind.Delete(_selected);
            Select(kind.Items.Count > 0 ? kind.Items[Mathf.Clamp(place, 0, kind.Items.Count - 1)] : null);
            Say(problem ?? (kind.HasPrefabs ? null : kind.Remark));
        }

        private void ShowAddMenu(Rect button)
        {
            var menu = new GenericMenu();
            foreach (var kind in _kinds)
            {
                var invented = false;
                foreach (var starter in kind.Starters)
                {
                    if (starter.Invented && !invented) menu.AddSeparator($"{kind.Title}/");
                    invented = starter.Invented;
                    menu.AddItem(new GUIContent($"{kind.Title}/{starter.Name}"), false, () => Select(kind.Add(starter)));
                }
                menu.AddSeparator($"{kind.Title}/");
                menu.AddItem(new GUIContent($"{kind.Title}/All of these that are missing"), false, () =>
                {
                    kind.AddMissing();
                    Select(_selected);
                });
                menu.AddItem(new GUIContent($"{kind.Title}/One nobody planned"), false, () => Select(kind.Invent()));
            }
            menu.DropDown(button);
        }

        private VisualElement BuildItem(StudioKind kind, ScriptableObject item)
        {
            var row = LocalTerrainUI.Row();
            row.style.height = 24f;
            LocalTerrainUI.Pad(row.style, 6f, 0f);
            row.Add(LocalTerrainUI.Dot(kind.Swatch(item)));
            var name = new Label(item.name);
            name.style.flexShrink = 1f;
            name.style.overflow = Overflow.Hidden;
            name.style.textOverflow = TextOverflow.Ellipsis;
            row.Add(name);
            if (_sort != LibrarySort.Kind) row.Add(LocalTerrainUI.Muted(kind.One));
            row.Add(LocalTerrainUI.Spring());
            var changed = LocalTerrainUI.Muted("Not saved");
            changed.tooltip = kind.HasPrefabs ? "Its prefabs are missing or older than its settings." : "The game still shows it as it was last saved, or not at all.";
            changed.style.color = LocalTerrainUI.WarningColour;
            changed.style.flexShrink = 0f;
            row.Add(changed);
            LocalTerrainUI.Hover(row, () => LocalTerrainUI.RowColour(item == _selected), () => LocalTerrainUI.RowHoverColour(item == _selected));
            row.RegisterCallback<ClickEvent>(_ => Select(item));
            void Sync() => LocalTerrainUI.Show(changed, kind.NeedsSaving(item));
            Sync();
            _rows.Add(Sync);
            return row;
        }

        #endregion

        #region Selection

        // The tabs, the settings and the line under the view, for the form that is open.
        private void BuildSettings()
        {
            _forms.Clear();
            for (var i = 0; i < _kind.Forms.Count; i++)
            {
                var form = i;
                var tab = LocalTerrainUI.Tab($"{_kind.Forms[i]}  {_kind.Count(_selected, i)}", () =>
                {
                    _form = form;
                    _model = StudioViewport.ALL;
                    BuildSettings();
                    ShowModels();
                });
                LocalTerrainUI.MarkTab(tab, i == _form);
                _forms.Add(tab);
            }
            _settings.Clear();
            _fields.Start(_selected);
            AddName();
            BuildHomes();
            _kind.BuildSettings(_settings, _selected, _form, _fields);
            SyncState();
        }

        private void BuildHomes()
        {
            var section = LocalTerrainUI.Section(_kind.Where);
            section.Add(LocalTerrainUI.Muted("Biomes"));
            _fields.Homes(section, StudioHomes.BIOMES, () => _kind.Homes(_selected).Biomes);
            _settings.Add(section);
            if (!_kind.KnowsZones) return;
            var zones = new SortedSet<string>(_zones);
            zones.UnionWith(_kind.Homes(_selected).Zones);
            section.Add(LocalTerrainUI.Muted(zones.Count > 0 ? "Zones" : "Zones that you name in the Gameplay Editor show up here."));
            _fields.Homes(section, zones, () => _kind.Homes(_selected).Zones);
        }

        // The entry's name. Renaming moves what it saved along with it.
        private void AddName()
        {
            var name = new TextField("Name") { isDelayed = true, maxLength = NAME_LENGTH, tooltip = "Press Enter to rename it. Its saved prefabs are renamed with it." };
            LocalTerrainUI.Name(name.labelElement);
            name.SetValueWithoutNotify(_selected.name);
            name.RegisterValueChangedCallback(changed => Rename(name, changed.newValue.Trim()));
            _settings.Add(name);
        }

        private void Rename(TextField field, string name)
        {
            var item = _selected;
            if (name == item.name) return;
            var problem = name.Length == 0 || !name.All(letter => char.IsLetterOrDigit(letter) || letter == ' ' || letter == '-')
                ? "Use letters, digits, spaces and hyphens."
                : _kind.Rename(item, name);
            if (problem != null)
            {
                field.SetValueWithoutNotify(item.name);
                ShowNotification(new GUIContent(problem));
                return;
            }
            Select(item);
        }

        private void BuildBar()
        {
            _bar.Clear();
            var count = _kind.Count(_selected, _form);
            if (_model >= count) _model = StudioViewport.ALL;
            if (count > 1)
            {
                AddChoice("All", "All of them side by side.", _model == StudioViewport.ALL, () => _model = StudioViewport.ALL);
                for (var i = 0; i < count; i++)
                {
                    var model = i;
                    AddChoice($"{i + 1}", "Only this one.", _model == i, () => _model = model);
                }
            }
            _bar.Add(LocalTerrainUI.Spring());
            if (_kind.Sways) AddChoice("Wind", "Lets the wind blow in the view.", _wind, () => _wind = !_wind);
            for (var i = 0; i < LEVELS.Length; i++)
            {
                var level = i;
                AddChoice(LEVELS[i], "The model that is drawn at this distance, seen close up.", _level == i, () => _level = level);
            }
        }

        private void AddChoice(string text, string tooltip, bool on, Action choose)
        {
            var button = LocalTerrainUI.BarButton(text, tooltip, () =>
            {
                choose();
                SyncView();
            });
            LocalTerrainUI.MarkTab(button, on);
            _bar.Add(button);
        }

        private void ShowModels()
        {
            if (_view == null || _selected == null) return;
            _view.Show(_kind.BuildModels(_selected, _form, out var problem));
            Say(problem);
            for (var i = 0; i < _kind.Forms.Count; i++) ((Button)_forms[i]).text = $"{_kind.Forms[i]}  {_kind.Count(_selected, i)}";
            SyncView();
        }

        private void SyncView()
        {
            BuildBar();
            _view.Pick(_model, _level);
            _view.PlayWind(_wind && _kind.Sways);
            _facts.text = _kind.Facts ?? _view.Facts();
        }

        private void SyncState()
        {
            foreach (var row in _rows) row();
            var waiting = _kind.NeedsSaving(_selected);
            _dot.style.backgroundColor = waiting ? LocalTerrainUI.WarningColour : LocalTerrainUI.GoodColour;
            var what = _kind.HasPrefabs ? "Prefabs are" : "The game is";
            _state.text = waiting ? $"{what} not up to date" : $"{what} up to date";
            _save.text = _kind.HasPrefabs ? "Save prefabs" : "Save";
            LocalTerrainUI.Show(_sceneRow, _kind.HasPrefabs);
            LocalTerrainUI.Show(_clear, _inScene);
            var others = false;
            foreach (var kind in _kinds)
                foreach (var item in kind.Items) others |= item != _selected && kind.NeedsSaving(item);
            _saveAll.SetEnabled(others);
        }

        private void Say(string text)
        {
            _message.text = text ?? "";
            LocalTerrainUI.Show(_message, !string.IsNullOrEmpty(text));
        }

        #endregion

        #region Saving

        private bool Save(StudioKind kind, ScriptableObject item, bool point)
        {
            var folder = kind.Save(item, out var problem);
            Say(problem);
            if (folder != null && point) EditorGUIUtility.PingObject(AssetDatabase.LoadMainAssetAtPath(folder));
            SyncState();
            return folder != null;
        }

        private void SaveAll()
        {
            foreach (var kind in _kinds)
                foreach (var item in kind.Items)
                    if (kind.NeedsSaving(item) && !Save(kind, item, false)) return;
        }

        #endregion

        #region Open scene

        private void ShowHere(SceneLayout layout)
        {
            var view = SceneView.lastActiveSceneView;
            if (view == null)
            {
                Say("Open a Scene view first.");
                return;
            }
            _spot = view.pivot;
            _layout = layout;
            _inScene = true;
            ShowInScene();
        }

        private void ShowInScene()
        {
            foreach (var kind in _kinds)
                if (kind != _kind) kind.ClearScene();
            Say(_kind.ShowInScene(_selected, _layout, _spot));
            SyncState();
        }

        private void ClearScene()
        {
            _inScene = false;
            _sceneLater?.Pause();
            foreach (var kind in _kinds) kind.ClearScene();
            SyncState();
        }

        #endregion
    }
}
