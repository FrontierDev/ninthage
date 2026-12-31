using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Game.Editor.WorldEditorV2.UI;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.Editor.TreeStudio
{
    /// <summary>Small flowers and mushrooms that only dress the ground. The grass renderer draws them; nobody can touch or gather them.</summary>
    internal sealed class GroundKind : LibraryKind<GroundSpecies>
    {
        private const float MAX_HEIGHT = 0.5f;   // metres: above that a plant should be a herb
        private static readonly string[] FORMS = { "Patch" };
        private static readonly string[] SHAPES = { "Flower", "Mushroom", "Spike", "Ball" };                  // by GroundForm
        private static readonly string[] STANDS = { "Where grass grows", "On open soil", "On both" };        // by GroundStand
        private static readonly List<StudioStarter> STARTERS = new();

        private Material _shown;   // on the models built last

        static GroundKind()
        {
            foreach (GroundType type in Enum.GetValues(typeof(GroundType)))
                STARTERS.Add(Starter(Regex.Replace(type.ToString(), "(?<=[a-z])(?=[A-Z])", " "), type >= GroundType.Frostcup, species => species.SetType(type)));
        }

        internal override string Title => "Ground flowers and mushrooms";
        internal override string One => "ground plant";
        internal override IReadOnlyList<string> Forms => FORMS;
        internal override IReadOnlyList<StudioStarter> Starters => STARTERS;
        internal override bool HasPrefabs => false;
        internal override bool KnowsZones => false;
        internal override string Facts => "68 triangles each up close, 17 from 14 m, none past 45 m";
        protected override string PrefabFolder => null;
        protected override string Missing => GroundFloraBaker.MISSING;

        internal override int Count(ScriptableObject item, int form) => 1;

        protected override bool IsWritten(GroundSpecies species) => GroundFloraBaker.Saved;

        // They share one table, so all of them are written.
        protected override string Save(GroundSpecies species) => Write();

        // The table numbers them, so it has to be written again without the one that is gone.
        protected override void Removed()
        {
            if (GroundFloraBaker.Saved) Write();
        }

        private string Write()
        {
            var all = All;
            var problem = GroundFloraBaker.Save(all);
            if (problem == GroundFloraBaker.MISSING) return null;
            Remark = problem;
            foreach (var species in all)
            {
                species.MarkSaved();
                EditorUtility.SetDirty(species);
            }
            AssetDatabase.SaveAssets();
            return GroundFloraBaker.FOLDER;
        }

        #region Models

        internal override StudioModels BuildModels(ScriptableObject item, int form, out string problem)
        {
            var species = (GroundSpecies)item;
            _shown = GroundFloraBaker.NewMaterial(species);
            problem = _shown == null ? Missing : null;
            if (problem != null) return null;
            var models = new StudioModels();
            models.Assets.Add(_shown);
            var patch = GroundFloraBaker.Build(species, _shown);
            foreach (var filter in patch.GetComponentsInChildren<MeshFilter>()) models.Assets.Add(filter.sharedMesh);
            models.Things.Add(patch);
            return models;
        }

        internal override void Recolour(ScriptableObject item)
        {
            if (_shown != null) GroundFloraBaker.Colour(_shown, (GroundSpecies)item);
        }

        // The grass renderer shows them, in Play mode.
        internal override string ShowInScene(ScriptableObject item, SceneLayout layout, Vector3 spot) => null;

        internal override void ClearScene()
        {
        }

        #endregion

        #region Settings

        internal override void BuildSettings(VisualElement panel, ScriptableObject item, int form, StudioFields fields)
        {
            var species = (GroundSpecies)item;
            BuildInvent(panel, species, fields);
            BuildGround(panel, species, fields);
            BuildPlant(panel, species, fields);
            BuildHead(panel, species, fields);
            BuildColours(panel, species, fields);
        }

        private static void BuildInvent(VisualElement panel, GroundSpecies species, StudioFields fields)
        {
            var section = LocalTerrainUI.Section("Invent");
            var row = LocalTerrainUI.Row(true);
            row.Add(LocalTerrainUI.Button("New shape", "Grows one nobody planned. Press again for the next one, undo to go back.", () => fields.ChangeShape(species.InventShape)));
            row.Add(LocalTerrainUI.Button("New colours", "Paints it in colours nobody planned. Press again for the next ones, undo to go back.", () => fields.ChangeLook(species.InventColours)));
            section.Add(row);
            section.Add(Note("Replaces this species. Press Duplicate first to keep it."));
            panel.Add(section);
        }

        private static void BuildGround(VisualElement panel, GroundSpecies species, StudioFields fields)
        {
            var section = LocalTerrainUI.Section("In the world");
            fields.LookChoice(section, "Stands", "Open soil is forest floor, dirt, mud, sand and snow.", STANDS, () => (int)species.Recipe.Stand, value => species.Recipe.Stand = (GroundStand)value);
            AddLook(section, species, fields, "Amount", "How much of its biomes it covers.", 0f, 1f, r => r.Amount, (r, v) => r.Amount = v);
            AddLook(section, species, fields, "Patch size", "Metres, about.", 1f, 30f, r => r.PatchSize, (r, v) => r.PatchSize = v);
            AddShape(section, species, fields, "Bunching", "0 spreads them evenly through a patch, 1 draws them into tight bunches.", 0f, 1f, r => r.Cluster, (r, v) => r.Cluster = v);
            AddShape(section, species, fields, "Uneven sizes", "How far they differ in size.", 0f, 1f, r => r.Uneven, (r, v) => r.Uneven = v);
            section.Add(Note("Saved into one table, and drawn with the grass on every exported tile. There is nothing to bake, place or gather. Press Play to see them in the world."));
            panel.Add(section);
        }

        private static void BuildPlant(VisualElement panel, GroundSpecies species, StudioFields fields)
        {
            var section = LocalTerrainUI.Section("Plant");
            fields.Shape(section, "Whole plant", "Makes everything bigger or smaller in the same proportions. The number is the height of the stem in metres.", 0.02f, MAX_HEIGHT, GroundRecipe.Preset(species.Type).Height,
                () => species.Recipe.Height, value => species.Recipe.Resize(Mathf.Max(0.02f, value) / species.Recipe.Height));
            AddShape(section, species, fields, "Stem height", "Metres. In grass, stems grow until their heads stand above it.", 0.02f, MAX_HEIGHT, r => r.Height, (r, v) => r.Height = v);
            AddShape(section, species, fields, "Stem radius", "Metres.", 0.001f, 0.03f, r => r.StemRadius, (r, v) => r.StemRadius = v);
            AddShape(section, species, fields, "Lean", "How far stems bend over.", 0f, 1.2f, r => r.Lean, (r, v) => r.Lean = v);
            AddShape(section, species, fields, "Leaf length", "Metres. 0 has none.", 0f, 0.2f, r => r.LeafLength, (r, v) => r.LeafLength = v);
            AddLook(section, species, fields, "Stiff", "0 sways with every gust, 1 stands still.", 0f, 1f, r => r.Stiff, (r, v) => r.Stiff = v);
            panel.Add(section);
        }

        private static void BuildHead(VisualElement panel, GroundSpecies species, StudioFields fields)
        {
            var section = LocalTerrainUI.Section("Head");
            fields.Choice(section, "Shape", "What sits on the stem.", SHAPES, () => (int)species.Recipe.Form, value => species.Recipe.Form = (GroundForm)value);
            AddShape(section, species, fields, "Head radius", "Metres.", 0.005f, 0.12f, r => r.HeadRadius, (r, v) => r.HeadRadius = v);
            AddShape(section, species, fields, "Cup", "Flowers: below 0 swept back, 0 flat, above 1 a bell. Mushrooms: how high the cap is. Spikes: how long.", -0.5f, 2f, r => r.Cup, (r, v) => r.Cup = v);
            AddShape(section, species, fields, "Nod", "0 looks up at the sky, 1 hangs its head.", 0f, 1f, r => r.Nod, (r, v) => r.Nod = v);
            AddShape(section, species, fields, "Petals", "Or florets round a spike or ball.", 3f, 16f, r => r.Petals, (r, v) => r.Petals = Mathf.RoundToInt(v));
            AddShape(section, species, fields, "Rings", "Rings of petals behind each other.", 1f, 2f, r => r.Rings, (r, v) => r.Rings = Mathf.RoundToInt(v));
            AddShape(section, species, fields, "Pointed", "0 has round petals, 1 has sharp ones.", 0f, 1f, r => r.Point, (r, v) => r.Point = v);
            AddShape(section, species, fields, "Heart size", "Against the head.", 0f, 0.6f, r => r.Heart, (r, v) => r.Heart = v);
            AddShape(section, species, fields, "Stripe", "A line in the first colour down each petal.", 0f, 1f, r => r.Stripe, (r, v) => r.Stripe = v);
            AddShape(section, species, fields, "Spots", "On a mushroom, in the colour of the heart.", 0f, 1f, r => r.Spots, (r, v) => r.Spots = v);
            panel.Add(section);
        }

        private static void BuildColours(VisualElement panel, GroundSpecies species, StudioFields fields)
        {
            var section = LocalTerrainUI.Section("Colours");
            fields.Colour(section, "Head, middle", () => species.Colours.Foot, c => species.Colours.Foot = c);
            fields.Colour(section, "Head", () => species.Colours.Middle, c => species.Colours.Middle = c);
            fields.Colour(section, "Head, rim", () => species.Colours.Rim, c => species.Colours.Rim = c);
            fields.Colour(section, "Heart or spots", () => species.Colours.Heart, c => species.Colours.Heart = c);
            fields.Colour(section, "Stem", () => species.Colours.Stem, c => species.Colours.Stem = c);
            fields.Colour(section, "Leaves or gills", () => species.Colours.Under, c => species.Colours.Under = c);
            section.Add(LocalTerrainUI.Button("Reset all colours", "Everything goes back to the starting colours of this type.", () => fields.ChangeLook(species.ResetColours)));
            panel.Add(section);
        }

        // Their reset goes back to the type the species started from.
        private static void AddShape(VisualElement section, GroundSpecies species, StudioFields fields, string label, string tooltip, float from, float to, Func<GroundRecipe, float> get, Action<GroundRecipe, float> set) =>
            fields.Shape(section, label, tooltip, from, to, get(GroundRecipe.Preset(species.Type)), () => get(species.Recipe), value => set(species.Recipe, value));

        private static void AddLook(VisualElement section, GroundSpecies species, StudioFields fields, string label, string tooltip, float from, float to, Func<GroundRecipe, float> get, Action<GroundRecipe, float> set) =>
            fields.Look(section, label, tooltip, from, to, get(GroundRecipe.Preset(species.Type)), () => get(species.Recipe), value => set(species.Recipe, value));

        #endregion
    }
}
