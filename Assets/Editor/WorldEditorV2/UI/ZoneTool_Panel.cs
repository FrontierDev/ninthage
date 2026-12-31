using System;
using Game.Editor.WorldEditorV2.Data;
using Game.Shared.Utility;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.Editor.WorldEditorV2.UI
{
    // The Zones tab's panel: the list of zones and their sub-zones, and the settings of the selected one.
    internal sealed partial class ZoneTool
    {
        private Label _status;
        private ToolbarSearchField _search;
        private ScrollView _list;
        private VisualElement _details;
        private Button _addZone;

        internal override VisualElement Build()
        {
            var root = new VisualElement();
            root.style.flexGrow = 1f;
            LocalTerrainUI.Pad(root.style, 8f, 8f);

            var header = LocalTerrainUI.Row();
            header.Add(LocalTerrainUI.Heading("Zones"));
            header.Add(LocalTerrainUI.Spring());
            _addZone = LocalTerrainUI.Button("Add zone", "Adds an empty zone. Then add its sub-zones by drawing their outlines in the Scene view.", AddZone);
            header.Add(_addZone);
            root.Add(header);
            _status = LocalTerrainUI.Muted("");
            root.Add(_status);

            var options = LocalTerrainUI.Row(true);
            void Toggle(string name, bool value, Action<bool> apply)
            {
                var toggle = new Toggle(name) { value = value };
                toggle.style.marginRight = 10f;
                toggle.RegisterValueChangedCallback(changed =>
                {
                    apply(changed.newValue);
                    SceneView.RepaintAll();
                });
                options.Add(toggle);
            }
            Toggle("Fill", _showFill, value => _showFill = value);
            Toggle("Borders", _showBorders, value => _showBorders = value);
            Toggle("Labels", _showLabels, value => _showLabels = value);
            root.Add(options);

            _search = new ToolbarSearchField { tooltip = "Shows only zones and sub-zones whose name holds this text." };
            _search.style.width = StyleKeyword.Auto;
            _search.style.marginLeft = _search.style.marginRight = 0f;
            _search.style.marginTop = 4f;
            _search.RegisterValueChangedCallback(_ => RefreshList());
            root.Add(_search);

            _list = LocalTerrainUI.Well();
            _list.style.flexGrow = 1f;
            _list.style.minHeight = 120f;
            _list.style.marginTop = 4f;
            root.Add(_list);

            var details = new ScrollView();
            details.style.flexShrink = 1f;
            details.style.maxHeight = Length.Percent(60f);
            details.style.marginTop = 6f;
            _details = details;
            root.Add(details);

            Sync(true);
            return root;
        }

        private void Sync(bool details)
        {
            if (_list == null) return;
            _status.text = _error != null ? _error
                : _layout == null ? "No zone layout is open."
                : _ground == null ? "Export terrain tiles to draw outlines on them."
                : $"{_layout.Zones.Count} zones · {CountSubzones()} sub-zones";
            _addZone.SetEnabled(_layout != null && !_drawing);
            RefreshList();
            if (details) RefreshDetails();
        }

        private int CountSubzones()
        {
            var count = 0;
            foreach (var zone in _layout.Zones) count += zone.Subzones.Count;
            return count;
        }

        private void RefreshList()
        {
            if (_list == null) return;
            _list.Clear();
            if (_layout == null) return;
            var text = _search.value?.Trim() ?? "";
            bool Has(string name) => text.Length == 0 || name.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0;
            foreach (var zone in _layout.Zones)
            {
                var anySubzone = zone.Subzones.Exists(subzone => Has(subzone.Name));
                if (!Has(zone.Name) && !anySubzone) continue;
                var zoneID = zone.ID;
                _list.Add(ListRow(zone.Name, $"{zone.Subzones.Count} sub-zones", ZoneColour(zone.ID), 6f, zoneID == _zoneID && _subzoneID == 0,
                    clicks =>
                    {
                        Select(zoneID, 0);
                        if (clicks >= 2) Frame(zone.Bounds());
                    }));
                if (zoneID != _zoneID && (text.Length == 0 || !anySubzone)) continue;
                foreach (var subzone in zone.Subzones)
                {
                    if (text.Length > 0 && !Has(subzone.Name) && !Has(zone.Name)) continue;
                    var subzoneID = subzone.ID;
                    _list.Add(ListRow(subzone.Name, Levels(subzone), SubzoneColour(zone.ID, subzone.ID), 24f, subzoneID == _subzoneID,
                        clicks =>
                        {
                            Select(zoneID, subzoneID);
                            if (clicks >= 2) Frame(subzone.Bounds());
                        }));
                }
            }
        }

        private static VisualElement ListRow(string name, string note, Color colour, float indent, bool selected, Action<int> clicked)
        {
            var row = LocalTerrainUI.Row();
            row.style.paddingTop = row.style.paddingBottom = 4f;
            row.style.paddingLeft = indent;
            row.style.paddingRight = 6f;
            LocalTerrainUI.Hover(row, () => LocalTerrainUI.RowColour(selected), () => LocalTerrainUI.RowHoverColour(selected));
            row.Add(LocalTerrainUI.Dot(colour));
            var label = indent > 10f ? new Label(name) : LocalTerrainUI.Heading(name);
            label.style.flexGrow = 1f;
            row.Add(label);
            row.Add(LocalTerrainUI.Muted(note));
            row.RegisterCallback<MouseDownEvent>(click =>
            {
                if (click.button == 0) clicked(click.clickCount);
            });
            return row;
        }

        private void RefreshDetails()
        {
            if (_details == null) return;
            _details.Clear();
            if (_layout == null) return;
            if (_drawing)
            {
                DrawingCard();
                return;
            }
            var zone = SelectedZone;
            if (zone == null)
            {
                _details.Add(LocalTerrainUI.Muted("Select a zone, or add one. A zone is made of sub-zones, each drawn as an outline on the ground."));
                return;
            }
            var subzone = SelectedSubzone;
            if (subzone == null) ZoneCard(zone);
            else
            {
                SubzoneCard(zone, subzone);
                WildernessCard(zone, subzone);
            }
            Hints(subzone != null);
        }

        private void ZoneCard(LayoutZone zone)
        {
            var section = LocalTerrainUI.Section("Zone");
            Text(section, "Name", zone.Name, value =>
            {
                zone.Name = Clip(value);
                Changed(false);
            });
            Whole(section, "Music ID", "0..255. The music its sub-zones play unless they set their own.", zone.MusicID, value =>
            {
                zone.MusicID = Profile(value);
                Changed(false);
                return zone.MusicID;
            });
            Whole(section, "Environment ID", "0..255. The environment profile its sub-zones use unless they set their own.", zone.EnvironmentID, value =>
            {
                zone.EnvironmentID = Profile(value);
                Changed(false);
                return zone.EnvironmentID;
            });
            var area = 0f;
            foreach (var subzone in zone.Subzones) area += subzone.Area();
            LocalTerrainUI.Fact(section, "Sub-zones", "", () => zone.Subzones.Count.ToString());
            LocalTerrainUI.Fact(section, "Area", "The sub-zones' areas added up.", () => Area(area));
            var buttons = LocalTerrainUI.Row(true);
            buttons.style.marginTop = 4f;
            buttons.Add(LocalTerrainUI.MainButton("Add sub-zone", "Click corners in the Scene view to draw its outline.", () => StartDrawing(false)));
            buttons.Add(LocalTerrainUI.Button("Frame", "Shows the whole zone in the Scene view.", () => Frame(zone.Bounds())));
            buttons.Add(LocalTerrainUI.Button("Delete zone", "Deletes the zone and all its sub-zones.", () => DeleteZone(zone)));
            section.Add(buttons);
            _details.Add(section);
        }

        private void SubzoneCard(LayoutZone zone, LayoutSubzone subzone)
        {
            var section = LocalTerrainUI.Section("Sub-zone");
            LocalTerrainUI.Fact(section, "Zone", "", () => zone.Name);
            Text(section, "Name", subzone.Name, value =>
            {
                subzone.Name = Clip(value);
                Changed(false);
            });
            IntegerField low = null, high = null;
            low = Whole(section, "Lowest level", $"{ExperienceCalculator.MIN_LEVEL}..{ExperienceCalculator.MAX_LEVEL}. The lowest level of the creatures here.", subzone.MinLevel, value =>
            {
                subzone.MinLevel = Level(value);
                subzone.MaxLevel = Mathf.Max(subzone.MaxLevel, subzone.MinLevel);
                high.SetValueWithoutNotify(subzone.MaxLevel);
                Changed(false);
                return subzone.MinLevel;
            });
            high = Whole(section, "Highest level", $"{ExperienceCalculator.MIN_LEVEL}..{ExperienceCalculator.MAX_LEVEL}. The highest level of the creatures here.", subzone.MaxLevel, value =>
            {
                subzone.MaxLevel = Level(value);
                subzone.MinLevel = Mathf.Min(subzone.MinLevel, subzone.MaxLevel);
                low.SetValueWithoutNotify(subzone.MinLevel);
                Changed(false);
                return subzone.MaxLevel;
            });
            Whole(section, "Music ID", "0..255. 0 plays the zone's music.", subzone.MusicID, value =>
            {
                subzone.MusicID = Profile(value);
                Changed(false);
                return subzone.MusicID;
            });
            Whole(section, "Environment ID", "0..255. 0 uses the zone's environment profile.", subzone.EnvironmentID, value =>
            {
                subzone.EnvironmentID = Profile(value);
                Changed(false);
                return subzone.EnvironmentID;
            });
            LocalTerrainUI.Fact(section, "Corners", "", () => subzone.Outline.Count.ToString());
            LocalTerrainUI.Fact(section, "Area", "", () => Area(subzone.Area()));
            var buttons = LocalTerrainUI.Row(true);
            buttons.style.marginTop = 4f;
            buttons.Add(LocalTerrainUI.Button("Redraw outline", "Draw the outline again from scratch in the Scene view.", () => StartDrawing(true)));
            buttons.Add(LocalTerrainUI.Button("Frame", "Shows the sub-zone in the Scene view.", () => Frame(subzone.Bounds())));
            buttons.Add(LocalTerrainUI.Button("Delete sub-zone", "", () => DeleteSubzone(zone, subzone)));
            section.Add(buttons);
            _details.Add(section);
        }

        private void DrawingCard()
        {
            var card = LocalTerrainUI.Card();
            card.Add(LocalTerrainUI.Heading(_redrawID != 0 ? "Redrawing the outline" : $"New sub-zone of {SelectedZone?.Name}"));
            card.Add(LocalTerrainUI.Muted($"{_draft.Count} corners. Click in the Scene view to add corners; they snap to nearby corners of other outlines."));
            var buttons = LocalTerrainUI.Row(true);
            buttons.style.marginTop = 4f;
            var finish = LocalTerrainUI.MainButton("Finish", "Closes the outline.", () => StopDrawing(true));
            finish.SetEnabled(_draft.Count >= ZoneLayout.MIN_POINTS);
            buttons.Add(finish);
            buttons.Add(LocalTerrainUI.Button("Cancel", "Drops the draft.", () => StopDrawing(false)));
            card.Add(buttons);
            _details.Add(card);
            var keys = LocalTerrainUI.Section("Scene view");
            LocalTerrainUI.Hint(keys, "Click", "Add a corner.");
            LocalTerrainUI.Hint(keys, "Backspace", "Remove the last corner.");
            LocalTerrainUI.Hint(keys, "Enter", "Finish (at least 3 corners).");
            LocalTerrainUI.Hint(keys, "Esc", "Cancel.");
            _details.Add(keys);
        }

        private void Hints(bool subzone)
        {
            var keys = LocalTerrainUI.Section("Scene view", false);
            LocalTerrainUI.Hint(keys, "Click", "Select the sub-zone under the mouse.");
            if (subzone)
            {
                LocalTerrainUI.Hint(keys, "Drag corner", "Move it. It snaps to nearby corners of other outlines.");
                LocalTerrainUI.Hint(keys, "Ctrl-click", "Delete a corner.");
                LocalTerrainUI.Hint(keys, "Edge dot", "Click to add a corner there.");
            }
            _details.Add(keys);
        }

        private static void Text(VisualElement parent, string label, string value, Action<string> set)
        {
            var field = new TextField(label) { value = value, isDelayed = true, maxLength = ZoneLayout.MAX_NAME_LENGTH };
            field.style.marginLeft = 0f;
            LocalTerrainUI.Name(field.labelElement);
            field.RegisterValueChangedCallback(changed => set(changed.newValue));
            parent.Add(field);
        }

        // A whole number that takes effect on Enter or when the field is left. set stores it and returns what was stored, which the field then shows.
        private static IntegerField Whole(VisualElement parent, string label, string tooltip, int value, Func<int, int> set)
        {
            var field = new IntegerField(label) { value = value, isDelayed = true, tooltip = tooltip };
            field.style.marginLeft = 0f;
            LocalTerrainUI.Name(field.labelElement);
            field.RegisterValueChangedCallback(changed => field.SetValueWithoutNotify(set(changed.newValue)));
            parent.Add(field);
            return field;
        }
    }
}
