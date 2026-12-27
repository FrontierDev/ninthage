using System.Collections.Generic;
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
        private const float LIBRARY_WIDTH = 220f, SETTINGS_WIDTH = 330f;
        private const float LIBRARY_HEIGHT = 128f, VIEW_HEIGHT = 280f;   // when they lie below each other
        private const long VIEW_DELAY_MS = 80;           // a dragged slider rebuilds the models at most this often
        private const long SCENE_DELAY_MS = 400;         // and those in the scene once it rests
        private const int NAME_LENGTH = 40;
        private static readonly string[] LEVELS = { "Near", "Middle", "Far" };

        [SerializeField] private ScriptableObject _selected;
        [SerializeField] private int _form;
        [SerializeField] private int _model = StudioViewport.ALL;
        [SerializeField] private int _level;
        [SerializeField] private bool _wind;
        [SerializeField] private bool _inScene;
        [SerializeField] private SceneLayout _layout;
        [SerializeField] private Vector3 _spot;

        private readonly StudioKind[] _kinds = { new TreeKind(), new BushKind(), new FlowerKind() };   // logs and boulders come here
        private readonly StudioFields _fields = new();
        private readonly List<System.Action> _rows = new();          // show the library's lines again
        private StudioKind _kind;                                    // the kind of what is selected
        private StudioViewport _view;
        private VisualElement _body, _library, _middle, _side, _forms, _bar, _settings, _dot;
        private ScrollView _list;
        private Label _message, _facts, _state;
        private Button _saveAll, _clear;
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
        }

        // Also runs before scripts reload. CreateGUI then shows everything again.
        private void OnDisable()
        {
            Undo.undoRedoPerformed -= OnUndo;
            _fields.ShapeChanged -= OnShapeChanged;
            _fields.LookChanged -= OnLookChanged;
            _view?.Dispose();
            _view = null;
            foreach (var kind in _kinds) kind.ClearScene();
        }

        private void CreateGUI()
        {
            BuildFrame();
            foreach (var kind in _kinds) kind.Find();
            Select(_selected);
            if (_inScene && _selected != null) ShowInScene();
        }

        private void OnUndo()
        {
            if (_selected == null || _view == null) return;
            _fields.Sync();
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
            _list = LocalTerrainUI.Well();
            _list.style.flexGrow = 1f;
            _library.Add(_list);
            var buttons = LocalTerrainUI.Row();
            buttons.style.marginTop = 4f;
            buttons.Add(LocalTerrainUI.Button("Add", "Makes a new entry: one to start from, or one nobody planned.", ShowAddMenu));
            buttons.Add(LocalTerrainUI.Button("Duplicate", "Makes a new entry from the one that is selected.", () =>
            {
                if (_selected != null) Select(_kind.Duplicate(_selected));
            }));
            _saveAll = LocalTerrainUI.Button("Save all", "Writes the prefabs of every entry that has changed since they were last saved.", SaveAll);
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

            var scene = LocalTerrainUI.Row(true);
            scene.style.marginTop = 4f;
            var where = LocalTerrainUI.Muted("In the open scene:");
            where.style.marginRight = 6f;
            scene.Add(where);
            scene.Add(LocalTerrainUI.Button("Side by side", "Stands every form of what is selected round the middle of the Scene view, on your ground and in your light. It is not saved with the scene.", () => ShowHere(SceneLayout.Row)));
            scene.Add(LocalTerrainUI.Button("Groups", "Stands loose groups of everything of this kind there, with open ground between them.", () => ShowHere(SceneLayout.Groups)));
            _clear = LocalTerrainUI.Button("Clear", "Takes them away again.", ClearScene);
            scene.Add(_clear);
            _facts = LocalTerrainUI.Muted("");
            scene.Add(LocalTerrainUI.Spring());
            scene.Add(_facts);
            _middle.Add(scene);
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
            var save = LocalTerrainUI.MainButton("Save prefabs", "Writes every form with its distance levels, shadow mesh and colliders. Saving again updates the same prefabs, and everything already placed from them.", () => Save(_kind, _selected, true));
            save.style.marginRight = 0f;
            save.style.flexShrink = 0f;
            row.Add(save);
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
            foreach (var kind in _kinds)
            {
                var heading = LocalTerrainUI.Heading(kind.Title);
                LocalTerrainUI.Pad(heading.style, 8f, 6f);
                _list.Add(heading);
                foreach (var item in kind.Items) _list.Add(BuildItem(kind, item));
                if (kind.Items.Count > 0) continue;
                var empty = LocalTerrainUI.Card();
                empty.Add(LocalTerrainUI.Muted("Nothing here yet."));
                empty.Add(LocalTerrainUI.MainButton($"Add starting {kind.Noun}", "Makes the ones to start from.", () =>
                {
                    kind.AddMissing();
                    Select(kind.Items[0]);
                }));
                _list.Add(empty);
            }
        }

        private void ShowAddMenu()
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
            menu.ShowAsContext();
        }

        private VisualElement BuildItem(StudioKind kind, ScriptableObject item)
        {
            var row = LocalTerrainUI.Row();
            row.style.height = 24f;
            LocalTerrainUI.Pad(row.style, 10f, 0f);
            row.Add(LocalTerrainUI.Dot(kind.Swatch(item)));
            var name = new Label(item.name);
            name.style.flexShrink = 1f;
            row.Add(name);
            row.Add(LocalTerrainUI.Spring());
            var changed = LocalTerrainUI.Muted("Not saved");
            changed.tooltip = "Its prefabs are missing or older than its settings.";
            changed.style.color = LocalTerrainUI.WarningColour;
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
            _kind.BuildSettings(_settings, _selected, _form, _fields);
            SyncState();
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
            AddChoice("Wind", "Lets the wind blow in the view.", _wind, () => _wind = !_wind);
            for (var i = 0; i < LEVELS.Length; i++)
            {
                var level = i;
                AddChoice(LEVELS[i], "The model that is drawn at this distance, seen close up.", _level == i, () => _level = level);
            }
        }

        private void AddChoice(string text, string tooltip, bool on, System.Action choose)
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
            _view.PlayWind(_wind);
            _facts.text = _view.Facts();
        }

        private void SyncState()
        {
            foreach (var row in _rows) row();
            var waiting = _kind.NeedsSaving(_selected);
            _dot.style.backgroundColor = waiting ? LocalTerrainUI.WarningColour : LocalTerrainUI.GoodColour;
            _state.text = waiting ? "Prefabs are not up to date" : "Prefabs are up to date";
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
            foreach (var kind in _kinds) kind.ClearScene();
            SyncState();
        }

        #endregion
    }
}
