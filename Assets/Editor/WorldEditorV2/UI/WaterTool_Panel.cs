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
    // The water tab's panel: the state of the tiles on top, the list of water below it, and the settings of what is selected. Beside
    // each other when the window is wide. Parts are built once and then only show new values, so a slider can be dragged
    // while everything else follows.
    internal sealed partial class WaterTool
    {
        private const int LAND = -1;                 // selects the settings all rivers and marshes share
        private const float WIDE = 660f;             // pixels from which the list lies beside the settings
        private const float LIST_WIDTH = 250f, LIST_HEIGHT = 206f;
        private const float ROW_HEIGHT = 24f;
        private const int MAX_ROWS = 200;            // the nearest ones; the others are found by searching or by moving the view
        private const int NEARBY = 0, ANYWHERE = 1, NOT_APPLIED = 2, WITH_PROBLEMS = 3;   // what the list shows, in the order of its menu
        private static readonly List<string> FILTERS = new() { "Near the view", "Everywhere", "Not applied yet", "With problems" };

        // One line of the list. Lines are reused: the ID is that of the body it shows now.
        private sealed class Row
        {
            internal int ID;
            internal VisualElement Root, Dot, Pending;
            internal Label Name, Detail, Problems;
        }

        private VisualElement _root, _broken, _whole, _split, _side, _inspector, _notes, _tilesDot;
        private Label _brokenText, _tilesTitle, _tilesText;
        private Button _apply, _remove, _rebuild;
        private ToolbarSearchField _search;
        private DropdownField _filter;
        private Label _count;
        private Row _land;
        private bool _relist;                           // what the list shows has to be picked again
        private ScrollView _list;
        private readonly List<Row> _rows = new();
        private readonly List<Action> _syncs = new();   // show the selection's values again
        private WaterDocument _shownDocument;           // what the settings were built for
        private int _shown;
        private string _shownNotes;
        private bool _wide;

        internal override VisualElement Build()
        {
            _root = new VisualElement();
            _rows.Clear();
            _syncs.Clear();
            _shownDocument = null;
            _shownNotes = null;
            _relist = true;
            _wide = false;

            _broken = new VisualElement();
            LocalTerrainUI.Pad(_broken.style, 12f, 12f);
            _brokenText = new Label();
            _brokenText.style.whiteSpace = WhiteSpace.Normal;
            _brokenText.style.marginBottom = 8f;
            _broken.Add(LocalTerrainUI.Heading("The saved water can't be read"));
            _broken.Add(_brokenText);
            var choices = LocalTerrainUI.Row(true);
            choices.Add(LocalTerrainUI.Button("Try again", "Reads the file again.", Reload));
            choices.Add(LocalTerrainUI.Button("Start empty", "The file is only replaced when you save.", StartEmpty));
            _broken.Add(choices);
            _root.Add(_broken);

            _whole = new VisualElement();
            _whole.style.flexGrow = 1f;
            LocalTerrainUI.Pad(_whole.style, 8f, 8f);
            _whole.Add(BuildTiles());
            _notes = new VisualElement();
            _notes.style.flexShrink = 0f;
            _whole.Add(_notes);
            _split = new VisualElement();
            _split.style.flexGrow = 1f;
            _split.style.flexBasis = 0f;
            _split.style.marginTop = 8f;
            _split.Add(BuildSide());
            var settings = new ScrollView();
            settings.style.flexGrow = 1f;
            settings.style.flexBasis = 0f;
            _inspector = settings.contentContainer;
            _inspector.style.paddingRight = 6f;
            _split.Add(settings);
            _whole.Add(_split);
            _root.Add(_whole);

            _root.RegisterCallback<GeometryChangedEvent>(changed => Arrange(changed.newRect.width >= WIDE));
            Arrange(false);
            Sync();
            return _root;
        }

        private void Arrange(bool wide)
        {
            if (wide == _wide && _side.style.marginBottom.keyword != StyleKeyword.Null) return;
            _wide = wide;
            _split.style.flexDirection = wide ? FlexDirection.Row : FlexDirection.Column;
            _side.style.width = wide ? new StyleLength(LIST_WIDTH) : new StyleLength(StyleKeyword.Auto);
            _side.style.marginRight = wide ? 12f : 0f;
            _side.style.marginBottom = wide ? 0f : 8f;
            _list.style.flexGrow = wide ? 1f : 0f;
            _list.style.maxHeight = wide ? new StyleLength(StyleKeyword.None) : new StyleLength(LIST_HEIGHT);
        }

        // Whether the water here is on the tiles, and the two buttons that change that.
        private VisualElement BuildTiles()
        {
            var card = LocalTerrainUI.Card();
            var top = LocalTerrainUI.Row(true);
            _tilesDot = LocalTerrainUI.Dot(LocalTerrainUI.GoodColour);
            _tilesTitle = LocalTerrainUI.Heading("");
            top.Add(_tilesDot);
            top.Add(_tilesTitle);
            top.Add(LocalTerrainUI.Spring());
            _remove = LocalTerrainUI.Button("Remove water", "Takes the water and its erosion off every tile. The ground goes back to your terrain edits. Everything stays in this list, so you can apply it again.", () => RunOnTiles(true));
            _apply = LocalTerrainUI.MainButton("", "Shapes and paints the ground round the water and builds it on the exported tiles that your changes touch. Applying again starts from the ground as it was before water, so it never erodes twice.", () => Apply());
            _apply.style.marginRight = 0f;
            top.Add(_remove);
            top.Add(_apply);
            card.Add(top);
            _tilesText = LocalTerrainUI.Muted("");
            _tilesText.style.flexGrow = _tilesText.style.flexShrink = 1f;
            _tilesText.style.flexBasis = 0f;
            var bottom = LocalTerrainUI.Row();
            bottom.style.marginTop = 4f;
            bottom.Add(_tilesText);
            _rebuild = LocalTerrainUI.Button("Rebuild all", "Works out every river again and builds every tile with water, not only those that changed. Applying does that by itself after an update that needs it.", () => Apply(true));
            _rebuild.style.marginRight = 0f;
            _rebuild.style.flexShrink = 0f;
            bottom.Add(_rebuild);
            card.Add(bottom);
            return card;
        }

        private VisualElement BuildSide()
        {
            _side = new VisualElement();
            _side.style.flexShrink = 0f;
            var add = LocalTerrainUI.Row();
            void Add(string text, string tooltip, Action clicked)
            {
                var button = LocalTerrainUI.Button(text, tooltip, clicked);
                button.style.flexGrow = 1f;
                button.style.flexBasis = 0f;
                button.style.paddingLeft = button.style.paddingRight = 2f;
                add.Add(button);
            }
            Add("+ River", "Then click the terrain to place its nodes, from its high end to its low end.", NewRiver);
            Add("+ Lake", "A square lake at the centre of the Scene view. Drag its outline afterwards.", NewLake);
            Add("+ Marsh", "Spreads over the gentle ground round the centre of the Scene view. Drag its outline afterwards.", () => NewMarsh(SceneCentreOnTerrain(), $"Marsh {_document.NextID}"));
            add[2].style.marginRight = 0f;
            _side.Add(add);

            void Relist()
            {
                _relist = true;
                SyncRows();
            }
            var find = LocalTerrainUI.Row();
            find.style.marginTop = find.style.marginBottom = 2f;
            _search = new ToolbarSearchField { tooltip = "Finds water by its name, in the whole world." };
            _search.style.width = StyleKeyword.Auto;
            _search.style.flexGrow = _search.style.flexShrink = 1f;
            _search.style.flexBasis = 0f;
            _search.style.marginLeft = 0f;
            _search.style.marginRight = 4f;
            _search.RegisterValueChangedCallback(_ => Relist());
            find.Add(_search);
            _filter = new DropdownField(FILTERS, NEARBY) { tooltip = $"What the list shows, nearest first. Near is within {NEAR / 1000f:0.#} km of the Scene view." };
            _filter.style.width = 112f;
            _filter.style.flexShrink = 0f;
            _filter.style.marginLeft = _filter.style.marginRight = 0f;
            _filter.RegisterValueChangedCallback(_ => Relist());
            find.Add(_filter);
            _side.Add(find);

            _list = LocalTerrainUI.Well();
            _list.style.marginTop = 2f;
            _side.Add(_list);
            _count = LocalTerrainUI.Muted("");
            _count.style.marginTop = 3f;
            _side.Add(_count);
            _land = NewRow();
            _land.ID = LAND;
            _land.Root.style.marginTop = 4f;
            _land.Dot.style.backgroundColor = Color.gray;
            _land.Name.text = "Season and biomes";
            _land.Detail.text = "all rivers";
            _land.Pending.style.visibility = Visibility.Hidden;
            _side.Add(_land.Root);

            var preview = new Toggle { text = "Preview what is not on the tiles", value = _showPlaceholder };
            preview.tooltip = "Shows water that is not on the tiles yet, or has changed since, as a blank surface. The orange lines are where it meets the ground: for a lake on the open tiles, for a river once its bed is cut.";
            preview.style.marginLeft = 0f;
            preview.style.marginTop = 4f;
            preview.RegisterValueChangedCallback(changed =>
            {
                _showPlaceholder = changed.newValue;
                EditorPrefs.SetBool(PLACEHOLDER_KEY, _showPlaceholder);
                UpdatePlaceholder();
                SceneView.RepaintAll();
            });
            _side.Add(preview);
            return _side;
        }

        // Shows everything as it is now.
        private void Sync()
        {
            RaiseStateChanged();
            if (_look && _document != null) LookAround();
            if (_root == null) return;
            LocalTerrainUI.Show(_broken, _document == null);
            LocalTerrainUI.Show(_whole, _document != null);
            if (_document == null)
            {
                _brokenText.text = _error ?? "No water is loaded.";
                return;
            }
            SyncTiles();
            SyncRows();
            if (_shownDocument != _document || _shown != _selected) BuildInspector();
            else foreach (var sync in _syncs) sync();
            SyncNotes();
        }

        private void SyncTiles()
        {
            var changed = 0;
            foreach (var body in _document.Bodies)
                if (!IsApplied(body)) changed++;
            if (_applied != null)
                foreach (var body in _applied.Bodies)
                    if (_document.Find(body.ID) == null) changed++;
            var left = _applied?.Unfinished.Count ?? 0;   // by a run that was stopped
            _tilesDot.style.backgroundColor = _onTiles && changed == 0 && left == 0 ? LocalTerrainUI.GoodColour : LocalTerrainUI.WarningColour;
            LocalTerrainUI.Show(_tilesDot, _onTiles || _document.Bodies.Count > 0);
            _tilesTitle.text = !_onTiles ? "Not on the tiles" : changed > 0 ? $"{Count(changed, "change")} to apply" : left > 0 ? $"{Count(left, "tile")} left to build" : "On the tiles";
            _tilesText.text = _onTiles ? "To sculpt the ground again, remove the water first." : "Export from the World Editor and sculpt the ground first, then apply the water.";
            _apply.text = Dirty ? "Save and apply" : "Apply to tiles";
            _apply.SetEnabled(_document.Bodies.Count > 0 || _onTiles);
            _remove.SetEnabled(_onTiles);
            LocalTerrainUI.Show(_rebuild, _onTiles);
        }

        // Picks what the list shows, nearest first.
        private void List()
        {
            _relist = false;
            var wanted = _search.value ?? "";
            var filter = Mathf.Max(_filter.index, 0);
            // A search is never only for what is near.
            if (filter == NEARBY && wanted.Length > 0) filter = ANYWHERE;
            var found = (filter == NEARBY ? _near : _document.Bodies).FindAll(body =>
                (wanted.Length == 0 || body.Name.IndexOf(wanted, StringComparison.OrdinalIgnoreCase) >= 0)
                && (filter != NOT_APPLIED || !IsApplied(body)) && (filter != WITH_PROBLEMS || Problems(body).Count > 0));
            found.Sort((a, b) => _distances[a.ID] != _distances[b.ID] ? _distances[a.ID].CompareTo(_distances[b.ID]) : a.ID.CompareTo(b.ID));
            var total = found.Count;
            if (total > MAX_ROWS) found.RemoveRange(MAX_ROWS, total - MAX_ROWS);
            // The selection is always there, so it can be seen what the settings are for.
            if (_document.Find(_selected) is { } selected && !found.Contains(selected)) found.Insert(0, selected);

            while (_rows.Count < found.Count)
            {
                var row = NewRow();
                _rows.Add(row);
                _list.Add(row.Root);
            }
            for (var i = 0; i < _rows.Count; i++)
            {
                LocalTerrainUI.Show(_rows[i].Root, i < found.Count);
                _rows[i].ID = i < found.Count ? found[i].ID : 0;
            }
            var all = _document.Bodies.Count;
            _count.text = all == 0 ? "No water yet. Add a river, a lake or a marsh."
                : total > MAX_ROWS ? $"The nearest {MAX_ROWS:N0} of {total:N0}. Search to find others."
                : total == all ? $"All {all:N0} in the world."
                : filter == NEARBY ? $"{total:N0} near the view, {all:N0} in the world."
                : $"{total:N0} of {all:N0} in the world.";
        }

        private void SyncRows()
        {
            if (_list == null || _document == null) return;
            if (_look) LookAround();
            if (_relist) List();
            LocalTerrainUI.Show(_land.Root, _document.Bodies.Exists(body => body.Kind != WaterKind.Lake));
            LocalTerrainUI.Show(_land.Problems, _landProblem != null);
            Mark(_land);
            foreach (var row in _rows)
            {
                if (_document.Find(row.ID) is not { } body) continue;
                Mark(row);
                row.Dot.style.backgroundColor = Colour(body.Kind);
                row.Name.text = body.Name.Length > 0 ? body.Name : "(unnamed)";
                row.Detail.text = Detail(body);
                var problems = Problems(body).Count;
                row.Problems.text = problems > 1 ? $"! {problems}" : "!";
                LocalTerrainUI.Show(row.Problems, problems > 0);
                row.Pending.style.visibility = IsApplied(body) ? Visibility.Hidden : Visibility.Visible;
            }
        }

        private void Mark(Row row)
        {
            var selected = row.ID == _selected;
            row.Root.style.backgroundColor = LocalTerrainUI.RowColour(selected);
            row.Name.style.unityFontStyleAndWeight = selected ? FontStyle.Bold : FontStyle.Normal;
        }

        private Row NewRow()
        {
            var row = new Row { Root = LocalTerrainUI.Row() };
            row.Root.style.height = ROW_HEIGHT;
            row.Root.style.flexShrink = 0f;
            row.Root.style.paddingLeft = row.Root.style.paddingRight = 8f;
            LocalTerrainUI.Hover(row.Root, () => LocalTerrainUI.RowColour(row.ID == _selected), () => LocalTerrainUI.RowHoverColour(row.ID == _selected));
            row.Root.focusable = true;   // so a number typed before the click is taken first
            row.Root.RegisterCallback<ClickEvent>(click =>
            {
                Select(row.ID);
                if (click.clickCount == 2 && _document.Find(row.ID) is { } body) Frame(body);
            });
            row.Dot = LocalTerrainUI.Dot(Color.gray);
            row.Name = new Label();
            row.Name.style.flexGrow = row.Name.style.flexShrink = 1f;
            row.Name.style.overflow = Overflow.Hidden;
            row.Name.style.textOverflow = TextOverflow.Ellipsis;
            row.Problems = LocalTerrainUI.Heading("!");
            row.Problems.style.color = LocalTerrainUI.WarningColour;
            row.Problems.style.flexShrink = 0f;
            row.Problems.style.marginRight = 6f;
            row.Detail = LocalTerrainUI.Muted("");
            row.Detail.style.whiteSpace = WhiteSpace.NoWrap;
            row.Detail.style.flexShrink = 0f;
            row.Pending = LocalTerrainUI.Dot(LocalTerrainUI.WarningColour);
            row.Pending.tooltip = "Not on the tiles as it is here: apply it.";
            row.Pending.style.width = row.Pending.style.height = 6f;
            row.Pending.style.marginLeft = 8f;
            row.Pending.style.marginRight = 0f;
            row.Root.Add(row.Dot);
            row.Root.Add(row.Name);
            row.Root.Add(row.Problems);
            row.Root.Add(row.Detail);
            row.Root.Add(row.Pending);
            return row;
        }

        // A few words on a body for the list.
        private string Detail(WaterBody body)
        {
            if (body.Kind == WaterKind.Lake) return $"lake, {body.Level:0.#} m";
            if (body.Kind == WaterKind.Marsh) return "marsh";
            if (body.Course.Count < 2) return "river";
            var length = 0f;
            for (var i = 1; i < body.Course.Count; i++) length += Vector2.Distance(body.Course[i - 1].Position, body.Course[i].Position);
            return $"river, {Metres(length)}";
        }

        private static Color Colour(WaterKind kind) => kind switch { WaterKind.River => OUTLINE_COLOUR, WaterKind.Marsh => MARSH_COLOUR, _ => new Color(0.25f, 0.5f, 0.95f, 1f) };

        private static string Metres(float metres) => metres < 1000f ? $"{metres:0} m" : $"{metres / 1000f:0.0} km";

        // What is wrong with a body, one sentence each.
        private List<string> Problems(WaterBody body)
        {
            var found = new List<string>();
            if (body.Kind != WaterKind.River)
            {
                if (!WaterGeometry.IsSimple(body.Outline)) found.Add("The outline crosses itself or has repeated points. It is drawn red and will not be built.");
                if (body.Kind == WaterKind.Marsh && _ground == null && !_solve) found.Add("No tiles are exported, so there is no ground to lay the marsh on. Export the terrain from the World Editor first.");
                return found;
            }
            if (_ground == null && !_solve) found.Add("No tiles are exported, so there is no ground for the river to follow. Export the terrain from the World Editor first.");
            found.AddRange(body.Notes);
            if (_ground != null && float.IsNaN(_ground.Sea) && body.IntoID == 0) found.Add("The exported tiles don't record the sea level yet, so this river can't tell where the sea is. Export any tile once more from the World Editor.");
            return found;
        }

        // Errors, the report of the last run, and what is wrong with the selection.
        private void SyncNotes()
        {
            var problems = _document.Find(_selected) is { } body ? Problems(body) : new List<string>();
            if (_selected == LAND && _landProblem != null) problems.Add(_landProblem);
            var all = $"{_error}\n{_status}\n{string.Join("\n", problems)}";
            if (all == _shownNotes) return;
            _shownNotes = all;
            _notes.Clear();
            void Note(string text, HelpBoxMessageType type)
            {
                var note = new HelpBox(text, type);
                note.style.marginLeft = note.style.marginRight = 0f;
                note.style.marginTop = 6f;
                note.style.marginBottom = 0f;
                _notes.Add(note);
            }
            if (!string.IsNullOrEmpty(_error)) Note(_error, HelpBoxMessageType.Error);
            if (!string.IsNullOrEmpty(_status)) Note(_status, HelpBoxMessageType.Info);
            foreach (var problem in problems) Note(problem, HelpBoxMessageType.Warning);
        }

        private void BuildInspector()
        {
            _shownDocument = _document;
            _shown = _selected;
            _syncs.Clear();
            _inspector.Clear();
            if (_selected == LAND)
            {
                BuildLand();
                return;
            }
            var body = _document.Find(_selected);
            if (body == null)
            {
                var nothing = LocalTerrainUI.Muted("Pick water from the list, or click its dot in the Scene view.");
                nothing.style.unityTextAlign = TextAnchor.MiddleCenter;
                LocalTerrainUI.Pad(nothing.style, 16f, 24f);
                _inspector.Add(nothing);
                return;
            }
            BuildHeader(body);
            if (body.Kind == WaterKind.River) BuildRiver(body);
            else if (body.Kind == WaterKind.Marsh) BuildMarsh(body);
            else BuildLake(body);
        }

        // The selection's name, and what can be done with all of it.
        private void BuildHeader(WaterBody body)
        {
            var name = new TextField { tooltip = "Name" };
            name.style.marginLeft = name.style.marginRight = 0f;
            name.style.fontSize = 14f;
            name.style.unityFontStyleAndWeight = FontStyle.Bold;
            name.RegisterValueChangedCallback(changed =>
            {
                body.Name = WaterDocument.CleanName(changed.newValue);
                _document.Touch();
                Sync();
            });
            void SyncName()
            {
                // Not while it is only being typed: a space at the end would go at once.
                if (WaterDocument.CleanName(name.value) != body.Name) name.SetValueWithoutNotify(body.Name);
            }
            SyncName();
            _syncs.Add(SyncName);
            _inspector.Add(name);

            var actions = LocalTerrainUI.Row(true);
            actions.style.marginTop = 2f;
            actions.style.marginBottom = 6f;
            var frame = LocalTerrainUI.Button("Frame", "Shows all of it in the Scene view. Double-clicking it in the list does the same.", () => Frame(body));
            var open = LocalTerrainUI.Button("Open tiles", "Opens the exported tile scenes it touches.", () => OpenTiles(body));
            actions.Add(frame);
            actions.Add(open);
            if (body.Kind == WaterKind.River)
            {
                var marsh = LocalTerrainUI.Button("Marsh at start", "Lays a marsh over the gentle ground round the first node, for the river to gather in.", () =>
                {
                    var start = body.Nodes[0].Position;
                    NewMarsh(new Vector3(start.x, 0f, start.y), $"{body.Name} source");
                });
                actions.Add(marsh);
                void SyncActions()
                {
                    frame.SetEnabled(body.Nodes.Count > 0);
                    open.SetEnabled(body.Course.Count > 1);
                    marsh.SetEnabled(!_placing && body.Nodes.Count >= RiverCourse.MIN_NODES && body.FromID == 0);
                }
                SyncActions();
                _syncs.Add(SyncActions);
            }
            actions.Add(LocalTerrainUI.Spring());
            actions.Add(LocalTerrainUI.Button("Delete", "Takes it off this list. It goes from the tiles when you apply.", () => Delete(body)));
            _inspector.Add(actions);
        }

        private void BuildRiver(WaterBody river)
        {
            var placing = LocalTerrainUI.Card();
            placing.style.marginBottom = 8f;
            placing.Add(LocalTerrainUI.Heading("Placing nodes"));
            placing.Add(LocalTerrainUI.Muted("Click the terrain, from the high end of the river to the low end. Press Enter or Escape in the Scene view to finish."));
            var done = LocalTerrainUI.MainButton("Finish", "", StopPlacing);
            done.style.alignSelf = Align.FlexStart;
            done.style.marginTop = 6f;
            placing.Add(done);
            _inspector.Add(placing);
            void SyncPlacing() => LocalTerrainUI.Show(placing, _placing);
            SyncPlacing();
            _syncs.Add(SyncPlacing);

            var course = Section("Course");
            BuildReaches(course, river);
            Fact(course, "Starts", "Put the first node in a lake or marsh for the river to flow out of it.", () => river.FromID != 0 ? $"in {RiverCourse.Name(_document.Find(river.FromID))}" : "on land");
            Fact(course, "Ends", "Put the last node in a lake or marsh, on another river or in the sea for the river to flow into it.", () => river.IntoID != 0 ? $"in {RiverCourse.Name(_document.Find(river.IntoID))}"
                : _ground != null && river.Course.Count > 1 && river.Course[^1].Level <= _ground.Sea + 0.01f ? "in the sea" : "on land");
            Fact(course, "Size", "", () => Preview(river) is { } now ? $"{Metres(now.Length)} long, {now.Narrowest:0.#} to {now.Widest:0.#} m wide" : "not worked out yet");
            Fact(course, "Drop", "From its start to its end.", () => Preview(river) is { } now ? $"{now.Drop:0} m" : "");
            Fact(course, "Drains", "The land upstream of its end. The river's size follows from this, the biome and the altitude.", () => river.Course.Count > 1 ? $"{river.Course[^1].Area:0.#} km²" : "");
            Fact(course, "Waterfalls", "", () => Preview(river) is { Falls: > 0 } now ? $"{now.Falls}, the tallest {now.TallestFall:0.#} m" : "");
            Fact(course, "Also", "", () =>
            {
                if (Preview(river) is not { } now) return "";
                var parts = new List<string>();
                if (now.Gorge >= 1f) parts.Add($"{now.Gorge:0} m of gorge");
                if (now.Braided >= 1f) parts.Add($"{now.Braided:0} m of braided channels");
                return string.Join(", ", parts);
            });
            Fact(course, "Tiles", "", () =>
            {
                var tiles = Tiles(river);
                var missing = 0;
                foreach (var tile in tiles)
                    if (!File.Exists(TerrainChunkExport.ScenePath(tile.x, tile.y))) missing++;
                return missing > 0 ? $"{tiles.Count:N0}, {missing:N0} of them not exported" : $"{tiles.Count:N0}";
            });

            var shape = Section("River");
            Slider(shape, "Water", "1 is what the biome, the altitude and the land upstream give this river. Its width and depth follow from that. Only change it for a river you want bigger or smaller than it should be.",
                WaterBody.MIN_WATER, WaterBody.MAX_WATER, 1f, () => river.Water, value => river.Water = value);
            Slider(shape, "Flood plain", "Flat ground laid on each side of the water where the valley is gentle. 1 is what the river's size and the rock call for: wider in soft rock, narrower in hard. 0 is none.",
                0f, WaterBody.MAX_PLAIN, 1f, () => river.Plain, value => river.Plain = value);
            Slider(shape, "Bends", "How far the river swings from side to side. It only does on gentle ground: steep water runs straighter.",
                0f, 1f, WaterBody.DEFAULT_MEANDER, () => river.Meander, value => river.Meander = value);
            Slider(shape, "Boulders", "1 is as many as the slope and the rock call for. 0 is none.",
                0f, WaterBody.MAX_BOULDERS, WaterBody.DEFAULT_BOULDERS, () => river.Boulders, value => river.Boulders = value);

            BuildNodes(river);
            BuildShore(river);

            var hints = Section("Scene view controls", false);
            LocalTerrainUI.Hint(hints, "Click a node", "selects it");
            LocalTerrainUI.Hint(hints, "Drag a node", "moves it over the terrain");
            LocalTerrainUI.Hint(hints, "Click a blue dot", "adds a node there");
            LocalTerrainUI.Hint(hints, "Shift-click", "gathers the drops below a node into a waterfall, or undoes that");
            LocalTerrainUI.Hint(hints, "Ctrl-click", "deletes a node");
        }

        // A bar with the river's kinds of water, as long as their share of it and in the colours they have in the Scene view.
        private void BuildReaches(VisualElement parent, WaterBody river)
        {
            var bar = LocalTerrainUI.Row();
            bar.style.height = 8f;
            bar.style.marginTop = 2f;
            bar.style.marginBottom = 4f;
            var legend = LocalTerrainUI.Row(true);
            legend.style.marginBottom = 6f;
            var parts = new List<(RiverReach Reach, VisualElement Part, VisualElement Entry, Label Text)>();
            foreach (RiverReach reach in Enum.GetValues(typeof(RiverReach)))
            {
                var part = new VisualElement();
                part.style.height = 8f;
                part.style.flexBasis = 0f;
                part.style.backgroundColor = RiverPreview.Colour(reach);
                bar.Add(part);
                var entry = LocalTerrainUI.Row();
                entry.style.marginRight = 12f;
                entry.Add(LocalTerrainUI.Dot(RiverPreview.Colour(reach)));
                var text = LocalTerrainUI.Muted("");
                entry.Add(text);
                legend.Add(entry);
                parts.Add((reach, part, entry, text));
            }
            parent.Add(bar);
            parent.Add(legend);
            void Sync()
            {
                var preview = Preview(river);
                LocalTerrainUI.Show(bar, preview != null);
                LocalTerrainUI.Show(legend, preview != null);
                if (preview == null) return;
                foreach (var (reach, part, entry, text) in parts)
                {
                    var metres = preview.Metres(reach);
                    part.style.flexGrow = metres;
                    LocalTerrainUI.Show(part, metres > 0f);
                    LocalTerrainUI.Show(entry, metres >= 1f);
                    text.text = $"{(reach == RiverReach.Fall ? "Waterfall" : reach.ToString())} {Metres(metres)}";
                }
            }
            Sync();
            _syncs.Add(Sync);
        }

        private void BuildNodes(WaterBody river)
        {
            var section = Section("Nodes");
            var strip = LocalTerrainUI.Row(true);
            section.Add(strip);
            var chips = new List<Button>();
            var all = LocalTerrainUI.Row();
            all.style.marginBottom = 6f;
            var add = LocalTerrainUI.Button("+ Add at the end", "Then click the terrain. Enter or Escape finishes.", StartPlacing);
            all.Add(add);
            all.Add(LocalTerrainUI.Button("Reverse", "Makes the river run the other way.", () => Reverse(river)));
            section.Add(all);

            var one = LocalTerrainUI.Card();
            var top = LocalTerrainUI.Row();
            var title = LocalTerrainUI.Heading("");
            top.Add(title);
            top.Add(LocalTerrainUI.Spring());
            var delete = LocalTerrainUI.Button("Delete node", "", () => DeleteNode(river, _node));
            delete.style.marginRight = 0f;
            top.Add(delete);
            one.Add(top);
            var waterfall = new Toggle("Waterfall here") { tooltip = "Gathers the drops below this node into one waterfall at it. Not for the first and the last node: a waterfall needs river above and below it." };
            waterfall.style.marginLeft = 0f;
            waterfall.labelElement.style.width = waterfall.labelElement.style.minWidth = 104f;
            waterfall.RegisterValueChangedCallback(changed =>
            {
                river.Nodes[_node].Waterfall = changed.newValue;
                Changed();
            });
            one.Add(waterfall);
            Slider(one, "Cut back", "How far the waterfalls nearest to this node have worn their way upstream, leaving a gorge with calm water below them. 0 leaves them where they are. 1 is what the river's size and the rock call for: further for big rivers and soft rock. A waterfall that reaches the next one joins it.",
                0f, WaterBody.MAX_CUT_BACK, 0f, () => _node < river.Nodes.Count ? river.Nodes[_node].CutBack : 0f, value => river.Nodes[_node].CutBack = value);
            section.Add(one);

            void SyncNodes()
            {
                var nodes = river.Nodes;
                _node = Mathf.Clamp(_node, 0, Mathf.Max(nodes.Count - 1, 0));
                while (chips.Count > nodes.Count)
                {
                    chips[^1].RemoveFromHierarchy();
                    chips.RemoveAt(chips.Count - 1);
                }
                while (chips.Count < nodes.Count)
                {
                    var index = chips.Count;
                    var chip = LocalTerrainUI.Button($"{index + 1}", "", () =>
                    {
                        _node = index;
                        Sync();
                        SceneView.RepaintAll();
                    });
                    chips.Add(chip);
                    strip.Add(chip);
                }
                for (var i = 0; i < chips.Count; i++)
                {
                    var falls = nodes[i].Waterfall && i > 0 && i < nodes.Count - 1;
                    var chip = chips[i];
                    chip.style.width = 30f;
                    chip.style.paddingLeft = chip.style.paddingRight = 0f;
                    chip.style.unityFontStyleAndWeight = i == _node ? FontStyle.Bold : FontStyle.Normal;
                    LocalTerrainUI.Border(chip.style, i == _node ? NODE_COLOUR : falls ? WATERFALL_COLOUR : nodes[i].CutBack > 0f ? OUTLINE_COLOUR : Color.gray, i == _node ? 2f : 1f, 4f);
                    chip.tooltip = (i == 0 ? "Start" : i == nodes.Count - 1 ? "End" : $"Node {i + 1}") + (falls ? ", waterfall here" : "") + (nodes[i].CutBack > 0f ? $", cut back {nodes[i].CutBack:0.##}" : "");
                }
                LocalTerrainUI.Show(all, !_placing);
                LocalTerrainUI.Show(one, !_placing && nodes.Count > 0);
                if (nodes.Count == 0) return;
                title.text = _node == 0 ? "Node 1, the start" : _node == nodes.Count - 1 ? $"Node {_node + 1}, the end" : $"Node {_node + 1} of {nodes.Count}";
                waterfall.SetValueWithoutNotify(nodes[_node].Waterfall);
                waterfall.SetEnabled(_node > 0 && _node < nodes.Count - 1);
                delete.SetEnabled(nodes.Count > RiverCourse.MIN_NODES);
                add.SetEnabled(nodes.Count < RiverCourse.MAX_NODES);
            }
            SyncNodes();
            _syncs.Add(SyncNodes);
        }

        private void BuildShore(WaterBody body)
        {
            var section = Section("Shore");
            Slider(section, "Height", "Metres: how far above the water the bank is cut, and how far below it the shallow shelf reaches. 0 keeps the ground as it is and only paints it.",
                0f, WaterBody.MAX_EROSION_HEIGHT, WaterBody.DEFAULT_EROSION_HEIGHT, () => body.ErosionHeight, value => body.ErosionHeight = value);
            Slider(section, "Range", "Metres: how far from the waterline the ground is shaped, on land and under water. Shaping stops at whichever comes first.",
                0f, WaterBody.MAX_EROSION_RANGE, WaterBody.DEFAULT_EROSION_RANGE, () => body.ErosionRange, value => body.ErosionRange = value);
        }

        private void BuildLake(WaterBody lake)
        {
            var place = Section("Lake");
            Number(place, "Level", "World Y of the water.", () => lake.Level, value => lake.Level = value);
            void Move(Vector2 by)
            {
                for (var i = 0; i < lake.Outline.Count; i++) lake.Outline[i] += by;
            }
            Number(place, "Position X", "World X of its middle.", () => lake.Centre().x, value => Move(new Vector2(value - lake.Centre().x, 0f)));
            Number(place, "Position Z", "World Z of its middle.", () => lake.Centre().y, value => Move(new Vector2(0f, value - lake.Centre().y)));
            var facts = new VisualElement();
            facts.style.marginTop = 6f;
            place.Add(facts);
            Fact(facts, "Wind", _windProblem ?? "The World Editor's prevailing wind at the lake's middle. The waves take it when you apply the water.",
                () => _wind != null ? $"blows towards {CompassText(_wind.WindBearingAt(lake.Centre().y))}" : "none from the World Editor");
            BuildOutlineFacts(facts, lake);
            BuildShore(lake);
            BuildOutlineHints("the lake", true);
        }

        private void BuildMarsh(WaterBody marsh)
        {
            var section = Section("Marsh");
            Slider(section, "Pools", "How much of it is open water. 1 is what the biome calls for. 0 is wet ground without pools. Pools only form where the ground is gentler than about 1 in 15.",
                0f, WaterBody.MAX_POOLS, 1f, () => marsh.Pools, value => marsh.Pools = value);
            var facts = new VisualElement();
            facts.style.marginTop = 6f;
            section.Add(facts);
            BuildOutlineFacts(facts, marsh);
            var note = LocalTerrainUI.Muted("Its pools show once it is on the tiles. A river whose first node is inside begins there.");
            note.style.marginTop = 4f;
            section.Add(note);
            BuildOutlineHints("the marsh", false);
        }

        private void BuildOutlineFacts(VisualElement parent, WaterBody body)
        {
            Fact(parent, "Area", "", () => Mathf.Abs(WaterGeometry.SignedArea(body.Outline)) is var area && area < 100000f ? $"{area:N0} m², {body.Outline.Count} corners" : $"{area / 1000000f:0.00} km², {body.Outline.Count} corners");
            Fact(parent, "Tiles", "", () =>
            {
                var tiles = Tiles(body);
                var open = 0;
                foreach (var tile in TerrainTileScenes.Loaded())
                    if (tiles.Contains(new Vector2Int(tile.X, tile.Y))) open++;
                body.ChunkRange(out var x0, out var z0, out var x1, out var z1);
                return $"{tiles.Count:N0}, {open:N0} of them open\nWorld_{x0}_{z0}" + (x0 != x1 || z0 != z1 ? $" to World_{x1}_{z1}" : "");
            });
        }

        private void BuildOutlineHints(string what, bool rises)
        {
            var hints = Section("Scene view controls", false);
            LocalTerrainUI.Hint(hints, "Drag a corner", "moves it");
            LocalTerrainUI.Hint(hints, "Click a dot", "adds a corner to that edge");
            LocalTerrainUI.Hint(hints, "Ctrl-click", "deletes a corner");
            LocalTerrainUI.Hint(hints, "Yellow cube", $"moves {what}");
            if (rises) LocalTerrainUI.Hint(hints, "Arrow", "raises or lowers the water");
        }

        // What the land does to every river: the time of year, and the water in each biome.
        private void BuildLand()
        {
            var title = LocalTerrainUI.Heading("Season and biomes");
            title.style.fontSize = 14f;
            title.style.marginBottom = 2f;
            _inspector.Add(title);
            var about = LocalTerrainUI.Muted("These count for every river and marsh.");
            about.style.marginBottom = 8f;
            _inspector.Add(about);
            var season = Section("Season");
            Slider(season, "Time of year", "0 is the driest, 1 is when rivers flood. A river in a biome with strong seasons shrinks between bare gravel banks as this goes down.",
                0f, 1f, WaterDocument.DEFAULT_STAGE, () => _document.Stage, value => _document.Stage = value);

            var biomes = Section("Biomes");
            biomes.Add(LocalTerrainUI.Muted("Water is how much a river carries over a year; 1 is a temperate forest. Seasons is how unevenly it comes: 0 is the same all year, 1 is dry between floods."));
            var rows = new VisualElement();
            biomes.Add(rows);
            var reset = LocalTerrainUI.Button("Reset all biomes", "Puts the water and the seasons of every biome back to normal.", () =>
            {
                for (var i = 0; i < _document.Climates.Count; i++)
                    _document.Climates[i] = RiverWorld.Default(_document.Climates[i].BiomeID, _document.Climates[i].Name);
                Changed();
            });
            reset.style.alignSelf = Align.FlexStart;
            reset.style.marginTop = 10f;
            biomes.Add(reset);
            var shown = -1;
            var syncs = new List<Action>();
            void SyncBiomes()
            {
                if (shown == _document.Climates.Count)
                {
                    foreach (var sync in syncs) sync();
                    return;
                }
                shown = _document.Climates.Count;
                LocalTerrainUI.Show(reset, shown > 0);
                syncs.Clear();
                rows.Clear();
                for (var i = 0; i < shown; i++)
                {
                    var index = i;
                    var climate = _document.Climates[i];
                    var normal = RiverWorld.Default(climate.BiomeID, climate.Name);
                    var name = LocalTerrainUI.Heading(climate.Name);
                    name.style.marginTop = 10f;
                    rows.Add(name);
                    syncs.Add(LocalTerrainUI.Slider(rows, "Water", "", 0f, RiverClimate.MAX_FLOW, normal.Flow, () => _document.Climates[index].Flow, value =>
                    {
                        _document.Climates[index].Flow = value;
                        Changed();
                    }));
                    syncs.Add(LocalTerrainUI.Slider(rows, "Seasons", "", 0f, 1f, normal.Season, () => _document.Climates[index].Season, value =>
                    {
                        _document.Climates[index].Season = value;
                        Changed();
                    }));
                }
                if (shown == 0) rows.Add(LocalTerrainUI.Muted("The biomes appear here once a river or marsh has been worked out on exported tiles."));
            }
            SyncBiomes();
            _syncs.Add(SyncBiomes);
        }

        private Foldout Section(string title, bool open = true)
        {
            var section = LocalTerrainUI.Section(title, open);
            _inspector.Add(section);
            return section;
        }

        private void Fact(VisualElement parent, string label, string tooltip, Func<string> get) => _syncs.Add(LocalTerrainUI.Fact(parent, label, tooltip, get));

        private void Slider(VisualElement parent, string label, string tooltip, float from, float to, float normal, Func<float> get, Action<float> set)
            => _syncs.Add(LocalTerrainUI.Slider(parent, label, tooltip, from, to, normal, get, value =>
            {
                set(value);
                Changed();
            }));

        private void Number(VisualElement parent, string label, string tooltip, Func<float> get, Action<float> set)
            => _syncs.Add(LocalTerrainUI.Number(parent, label, tooltip, get, value =>
            {
                set(value);
                Changed();
            }));
    }
}
