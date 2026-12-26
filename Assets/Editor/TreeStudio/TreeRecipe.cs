using System;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    public enum TreeArchetype { RoundBroadleaf, TieredFir, TallPine }

    /// <summary>Everything that decides one tree. The same recipe and seed always give the same tree.</summary>
    [Serializable]
    public sealed class TreeRecipe
    {
        public TreeArchetype Archetype = TreeArchetype.RoundBroadleaf;
        public int Seed = 1;
        public float Height = 22f;          // metres, ground to treetop
        public float CrownRadius = 10f;     // metres, widest part of the crown
        public float TrunkRadius = 1.44f;   // metres, above the roots
        public float TrunkFraction = 0.24f; // bare trunk as a share of Height
        public float ClumpSize = 2.55f;     // metres, radius of one leaf clump (broadleaf and pine)
        public float Density = 1f;          // 0.6 airy .. 1.4 packed
        public int RootCount = 7;           // main roots leaving the trunk
        public float RootReach = 4.5f;      // how far they run, in trunk radii

        public static TreeRecipe Preset(TreeArchetype a, int seed)
        {
            switch (a)
            {
                case TreeArchetype.TieredFir:
                    return new TreeRecipe { Archetype = a, Seed = seed, Height = 32f, CrownRadius = 6.2f, TrunkRadius = 0.92f, TrunkFraction = 0.08f };
                case TreeArchetype.TallPine:
                    return new TreeRecipe { Archetype = a, Seed = seed, Height = 28f, CrownRadius = 8f, TrunkRadius = 1.04f, TrunkFraction = 0.36f, ClumpSize = 2.2f };
                default:
                    return new TreeRecipe { Archetype = a, Seed = seed };
            }
        }

        /// <summary>
        /// Makes the whole tree <paramref name="times"/> as big in the same proportions. Masses of leaves grow more slowly and there
        /// are more of them instead, so the leaves of a big tree don't look like those of a small one seen through a lens.
        /// </summary>
        public void Resize(float times)
        {
            Height *= times;
            CrownRadius *= times;
            TrunkRadius *= times;
            ClumpSize *= Mathf.Sqrt(times);
        }

        // Height, crown radius and bare trunk of each variant against the recipe. One row per tree, repeated with new seeds.
        private static readonly float[,] BROADLEAF_SHAPES = { { 1f, 1f, 1f }, { 0.86f, 1.25f, 0.9f }, { 1.25f, 0.8f, 0.8f }, { 1.1f, 1.02f, 1.5f } };
        private static readonly float[,] FIR_SHAPES = { { 1f, 1f, 1f }, { 0.72f, 1.05f, 0.6f }, { 1.22f, 0.92f, 1.2f }, { 0.95f, 1.35f, 1f } };
        private static readonly float[,] PINE_SHAPES = { { 1f, 1f, 1f }, { 0.8f, 1.2f, 0.9f }, { 1.18f, 0.88f, 1.2f }, { 1.02f, 1.1f, 0.7f } };

        /// <summary>
        /// The recipe of one tree of the set. <paramref name="variety"/> is how far the shapes differ from each other: 0 gives every
        /// tree the same proportions, 1 the full spread.
        /// </summary>
        public TreeRecipe Variant(int index, float variety)
        {
            float[,] shapes = Archetype == TreeArchetype.TieredFir ? FIR_SHAPES : Archetype == TreeArchetype.TallPine ? PINE_SHAPES : BROADLEAF_SHAPES;
            int row = index % shapes.GetLength(0);
            TreeRecipe v = (TreeRecipe)MemberwiseClone();
            v.Seed = Seed + index * 17;
            v.Height *= Mathf.LerpUnclamped(1f, shapes[row, 0], variety);
            v.CrownRadius *= Mathf.LerpUnclamped(1f, shapes[row, 1], variety);
            v.TrunkFraction *= Mathf.LerpUnclamped(1f, shapes[row, 2], variety);
            return v;
        }
    }
}
