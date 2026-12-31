using System;
using System.Collections.Generic;
using Game.Editor.WorldEditorV2.UI;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.Editor.TreeStudio
{
    /// <summary>Herbs beside, on and under water, for players to gather: known ones, and ones that exist nowhere. Each model is a patch of several stems.</summary>
    internal sealed class WaterKind : BloomKind<WaterSpecies>
    {
        private const float MAX_HEIGHT = 6f, MAX_DEPTH = 15f;   // metres
        private static readonly string[] FORMS = { "Patches" };
        private static readonly string[] HABITS = { "On the bank", "At the water's edge", "In the water, top out", "Floating", "Under water" };   // by WaterHabit
        private static readonly string[] FLOWS = { "Still", "Slow", "Fast" };   // by WaterFlow
        private static readonly string[] TURNS = { "Any way", "Along the current" };
        private static readonly string[] SHAPES = { "Blades", "Stalks with leaves", "Round pads", "Soft weed", "Branching coral", "Tubes" };   // by WaterForm
        private static readonly string[] TOPS = { "Nothing", "Plume", "Club", "Flower", "Bulb" };   // by WaterTop

        private static readonly List<StudioStarter> STARTERS = new();

        private readonly WaterPreview _scene = new();

        static WaterKind()
        {
            foreach (WaterType type in Enum.GetValues(typeof(WaterType)))
                STARTERS.Add(Starter(type.ToString(), type >= WaterType.Lampreed, species => species.SetType(type)));
        }

        internal override string Title => "Water herbs";
        internal override string One => "water herb";
        internal override IReadOnlyList<string> Forms => FORMS;
        protected override string PrefabFolder => TreeBaker.WATER_FOLDER;
        protected override PlantScene Scene => _scene;

        internal override IReadOnlyList<StudioStarter> Starters => STARTERS;

        protected override GameObject Build(WaterSpecies species, int form, int index, TreeBaker.Materials materials) =>
            TreeBaker.Build(species, index, $"{species.name} {index + 1}", materials);

        protected override string Save(WaterSpecies species) => TreeBaker.Save(species);

        internal override string ShowInScene(ScriptableObject item, SceneLayout layout, Vector3 spot) => _scene.Show((WaterSpecies)item, Neighbours((WaterSpecies)item), layout, spot);

        internal override void BuildSettings(VisualElement panel, ScriptableObject item, int form, StudioFields fields)
        {
            var species = (WaterSpecies)item;
            BuildWater(panel, species, fields);
            BuildInvent(panel, species, fields);
            BuildPatch(panel, species, fields);
            BuildParts(panel, species, fields);
            BuildTops(panel, species, fields);
            BuildVariety(panel, species, fields, "Patches", "How many different patches this species has. Each one costs memory; turn and size add more variety for free.", "How far the patches differ in size, height and number of stems.");
            BuildLeaves(panel, species, fields);
            BuildStemColours(panel, species, fields, "Water plants have no colliders: players pass through them.");
            BuildPetalColours(panel, species, fields, "Flowers, plumes, corals, tubes and glow");
        }

        // Where the bake may put it. Only the first changes the models.
        private static void BuildWater(VisualElement panel, WaterSpecies species, StudioFields fields)
        {
            var section = LocalTerrainUI.Section("Water");
            var usual = WaterSpecies.Usual(species.Type);
            fields.Choice(section, "Lives", "Where the bake puts it. Another choice also sets the depths that are usual there. Only round pads float.", HABITS, () => (int)species.Habit, value => species.SetHabit((WaterHabit)value));
            fields.Look(section, "Least depth", "Metres of water. Not used on the bank.", 0f, MAX_DEPTH, usual.Least, () => species.LeastDepth, value => species.SetDepths(value, species.MostDepth));
            fields.Look(section, "Most depth", "Metres of water. Not used on the bank.", 0f, MAX_DEPTH, usual.Most, () => species.MostDepth, value => species.SetDepths(species.LeastDepth, value));
            fields.LookChoice(section, "Fastest water", "It stays out of water that runs faster than this.", FLOWS, () => (int)species.MostFlow, value => species.MostFlow = (WaterFlow)value);
            fields.LookChoice(section, "Turned", "Along the current for weed that a stream combs out.", TURNS, () => species.Trails ? 1 : 0, value => species.Trails = value == 1);
            section.Add(Note("Depths, speed and turning count when a tile is baked. The view shows floating plants with the ground as the surface."));
            panel.Add(section);
        }

        private static void BuildPatch(VisualElement panel, WaterSpecies species, StudioFields fields)
        {
            var section = LocalTerrainUI.Section("Patch");
            AddSlider(section, species, fields, "Whole patch", "Makes everything bigger or smaller in the same proportions. The number is the radius in metres; the player is 2 m tall.", 0.1f, 5f, r => r.Spread, (r, v) => r.Resize(v / Mathf.Max(0.01f, r.Spread)));
            AddSlider(section, species, fields, "Height", "Metres above the foot, or above the surface when it floats. Stretches the stems only.", 0.01f, MAX_HEIGHT, r => r.Height, (r, v) => r.Height = v);
            AddSlider(section, species, fields, "Stems", "How many stems, pads or tubes a patch has. Bulkier shapes stop sooner: soft weed at 40, corals at 12.", 1f, 80f, r => r.Stems, (r, v) => r.Stems = Mathf.RoundToInt(v));
            AddSlider(section, species, fields, "Spread", "Metres, the radius of the patch the stems stand in.", 0.05f, 5f, r => r.Spread, (r, v) => r.Spread = v);
            AddSlider(section, species, fields, "Stem radius", "Metres.", 0.002f, 0.1f, r => r.StemRadius, (r, v) => r.StemRadius = v);
            AddSlider(section, species, fields, "Lean", "How far the stems fall outward.", 0f, 1f, r => r.Lean, (r, v) => r.Lean = v);
            AddSlider(section, species, fields, "Droop", "0 is stiff, 1 has the ends hanging over.", 0f, 1f, r => r.Droop, (r, v) => r.Droop = v);
            AddSlider(section, species, fields, "Winding", "0 is straight, 1 winds from side to side.", 0f, 1f, r => r.Wave, (r, v) => r.Wave = v);
            AddSlider(section, species, fields, "Combed out", "0 stands up, 1 lies along the current. Choose Turned, Along the current with it.", 0f, 1f, r => r.Stream, (r, v) => r.Stream = v);
            AddSlider(section, species, fields, "Stalks below", "Metres that the stalks of floating pads go down. The rest is lost in the water.", 0f, 4f, r => r.Hang, (r, v) => r.Hang = species.Habit == WaterHabit.Floating ? Mathf.Max(0.1f, v) : 0f);
            panel.Add(section);
        }

        private static void BuildParts(VisualElement panel, WaterSpecies species, StudioFields fields)
        {
            var section = LocalTerrainUI.Section("Stems and leaves");
            fields.Choice(section, "Shape", "What a stem is.", SHAPES, () => (int)species.Recipe.Form, value => species.Recipe.Form = species.Habit == WaterHabit.Floating ? WaterForm.Pads : (WaterForm)value);
            AddSlider(section, species, fields, "Leaves", "On each stem: leaves, rings of leaves, or forks of a coral.", 1f, 20f, r => r.LeafCount, (r, v) => r.LeafCount = Mathf.RoundToInt(v));
            AddSlider(section, species, fields, "Leaf length", "Metres. The radius of a pad.", 0.02f, 2f, r => r.LeafLength, (r, v) => r.LeafLength = v);
            AddSlider(section, species, fields, "Leaf width", "Metres. The radius of a tube.", 0.005f, 0.4f, r => r.LeafWidth, (r, v) => r.LeafWidth = v);
            AddSlider(section, species, fields, "Cupped", "Below 0 pads hang down like umbrellas, above 0 they stand up like cups. Tubes flare.", -1f, 1f, r => r.Cup, (r, v) => r.Cup = v);
            panel.Add(section);
        }

        private static void BuildTops(VisualElement panel, WaterSpecies species, StudioFields fields)
        {
            var section = LocalTerrainUI.Section("At the end of a stem");
            fields.Choice(section, "Carries", "What sits there. Bulbs glow with the heart's glow.", TOPS, () => (int)species.Recipe.Top, value => species.Recipe.Top = (WaterTop)value);
            AddSlider(section, species, fields, "Share", "Of the stems that carry one.", 0f, 1f, r => r.TopShare, (r, v) => r.TopShare = v);
            AddSlider(section, species, fields, "Size", "Metres.", 0.01f, 1f, r => r.TopSize, (r, v) => r.TopSize = v);
            AddSlider(section, species, fields, "Rise", "Metres that a flower among pads stands above them.", 0f, 1f, r => r.TopRise, (r, v) => r.TopRise = v);
            AddSlider(section, species, fields, "Petals", "Of a flower, in one ring.", 2f, 16f, r => r.Head.Petals, (r, v) => r.Head.Petals = Mathf.RoundToInt(v));
            AddSlider(section, species, fields, "Rings", "Rings of petals inside each other.", 1f, 4f, r => r.Head.Layers, (r, v) => r.Head.Layers = Mathf.RoundToInt(v));
            AddSlider(section, species, fields, "Open", "0 is a closed bud, 1 is flat, more is swept back.", 0f, 1.5f, r => r.Head.Open, (r, v) => r.Head.Open = v);
            AddSlider(section, species, fields, "Pointed", "0 has round petals, 1 has sharp ones.", 0f, 1f, r => r.Head.Point, (r, v) => r.Head.Point = v);
            panel.Add(section);
        }

        // Its reset goes back to the type the species started from.
        private static void AddSlider(VisualElement section, WaterSpecies species, StudioFields fields, string label, string tooltip, float from, float to, Func<WaterRecipe, float> get, Action<WaterRecipe, float> set) =>
            fields.Shape(section, label, tooltip, from, to, get(WaterRecipe.Preset(species.Type, 0)), () => get(species.Recipe), value => set(species.Recipe, value));
    }
}
