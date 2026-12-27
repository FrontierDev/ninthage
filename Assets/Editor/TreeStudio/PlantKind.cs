using Game.Editor.WorldEditorV2.UI;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.Editor.TreeStudio
{
    /// <summary>What the studio does alike for every kind of plant: building models, colours and wind.</summary>
    internal abstract class PlantKind<T> : LibraryKind<T> where T : PlantSpecies
    {
        private TreeBaker.Materials _shown;     // on the models built last

        protected sealed override string Missing => PlantScene.SHADERS_MISSING;

        /// <summary>The species' plants in the open scene.</summary>
        protected abstract PlantScene Scene { get; }

        protected abstract GameObject Build(T species, int form, int index, TreeBaker.Materials materials);

        #region Models

        internal sealed override StudioModels BuildModels(ScriptableObject item, int form, out string problem)
        {
            var species = (T)item;
            _shown = TreeBaker.NewMaterials(species);
            problem = _shown.Ready ? null : Missing;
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

        #endregion
    }
}
