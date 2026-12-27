using System;
using System.Collections.Generic;
using Game.Editor.WorldEditorV2.UI;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.Editor.TreeStudio
{
    /// <summary>Bushes: they fill the ground between trees, and hide what is behind them where trees have only trunks.</summary>
    internal sealed class BushKind : PlantKind<BushSpecies>
    {
        private const float MAX_HEIGHT = 8f;   // metres
        private static readonly string[] FORMS = { "Bushes" };

        private static readonly List<StudioStarter> STARTERS = new();

        private readonly BushPreview _scene = new();

        static BushKind()
        {
            foreach (BushArchetype type in Enum.GetValues(typeof(BushArchetype)))
                if (type != BushArchetype.Invented) STARTERS.Add(Starter(type.ToString(), false, species => species.SetType(type)));
            foreach (WildType type in Enum.GetValues(typeof(WildType)))
                if (WildPresets.IsBush(type)) STARTERS.Add(Starter(type.ToString(), true, species => species.SetType(type)));
        }

        internal override string Title => "Bushes";
        internal override string One => "bush";
        internal override IReadOnlyList<string> Forms => FORMS;
        protected override string PrefabFolder => TreeBaker.BUSH_FOLDER;
        protected override PlantScene Scene => _scene;

        internal override IReadOnlyList<StudioStarter> Starters => STARTERS;

        protected override GameObject Build(BushSpecies species, int form, int index, TreeBaker.Materials materials) =>
            TreeBaker.Build(species.Bush(index), $"{species.name} {index + 1}", materials);

        protected override string Save(BushSpecies species) => TreeBaker.Save(species);

        internal override string ShowInScene(ScriptableObject item, SceneLayout layout, Vector3 spot) => _scene.Show((BushSpecies)item, Neighbours((BushSpecies)item), layout, spot);

        internal override void BuildSettings(VisualElement panel, ScriptableObject item, int form, StudioFields fields)
        {
            var species = (BushSpecies)item;
            if (species.Invented != null) WildSettings.BuildInvent(panel, species, fields);
            BuildShape(panel, species, fields);
            if (species.Invented != null)
            {
                WildSettings.BuildStems(panel, species, fields);
                WildSettings.BuildCrown(panel, species, species.NormalShape, fields);
            }
            BuildVariety(panel, species, fields, "Bushes", "How many different bushes this species has. Each one costs memory; turn and size add more variety for free.", "How far the bushes differ in height, spread and outline.");
            if (species.Invented != null) WildSettings.BuildGlow(panel, species, fields);
            BuildLeaves(panel, species, fields);
            BuildBark(panel, species, fields);
        }

        private static void BuildShape(VisualElement panel, BushSpecies species, StudioFields fields)
        {
            var section = LocalTerrainUI.Section("Shape");
            var normal = species.Normal;
            fields.Shape(section, "Whole bush", "Makes the whole bush bigger or smaller in the same proportions. The number is its height in metres; the player is 2 m tall.", 0.3f, MAX_HEIGHT, normal.Height,
                () => species.Recipe.Height, value => species.Recipe.Resize(Mathf.Max(0.3f, value) / species.Recipe.Height));
            void Slider(string label, string tooltip, float from, float to, Func<BushRecipe, float> get, Action<BushRecipe, float> set) =>
                fields.Shape(section, label, tooltip, from, to, get(normal), () => get(species.Recipe), value => set(species.Recipe, value));
            Slider("Height", "Metres. Stretches the bush without widening it.", 0.3f, MAX_HEIGHT, r => r.Height, (r, v) => r.Height = v);
            Slider("Radius", "Metres from the middle to the widest part.", 0.3f, 6f, r => r.Radius, (r, v) => r.Radius = v);
            Slider("Open foot", "Share of the height below the leaves, where the stems show. 0 has leaves down to the ground.", 0f, 0.6f, r => r.Openness, (r, v) => r.Openness = v);
            if (species.Invented == null) Slider("Ragged", "How far the outline strays from an even dome.", 0f, 1f, r => r.Ragged, (r, v) => r.Ragged = v);
            Slider("Clump size", "Metres, the radius of one mass of leaves, or of whatever else grows on it.", 0.15f, 1.5f, r => r.ClumpSize, (r, v) => r.ClumpSize = v);
            Slider("Density", "How many masses of leaves there are. On invented bushes, how many leaves, plumes or crystals grow.", 0.5f, 1.5f, r => r.Density, (r, v) => r.Density = v);
            Slider("Stems", "How many stems leave the ground.", 1f, 14f, r => r.StemCount, (r, v) => r.StemCount = Mathf.RoundToInt(v));
            Slider("Stem radius", "Metres, at the ground.", 0.01f, 0.2f, r => r.StemRadius, (r, v) => r.StemRadius = v);
            section.Add(Note("Bushes have no colliders: players walk through them."));
            panel.Add(section);
        }
    }
}
