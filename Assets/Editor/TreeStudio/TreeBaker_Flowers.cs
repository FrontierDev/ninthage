using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Editor.TreeStudio
{
    // Flowers, and what water plants share with them: one material and one mesh a level, without textures.
    internal static partial class TreeBaker
    {
        internal const int FLOWER_BUILD = 1;         // raise it when the same settings give other flowers
        internal const string FLOWER_FOLDER = "Assets/Generated/Flowers";
        private const float FLOWER_MID_METRES = 12f, FLOWER_FAR_METRES = 28f, FLOWER_CULL_METRES = 70f;   // for flowers of the usual height
        private const float USUAL_HEIGHT = 0.6f, MOST_FARTHER = 3f;   // taller ones are seen from farther off, up to this many times
        private const float SHADOW_HEIGHT = 0.8f;    // metres from which flowers cast a shadow: those of lower ones are lost in the grass
        private const float FLOWER_SWAY = 0.3f;      // metres added to the mesh bounds, for wind

        private static readonly int STEM_DARK = Shader.PropertyToID("_StemDarkColor");
        private static readonly int STEM_LIGHT = Shader.PropertyToID("_StemLightColor");
        private static readonly int PETAL_FOOT = Shader.PropertyToID("_PetalFootColor");
        private static readonly int PETAL_MID = Shader.PropertyToID("_PetalMidColor");
        private static readonly int PETAL_TIP = Shader.PropertyToID("_PetalTipColor");
        private static readonly int HEART_DARK = Shader.PropertyToID("_HeartDarkColor");
        private static readonly int HEART_LIGHT = Shader.PropertyToID("_HeartLightColor");
        private static readonly int GLOW = Shader.PropertyToID("_GlowColor");
        private static readonly int GLOW_STRENGTH = Shader.PropertyToID("_GlowStrength");
        private static readonly int GLOW_SPREAD = Shader.PropertyToID("_GlowSpread");
        private static readonly int STRIPE = Shader.PropertyToID("_Stripe");

        private static Materials NewFlowerMaterials(BloomSpecies species)
        {
            var shader = Shader.Find("Ninth Age/Flower");
            if (shader == null) return default;
            var materials = new Materials(new Material(shader), null, null);
            Colour(materials, species);
            return materials;
        }

        private static void ColourFlowers(Material flowers, BloomSpecies species)
        {
            flowers.SetColor(DARK, species.LeafDark);
            flowers.SetColor(MID, species.LeafMid);
            flowers.SetColor(LIGHT, species.LeafLight);
            flowers.SetColor(TIP, species.LeafTip);
            flowers.SetColor(STEM_DARK, species.BarkDark);
            flowers.SetColor(STEM_LIGHT, species.BarkLight);
            flowers.SetColor(PETAL_FOOT, species.PetalFoot);
            flowers.SetColor(PETAL_MID, species.PetalMid);
            flowers.SetColor(PETAL_TIP, species.PetalTip);
            flowers.SetColor(HEART_DARK, species.HeartDark);
            flowers.SetColor(HEART_LIGHT, species.HeartLight);
            flowers.SetColor(GLOW, species.Glow);
            flowers.SetFloat(GLOW_STRENGTH, species.GlowStrength);
            flowers.SetFloat(GLOW_SPREAD, species.GlowSpread);
            flowers.SetFloat(STRIPE, species.Stripe);
            flowers.SetFloat(WIND, species.Wind);
            if (species is WaterSpecies plants) flowers.SetFloat(CURRENT, plants.Habit == WaterHabit.Submerged ? 1f : 0f);
            flowers.enableInstancing = true;
        }

        /// <summary>Builds one patch of flowers in the open scene, with meshes that are not saved anywhere.</summary>
        internal static GameObject Build(FlowerRecipe recipe, string name, Materials materials) =>
            BuildPatch(name, level => FlowerMesher.Build(recipe, level), recipe.Height, recipe.Height >= SHADOW_HEIGHT, materials);

        // Size is the height, or the width of a flat patch: larger ones are seen from farther off.
        private static GameObject BuildPatch(string name, System.Func<int, TreeMeshData> mesh, float size, bool shadow, Materials materials)
        {
            var root = new GameObject(name);
            var farther = Mathf.Clamp(size / USUAL_HEIGHT, 1f, MOST_FARTHER);
            var metres = new[] { FLOWER_MID_METRES * farther, FLOWER_FAR_METRES * farther, FLOWER_CULL_METRES * farther };
            var lods = new LOD[FlowerMesher.LEVELS];
            for (var i = 0; i < lods.Length; i++)
            {
                var renderer = AddRenderer(root.transform, FlowerMesh($"LOD{i}", mesh(i)), ShadowCastingMode.Off, materials.Leaves);
                lods[i] = new LOD(0.5f / (i + 1), new[] { renderer }) { fadeTransitionWidth = FADE_WIDTH };
            }
            if (shadow) AddRenderer(root.transform, FlowerMesh(SHADOW, mesh(1)), ShadowCastingMode.ShadowsOnly, materials.Leaves);
            SetLevels(root, lods, metres);
            return root;
        }

        private static Mesh FlowerMesh(string name, TreeMeshData data)
        {
            var mesh = ToMesh(name, data);
            mesh.RecalculateBounds();
            var bounds = mesh.bounds;
            bounds.Expand(FLOWER_SWAY);
            mesh.bounds = bounds;
            return mesh;
        }

        /// <summary>Saves every patch of the species as a prefab, as for trees. Flowers have no colliders.</summary>
        internal static string Save(FlowerSpecies species)
        {
            var made = NewMaterials(species);
            if (!made.Ready) return null;
            var folder = $"{FLOWER_FOLDER}/{species.name}";
            var materials = new Materials(Store(made.Leaves, $"{folder}/mat_flower_{species.name}.mat"), null, null);
            for (var i = 0; i < species.Variants; i++) SavePrefab(Build(species.Patch(i), $"flower_{species.name}_{i + 1}", materials), folder, null);
            FinishSaving(species);
            return folder;
        }
    }
}
