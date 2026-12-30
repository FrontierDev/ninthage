using System;
using System.Collections.Generic;
using Game.Editor.TreeStudio;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.Editor.WorldEditorV2.UI
{
    // The Plants tab's panel: the areas near the view, the settings of the selected one, and Apply.
    internal sealed partial class PlantTool
    {
        private const float LIST_NEAR = 1500f;   // areas listed within this of the view's pivot, while nothing is searched for
        private const string SUGGESTED = "  (suggested)";
        private static readonly Color CLEAR_COLOUR = new(0.85f, 0.35f, 0.3f);

        private Label _state;
        private ToolbarSearchField _search;
        private ScrollView _list;
        private VisualElement _details;
        private Button _drawFill, _drawClear, _brush, _apply, _rebuild, _remove;
        private VisualElement _brushRow;

        internal override VisualElement Build()
        {
            var root = new VisualElement();
            root.style.flexGrow = 1f;
            LocalTerrainUI.Pad(root.style, 8f, 8f);

            var header = LocalTerrainUI.Row();
            header.Add(LocalTerrainUI.Heading("Plants"));
            header.Add(LocalTerrainUI.Spring());
            _drawFill = LocalTerrainUI.Button("Draw area", "Click corners on the ground, then press Enter. The area is filled with a placement preset from the Tree Studio.", () => StartDrawing(PlantAreaMode.Fill));
            _drawClear = LocalTerrainUI.Button("Draw clearing", "An area that keeps the areas below it out: a glade, a camp, a path through a wood.", () => StartDrawing(PlantAreaMode.Clear));
            _brush = LocalTerrainUI.Button("Brush", "Drag on the ground to paint the selected area larger, or a new area when none is selected. Hold Shift to rub out. Esc stops.", () =>
            {
                if (_brushing) StopBrushing();
                else StartBrushing();
            });
            header.Add(_drawFill);
            header.Add(_drawClear);
            header.Add(_brush);
            root.Add(header);
            _brushRow = new VisualElement();
            LocalTerrainUI.Slider(_brushRow, "Brush size", "The brush's radius in metres.", PlantBrush.LEAST_RADIUS, PlantBrush.MOST_RADIUS, 12f,
                () => _brushRadius, value =>
                {
                    _brushRadius = value;
                    SceneView.RepaintAll();
                });
            root.Add(_brushRow);
            _state = LocalTerrainUI.Muted("");
            _state.style.whiteSpace = WhiteSpace.Normal;
            root.Add(_state);

            var options = LocalTerrainUI.Row(true);
            var dots = new Toggle("Planned spots") { value = _showDots, tooltip = "Shows where the selected area places things, near the view, before you apply." };
            dots.RegisterValueChangedCallback(changed =>
            {
                _showDots = changed.newValue;
                SceneView.RepaintAll();
            });
            options.Add(dots);
            root.Add(options);

            _search = new ToolbarSearchField { tooltip = "Shows every area whose name holds this text, wherever it is." };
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

            var card = LocalTerrainUI.Card();
            card.style.marginTop = 6f;
            var buttons = LocalTerrainUI.Row(true);
            _apply = LocalTerrainUI.MainButton("Apply", "Saves, then builds the tiles that changed areas reach. Apply again after roads, water or the ground change.", () => Apply(false));
            _rebuild = LocalTerrainUI.Button("Rebuild all", "Builds every tile any area reaches.", () => Apply(false, true));
            _remove = LocalTerrainUI.Button("Remove all", "Takes every plant off the tiles. The areas are kept.", () =>
            {
                if (EditorUtility.DisplayDialog("Plants", "Take every placed plant off the tiles? The areas are kept.", "Remove", "Cancel")) Apply(true);
            });
            buttons.Add(_apply);
            buttons.Add(_rebuild);
            buttons.Add(_remove);
            card.Add(buttons);
            root.Add(card);

            Sync(true);
            return root;
        }

        private void Sync(bool details)
        {
            if (_list == null) return;
            var hint = _drawing ? "Click corners on the ground. Backspace takes the last away, Enter finishes, Esc cancels."
                : _brushing ? (Selected != null ? $"Drag to paint {Selected.Name} larger, Shift-drag to rub it out. A piece cut off from the rest is dropped. Esc stops." : "Drag to paint a new area. Esc stops.")
                : null;
            _state.text = _error ?? hint ?? _status
                ?? (_document == null ? "No plant areas are open."
                    : _ground == null ? "Export terrain tiles to draw areas on them."
                    : _presets.Count == 0 ? $"{_document.Areas.Count} areas. Make a placement preset in the Tree Studio to fill them."
                    : $"{_document.Areas.Count} areas · {_presets.Count} presets");
            var ready = _document != null && !_drawing && !_running;
            _drawFill.SetEnabled(ready);
            _drawClear.SetEnabled(ready);
            _brush.SetEnabled(_document != null && !_drawing && !_running);
            _brush.text = _brushing ? "Stop brush" : "Brush";
            LocalTerrainUI.Show(_brushRow, _brushing);
            _apply.SetEnabled(ready);
            _rebuild.SetEnabled(ready);
            _remove.SetEnabled(!_drawing && !_running && _applied != null);
            RefreshList();
            if (details) RefreshDetails();
        }

        private void RefreshList()
        {
            if (_list == null) return;
            _list.Clear();
            if (_document == null) return;
            var text = _search.value?.Trim() ?? "";
            var view = SceneView.lastActiveSceneView;
            var pivot = view != null ? new Vector2(view.pivot.x, view.pivot.z) : Vector2.zero;
            var near = new Rect(pivot.x - LIST_NEAR, pivot.y - LIST_NEAR, LIST_NEAR * 2f, LIST_NEAR * 2f);
            // Top first, as in the Scene view.
            for (var i = _document.Areas.Count - 1; i >= 0; i--)
            {
                var area = _document.Areas[i];
                var shown = text.Length > 0 ? area.Name.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0 : area.Bounds().Overlaps(near) || area.ID == _selected;
                if (!shown) continue;
                var id = area.ID;
                var selected = id == _selected;
                var row = LocalTerrainUI.Row();
                row.style.paddingTop = row.style.paddingBottom = 4f;
                LocalTerrainUI.Pad(row.style, 6f, 4f);
                LocalTerrainUI.Hover(row, () => LocalTerrainUI.RowColour(selected), () => LocalTerrainUI.RowHoverColour(selected));
                row.Add(LocalTerrainUI.Dot(AreaColour(area)));
                var label = new Label(area.Name);
                label.style.flexGrow = 1f;
                row.Add(label);
                row.Add(LocalTerrainUI.Muted(Note(area)));
                row.RegisterCallback<MouseDownEvent>(click =>
                {
                    Select(id);
                    if (click.clickCount >= 2) Frame(area);
                });
                _list.Add(row);
            }
        }

        private string Note(PlantArea area)
        {
            var what = area.Mode == PlantAreaMode.Clear ? "Clearing" : PresetOf(area.Preset)?.name ?? "No preset";
            return _applied != null && _applied.Contains(area.ID) ? what : $"{what} · not applied";
        }

        private Color AreaColour(PlantArea area) =>
            area.Mode == PlantAreaMode.Clear ? CLEAR_COLOUR : PresetOf(area.Preset)?.Swatch ?? Color.grey;

        private void RefreshDetails()
        {
            if (_details == null) return;
            _details.Clear();
            var area = Selected;
            if (area == null || _drawing) return;

            var name = new TextField("Name") { isDelayed = true, maxLength = PlantDocument.MAX_NAME_LENGTH };
            LocalTerrainUI.Name(name.labelElement);
            name.SetValueWithoutNotify(area.Name);
            name.RegisterValueChangedCallback(changed =>
            {
                area.Name = changed.newValue.Trim();
                Changed(false);
            });
            _details.Add(name);

            var biomes = BiomesOf(area);
            if (area.Mode == PlantAreaMode.Fill)
            {
                AddPresetChoice(area);
                var look = LocalTerrainUI.Section("Fill");
                LocalTerrainUI.Slider(look, "Density", "Times the preset's numbers a hectare.", PlantDocument.MIN_DENSITY, PlantDocument.MAX_DENSITY, 1f,
                    () => area.Density, value =>
                    {
                        area.Density = value;
                        Changed(false);
                    });
                LocalTerrainUI.Slider(look, "Feather", "Metres inside the edge over which fewer and fewer stand, so the area has no hard line.", 0f, PlantDocument.MAX_FEATHER, PlantDocument.USUAL_FEATHER,
                    () => area.Feather, value =>
                    {
                        area.Feather = value;
                        Changed(false);
                    });
                var seed = LocalTerrainUI.Row();
                seed.Add(LocalTerrainUI.Muted($"Layout {area.Seed}"));
                seed.Add(LocalTerrainUI.Spring());
                seed.Add(LocalTerrainUI.Button("Another layout", "Same preset and settings, everything in other places.", () =>
                {
                    area.Seed = (int)(new TreeRng(area.Seed).Next() % 1000000u) + 1;
                    Changed();
                }));
                look.Add(seed);
                _details.Add(look);
            }
            else _details.Add(LocalTerrainUI.Muted("A clearing: nothing of the areas below it is placed inside it."));

            AddSubzoneChoice(area);

            var facts = LocalTerrainUI.Section("Facts");
            var hectares = area.Area() / 10000f;
            LocalTerrainUI.Fact(facts, "Size", "Inside the outline.", () => $"{hectares:N1} ha, {area.Outline.Count} corners");
            if (area.Mode == PlantAreaMode.Fill && PresetOf(area.Preset) is { } preset)
            {
                var each = 0f;
                foreach (var item in preset.Items) each += item.PerHectare;
                LocalTerrainUI.Fact(facts, "About", "Before slopes, water, roads and the areas above it take their share.", () => $"{each * area.Density * hectares:N0} things");
            }
            LocalTerrainUI.Fact(facts, "Biomes", "Under the area, in the World Editor's environmental data, the most common first.", () => biomes.Count > 0 ? string.Join(", ", biomes) : "Unknown");
            LocalTerrainUI.Fact(facts, "Hand edits", "Things deleted or moved, and prefabs added, under the area's object in the tile scenes. Apply keeps them.",
                () => area.Edited ? $"{area.Removed.Count:N0} taken out, {area.Placed.Count:N0} placed by hand" : "None");
            _details.Add(facts);
            if (area.Edited)
            {
                var forget = LocalTerrainUI.Row(true);
                forget.Add(LocalTerrainUI.Spring());
                forget.Add(LocalTerrainUI.Button("Forget hand edits", "The next Apply builds the area's tiles as the area alone places them.", () => ForgetEdits(area)));
                _details.Add(forget);
            }

            var row = LocalTerrainUI.Row(true);
            row.style.marginTop = 4f;
            row.Add(LocalTerrainUI.Button("Up", "On top of the area above it, where they overlap.", () => Move(area, 1)));
            row.Add(LocalTerrainUI.Button("Down", "Under the area below it.", () => Move(area, -1)));
            row.Add(LocalTerrainUI.Button("Frame", "Shows the whole area in the Scene view.", () => Frame(area)));
            row.Add(LocalTerrainUI.Spring());
            row.Add(LocalTerrainUI.Button("Delete", "Deletes the area.", () => Delete(area)));
            _details.Add(row);
            LocalTerrainUI.Hint(_details, "Drag", "a corner to move it");
            LocalTerrainUI.Hint(_details, "Ctrl-click", "a corner to delete it");
            LocalTerrainUI.Hint(_details, "Click", "a dot on an edge to add a corner there");
            LocalTerrainUI.Hint(_details, "In a tile scene", "move, delete or add prefabs under the area's object; Apply keeps them");
        }

        // The presets that belong where the area is come first, then all others.
        private void AddPresetChoice(PlantArea area)
        {
            var suggested = Suggested(area);
            var guids = new List<string>(suggested);
            var names = suggested.ConvertAll(guid => PresetOf(guid)?.name + SUGGESTED);
            foreach (var (guid, preset) in _presets)
            {
                if (suggested.Contains(guid)) continue;
                guids.Add(guid);
                names.Add(preset.name);
            }
            var at = guids.IndexOf(area.Preset);
            if (at < 0)
            {
                guids.Insert(0, area.Preset);
                names.Insert(0, area.Preset.Length == 0 ? "None" : "Missing preset");
                at = 0;
            }
            for (var i = 0; i < names.Count; i++)
                if (guids[i].Length > 0 && PresetOf(guids[i]) == null && i != at) names[i] = $"{names[i]} (breaks its rules)";
            var field = new DropdownField("Preset", names, at)
            {
                tooltip = "Made in the Tree Studio. Those whose biomes or zones fit where the area is are suggested first; any preset can be used."
            };
            field.style.marginLeft = 0f;
            LocalTerrainUI.Name(field.labelElement);
            field.RegisterValueChangedCallback(changed =>
            {
                var index = names.IndexOf(changed.newValue);
                if (index < 0 || guids[index] == area.Preset) return;
                area.Preset = guids[index];
                Changed();
            });
            _details.Add(field);
        }

        // The sub-zones near the area, the one that covers most of it first. For finding and sorting only.
        private void AddSubzoneChoice(PlantArea area)
        {
            var ids = new List<int> { 0 };
            var names = new List<string> { "None" };
            foreach (var (zone, subzone, _) in SubzonesNear(area))
            {
                ids.Add(subzone.ID);
                names.Add($"{zone.Name} › {subzone.Name}");
            }
            if (!ids.Contains(area.SubzoneID))
            {
                ids.Add(area.SubzoneID);
                names.Add(SubzoneName(area.SubzoneID));
            }
            var field = new DropdownField("Sub-zone", names, ids.IndexOf(area.SubzoneID))
            {
                tooltip = "The Gameplay Editor's sub-zone this area is filed under, for bookkeeping. It changes nothing that is placed. Sub-zones near the area are offered."
            };
            field.style.marginLeft = 0f;
            LocalTerrainUI.Name(field.labelElement);
            field.RegisterValueChangedCallback(changed =>
            {
                var index = names.IndexOf(changed.newValue);
                if (index < 0 || ids[index] == area.SubzoneID) return;
                area.SubzoneID = ids[index];
                Changed(false);
            });
            _details.Add(field);
        }

        private void Frame(PlantArea area)
        {
            var view = SceneView.lastActiveSceneView;
            if (view == null) return;
            var bounds = area.Bounds();
            var middle = LocalTerrainScene.Place(_ground, bounds.center, view.pivot.y);
            var size = Mathf.Max(bounds.width, bounds.height, 24f);
            view.Frame(new Bounds(middle, new Vector3(size, size * 0.5f, size)), false);
        }
    }
}
