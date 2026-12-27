using System;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>What an invented tree or bush has beside the recipe and colours that known ones have too.</summary>
    [Serializable]
    public sealed class WildGrowth
    {
        private static readonly string[] STARTS = { "Mor", "Vel", "Thal", "Os", "Nyr", "Quel", "Bran", "Ith", "Sael", "Dror", "Lum", "Kes", "Ar", "Fen", "Ul", "Zir" };
        private static readonly string[] MIDDLES = { "a", "e", "i", "o" };
        private static readonly string[] ENDS = { "len", "wyn", "dra", "th", "mere", "rosk", "vane", "lis", "nor", "sil", "tarn" };

        public WildType Type;                          // what it started from
        public WildShape Shape = new();
        public Color Glow = Color.white;
        [Range(0f, 4f)] public float GlowStrength;     // of fruit, crystals and the undersides of caps
        [Range(0f, 4f)] public float BarkGlow;         // of the cracks in the bark

        /// <summary>A name for a plant nobody planned.</summary>
        internal static string Name(int seed)
        {
            var rng = new TreeRng(seed);
            string Pick(string[] from) => from[(int)(rng.Value() * from.Length)];
            return Pick(STARTS) + Pick(MIDDLES) + Pick(ENDS);
        }
    }
}
