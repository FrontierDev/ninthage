using System;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>What a new species of water plant starts from. Those from Lampreed on were made up for this world.</summary>
    public enum WaterType { Reed, Bulrush, Rush, Butterbur, Marigold, Waterlily, Crowfoot, Eelgrass, Lampreed, Dewcup, Moonpad, Veilweed, Murkfan, Chimney }

    /// <summary>
    /// Where a plant lives. Bank: on dry ground beside water. Margin: on the wet edge. Emergent: on the bed, with its top in the air.
    /// Floating: its leaves lie on the surface. Submerged: on the bed, wholly under water.
    /// </summary>
    public enum WaterHabit { Bank, Margin, Emergent, Floating, Submerged }

    /// <summary>How water moves, from a lake to a rapid.</summary>
    public enum WaterFlow { Still, Slow, Fast }

    /// <summary>
    /// What a stem is. Blades: one long leaf. Stalks: a stem with long leaves up it. Pads: a round leaf on a stalk. Whorls: a soft
    /// stem with rings of small leaves. Fan: a flat branching coral. Pipes: a hollow tube, as of a sponge.
    /// </summary>
    public enum WaterForm { Blades, Stalks, Pads, Whorls, Fan, Pipes }

    /// <summary>What sits at the end of a stem.</summary>
    public enum WaterTop { None, Plume, Club, Bloom, Bulb }

    /// <summary>
    /// Everything that decides one patch of water plants. As with flowers no kind is built in: any mixture of these numbers grows.
    /// </summary>
    [Serializable]
    public sealed class WaterRecipe
    {
        public int Seed = 1;
        public WaterForm Form = WaterForm.Stalks;
        public int Stems = 20;
        public float Spread = 0.8f;        // metres, radius of the patch
        public float Height = 2f;          // metres above the foot, or above the surface when the stalks hang
        public float Hang;                 // metres that stalks go down below the pivot, for leaves that float
        public float StemRadius = 0.01f;   // metres
        public float Lean = 0.15f;         // 0 upright .. 1 falling outward
        public float Droop = 0.2f;         // 0 stiff .. 1 the ends hang over
        public float Wave;                 // 0 straight .. 1 winding from side to side
        public float Stream;               // 0 upright .. 1 laid along the current, which runs towards +X
        public int LeafCount = 6;          // on each stem: leaves, rings of leaves, or forks of a fan
        public float LeafLength = 0.7f;    // metres; the radius of a pad
        public float LeafWidth = 0.03f;    // metres; the radius of a pipe
        public float Cup;                  // -1 pads hang down like umbrellas .. 0 flat .. 1 they stand up like cups
        public WaterTop Top;
        public float TopShare = 0.6f;      // of the stems that carry one
        public float TopSize = 0.25f;      // metres
        public float TopRise;              // metres that a bloom among pads stands above them
        public FlowerRecipe Head = new FlowerRecipe();   // the petals of a bloom

        public static WaterRecipe Preset(WaterType type, int seed)
        {
            switch (type)
            {
                case WaterType.Bulrush:
                    return new WaterRecipe { Seed = seed, Stems = 15, Spread = 0.6f, Height = 2.1f, StemRadius = 0.011f, Lean = 0.12f, Droop = 0.1f, LeafCount = 4, LeafLength = 1.5f, LeafWidth = 0.035f, Top = WaterTop.Club, TopShare = 0.6f, TopSize = 0.24f };
                case WaterType.Rush:
                    return new WaterRecipe { Seed = seed, Form = WaterForm.Blades, Stems = 60, Spread = 0.28f, Height = 0.95f, Lean = 0.5f, Droop = 0.25f, LeafWidth = 0.014f, Top = WaterTop.Bulb, TopShare = 0.2f, TopSize = 0.035f };
                case WaterType.Butterbur:
                    return new WaterRecipe { Seed = seed, Form = WaterForm.Pads, Stems = 11, Spread = 0.75f, Height = 0.75f, StemRadius = 0.016f, Lean = 0.35f, LeafLength = 0.34f, Cup = 0.25f };
                case WaterType.Marigold:
                    return new WaterRecipe { Seed = seed, Form = WaterForm.Pads, Stems = 26, Spread = 0.38f, Height = 0.26f, StemRadius = 0.006f, Lean = 0.45f, LeafLength = 0.085f, Cup = 0.2f, Top = WaterTop.Bloom, TopShare = 0.6f, TopSize = 0.05f, TopRise = 0.12f, Head = new FlowerRecipe { Petals = 5, PetalWidth = 0.95f, Open = 0.72f, Curl = -0.1f, HeartSize = 0.34f, HeartHeight = 0.7f } };
                case WaterType.Waterlily:
                    return new WaterRecipe { Seed = seed, Form = WaterForm.Pads, Stems = 13, Spread = 0.95f, Height = 0.015f, Hang = 1.2f, StemRadius = 0.007f, Lean = 0f, LeafLength = 0.21f, Cup = 0.04f, Top = WaterTop.Bloom, TopShare = 0.25f, TopSize = 0.13f, TopRise = 0.05f, Head = new FlowerRecipe { Petals = 9, Layers = 3, PetalWidth = 0.42f, Open = 0.72f, Curl = -0.25f, Point = 0.55f, HeartSize = 0.28f, HeartHeight = 0.7f, Threads = 8, ThreadLength = 0.4f } };
                case WaterType.Crowfoot:
                    return new WaterRecipe { Seed = seed, Form = WaterForm.Whorls, Stems = 14, Spread = 0.4f, Height = 0.32f, StemRadius = 0.005f, Lean = 0.15f, Wave = 0.5f, Stream = 1f, LeafCount = 12, LeafLength = 0.12f, LeafWidth = 0.026f };
                case WaterType.Eelgrass:
                    return new WaterRecipe { Seed = seed, Form = WaterForm.Blades, Stems = 34, Spread = 0.55f, Height = 0.95f, Lean = 0.25f, Droop = 0.55f, Wave = 0.45f, LeafWidth = 0.032f };
                case WaterType.Lampreed:
                    return new WaterRecipe { Seed = seed, Stems = 11, Spread = 0.6f, Height = 2.3f, StemRadius = 0.017f, Lean = 0.2f, Droop = 0.75f, LeafCount = 4, LeafLength = 0.85f, LeafWidth = 0.06f, Top = WaterTop.Bulb, TopShare = 0.8f, TopSize = 0.11f };
                case WaterType.Dewcup:
                    return new WaterRecipe { Seed = seed, Form = WaterForm.Pads, Stems = 8, Spread = 0.5f, Height = 0.95f, StemRadius = 0.02f, Lean = 0.3f, Wave = 0.35f, LeafLength = 0.24f, Cup = 0.9f, Top = WaterTop.Bulb, TopShare = 0.6f, TopSize = 0.05f };
                case WaterType.Moonpad:
                    return new WaterRecipe { Seed = seed, Form = WaterForm.Pads, Stems = 6, Spread = 1.7f, Height = 0.02f, Hang = 1.8f, StemRadius = 0.022f, Lean = 0f, LeafLength = 0.75f, Cup = 0.3f, Top = WaterTop.Bloom, TopShare = 0.35f, TopSize = 0.3f, TopRise = 0.2f, Head = new FlowerRecipe { Petals = 8, Layers = 2, PetalWidth = 0.34f, Open = 0.6f, Curl = 0.35f, Point = 0.9f, Twist = 0.35f, Fold = 0.25f, HeartSize = 0.3f, HeartHeight = 1.5f, Threads = 7, ThreadLength = 0.9f } };
                case WaterType.Veilweed:
                    return new WaterRecipe { Seed = seed, Form = WaterForm.Blades, Stems = 9, Spread = 0.5f, Height = 2f, Lean = 0.15f, Droop = 0.3f, Wave = 0.9f, LeafWidth = 0.16f, Top = WaterTop.Bulb, TopShare = 1f, TopSize = 0.045f };
                case WaterType.Murkfan:
                    return new WaterRecipe { Seed = seed, Form = WaterForm.Fan, Stems = 4, Spread = 0.5f, Height = 1.1f, StemRadius = 0.045f, Lean = 0.2f, Wave = 0.3f, LeafCount = 5, Top = WaterTop.Bulb, TopShare = 0.5f, TopSize = 0.018f };
                case WaterType.Chimney:
                    return new WaterRecipe { Seed = seed, Form = WaterForm.Pipes, Stems = 9, Spread = 0.32f, Height = 0.7f, Lean = 0.35f, Wave = 0.2f, LeafWidth = 0.075f, Cup = 0.35f };
                default:
                    return new WaterRecipe { Seed = seed, Stems = 24, Spread = 0.85f, Height = 2.6f, StemRadius = 0.01f, Lean = 0.12f, Droop = 0.12f, LeafCount = 6, LeafLength = 0.6f, LeafWidth = 0.04f, Top = WaterTop.Plume, TopShare = 0.7f, TopSize = 0.34f };
            }
        }

        /// <summary>A plant nobody planned that can live where plants of this habit do.</summary>
        public static WaterRecipe Invent(int seed, WaterHabit habit)
        {
            TreeRng rng = new TreeRng(seed);
            bool floats = habit == WaterHabit.Floating, under = habit == WaterHabit.Submerged;
            WaterForm[] forms = floats ? new[] { WaterForm.Pads }
                : under ? new[] { WaterForm.Blades, WaterForm.Whorls, WaterForm.Fan, WaterForm.Pipes }
                : new[] { WaterForm.Stalks, WaterForm.Blades, WaterForm.Pads };
            WaterRecipe r = new WaterRecipe { Seed = seed, Form = forms[(int)(rng.Value() * forms.Length) % forms.Length] };
            float tall = habit switch { WaterHabit.Emergent => rng.Range(1.5f, 3f), WaterHabit.Submerged => rng.Range(0.4f, 1.8f), WaterHabit.Floating => 0.02f, _ => rng.Range(0.35f, 1.4f) };
            r.Height = tall;
            r.Lean = floats ? 0f : rng.Range(0.1f, 0.45f);
            r.Droop = rng.Range(0f, 0.9f);
            r.Wave = rng.Chance(under ? 0.7f : 0.35f) ? rng.Range(0.2f, 0.9f) : 0f;
            r.Spread = Mathf.Lerp(0.3f, 0.8f, tall / 3f) * rng.Range(0.8f, 1.3f);
            r.StemRadius = Mathf.Max(0.005f, tall * rng.Range(0.005f, 0.009f));
            switch (r.Form)
            {
                case WaterForm.Blades:
                    r.LeafWidth = tall * rng.Range(0.015f, 0.09f);
                    r.Stems = Mathf.Clamp(Mathf.RoundToInt(0.9f / r.LeafWidth * tall), 8, 50);
                    break;
                case WaterForm.Stalks:
                    (r.Stems, r.LeafCount) = (8 + (int)(rng.Value() * 14f), 3 + (int)(rng.Value() * 5f));
                    (r.LeafLength, r.LeafWidth) = (tall * rng.Range(0.2f, 0.6f), tall * rng.Range(0.012f, 0.035f));
                    break;
                case WaterForm.Pads:
                    r.LeafLength = floats ? rng.Range(0.15f, 0.9f) : tall * rng.Range(0.2f, 0.42f);
                    r.Stems = floats ? Mathf.RoundToInt(Mathf.Lerp(14f, 5f, r.LeafLength / 0.9f)) : 6 + (int)(rng.Value() * 10f);
                    r.Spread = r.LeafLength * Mathf.Sqrt(r.Stems) * (floats ? 0.95f : 0.6f);
                    r.Hang = floats ? 1.5f : 0f;
                    r.Cup = floats ? rng.Range(0f, 0.35f) : rng.Range(-0.7f, 1f);
                    break;
                case WaterForm.Whorls:
                    (r.Stems, r.LeafCount) = (6 + (int)(rng.Value() * 9f), 8 + (int)(rng.Value() * 10f));
                    (r.LeafLength, r.LeafWidth) = (rng.Range(0.06f, 0.18f), rng.Range(0.012f, 0.05f));
                    break;
                case WaterForm.Fan:
                    (r.Stems, r.LeafCount, r.StemRadius) = (2 + (int)(rng.Value() * 4f), 4 + (int)(rng.Value() * 2f), tall * rng.Range(0.02f, 0.045f));
                    break;
                default:
                    (r.Stems, r.LeafWidth, r.Cup) = (4 + (int)(rng.Value() * 9f), tall * rng.Range(0.06f, 0.16f), rng.Range(-0.4f, 0.9f));
                    break;
            }
            if (r.Form != WaterForm.Pipes && rng.Chance(0.75f))
            {
                r.Top = under || r.Form == WaterForm.Fan ? WaterTop.Bulb : (WaterTop)(1 + (int)(rng.Value() * 4f));
                if (r.Form == WaterForm.Pads && r.Top != WaterTop.Bulb) r.Top = WaterTop.Bloom;
                r.TopShare = rng.Range(0.3f, 1f);
                r.Head = FlowerRecipe.Invent(seed + 7);
                r.TopSize = r.Top == WaterTop.Bulb ? Mathf.Clamp(tall * 0.05f, 0.02f, 0.12f) * rng.Range(0.6f, 1.2f) : r.Top == WaterTop.Bloom ? rng.Range(0.06f, 0.24f) : tall * rng.Range(0.1f, 0.2f);
                if (r.Form == WaterForm.Fan) r.TopSize = r.StemRadius * 0.8f;
                r.TopRise = r.Form == WaterForm.Pads && r.Top == WaterTop.Bloom ? r.TopSize * rng.Range(0.5f, 1.2f) : 0f;
            }
            return r;
        }

        /// <summary>Makes the whole patch <paramref name="times"/> as big, in the same proportions.</summary>
        public void Resize(float times)
        {
            Height *= times;
            Spread *= times;
            StemRadius *= times;
            LeafLength *= times;
            LeafWidth *= times;
            TopSize *= times;
            TopRise *= times;
        }

        // Stems, spread and height of each patch against the recipe.
        private static readonly float[,] SHAPES = { { 1f, 1f, 1f }, { 0.55f, 0.7f, 0.85f }, { 1.4f, 1.3f, 1.06f }, { 0.35f, 0.45f, 1.12f } };

        /// <summary>The recipe of one patch of the set. <paramref name="variety"/> is how far they differ: 0 not at all in size, 1 the full spread.</summary>
        public WaterRecipe Variant(int index, float variety)
        {
            int row = index % SHAPES.GetLength(0);
            WaterRecipe v = (WaterRecipe)MemberwiseClone();
            v.Seed = Seed + index * 17;
            v.Stems = Mathf.Max(1, Mathf.RoundToInt(Stems * Mathf.LerpUnclamped(1f, SHAPES[row, 0], variety)));
            v.Spread *= Mathf.LerpUnclamped(1f, SHAPES[row, 1], variety);
            v.Height *= Mathf.LerpUnclamped(1f, SHAPES[row, 2], variety);
            return v;
        }
    }
}
