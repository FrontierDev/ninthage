using System;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>One kind of water plant as the Tree Studio saves it, and where beside, on or under water it may stand.</summary>
    public sealed class WaterSpecies : BloomSpecies
    {
        internal const float LEAN = 0.5f;   // how far a patch tilts with a sloping bed or bank: 1 lies along it, 0 stays level. Floating ones never tilt
        private const float ROOM = 1.2f;    // how much deeper than its height the water over a submerged plant is at least

        public WaterRecipe Recipe = new();
        public WaterType Type;              // what it started from
        public WaterHabit Habit;
        public float LeastDepth, MostDepth; // metres of water it stands in
        public WaterFlow MostFlow = WaterFlow.Slow;   // the fastest water it bears
        public bool Trails;                 // whether its +X points downstream, for plants that a stream combs out

        protected override Enum Origin => Type;

        /// <summary>The recipe of one patch of the species.</summary>
        public WaterRecipe Plant(int index) => Recipe.Variant(index, Variety);

        /// <summary>Sets everything to the starting values of a type.</summary>
        public void SetType(WaterType type)
        {
            Type = type;
            Recipe = WaterRecipe.Preset(type, 100 + (int)type * 1000);
            Trails = type == WaterType.Crowfoot;
            (Habit, LeastDepth, MostDepth, MostFlow) = Usual(type);
            ResetColours();
        }

        /// <summary>Where a type starts out: its place, the least and most metres of water, and the fastest water.</summary>
        internal static (WaterHabit Habit, float Least, float Most, WaterFlow Flow) Usual(WaterType type) => type switch
        {
            WaterType.Bulrush => (WaterHabit.Emergent, 0.05f, 0.6f, WaterFlow.Still),
            WaterType.Rush => (WaterHabit.Margin, 0f, 0.1f, WaterFlow.Fast),
            WaterType.Butterbur => (WaterHabit.Bank, 0f, 0f, WaterFlow.Fast),
            WaterType.Marigold => (WaterHabit.Margin, 0f, 0.1f, WaterFlow.Slow),
            WaterType.Waterlily => (WaterHabit.Floating, 0.4f, 2f, WaterFlow.Still),
            WaterType.Crowfoot => (WaterHabit.Submerged, 0.4f, 1.5f, WaterFlow.Fast),
            WaterType.Eelgrass => (WaterHabit.Submerged, 1.2f, 4f, WaterFlow.Slow),
            WaterType.Lampreed => (WaterHabit.Emergent, 0.05f, 0.8f, WaterFlow.Slow),
            WaterType.Dewcup => (WaterHabit.Bank, 0f, 0f, WaterFlow.Fast),
            WaterType.Moonpad => (WaterHabit.Floating, 0.8f, 4f, WaterFlow.Still),
            WaterType.Veilweed => (WaterHabit.Submerged, 2.5f, 8f, WaterFlow.Slow),
            WaterType.Murkfan => (WaterHabit.Submerged, 1.4f, 6f, WaterFlow.Slow),
            WaterType.Chimney => (WaterHabit.Submerged, 0.9f, 8f, WaterFlow.Slow),
            _ => (WaterHabit.Emergent, 0.05f, 0.9f, WaterFlow.Slow)
        };

        /// <summary>Moves it to another place in or beside the water, with the depths that are usual there.</summary>
        public void SetHabit(WaterHabit habit)
        {
            var floated = Habit == WaterHabit.Floating;
            Habit = habit;
            Trails &= habit == WaterHabit.Submerged;
            if (habit == WaterHabit.Floating)
            {
                Recipe.Form = WaterForm.Pads;   // only pads can lie on water
                Recipe.Height = 0.02f;
                Recipe.Lean = 0f;
                if (Recipe.Hang <= 0f) Recipe.Hang = 1.5f;
            }
            else if (floated)
            {
                Recipe.Height = Mathf.Max(0.3f, Recipe.LeafLength * 2f);
                Recipe.Hang = 0f;
            }
            (LeastDepth, MostDepth) = habit switch
            {
                WaterHabit.Bank => (0f, 0f),
                WaterHabit.Margin => (0f, 0.1f),
                WaterHabit.Emergent => (0.05f, Mathf.Clamp(Recipe.Height * 0.35f, 0.1f, 1f)),
                WaterHabit.Floating => (0.4f, 3f),
                _ => (Deep(), Deep() + 3f)
            };
        }

        /// <summary>Sets the depths, and keeps them in order.</summary>
        public void SetDepths(float least, float most)
        {
            (LeastDepth, MostDepth) = least != LeastDepth ? (least, Mathf.Max(least, most)) : (Mathf.Min(least, most), most);
        }

        // Deep enough that it does not reach the surface.
        private float Deep() => Mathf.Ceil(Recipe.Height * ROOM * 10f) / 10f;

        public override void Invent()
        {
            SetHabit((WaterHabit)(NextSeed(Recipe.Seed) % Enum.GetValues(typeof(WaterHabit)).Length));
            base.Invent();
        }

        /// <summary>Another shape for the same place in or beside the water.</summary>
        public override void InventShape()
        {
            Recipe = WaterRecipe.Invent(NextSeed(Recipe.Seed), Habit);
            if (Habit == WaterHabit.Submerged) SetDepths(Mathf.Max(LeastDepth, Deep()), MostDepth);
        }

        public override void InventColours() => SetColours(FlowerColours.Invent(NextSeed(PetalMid.GetHashCode() ^ HeartLight.GetHashCode() ^ Recipe.Seed)));

        public override void Reseed(int by) => Recipe.Seed += by;

        public override void ResetColours() => SetColours(WaterColours.Preset(Type));

        // Depth, flow and trailing are read when a tile is baked, so changing them leaves the prefabs as they are.
        protected override string Settings() => Hash128.Compute(string.Join("|", TreeBaker.WATER_BUILD, JsonUtility.ToJson(Recipe), Habit, Variants, new Vector2(Variety, Wind).ToString("F4"),
            LeafDark, LeafMid, LeafLight, LeafTip, BarkDark, BarkLight, PetalFoot, PetalMid, PetalTip, HeartDark, HeartLight, Glow, new Vector3(Stripe, GlowStrength, GlowSpread).ToString("F4"))).ToString();
    }
}
