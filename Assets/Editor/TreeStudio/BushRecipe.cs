using System;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    public enum BushArchetype { Shrub, Thicket, Scrub, Invented }

    /// <summary>Everything that decides one bush. The same recipe and seed always give the same bush.</summary>
    [Serializable]
    public sealed class BushRecipe
    {
        public BushArchetype Archetype = BushArchetype.Shrub;
        [NonSerialized] public WildShape Wild;   // of invented bushes; the species keeps it
        public int Seed = 1;
        public float Height = 2.8f;       // metres
        public float Radius = 2f;         // metres, widest part
        public float ClumpSize = 0.66f;   // metres, radius of one mass of leaves
        public float Density = 1f;        // 0.6 airy .. 1.4 packed
        public float Openness = 0.1f;     // share of the height at the foot where stems show below the leaves
        public int StemCount = 5;
        public float StemRadius = 0.05f;  // metres, at the ground
        public float Ragged = 0.3f;       // how far the outline strays from an even dome

        public static BushRecipe Preset(BushArchetype a, int seed)
        {
            switch (a)
            {
                case BushArchetype.Thicket:
                    return new BushRecipe { Archetype = a, Seed = seed, Height = 4.4f, Radius = 2.3f, ClumpSize = 0.72f, Openness = 0.1f, StemCount = 9, StemRadius = 0.065f, Ragged = 0.4f };
                case BushArchetype.Scrub:
                    return new BushRecipe { Archetype = a, Seed = seed, Height = 1.1f, Radius = 2.2f, ClumpSize = 0.5f, Openness = 0f, StemCount = 5, StemRadius = 0.035f, Ragged = 0.5f };
                default:
                    return new BushRecipe { Archetype = a, Seed = seed };
            }
        }

        /// <summary>Makes the whole bush <paramref name="times"/> as big. As with trees, its masses of leaves grow more slowly.</summary>
        public void Resize(float times)
        {
            Height *= times;
            Radius *= times;
            StemRadius *= times;
            ClumpSize *= Mathf.Sqrt(times);
        }

        // Height, radius and raggedness of each variant against the recipe.
        private static readonly float[,] SHAPES = { { 1f, 1f, 1f }, { 0.74f, 1.12f, 1.3f }, { 1.2f, 0.9f, 1.1f }, { 0.9f, 1.32f, 1.6f } };

        /// <summary>The recipe of one bush of the set. <paramref name="variety"/> is how far they differ: 0 not at all in size, 1 the full spread.</summary>
        public BushRecipe Variant(int index, float variety)
        {
            int row = index % SHAPES.GetLength(0);
            BushRecipe v = (BushRecipe)MemberwiseClone();
            v.Seed = Seed + index * 17;
            v.Height *= Mathf.LerpUnclamped(1f, SHAPES[row, 0], variety);
            v.Radius *= Mathf.LerpUnclamped(1f, SHAPES[row, 1], variety);
            v.Ragged *= Mathf.LerpUnclamped(1f, SHAPES[row, 2], variety);
            return v;
        }
    }
}
