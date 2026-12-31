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
    // The Wilderness tab's panel: the brush, the areas near the view, the settings of the selected one, and Bake.
    internal sealed partial class PlantTool
    {
        private const float LIST_NEAR = 1500f;   // areas listed within this of the view's pivot, while nothing is searched for
        private static readonly Color CLEAR_COLOUR = new(0.85f, 0.35f, 0.3f);
        private static readonly Color WILD_COLOUR = new(0.35f, 0.75f, 0.4f), FILL_COLOUR = new(0.4f, 0.6f, 0.9f);

        private Label _state;
        private ToolbarSearchField _search;
        private ScrollView _list;
        private VisualElement _details;
        private Button _brush, _apply, _rebuild, _remove;
        private VisualElement _brushRow;

        internal override VisualElement Build()
        {
            var root = new VisualElement();
            root.style.flexGrow = 1f;
            LocalTerrainUI.Pad(root.style, 8f, 8f);

            var header = LocalTerrainUI.Row();
            header.Add(LocalTerrainUI.Heading("Wilderness"));
            header.Add(LocalTerrainUI.Spring());
            _brush = LocalTerrainUI.MainButton("Brush", "Drag on the ground to paint the selected area larger, or a new area when none is selected. Hold Shift to rub out. Esc stops.", () =>
            {
                if (_brushing) StopBrushing();
                else StartBrushing();
            });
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
            var dots = new Toggle("Planned spots") { value = _showDots, tooltip = "Shows where the selected area places things, near the view, before you bake." };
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
            _apply = LocalTerrainUI.MainButton("Bake", "Saves, then builds the tiles whose areas, or the sub-zones and mixes under them, changed. Uses the zones as saved in the Gameplay Editor. Bake again after roads, water or the ground change.", () => Apply(false));
            _rebuild = LocalTerrainUI.Button("Rebake all", "Builds every tile any area reaches.", () => Apply(false, true));
            _remove = LocalTerrainUI.Button("Remove all", "Takes every baked plant off the tiles. The areas are kept.", () =>
            {
                if (EditorUtility.DisplayDialog("Wilderness", "Take every baked plant off the tiles? The areas are kept.", "Remove", "Cancel")) Apply(true);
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
            var hint = _brushing ? (Painted != null ? $"Drag to paint {Painted.Name} larger, Shift-drag to rub it out. A piece cut off from the rest is dropped. Esc stops. For a new area, stop the brush and click empty ground first." : "Drag to paint a new wilderness area. Inside sub-zones it grows nothing: they fill themselves. Esc stops.")
                : null;
            var painted = _document?.Areas.FindAll(area => area.FillsSubzone == 0).Count ?? 0;
            _state.text = _error ?? hint ?? _status
                ?? (_document == null ? "No wilderness areas are open."
                    : _ground == null ? "Export terrain tiles to paint wilderness on them."
                    : $"{_document.Areas.Count - painted} sub-zones fill themselves (set what grows in the Gameplay Editor's Zones tab) · {painted} painted areas outside them");
            var ready = _document != null && !_running;
            _brush.SetEnabled(ready);
            _brush.text = _brushing ? "Stop brush" : "Brush";
            LocalTerrainUI.Show(_brushRow, _brushing);
            _apply.SetEnabled(ready);
            _rebuild.SetEnabled(ready);
            _remove.SetEnabled(!_running && _applied != null);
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
            var what = area.FillsSubzone > 0 ? "sub-zone" : "painted";
            return _applied != null && _applied.Contains(area.ID) ? what : $"{what} · not baked";
        }

        private static Color AreaColour(PlantArea area) => area.FillsSubzone > 0 ? FILL_COLOUR : WILD_COLOUR;

        private void RefreshDetails()
        {
            if (_details == null) return;
            _details.Clear();
            var area = Selected;
            if (area == null) return;
            var fill = area.FillsSubzone > 0;
            var (mix, biomes, zone) = WildMixes.Where(area, _layout);

            if (fill)
            {
                _details.Add(LocalTerrainUI.Heading(area.Name));
                _details.Add(LocalTerrainUI.Muted(mix == null
                    ? "Its sub-zone is gone from the saved zones."
                    : $"This sub-zone fills itself: {Summary(mix)}. Change what grows in the Gameplay Editor's Zones tab, and save there."));
            }
            else
            {
                var name = new TextField("Name") { isDelayed = true, maxLength = PlantDocument.MAX_NAME_LENGTH };
                LocalTerrainUI.Name(name.labelElement);
                name.SetValueWithoutNotify(area.Name);
                name.RegisterValueChangedCallback(changed =>
                {
                    area.Name = changed.newValue.Trim();
                    Changed(false);
                });
                _details.Add(name);
                var grows = LocalTerrainUI.Section("What grows here");
                grows.Add(LocalTerrainUI.Muted("Only where the area lies outside every sub-zone: inside them, the sub-zones' own settings rule."));
                WildMixPanel.Build(grows, area.Growth, biomes, null, () => Changed(false));
                _details.Add(grows);
            }

            var look = LocalTerrainUI.Section("Layout", !fill);
            if (!fill)
            {
                LocalTerrainUI.Slider(look, "Density", "Times every amount of what grows here.", PlantDocument.MIN_DENSITY, PlantDocument.MAX_DENSITY, 1f,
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
            }
            var seed = LocalTerrainUI.Row();
            seed.Add(LocalTerrainUI.Muted($"Layout {area.Seed}"));
            seed.Add(LocalTerrainUI.Spring());
            seed.Add(LocalTerrainUI.Button("Another layout", "Same settings, everything in other places.", () =>
            {
                area.Seed = (int)(new TreeRng(area.Seed).Next() % 1000000u) + 1;
                Changed();
            }));
            look.Add(seed);
            _details.Add(look);

            var preset = _mixes.Get(area, _layout);
            var each = 0f;
            if (preset != null)
                foreach (var item in preset.Items) each += item.PerHectare;
            var hectares = area.Area() / 10000f;
            var facts = LocalTerrainUI.Section("Facts");
            LocalTerrainUI.Fact(facts, "Size", "Inside the outline.", () => $"{hectares:N1} ha, {area.Outline.Count} corners");
            LocalTerrainUI.Fact(facts, "About", "Over the whole outline, before slopes, water, roads, sub-zones on top and other areas take their share.", () => $"{each * area.Density * hectares:N0} things");
            LocalTerrainUI.Fact(facts, "Biomes", "Under it, in the World Editor's environmental data, the most common first.", () => biomes.Count > 0 ? string.Join(", ", biomes) : "Unknown");
            LocalTerrainUI.Fact(facts, "Hand edits", "Things deleted or moved, and prefabs added, under the area's object in the tile scenes. Bake keeps them.",
                () => area.Edited ? $"{area.Removed.Count:N0} taken out, {area.Placed.Count:N0} placed by hand" : "None");
            _details.Add(facts);
            if (area.Edited)
            {
                var forget = LocalTerrainUI.Row(true);
                forget.Add(LocalTerrainUI.Spring());
                forget.Add(LocalTerrainUI.Button("Forget hand edits", "The next Bake builds the area's tiles as the area alone places them.", () => ForgetEdits(area)));
                _details.Add(forget);
            }

            var buttons = LocalTerrainUI.Row(true);
            buttons.style.marginTop = 4f;
            if (!fill)
            {
                buttons.Add(LocalTerrainUI.Button("Up", "On top of the painted area above it, where they overlap.", () => Move(area, 1)));
                buttons.Add(LocalTerrainUI.Button("Down", "Under the painted area below it.", () => Move(area, -1)));
            }
            buttons.Add(LocalTerrainUI.Button("Frame", "Shows the whole area in the Scene view.", () => Frame(area)));
            if (!fill)
            {
                buttons.Add(LocalTerrainUI.Spring());
                buttons.Add(LocalTerrainUI.Button("Delete", "Deletes the area.", () => Delete(area)));
            }
            _details.Add(buttons);
            if (!fill)
            {
                LocalTerrainUI.Hint(_details, "Brush", "drag to paint the selected area larger, Shift-drag to rub it out");
                LocalTerrainUI.Hint(_details, "Drag", "a corner to move it");
                LocalTerrainUI.Hint(_details, "Ctrl-click", "a corner to delete it");
                LocalTerrainUI.Hint(_details, "Click", "a dot on an edge to add a corner there, or empty ground to select nothing");
            }
            LocalTerrainUI.Hint(_details, "In a tile scene", "move, delete or add prefabs under the area's object; Bake keeps them");
        }

        private static string Summary(WildMix mix) => !mix.Grows ? "nothing grows yet"
            : $"{WildMix.TREE_NAMES[(int)mix.Trees].ToLowerInvariant()} trees, {WildMix.UNDERGROWTH_NAMES[mix.Undergrowth].ToLowerInvariant()} undergrowth, "
              + $"{WildMix.AMOUNT_NAMES[mix.Rocks].ToLowerInvariant()} rocks, {WildMix.AMOUNT_NAMES[mix.Deadwood].ToLowerInvariant()} deadwood";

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
