using System;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>The forms every species of rock comes in: its three sizes.</summary>
    public enum RockSize { Small, Medium, Large }

    /// <summary>Which picture of cracks and chips the shader lays over a rock. The number is the slice of the picture.</summary>
    public enum RockSurface { Weathered, Layered, Cracked }

    /// <summary>
    /// A rock as numbers. A rock is one or more masses, each a lump with flat sides, grown together into one surface; beds and joints
    /// then break it into blocks that stand in or out. Lengths are shares of the width unless they say metres.
    /// </summary>
    [Serializable]
    public struct RockRecipe
    {
        public int Seed;
        public float Width;          // metres across, of the medium size
        public float Height;         // above the ground
        public float Length;         // the other way across: 1 is as long as wide, below 1 thinner
        public int Masses;           // 1..9
        public float Spread;         // how far apart the masses stand
        public float Uneven;         // 0 all masses alike .. 1 one large, the others small
        public float Square;         // 0 lumps with sides all round .. 1 blocks
        public float Round;          // 0 sharp edges .. 1 worn round
        public float Taper;          // 0 as wide at the top as at the foot .. 1 to a point
        public float Lean;           // 0 upright .. 1 far over
        public float Fan;            // the masses lean apart (above 0) or together (below 0)
        public float Bed;            // thickness of the beds, 0 for none
        public float Joint;          // from one upright joint to the next
        public float Dip;            // degrees the beds are tilted
        public float Blocky;         // 0 the joints don't show in the shape .. 1 it is made of blocks
        public float Broken;         // how far blocks stand in or out
        public float Cleft;          // how deep the joints are washed out
        public float Rough;          // lumps and dents
        public float Hole;           // 0 none .. 1 a wide opening right through
        public float Window;         // 0 the opening stands on the ground, as in an arch .. 1 it is a ring above it
        public RockSurface Surface;

        /// <summary>One rock of a species: the same kind of shape, but no two alike.</summary>
        internal RockRecipe Variant(RockSize size, int index, float variety, float step)
        {
            RockRecipe r = this;
            r.Seed = Seed + index * 7 + (int)size * 211;
            TreeRng rng = new TreeRng(r.Seed);
            float Vary(float value, float by) => value * (1f + by * variety * rng.Range(-1f, 1f));
            r.Width = Vary(Width, 0.22f) * (size == RockSize.Small ? 1f / step : size == RockSize.Large ? step : 1f);
            r.Height = Vary(Height, 0.22f);
            r.Length = Vary(Length, 0.18f);
            r.Masses = Mathf.Clamp(Mathf.RoundToInt(Vary(Masses, 0.3f) * (size == RockSize.Small ? 0.7f : size == RockSize.Large ? 1.25f : 1f)), 1, MOST_MASSES);
            r.Spread = Vary(Spread, 0.2f);
            r.Lean = Vary(Lean, 0.5f);
            r.Taper = Mathf.Clamp01(Vary(Taper, 0.25f));
            r.Dip = Vary(Dip, 0.4f);
            // A large rock has more beds and joints, not thicker ones.
            float finer = size == RockSize.Large ? 0.72f : size == RockSize.Small ? 1.25f : 1f;
            r.Bed = Vary(Bed, 0.2f) * finer;
            r.Joint = Vary(Joint, 0.2f) * finer;
            return r;
        }

        internal const int MOST_MASSES = 9;

        /// <summary>How far the rock goes down into the ground, in metres, so that it can stand on a slope.</summary>
        internal float Sunk => Width * 0.5f * Mathf.Max(Length, 1f) * 0.45f + 0.1f;
    }
}
