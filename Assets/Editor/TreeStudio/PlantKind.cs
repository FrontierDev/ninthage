using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Game.Editor.WorldEditorV2.UI;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.Editor.TreeStudio
{
    /// <summary>What the studio does alike for every kind of plant: finding and copying species, building models, colours and wind.</summary>
    internal abstract class PlantKind<T> : StudioKind where T : PlantSpecies
    {
        private const string SPECIES_FOLDER = "Assets/Editor/TreeStudio/Species";
        private const int COPY_SEED_STEP = 500;
        private const int MOST_VARIANTS = 8;

        private readonly List<T> _species = new();
        private TreeBaker.Materials _shown;     // on the models built last

        internal sealed override string Noun => "species";
        internal sealed override IReadOnlyList<ScriptableObject> Items => _species;
        protected IReadOnlyList<T> Species => _species;

        /// <summary>The species' prefab folders are in here.</summary>
        protected abstract string PrefabFolder { get; }

        /// <summary>The species' plants in the open scene.</summary>
        protected abstract PlantScene Scene { get; }

        protected abstract GameObject Build(T species, int form, int index, TreeBaker.Materials materials);
        protected abstract string Save(T species);

        /// <summary>Brings a species saved by an older version up to date. Returns whether it changed anything.</summary>
        protected virtual bool Upgrade(T species) => false;

        #region Library

        internal sealed override void Find()
        {
            _species.Clear();
            foreach (var guid in AssetDatabase.FindAssets($"t:{typeof(T).Name}"))
            {
                var species = AssetDatabase.LoadAssetAtPath<T>(AssetDatabase.GUIDToAssetPath(guid));
                if (Upgrade(species))
                {
                    EditorUtility.SetDirty(species);
                    AssetDatabase.SaveAssetIfDirty(species);
                }
                _species.Add(species);
            }
            _species.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
        }

        internal sealed override ScriptableObject Duplicate(ScriptableObject item)
        {
            var copy = Add(item.name);
            var name = copy.name;
            EditorUtility.CopySerialized(item, copy);
            copy.name = name;
            copy.Reseed(COPY_SEED_STEP);
            copy.ForgetPrefabs();
            EditorUtility.SetDirty(copy);
            AssetDatabase.SaveAssets();
            Find();
            return copy;
        }

        internal sealed override string Rename(ScriptableObject item, string name)
        {
            var old = item.name;
            var error = AssetDatabase.RenameAsset(AssetDatabase.GetAssetPath(item), name);
            if (error != "") return error;
            // What it saved moves with it, under the new name, so saving again writes over the same assets and trees already placed keep their prefabs.
            var folder = $"{PrefabFolder}/{old}";
            if (AssetDatabase.IsValidFolder(folder))
            {
                var paths = new List<string>();
                foreach (var guid in AssetDatabase.FindAssets("", new[] { folder })) paths.Add(AssetDatabase.GUIDToAssetPath(guid));
                foreach (var path in paths)
                {
                    var file = Path.GetFileNameWithoutExtension(path);
                    error = AssetDatabase.RenameAsset(path, Regex.Replace(file, $"_{Regex.Escape(old)}(?=_|$)", _ => $"_{name}"));
                    if (error != "") return error;
                }
                error = AssetDatabase.RenameAsset(folder, name);
                if (error != "") return error;
            }
            Find();
            return null;
        }

        internal sealed override ScriptableObject Add(StudioStarter starter)
        {
            var species = Start(starter);
            AssetDatabase.SaveAssets();
            Find();
            return species;
        }

        internal sealed override void AddMissing()
        {
            foreach (var starter in Starters)
                if (!_species.Exists(species => species.name == starter.Name)) Start(starter);
            AssetDatabase.SaveAssets();
            Find();
        }

        internal sealed override ScriptableObject Invent()
        {
            var seed = Random.Range(1, 1000000);
            var species = Add(WildGrowth.Name(seed));
            species.Reseed(seed);
            species.InventShape();
            species.InventColours();
            EditorUtility.SetDirty(species);
            AssetDatabase.SaveAssets();
            Find();
            return species;
        }

        private static T Start(StudioStarter starter)
        {
            var species = Add(starter.Name);
            starter.Set(species);
            EditorUtility.SetDirty(species);
            return species;
        }

        /// <summary>Something a species can start from. <paramref name="set"/> gives a new one its values.</summary>
        protected static StudioStarter Starter(string name, bool invented, System.Action<T> set) => new(name, invented, item => set((T)item));

        /// <summary>Makes a new species asset, still empty.</summary>
        private static T Add(string name)
        {
            Directory.CreateDirectory(SPECIES_FOLDER);
            AssetDatabase.Refresh();
            var species = ScriptableObject.CreateInstance<T>();
            AssetDatabase.CreateAsset(species, AssetDatabase.GenerateUniqueAssetPath($"{SPECIES_FOLDER}/{name}.asset"));
            return species;
        }

        internal sealed override Color Swatch(ScriptableObject item) => ((T)item).Swatch;

        internal override int Count(ScriptableObject item, int form) => ((T)item).Variants;

        internal sealed override bool NeedsSaving(ScriptableObject item) => ((T)item).NeedsSaving || !AssetDatabase.IsValidFolder($"{PrefabFolder}/{item.name}");

        internal sealed override string Save(ScriptableObject item, out string problem)
        {
            var folder = Save((T)item);
            problem = folder == null ? PlantScene.SHADERS_MISSING : null;
            return folder;
        }

        #endregion

        #region Models

        internal sealed override StudioModels BuildModels(ScriptableObject item, int form, out string problem)
        {
            var species = (T)item;
            _shown = TreeBaker.NewMaterials(species);
            problem = _shown.Ready ? null : PlantScene.SHADERS_MISSING;
            if (problem != null) return null;
            var models = new StudioModels();
            models.Assets.AddRange(_shown.All);
            for (var i = 0; i < Count(item, form); i++)
            {
                var plant = Build(species, form, i, _shown);
                foreach (var filter in plant.GetComponentsInChildren<MeshFilter>()) models.Assets.Add(filter.sharedMesh);
                models.Things.Add(plant);
            }
            return models;
        }

        internal sealed override void Recolour(ScriptableObject item)
        {
            if (_shown.Ready) TreeBaker.Colour(_shown, (T)item);
            Scene.Recolour((T)item);
        }

        internal sealed override void ClearScene() => Scene.Clear();

        #endregion

        #region Settings

        protected static void BuildVariety(VisualElement panel, T species, StudioFields fields, string label, string countTip, string differenceTip)
        {
            var section = LocalTerrainUI.Section("Variety");
            fields.Count(section, label, countTip, 1, MOST_VARIANTS, () => species.Variants, value => species.Variants = value);
            fields.Shape(section, "Difference", differenceTip, 0f, 1.5f, 1f, () => species.Variety, value => species.Variety = value);
            section.Add(LocalTerrainUI.Button("Grow others", "Same settings, different plants.", () => fields.ChangeShape(() => species.Reseed(1))));
            panel.Add(section);
        }

        protected static void BuildLeaves(VisualElement panel, T species, StudioFields fields)
        {
            var section = LocalTerrainUI.Section("Leaves");
            fields.Colour(section, "Deep shade", () => species.LeafDark, c => species.LeafDark = c);
            fields.Colour(section, "Middle", () => species.LeafMid, c => species.LeafMid = c);
            fields.Colour(section, "Light", () => species.LeafLight, c => species.LeafLight = c);
            fields.Colour(section, "Sunlit tips", () => species.LeafTip, c => species.LeafTip = c);
            fields.Look(section, "Wind", "How strongly they sway. Turn on Wind under the view to see it.", 0f, 1f, 0.35f, () => species.Wind, value => species.Wind = value);
            panel.Add(section);
        }

        protected static void BuildBark(VisualElement panel, T species, StudioFields fields)
        {
            var section = LocalTerrainUI.Section("Bark");
            fields.Colour(section, "Cracks", () => species.BarkDark, c => species.BarkDark = c);
            fields.Colour(section, "Ridges", () => species.BarkLight, c => species.BarkLight = c);
            section.Add(LocalTerrainUI.Button("Reset all colours", "Everything goes back to the starting colours of this type.", () => fields.ChangeLook(species.ResetColours)));
            panel.Add(section);
        }

        protected static Label Note(string text)
        {
            var note = LocalTerrainUI.Muted(text);
            note.style.marginTop = 4f;
            return note;
        }

        #endregion
    }
}
