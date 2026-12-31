using Game.Editor.WorldEditorV2.UI;
using UnityEngine.UIElements;

namespace Game.Editor.TreeStudio
{
    /// <summary>The settings that flowers and water plants share.</summary>
    internal abstract class BloomKind<T> : PlantKind<T> where T : BloomSpecies
    {
        protected static void BuildInvent(VisualElement panel, T species, StudioFields fields)
        {
            var section = LocalTerrainUI.Section("Invent");
            var row = LocalTerrainUI.Row(true);
            row.Add(LocalTerrainUI.Button("New shape", "Grows one nobody planned. Press again for the next one, undo to go back.", () => fields.ChangeShape(species.InventShape)));
            row.Add(LocalTerrainUI.Button("New colours", "Paints it in colours nobody planned. Press again for the next ones, undo to go back.", () => fields.ChangeLook(species.InventColours)));
            section.Add(row);
            section.Add(Note("Replaces this species. Press Duplicate first to keep it."));
            panel.Add(section);
        }

        protected static void BuildPetalColours(VisualElement panel, T species, StudioFields fields, string title)
        {
            var section = LocalTerrainUI.Section(title);
            fields.Colour(section, "Petal foot", () => species.PetalFoot, c => species.PetalFoot = c);
            fields.Colour(section, "Petal middle", () => species.PetalMid, c => species.PetalMid = c);
            fields.Colour(section, "Petal tip", () => species.PetalTip, c => species.PetalTip = c);
            fields.Look(section, "Stripe", "A line in the foot's colour down each petal.", 0f, 1f, 0f, () => species.Stripe, value => species.Stripe = value);
            fields.Colour(section, "Heart, foot", () => species.HeartDark, c => species.HeartDark = c);
            fields.Colour(section, "Heart, top", () => species.HeartLight, c => species.HeartLight = c);
            fields.Colour(section, "Glow", () => species.Glow, c => species.Glow = c);
            fields.Look(section, "Glow strength", "0 does not glow. The heart glows first. It lights nothing around it.", 0f, 4f, 0f, () => species.GlowStrength, value => species.GlowStrength = value);
            fields.Look(section, "Glow spread", "How far the glow climbs from the heart into the petals.", 0f, 1f, 0f, () => species.GlowSpread, value => species.GlowSpread = value);
            panel.Add(section);
        }

        protected static void BuildStemColours(VisualElement panel, T species, StudioFields fields, string note)
        {
            var section = LocalTerrainUI.Section("Stems");
            fields.Colour(section, "In shade", () => species.BarkDark, c => species.BarkDark = c);
            fields.Colour(section, "In light", () => species.BarkLight, c => species.BarkLight = c);
            section.Add(LocalTerrainUI.Button("Reset all colours", "Everything goes back to the starting colours of this type.", () => fields.ChangeLook(species.ResetColours)));
            section.Add(Note(note));
            panel.Add(section);
        }
    }
}
