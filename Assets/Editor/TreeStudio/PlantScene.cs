using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>
    /// Things shown on the ground of the open scene while the Tree Studio is open, under the scene's own light. They are never saved
    /// with the scene, don't show in the Hierarchy, and have no colliders.
    /// </summary>
    internal abstract class PlantScene
    {
        internal const string SHADERS_MISSING = "A shader is missing. TreeFoliage.shader, TreeBark.shader and Flower.shader have to be in the project.";
        private const string ROOT = "Tree Studio preview";
        private const int GROUPS_A_SIDE = 3;
        private const float GROUP_SPACING = 7.5f;    // between the middles of neighbouring groups, in radii of a plant
        private const float RAY_FROM = 5000f;        // metres above the spot, to look for ground

        private readonly List<Object> _made = new();   // meshes and materials to destroy with the preview
        private readonly Dictionary<PlantSpecies, TreeBaker.Materials> _materials = new();
        private GameObject _root;

        /// <summary>Shows new colours and wind on the plants that stand there.</summary>
        internal void Recolour(PlantSpecies species)
        {
            if (!_materials.TryGetValue(species, out var materials)) return;
            TreeBaker.Colour(materials, species);
            SceneView.RepaintAll();
        }

        internal virtual void Clear()
        {
            if (_root != null) Object.DestroyImmediate(_root);
            foreach (var made in _made)
                if (made != null) Object.DestroyImmediate(made);
            _made.Clear();
            _materials.Clear();
            _root = null;
            SceneView.RepaintAll();
        }

        /// <summary>Clears the preview for a new one.</summary>
        protected void Begin()
        {
            Clear();
            _root = new GameObject(ROOT);
        }

        /// <summary>The materials for a species in this preview. False when the shaders are missing; the preview is then cleared.</summary>
        protected bool TryMaterials(PlantSpecies species, out TreeBaker.Materials materials)
        {
            materials = TreeBaker.NewMaterials(species);
            if (!materials.Ready)
            {
                Clear();
                return false;
            }
            _materials[species] = materials;
            _made.AddRange(materials.All);
            return true;
        }

        /// <summary>Everything that stands in the preview, hidden or not.</summary>
        protected IEnumerable<GameObject> Things()
        {
            foreach (Transform thing in _root.transform) yield return thing.gameObject;
        }

        /// <summary>Takes something that goes with the preview.</summary>
        protected void Own(Object made) => _made.Add(made);

        /// <summary>Takes a plant into the preview.</summary>
        protected GameObject Adopt(GameObject plant)
        {
            plant.transform.SetParent(_root.transform, false);
            foreach (var filter in plant.GetComponentsInChildren<MeshFilter>()) _made.Add(filter.sharedMesh);
            return plant;
        }

        /// <summary>Hides everything from the Hierarchy and from saving.</summary>
        protected virtual void Finish()
        {
            foreach (var part in _root.GetComponentsInChildren<Transform>(true)) part.gameObject.hideFlags = HideFlags.HideAndDontSave;
            SceneView.RepaintAll();
        }

        /// <summary>The middles of loose groups with open ground between them, for plants of this radius.</summary>
        protected static IEnumerable<Vector3> Groups(Vector3 spot, float radius, TreeRng random)
        {
            var spacing = GROUP_SPACING * radius;
            for (var gz = 0; gz < GROUPS_A_SIDE; gz++)
                for (var gx = 0; gx < GROUPS_A_SIDE; gx++)
                    yield return spot + new Vector3(
                        (gx - (GROUPS_A_SIDE - 1) * 0.5f + random.Range(-0.25f, 0.25f)) * spacing, 0f,
                        (gz - (GROUPS_A_SIDE - 1) * 0.5f + random.Range(-0.25f, 0.25f)) * spacing);
        }

        /// <summary>Stands a plant on the ground.</summary>
        protected static void Stand(GameObject plant, Vector3 at, float turn, float scale)
        {
            at.y = Ground(at, at.y);
            plant.transform.SetPositionAndRotation(at, Quaternion.Euler(0f, turn, 0f));
            plant.transform.localScale = Vector3.one * scale;
        }

        /// <summary>Leans a standing plant with the ground that lies within its reach. 1 lies along it, 0 stays upright.</summary>
        protected static void Tilt(GameObject plant, float reach, float lean)
        {
            var tilt = Quaternion.FromToRotation(Vector3.up, GroundNormal(plant.transform, reach, reach, reach));
            plant.transform.rotation = Quaternion.Slerp(Quaternion.identity, tilt, lean) * plant.transform.rotation;
        }

        /// <summary>The way up from the ground under a standing plant, from the heights this far before, behind and beside it.</summary>
        protected static Vector3 GroundNormal(Transform plant, float ahead, float behind, float beside)
        {
            Vector3 at = plant.position, right = plant.right, forward = plant.forward;
            var along = OnGround(at + right * ahead, at.y) - OnGround(at - right * behind, at.y);
            var across = OnGround(at + forward * beside, at.y) - OnGround(at - forward * beside, at.y);
            return Vector3.Cross(across, along).normalized;
        }

        private static Vector3 OnGround(Vector3 at, float otherwise) => new(at.x, Ground(at, otherwise), at.z);

        // Height of the ground at a spot, or the given height where there is none.
        private static float Ground(Vector3 at, float otherwise) =>
            Physics.Raycast(new Vector3(at.x, RAY_FROM, at.z), Vector3.down, out var hit, RAY_FROM * 2f, Physics.AllLayers, QueryTriggerInteraction.Ignore)
                ? hit.point.y : otherwise;
    }
}
