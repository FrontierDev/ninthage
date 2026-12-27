using System;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    public enum TreeArchetype { RoundBroadleaf, TieredFir, TallPine, Invented }

    /// <summary>What has become of a tree. Every species has all four.</summary>
    public enum TreeForm { Grown, Sapling, Dead, Fallen }

    /// <summary>Everything that decides one tree. The same recipe and seed always give the same tree.</summary>
    [Serializable]
    public sealed class TreeRecipe
    {
        public TreeArchetype Archetype = TreeArchetype.RoundBroadleaf;
        [NonSerialized] public TreeForm Form;   // set by As; a species' own recipe is always that of a grown tree
        [NonSerialized] public float Broken;    // dead and fallen: the share of the trunk that is left, 1 for all of it
        [NonSerialized] public bool Uprooted;   // fallen: torn out with its roots, not snapped off above a stump
        [NonSerialized] public WildShape Wild;  // of invented trees; the species keeps it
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

        /// <summary>A copy with roots that reach this many trunk radii.</summary>
        public TreeRecipe With(float rootReach)
        {
            TreeRecipe copy = (TreeRecipe)MemberwiseClone();
            copy.RootReach = rootReach;
            return copy;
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

        /// <summary>The recipe of one tree of the set in another form. <paramref name="saplingShare"/> is a sapling's height as a share of a grown tree's.</summary>
        public TreeRecipe As(TreeForm form, int index, float variety, float saplingShare)
        {
            // A dead tree has the shape of one that is alive.
            TreeRecipe v = Variant(index, form == TreeForm.Sapling ? 0f : variety);
            v.Form = form;
            v.Seed += (int)form * 211;
            TreeRng rng = new TreeRng(v.Seed * 5 + 3);
            switch (form)
            {
                case TreeForm.Sapling:
                    bool fir = Archetype == TreeArchetype.TieredFir, pine = Archetype == TreeArchetype.TallPine;
                    v.Height = Height * saplingShare * (1f + variety * (index % 3 == 0 ? 0f : index % 3 == 1 ? -0.13f : 0.12f));
                    v.CrownRadius = v.Height * (fir ? 0.26f : pine ? 0.2f : 0.24f);
                    v.TrunkRadius = v.Height * 0.0125f;
                    v.TrunkFraction = fir ? 0.12f : pine ? 0.3f : 0.34f;
                    v.ClumpSize = v.Height * (pine ? 0.066f : 0.08f);
                    v.RootCount = 0;
                    if (Archetype == TreeArchetype.Invented)
                    {
                        // Slender, with the proportions of the grown one.
                        v.CrownRadius = v.Height * Mathf.Min(0.42f, 0.8f * CrownRadius / Height);
                        v.TrunkRadius = v.Height * Mathf.Clamp(0.45f * TrunkRadius / Height, 0.012f, 0.03f);
                        v.TrunkFraction = TrunkFraction * 0.8f;
                        v.ClumpSize = ClumpSize * v.Height / Height * 1.25f;
                    }
                    break;
                case TreeForm.Dead:
                    v.Broken = index % 2 == 0 ? rng.Range(0.88f, 1f) : rng.Range(0.5f, 0.66f);
                    break;
                case TreeForm.Fallen:
                    v.Broken = rng.Range(0.62f, 0.8f);
                    v.Uprooted = index % 2 == 0;
                    break;
            }
            return v;
        }
    }
}
