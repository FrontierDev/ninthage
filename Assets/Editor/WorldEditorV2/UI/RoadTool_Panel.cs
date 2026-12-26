using System;
using System.Collections.Generic;
using System.Linq;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.Editor.WorldEditorV2.UI
{
    internal sealed partial class RoadTool
    {
        private VisualElement _root, _list, _editor;
        private Label _problem, _statusLabel, _notesLabel, _onTilesLabel, _placingCard;
        private readonly List<Action> _syncs = new();
        private string _listKey;

        internal override VisualElement Build()
        {
            _root = new VisualElement();
            var scroll = new ScrollView();
            scroll.style.flexGrow = 1f;
            _root.Add(scroll);
            var body = scroll.contentContainer;
            LocalTerrainUI.Pad(body.style, 8f, 8f);

            _problem = LocalTerrainUI.Muted("");
            _problem.style.color = LocalTerrainUI.WarningColour;
            body.Add(_problem);

            // New roads.
            var make = LocalTerrainUI.Card();
            make.Add(LocalTerrainUI.Heading("New road"));
            var kinds = LocalTerrainUI.Row(true);
            foreach (var kind in new[] { RoadKind.DirtPath, RoadKind.AncientRoad, RoadKind.RuralRoad, RoadKind.MaintainedRoad })
            {
                var chosen = kind;
                kinds.Add(LocalTerrainUI.Button(KindName(kind), "Click its nodes in the Scene view, then press Enter.", () => StartPlacing(chosen)));
            }
            make.Add(kinds);
            _placingCard = LocalTerrainUI.Muted("");
            make.Add(_placingCard);
            body.Add(make);

            // The roads near the view.
            var near = LocalTerrainUI.Card();
            near.style.marginTop = 6f;
            near.Add(LocalTerrainUI.Heading("Roads near the view"));
            _list = new VisualElement();
            near.Add(_list);
            near.Add(LocalTerrainUI.Muted("Only roads within 1.5 km of the Scene view are listed. Fly to another place to open the roads there."));
            body.Add(near);

            // The selected road.
            _editor = LocalTerrainUI.Card();
            _editor.style.marginTop = 6f;
            BuildEditor(_editor);
            body.Add(_editor);

            // The tiles.
            body.Add(BuildTiles());
            _statusLabel = LocalTerrainUI.Muted("");
            _notesLabel = LocalTerrainUI.Muted("");
            body.Add(_statusLabel);
            body.Add(_notesLabel);
            Sync();
            return _root;
        }

        private void BuildEditor(VisualElement card)
        {
            var title = LocalTerrainUI.Heading("");
            card.Add(title);
            _syncs.Add(() => title.text = Selected != null ? Label(Selected) : "");

            var name = new TextField("Name") { isDelayed = true };
            name.style.marginLeft = 0f;
            name.RegisterValueChangedCallback(changed =>
            {
                if (Selected == null || changed.newValue == Selected.Name) return;
                Selected.Name = changed.newValue.Length > RoadDocument.MAX_NAME_LENGTH ? changed.newValue.Substring(0, RoadDocument.MAX_NAME_LENGTH) : changed.newValue;
                Edited(Selected, false);
            });
            card.Add(name);
            _syncs.Add(() => name.SetValueWithoutNotify(Selected?.Name ?? ""));

            _syncs.Add(LocalTerrainUI.Fact(card, "Course", "What the solver found, and what it could not keep to.", CourseText));
            _syncs.Add(LocalTerrainUI.Fact(card, "Nodes", "Drag a node in the Scene view to move it.", () => Selected == null ? null : $"{Selected.Nodes.Count} (node {_node + 1} was touched last)"));

            var surface = new EnumField("Surface", RoadSurface.Gravel);
            surface.style.marginLeft = 0f;
            surface.RegisterValueChangedCallback(changed =>
            {
                if (Selected == null || (RoadSurface)changed.newValue == Selected.Surface) return;
                Selected.Surface = (RoadSurface)changed.newValue;
                Edited(Selected, false);
            });
            card.Add(surface);
            _syncs.Add(() => surface.SetValueWithoutNotify(Selected?.Surface ?? RoadSurface.Gravel));

            var limits = LocalTerrainUI.Section("Shape of the road");
            card.Add(limits);
            Slider(limits, "Width (m)", "The driven surface.", RoadDocument.MIN_WIDTH, RoadDocument.MAX_WIDTH, road => road.Width, (road, value) => road.Width = value, true);
            Slider(limits, "Steepest grade", "A road never climbs faster than this; steeper ground is crossed by hairpins.", RoadDocument.MIN_GRADE, RoadDocument.MAX_GRADE,
                road => road.MaxGrade, (road, value) => { road.MaxGrade = value; road.PreferredGrade = Mathf.Min(road.PreferredGrade, value); }, true);
            Slider(limits, "Easy grade", "The grade the road likes to keep to.", RoadDocument.MIN_GRADE, RoadDocument.MAX_GRADE,
                road => road.PreferredGrade, (road, value) => road.PreferredGrade = Mathf.Min(value, road.MaxGrade), true);
            Slider(limits, "Tightest turn (m)", "The smallest radius of a bend; a hairpin is turned at about this.", RoadDocument.MIN_RADIUS, RoadDocument.MAX_RADIUS,
                road => road.MinRadius, (road, value) => road.MinRadius = value, true);
            Slider(limits, "Wheel gauge (m)", "Distance between the ruts; 0 for a path with none.", 0f, RoadDocument.MAX_GAUGE, road => road.Gauge, (road, value) => road.Gauge = value, false);

            var wear = LocalTerrainUI.Section("Disrepair");
            card.Add(wear);
            Slider(wear, "Disrepair", "How run down the road is. Moving it sets every wear below to what this kind of road has at that level.", 0f, 1f,
                road => road.Disrepair, (road, value) =>
                {
                    road.Disrepair = value;
                    road.Wear = RoadPresets.Wear(road.Kind, value);
                }, false);
            var detail = LocalTerrainUI.Section("Each kind of wear", false);
            wear.Add(detail);
            WearSlider(detail, "Surface lost", "Paving or gravel gone, showing earth.", w => w.SurfaceLoss, (w, v) => w.SurfaceLoss = v);
            WearSlider(detail, "Ruts", "Depth of the wheel tracks.", w => w.Ruts, (w, v) => w.Ruts = v);
            WearSlider(detail, "Potholes", "How many, and how deep.", w => w.Potholes, (w, v) => w.Potholes = v);
            WearSlider(detail, "Ragged edges", "Edges eaten away, the road narrowed.", w => w.EdgeErosion, (w, v) => w.EdgeErosion = v);
            WearSlider(detail, "Washouts", "Gullies where rain ran down the road.", w => w.Washouts, (w, v) => w.Washouts = v);
            WearSlider(detail, "Overgrowth", "Grass and weeds on the road and its edges.", w => w.Overgrowth, (w, v) => w.Overgrowth = v);
            WearSlider(detail, "Flat crown", "The camber worn flat and the ditches filled.", w => w.CamberLoss, (w, v) => w.CamberLoss = v);
            WearSlider(detail, "Slumping", "Banks fallen onto the road.", w => w.Slumping, (w, v) => w.Slumping = v);

            var buttons = LocalTerrainUI.Row(true);
            buttons.Add(LocalTerrainUI.MainButton("Solve course", "Finds the road over the ground. A steep slope can take a minute; the bar can stop it.", () =>
            {
                if (Selected != null) Solve(new[] { Selected });
            }));
            buttons.Add(LocalTerrainUI.Button("New variation", "Changes where the potholes, ruts and worn places fall, not the course.", () =>
            {
                if (Selected == null) return;
                Selected.Seed = unchecked(Selected.Seed * 31 + 7);
                Edited(Selected, false);
            }));
            buttons.Add(LocalTerrainUI.Button("Delete", "Removes the road from the saved roads.", () =>
            {
                if (Selected != null) Delete(Selected);
            }));
            card.Add(buttons);
            var unsolved = LocalTerrainUI.Button("Solve every road without a course", "Solves the roads in the list that have none.", () =>
                Solve(Near().Where(road => road.Course.Count < 2)));
            card.Add(unsolved);

            var hints = LocalTerrainUI.Section("In the Scene view", false);
            LocalTerrainUI.Hint(hints, "Drag", "a node to move it.");
            LocalTerrainUI.Hint(hints, "Dot between nodes", "adds a node there.");
            LocalTerrainUI.Hint(hints, "Ctrl-click", "a node to delete it.");
            LocalTerrainUI.Hint(hints, "Enter / Esc", "while placing a new road: make it / drop it.");
            card.Add(hints);
        }

        // A slider on the selected road's field. A change to the limits makes the course stale.
        private void Slider(VisualElement parent, string label, string tooltip, float from, float to, Func<Road, float> get, Action<Road, float> set, bool course)
        {
            _syncs.Add(PlainSlider(parent, label, tooltip, from, to, () => Selected != null ? get(Selected) : from, value =>
            {
                if (Selected == null) return;
                set(Selected, value);
                Edited(Selected, course);
            }));
        }

        private void WearSlider(VisualElement parent, string label, string tooltip, Func<RoadWear, float> get, Action<RoadWear, float> set)
        {
            _syncs.Add(PlainSlider(parent, label, tooltip, 0f, 1f, () => Selected != null ? get(Selected.Wear) : 0f, value =>
            {
                if (Selected == null) return;
                set(Selected.Wear, value);
                Edited(Selected, false);
            }));
        }

        // A slider with its number. The returned action shows the value again after something else has changed it.
        private static Action PlainSlider(VisualElement parent, string label, string tooltip, float from, float to, Func<float> get, Action<float> set)
        {
            var slider = new Slider(label, from, to) { showInputField = true, tooltip = tooltip };
            slider.style.marginLeft = 0f;
            slider.RegisterValueChangedCallback(changed => set(changed.newValue));
            parent.Add(slider);
            return () => slider.SetValueWithoutNotify(get());
        }

        private string CourseText()
        {
            var road = Selected;
            if (road == null) return null;
            if (road.Course.Count < 2) return "none yet: press Solve course";
            var length = 0f;
            var steepest = 0f;
            var hairpins = 0;
            for (var i = 0; i < road.Course.Count; i++)
            {
                if (i > 0) length += Vector2.Distance(road.Course[i].Position, road.Course[i - 1].Position);
                steepest = Mathf.Max(steepest, Mathf.Abs(road.Course[i].Grade));
                if (road.Course[i].Hairpin > 0.5f && (i == 0 || road.Course[i - 1].Hairpin <= 0.5f)) hairpins++;
            }
            return $"{length:N0} m, steepest {steepest * 100f:0.#}%, {hairpins} hairpin{(hairpins == 1 ? "" : "s")}";
        }

        private VisualElement BuildTiles()
        {
            var card = LocalTerrainUI.Card();
            card.style.marginTop = 6f;
            card.Add(LocalTerrainUI.Heading("On the tiles"));
            _onTilesLabel = LocalTerrainUI.Muted("");
            card.Add(_onTilesLabel);

            var paint = LocalTerrainUI.Section("Paint", false);
            paint.Add(LocalTerrainUI.Muted("Roads paint these terrain materials: dirt under every road and on dirt paths, gravel on gravel roads."));
            paint.Add(MaterialField("Dirt", "Painted under every road, and on dirt paths.", () => RoadPaintSettings.DirtGuid, guid => RoadPaintSettings.DirtGuid = guid));
            paint.Add(MaterialField("Gravel", "Painted on gravel roads. Left empty, gravel roads get the dirt.", () => RoadPaintSettings.GravelGuid, guid => RoadPaintSettings.GravelGuid = guid));
            card.Add(paint);

            var buttons = LocalTerrainUI.Row(true);
            buttons.Add(LocalTerrainUI.MainButton("Apply roads", "Grades the ground, builds the road meshes and paints dirt and gravel, on the tiles the saved roads reach. Saves first.", () => ApplyToTiles(false)));
            buttons.Add(LocalTerrainUI.Button("Remove roads", "Takes every road off the tiles. The saved roads stay.", () => ApplyToTiles(true)));
            card.Add(buttons);
            return card;
        }

        private static ObjectField MaterialField(string label, string tooltip, Func<string> get, Action<string> set)
        {
            var field = new ObjectField(label) { objectType = typeof(TerrainMaterial), allowSceneObjects = false, tooltip = tooltip };
            field.style.marginLeft = 0f;
            var guid = get();
            if (!string.IsNullOrEmpty(guid)) field.SetValueWithoutNotify(AssetDatabase.LoadAssetAtPath<TerrainMaterial>(AssetDatabase.GUIDToAssetPath(guid)));
            field.RegisterValueChangedCallback(changed => set(changed.newValue == null ? "" : AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(changed.newValue))));
            return field;
        }

        // Shows the document again: the problem, the list, and the selected road.
        private void Sync()
        {
            if (_root == null) return;
            _problem.text = _error ?? "";
            LocalTerrainUI.Show(_problem, !string.IsNullOrEmpty(_error));
            _placingCard.text = _placing ? $"Placing a {KindName(_placeKind).ToLowerInvariant()}: {_pending.Count} node{(_pending.Count == 1 ? "" : "s")}. Click to add, Enter to make it, Escape to drop it." : "";
            LocalTerrainUI.Show(_placingCard, _placing);
            RebuildList();
            LocalTerrainUI.Show(_editor, Selected != null);
            foreach (var sync in _syncs) sync();
            _onTilesLabel.text = _onTiles ? "The exported tiles hold roads." : "No roads are on the exported tiles yet.";
            _statusLabel.text = _status ?? "";
            LocalTerrainUI.Show(_statusLabel, !string.IsNullOrEmpty(_status));
            _notesLabel.text = string.Join("\n", _notes.Take(MAX_NOTES)) + (_notes.Count > MAX_NOTES ? $"\n… and {_notes.Count - MAX_NOTES:N0} more." : "");
            LocalTerrainUI.Show(_notesLabel, _notes.Count > 0);
        }

        private void RebuildList()
        {
            var roads = Near();
            var key = string.Join(",", roads.Select(road => $"{road.ID}:{road.Name}:{road.Kind}:{road.Course.Count > 1}")) + "|" + _selected;
            if (key == _listKey) return;
            _listKey = key;
            _list.Clear();
            if (roads.Count == 0) _list.Add(LocalTerrainUI.Muted("No roads here. Make one above."));
            foreach (var road in roads)
            {
                var id = road.ID;
                var row = LocalTerrainUI.Row();
                var selected = id == _selected;
                row.style.backgroundColor = LocalTerrainUI.RowColour(selected);
                LocalTerrainUI.Pad(row.style, 6f, 3f);
                LocalTerrainUI.Hover(row, () => LocalTerrainUI.RowColour(selected), () => LocalTerrainUI.RowHoverColour(selected));
                row.Add(LocalTerrainUI.Dot(road.Course.Count > 1 ? ColourOf(road.Kind) : Color.red));
                var text = new Label(Label(road));
                text.style.flexGrow = 1f;
                row.Add(text);
                if (road.Course.Count < 2) row.Add(LocalTerrainUI.Muted("no course"));
                row.RegisterCallback<ClickEvent>(_ => Select(id));
                _list.Add(row);
            }
        }
    }
}
