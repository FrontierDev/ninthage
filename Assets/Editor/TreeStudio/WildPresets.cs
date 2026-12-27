using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>What a new invented species starts from: first the trees, then the bushes.</summary>
    public enum WildType { Parasol, Veilwood, Crosier, Capwood, Glasswood, Cinderwood, Fountain, Bramble, Thimble, Geode, Mourner }

    /// <summary>The colours of an invented plant.</summary>
    public struct WildColours
    {
        public Color LeafDark, LeafMid, LeafLight, LeafTip, BarkDark, BarkLight, Glow;
        public float GlowStrength;   // of pods, the undersides of caps, and crystals
        public float BarkGlow;       // of the cracks in the bark
    }

    /// <summary>The starting values of invented plants, and new ones nobody planned.</summary>
    public static class WildPresets
    {
        private const int TREES = 6;   // of the types

        public static bool IsBush(WildType type) => (int)type >= TREES;

        /// <summary>The shape of a type and, in <paramref name="recipe"/>, its size.</summary>
        public static WildShape Tree(WildType type, int seed, out TreeRecipe recipe)
        {
            recipe = new TreeRecipe { Archetype = TreeArchetype.Invented, Seed = seed, RootReach = 4f };
            switch (type)
            {
                case WildType.Veilwood:      // leans over, with curtains of leaves almost to the ground
                    Size(recipe, 19f, 9f, 1.05f, 0.38f, 2.3f);
                    return new WildShape { Lean = 0.35f, Limbs = 12, Outline = 0.3f, Rise = 0.75f, Curl = -0.75f, Crown = WildCrown.Veils, Leaf = WildLeaf.Coins, Flatten = 0.5f, Drop = 0.36f };
                case WildType.Crosier:       // limbs that roll up like young ferns
                    Size(recipe, 24f, 10f, 1.1f, 0.34f, 1.8f);
                    return new WildShape { Coil = 0.4f, Turns = 1.4f, Taper = 0.3f, Limbs = 10, Outline = -0.35f, Rise = 0.1f, Curl = 2.6f, Crown = WildCrown.Plumes, Leaf = WildLeaf.Blades };
                case WildType.Capwood:       // a mushroom as tall as a tree
                    Size(recipe, 20f, 7.5f, 1.25f, 0.34f, 3f);
                    recipe.RootCount = 9;
                    return new WildShape { Swell = 0.35f, Taper = 0.45f, Limbs = 9, Outline = -0.45f, Rise = 0.5f, Curl = 0.8f, Crown = WildCrown.Caps, Flatten = 0.55f };
                case WildType.Glasswood:     // crystals for leaves
                    Size(recipe, 26f, 6.5f, 1f, 0.24f, 2f);
                    return new WildShape { Taper = 0.22f, Limbs = 15, Outline = -0.8f, Rise = 0.55f, Curl = 0.35f, Crown = WildCrown.Shards };
                case WildType.Cinderwood:    // charred, wound out of three trunks, with fire in its cracks
                    Size(recipe, 21f, 8.5f, 1.5f, 0.42f, 1.9f);
                    recipe.RootReach = 5f;
                    return new WildShape { Trunks = 3, Spread = 0.25f, Coil = 0.42f, Turns = 1.1f, Taper = 0.3f, Limbs = 9, Gather = 0.3f, Outline = 0.4f, Rise = 0.7f, Curl = -1.2f, Forks = 1, Crown = WildCrown.Clouds, Leaf = WildLeaf.Blades, Flatten = 0.6f, Pods = 22, PodSize = 0.26f };
                default:                     // Parasol: a bottle of a trunk under wide flat plates
                    Size(recipe, 17f, 10.5f, 1.35f, 0.5f, 2.7f);
                    return new WildShape { Swell = 0.65f, Taper = 0.32f, Limbs = 6, Gather = 0.8f, Rise = 0.75f, Curl = -0.5f, Forks = 1, Crown = WildCrown.Discs, Leaf = WildLeaf.Coins, Flatten = 0.2f };
            }
        }

        /// <summary>The same for a bush.</summary>
        public static WildShape Bush(WildType type, int seed, out BushRecipe recipe)
        {
            recipe = new BushRecipe { Archetype = BushArchetype.Invented, Seed = seed };
            switch (type)
            {
                case WildType.Bramble:       // hoops with glowing fruit
                    Size(recipe, 2.4f, 2.6f, 0.36f, 0.2f, 13, 0.06f);
                    return new WildShape { Rise = 1.6f, Curl = -1.45f, Coil = 0.5f, Turns = 1.2f, Crown = WildCrown.Clouds, Leaf = WildLeaf.Blades, Flatten = 0.8f, Pods = 16, PodSize = 0.09f };
                case WildType.Thimble:       // a crowd of mushrooms
                    Size(recipe, 1.9f, 1.6f, 0.5f, 0.3f, 11, 0.1f);
                    return new WildShape { Rise = 1.5f, Curl = 0.5f, Crown = WildCrown.Caps, Flatten = 0.95f };
                case WildType.Geode:         // crystals out of the ground
                    Size(recipe, 2.6f, 1.9f, 0.62f, 0f, 6, 0.05f);
                    return new WildShape { Rise = 0.7f, Crown = WildCrown.Shards };
                case WildType.Mourner:       // hangs its hair
                    Size(recipe, 3.2f, 2.3f, 0.75f, 0.3f, 7, 0.08f);
                    return new WildShape { Rise = 1.3f, Curl = -0.9f, Crown = WildCrown.Veils, Leaf = WildLeaf.Coins, Flatten = 0.6f, Drop = 0.55f };
                default:                     // Fountain: plumes from one foot
                    Size(recipe, 2.5f, 2.4f, 0.62f, 0f, 10, 0.05f);
                    return new WildShape { Rise = 0.75f, Curl = -1.25f, Crown = WildCrown.Plumes };
            }
        }

        private static void Size(TreeRecipe r, float height, float crown, float trunk, float bare, float clump)
        {
            r.Height = height;
            r.CrownRadius = crown;
            r.TrunkRadius = trunk;
            r.TrunkFraction = bare;
            r.ClumpSize = clump;
        }

        private static void Size(BushRecipe r, float height, float radius, float clump, float open, int stems, float stem)
        {
            r.Height = height;
            r.Radius = radius;
            r.ClumpSize = clump;
            r.Openness = open;
            r.StemCount = stems;
            r.StemRadius = stem;
        }

        /// <summary>A tree nobody planned.</summary>
        public static WildShape InventTree(int seed, out TreeRecipe recipe)
        {
            TreeRng rng = new TreeRng(seed);
            float height = rng.Range(14f, 30f), crown = height * rng.Range(0.24f, 0.55f);
            recipe = new TreeRecipe { Archetype = TreeArchetype.Invented, Seed = seed, RootCount = 5 + (int)(rng.Value() * 5f), RootReach = rng.Range(3.5f, 5f) };
            WildShape shape = WildShape.Invent(rng, false);
            Size(recipe, height, crown, height * rng.Range(0.036f, 0.062f), rng.Range(0.18f, 0.5f), crown * (shape.Limbs > 9 ? rng.Range(0.2f, 0.28f) : rng.Range(0.25f, 0.34f)));
            shape.PodSize = recipe.ClumpSize * rng.Range(0.1f, 0.18f);
            return shape;
        }

        /// <summary>A bush nobody planned.</summary>
        public static WildShape InventBush(int seed, out BushRecipe recipe)
        {
            TreeRng rng = new TreeRng(seed);
            float height = rng.Range(0.9f, 3.6f), radius = Mathf.Clamp(height * rng.Range(0.55f, 1.3f), 0.9f, 2.8f);
            recipe = new BushRecipe { Archetype = BushArchetype.Invented, Seed = seed };
            WildShape shape = WildShape.Invent(rng, true);
            Size(recipe, height, radius, radius * rng.Range(0.2f, 0.32f), rng.Chance(0.5f) ? 0f : rng.Range(0.15f, 0.4f), 6 + (int)(rng.Value() * 8f), height * rng.Range(0.018f, 0.032f));
            shape.PodSize = recipe.ClumpSize * rng.Range(0.14f, 0.24f);
            return shape;
        }

        /// <summary>The starting colours of a type: muted, to sit with the terrain, but not the green of the known plants.</summary>
        public static WildColours Colours(WildType type)
        {
            switch (type)
            {
                case WildType.Veilwood: return Of(0x243738, 0x36504C, 0x58766B, 0x8AA18C, 0x34383A, 0x7E8580, 0x9FE0D0, 0f, 0f);
                case WildType.Crosier: return Of(0x362D48, 0x544167, 0x7B5D84, 0xAB889F, 0x2A3A34, 0x6E8C74, 0xD9A0FF, 0f, 0f);
                case WildType.Capwood: return Of(0x482F2C, 0x784D40, 0xA37358, 0xCCA681, 0x5C5244, 0xB4A68C, 0x7FD8C4, 0.4f, 0f);
                case WildType.Glasswood: return Of(0x3A4F63, 0x597C95, 0x8EB1C2, 0xD0E0E1, 0x3A4250, 0x8C98A6, 0x8FD0FF, 0.45f, 0f);
                case WildType.Cinderwood: return Of(0x291717, 0x4C221F, 0x7A3529, 0xAB5737, 0x1E1A1C, 0x4C4444, 0xFF6A1E, 1.3f, 1.3f);
                case WildType.Fountain: return Of(0x3A2D46, 0x5C415F, 0x925E71, 0xCA907C, 0x3C3234, 0x7A6660, 0xFFC890, 0f, 0f);
                case WildType.Bramble: return Of(0x1F292F, 0x2D4146, 0x49615E, 0x7A8C77, 0x2A2028, 0x68505C, 0xB4FF7A, 1.8f, 0f);
                case WildType.Thimble: return Of(0x3A3C55, 0x5A6186, 0x838BA7, 0xB7B9C6, 0x5A5850, 0xB8B4A0, 0x78B4FF, 1.1f, 0f);
                case WildType.Geode: return Of(0x4B3551, 0x79547C, 0xA783A2, 0xDDC5D4, 0x3C3640, 0x807888, 0xFF9AF0, 0.6f, 0f);
                case WildType.Mourner: return Of(0x483B24, 0x765F32, 0xA38944, 0xD0BB76, 0x3A3028, 0x80705C, 0xFFE28A, 0f, 0f);
                default: return Of(0x4A2F25, 0x764732, 0xA36A42, 0xCA985F, 0x5A4A40, 0xB09A84, 0xFFC070, 0f, 0f);
            }
        }

        private static WildColours Of(int dark, int mid, int light, int tip, int cracks, int ridges, int glow, float strength, float bark) => new WildColours
        {
            LeafDark = Hex(dark), LeafMid = Hex(mid), LeafLight = Hex(light), LeafTip = Hex(tip), BarkDark = Hex(cracks), BarkLight = Hex(ridges),
            Glow = Hex(glow), GlowStrength = strength, BarkGlow = bark
        };

        private static Color Hex(int rgb) => new Color32((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 255);

        /// <summary>Colours nobody planned that go together.</summary>
        public static WildColours InventColours(int seed)
        {
            TreeRng rng = new TreeRng(seed);
            float hue = rng.Value(), shift = rng.Range(0.02f, 0.1f) * (rng.Chance(0.5f) ? 1f : -1f), strong = rng.Range(0.18f, 0.48f), dark = rng.Range(0.22f, 0.32f);
            float bark = rng.Chance(0.5f) ? rng.Range(0.04f, 0.1f) : hue + rng.Range(0.35f, 0.65f), barkStrong = rng.Range(0.06f, 0.26f), pale = rng.Range(0.3f, 0.72f);
            return new WildColours
            {
                LeafDark = FlowerColours.Hue(hue - shift, strong, dark), LeafMid = FlowerColours.Hue(hue, strong, dark * 1.5f),
                LeafLight = FlowerColours.Hue(hue + shift, strong * 0.92f, dark * 2.2f), LeafTip = FlowerColours.Hue(hue + shift * 2.2f, strong * 0.72f, Mathf.Min(0.9f, dark * 3f)),
                BarkDark = FlowerColours.Hue(bark, barkStrong, pale * 0.45f), BarkLight = FlowerColours.Hue(bark, barkStrong * 0.8f, pale),
                Glow = FlowerColours.Hue(hue + rng.Range(0.3f, 0.7f), 0.55f, 1f), GlowStrength = rng.Chance(0.55f) ? rng.Range(0.5f, 2f) : 0f, BarkGlow = rng.Chance(0.2f) ? rng.Range(0.6f, 1.6f) : 0f
            };
        }
    }
}
