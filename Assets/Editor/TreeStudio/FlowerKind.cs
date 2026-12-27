using System;
using System.Collections.Generic;
using Game.Editor.WorldEditorV2.UI;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.Editor.TreeStudio
{
    /// <summary>Flowers: known ones, and ones that exist nowhere. Each model is a patch of several stems.</summary>
    internal sealed class FlowerKind : PlantKind<FlowerSpecies>
    {
        private const float MAX_HEIGHT = 4f;   // metres
        private static readonly string[] FORMS = { "Patches" };
        private static readonly string[] GROWTHS = { "One on each stem", "Up the stem", "On rays from the top" };   // by FlowerGrowth
        private static readonly string[] LEAVES = { "None", "Blades", "Flat on the ground", "Up the stem", "Rolled up" };   // by FlowerLeaves

        private static readonly List<StudioStarter> STARTERS = new();

        private readonly FlowerPreview _scene = new();

        static FlowerKind()
        {
            foreach (FlowerType type in Enum.GetValues(typeof(FlowerType)))
                STARTERS.Add(Starter(type.ToString(), type >= FlowerType.Lantern, species => species.SetType(type)));
        }

        internal override string Title => "Flowers";
        internal override string One => "flower";
        internal override IReadOnlyList<string> Forms => FORMS;
        protected override string PrefabFolder => TreeBaker.FLOWER_FOLDER;
        protected override PlantScene Scene => _scene;

        internal override IReadOnlyList<StudioStarter> Starters => STARTERS;

        protected override GameObject Build(FlowerSpecies species, int form, int index, TreeBaker.Materials materials) =>
            TreeBaker.Build(species.Patch(index), $"{species.name} {index + 1}", materials);

        protected override string Save(FlowerSpecies species) => TreeBaker.Save(species);

        internal override string ShowInScene(ScriptableObject item, SceneLayout layout, Vector3 spot) => _scene.Show((FlowerSpecies)item, Neighbours((FlowerSpecies)item), layout, spot);

        internal override void BuildSettings(VisualElement panel, ScriptableObject item, int form, StudioFields fields)
        {
            var species = (FlowerSpecies)item;
            BuildInvent(panel, species, fields);
            BuildPatch(panel, species, fields);
            BuildHeads(panel, species, fields);
            BuildFoliage(panel, species, fields);
            BuildVariety(panel, species, fields, "Patches", "How many different patches this species has. Each one costs memory; turn and size add more variety for free.", "How far the patches differ in size, height and number of stems.");
            BuildPetalColours(panel, species, fields);
            BuildLeaves(panel, species, fields);
            BuildStemColours(panel, species, fields);
        }

        private static void BuildInvent(VisualElement panel, FlowerSpecies species, StudioFields fields)
        {
            var section = LocalTerrainUI.Section("Invent");
            var row = LocalTerrainUI.Row(true);
            row.Add(LocalTerrainUI.Button("New shape", "Grows a flower nobody planned. Press again for the next one, undo to go back.", () => fields.ChangeShape(species.InventShape)));
            row.Add(LocalTerrainUI.Button("New colours", "Paints it in colours nobody planned. Press again for the next ones, undo to go back.", () => fields.ChangeLook(species.InventColours)));
            section.Add(row);
            section.Add(Note("Replaces this species. Press Duplicate first to keep it."));
            panel.Add(section);
        }

        private static void BuildPatch(VisualElement panel, FlowerSpecies species, StudioFields fields)
        {
            var section = LocalTerrainUI.Section("Patch");
            var normal = FlowerRecipe.Preset(species.Type, 0);
            fields.Shape(section, "Whole patch", "Makes everything bigger or smaller in the same proportions. The number is the height in metres; the grass is 0.2 to 0.3 m tall, the player 2 m.", 0.1f, MAX_HEIGHT, normal.Height,
                () => species.Recipe.Height, value => species.Recipe.Resize(Mathf.Max(0.1f, value) / species.Recipe.Height));
            AddSlider(section, species, fields, "Height", "Metres. Stretches the stems only.", 0.1f, MAX_HEIGHT, r => r.Height, (r, v) => r.Height = v);
            AddSlider(section, species, fields, "Stems", "How many stems a patch has.", 1f, 20f, r => r.Stems, (r, v) => r.Stems = Mathf.RoundToInt(v));
            AddSlider(section, species, fields, "Spread", "Metres, the radius of the patch the stems stand in.", 0f, 2f, r => r.Spread, (r, v) => r.Spread = v);
            AddSlider(section, species, fields, "Stem radius", "Metres.", 0.002f, 0.08f, r => r.StemRadius, (r, v) => r.StemRadius = v);
            AddSlider(section, species, fields, "Lean", "How far the stems fall outward.", 0f, 1f, r => r.Lean, (r, v) => r.Lean = v);
            AddSlider(section, species, fields, "Nod", "0 looks up at the sky, 1 hangs its head.", 0f, 1f, r => r.Nod, (r, v) => r.Nod = v);
            AddSlider(section, species, fields, "Coil", "Winds the stems like springs.", 0f, 1f, r => r.Coil, (r, v) => r.Coil = v);
            panel.Add(section);
        }

        private static void BuildHeads(VisualElement panel, FlowerSpecies species, StudioFields fields)
        {
            var section = LocalTerrainUI.Section("Heads");
            fields.Choice(section, "Heads sit", "How the heads sit on a stem.", GROWTHS, () => (int)species.Recipe.Growth, value => species.Recipe.Growth = (FlowerGrowth)value);
            AddSlider(section, species, fields, "Heads", "How many on each stem, unless there is only one.", 2f, 40f, r => r.Heads, (r, v) => r.Heads = Mathf.RoundToInt(v));
            AddSlider(section, species, fields, "Petal length", "Metres.", 0.01f, 1f, r => r.HeadSize, (r, v) => r.HeadSize = v);
            AddSlider(section, species, fields, "Petal width", "Against the length.", 0.05f, 1.3f, r => r.PetalWidth, (r, v) => r.PetalWidth = v);
            AddSlider(section, species, fields, "Petals", "In one ring.", 2f, 16f, r => r.Petals, (r, v) => r.Petals = Mathf.RoundToInt(v));
            AddSlider(section, species, fields, "Rings", "Rings of petals inside each other.", 1f, 4f, r => r.Layers, (r, v) => r.Layers = Mathf.RoundToInt(v));
            AddSlider(section, species, fields, "Open", "0 is a closed bud, 1 is flat, more is swept back.", 0f, 1.5f, r => r.Open, (r, v) => r.Open = v);
            AddSlider(section, species, fields, "Curl", "Below 0 the tips close over the heart, above 0 they roll outward.", -1f, 1f, r => r.Curl, (r, v) => r.Curl = v);
            AddSlider(section, species, fields, "Pointed", "0 has round petals, 1 has sharp ones.", 0f, 1f, r => r.Point, (r, v) => r.Point = v);
            AddSlider(section, species, fields, "Twist", "Winds the petals round the heart.", 0f, 1.5f, r => r.Twist, (r, v) => r.Twist = v);
            AddSlider(section, species, fields, "Crease", "Folds each petal down its middle. High values look like crystal.", 0f, 1f, r => r.Fold, (r, v) => r.Fold = v);
            AddSlider(section, species, fields, "Heart size", "Against the petal length.", 0f, 1f, r => r.HeartSize, (r, v) => r.HeartSize = v);
            AddSlider(section, species, fields, "Heart height", "0 is flat, 1 is a ball, more is a cone.", 0f, 3f, r => r.HeartHeight, (r, v) => r.HeartHeight = v);
            AddSlider(section, species, fields, "Threads", "Fine threads out of the heart.", 0f, 14f, r => r.Threads, (r, v) => r.Threads = Mathf.RoundToInt(v));
            AddSlider(section, species, fields, "Thread length", "Against the petal length.", 0.2f, 3f, r => r.ThreadLength, (r, v) => r.ThreadLength = v);
            panel.Add(section);
        }

        private static void BuildFoliage(VisualElement panel, FlowerSpecies species, StudioFields fields)
        {
            var section = LocalTerrainUI.Section("Leaf shape");
            fields.Choice(section, "Leaves grow", "Where the leaves grow, and how.", LEAVES, () => (int)species.Recipe.Leaves, value => species.Recipe.Leaves = (FlowerLeaves)value);
            AddSlider(section, species, fields, "Leaves", "On each stem.", 1f, 12f, r => r.LeafCount, (r, v) => r.LeafCount = Mathf.RoundToInt(v));
            AddSlider(section, species, fields, "Leaf length", "Metres.", 0.02f, 2f, r => r.LeafLength, (r, v) => r.LeafLength = v);
            AddSlider(section, species, fields, "Leaf width", "Against the length.", 0.03f, 0.8f, r => r.LeafWidth, (r, v) => r.LeafWidth = v);
            panel.Add(section);
        }

        private static void BuildPetalColours(VisualElement panel, FlowerSpecies species, StudioFields fields)
        {
            var section = LocalTerrainUI.Section("Petals and glow");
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

        private static void BuildStemColours(VisualElement panel, FlowerSpecies species, StudioFields fields)
        {
            var section = LocalTerrainUI.Section("Stems");
            fields.Colour(section, "In shade", () => species.BarkDark, c => species.BarkDark = c);
            fields.Colour(section, "In light", () => species.BarkLight, c => species.BarkLight = c);
            section.Add(LocalTerrainUI.Button("Reset all colours", "Everything goes back to the starting colours of this type.", () => fields.ChangeLook(species.ResetColours)));
            section.Add(Note("Flowers have no colliders: players walk through them."));
            panel.Add(section);
        }

        // Its reset goes back to the type the species started from.
        private static void AddSlider(VisualElement section, FlowerSpecies species, StudioFields fields, string label, string tooltip, float from, float to, Func<FlowerRecipe, float> get, Action<FlowerRecipe, float> set) =>
            fields.Shape(section, label, tooltip, from, to, get(FlowerRecipe.Preset(species.Type, 0)), () => get(species.Recipe), value => set(species.Recipe, value));
    }
}
