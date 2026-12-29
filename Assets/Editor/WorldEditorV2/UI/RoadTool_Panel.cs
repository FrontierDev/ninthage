using System;
using System.Collections.Generic;
using System.IO;
using Game.Client.Rendering;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.Editor.WorldEditorV2.UI
{
    // The roads tab's panel, laid out as the water tab's: the state of the tiles on top, the list of roads below it, and the
    // settings of what is selected. Beside each other when the window is wide. Parts are built once and then only show new values,
    // so a slider can be dragged while everything else follows.
    internal sealed partial class RoadTool
    {
        private const int PAINT = -1;                // selects the materials all roads are painted with
        private const float WIDE = 660f;             // pixels from which the list lies beside the settings
        private const float LIST_WIDTH = 250f, LIST_HEIGHT = 206f;
        private const float ROW_HEIGHT = 24f;
        private const float FIELD_LABEL_WIDTH = 104f;
        private const int MAX_ROWS = 200;            // the nearest ones; the others are found by searching or by moving the view
        private const int NEARBY = 0, ANYWHERE = 1, NOT_APPLIED = 2, WITH_PROBLEMS = 3;   // what the list shows, in the order of its menu
        private static readonly List<string> FILTERS = new() { "Near the view", "Everywhere", "Not applied yet", "With problems" };
        private static readonly List<string> MEETINGS = new() { "As it was drawn", "At a right angle", "Merging slowly" };   // by RoadMeeting
        private static readonly List<string> SURFACES = new() { "Dirt", "Gravel", "Cobble", "Flagstone" };   // by RoadSurface

        // One line of the list. Lines are reused: the ID is that of the road it shows now.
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
        private Row _paint;
        private bool _relist;                           // what the list shows has to be picked again
        private ScrollView _list;
        private readonly List<Row> _rows = new();
        private readonly List<Action> _syncs = new();   // show the selection's values again
        private RoadDocument _shownDocument;            // what the settings were built for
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
            _broken.Add(LocalTerrainUI.Heading("The saved roads can't be read"));
            _broken.Add(_brokenText);
            var again = LocalTerrainUI.Button("Try again", "Reads the files again.", Reload);
            again.style.alignSelf = Align.FlexStart;
            _broken.Add(again);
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

        // Whether the roads here are on the tiles, and the two buttons that change that.
        private VisualElement BuildTiles()
        {
            var card = LocalTerrainUI.Card();
            var top = LocalTerrainUI.Row(true);
            _tilesDot = LocalTerrainUI.Dot(LocalTerrainUI.GoodColour);
            _tilesTitle = LocalTerrainUI.Heading("");
            top.Add(_tilesDot);
            top.Add(_tilesTitle);
            top.Add(LocalTerrainUI.Spring());
            _remove = LocalTerrainUI.Button("Remove roads", "Takes the roads off every tile. The ground goes back to your terrain edits. Everything stays in this list, so you can apply it again.", () => RunOnTiles(true));
            _apply = LocalTerrainUI.MainButton("", "Grades the ground and lays the roads on the exported tiles that your changes touch. Applying again starts from the ground as it was before roads, so it is never cut twice.", () => Apply());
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
            _rebuild = LocalTerrainUI.Button("Rebuild all", "Builds every tile with a road, not only those that changed. Applying does that by itself after an update that needs it.", () => Apply(true));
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
            void AddPair(RoadKind left, RoadKind right)
            {
                var pair = LocalTerrainUI.Row();
                foreach (var kind in new[] { left, right })
                {
                    var button = LocalTerrainUI.Button($"+ {KindName(kind)}", "Then click the terrain to place its nodes. Enter or Escape finishes.", () => NewRoad(kind));
                    button.style.flexGrow = 1f;
                    button.style.flexBasis = 0f;
                    button.style.paddingLeft = button.style.paddingRight = 2f;
                    pair.Add(button);
                }
                pair[1].style.marginRight = 0f;
                _side.Add(pair);
            }
            AddPair(RoadKind.DirtPath, RoadKind.RuralRoad);
            AddPair(RoadKind.AncientRoad, RoadKind.MaintainedRoad);
            var junctions = LocalTerrainUI.Row();
            foreach (RoadJunctionKind kind in Enum.GetValues(typeof(RoadJunctionKind)))
            {
                var button = LocalTerrainUI.Button($"+ {kind}", "A place for roads to meet. Click the terrain where its middle is to be, then end roads in it or run them through it.", () => NewJunction(kind));
                button.style.flexGrow = 1f;
                button.style.flexBasis = 0f;
                button.style.paddingLeft = button.style.paddingRight = 2f;
                junctions.Add(button);
            }
            junctions[junctions.childCount - 1].style.marginRight = 0f;
            _side.Add(junctions);

            void Relist()
            {
                _relist = true;
                SyncRows();
            }
            var find = LocalTerrainUI.Row();
            find.style.marginTop = find.style.marginBottom = 2f;
            _search = new ToolbarSearchField { tooltip = "Finds roads and junctions by their name, in the whole world." };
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
            _paint = NewRow();
            _paint.ID = PAINT;
            _paint.Root.style.marginTop = 4f;
            _paint.Dot.style.backgroundColor = Color.gray;
            _paint.Name.text = "Dirt and gravel";
            _paint.Detail.text = "all roads";
            _paint.Pending.style.visibility = Visibility.Hidden;
            _side.Add(_paint.Root);

            var preview = new Toggle { text = "Preview what is not on the tiles", value = _showPlaceholder };
            preview.tooltip = "Shows roads that are not on the tiles yet, or have changed since, as a blank surface. The orange lines are the edges of the road.";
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
                _brokenText.text = _error ?? "No roads are loaded.";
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
            foreach (var road in _document.Roads)
                if (!IsApplied(road)) changed++;
            foreach (var junction in _document.Junctions)
                if (!IsApplied(junction)) changed++;
            if (_applied != null)
                foreach (var id in _applied.Roads.Keys)
                    if (_document.Find(id) == null && _document.FindJunction(id) == null) changed++;
            var left = _applied?.Unfinished ?? 0;   // by a run that was stopped
            _tilesDot.style.backgroundColor = _onTiles && changed == 0 && left == 0 ? LocalTerrainUI.GoodColour : LocalTerrainUI.WarningColour;
            var any = _document.Roads.Count > 0 || _document.Junctions.Count > 0;
            LocalTerrainUI.Show(_tilesDot, _onTiles || any);
            _tilesTitle.text = !_onTiles ? "Not on the tiles" : changed > 0 ? $"{Count(changed, "change")} to apply" : left > 0 ? $"{Count(left, "tile")} left to build" : "On the tiles";
            _tilesText.text = !any && !_onTiles ? "Export from the World Editor and sculpt the ground first, then lay roads over it."
                : changed > 0 || left > 0 ? "What you see in the Scene view is a preview. Apply it to lay the road into the ground."
                : "To sculpt the ground again, remove the roads first.";
            _apply.text = Dirty ? "Save and apply" : "Apply to tiles";
            _apply.SetEnabled(any || _onTiles);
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
            var found = (filter == NEARBY ? _near : _document.Roads).FindAll(road =>
                (wanted.Length == 0 || Name(road).IndexOf(wanted, StringComparison.OrdinalIgnoreCase) >= 0)
                && (filter != NOT_APPLIED || !IsApplied(road)) && (filter != WITH_PROBLEMS || Problems(road).Count > 0));
            found.Sort((a, b) => _distances[a.ID] != _distances[b.ID] ? _distances[a.ID].CompareTo(_distances[b.ID]) : a.ID.CompareTo(b.ID));
            var total = found.Count;
            if (total > MAX_ROWS) found.RemoveRange(MAX_ROWS, total - MAX_ROWS);
            // The selection is always there, so it can be seen what the settings are for.
            if (Selected is { } selected && !found.Contains(selected)) found.Insert(0, selected);

            var junctions = filter == WITH_PROBLEMS ? new List<RoadJunction>() : (filter == NEARBY ? _nearJunctions : _document.Junctions).FindAll(junction =>
                (wanted.Length == 0 || Name(junction).IndexOf(wanted, StringComparison.OrdinalIgnoreCase) >= 0) && (filter != NOT_APPLIED || !IsApplied(junction)));
            junctions.Sort((a, b) => _distances[a.ID] != _distances[b.ID] ? _distances[a.ID].CompareTo(_distances[b.ID]) : a.ID.CompareTo(b.ID));
            if (junctions.Count > MAX_ROWS) junctions.RemoveRange(MAX_ROWS, junctions.Count - MAX_ROWS);
            if (SelectedJunction is { } chosen && !junctions.Contains(chosen)) junctions.Insert(0, chosen);
            var ids = found.ConvertAll(road => road.ID);
            ids.AddRange(junctions.ConvertAll(junction => junction.ID));

            while (_rows.Count < ids.Count)
            {
                var row = NewRow();
                _rows.Add(row);
                _list.Add(row.Root);
            }
            for (var i = 0; i < _rows.Count; i++)
            {
                LocalTerrainUI.Show(_rows[i].Root, i < ids.Count);
                _rows[i].ID = i < ids.Count ? ids[i] : 0;
            }
            var all = _document.Roads.Count;
            _count.text = all == 0 ? "No roads yet. Add one of the four kinds."
                : total > MAX_ROWS ? $"The nearest {MAX_ROWS:N0} of {total:N0}. Search to find others."
                : total == all ? $"All {all:N0} in the world."
                : filter == NEARBY ? $"{total:N0} near the view, {all:N0} in the world."
                : $"{total:N0} of {all:N0} in the world.";
            if (_document.Junctions.Count > 0) _count.text += $" {Count(_document.Junctions.Count, "junction")}.";
        }

        private void SyncRows()
        {
            if (_list == null || _document == null) return;
            if (_look) LookAround();
            if (_relist) List();
            LocalTerrainUI.Show(_paint.Problems, false);
            Mark(_paint);
            foreach (var row in _rows)
            {
                if (_document.FindJunction(row.ID) is { } junction)
                {
                    Mark(row);
                    row.Dot.style.backgroundColor = JUNCTION_COLOUR;
                    row.Name.text = Name(junction);
                    row.Detail.text = $"{Count(Laid(junction).Meets.Count, "road")} meet{(Laid(junction).Meets.Count == 1 ? "s" : "")}";
                    LocalTerrainUI.Show(row.Problems, false);
                    row.Pending.style.visibility = IsApplied(junction) ? Visibility.Hidden : Visibility.Visible;
                    continue;
                }
                if (_document.Find(row.ID) is not { } road) continue;
                Mark(row);
                row.Dot.style.backgroundColor = Colour(road.Kind);
                row.Name.text = Name(road);
                row.Detail.text = Detail(road);
                var problems = Problems(road).Count;
                row.Problems.text = problems > 1 ? $"! {problems}" : "!";
                LocalTerrainUI.Show(row.Problems, problems > 0);
                row.Pending.style.visibility = IsApplied(road) ? Visibility.Hidden : Visibility.Visible;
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
                if (click.clickCount != 2) return;
                if (_document.Find(row.ID) is { } road) Frame(road);
                else if (_document.FindJunction(row.ID) is { } junction) Frame(junction);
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

        // A few words on a road for the list. Its kind is only said when its name doesn't.
        private static string Detail(Road road)
        {
            var length = 0f;
            for (var i = 1; i < road.Course.Count; i++) length += Vector2.Distance(road.Course[i - 1].Position, road.Course[i].Position);
            var kind = string.IsNullOrEmpty(road.Name) ? "" : KindName(road.Kind).ToLowerInvariant();
            return length == 0f ? kind : kind.Length > 0 ? $"{kind}, {Metres(length)}" : Metres(length);
        }

        private static string Metres(float metres) => metres < 1000f ? $"{metres:0} m" : $"{metres / 1000f:0.0} km";

        // What is wrong with a road, one sentence each.
        private List<string> Problems(Road road)
        {
            var found = new List<string>();
            if (_ground == null) found.Add("No tiles are exported, so there is no ground to lay the road over. Export the terrain from the World Editor first.");
            if (_problems.TryGetValue(road.ID, out var problem)) found.Add(problem);
            Laid(road);   // so that what is known of its meetings is up to date
            if (_meetings.TryGetValue(road.ID, out var meeting)) found.Add(meeting);
            if (_previews.TryGetValue(road.ID, out var preview) && road.Course.Count > 1)
                foreach (var bridge in preview.Bridges)
                    if (bridge.Clearance < RoadCrossings.LOW_CLEARANCE)
                        found.Add($"Its bridge over {bridge.RiverName} is only {Mathf.Max(0f, bridge.Clearance):0.0} m above the water, so floods will reach it. Move a node so that it crosses higher up.");
            return found;
        }

        // Errors, the report of the last run, and what is wrong with the selection.
        private void SyncNotes()
        {
            var problems = Selected is { } road ? Problems(road) : new List<string>();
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
            if (_selected == PAINT)
            {
                BuildPaint();
                return;
            }
            if (SelectedJunction is { } junction)
            {
                BuildJunction(junction);
                return;
            }
            var road = Selected;
            if (road != null) BuildHeader(road);
            BuildPlacing();
            if (road != null)
            {
                BuildRoad(road);
                return;
            }
            var nothing = LocalTerrainUI.Muted("Pick a road from the list, or click its dot in the Scene view.");
            nothing.style.unityTextAlign = TextAnchor.MiddleCenter;
            LocalTerrainUI.Pad(nothing.style, 16f, 24f);
            _inspector.Add(nothing);
            void SyncNothing() => LocalTerrainUI.Show(nothing, !_placing);
            SyncNothing();
            _syncs.Add(SyncNothing);
        }

        // Everything of the selected junction.
        private void BuildJunction(RoadJunction junction)
        {
            var name = new TextField { tooltip = "Name", maxLength = RoadDocument.MAX_NAME_LENGTH };
            name.style.marginLeft = name.style.marginRight = 0f;
            name.style.fontSize = 14f;
            name.style.unityFontStyleAndWeight = FontStyle.Bold;
            name.SetValueWithoutNotify(Name(junction));
            name.RegisterValueChangedCallback(changed =>
            {
                junction.Name = changed.newValue == Name(junction) ? junction.Name : changed.newValue;
                _version++;
                Sync();
            });
            _inspector.Add(name);
            var actions = LocalTerrainUI.Row(true);
            actions.style.marginTop = 2f;
            actions.style.marginBottom = 6f;
            actions.Add(LocalTerrainUI.Button("Frame", "Shows it in the Scene view. Double-clicking it in the list does the same.", () => Frame(junction)));
            actions.Add(LocalTerrainUI.Button("Level with the land", "Sets it to the average height of the land it covers, as when it was placed. Use it after sculpting the ground there.", () => Changed(junction, true)));
            actions.Add(LocalTerrainUI.Spring());
            actions.Add(LocalTerrainUI.Button("Delete", "Takes it off this list. It goes from the tiles when you apply.", () => Delete(junction)));
            _inspector.Add(actions);

            var about = Section("Junction");
            Fact(about, "Roads", "A road joins it whose first or last node lies in it or close beside it, or that runs through it.", () =>
            {
                var names = new List<string>();
                foreach (var meet in Laid(junction).Meets)
                    if (NameOf(meet.ID) is { } other) names.Add(other);
                return names.Count > 0 ? string.Join(", ", names) : $"none yet: end a road in it, or within {RoadLayout.JOIN_REACH:0} m of its edge";
            });
            var kinds = new List<string>(Enum.GetNames(typeof(RoadJunctionKind)));
            var kind = new DropdownField("Kind", kinds, (int)junction.Kind);
            kind.style.marginLeft = 0f;
            kind.labelElement.style.width = kind.labelElement.style.minWidth = FIELD_LABEL_WIDTH;
            kind.RegisterValueChangedCallback(_ =>
            {
                RoadDocument.Reset(junction, (RoadJunctionKind)kind.index);
                _shownDocument = null;   // other settings go with another kind
                Changed(junction, true);
            });
            about.Add(kind);
            var surface = new DropdownField("Surface", SURFACES, (int)junction.Surface);
            surface.style.marginLeft = 0f;
            surface.labelElement.style.width = surface.labelElement.style.minWidth = FIELD_LABEL_WIDTH;
            surface.RegisterValueChangedCallback(_ =>
            {
                junction.Surface = (RoadSurface)surface.index;
                Changed(junction, false);
            });
            about.Add(surface);

            var normal = new RoadJunction();
            RoadDocument.Reset(normal, junction.Kind);
            void Size(string label, string tooltip, float from, float to, Func<RoadJunction, float> get, Action<float> set, bool place)
                => _syncs.Add(LocalTerrainUI.Slider(about, label, tooltip, from, to, () => get(normal), () => get(junction), value =>
                {
                    set(Mathf.Clamp(value, from, to));
                    Changed(junction, place);
                }));
            var square = junction.Kind == RoadJunctionKind.Square;
            Size("Width", "Metres from edge to edge.", RoadDocument.MIN_JUNCTION, square ? RoadDocument.MAX_SQUARE : RoadDocument.MAX_ROUND_JUNCTION, of => of.Width, value => junction.Width = value, true);
            if (square)
            {
                Size("Length", "Metres from end to end.", RoadDocument.MIN_JUNCTION, RoadDocument.MAX_SQUARE, of => of.Length, value => junction.Length = value, true);
                Size("Turned", "Degrees, clockwise from above.", 0f, 180f, of => of.Turn, value => junction.Turn = value, true);
                Size("Round corners", "Metres of radius of its own corners.", 0f, 20f, of => of.Round, value => junction.Round = value, false);
            }
            if (junction.Kind == RoadJunctionKind.Roundabout)
                Size("Road width", "Metres of the road round the island.", RoadDocument.MIN_LANE, RoadDocument.MAX_LANE, of => of.Lane, value => junction.Lane = value, false);
            Size("Raised", "Metres above the average height of the land it covers, or below it.", -RoadDocument.MAX_RAISE, RoadDocument.MAX_RAISE, of => of.Raise, value => junction.Raise = value, false);
            Size("Disrepair", "How run down it is, from new to ruined.", 0f, 1f, of => of.Disrepair, value => junction.Disrepair = value, false);
            Number(about, "Position X", "World X.", () => junction.Position.x, value => MoveJunction(junction, new Vector2(value, junction.Position.y)));
            Number(about, "Position Z", "World Z.", () => junction.Position.y, value => MoveJunction(junction, new Vector2(junction.Position.x, value)));
        }

        // The selection's name, and what can be done with all of it.
        private void BuildHeader(Road road)
        {
            var name = new TextField { tooltip = "Name", maxLength = RoadDocument.MAX_NAME_LENGTH };
            name.style.marginLeft = name.style.marginRight = 0f;
            name.style.fontSize = 14f;
            name.style.unityFontStyleAndWeight = FontStyle.Bold;
            name.RegisterValueChangedCallback(changed =>
            {
                road.Name = changed.newValue == Name(road) ? road.Name : changed.newValue;
                _version++;
                Sync();
            });
            void SyncName()
            {
                // Not while it is only being typed: an emptied field would fill again at once.
                if (name.value != road.Name && !(string.IsNullOrEmpty(road.Name) && name.value == "")) name.SetValueWithoutNotify(Name(road));
            }
            name.SetValueWithoutNotify(Name(road));
            _syncs.Add(SyncName);
            _inspector.Add(name);

            var actions = LocalTerrainUI.Row(true);
            actions.style.marginTop = 2f;
            actions.style.marginBottom = 6f;
            var solve = LocalTerrainUI.MainButton("Solve course", "Tries again to find the road's course over the ground.", () => SolveAgain(road));
            actions.Add(solve);
            actions.Add(LocalTerrainUI.Button("Frame", "Shows all of it in the Scene view. Double-clicking it in the list does the same.", () => Frame(road)));
            var open = LocalTerrainUI.Button("Open tiles", "Opens the exported tile scenes it touches.", () => OpenTiles(road));
            actions.Add(open);
            actions.Add(LocalTerrainUI.Spring());
            actions.Add(LocalTerrainUI.Button("Delete", "Takes it off this list. It goes from the tiles when you apply.", () => Delete(road)));
            _inspector.Add(actions);
            void SyncActions()
            {
                // Courses are worked out by themselves; this is for when that failed or was stopped.
                LocalTerrainUI.Show(solve, !_placing && _ground != null && road.Course.Count < 2 && _problems.ContainsKey(road.ID));
                open.SetEnabled(road.Course.Count > 1);
            }
            SyncActions();
            _syncs.Add(SyncActions);
        }

        private void BuildPlacing()
        {
            var placing = LocalTerrainUI.Card();
            placing.style.marginBottom = 8f;
            var title = LocalTerrainUI.Heading("");
            var text = LocalTerrainUI.Muted("");
            placing.Add(title);
            placing.Add(text);
            var done = LocalTerrainUI.MainButton("Finish", "", StopPlacing);
            done.style.alignSelf = Align.FlexStart;
            done.style.marginTop = 6f;
            placing.Add(done);
            _inspector.Add(placing);
            void SyncPlacing()
            {
                LocalTerrainUI.Show(placing, _placing);
                title.text = _placeJunction is { } kind ? $"Placing a {kind.ToString().ToLowerInvariant()}" : Selected != null ? "Placing nodes" : $"Placing a new {KindName(_placeKind).ToLowerInvariant()}";
                text.text = _placeJunction != null ? "Click the terrain where its middle is to be. Press Escape in the Scene view to stop." : Selected != null ? "Click the terrain to go on from the last node. Press Enter or Escape in the Scene view to finish."
                    : _first == null ? "Click the terrain where the road begins." : "Click where it goes next. The road finds its own way over the ground between nodes.";
            }
            SyncPlacing();
            _syncs.Add(SyncPlacing);
        }

        private void BuildRoad(Road road)
        {
            var course = Section("Course");
            BuildStretches(course, road);
            Fact(course, "Size", "", () => Preview(road) is { } now ? $"{Metres(now.Length)} long, {road.Width:0.#} m wide" : _problems.ContainsKey(road.ID) ? "not found" : _placing ? "worked out when you finish" : "not worked out yet");
            Fact(course, "Climbs", "From its start to its end.", () => Preview(road) is { } now ? $"{now.Climb:0} m up, {now.Descent:0} m down" : "");
            Fact(course, "Steepest", "The steepest it gets, and what it may be at most.", () => Preview(road) is { } now ? $"{now.Steepest * 100f:0.#} % of {road.MaxGrade * 100f:0.#} % allowed" : "");
            Fact(course, "Turns", "", () =>
            {
                if (Preview(road) is not { TightestTurn: > 0f } now) return "";
                var radius = $"tightest radius {now.TightestTurn:0.#} m";
                return now.Hairpins > 0 ? $"{Count(now.Hairpins, "hairpin")}, {radius}" : radius;
            });
            Fact(course, "Ground", "In the Scene view, red posts go down to the road where it is cut in, and blue ones up to it where it is banked.",
                () => Preview(road) is { } now ? $"cut in up to {now.DeepestCut:0.#} m, banked up to {now.HighestBank:0.#} m" : "");
            Fact(course, "Tiles", "", () =>
            {
                if (road.Course.Count < 2) return "";
                var tiles = RoadPreview.Tiles(road);
                var missing = 0;
                foreach (var tile in tiles)
                    if (!File.Exists(TerrainChunkExport.ScenePath(tile.x, tile.y))) missing++;
                return missing > 0 ? $"{tiles.Count:N0}, {missing:N0} of them not exported" : $"{tiles.Count:N0}";
            });

            var normal = new Road();
            RoadPresets.Apply(normal, road.Kind);
            var shape = Section("Road");
            var surface = new DropdownField("Surface", SURFACES, (int)road.Surface) { tooltip = "What it is made of. Dirt and gravel are the ground itself, worn by feet and wheels; cobbles and slabs are built on it." };
            surface.style.marginLeft = 0f;
            surface.labelElement.style.width = surface.labelElement.style.minWidth = FIELD_LABEL_WIDTH;
            surface.RegisterValueChangedCallback(_ =>
            {
                road.Surface = (RoadSurface)surface.index;
                Changed(road, false);
            });
            _syncs.Add(() => surface.SetValueWithoutNotify(SURFACES[(int)road.Surface]));
            shape.Add(surface);
            Slider(shape, road, "Width", "Metres of road that are driven on.", RoadDocument.MIN_WIDTH, RoadDocument.MAX_WIDTH, () => normal.Width, () => road.Width, value => road.Width = value, true);
            Slider(shape, road, "Steepest", "Percent. It never climbs faster than this: steeper ground is crossed by going round or by hairpins.",
                100f * RoadDocument.MIN_GRADE, 100f * RoadDocument.MAX_GRADE, () => 100f * normal.MaxGrade, () => 100f * road.MaxGrade, value =>
                {
                    road.MaxGrade = Mathf.Clamp(value / 100f, RoadDocument.MIN_GRADE, RoadDocument.MAX_GRADE);
                    road.PreferredGrade = Mathf.Min(road.PreferredGrade, road.MaxGrade);
                }, true);
            Slider(shape, road, "Easy", "Percent. The climb it likes to keep to: lower goes further round to spare the horses. Steeper stretches are yellow in the Scene view.",
                100f * RoadDocument.MIN_GRADE, 100f * RoadDocument.MAX_GRADE, () => 100f * normal.PreferredGrade, () => 100f * road.PreferredGrade,
                value => road.PreferredGrade = Mathf.Clamp(value / 100f, RoadDocument.MIN_GRADE, road.MaxGrade), true);
            Slider(shape, road, "Tightest turn", "Metres of radius. A hairpin is turned at about this.", RoadDocument.MIN_RADIUS, RoadDocument.MAX_RADIUS,
                () => normal.MinRadius, () => road.MinRadius, value => road.MinRadius = value, true);
            Slider(shape, road, "Wheel gauge", "Metres between the two ruts that carts wear. 0 for a path that has none.", 0f, RoadDocument.MAX_GAUGE, () => normal.Gauge, () => road.Gauge, value => road.Gauge = value, false);

            BuildCrossings(road);
            BuildEnds(road);
            BuildWear(road, normal);
            BuildNodes(road);

            var hints = Section("Scene view controls", false);
            LocalTerrainUI.Hint(hints, "Click a node", "selects it");
            LocalTerrainUI.Hint(hints, "Drag a node", "moves it over the terrain");
            LocalTerrainUI.Hint(hints, "Click a dot", "adds a node there");
            LocalTerrainUI.Hint(hints, "Ctrl-click", "deletes a node");
        }

        // A bar with the road's kinds of stretch, as long as their share of it and in the colours they have in the Scene view.
        private void BuildStretches(VisualElement parent, Road road)
        {
            var bar = LocalTerrainUI.Row();
            bar.style.height = 8f;
            bar.style.marginTop = 2f;
            bar.style.marginBottom = 4f;
            var legend = LocalTerrainUI.Row(true);
            legend.style.marginBottom = 6f;
            var parts = new List<(RoadStretch Stretch, VisualElement Part, VisualElement Entry, Label Text)>();
            foreach (RoadStretch stretch in Enum.GetValues(typeof(RoadStretch)))
            {
                var part = new VisualElement();
                part.style.height = 8f;
                part.style.flexBasis = 0f;
                part.style.backgroundColor = RoadPreview.Colour(stretch);
                bar.Add(part);
                var entry = LocalTerrainUI.Row();
                entry.style.marginRight = 12f;
                entry.Add(LocalTerrainUI.Dot(RoadPreview.Colour(stretch)));
                var text = LocalTerrainUI.Muted("");
                entry.Add(text);
                legend.Add(entry);
                parts.Add((stretch, part, entry, text));
            }
            parent.Add(bar);
            parent.Add(legend);
            void Sync()
            {
                var preview = Preview(road);
                LocalTerrainUI.Show(bar, preview != null);
                LocalTerrainUI.Show(legend, preview != null);
                if (preview == null) return;
                foreach (var (stretch, part, entry, text) in parts)
                {
                    var metres = preview.Metres(stretch);
                    part.style.flexGrow = metres;
                    LocalTerrainUI.Show(part, metres > 0f);
                    LocalTerrainUI.Show(entry, metres >= 1f);
                    text.text = $"{stretch} {Metres(metres)}";
                }
            }
            Sync();
            _syncs.Add(Sync);
        }

        // The rivers it crosses, each with the choice of a bridge or a ford.
        private void BuildCrossings(Road road)
        {
            var section = Section("Rivers it crosses");
            var rows = new VisualElement();
            section.Add(rows);
            string shown = null;
            void SyncCrossings()
            {
                var all = new List<RoadBridge>();
                if (Preview(road) is { } preview)
                {
                    all.AddRange(preview.Bridges);
                    all.AddRange(preview.Fords);
                }
                all.Sort((a, b) => a.From.CompareTo(b.From));
                LocalTerrainUI.Show(section, all.Count > 0);
                var now = string.Join("|", all.ConvertAll(crossing => $"{crossing.RiverID} {crossing.Ford} {crossing.Narrow} {crossing.To - crossing.From:0} {crossing.RiverName}"));
                if (now == shown) return;
                shown = now;
                rows.Clear();
                var listed = new HashSet<int>();
                foreach (var crossing in all)
                {
                    if (!listed.Add(crossing.RiverID)) continue;
                    var length = $"{crossing.To - crossing.From:0} m";
                    if (crossing.Narrow)
                    {
                        rows.Add(LocalTerrainUI.Muted($"{crossing.RiverName}: a ford, {length}. It is too narrow for a bridge."));
                        continue;
                    }
                    var choice = new DropdownField(crossing.RiverName, new List<string> { $"Bridge{(crossing.Ford ? "" : ", " + length)}", $"Ford{(crossing.Ford ? ", " + length : "")}" }, crossing.Ford ? 1 : 0)
                        { tooltip = "On a bridge the road keeps its height. Through a ford it goes down to the river and lies just under the water." };
                    choice.style.marginLeft = 0f;
                    choice.labelElement.style.width = choice.labelElement.style.minWidth = FIELD_LABEL_WIDTH;
                    var river = crossing.RiverID;
                    choice.RegisterValueChangedCallback(_ =>
                    {
                        road.Fords.Remove(river);
                        if (choice.index == 1) road.Fords.Add(river);
                        Changed(road, false);
                    });
                    rows.Add(choice);
                }
            }
            SyncCrossings();
            _syncs.Add(SyncCrossings);
        }

        // How each end joins the road it lies on or beside. The settings show only where there is one.
        private void BuildEnds(Road road)
        {
            var section = Section("Where it meets other roads");
            var hint = LocalTerrainUI.Muted($"A first or last node on another road or a junction, or within {RoadLayout.JOIN_REACH:0} m of its edge, joins it.");
            hint.style.marginBottom = 4f;
            section.Add(hint);
            foreach (var atStart in new[] { true, false })
            {
                RoadEnd Options() => atStart ? road.Start : road.End;
                string Into() => NameOf(atStart ? Laid(road).StartAt : Laid(road).EndAt);
                Fact(section, atStart ? "Its start" : "Its end", "", () => road.Course.Count < 2 ? "" : Options().Apart ? "kept apart" : Into() is { } into ? $"meets {into}" : "meets no road");
                var join = new Toggle { text = atStart ? "The start joins a road it touches" : "The end joins a road it touches", value = !Options().Apart };
                join.style.marginLeft = 0f;
                join.RegisterValueChangedCallback(changed =>
                {
                    Options().Apart = !changed.newValue;
                    Changed(road, false);
                });
                section.Add(join);
                var settings = new VisualElement();
                settings.style.marginLeft = 12f;
                settings.style.marginBottom = 8f;
                section.Add(settings);
                var meeting = new DropdownField("Comes in", MEETINGS, (int)Options().Meeting) { tooltip = "Merging slowly bends it along the other road first, as where two ways to the same place come together." };
                meeting.style.marginLeft = 0f;
                meeting.labelElement.style.width = meeting.labelElement.style.minWidth = FIELD_LABEL_WIDTH;
                meeting.RegisterValueChangedCallback(_ =>
                {
                    Options().Meeting = (RoadMeeting)meeting.index;
                    Changed(road, false);
                });
                settings.Add(meeting);
                Slider(settings, road, "Turns over", "Metres before the other road from which it bends towards it.", RoadLayout.MIN_TURN, RoadLayout.MAX_TURN,
                    () => RoadLayout.NormalTurn(road), () => Options().Length > 0f ? Options().Length : RoadLayout.NormalTurn(road),
                    value => Options().Length = Mathf.Approximately(value, RoadLayout.NormalTurn(road)) ? 0f : Mathf.Clamp(value, RoadLayout.MIN_TURN, RoadLayout.MAX_TURN), false);
                Slider(settings, road, "Corners", "Metres of radius of the two corners between the roads.", RoadLayout.MIN_CORNER, RoadLayout.MAX_CORNER,
                    () => RoadLayout.NormalCorner(road), () => Options().Corner > 0f ? Options().Corner : RoadLayout.NormalCorner(road),
                    value => Options().Corner = Mathf.Approximately(value, RoadLayout.NormalCorner(road)) ? 0f : Mathf.Clamp(value, RoadLayout.MIN_CORNER, RoadLayout.MAX_CORNER), false);
                void SyncEnd()
                {
                    join.SetValueWithoutNotify(!Options().Apart);
                    meeting.SetValueWithoutNotify(MEETINGS[(int)Options().Meeting]);
                    LocalTerrainUI.Show(settings, !Options().Apart && (atStart ? Laid(road).StartInto : Laid(road).EndInto));
                }
                SyncEnd();
                _syncs.Add(SyncEnd);
            }
        }

        private void BuildWear(Road road, Road normal)
        {
            var section = Section("Disrepair");
            Slider(section, road, "Disrepair", "How run down it is, from new to ruined. Moving it sets every kind of wear below to what this kind of road has by then.", 0f, 1f,
                () => normal.Disrepair, () => road.Disrepair, value =>
                {
                    road.Disrepair = value;
                    road.Wear = RoadPresets.Wear(road.Kind, value);
                }, false);
            var each = LocalTerrainUI.Section("Each kind of wear", false);
            section.Add(each);
            void Wear(string label, string tooltip, Func<RoadWear, float> get, Action<RoadWear, float> set)
                => Slider(each, road, label, tooltip, 0f, 1f, () => get(RoadPresets.Wear(road.Kind, road.Disrepair)), () => get(road.Wear), value => set(road.Wear, value), false);
            Wear("Surface lost", "Paving or gravel gone, with the earth showing.", wear => wear.SurfaceLoss, (wear, value) => wear.SurfaceLoss = value);
            Wear("Ruts", "How deep the wheels have worn in.", wear => wear.Ruts, (wear, value) => wear.Ruts = value);
            Wear("Potholes", "How many there are, and how deep.", wear => wear.Potholes, (wear, value) => wear.Potholes = value);
            Wear("Ragged edges", "How far the edges are eaten away.", wear => wear.EdgeErosion, (wear, value) => wear.EdgeErosion = value);
            Wear("Washouts", "Gullies where rain ran down the road.", wear => wear.Washouts, (wear, value) => wear.Washouts = value);
            Wear("Overgrowth", "Grass and weeds on the road and its edges.", wear => wear.Overgrowth, (wear, value) => wear.Overgrowth = value);
            Wear("Flat crown", "How flat the camber is worn, and how full the ditches are.", wear => wear.CamberLoss, (wear, value) => wear.CamberLoss = value);
            Wear("Slumping", "Banks and walls that have fallen onto the road.", wear => wear.Slumping, (wear, value) => wear.Slumping = value);
            var other = LocalTerrainUI.Button("Wear it differently", "The same amount of wear, with the potholes and broken places elsewhere.", () =>
            {
                road.Seed = unchecked(road.Seed * 31 + 7);
                Changed(road, false);
            });
            other.style.alignSelf = Align.FlexStart;
            section.Add(other);
        }

        private void BuildNodes(Road road)
        {
            var section = Section("Nodes");
            var strip = LocalTerrainUI.Row(true);
            section.Add(strip);
            var chips = new List<Button>();
            var all = LocalTerrainUI.Row();
            all.style.marginBottom = 6f;
            var add = LocalTerrainUI.Button("+ Add at the end", "Then click the terrain. Enter or Escape finishes.", StartPlacing);
            all.Add(add);
            all.Add(LocalTerrainUI.Button("Reverse", "Swaps its start and its end, so that nodes can be added at the other one.", () => Reverse(road)));
            section.Add(all);

            var one = LocalTerrainUI.Card();
            var top = LocalTerrainUI.Row();
            var title = LocalTerrainUI.Heading("");
            top.Add(title);
            top.Add(LocalTerrainUI.Spring());
            var delete = LocalTerrainUI.Button("Delete node", "", () => DeleteNode(road, _node));
            delete.style.marginRight = 0f;
            top.Add(delete);
            one.Add(top);
            Vector2 Here() => road.Nodes[Mathf.Clamp(_node, 0, road.Nodes.Count - 1)].Position;
            Number(one, "Position X", "World X.", () => Here().x, value => MoveNode(road, _node, new Vector2(value, Here().y)));
            Number(one, "Position Z", "World Z.", () => Here().y, value => MoveNode(road, _node, new Vector2(Here().x, value)));
            section.Add(one);

            void SyncNodes()
            {
                var nodes = road.Nodes;
                _node = Mathf.Clamp(_node, 0, nodes.Count - 1);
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
                    var chip = chips[i];
                    chip.style.width = 30f;
                    chip.style.paddingLeft = chip.style.paddingRight = 0f;
                    chip.style.unityFontStyleAndWeight = i == _node ? FontStyle.Bold : FontStyle.Normal;
                    LocalTerrainUI.Border(chip.style, i == _node ? NODE_COLOUR : Color.gray, i == _node ? 2f : 1f, 4f);
                    chip.tooltip = i == 0 ? "Start" : i == nodes.Count - 1 ? "End" : $"Node {i + 1}";
                }
                LocalTerrainUI.Show(all, !_placing);
                LocalTerrainUI.Show(one, !_placing);
                title.text = _node == 0 ? "Node 1, the start" : _node == nodes.Count - 1 ? $"Node {_node + 1}, the end" : $"Node {_node + 1} of {nodes.Count}";
                delete.SetEnabled(nodes.Count > RoadDocument.MIN_NODES);
                add.SetEnabled(nodes.Count < RoadDocument.MAX_NODES);
            }
            SyncNodes();
            _syncs.Add(SyncNodes);
        }

        // The materials roads are made of, when they are not to be the biome's own.
        private void BuildPaint()
        {
            var title = LocalTerrainUI.Heading("Dirt and gravel");
            title.style.fontSize = 14f;
            title.style.marginBottom = 2f;
            _inspector.Add(title);
            var about = LocalTerrainUI.Muted("A road shows the dirt and gravel of the biome it runs through. Choose a material here only to use the same one for every road. After changing one, use Rebuild all to change the roads that are already on the tiles.");
            about.style.marginBottom = 8f;
            _inspector.Add(about);
            var section = Section("Materials");
            section.Add(MaterialField("Dirt", "The earth of every road. Left empty, each biome's own dirt.", () => RoadPaintSettings.DirtGuid, guid => RoadPaintSettings.DirtGuid = guid));
            section.Add(MaterialField("Gravel", "The gravel of gravel roads. Left empty, each biome's own gravel.", () => RoadPaintSettings.GravelGuid, guid => RoadPaintSettings.GravelGuid = guid));
        }

        private ObjectField MaterialField(string label, string tooltip, Func<string> get, Action<string> set)
        {
            var field = new ObjectField(label) { objectType = typeof(TerrainMaterial), allowSceneObjects = false, tooltip = tooltip };
            field.style.marginLeft = 0f;
            field.labelElement.style.width = field.labelElement.style.minWidth = FIELD_LABEL_WIDTH;
            var guid = get();
            if (!string.IsNullOrEmpty(guid)) field.SetValueWithoutNotify(AssetDatabase.LoadAssetAtPath<TerrainMaterial>(AssetDatabase.GUIDToAssetPath(guid)));
            field.RegisterValueChangedCallback(changed =>
            {
                set(changed.newValue == null ? "" : AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(changed.newValue)));
                Sync();
            });
            return field;
        }

        private Foldout Section(string title, bool open = true)
        {
            var section = LocalTerrainUI.Section(title, open);
            _inspector.Add(section);
            return section;
        }

        private void Fact(VisualElement parent, string label, string tooltip, Func<string> get) => _syncs.Add(LocalTerrainUI.Fact(parent, label, tooltip, get));

        private void Slider(VisualElement parent, Road road, string label, string tooltip, float from, float to, Func<float> normal, Func<float> get, Action<float> set, bool course)
            => _syncs.Add(LocalTerrainUI.Slider(parent, label, tooltip, from, to, normal, get, value =>
            {
                set(value);
                Changed(road, course);
            }));

        private void Number(VisualElement parent, string label, string tooltip, Func<float> get, Action<float> set)
            => _syncs.Add(LocalTerrainUI.Number(parent, label, tooltip, get, set));
    }
}
