using System;
using Game.Editor.WorldEditorV2.UI;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.Editor.TreeStudio
{
    /// <summary>The settings that only invented trees and bushes have. Resets go back to the type the species started from.</summary>
    internal static class WildSettings
    {
        private static readonly string[] CROWNS = { "Clouds of leaves", "Flat plates of leaves", "Plumes", "Hanging veils", "Mushroom caps", "Crystals" };   // by WildCrown
        private static readonly string[] LEAVES = { "Round leaves", "Long blades" };                                                                       // by WildLeaf

        internal static void BuildInvent(VisualElement panel, PlantSpecies species, StudioFields fields)
        {
            var section = LocalTerrainUI.Section("Invent");
            var row = LocalTerrainUI.Row(true);
            row.Add(LocalTerrainUI.Button("New shape", "Grows a plant nobody planned. Press again for the next one, undo to go back.", () => fields.ChangeShape(species.InventShape)));
            row.Add(LocalTerrainUI.Button("New colours", "Paints it in colours nobody planned. Press again for the next ones, undo to go back.", () => fields.ChangeLook(species.InventColours)));
            section.Add(row);
            var note = LocalTerrainUI.Muted("Replaces this species. Press Duplicate first to keep it.");
            note.style.marginTop = 4f;
            section.Add(note);
            panel.Add(section);
        }

        internal static void BuildTrunk(VisualElement panel, TreeSpecies species, StudioFields fields)
        {
            var section = LocalTerrainUI.Section("Trunk");
            var normal = species.NormalShape;
            void Slider(string label, string tooltip, float from, float to, Func<WildShape, float> get, Action<WildShape, float> set) => Add(section, species, fields, normal, label, tooltip, from, to, get, set);
            Slider("Trunks", "How many grow from one foot.", 1f, 4f, s => s.Trunks, (s, v) => s.Trunks = Whole(v));
            Slider("Apart", "How far several trunks lean away from each other. 0 winds them round each other.", 0f, 1f, s => s.Spread, (s, v) => s.Spread = v);
            Slider("Winding", "How wide the trunk winds. 0 is straight.", 0f, 1f, s => s.Coil, (s, v) => s.Coil = v);
            Slider("Turns", "How often it winds on its way up.", 0f, 4f, s => s.Turns, (s, v) => s.Turns = v);
            Slider("Lean", "How far the top hangs over to one side.", 0f, 1f, s => s.Lean, (s, v) => s.Lean = v);
            Slider("Belly", "Swells the trunk like a bottle.", 0f, 1.5f, s => s.Swell, (s, v) => s.Swell = v);
            Slider("Top", "Thickness of the trunk at its top, against its foot.", 0.1f, 1f, s => s.Taper, (s, v) => s.Taper = v);
            panel.Add(section);
        }

        internal static void BuildLimbs(VisualElement panel, TreeSpecies species, StudioFields fields)
        {
            var section = LocalTerrainUI.Section("Limbs");
            var normal = species.NormalShape;
            void Slider(string label, string tooltip, float from, float to, Func<WildShape, float> get, Action<WildShape, float> set) => Add(section, species, fields, normal, label, tooltip, from, to, get, set);
            Slider("Limbs", "How many leave the trunk.", 1f, 20f, s => s.Limbs, (s, v) => s.Limbs = Whole(v));
            Slider("Gather", "0 spreads the limbs over the whole crown, 1 starts all of them at the top.", 0f, 1f, s => s.Gather, (s, v) => s.Gather = v);
            Slider("Outline", "Below 0 the longest limbs are at the bottom, above 0 at the top.", -1f, 1f, s => s.Outline, (s, v) => s.Outline = v);
            AddBend(section, species, fields, normal);
            Slider("Forks", "How many times each limb divides.", 0f, 2f, s => s.Forks, (s, v) => s.Forks = Whole(v));
            panel.Add(section);
        }

        internal static void BuildStems(VisualElement panel, BushSpecies species, StudioFields fields)
        {
            var section = LocalTerrainUI.Section("Stems");
            var normal = species.NormalShape;
            AddBend(section, species, fields, normal);
            Add(section, species, fields, normal, "Winding", "How far the stems wind from side to side. 0 is straight.", 0f, 1f, s => s.Coil, (s, v) => s.Coil = v);
            Add(section, species, fields, normal, "Turns", "How often they wind on their way.", 0f, 4f, s => s.Turns, (s, v) => s.Turns = v);
            panel.Add(section);
        }

        internal static void BuildCrown(VisualElement panel, PlantSpecies species, WildShape normal, StudioFields fields)
        {
            var section = LocalTerrainUI.Section("What grows on it");
            void Slider(string label, string tooltip, float from, float to, Func<WildShape, float> get, Action<WildShape, float> set) => Add(section, species, fields, normal, label, tooltip, from, to, get, set);
            fields.Choice(section, "At the ends", "What grows at the ends of the limbs.", CROWNS, () => (int)species.Invented.Shape.Crown, value => species.Invented.Shape.Crown = (WildCrown)value);
            fields.Choice(section, "Leaves", "For clouds and plates.", LEAVES, () => (int)species.Invented.Shape.Leaf, value => species.Invented.Shape.Leaf = (WildLeaf)value);
            Slider("Tallness", "Height of clouds, plates and caps against their width.", 0.1f, 1.5f, s => s.Flatten, (s, v) => s.Flatten = v);
            Slider("Veil length", "How far veils hang down, as a share of the whole height.", 0.05f, 0.6f, s => s.Drop, (s, v) => s.Drop = v);
            Slider("Fruit", "How many glowing drops hang under it.", 0f, 40f, s => s.Pods, (s, v) => s.Pods = Whole(v));
            Slider("Fruit size", "Metres, the radius of one.", 0.03f, 1f, s => s.PodSize, (s, v) => s.PodSize = v);
            panel.Add(section);
        }

        internal static void BuildGlow(VisualElement panel, PlantSpecies species, StudioFields fields)
        {
            var section = LocalTerrainUI.Section("Glow");
            var normal = WildPresets.Colours(species.Invented.Type);
            fields.Colour(section, "Glow", () => species.Invented.Glow, c => species.Invented.Glow = c);
            fields.Look(section, "On the crown", "How strongly fruit, crystals and the undersides of caps glow. Leaves don't. It lights nothing around it.", 0f, 4f, normal.GlowStrength, () => species.Invented.GlowStrength, value => species.Invented.GlowStrength = value);
            fields.Look(section, "In the bark", "How strongly the cracks in the bark glow. Dead wood has gone out.", 0f, 4f, normal.BarkGlow, () => species.Invented.BarkGlow, value => species.Invented.BarkGlow = value);
            panel.Add(section);
        }

        private static void AddBend(VisualElement section, PlantSpecies species, StudioFields fields, WildShape normal)
        {
            Add(section, species, fields, normal, "Rise", "Below 0 they start downward, at 0 level, above 0 more and more steeply.", -0.5f, 2f, s => s.Rise, (s, v) => s.Rise = v);
            Add(section, species, fields, normal, "Curl", "Above 0 they bend up on their way, below 0 down. Near the ends of the slider they roll up.", -2.8f, 2.8f, s => s.Curl, (s, v) => s.Curl = v);
        }

        private static void Add(VisualElement section, PlantSpecies species, StudioFields fields, WildShape normal, string label, string tooltip, float from, float to, Func<WildShape, float> get, Action<WildShape, float> set) =>
            fields.Shape(section, label, tooltip, from, to, get(normal), () => get(species.Invented.Shape), value => set(species.Invented.Shape, value));

        private static int Whole(float value) => Mathf.RoundToInt(value);
    }
}
