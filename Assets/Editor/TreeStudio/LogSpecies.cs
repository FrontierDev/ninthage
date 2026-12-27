using System;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>The logs of one wood as the Tree Studio saves them. Every wood comes as broken, hollow and sawn logs, stumps and piles.</summary>
    public sealed class LogSpecies : StudioEntry
    {
        public LogType Type;
        public bool Invented;                   // exists only in this world
        public LogRecipe Recipe;                // of a broken log
        public LogRecipe Start;                 // the recipe it began with, which the sliders go back to
        public Color BarkDark, BarkLight, Wood, Moss, Fungus, Glow = Color.white;
        [Range(0f, 1f)] public float BarkLost, Mossy;
        [Range(0f, 4f)] public float CrackGlow, FungusGlow;

        protected override Enum Origin => Type;

        public override Color Swatch => Recipe.Bark == LogBark.Bare ? Wood : BarkLight;

        /// <summary>The recipe of one log of the wood.</summary>
        internal LogRecipe Log(LogForm form, int index) => Recipe.Variant(form, index, Variety);

        /// <summary>Sets everything to the starting values of a type.</summary>
        internal void SetType(LogType type)
        {
            Type = type;
            Invented = LogPresets.IsInvented(type);
            Recipe = Start = LogPresets.Of(type, 100 + (int)type * 1000);
            ResetColours();
        }

        public override void InventShape()
        {
            Invented = true;
            Recipe = Start = LogPresets.Invent(NextSeed(Recipe.Seed));
        }

        internal void InventColours() => Paint(LogPresets.InventColours(NextSeed(BarkLight.GetHashCode() ^ Wood.GetHashCode() ^ Recipe.Seed)));

        public override void Invent()
        {
            InventShape();
            InventColours();
        }

        internal void ResetColours() => Paint(LogPresets.Colours(Type));

        public override void Reseed(int by) => Recipe.Seed += by;

        private void Paint(LogColours c)
        {
            BarkDark = c.BarkDark;
            BarkLight = c.BarkLight;
            Wood = c.Wood;
            Moss = c.Moss;
            Fungus = c.Fungus;
            Glow = c.Glow;
            BarkLost = c.BarkLost;
            Mossy = c.Mossy;
            CrackGlow = c.CrackGlow;
            FungusGlow = c.FungusGlow;
        }

        protected override string Settings() => Hash128.Compute(string.Join("|", TreeBaker.LOG_BUILD, JsonUtility.ToJson(Recipe), Variants, Variety.ToString("F4"),
            BarkDark, BarkLight, Wood, Moss, Fungus, Glow, new Vector4(BarkLost, Mossy, CrackGlow, FungusGlow).ToString("F4"))).ToString();
    }
}
