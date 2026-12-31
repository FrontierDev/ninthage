using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.Editor.WorldEditorV2.UI
{
    // The Zones tab's Wilderness card: what grows in the selected sub-zone. The sub-zone fills itself with it when the Environment
    // Editor's Wilderness tab bakes; no painting is needed inside it.
    internal sealed partial class ZoneTool
    {
        private void WildernessCard(LayoutZone zone, LayoutSubzone subzone)
        {
            var mix = subzone.Wilderness;
            var section = LocalTerrainUI.Section("Wilderness");
            section.Add(LocalTerrainUI.Muted("What grows in this sub-zone. Save here, then Bake in the Environment Editor's Wilderness tab. Missing prefabs are made when it bakes."));
            var biomes = WildMix.Biomes(subzone.Bounds(), place => _layout.Locate(place, out _) == subzone);
            WildMixPanel.Build(section, mix, biomes, zone.Name, () => Changed(false));
            var buttons = LocalTerrainUI.Row(true);
            buttons.style.marginTop = 4f;
            Button copy = null;
            copy = LocalTerrainUI.Button("Copy from", "Replaces these settings with a copy of another sub-zone's.", () => ShowCopyMenu(copy.worldBound, subzone));
            buttons.Add(copy);
            section.Add(buttons);
            _details.Add(section);
        }

        private void ShowCopyMenu(Rect button, LayoutSubzone into)
        {
            var menu = new GenericMenu();
            foreach (var zone in _layout.Zones)
                foreach (var subzone in zone.Subzones)
                {
                    if (subzone == into) continue;
                    var from = subzone;
                    var label = new GUIContent($"{zone.Name}/{subzone.Name} ({WildMix.TREE_NAMES[(int)subzone.Wilderness.Trees]})");
                    if (!subzone.Wilderness.Grows) menu.AddDisabledItem(label);
                    else menu.AddItem(label, false, () =>
                    {
                        into.Wilderness = from.Wilderness.Copy();
                        Changed();
                    });
                }
            if (menu.GetItemCount() == 0) menu.AddDisabledItem(new GUIContent("No other sub-zones"));
            menu.DropDown(button);
        }
    }
}
