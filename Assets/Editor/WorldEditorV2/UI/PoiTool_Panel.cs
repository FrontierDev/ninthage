using System;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.Editor.WorldEditorV2.UI
{
    // The POI tab's panel: the points near the view (or found by name), and the settings of the selected one.
    internal sealed partial class PoiTool
    {
        private Label _status;
        private ToolbarSearchField _search;
        private ScrollView _list;
        private VisualElement _details;
        private Button _add;

        internal override VisualElement Build()
        {
            var root = new VisualElement();
            root.style.flexGrow = 1f;
            LocalTerrainUI.Pad(root.style, 8f, 8f);

            var header = LocalTerrainUI.Row();
            header.Add(LocalTerrainUI.Heading("Points of interest"));
            header.Add(LocalTerrainUI.Spring());
            var kind = new EnumField(_newKind) { tooltip = "The kind of point that Add places." };
            kind.style.width = 140f;
            kind.RegisterValueChangedCallback(changed => _newKind = (PoiKind)changed.newValue);
            header.Add(kind);
            _add = LocalTerrainUI.Button("Add", "Then click the ground in the Scene view to place it.", StartPlacing);
            header.Add(_add);
            root.Add(header);
            _status = LocalTerrainUI.Muted("");
            root.Add(_status);

            _search = new ToolbarSearchField { tooltip = "Lists every point whose name holds this text, wherever it is." };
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
                : _document == null ? "No points are open."
                : _ground == null ? "Export terrain tiles to place points on them."
                : $"{_document.Points.Count} points in the world · {_near.Count} near the view";
            _add.SetEnabled(_document != null && !_placing);
            RefreshList();
            if (details) RefreshDetails();
        }

        private void RefreshList()
        {
            if (_list == null) return;
            _list.Clear();
            if (_document == null) return;
            var text = _search.value?.Trim() ?? "";
            var points = text.Length == 0 ? _near
                : _document.Points.FindAll(point => point.Name.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0);
            if (points.Count == 0)
                _list.Add(LocalTerrainUI.Muted(text.Length == 0 ? "No points within 1.5 km of the Scene view." : "No point has that name."));
            foreach (var point in points)
            {
                var id = point.ID;
                var selected = id == _selected;
                var row = LocalTerrainUI.Row();
                row.style.paddingTop = row.style.paddingBottom = 4f;
                row.style.paddingLeft = row.style.paddingRight = 6f;
                LocalTerrainUI.Hover(row, () => LocalTerrainUI.RowColour(selected), () => LocalTerrainUI.RowHoverColour(selected));
                row.Add(LocalTerrainUI.Dot(KindColour(point.Kind)));
                var label = new Label(point.Name);
                label.style.flexGrow = 1f;
                row.Add(label);
                row.Add(LocalTerrainUI.Muted(PoiDocument.KindName(point.Kind)));
                row.RegisterCallback<MouseDownEvent>(click =>
                {
                    if (click.button != 0) return;
                    Select(id);
                    if (click.clickCount >= 2) Frame(point);
                });
                _list.Add(row);
            }
        }

        private void RefreshDetails()
        {
            if (_details == null) return;
            _details.Clear();
            if (_document == null) return;
            if (_placing)
            {
                var card = LocalTerrainUI.Card();
                card.Add(LocalTerrainUI.Heading($"Placing a {PoiDocument.KindName(_newKind).ToLowerInvariant()}"));
                card.Add(LocalTerrainUI.Muted("Click the ground in the Scene view. Esc cancels."));
                card.Add(LocalTerrainUI.Button("Cancel", "", StopPlacing));
                _details.Add(card);
                return;
            }
            if (Selected is not { } point)
            {
                _details.Add(LocalTerrainUI.Muted("Select a point, or choose a kind and press Add."));
                return;
            }

            var section = LocalTerrainUI.Section("Point");
            var name = new TextField("Name") { value = point.Name, isDelayed = true, maxLength = PoiDocument.MAX_NAME_LENGTH };
            name.style.marginLeft = 0f;
            LocalTerrainUI.Name(name.labelElement);
            name.RegisterValueChangedCallback(changed =>
            {
                point.Name = changed.newValue.Length > PoiDocument.MAX_NAME_LENGTH ? changed.newValue.Substring(0, PoiDocument.MAX_NAME_LENGTH) : changed.newValue;
                Changed(false);
            });
            section.Add(name);
            var kind = new EnumField("Kind", point.Kind);
            kind.style.marginLeft = 0f;
            LocalTerrainUI.Name(kind.labelElement);
            kind.RegisterValueChangedCallback(changed =>
            {
                point.Kind = (PoiKind)changed.newValue;
                Changed(false);
            });
            section.Add(kind);
            LocalTerrainUI.Slider(section, "Lift (m)", "Height above the ground.", 0f, PoiDocument.MAX_LIFT, 0f, () => point.Lift, value =>
            {
                point.Lift = value;
                Changed(false);
            });
            LocalTerrainUI.Slider(section, "Facing (°)", "Degrees clockwise from north. Drag the arrow's tip in the Scene view too.", 0f, 359.9f, 0f, () => point.Yaw, value =>
            {
                point.Yaw = Mathf.Repeat(value, 360f);
                Changed(false);
            });
            LocalTerrainUI.Slider(section, "Radius (m)", "The area the point covers; 0 for a single spot.", 0f, PoiDocument.MAX_RADIUS, 0f, () => point.Radius, value =>
            {
                point.Radius = value;
                Changed(false);
            });
            var notes = new TextField("Notes") { value = point.Notes, isDelayed = true, multiline = true, maxLength = PoiDocument.MAX_NOTES_LENGTH };
            notes.style.marginLeft = 0f;
            notes.style.whiteSpace = WhiteSpace.Normal;
            LocalTerrainUI.Name(notes.labelElement);
            notes.RegisterValueChangedCallback(changed =>
            {
                point.Notes = changed.newValue.Length > PoiDocument.MAX_NOTES_LENGTH ? changed.newValue.Substring(0, PoiDocument.MAX_NOTES_LENGTH) : changed.newValue;
                Changed(false);
            });
            section.Add(notes);
            LocalTerrainUI.Fact(section, "Position", "World X and Z.", () => $"{point.Position.x:0.0}, {point.Position.y:0.0}");
            LocalTerrainUI.Fact(section, "Zone", "The zone and sub-zone it lies in, from the Zones tab's saved layout.", () => ZoneOf(point));
            var buttons = LocalTerrainUI.Row(true);
            buttons.style.marginTop = 4f;
            buttons.Add(LocalTerrainUI.Button("Frame", "Shows the point in the Scene view.", () => Frame(point)));
            buttons.Add(LocalTerrainUI.Button("Delete", "", () => Delete(point)));
            section.Add(buttons);
            _details.Add(section);

            var keys = LocalTerrainUI.Section("Scene view", false);
            LocalTerrainUI.Hint(keys, "Click", "Select a point.");
            LocalTerrainUI.Hint(keys, "Drag point", "Move it over the ground.");
            LocalTerrainUI.Hint(keys, "Drag tip", "Turn it.");
            _details.Add(keys);
        }
    }
}
