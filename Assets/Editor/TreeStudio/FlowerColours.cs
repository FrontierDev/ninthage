using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>The colours of a species of flower, with its glow.</summary>
    public struct FlowerColours
    {
        public Color LeafDark, LeafMid, LeafLight, LeafTip;
        public Color StemDark, StemLight;
        public Color PetalFoot, PetalMid, PetalTip;
        public Color HeartDark, HeartLight, Glow;
        public float Stripe, GlowStrength, GlowSpread;

        // Petals may be bright, but stay a little broken, so that they belong to the same world as the grass and the trees.
        public static FlowerColours Preset(FlowerType type)
        {
            switch (type)
            {
                case FlowerType.Poppy:
                    return new FlowerColours
                    {
                        LeafDark = new Color32(44, 54, 34, 255), LeafMid = new Color32(64, 76, 44, 255), LeafLight = new Color32(92, 102, 58, 255), LeafTip = new Color32(118, 122, 70, 255),
                        StemDark = new Color32(62, 72, 44, 255), StemLight = new Color32(108, 114, 64, 255),
                        PetalFoot = new Color32(46, 20, 22, 255), PetalMid = new Color32(176, 44, 26, 255), PetalTip = new Color32(214, 82, 40, 255),
                        HeartDark = new Color32(30, 26, 24, 255), HeartLight = new Color32(84, 92, 56, 255)
                    };
                case FlowerType.Bluebell:
                    return new FlowerColours
                    {
                        LeafDark = new Color32(36, 52, 32, 255), LeafMid = new Color32(52, 70, 38, 255), LeafLight = new Color32(76, 94, 46, 255), LeafTip = new Color32(104, 118, 58, 255),
                        StemDark = new Color32(58, 58, 66, 255), StemLight = new Color32(96, 90, 112, 255),
                        PetalFoot = new Color32(66, 58, 132, 255), PetalMid = new Color32(92, 86, 176, 255), PetalTip = new Color32(142, 138, 212, 255),
                        HeartDark = new Color32(196, 188, 150, 255), HeartLight = new Color32(232, 226, 196, 255), Stripe = 0.3f
                    };
                case FlowerType.Lupin:
                    return new FlowerColours
                    {
                        LeafDark = new Color32(42, 56, 36, 255), LeafMid = new Color32(60, 76, 42, 255), LeafLight = new Color32(86, 102, 52, 255), LeafTip = new Color32(112, 122, 64, 255),
                        StemDark = new Color32(66, 72, 50, 255), StemLight = new Color32(112, 108, 82, 255),
                        PetalFoot = new Color32(104, 48, 116, 255), PetalMid = new Color32(142, 74, 150, 255), PetalTip = new Color32(206, 140, 186, 255),
                        HeartDark = new Color32(210, 190, 190, 255), HeartLight = new Color32(236, 220, 214, 255)
                    };
                case FlowerType.Yarrow:
                    return new FlowerColours
                    {
                        LeafDark = new Color32(50, 58, 38, 255), LeafMid = new Color32(70, 80, 48, 255), LeafLight = new Color32(98, 106, 62, 255), LeafTip = new Color32(124, 128, 76, 255),
                        StemDark = new Color32(70, 76, 48, 255), StemLight = new Color32(118, 118, 74, 255),
                        PetalFoot = new Color32(196, 170, 92, 255), PetalMid = new Color32(216, 196, 128, 255), PetalTip = new Color32(232, 220, 170, 255),
                        HeartDark = new Color32(150, 112, 40, 255), HeartLight = new Color32(206, 168, 72, 255)
                    };
                case FlowerType.Lantern:
                    return new FlowerColours
                    {
                        LeafDark = new Color32(30, 50, 48, 255), LeafMid = new Color32(42, 72, 66, 255), LeafLight = new Color32(62, 102, 88, 255), LeafTip = new Color32(104, 140, 112, 255),
                        StemDark = new Color32(50, 44, 62, 255), StemLight = new Color32(96, 84, 112, 255),
                        PetalFoot = new Color32(88, 54, 110, 255), PetalMid = new Color32(62, 72, 128, 255), PetalTip = new Color32(74, 140, 150, 255),
                        HeartDark = new Color32(230, 130, 40, 255), HeartLight = new Color32(255, 206, 110, 255), Stripe = 0.6f, Glow = new Color32(255, 150, 50, 255), GlowStrength = 1.6f, GlowSpread = 0.35f
                    };
                case FlowerType.Whorl:
                    return new FlowerColours
                    {
                        LeafDark = new Color32(40, 44, 58, 255), LeafMid = new Color32(54, 64, 76, 255), LeafLight = new Color32(74, 92, 96, 255), LeafTip = new Color32(106, 126, 118, 255),
                        StemDark = new Color32(70, 48, 66, 255), StemLight = new Color32(128, 88, 108, 255),
                        PetalFoot = new Color32(70, 30, 92, 255), PetalMid = new Color32(176, 52, 122, 255), PetalTip = new Color32(240, 150, 150, 255),
                        HeartDark = new Color32(240, 190, 90, 255), HeartLight = new Color32(255, 236, 170, 255), Glow = new Color32(255, 190, 110, 255), GlowStrength = 0.5f, GlowSpread = 0.1f
                    };
                case FlowerType.Ember:
                    return new FlowerColours
                    {
                        LeafDark = new Color32(34, 28, 28, 255), LeafMid = new Color32(54, 42, 38, 255), LeafLight = new Color32(84, 60, 48, 255), LeafTip = new Color32(126, 84, 56, 255),
                        StemDark = new Color32(40, 32, 30, 255), StemLight = new Color32(88, 64, 52, 255),
                        PetalFoot = new Color32(150, 44, 16, 255), PetalMid = new Color32(74, 30, 26, 255), PetalTip = new Color32(48, 34, 34, 255),
                        HeartDark = new Color32(230, 80, 20, 255), HeartLight = new Color32(255, 180, 70, 255), Stripe = 0.8f, Glow = new Color32(255, 84, 18, 255), GlowStrength = 2.2f, GlowSpread = 0.3f
                    };
                case FlowerType.Shard:
                    return new FlowerColours
                    {
                        LeafDark = new Color32(56, 76, 84, 255), LeafMid = new Color32(82, 106, 112, 255), LeafLight = new Color32(116, 142, 144, 255), LeafTip = new Color32(160, 182, 180, 255),
                        StemDark = new Color32(78, 96, 108, 255), StemLight = new Color32(128, 150, 160, 255),
                        PetalFoot = new Color32(70, 116, 160, 255), PetalMid = new Color32(132, 182, 208, 255), PetalTip = new Color32(218, 238, 242, 255),
                        HeartDark = new Color32(150, 210, 230, 255), HeartLight = new Color32(226, 250, 255, 255), Stripe = 0.5f, Glow = new Color32(110, 200, 255, 255), GlowStrength = 0.7f, GlowSpread = 0.3f
                    };
                case FlowerType.Horn:
                    return new FlowerColours
                    {
                        LeafDark = new Color32(32, 46, 38, 255), LeafMid = new Color32(44, 66, 48, 255), LeafLight = new Color32(66, 94, 58, 255), LeafTip = new Color32(98, 124, 70, 255),
                        StemDark = new Color32(60, 40, 44, 255), StemLight = new Color32(118, 80, 74, 255),
                        PetalFoot = new Color32(58, 24, 44, 255), PetalMid = new Color32(132, 40, 62, 255), PetalTip = new Color32(226, 122, 84, 255),
                        HeartDark = new Color32(216, 170, 80, 255), HeartLight = new Color32(250, 226, 150, 255), Stripe = 0.7f, Glow = new Color32(255, 200, 110, 255), GlowStrength = 0.4f, GlowSpread = 0f
                    };
                default:
                    return new FlowerColours
                    {
                        LeafDark = new Color32(44, 54, 30, 255), LeafMid = new Color32(62, 74, 36, 255), LeafLight = new Color32(92, 102, 46, 255), LeafTip = new Color32(120, 124, 56, 255),
                        StemDark = new Color32(58, 70, 38, 255), StemLight = new Color32(104, 116, 58, 255),
                        PetalFoot = new Color32(206, 196, 150, 255), PetalMid = new Color32(232, 226, 206, 255), PetalTip = new Color32(246, 242, 230, 255),
                        HeartDark = new Color32(176, 112, 24, 255), HeartLight = new Color32(236, 186, 60, 255)
                    };
            }
        }

        /// <summary>Colours nobody chose: petals that shift from one hue to the next, a heart that stands out from them, and green or strange leaves.</summary>
        public static FlowerColours Invent(int seed)
        {
            TreeRng rng = new TreeRng(seed);
            float hue = rng.Value(), shift = rng.Range(0.03f, 0.16f) * (rng.Chance(0.5f) ? 1f : -1f);
            float strong = rng.Range(0.3f, 0.62f), heart = hue + rng.Range(0.35f, 0.65f);
            bool green = rng.Chance(0.5f), glows = rng.Chance(0.45f);
            float leaf = green ? rng.Range(0.19f, 0.31f) : hue + rng.Range(0.3f, 0.7f), leafStrong = green ? rng.Range(0.34f, 0.48f) : rng.Range(0.15f, 0.36f);
            float stem = rng.Chance(0.5f) ? leaf : hue;
            FlowerColours c = new FlowerColours
            {
                LeafDark = Hue(leaf + 0.03f, leafStrong, 0.2f), LeafMid = Hue(leaf + 0.015f, leafStrong, 0.28f),
                LeafLight = Hue(leaf, leafStrong * 0.95f, 0.4f), LeafTip = Hue(leaf - 0.02f, leafStrong * 0.85f, 0.51f),
                StemDark = Hue(stem, 0.3f, 0.25f), StemLight = Hue(stem, 0.28f, 0.46f),
                PetalFoot = Hue(hue - shift * 1.6f, strong, rng.Range(0.28f, 0.55f)), PetalMid = Hue(hue, strong, rng.Range(0.5f, 0.74f)),
                PetalTip = Hue(hue + shift, strong * rng.Range(0.35f, 0.85f), rng.Range(0.74f, 0.9f)),
                HeartDark = Hue(heart, 0.5f, 0.5f), HeartLight = Hue(heart + 0.03f, 0.36f, 0.88f), Glow = Hue(heart, 0.55f, 1f)
            };
            c.Stripe = rng.Chance(0.4f) ? rng.Range(0.3f, 0.8f) : 0f;
            c.GlowStrength = glows ? rng.Range(0.5f, 1.8f) : 0f;
            c.GlowSpread = glows ? rng.Range(0f, 0.45f) : 0f;
            return c;
        }

        internal static Color Hue(float hue, float strength, float brightness)
        {
            float h = Mathf.Repeat(hue, 1f) * 6f;
            float Channel(float from)
            {
                float k = Mathf.Repeat(from + h, 6f);
                return brightness * (1f - strength * Mathf.Clamp01(Mathf.Min(k, 4f - k)));
            }
            return new Color(Channel(5f), Channel(3f), Channel(1f));
        }
    }
}
