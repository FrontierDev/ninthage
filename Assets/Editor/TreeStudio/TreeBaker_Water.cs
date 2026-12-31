using UnityEngine;

namespace Game.Editor.TreeStudio
{
    // Water plants: built and coloured as flowers are.
    internal static partial class TreeBaker
    {
        internal const int WATER_BUILD = 1;   // raise it when the same settings give other plants
        internal const string WATER_FOLDER = "Assets/Generated/WaterPlants";

        private static readonly int CURRENT = Shader.PropertyToID("_Current");

        /// <summary>
        /// Builds one patch of water plants in the open scene, with meshes that are not saved anywhere. It stands on y = 0, or lies on
        /// it when it floats, with its stalks below.
        /// </summary>
        internal static GameObject Build(WaterSpecies species, int index, string name, Materials materials)
        {
            var recipe = species.Plant(index);
            var under = species.Habit == WaterHabit.Submerged;   // not seen from far off, and its shadow is lost in the water
            var size = under ? 0f : species.Habit == WaterHabit.Floating ? recipe.Spread : recipe.Height;
            return BuildPatch(name, level => WaterMesher.Build(recipe, level), size, !under && recipe.Height >= SHADOW_HEIGHT, materials);
        }

        /// <summary>Saves every patch of the species as a prefab, as for flowers. Water plants have no colliders.</summary>
        internal static string Save(WaterSpecies species)
        {
            var made = NewMaterials(species);
            if (!made.Ready) return null;
            var folder = $"{WATER_FOLDER}/{species.name}";
            var materials = new Materials(Store(made.Leaves, $"{folder}/mat_water_{species.name}.mat"), null, null);
            for (var i = 0; i < species.Variants; i++) SavePrefab(Build(species, i, $"water_{species.name}_{i + 1}", materials), folder, null);
            FinishSaving(species);
            return folder;
        }
    }
}
