using System;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>What grows at the ends of an invented plant's limbs.</summary>
    public enum WildCrown { Clouds, Discs, Plumes, Veils, Caps, Shards }

    /// <summary>The leaves that clouds and discs are made of.</summary>
    public enum WildLeaf { Coins, Blades }

    /// <summary>
    /// What makes an invented plant differ from a known one: how its trunk winds, how its limbs bend and what grows on them. Height,
    /// width and the like are in the recipe it belongs to. Every mixture of these numbers grows.
    /// </summary>
    [Serializable]
    public sealed class WildShape
    {
        public int Trunks = 1;          // from one foot
        public float Spread;            // how far they lean apart, 0 winds them round each other
        public float Coil;              // how wide the trunk winds, 0 is straight
        public float Turns = 1.5f;      // and how often
        public float Lean;              // how far the top hangs over to one side
        public float Swell;             // how thick the belly of the trunk is
        public float Taper = 0.35f;     // thickness of the trunk at its top, against its foot

        public int Limbs = 9;
        public float Gather;            // 0 spreads the limbs over the whole crown, 1 starts all of them at the top
        public float Outline;           // -1 has its longest limbs at the bottom, 1 at the top
        public float Rise = 0.4f;       // the limbs start downward below 0, level at 0, steeply above
        public float Curl;              // and bend up on their way above 0, down below it. Beyond 2 they roll up
        public int Forks;               // how many times each limb divides

        public WildCrown Crown = WildCrown.Clouds;
        public WildLeaf Leaf = WildLeaf.Coins;
        public float Flatten = 0.7f;    // height of a mass of leaves or a cap against its radius
        public float Drop = 0.3f;       // length of veils, as a share of the plant's height
        public int Pods;                // glowing fruit under the crown
        public float PodSize = 0.2f;    // metres, their radius

        public WildShape Copy() => (WildShape)MemberwiseClone();

        /// <summary>The same plant when it is young: fewer limbs, no fruit.</summary>
        public WildShape Young()
        {
            WildShape young = Copy();
            young.Limbs = Mathf.Max(3, Mathf.RoundToInt(Limbs * 0.55f));
            young.Forks = Mathf.Min(Forks, 1);
            young.Swell *= 0.4f;
            young.Pods = 0;
            return young;
        }

        /// <summary>A shape nobody planned that holds together. Trees have a trunk, bushes only stems from the ground.</summary>
        internal static WildShape Invent(TreeRng rng, bool bush)
        {
            WildCrown crown = (WildCrown)(int)(rng.Value() * 6f);
            bool gathered = rng.Chance(0.4f), winds = rng.Chance(0.4f);
            WildShape w = new WildShape
            {
                Trunks = rng.Chance(0.7f) ? 1 : 2 + (int)(rng.Value() * 2f), Spread = rng.Chance(0.5f) ? rng.Range(0.2f, 0.8f) : 0f,
                Coil = winds ? rng.Range(0.25f, 0.8f) : 0f, Turns = rng.Range(0.8f, 2.6f), Lean = rng.Chance(0.35f) ? rng.Range(0.2f, 0.8f) : 0f,
                Swell = rng.Chance(0.35f) ? rng.Range(0.3f, 1.2f) : 0f, Taper = rng.Range(0.2f, 0.5f),
                Limbs = 5 + (int)(rng.Value() * 9f), Gather = gathered ? rng.Range(0.75f, 1f) : rng.Range(0f, 0.4f), Outline = rng.Range(-0.9f, 0.9f),
                Rise = gathered ? rng.Range(0.3f, 1.4f) : rng.Range(-0.2f, 0.9f), Curl = rng.Chance(0.2f) ? rng.Range(1.6f, 2.8f) : rng.Range(-0.9f, 0.9f),
                Forks = gathered && rng.Chance(0.6f) ? 1 : 0, Crown = crown, Leaf = rng.Chance(0.55f) ? WildLeaf.Coins : WildLeaf.Blades,
                Flatten = crown == WildCrown.Caps ? rng.Range(0.3f, 1.1f) : crown == WildCrown.Discs ? rng.Range(0.16f, 0.3f) : rng.Range(0.55f, 1.4f),
                Drop = rng.Range(0.15f, bush ? 0.6f : 0.4f), Pods = rng.Chance(0.3f) ? 5 + (int)(rng.Value() * 14f) : 0
            };
            if (w.Trunks > 1 && w.Spread <= 0f) w.Coil = Mathf.Max(w.Coil, 0.25f);   // wound round each other, so they have to wind
            return w;
        }
    }
}
