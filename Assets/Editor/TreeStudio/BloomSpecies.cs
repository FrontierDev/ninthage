using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>What flowers and water plants have in common: petals, hearts and a glow. The bark colours of other plants are the stem's colours here.</summary>
    public abstract class BloomSpecies : PlantSpecies
    {
        public Color PetalFoot, PetalMid, PetalTip;
        public Color HeartDark, HeartLight, Glow = Color.white;
        [Range(0f, 1f)] public float Stripe;
        [Range(0f, 4f)] public float GlowStrength;
        [Range(0f, 1f)] public float GlowSpread;

        public override Color Swatch => PetalMid;

        protected void SetColours(FlowerColours c)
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
    }
}
