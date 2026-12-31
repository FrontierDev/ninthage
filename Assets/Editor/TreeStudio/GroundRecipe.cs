using System;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>What a new kind of ground plant starts from. Those from Frostcup on were made up for this world.</summary>
    public enum GroundType
    {
        MeadowDaisy, Buttercup, Clover, Violet, Harebell, Heather, Windflower, CottonGrass, Gazania, BrownCap, RedCap, InkCap, Puffball,
        Frostcup, Snowbead, Duneflare, Sunspur, Rainveil, Tuftstar, Mossbell, Ashcap, Paledrop
    }

    /// <summary>What sits on the stem. Flower: petals round a heart. Cap: a mushroom. Spike: florets up the stem. Ball: a round head, or a puffball.</summary>
    public enum GroundForm { Flower, Cap, Spike, Ball }

    /// <summary>The ground it stands in. Soil: forest floor, dirt, mud, sand and snow.</summary>
    public enum GroundStand { Grass, Soil, Either }

    /// <summary>
    /// Everything that decides one kind of ground plant. The graphics card builds the plants from these numbers, so a kind takes
    /// 160 bytes and any mixture grows.
    /// </summary>
    [Serializable]
    public sealed class GroundRecipe
    {
        /// <summary>Vectors a kind takes for the shaders (FLORA_STRIDE in GroundFlora.hlsl).</summary>
        public const int STRIDE = 10;

        public GroundForm Form;
        public float Height = 0.2f;         // metres, of the stem
        public float HeadRadius = 0.03f;    // metres
        public float StemRadius = 0.002f;   // metres
        public int Petals = 8;              // or florets in a row round a spike or ball
        public int Rings = 1;               // of petals
        public float Point;                 // 0 round petals .. 1 sharp ones
        public float Cup = 0.2f;            // a flower: -0.5 swept back .. 0 flat .. 1.5 a bell; a cap: how high; a spike: how long
        public float Heart = 0.25f;         // against the head
        public float Nod;                   // 0 looks up .. 1 hangs its head
        public float Lean = 0.3f;           // radians at most
        public float LeafLength = 0.06f;    // metres, 0 for none
        public float Stripe;                // a line down each petal
        public float Spots;                 // on a cap

        public GroundStand Stand;
        public float Amount = 0.35f;        // 0 rare .. 1 nearly everywhere
        public float PatchSize = 9f;        // metres
        public float Cluster = 0.3f;        // 0 evenly spread in a patch .. 1 tight bunches
        public float Uneven = 0.5f;         // how far sizes differ
        public float Stiff = 0.3f;          // against the wind

        public static GroundRecipe Preset(GroundType type) => type switch
        {
            GroundType.Buttercup => new GroundRecipe { Height = 0.24f, HeadRadius = 0.034f, Petals = 5, Cup = 0.75f, Heart = 0.28f, LeafLength = 0.08f, Amount = 0.35f, PatchSize = 8f },
            GroundType.Clover => new GroundRecipe { Form = GroundForm.Ball, Height = 0.13f, HeadRadius = 0.024f, Petals = 9, LeafLength = 0.07f, Amount = 0.4f, PatchSize = 5f, Cluster = 0.5f },
            GroundType.Violet => new GroundRecipe { Height = 0.11f, HeadRadius = 0.032f, Petals = 5, Cup = 0.2f, Heart = 0.16f, Nod = 0.4f, LeafLength = 0.08f, Stripe = 0.5f, Stand = GroundStand.Either, Amount = 0.35f, PatchSize = 4f, Cluster = 0.7f },
            GroundType.Harebell => new GroundRecipe { Height = 0.28f, HeadRadius = 0.034f, Petals = 5, Point = 0.35f, Cup = 1.4f, Heart = 0.12f, Nod = 0.8f, LeafLength = 0.06f, Amount = 0.3f, PatchSize = 7f, Cluster = 0.45f, Stiff = 0.1f },
            GroundType.Heather => new GroundRecipe { Form = GroundForm.Spike, Height = 0.2f, HeadRadius = 0.02f, StemRadius = 0.0025f, Petals = 7, Cup = 0.55f, LeafLength = 0.05f, Stand = GroundStand.Either, Amount = 0.5f, PatchSize = 12f, Cluster = 0.8f, Stiff = 0.6f },
            GroundType.Windflower => new GroundRecipe { Height = 0.16f, HeadRadius = 0.04f, Petals = 6, Point = 0.3f, Cup = 0.35f, Heart = 0.2f, Nod = 0.15f, LeafLength = 0.09f, Stand = GroundStand.Soil, Amount = 0.45f, PatchSize = 9f, Cluster = 0.5f },
            GroundType.CottonGrass => new GroundRecipe { Form = GroundForm.Ball, Height = 0.34f, HeadRadius = 0.028f, Petals = 5, Nod = 0.12f, LeafLength = 0.12f, Stand = GroundStand.Either, Amount = 0.35f, PatchSize = 10f, Cluster = 0.45f, Stiff = 0.1f },
            GroundType.Gazania => new GroundRecipe { Height = 0.14f, HeadRadius = 0.046f, StemRadius = 0.003f, Petals = 13, Point = 0.6f, Cup = 0.15f, Heart = 0.24f, LeafLength = 0.09f, Stripe = 0.8f, Stand = GroundStand.Either, Amount = 0.3f, PatchSize = 7f, Cluster = 0.4f },
            GroundType.BrownCap => new GroundRecipe { Form = GroundForm.Cap, Height = 0.09f, HeadRadius = 0.04f, StemRadius = 0.009f, Cup = 0.6f, LeafLength = 0f, Lean = 0.35f, Stand = GroundStand.Soil, Amount = 0.4f, PatchSize = 3.5f, Cluster = 0.9f, Uneven = 0.9f, Stiff = 1f },
            GroundType.RedCap => new GroundRecipe { Form = GroundForm.Cap, Height = 0.14f, HeadRadius = 0.065f, StemRadius = 0.012f, Cup = 0.55f, LeafLength = 0f, Lean = 0.2f, Spots = 0.7f, Stand = GroundStand.Soil, Amount = 0.25f, PatchSize = 3f, Cluster = 0.7f, Uneven = 0.9f, Stiff = 1f },
            GroundType.InkCap => new GroundRecipe { Form = GroundForm.Cap, Height = 0.15f, HeadRadius = 0.026f, StemRadius = 0.006f, Cup = 1.8f, LeafLength = 0f, Lean = 0.25f, Stand = GroundStand.Either, Amount = 0.25f, PatchSize = 3f, Cluster = 0.95f, Uneven = 0.8f, Stiff = 1f },
            GroundType.Puffball => new GroundRecipe { Form = GroundForm.Ball, Height = 0.025f, HeadRadius = 0.04f, StemRadius = 0.016f, Petals = 3, LeafLength = 0f, Lean = 0.1f, Stand = GroundStand.Either, Amount = 0.2f, PatchSize = 4f, Cluster = 0.6f, Uneven = 1f, Stiff = 1f },
            GroundType.Frostcup => new GroundRecipe { Height = 0.1f, HeadRadius = 0.042f, StemRadius = 0.003f, Petals = 6, Rings = 2, Point = 0.75f, Cup = 0.95f, Heart = 0.26f, LeafLength = 0.05f, Stand = GroundStand.Either, Amount = 0.4f, PatchSize = 5f, Cluster = 0.6f, Stiff = 0.7f },
            GroundType.Snowbead => new GroundRecipe { Form = GroundForm.Ball, Height = 0.12f, HeadRadius = 0.026f, StemRadius = 0.003f, Petals = 4, Nod = 0.75f, LeafLength = 0.05f, Stand = GroundStand.Either, Amount = 0.35f, PatchSize = 6f, Cluster = 0.7f, Stiff = 0.6f },
            GroundType.Duneflare => new GroundRecipe { Height = 0.12f, HeadRadius = 0.055f, StemRadius = 0.004f, Petals = 7, Rings = 2, Point = 1f, Cup = 0.1f, Heart = 0.18f, LeafLength = 0.04f, Stripe = 0.6f, Stand = GroundStand.Soil, Amount = 0.25f, PatchSize = 6f, Cluster = 0.5f, Stiff = 0.6f },
            GroundType.Sunspur => new GroundRecipe { Form = GroundForm.Spike, Height = 0.28f, HeadRadius = 0.03f, StemRadius = 0.004f, Petals = 5, Cup = 0.45f, LeafLength = 0.09f, Stand = GroundStand.Either, Amount = 0.35f, PatchSize = 8f, Cluster = 0.4f, Stiff = 0.5f },
            GroundType.Rainveil => new GroundRecipe { Form = GroundForm.Cap, Height = 0.22f, HeadRadius = 0.06f, StemRadius = 0.007f, Cup = 1.1f, LeafLength = 0f, Lean = 0.3f, Spots = 0.25f, Stand = GroundStand.Either, Amount = 0.35f, PatchSize = 4f, Cluster = 0.8f, Uneven = 0.9f, Stiff = 1f },
            GroundType.Tuftstar => new GroundRecipe { Height = 0.2f, HeadRadius = 0.048f, StemRadius = 0.003f, Petals = 9, Rings = 2, Point = 0.9f, Cup = -0.25f, Heart = 0.34f, LeafLength = 0.12f, Stand = GroundStand.Either, Amount = 0.35f, PatchSize = 6f, Cluster = 0.4f },
            GroundType.Mossbell => new GroundRecipe { Height = 0.17f, HeadRadius = 0.036f, Petals = 4, Point = 0.5f, Cup = 1.5f, Heart = 0.2f, Nod = 0.95f, Lean = 0.7f, LeafLength = 0.1f, Stand = GroundStand.Either, Amount = 0.35f, PatchSize = 5f, Cluster = 0.6f, Stiff = 0.4f },
            GroundType.Ashcap => new GroundRecipe { Form = GroundForm.Cap, Height = 0.12f, HeadRadius = 0.05f, StemRadius = 0.006f, Cup = 0.25f, LeafLength = 0f, Lean = 0.5f, Spots = 0.4f, Stand = GroundStand.Either, Amount = 0.45f, PatchSize = 4f, Cluster = 0.8f, Uneven = 0.9f, Stiff = 1f },
            GroundType.Paledrop => new GroundRecipe { Height = 0.26f, HeadRadius = 0.038f, StemRadius = 0.003f, Petals = 3, Point = 1f, Cup = 1.2f, Heart = 0.3f, Nod = 1f, Lean = 0.8f, LeafLength = 0f, Stand = GroundStand.Either, Amount = 0.35f, PatchSize = 7f, Cluster = 0.6f, Stiff = 0.5f },
            _ => new GroundRecipe { Height = 0.16f, HeadRadius = 0.036f, Petals = 13, Cup = 0.08f, Heart = 0.34f, LeafLength = 0.05f, Amount = 0.45f, PatchSize = 9f }
        };

        /// <summary>A plant nobody planned.</summary>
        public static GroundRecipe Invent(int seed)
        {
            TreeRng rng = new TreeRng(seed);
            GroundForm form = rng.Chance(0.45f) ? GroundForm.Flower : (GroundForm)(1 + (int)(rng.Value() * 3f) % 3);
            bool cap = form == GroundForm.Cap;
            GroundRecipe r = new GroundRecipe { Form = form };
            r.Height = cap ? rng.Range(0.06f, 0.26f) : rng.Range(0.09f, 0.36f);
            r.HeadRadius = form switch { GroundForm.Cap => rng.Range(0.025f, 0.075f), GroundForm.Spike => rng.Range(0.012f, 0.028f), GroundForm.Ball => rng.Range(0.014f, 0.035f), _ => rng.Range(0.022f, 0.055f) };
            r.StemRadius = cap ? r.HeadRadius * rng.Range(0.1f, 0.24f) : rng.Range(0.002f, 0.0045f);
            r.Petals = form == GroundForm.Flower ? 3 + (int)(rng.Value() * 11f) : 4 + (int)(rng.Value() * 6f);
            r.Rings = rng.Chance(0.4f) ? 2 : 1;
            r.Point = rng.Value();
            r.Cup = form switch { GroundForm.Cap => rng.Range(0.2f, 1.9f), GroundForm.Spike => rng.Range(0.2f, 0.8f), GroundForm.Ball => 0f, _ => rng.Range(-0.35f, 1.4f) };
            r.Heart = rng.Range(0.12f, 0.4f);
            r.Nod = cap ? 0f : rng.Chance(0.4f) ? rng.Range(0.4f, 1f) : rng.Range(0f, 0.2f);
            r.Lean = rng.Range(0.15f, 0.7f);
            r.LeafLength = cap || rng.Chance(0.2f) ? 0f : rng.Range(0.04f, 0.13f);
            r.Stripe = rng.Chance(0.4f) ? rng.Range(0.3f, 1f) : 0f;
            r.Spots = rng.Chance(0.5f) ? rng.Range(0.2f, 0.8f) : 0f;
            r.Stand = GroundStand.Either;
            r.Amount = rng.Range(0.2f, 0.45f);
            r.PatchSize = cap ? rng.Range(2.5f, 5f) : rng.Range(4f, 11f);
            r.Cluster = cap ? rng.Range(0.6f, 0.95f) : rng.Range(0.2f, 0.8f);
            r.Uneven = cap ? 0.9f : rng.Range(0.3f, 0.7f);
            r.Stiff = cap ? 1f : rng.Range(0.1f, 0.7f);
            return r;
        }

        /// <summary>Makes the whole plant <paramref name="times"/> as big, in the same proportions.</summary>
        public void Resize(float times)
        {
            Height *= times;
            HeadRadius *= times;
            StemRadius *= times;
            LeafLength *= times;
        }

        public GroundRecipe Copy() => (GroundRecipe)MemberwiseClone();
    }

    /// <summary>The colours of a ground plant. On a cap the head runs from its middle to its rim, on a spike and ball from the foot to the top.</summary>
    [Serializable]
    public struct GroundColours
    {
        public Color Foot, Middle, Rim;     // of the head
        public Color Heart;                 // or the spots of a cap
        public Color Stem;
        public Color Under;                 // the leaves, or the gills of a cap

        public static GroundColours Preset(GroundType type) => type switch
        {
            GroundType.Buttercup => Of(214, 160, 24, 238, 188, 36, 248, 212, 74, 196, 150, 30, 92, 108, 50, 82, 104, 44),
            GroundType.Clover => Of(170, 120, 120, 214, 176, 176, 236, 218, 210, 200, 150, 150, 88, 100, 54, 74, 104, 50),
            GroundType.Violet => Of(228, 214, 232, 124, 84, 164, 92, 60, 142, 226, 178, 60, 84, 92, 54, 66, 92, 46),
            GroundType.Harebell => Of(150, 158, 206, 116, 130, 200, 140, 154, 220, 226, 220, 200, 84, 92, 58, 80, 98, 54),
            GroundType.Heather => Of(110, 60, 88, 168, 92, 134, 200, 140, 168, 150, 90, 120, 92, 74, 54, 66, 76, 48),
            GroundType.Windflower => Of(206, 190, 206, 236, 230, 230, 246, 242, 238, 214, 178, 62, 104, 74, 60, 70, 100, 48),
            GroundType.CottonGrass => Of(190, 176, 150, 230, 224, 208, 246, 242, 232, 200, 190, 170, 118, 116, 66, 104, 110, 58),
            GroundType.Gazania => Of(120, 40, 24, 226, 120, 30, 244, 172, 58, 70, 38, 24, 104, 108, 66, 116, 122, 92),
            GroundType.BrownCap => Of(110, 66, 38, 144, 94, 56, 178, 130, 84, 200, 170, 130, 206, 188, 154, 196, 172, 130),
            GroundType.RedCap => Of(168, 34, 22, 190, 46, 26, 206, 88, 48, 240, 230, 208, 232, 222, 200, 236, 226, 202),
            GroundType.InkCap => Of(176, 146, 108, 206, 192, 168, 96, 84, 78, 220, 206, 180, 224, 214, 194, 92, 78, 74),
            GroundType.Puffball => Of(190, 170, 136, 226, 214, 188, 240, 232, 212, 210, 190, 160, 206, 190, 158, 200, 184, 150),
            GroundType.Frostcup => Of(92, 130, 190, 168, 204, 230, 228, 240, 246, 236, 214, 150, 96, 104, 112, 108, 128, 126),
            GroundType.Snowbead => Of(150, 176, 206, 206, 222, 234, 242, 246, 248, 190, 210, 230, 122, 78, 78, 108, 118, 104),
            GroundType.Duneflare => Of(112, 24, 40, 206, 62, 44, 246, 154, 70, 58, 24, 34, 142, 104, 74, 148, 132, 92),
            GroundType.Sunspur => Of(190, 66, 24, 230, 126, 32, 250, 204, 84, 220, 120, 40, 120, 112, 58, 126, 126, 66),
            GroundType.Rainveil => Of(84, 52, 122, 136, 88, 168, 206, 164, 210, 226, 212, 232, 194, 176, 200, 170, 120, 176),
            GroundType.Tuftstar => Of(120, 24, 88, 206, 54, 122, 244, 146, 170, 244, 206, 96, 78, 96, 52, 58, 98, 54),
            GroundType.Mossbell => Of(70, 110, 84, 130, 170, 108, 206, 220, 146, 232, 150, 110, 96, 84, 56, 56, 92, 54),
            GroundType.Ashcap => Of(40, 34, 42, 74, 60, 70, 130, 106, 108, 196, 90, 74, 122, 106, 108, 150, 60, 62),
            GroundType.Paledrop => Of(196, 180, 190, 224, 214, 216, 244, 236, 230, 170, 40, 54, 156, 134, 142, 120, 110, 110),
            _ => Of(240, 234, 214, 246, 242, 232, 248, 246, 240, 236, 184, 44, 88, 104, 52, 76, 102, 46)
        };

        /// <summary>Colours nobody planned: a head in one hue that wanders towards its rim, and a heart that stands out from it.</summary>
        public static GroundColours Invent(int seed, bool cap)
        {
            TreeRng rng = new TreeRng(seed);
            float hue = rng.Value(), drift = rng.Range(-0.12f, 0.12f), strong = rng.Range(0.3f, 0.75f), light = rng.Range(0.6f, 0.95f);
            Color stem = Color.HSVToRGB(rng.Range(0.05f, 0.26f), rng.Range(0.2f, 0.5f), rng.Range(0.34f, 0.5f));
            return new GroundColours
            {
                Foot = Color.HSVToRGB(Mathf.Repeat(hue - drift, 1f), Mathf.Min(1f, strong * 1.15f), light * 0.62f),
                Middle = Color.HSVToRGB(hue, strong, light * 0.86f),
                Rim = Color.HSVToRGB(Mathf.Repeat(hue + drift, 1f), strong * 0.6f, light),
                Heart = Color.HSVToRGB(Mathf.Repeat(hue + rng.Range(0.3f, 0.7f), 1f), rng.Range(0.25f, 0.8f), rng.Range(0.6f, 0.95f)),
                Stem = cap ? Color.Lerp(Color.HSVToRGB(hue, strong * 0.3f, 0.8f), stem, 0.3f) : stem,
                Under = cap ? Color.HSVToRGB(Mathf.Repeat(hue + drift * 2f, 1f), strong * 0.6f, light * 0.75f) : Color.HSVToRGB(rng.Range(0.16f, 0.36f), rng.Range(0.3f, 0.55f), rng.Range(0.3f, 0.46f))
            };
        }

        private static GroundColours Of(params byte[] c) => new GroundColours
        {
            Foot = At(c, 0), Middle = At(c, 1), Rim = At(c, 2), Heart = At(c, 3), Stem = At(c, 4), Under = At(c, 5)
        };

        private static Color At(byte[] c, int i) => new Color32(c[i * 3], c[i * 3 + 1], c[i * 3 + 2], 255);
    }
}
