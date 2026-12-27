using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>Bushes in the open scene: one species in a row, or loose groups of all species.</summary>
    internal sealed class BushPreview : PlantScene
    {
        private const float BUSH_SPACING = 1.5f;     // between the bushes of a group, in radii
        private const int FEWEST = 3, MOST = 7;      // in a group

        // A bush that groups are made of.
        private readonly struct Template
        {
            public readonly GameObject Bush;
            public readonly float Radius, Lean;

            public Template(GameObject bush, float radius, float lean)
            {
                Bush = bush;
                Radius = radius;
                Lean = lean;
            }
        }

        /// <summary>Builds the preview again round a spot. Returns what went wrong, or null.</summary>
        internal string Show(BushSpecies selected, IReadOnlyList<BushSpecies> all, SceneLayout layout, Vector3 spot)
        {
            Begin();
            var templates = new List<Template>();
            var radius = 0f;
            foreach (var species in layout == SceneLayout.Row ? new[] { selected } : all)
            {
                if (!TryMaterials(species, out var materials)) return SHADERS_MISSING;
                for (var i = 0; i < species.Variants; i++)
                {
                    var recipe = species.Bush(i);
                    templates.Add(new Template(Adopt(TreeBaker.Build(recipe, $"{species.name} {i + 1}", materials)), recipe.Radius, species.Lean));
                    radius = Mathf.Max(radius, recipe.Radius);
                }
            }
            if (layout == SceneLayout.Row)
                for (var i = 0; i < templates.Count; i++)
                    Place(templates[i].Bush, templates[i], spot + Vector3.right * ((i - (templates.Count - 1) * 0.5f) * (radius * 2f + 1f)), 0f, 1f);
            else PlaceGroups(templates, spot, radius);
            Finish();
            return null;
        }

        private static void PlaceGroups(List<Template> templates, Vector3 spot, float radius)
        {
            var random = new TreeRng(6);
            foreach (var middle in Groups(spot, radius, random))
            {
                var count = FEWEST + (int)(random.Value() * (MOST - FEWEST + 1));
                for (var i = 0; i < count; i++)
                {
                    var template = templates[(int)(random.Value() * templates.Count)];
                    var angle = i * TreeSkeleton.GOLDEN_ANGLE + random.Value();
                    var distance = i == 0 ? 0f : BUSH_SPACING * radius * (0.3f + 0.38f * Mathf.Sqrt(i)) * random.Range(0.85f, 1.15f);
                    var bush = Object.Instantiate(template.Bush, template.Bush.transform.parent);
                    Place(bush, template, middle + new Vector3(Mathf.Cos(angle) * distance, 0f, Mathf.Sin(angle) * distance), random.Range(0f, 360f), random.Range(0.8f, 1.15f));
                }
            }
            foreach (var template in templates) template.Bush.SetActive(false);
        }

        private static void Place(GameObject bush, Template template, Vector3 at, float turn, float scale)
        {
            Stand(bush, at, turn, scale);
            var reach = template.Radius * scale * 0.8f;
            var tilt = Quaternion.FromToRotation(Vector3.up, GroundNormal(bush.transform, reach, reach, reach));
            bush.transform.rotation = Quaternion.Slerp(Quaternion.identity, tilt, template.Lean) * bush.transform.rotation;
        }
    }
}
