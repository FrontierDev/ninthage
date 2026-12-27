using System;
using System.Collections.Generic;
using Game.Editor.WorldEditorV2.UI;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.Editor.TreeStudio
{
    /// <summary>Trees: grown ones, saplings, dead ones and fallen ones, all from the settings of one species.</summary>
    internal sealed class TreeKind : PlantKind<TreeSpecies>
    {
        private const float MAX_HEIGHT = 60f;   // metres
        private const int MOST_OTHERS = 6;
        private static readonly string[] FORMS = { "Grown", "Saplings", "Dead", "Fallen" };   // by TreeForm

        private static readonly List<StudioStarter> STARTERS = new()
        {
            Starter("Broadleaf", false, species => species.SetType(TreeArchetype.RoundBroadleaf)),
            Starter("Fir", false, species => species.SetType(TreeArchetype.TieredFir)),
            Starter("Pine", false, species => species.SetType(TreeArchetype.TallPine))
        };

        private readonly TreePreview _scene = new();

        static TreeKind()
        {
            foreach (WildType type in Enum.GetValues(typeof(WildType)))
                if (!WildPresets.IsBush(type)) STARTERS.Add(Starter(type.ToString(), true, species => species.SetType(type)));
        }

        internal override string Title => "Trees";
        internal override string One => "tree";
        internal override IReadOnlyList<string> Forms => FORMS;
        protected override string PrefabFolder => TreeBaker.FOLDER;
        protected override PlantScene Scene => _scene;

        internal override IReadOnlyList<StudioStarter> Starters => STARTERS;

        internal override int Count(ScriptableObject item, int form) => ((TreeSpecies)item).Count((TreeForm)form);

        protected override bool Upgrade(TreeSpecies species) => species.Upgrade();

        protected override GameObject Build(TreeSpecies species, int form, int index, TreeBaker.Materials materials) =>
            TreeBaker.Build(species.Tree((TreeForm)form, index), $"{species.name} {FORMS[form]} {index + 1}", materials);

        protected override string Save(TreeSpecies species) => TreeBaker.Save(species);

        internal override string ShowInScene(ScriptableObject item, SceneLayout layout, Vector3 spot) => _scene.Show((TreeSpecies)item, Neighbours((TreeSpecies)item), layout, spot);

        #region Settings

        internal override void BuildSettings(VisualElement panel, ScriptableObject item, int form, StudioFields fields)
        {
            var species = (TreeSpecies)item;
            switch ((TreeForm)form)
            {
                case TreeForm.Sapling:
                    BuildSaplings(panel, species, fields);
                    break;
                case TreeForm.Dead:
                    BuildDead(panel, species, fields);
                    break;
                case TreeForm.Fallen:
                    BuildFallen(panel, species, fields);
                    break;
                default:
                    if (species.Invented != null) WildSettings.BuildInvent(panel, species, fields);
                    BuildShape(panel, species, fields);
                    if (species.Invented != null)
                    {
                        WildSettings.BuildTrunk(panel, species, fields);
                        WildSettings.BuildLimbs(panel, species, fields);
                        WildSettings.BuildCrown(panel, species, species.NormalShape, fields);
                    }
                    BuildVariety(panel, species, fields, "Trees", "How many different grown trees this species has. Each one costs memory; turn and size add more variety for free.", "How far the trees differ in height, spread and bare trunk. Saplings, dead and fallen trees follow it.");
                    if (species.Invented != null) WildSettings.BuildGlow(panel, species, fields);
                    BuildLeaves(panel, species, fields);
                    BuildBark(panel, species, fields);
                    break;
            }
        }

        private static void BuildShape(VisualElement panel, TreeSpecies species, StudioFields fields)
        {
            var section = LocalTerrainUI.Section("Shape");
            var type = species.Recipe.Archetype;
            var normal = species.Normal;
            fields.Shape(section, "Whole tree", "Makes the whole tree bigger or smaller in the same proportions. The number is its height in metres; the player is 2 m tall.", 4f, MAX_HEIGHT, normal.Height,
                () => species.Recipe.Height, value => species.Recipe.Resize(Mathf.Max(1f, value) / species.Recipe.Height));
            void Slider(string label, string tooltip, float from, float to, Func<TreeRecipe, float> get, Action<TreeRecipe, float> set) =>
                fields.Shape(section, label, tooltip, from, to, get(normal), () => get(species.Recipe), value => set(species.Recipe, value));
            Slider("Height", "Metres from the ground to the top. Stretches the tree without widening it.", 4f, MAX_HEIGHT, r => r.Height, (r, v) => r.Height = v);
            Slider("Crown radius", "Metres from the trunk to the widest part of the crown.", 1f, 20f, r => r.CrownRadius, (r, v) => r.CrownRadius = v);
            Slider("Trunk radius", "Metres, above the roots.", 0.1f, 4f, r => r.TrunkRadius, (r, v) => r.TrunkRadius = v);
            Slider("Bare trunk", "Share of the height below the crown. Raise it to see under the tree, lower it to block sight.", 0.02f, 0.7f, r => r.TrunkFraction, (r, v) => r.TrunkFraction = v);
            if (type != TreeArchetype.TieredFir)
                Slider("Clump size", "Metres, the radius of one mass of leaves, or of whatever else grows at the ends.", 0.6f, 5f, r => r.ClumpSize, (r, v) => r.ClumpSize = v);
            Slider("Density", "How many masses of leaves or boughs there are. On invented trees, how many leaves, plumes or crystals each limb carries.", 0.5f, 1.5f, r => r.Density, (r, v) => r.Density = v);
            Slider("Roots", "How many main roots leave the trunk. Each one forks once or twice.", 0f, 12f, r => r.RootCount, (r, v) => r.RootCount = Mathf.RoundToInt(v));
            Slider("Root reach", "How far the longest roots run, in trunk radii.", 2f, 10f, r => r.RootReach, (r, v) => r.RootReach = v);
            section.Add(Note("Dead and fallen trees take their shape from here too."));
            panel.Add(section);
        }

        private static void BuildSaplings(VisualElement panel, TreeSpecies species, StudioFields fields)
        {
            var section = LocalTerrainUI.Section("Saplings");
            fields.Count(section, "Trees", "How many different saplings this species has.", 0, MOST_OTHERS, () => species.Saplings, value => species.Saplings = value);
            fields.Shape(section, "Height", "Share of the grown trees' height. Stem and crown keep their proportions.", 0.05f, 0.6f, TreeSpecies.SAPLING_SHARE, () => species.SaplingShare, value => species.SaplingShare = value);
            section.Add(Note("Their colours are the grown trees' colours."));
            panel.Add(section);
        }

        private static void BuildDead(VisualElement panel, TreeSpecies species, StudioFields fields)
        {
            var section = LocalTerrainUI.Section("Dead trees");
            fields.Count(section, "Trees", "How many different dead trees this species has. Every second one has lost its top.", 0, MOST_OTHERS, () => species.Dead, value => species.Dead = value);
            section.Add(Note("Their size and shape follow the grown trees."));
            panel.Add(section);
            BuildDeadWood(panel, species, fields);
        }

        private static void BuildFallen(VisualElement panel, TreeSpecies species, StudioFields fields)
        {
            var section = LocalTerrainUI.Section("Fallen trees");
            fields.Count(section, "Trees", "How many different fallen trees this species has. They are in turn torn out with their roots, and snapped off with the stump left standing.", 0, MOST_OTHERS, () => species.Fallen, value => species.Fallen = value);
            section.Add(Note("Their size and shape follow the grown trees."));
            panel.Add(section);
            BuildDeadWood(panel, species, fields);
        }

        private static void BuildDeadWood(VisualElement panel, TreeSpecies species, StudioFields fields)
        {
            var section = LocalTerrainUI.Section("Dead wood");
            fields.Colour(section, "Cracks", () => species.DeadBarkDark, c => species.DeadBarkDark = c);
            fields.Colour(section, "Ridges", () => species.DeadBarkLight, c => species.DeadBarkLight = c);
            section.Add(Note("Dead and fallen trees share these."));
            panel.Add(section);
        }

        #endregion
    }
}
