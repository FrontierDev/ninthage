using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>What every kind of plant the studio saves has in common: its colours and its wind.</summary>
    public abstract class PlantSpecies : StudioEntry
    {
        public Color LeafDark, LeafMid, LeafLight, LeafTip;
        public Color BarkDark, BarkLight;
        [Range(0f, 1f)] public float Wind = 0.35f;

        /// <summary>What an invented tree or bush has beside its recipe. Null for known ones.</summary>
        public virtual WildGrowth Invented => null;

        public override Color Swatch => LeafTip;

        /// <summary>Sets only the colours to the starting values of its type.</summary>
        public abstract void ResetColours();

        /// <summary>Other colours that nobody planned.</summary>
        public abstract void InventColours();

        public sealed override void Invent()
        {
            InventShape();
            InventColours();
        }

        /// <summary>Gives an invented tree or bush all its colours.</summary>
        protected void Paint(WildColours colours)
        {
            LeafDark = colours.LeafDark;
            LeafMid = colours.LeafMid;
            LeafLight = colours.LeafLight;
            LeafTip = colours.LeafTip;
            BarkDark = colours.BarkDark;
            BarkLight = colours.BarkLight;
            Invented.Glow = colours.Glow;
            Invented.GlowStrength = colours.GlowStrength;
            Invented.BarkGlow = colours.BarkGlow;
        }

        protected sealed override string AllSettings() =>
            Invented == null ? Settings() : Hash128.Compute(string.Join("|", TreeBaker.WILD_BUILD, Settings(), JsonUtility.ToJson(Invented))).ToString();
    }
}
