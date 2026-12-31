using System;
using System.Collections.Generic;
using Game.Editor.TreeStudio;
using Game.Editor.WorldEditorV2.Data;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.Editor.WorldEditorV2.UI
{
    /// <summary>
    /// The controls of a WildMix, shared by the Gameplay Editor's Zones tab (a sub-zone) and the Environment Editor's Wilderness tab
    /// (a painted area): four amounts, and the species picked for the biomes there, each of which can be left out.
    /// </summary>
    internal static class WildMixPanel
    {
        private static readonly (string Kind, Func<StudioEntry, bool> Is)[] KINDS =
        {
            ("Trees", entry => entry is TreeSpecies), ("Bushes", entry => entry is BushSpecies),
            ("Boulders", entry => entry is RockSpecies), ("Logs", entry => entry is LogSpecies), ("Water herbs", entry => entry is WaterSpecies)
        };

        /// <summary>
        /// Adds the controls to <paramref name="parent"/>. <paramref name="changed"/> is called after an amount changes or a species
        /// is ticked or unticked; the controls keep their own state, so the caller need not build them again.
        /// </summary>
        internal static void Build(VisualElement parent, WildMix mix, List<string> biomes, string zone, Action changed)
        {
            Choice(parent, "Trees", "How wooded it is: from a few lone trees to dense forest.", WildMix.TREE_NAMES, (int)mix.Trees, value =>
            {
                mix.Trees = (WildTrees)value;
                changed();
            });
            Choice(parent, "Undergrowth", "Bushes, and saplings where there are trees.", WildMix.UNDERGROWTH_NAMES, mix.Undergrowth, value =>
            {
                mix.Undergrowth = value;
                changed();
            });
            Choice(parent, "Rocks", "Boulders of every size.", WildMix.AMOUNT_NAMES, mix.Rocks, value =>
            {
                mix.Rocks = value;
                changed();
            });
            Choice(parent, "Deadwood", "Logs and stumps, and dead and fallen trees where there are trees.", WildMix.AMOUNT_NAMES, mix.Deadwood, value =>
            {
                mix.Deadwood = value;
                changed();
            });
            Choice(parent, "Water herbs", "Herbs for herbalists on the banks, at the water's edge, standing in, floating on and under the water, by each species' habit; and boulders and logs sunk in it where there are rocks or deadwood.", WildMix.AMOUNT_NAMES, mix.Water, value =>
            {
                mix.Water = value;
                changed();
            });

            var species = LocalTerrainUI.Section("Species", false);
            species.Add(LocalTerrainUI.Muted(biomes.Count > 0
                ? $"The species set to grow in {string.Join(", ", biomes)}{(string.IsNullOrEmpty(zone) ? "" : $" or in {zone}")} (Tree Studio, where it grows). Untick any you don't want here."
                : "The World Editor's biomes could not be read here, so only species set to grow in this zone are listed."));
            var suited = WildMix.Suited(WildMix.Library(), biomes, zone);
            foreach (var (kind, isKind) in KINDS)
            {
                var ofKind = suited.FindAll(entry => isKind(entry));
                var row = LocalTerrainUI.Row(true);
                row.style.marginTop = 2f;
                var label = new Label(kind) { style = { width = 84f, unityFontStyleAndWeight = FontStyle.Bold } };
                row.Add(label);
                if (ofKind.Count == 0)
                {
                    var note = LocalTerrainUI.Muted("None grows here: set where species grow in the Tree Studio.");
                    note.style.color = LocalTerrainUI.WarningColour;
                    row.Add(note);
                }
                foreach (var entry in ofKind)
                {
                    var guid = WildMix.Guid(entry);
                    var toggle = new Toggle { text = entry.name, value = !mix.Excluded.Contains(guid), tooltip = $"Whether {entry.name} grows here." };
                    toggle.style.marginRight = 12f;
                    toggle.RegisterValueChangedCallback(change =>
                    {
                        mix.Excluded.Remove(guid);
                        if (!change.newValue && mix.Excluded.Count < WildMix.MOST_EXCLUDED) mix.Excluded.Add(guid);
                        changed();
                    });
                    row.Add(toggle);
                }
                species.Add(row);
            }
            parent.Add(species);
        }

        private static void Choice(VisualElement parent, string label, string tooltip, string[] names, int at, Action<int> set)
        {
            var list = new List<string>(names);
            var field = new DropdownField(label, list, Mathf.Clamp(at, 0, list.Count - 1)) { tooltip = tooltip };
            field.style.marginLeft = 0f;
            LocalTerrainUI.Name(field.labelElement);
            field.RegisterValueChangedCallback(change =>
            {
                var index = list.IndexOf(change.newValue);
                if (index >= 0) set(index);
            });
            parent.Add(field);
        }
    }
}
