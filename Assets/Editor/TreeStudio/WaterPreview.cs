using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>Water plants in the open scene: one species in a row, or beds of several. All stand or lie on the ground there, wet or dry.</summary>
    internal sealed class WaterPreview : PlantScene
    {
        private const float BED_RADIUS = 1.6f;      // metres
        private const int FEWEST = 4, MOST = 8;     // patches in a bed

        /// <summary>Builds the preview again round a spot. Returns what went wrong, or null.</summary>
        internal string Show(WaterSpecies selected, IReadOnlyList<WaterSpecies> all, SceneLayout layout, Vector3 spot)
        {
            Begin();
            var shown = layout == SceneLayout.Row ? new[] { selected } : all;
            var templates = new List<List<GameObject>>();
            foreach (var species in shown)
            {
                if (!TryMaterials(species, out var materials)) return SHADERS_MISSING;
                var patches = new List<GameObject>();
                for (var i = 0; i < species.Variants; i++) patches.Add(Adopt(TreeBaker.Build(species, i, $"{species.name} {i + 1}", materials)));
                templates.Add(patches);
            }
            if (layout == SceneLayout.Row) PlaceRow(templates[0], selected, spot);
            else PlaceBeds(templates, shown, spot);
            Finish();
            return null;
        }

        private static void PlaceRow(List<GameObject> patches, WaterSpecies species, Vector3 spot)
        {
            var spacing = species.Recipe.Spread * 2.6f + species.Recipe.LeafLength + 0.5f;
            for (var i = 0; i < patches.Count; i++) Place(patches[i], species, spot + Vector3.right * ((i - (patches.Count - 1) * 0.5f) * spacing), 0f, 1f);
        }

        private static void PlaceBeds(List<List<GameObject>> templates, IReadOnlyList<WaterSpecies> species, Vector3 spot)
        {
            var random = new TreeRng(8);
            var next = 0;
            foreach (var middle in Groups(spot, BED_RADIUS, random))
            {
                var kind = next++ % templates.Count;
                var patches = templates[kind];
                var reach = BED_RADIUS * Mathf.Max(1f, species[kind].Recipe.Spread);
                var count = FEWEST + (int)(random.Value() * (MOST - FEWEST + 1));
                for (var i = 0; i < count; i++)
                {
                    var template = patches[(int)(random.Value() * patches.Count)];
                    var angle = i * TreeSkeleton.GOLDEN_ANGLE + random.Value();
                    var distance = reach * 1.5f * Mathf.Sqrt((float)i / count);
                    Place(Object.Instantiate(template, template.transform.parent), species[kind], middle + new Vector3(Mathf.Cos(angle) * distance, 0f, Mathf.Sin(angle) * distance),
                        species[kind].Trails ? random.Range(-12f, 12f) : random.Range(0f, 360f), random.Range(0.85f, 1.15f));
                }
            }
            foreach (var patches in templates)
                foreach (var patch in patches) patch.SetActive(false);
        }

        private static void Place(GameObject patch, WaterSpecies species, Vector3 at, float turn, float scale)
        {
            Stand(patch, at, turn, scale);
            if (species.Habit != WaterHabit.Floating) Tilt(patch, 0.4f, WaterSpecies.LEAN);
        }
    }
}
