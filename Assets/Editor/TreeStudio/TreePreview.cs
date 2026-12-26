using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    internal enum TreePreviewLayout { Row, Groups }

    /// <summary>
    /// Trees shown on the ground of the open scene while the Tree Studio is open, under the scene's own light. They are never saved
    /// with the scene, don't show in the Hierarchy, and have no colliders.
    /// </summary>
    internal sealed class TreePreview
    {
        internal const string SHADERS_MISSING = "The tree shaders are missing. Add TreeFoliage.shader and TreeBark.shader first.";
        private const string ROOT = "Tree Studio preview";
        private const float GROUP_SPACING = 7.5f;    // between the middles of neighbouring groups, in crown radii
        private const float TREE_SPACING = 1.5f;     // between the trees of a group, in crown radii
        private const int GROUPS_A_SIDE = 3;
        private const float RAY_FROM = 5000f;        // metres above the spot, to look for ground
        private const float SLOPE_REACH = 4f;        // metres from the trunk, where the slope under the roots is measured

        private readonly List<Object> _made = new();   // meshes and materials to destroy with the preview
        private readonly Dictionary<TreeSpecies, TreeBaker.Materials> _materials = new();
        private GameObject _root;

        /// <summary>
        /// Builds the preview again round a spot: one species side by side, or loose groups of all of them. Returns what went wrong,
        /// or null.
        /// </summary>
        internal string Show(TreeSpecies selected, IReadOnlyList<TreeSpecies> all, TreePreviewLayout layout, Vector3 spot)
        {
            Clear();
            _root = new GameObject(ROOT);
            var templates = new List<GameObject>();
            foreach (var species in layout == TreePreviewLayout.Row ? new[] { selected } : all)
            {
                var materials = TreeBaker.NewMaterials(species);
                if (!materials.Ready)
                {
                    Clear();
                    return SHADERS_MISSING;
                }
                _materials[species] = materials;
                _made.Add(materials.Leaves);
                _made.Add(materials.Bark);
                for (var i = 0; i < species.Variants; i++)
                {
                    var tree = TreeBaker.Build(species.Recipe.Variant(i, species.Variety), $"{species.name} {i + 1}", materials);
                    tree.transform.SetParent(_root.transform, false);
                    foreach (var filter in tree.GetComponentsInChildren<MeshFilter>()) _made.Add(filter.sharedMesh);
                    templates.Add(tree);
                }
            }
            if (layout == TreePreviewLayout.Row) PlaceRow(templates, selected, spot);
            else
            {
                var crown = 0f;
                foreach (var species in all) crown += species.Recipe.CrownRadius / all.Count;
                PlaceGroups(templates, spot, crown);
            }
            foreach (var part in _root.GetComponentsInChildren<Transform>(true)) part.gameObject.hideFlags = HideFlags.HideAndDontSave;
            SceneView.RepaintAll();
            return null;
        }

        /// <summary>Shows new colours and wind on the trees that stand there.</summary>
        internal void Recolour(TreeSpecies species)
        {
            if (!_materials.TryGetValue(species, out var materials)) return;
            TreeBaker.Colour(materials, species);
            SceneView.RepaintAll();
        }

        internal void Clear()
        {
            if (_root != null) Object.DestroyImmediate(_root);
            foreach (var made in _made)
                if (made != null) Object.DestroyImmediate(made);
            _made.Clear();
            _materials.Clear();
            _root = null;
            SceneView.RepaintAll();
        }

        private static void PlaceRow(List<GameObject> trees, TreeSpecies species, Vector3 spot)
        {
            var spacing = species.Recipe.CrownRadius * 2.9f + 1f;
            for (var i = 0; i < trees.Count; i++)
                Place(trees[i], spot + new Vector3((i - (trees.Count - 1) * 0.5f) * spacing, 0f, 0f), 0f, 1f);
        }

        // Groups of three to five trees with open ground between them: enough to hide what is behind, with room to play in.
        private static void PlaceGroups(List<GameObject> templates, Vector3 spot, float crown)
        {
            var random = new TreeRng(4);
            float spacing = GROUP_SPACING * crown, apart = TREE_SPACING * crown;
            for (var gz = 0; gz < GROUPS_A_SIDE; gz++)
                for (var gx = 0; gx < GROUPS_A_SIDE; gx++)
                {
                    var middle = spot + new Vector3(
                        (gx - (GROUPS_A_SIDE - 1) * 0.5f + random.Range(-0.25f, 0.25f)) * spacing, 0f,
                        (gz - (GROUPS_A_SIDE - 1) * 0.5f + random.Range(-0.25f, 0.25f)) * spacing);
                    var count = 3 + (int)(random.Value() * 3f);
                    for (var i = 0; i < count; i++)
                    {
                        var angle = i * TreeSkeleton.GOLDEN_ANGLE + random.Value();
                        var distance = i == 0 ? 0f : apart * (0.55f + 0.28f * Mathf.Sqrt(i)) * random.Range(0.85f, 1.15f);
                        var template = templates[(int)(random.Value() * templates.Count)];
                        var tree = Object.Instantiate(template, template.transform.parent);
                        Place(tree, middle + new Vector3(Mathf.Cos(angle) * distance, 0f, Mathf.Sin(angle) * distance), random.Range(0f, 360f), random.Range(0.85f, 1.08f));
                    }
                }
            foreach (var template in templates) template.SetActive(false);
        }

        private static void Place(GameObject tree, Vector3 at, float turn, float scale)
        {
            at.y = Ground(at, at.y);
            tree.transform.SetPositionAndRotation(at, Quaternion.Euler(0f, turn, 0f));
            tree.transform.localScale = Vector3.one * scale;
            float west = Ground(at + Vector3.left * SLOPE_REACH, at.y), east = Ground(at + Vector3.right * SLOPE_REACH, at.y);
            float south = Ground(at + Vector3.back * SLOPE_REACH, at.y), north = Ground(at + Vector3.forward * SLOPE_REACH, at.y);
            TreeBaker.LayRoots(tree, new Vector3(west - east, 2f * SLOPE_REACH, south - north).normalized);
        }

        // Height of the ground at a spot, or the given height where there is none.
        private static float Ground(Vector3 at, float otherwise) =>
            Physics.Raycast(new Vector3(at.x, RAY_FROM, at.z), Vector3.down, out var hit, RAY_FROM * 2f, Physics.AllLayers, QueryTriggerInteraction.Ignore)
                ? hit.point.y : otherwise;
    }
}
