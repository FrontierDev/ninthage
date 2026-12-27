using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>Flowers in the open scene: one species in a row, or drifts of all species.</summary>
    internal sealed class FlowerPreview : PlantScene
    {
        private const float DRIFT_RADIUS = 1.1f;     // metres, for flowers of the usual height
        private const int FEWEST = 5, MOST = 10;     // patches in a drift

        /// <summary>Builds the preview again round a spot. Returns what went wrong, or null.</summary>
        internal string Show(FlowerSpecies selected, IReadOnlyList<FlowerSpecies> all, SceneLayout layout, Vector3 spot)
        {
            Begin();
            var templates = new List<List<GameObject>>();
            foreach (var species in layout == SceneLayout.Row ? new[] { selected } : all)
            {
                if (!TryMaterials(species, out var materials)) return SHADERS_MISSING;
                var patches = new List<GameObject>();
                for (var i = 0; i < species.Variants; i++) patches.Add(Adopt(TreeBaker.Build(species.Patch(i), $"{species.name} {i + 1}", materials)));
                templates.Add(patches);
            }
            if (layout == SceneLayout.Row) PlaceRow(templates[0], selected.Recipe, spot);
            else PlaceDrifts(templates, spot);
            Finish();
            return null;
        }

        private static void PlaceRow(List<GameObject> patches, FlowerRecipe recipe, Vector3 spot)
        {
            var spacing = recipe.Spread * 2.6f + recipe.HeadSize * 2f + 0.5f;
            for (var i = 0; i < patches.Count; i++) Place(patches[i], spot + Vector3.right * ((i - (patches.Count - 1) * 0.5f) * spacing), 0f, 1f);
        }

        // Flowers of one species stand together, thick in the middle and thinning out, as they seed themselves.
        private static void PlaceDrifts(List<List<GameObject>> templates, Vector3 spot)
        {
            var random = new TreeRng(8);
            var next = 0;
            foreach (var middle in Groups(spot, DRIFT_RADIUS, random))
            {
                var patches = templates[next++ % templates.Count];
                var count = FEWEST + (int)(random.Value() * (MOST - FEWEST + 1));
                for (var i = 0; i < count; i++)
                {
                    var template = patches[(int)(random.Value() * patches.Count)];
                    var angle = i * TreeSkeleton.GOLDEN_ANGLE + random.Value();
                    var distance = DRIFT_RADIUS * 1.7f * i / count;
                    Place(Object.Instantiate(template, template.transform.parent), middle + new Vector3(Mathf.Cos(angle) * distance, 0f, Mathf.Sin(angle) * distance),
                        random.Range(0f, 360f), random.Range(0.8f, 1.15f));
                }
            }
            foreach (var patches in templates)
                foreach (var patch in patches) patch.SetActive(false);
        }

        private static void Place(GameObject patch, Vector3 at, float turn, float scale)
        {
            Stand(patch, at, turn, scale);
            Tilt(patch, 0.4f, FlowerSpecies.LEAN);
        }
    }
}
