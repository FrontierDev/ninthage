using System;
using System.Collections.Generic;
using Game.Editor.WorldEditorV2.UI;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.Editor.TreeStudio
{
    /// <summary>Trees: grown ones, saplings, dead ones and fallen ones, all from the settings of one species.</summary>
    internal sealed class TreeKind : StudioKind
    {
        private const string SPECIES_FOLDER = "Assets/Editor/TreeStudio/Species";
        private const float MAX_HEIGHT = 60f;   // metres
        private const int MOST_GROWN = 8, MOST_OTHERS = 6;
        private static readonly string[] FORMS = { "Grown", "Saplings", "Dead", "Fallen" };   // by TreeForm

        private readonly List<TreeSpecies> _species = new();
        private readonly TreePreview _scene = new();
        private TreeBaker.Materials _shown;     // on the models built last

        internal override string Title => "Trees";
        internal override string Noun => "species";
        internal override IReadOnlyList<string> Forms => FORMS;
        internal override IReadOnlyList<ScriptableObject> Items => _species;

        #region Library

        internal override void Find()
        {
            _species.Clear();
            foreach (var guid in AssetDatabase.FindAssets($"t:{nameof(TreeSpecies)}"))
            {
                var species = AssetDatabase.LoadAssetAtPath<TreeSpecies>(AssetDatabase.GUIDToAssetPath(guid));
                if (species.Upgrade())
                {
                    EditorUtility.SetDirty(species);
                    AssetDatabase.SaveAssetIfDirty(species);
                }
                _species.Add(species);
            }
            _species.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
        }

        internal override void AddStarters()
        {
            Add("Broadleaf", TreeArchetype.RoundBroadleaf);
            Add("Fir", TreeArchetype.TieredFir);
            Add("Pine", TreeArchetype.TallPine);
            AssetDatabase.SaveAssets();
            Find();
        }

        internal override ScriptableObject Duplicate(ScriptableObject item)
        {
            var from = (TreeSpecies)item;
            var copy = Add(from.name, from.Recipe.Archetype);
            var name = copy.name;
            EditorUtility.CopySerialized(from, copy);
            copy.name = name;
            copy.Recipe.Seed += 500;
            copy.ForgetPrefabs();
            EditorUtility.SetDirty(copy);
            AssetDatabase.SaveAssets();
            Find();
            return copy;
        }

        private static TreeSpecies Add(string name, TreeArchetype type)
        {
            System.IO.Directory.CreateDirectory(SPECIES_FOLDER);
            AssetDatabase.Refresh();
            var species = ScriptableObject.CreateInstance<TreeSpecies>();
            species.SetType(type);
            AssetDatabase.CreateAsset(species, AssetDatabase.GenerateUniqueAssetPath($"{SPECIES_FOLDER}/{name}.asset"));
            return species;
        }

        internal override Color Swatch(ScriptableObject item) => ((TreeSpecies)item).LeafTip;

        internal override int Count(ScriptableObject item, int form) => ((TreeSpecies)item).Count((TreeForm)form);

        #endregion

        #region Models

        internal override StudioModels BuildModels(ScriptableObject item, int form, out string problem)
        {
            var species = (TreeSpecies)item;
            _shown = TreeBaker.NewMaterials(species);
            problem = _shown.Ready ? null : TreePreview.SHADERS_MISSING;
            if (problem != null) return null;
            var models = new StudioModels();
            models.Assets.Add(_shown.Leaves);
            models.Assets.Add(_shown.Bark);
            models.Assets.Add(_shown.DeadBark);
            for (var i = 0; i < species.Count((TreeForm)form); i++)
            {
                var tree = TreeBaker.Build(species.Tree((TreeForm)form, i), $"{species.name} {FORMS[form]} {i + 1}", _shown);
                foreach (var filter in tree.GetComponentsInChildren<MeshFilter>()) models.Assets.Add(filter.sharedMesh);
                models.Things.Add(tree);
            }
            return models;
        }

        internal override void Recolour(ScriptableObject item)
        {
            var species = (TreeSpecies)item;
            if (_shown.Ready) TreeBaker.Colour(_shown, species);
            _scene.Recolour(species);
        }

        internal override string ShowInScene(ScriptableObject item, SceneLayout layout, Vector3 spot) => _scene.Show((TreeSpecies)item, _species, layout, spot);

        internal override void ClearScene() => _scene.Clear();

        internal override bool NeedsSaving(ScriptableObject item) => ((TreeSpecies)item).NeedsSaving || !AssetDatabase.IsValidFolder($"{TreeBaker.FOLDER}/{item.name}");

        internal override string Save(ScriptableObject item, out string problem)
        {
            var folder = TreeBaker.Save((TreeSpecies)item);
            problem = folder == null ? TreePreview.SHADERS_MISSING : null;
            return folder;
        }

        #endregion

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
                    BuildShape(panel, species, fields);
                    BuildVariety(panel, species, fields);
                    BuildLeaves(panel, species, fields);
                    BuildBark(panel, species, fields);
                    break;
            }
        }

        private static void BuildShape(VisualElement panel, TreeSpecies species, StudioFields fields)
        {
            var section = LocalTerrainUI.Section("Shape");
            var type = species.Recipe.Archetype;
            var normal = TreeRecipe.Preset(type, 0);
            fields.Shape(section, "Whole tree", "Makes the whole tree bigger or smaller in the same proportions. The number is its height in metres; the player is 2 m tall.", 4f, MAX_HEIGHT, normal.Height,
                () => species.Recipe.Height, value => species.Recipe.Resize(Mathf.Max(1f, value) / species.Recipe.Height));
            void Slider(string label, string tooltip, float from, float to, Func<TreeRecipe, float> get, Action<TreeRecipe, float> set) =>
                fields.Shape(section, label, tooltip, from, to, get(normal), () => get(species.Recipe), value => set(species.Recipe, value));
            Slider("Height", "Metres from the ground to the top. Stretches the tree without widening it.", 4f, MAX_HEIGHT, r => r.Height, (r, v) => r.Height = v);
            Slider("Crown radius", "Metres from the trunk to the widest part of the crown.", 1f, 20f, r => r.CrownRadius, (r, v) => r.CrownRadius = v);
            Slider("Trunk radius", "Metres, above the roots.", 0.1f, 4f, r => r.TrunkRadius, (r, v) => r.TrunkRadius = v);
            Slider("Bare trunk", "Share of the height below the crown. Raise it to see under the tree, lower it to block sight.", 0.02f, 0.7f, r => r.TrunkFraction, (r, v) => r.TrunkFraction = v);
            if (type != TreeArchetype.TieredFir)
                Slider("Clump size", "Metres, the radius of one mass of leaves.", 0.6f, 5f, r => r.ClumpSize, (r, v) => r.ClumpSize = v);
            Slider("Density", "How many masses of leaves or boughs there are.", 0.5f, 1.5f, r => r.Density, (r, v) => r.Density = v);
            Slider("Roots", "How many main roots leave the trunk. Each one forks once or twice.", 0f, 12f, r => r.RootCount, (r, v) => r.RootCount = Mathf.RoundToInt(v));
            Slider("Root reach", "How far the longest roots run, in trunk radii.", 2f, 10f, r => r.RootReach, (r, v) => r.RootReach = v);
            section.Add(Note("Dead and fallen trees take their shape from here too."));
            panel.Add(section);
        }

        private static void BuildVariety(VisualElement panel, TreeSpecies species, StudioFields fields)
        {
            var section = LocalTerrainUI.Section("Variety");
            fields.Count(section, "Trees", "How many different grown trees this species has. Each one costs memory; turn and size add more variety for free.", 1, MOST_GROWN,
                () => species.Variants, value => species.Variants = value);
            fields.Shape(section, "Difference", "How far the trees differ in height, spread and bare trunk. Saplings, dead and fallen trees follow it.", 0f, 1.5f, 1f,
                () => species.Variety, value => species.Variety = value);
            section.Add(LocalTerrainUI.Button("Grow others", "Same settings, different trees, in every form.", () => fields.ChangeShape(() => species.Recipe.Seed += 1)));
            panel.Add(section);
        }

        private static void BuildLeaves(VisualElement panel, TreeSpecies species, StudioFields fields)
        {
            var section = LocalTerrainUI.Section("Leaves");
            fields.Colour(section, "Deep shade", () => species.LeafDark, c => species.LeafDark = c);
            fields.Colour(section, "Middle", () => species.LeafMid, c => species.LeafMid = c);
            fields.Colour(section, "Light", () => species.LeafLight, c => species.LeafLight = c);
            fields.Colour(section, "Sunlit tips", () => species.LeafTip, c => species.LeafTip = c);
            fields.Look(section, "Wind", "How strongly the trees sway. Turn on Wind under the view to see it.", 0f, 1f, 0.35f, () => species.Wind, value => species.Wind = value);
            panel.Add(section);
        }

        private static void BuildBark(VisualElement panel, TreeSpecies species, StudioFields fields)
        {
            var section = LocalTerrainUI.Section("Bark");
            fields.Colour(section, "Cracks", () => species.BarkDark, c => species.BarkDark = c);
            fields.Colour(section, "Ridges", () => species.BarkLight, c => species.BarkLight = c);
            section.Add(LocalTerrainUI.Button("Reset all colours", "Leaves, bark and dead wood go back to the starting colours of this type.", () => fields.ChangeLook(() => species.SetColours(species.Recipe.Archetype))));
            panel.Add(section);
        }

        private static void BuildSaplings(VisualElement panel, TreeSpecies species, StudioFields fields)
        {
            var section = LocalTerrainUI.Section("Saplings");
            fields.Count(section, "Trees", "How many different saplings this species has.", 0, MOST_OTHERS, () => species.Saplings, value => species.Saplings = value);
            fields.Shape(section, "Height", "Metres. The player is 2 m tall. Stem and crown keep their proportions.", 0.5f, 5f, 2f, () => species.SaplingHeight, value => species.SaplingHeight = value);
            section.Add(Note("Their colours are the grown trees' colours. Players walk through them."));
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

        private static Label Note(string text)
        {
            var note = LocalTerrainUI.Muted(text);
            note.style.marginTop = 4f;
            return note;
        }

        #endregion
    }
}
