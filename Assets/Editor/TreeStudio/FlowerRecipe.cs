using System;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>What a new species of flower starts from. The first five are known flowers, the others were made up for this world.</summary>
    public enum FlowerType { Daisy, Poppy, Bluebell, Lupin, Yarrow, Lantern, Whorl, Ember, Shard, Horn }

    /// <summary>How the heads sit on a stem: one at its end, many up its side, or many on rays from its end.</summary>
    public enum FlowerGrowth { Single, Spike, Umbel }

    public enum FlowerLeaves { None, Blades, Rosette, Stem, Curls }

    /// <summary>
    /// Everything that decides one patch of flowers. No kind of flower is built in: each is only a set of these numbers, and any
    /// mixture of them grows. That is how flowers that exist nowhere are made.
    /// </summary>
    [Serializable]
    public sealed class FlowerRecipe
    {
        public int Seed = 1;
        public int Stems = 8;
        public float Spread = 0.35f;       // metres, radius of the patch the stems stand in
        public float Height = 0.45f;       // metres
        public float StemRadius = 0.005f;  // metres
        public float Lean = 0.2f;          // 0 upright .. 1 falling outward
        public float Nod;                  // 0 the head looks up .. 1 it hangs down
        public float Coil;                 // 0 a plain stem .. 1 one that winds like a spring
        public FlowerGrowth Growth;
        public int Heads = 8;              // on each stem, unless the growth is Single
        public float HeadSize = 0.07f;     // metres, length of a petal
        public int Petals = 9;
        public int Layers = 1;             // rings of petals inside each other
        public float PetalWidth = 0.4f;    // against the length
        public float Open = 0.9f;          // 0 a closed bud .. 1 flat .. 1.5 swept back
        public float Curl;                 // -1 the tips close over the heart .. 1 they roll outward
        public float Point;                // 0 round petals .. 1 pointed ones
        public float Twist;                // how far the petals wind round the heart
        public float Fold;                 // depth of the crease along a petal
        public float HeartSize = 0.35f;    // radius, against the petal length
        public float HeartHeight = 0.6f;   // against its radius
        public int Threads;                // fine threads out of the heart
        public float ThreadLength = 0.8f;  // against the petal length
        public FlowerLeaves Leaves = FlowerLeaves.Rosette;
        public int LeafCount = 3;          // on each stem
        public float LeafLength = 0.16f;   // metres
        public float LeafWidth = 0.25f;    // against the length

        public static FlowerRecipe Preset(FlowerType type, int seed)
        {
            switch (type)
            {
                case FlowerType.Poppy:
                    return new FlowerRecipe { Seed = seed, Stems = 7, Height = 0.55f, Lean = 0.25f, HeadSize = 0.085f, Petals = 5, PetalWidth = 1.05f, Open = 0.62f, Curl = -0.1f, Fold = 0.15f, HeartSize = 0.24f, HeartHeight = 0.9f, Threads = 6, ThreadLength = 0.4f, Leaves = FlowerLeaves.Stem, LeafCount = 4, LeafLength = 0.17f };
                case FlowerType.Bluebell:
                    return new FlowerRecipe { Seed = seed, Stems = 9, Height = 0.45f, Lean = 0.15f, Nod = 0.45f, Growth = FlowerGrowth.Spike, Heads = 8, HeadSize = 0.05f, Petals = 5, PetalWidth = 0.7f, Open = 0.14f, Curl = 0.55f, Point = 0.4f, HeartSize = 0.22f, Leaves = FlowerLeaves.Blades, LeafCount = 3, LeafLength = 0.32f, LeafWidth = 0.07f };
                case FlowerType.Lupin:
                    return new FlowerRecipe { Seed = seed, Stems = 5, Spread = 0.3f, Height = 0.9f, StemRadius = 0.008f, Lean = 0.12f, Growth = FlowerGrowth.Spike, Heads = 30, HeadSize = 0.05f, Petals = 3, PetalWidth = 0.95f, Open = 0.5f, Curl = -0.3f, HeartSize = 0.3f, Leaves = FlowerLeaves.Stem, LeafCount = 7, LeafLength = 0.2f, LeafWidth = 0.22f };
                case FlowerType.Yarrow:
                    return new FlowerRecipe { Seed = seed, Stems = 6, Height = 0.6f, Lean = 0.2f, Growth = FlowerGrowth.Umbel, Heads = 13, HeadSize = 0.036f, Petals = 5, PetalWidth = 0.85f, Open = 0.85f, HeartSize = 0.4f, Leaves = FlowerLeaves.Stem, LeafCount = 6, LeafLength = 0.15f, LeafWidth = 0.18f };
                case FlowerType.Lantern:
                    return new FlowerRecipe { Seed = seed, Stems = 5, Spread = 0.4f, Height = 1.05f, StemRadius = 0.011f, Lean = 0.3f, Nod = 0.85f, HeadSize = 0.2f, Petals = 6, PetalWidth = 0.6f, Open = 0.78f, Curl = -0.85f, Point = 0.75f, Fold = 0.2f, HeartSize = 0.42f, HeartHeight = 1.5f, Threads = 5, ThreadLength = 1.7f, Leaves = FlowerLeaves.Curls, LeafCount = 2, LeafLength = 0.55f, LeafWidth = 0.07f };
                case FlowerType.Whorl:
                    return new FlowerRecipe { Seed = seed, Stems = 4, Spread = 0.4f, Height = 0.95f, StemRadius = 0.012f, Lean = 0.2f, Coil = 0.35f, HeadSize = 0.19f, Petals = 7, Layers = 3, PetalWidth = 0.36f, Open = 0.95f, Curl = 0.2f, Point = 1f, Twist = 0.75f, Fold = 0.25f, HeartSize = 0.2f, HeartHeight = 2.4f, Leaves = FlowerLeaves.Rosette, LeafCount = 3, LeafLength = 0.3f, LeafWidth = 0.28f };
                case FlowerType.Ember:
                    return new FlowerRecipe { Seed = seed, Stems = 6, Spread = 0.38f, Height = 0.55f, StemRadius = 0.009f, Lean = 0.3f, HeadSize = 0.13f, Petals = 11, Layers = 2, PetalWidth = 0.2f, Open = 0.7f, Curl = -0.35f, Point = 1f, Fold = 0.5f, HeartSize = 0.42f, HeartHeight = 1.1f, Threads = 9, ThreadLength = 0.85f, Leaves = FlowerLeaves.Rosette, LeafCount = 4, LeafLength = 0.24f, LeafWidth = 0.13f };
                case FlowerType.Shard:
                    return new FlowerRecipe { Seed = seed, Stems = 6, Spread = 0.35f, Height = 0.36f, StemRadius = 0.009f, Lean = 0.35f, HeadSize = 0.19f, Petals = 5, Layers = 2, PetalWidth = 0.27f, Open = 0.42f, Point = 1f, Fold = 0.9f, HeartSize = 0.2f, HeartHeight = 1.6f, Leaves = FlowerLeaves.Blades, LeafCount = 3, LeafLength = 0.24f, LeafWidth = 0.1f };
                case FlowerType.Horn:
                    return new FlowerRecipe { Seed = seed, Stems = 3, Spread = 0.45f, Height = 1.75f, StemRadius = 0.028f, Lean = 0.22f, Nod = 0.22f, HeadSize = 0.52f, Petals = 6, PetalWidth = 0.62f, Open = 0.16f, Curl = 0.75f, Point = 0.45f, Fold = 0.12f, HeartSize = 0.2f, HeartHeight = 2f, Threads = 6, ThreadLength = 1.35f, Leaves = FlowerLeaves.Rosette, LeafCount = 4, LeafLength = 0.75f, LeafWidth = 0.34f };
                default:
                    return new FlowerRecipe { Seed = seed, Stems = 10, Height = 0.42f, HeadSize = 0.07f, Petals = 11, PetalWidth = 0.36f, Open = 0.95f, Point = 0.15f, HeartSize = 0.4f, HeartHeight = 0.7f };
            }
        }

        /// <summary>A flower nobody planned: a mixture of all these numbers that holds together.</summary>
        public static FlowerRecipe Invent(int seed)
        {
            TreeRng rng = new TreeRng(seed);
            bool single = rng.Chance(0.65f), spike = rng.Chance(0.5f);
            float height = Mathf.Lerp(0.35f, 1.4f, Mathf.Pow(rng.Value(), 1.8f));
            int petals = single ? 3 + (int)(rng.Value() * 10f) : 3 + (int)(rng.Value() * 3f);
            FlowerRecipe r = new FlowerRecipe
            {
                Seed = seed, Height = height, Stems = Mathf.RoundToInt(Mathf.Lerp(8f, 4f, height / 1.4f)), Spread = Mathf.Lerp(0.3f, 0.45f, height / 1.4f),
                StemRadius = height * rng.Range(0.009f, 0.015f), Lean = rng.Range(0.1f, 0.4f),
                Nod = rng.Chance(0.4f) ? rng.Range(0.2f, 1f) : 0f, Coil = rng.Chance(0.3f) ? rng.Range(0.2f, 0.7f) : 0f,
                Growth = single ? FlowerGrowth.Single : spike ? FlowerGrowth.Spike : FlowerGrowth.Umbel,
                Heads = spike ? 8 + (int)(rng.Value() * 13f) : 5 + (int)(rng.Value() * 9f),
                HeadSize = height * (single ? rng.Range(0.16f, 0.32f) : rng.Range(0.07f, 0.12f)),
                Petals = petals, Layers = single ? 1 + (int)(rng.Value() * 2.6f) : 1, PetalWidth = Mathf.Clamp(4.5f / petals * rng.Range(0.45f, 1.1f), 0.12f, 1.1f),
                Open = rng.Range(0.2f, 1.25f), Curl = rng.Range(-0.8f, 0.8f), Point = rng.Value(), Twist = rng.Chance(0.35f) ? rng.Range(0.3f, 1.1f) : 0f, Fold = rng.Range(0f, 0.7f),
                HeartSize = rng.Range(0.18f, 0.45f), HeartHeight = rng.Range(0.5f, 2.2f),
                Threads = single && rng.Chance(0.5f) ? 3 + (int)(rng.Value() * 7f) : 0, ThreadLength = rng.Range(0.5f, 1.7f),
                Leaves = (FlowerLeaves)(1 + (int)(rng.Value() * 4f)), LeafCount = 2 + (int)(rng.Value() * 3f)
            };
            r.LeafLength = height * (r.Leaves == FlowerLeaves.Stem ? 0.26f : r.Leaves == FlowerLeaves.Curls ? 0.55f : 0.42f) * rng.Range(0.8f, 1.2f);
            r.LeafWidth = r.Leaves == FlowerLeaves.Blades || r.Leaves == FlowerLeaves.Curls ? rng.Range(0.06f, 0.11f) : rng.Range(0.15f, 0.36f);
            return r;
        }

        /// <summary>Makes the whole patch <paramref name="times"/> as big, in the same proportions.</summary>
        public void Resize(float times)
        {
            Height *= times;
            Spread *= times;
            StemRadius *= times;
            HeadSize *= times;
            LeafLength *= times;
        }

        // Stems, spread and height of each patch against the recipe.
        private static readonly float[,] SHAPES = { { 1f, 1f, 1f }, { 0.6f, 0.75f, 0.88f }, { 1.5f, 1.35f, 1.08f }, { 0.35f, 0.4f, 1.18f } };

        /// <summary>The recipe of one patch of the set. <paramref name="variety"/> is how far they differ: 0 not at all in size, 1 the full spread.</summary>
        public FlowerRecipe Variant(int index, float variety)
        {
            int row = index % SHAPES.GetLength(0);
            FlowerRecipe v = (FlowerRecipe)MemberwiseClone();
            v.Seed = Seed + index * 17;
            v.Stems = Mathf.Max(1, Mathf.RoundToInt(Stems * Mathf.LerpUnclamped(1f, SHAPES[row, 0], variety)));
            v.Spread *= Mathf.LerpUnclamped(1f, SHAPES[row, 1], variety);
            v.Height *= Mathf.LerpUnclamped(1f, SHAPES[row, 2], variety);
            return v;
        }
    }
}
