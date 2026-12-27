using System;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>One kind of flower as the Tree Studio saves it. The bark colours of other plants are the stem's colours here.</summary>
    public sealed class FlowerSpecies : PlantSpecies
    {
        internal const float LEAN = 0.7f;   // how far a patch tilts with sloping ground: 1 lies along it, 0 stays level

        public FlowerRecipe Recipe = new();
        public FlowerType Type;             // what it started from
        public Color PetalFoot, PetalMid, PetalTip;
        public Color HeartDark, HeartLight, Glow = Color.white;
        [Range(0f, 1f)] public float Stripe;
        [Range(0f, 4f)] public float GlowStrength;
        [Range(0f, 1f)] public float GlowSpread;

        public override Color Swatch => PetalMid;

        protected override Enum Origin => Type;

        /// <summary>The recipe of one patch of the species.</summary>
        public FlowerRecipe Patch(int index) => Recipe.Variant(index, Variety);

        /// <summary>Sets everything to the starting values of a type.</summary>
        public void SetType(FlowerType type)
        {
            Type = type;
            Recipe = FlowerRecipe.Preset(type, 100 + (int)type * 1000);
            ResetColours();
        }

        public override void InventShape() => Recipe = FlowerRecipe.Invent(NextSeed(Recipe.Seed));

        public override void InventColours() => SetColours(FlowerColours.Invent(NextSeed(PetalMid.GetHashCode() ^ HeartLight.GetHashCode() ^ Recipe.Seed)));

        public override void Reseed(int by) => Recipe.Seed += by;

        public override void ResetColours() => SetColours(FlowerColours.Preset(Type));

        private void SetColours(FlowerColours c)
        {
            LeafDark = c.LeafDark;
            LeafMid = c.LeafMid;
            LeafLight = c.LeafLight;
            LeafTip = c.LeafTip;
            BarkDark = c.StemDark;
            BarkLight = c.StemLight;
            PetalFoot = c.PetalFoot;
            PetalMid = c.PetalMid;
            PetalTip = c.PetalTip;
            HeartDark = c.HeartDark;
            HeartLight = c.HeartLight;
            Glow = c.Glow;
            Stripe = c.Stripe;
            GlowStrength = c.GlowStrength;
            GlowSpread = c.GlowSpread;
        }

        protected override string Settings() => Hash128.Compute(string.Join("|", TreeBaker.FLOWER_BUILD, JsonUtility.ToJson(Recipe), Variants, new Vector2(Variety, Wind).ToString("F4"),
            LeafDark, LeafMid, LeafLight, LeafTip, BarkDark, BarkLight, PetalFoot, PetalMid, PetalTip, HeartDark, HeartLight, Glow, new Vector3(Stripe, GlowStrength, GlowSpread).ToString("F4"))).ToString();
    }
}
