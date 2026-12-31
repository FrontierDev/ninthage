using System;
using System.Collections.Generic;
using Game.Editor.TreeStudio;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.Editor.WorldEditorV2.UI
{
    // The Zones tab's Wilderness card: what grows where wilderness is painted inside the selected sub-zone (Environment Editor,
    // Wilderness tab). The trees, bushes, boulders and logs come from the Tree Studio's library; any whose prefabs are not saved yet
    // can be made here.
    internal sealed partial class ZoneTool
    {
        private static readonly string[] SPOTS = { "In groups", "Round groups", "Between groups" };   // by PresetSpot

        private void WildernessCard(LayoutSubzone subzone)
        {
            var mix = subzone.Wilderness;
            var section = LocalTerrainUI.Section($"Wilderness  {mix.Items.Count}");
            section.Add(LocalTerrainUI.Muted("What grows where wilderness is painted inside this sub-zone, in the Environment Editor's Wilderness tab. Save here, then bake there."));

            var groups = LocalTerrainUI.Section("Groups");
            LocalTerrainUI.Slider(groups, "Spacing", "Metres between the middles of neighbouring groups.", PlacementPreset.LEAST_SPACING, PlacementPreset.MOST_SPACING, 48f,
                () => mix.GroupSpacing, value =>
                {
                    mix.GroupSpacing = value;
                    mix.GroupRadius = Mathf.Min(mix.GroupRadius, value);
                    Changed(false);
                });
            LocalTerrainUI.Slider(groups, "Radius", "How far a group's members stand from its middle, in metres.", PlacementPreset.LEAST_RADIUS, PlacementPreset.MOST_SPACING, 14f,
                () => mix.GroupRadius, value =>
                {
                    mix.GroupRadius = Mathf.Min(value, mix.GroupSpacing);
                    Changed(false);
                });
            LocalTerrainUI.Slider(groups, "Clearings", "The share of the places for a group that stay open ground.", 0f, PlacementPreset.MOST_CLEARINGS, 0.25f,
                () => mix.Clearings, value =>
                {
                    mix.Clearings = value;
                    Changed(false);
                });
            section.Add(groups);

            var library = Library();
            var missing = new List<StudioEntry>();
            foreach (var item in mix.Items)
            {
                var species = library.Find(entry => AssetGuid(entry) == item.Species);
                if (species != null && PlacementPrefabs.Of(species, item.Form).Count == 0 && !missing.Contains(species)) missing.Add(species);
                section.Add(ItemCard(mix, item, species));
            }
            if (mix.Items.Count == 0) section.Add(LocalTerrainUI.Muted("Nothing grows here yet. Add trees, bushes, boulders and logs."));

            var buttons = LocalTerrainUI.Row(true);
            buttons.style.marginTop = 4f;
            Button add = null;
            add = LocalTerrainUI.MainButton("Add", "Adds a tree, bush, boulder or log of the Tree Studio's library.", () => ShowAddMenu(add.worldBound, mix, library));
            add.SetEnabled(mix.Items.Count < PlacementPreset.MOST_ITEMS);
            buttons.Add(add);
            Button copy = null;
            copy = LocalTerrainUI.Button("Copy from", "Replaces this mix with a copy of another sub-zone's.", () => ShowCopyMenu(copy.worldBound, subzone));
            buttons.Add(copy);
            if (missing.Count > 0)
                buttons.Add(LocalTerrainUI.Button($"Make missing prefabs ({missing.Count})", "Saves the prefabs of every species here that has none yet, as the Tree Studio's Save does.", () => MakePrefabs(missing)));
            section.Add(buttons);
            _details.Add(section);
        }

        // One card per thing. Each control holds its thing, not its place in the list.
        private VisualElement ItemCard(WildMix mix, WildItem item, StudioEntry species)
        {
            var card = LocalTerrainUI.Card();
            card.style.marginBottom = 4f;
            var head = LocalTerrainUI.Row();
            head.Add(LocalTerrainUI.Dot(species != null ? species.Swatch : Color.grey));
            var forms = species != null ? PlacementPrefabs.Forms(species) : (IReadOnlyList<string>)Array.Empty<string>();
            var form = forms.Count > 0 ? forms[Mathf.Clamp(item.Form, 0, forms.Count - 1)] : "";
            head.Add(LocalTerrainUI.Heading(species == null ? "Missing species" : forms.Count > 1 ? $"{species.name}  {form}" : species.name));
            head.Add(LocalTerrainUI.Spring());
            head.Add(LocalTerrainUI.Button("Remove", "Takes it out of the mix.", () =>
            {
                mix.Items.Remove(item);
                Changed();
            }));
            card.Add(head);
            if (species == null)
            {
                card.Add(LocalTerrainUI.Muted("Its species is no longer in the Tree Studio's library, so nothing of it grows."));
                return card;
            }
            if (PlacementPrefabs.Of(species, item.Form).Count == 0)
            {
                var row = LocalTerrainUI.Row();
                var note = LocalTerrainUI.Muted("No prefabs saved yet: none grows until they are.");
                note.style.color = LocalTerrainUI.WarningColour;
                note.style.flexGrow = 1f;
                row.Add(note);
                row.Add(LocalTerrainUI.Button("Make prefabs", $"Saves the prefabs of {species.name}, as the Tree Studio's Save does.", () => MakePrefabs(new List<StudioEntry> { species })));
                card.Add(row);
            }
            if (forms.Count > 1)
                Choice(card, "Form", "Which of its forms.", new List<string>(forms), Mathf.Clamp(item.Form, 0, forms.Count - 1), value =>
                {
                    item.Form = value;
                    Changed();
                });
            Choice(card, "Where", "In groups: round the middles of the groups. Round groups: at their edges. Between groups: alone on the open ground.",
                new List<string>(SPOTS), (int)item.Spot, value =>
                {
                    item.Spot = (PresetSpot)value;
                    Changed(false);
                });
            LocalTerrainUI.Slider(card, "A hectare", "How many stand in a hectare of painted wilderness, on average, before its density.", 0f, 60f, 10f,
                () => item.PerHectare, value =>
                {
                    item.PerHectare = Mathf.Clamp(value, 0f, PresetItem.MOST_PER_HECTARE);
                    Changed(false);
                });
            LocalTerrainUI.Slider(card, "Room", "Metres round its middle that nothing else of its group stands in. Also how far it keeps from roads.", PresetItem.LEAST_ROOM, 12f, item.Room,
                () => item.Room, value =>
                {
                    item.Room = Mathf.Clamp(value, PresetItem.LEAST_ROOM, PresetItem.MOST_ROOM);
                    Changed(false);
                });
            LocalTerrainUI.Slider(card, "Steepest", "It is not placed on ground steeper than this, in degrees.", 0f, 90f, item.MaxSlope,
                () => item.MaxSlope, value =>
                {
                    item.MaxSlope = value;
                    Changed(false);
                });
            LocalTerrainUI.Slider(card, "Smallest", "The least it is scaled by.", PresetItem.LEAST_SCALE, PresetItem.MOST_SCALE, 0.9f,
                () => item.LeastScale, value =>
                {
                    item.LeastScale = Mathf.Min(value, item.MostScale);
                    Changed(false);
                });
            LocalTerrainUI.Slider(card, "Largest", "The most it is scaled by.", PresetItem.LEAST_SCALE, PresetItem.MOST_SCALE, 1.1f,
                () => item.MostScale, value =>
                {
                    item.MostScale = Mathf.Max(value, item.LeastScale);
                    Changed(false);
                });
            return card;
        }

        private static void Choice(VisualElement parent, string label, string tooltip, List<string> names, int at, Action<int> set)
        {
            var field = new DropdownField(label, names, at) { tooltip = tooltip };
            field.style.marginLeft = 0f;
            LocalTerrainUI.Name(field.labelElement);
            field.RegisterValueChangedCallback(changed =>
            {
                var index = names.IndexOf(changed.newValue);
                if (index >= 0) set(index);
            });
            parent.Add(field);
        }

        // Every tree, bush, boulder and log of the Tree Studio's library, by kind and then name.
        private static List<StudioEntry> Library()
        {
            var library = new List<StudioEntry>();
            foreach (var guid in AssetDatabase.FindAssets($"t:{nameof(StudioEntry)}"))
            {
                var entry = AssetDatabase.LoadAssetAtPath<StudioEntry>(AssetDatabase.GUIDToAssetPath(guid));
                if (entry != null && PlacementPrefabs.Placeable(entry)) library.Add(entry);
            }
            library.Sort((a, b) =>
            {
                var kinds = string.CompareOrdinal(PlacementPrefabs.KindName(a), PlacementPrefabs.KindName(b));
                return kinds != 0 ? kinds : string.CompareOrdinal(a.name, b.name);
            });
            return library;
        }

        private static string AssetGuid(UnityEngine.Object asset) => AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(asset));

        private void ShowAddMenu(Rect button, WildMix mix, List<StudioEntry> library)
        {
            var menu = new GenericMenu();
            foreach (var species in library)
            {
                var forms = PlacementPrefabs.Forms(species);
                for (var form = 0; form < forms.Count; form++)
                {
                    var chosen = form;
                    var path = forms.Count > 1 ? $"{PlacementPrefabs.KindName(species)}/{species.name}/{forms[form]}" : $"{PlacementPrefabs.KindName(species)}/{species.name}";
                    menu.AddItem(new GUIContent(path), false, () =>
                    {
                        if (mix.Items.Count >= PlacementPreset.MOST_ITEMS) return;
                        var grown = species is TreeSpecies && chosen == 0;
                        var spot = grown ? PresetSpot.InGroups : species is RockSpecies ? PresetSpot.Between : PresetSpot.AroundGroups;
                        var made = PlacementPrefabs.NewItem(species, chosen, spot, grown ? 12f : 3f);
                        mix.Items.Add(new WildItem
                        {
                            Species = AssetGuid(species), Form = chosen, Spot = made.Spot, PerHectare = made.PerHectare, Room = made.Room,
                            MaxSlope = made.MaxSlope, LeastScale = made.LeastScale, MostScale = made.MostScale
                        });
                        Changed();
                    });
                }
            }
            menu.DropDown(button);
        }

        private void ShowCopyMenu(Rect button, LayoutSubzone into)
        {
            var menu = new GenericMenu();
            foreach (var zone in _layout.Zones)
                foreach (var subzone in zone.Subzones)
                {
                    if (subzone == into) continue;
                    var from = subzone;
                    var label = new GUIContent($"{zone.Name}/{subzone.Name} ({subzone.Wilderness.Items.Count})");
                    if (subzone.Wilderness.Items.Count == 0) menu.AddDisabledItem(label);
                    else menu.AddItem(label, false, () =>
                    {
                        into.Wilderness = from.Wilderness.Copy();
                        Changed();
                    });
                }
            if (menu.GetItemCount() == 0) menu.AddDisabledItem(new GUIContent("No other sub-zones"));
            menu.DropDown(button);
        }

        // Saves the prefabs of each species as the Tree Studio's Save does; the mix itself does not change.
        private void MakePrefabs(List<StudioEntry> species)
        {
            var failed = new List<string>();
            try
            {
                for (var i = 0; i < species.Count; i++)
                {
                    EditorUtility.DisplayProgressBar("Making prefabs", species[i].name, (float)i / species.Count);
                    var folder = species[i] switch
                    {
                        TreeSpecies tree => TreeBaker.Save(tree),
                        BushSpecies bush => TreeBaker.Save(bush),
                        RockSpecies rock => TreeBaker.Save(rock),
                        LogSpecies log => TreeBaker.Save(log),
                        _ => null
                    };
                    if (folder == null) failed.Add(species[i].name);
                }
            }
            finally { EditorUtility.ClearProgressBar(); }
            if (failed.Count > 0)
                EditorUtility.DisplayDialog("Zones", $"The prefabs of {string.Join(", ", failed)} could not be made: their shaders are missing. Open the Tree Studio to see why.", "OK");
            Sync(true);
        }
    }
}
