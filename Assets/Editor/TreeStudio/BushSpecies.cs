using System;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>One kind of bush as the Tree Studio saves it.</summary>
    public sealed class BushSpecies : PlantSpecies
    {
        private const float UPRIGHT_LEAN = 0.35f;
        private const float STANDS_FROM = 0.15f;   // an invented bush with a more open foot than this stands on its stems

        public BushRecipe Recipe = new();
        public WildGrowth Wild = new();            // of invented bushes only

        public override WildGrowth Invented => Recipe.Archetype == BushArchetype.Invented ? Wild : null;

        protected override Enum Origin => Invented != null ? Wild.Type : Recipe.Archetype;

        /// <summary>The recipe its type starts from.</summary>
        internal BushRecipe Normal
        {
            get
            {
                if (Invented == null) return BushRecipe.Preset(Recipe.Archetype, 0);
                WildPresets.Bush(Wild.Type, 0, out var recipe);
                return recipe;
            }
        }

        /// <summary>The same for the shape of an invented bush.</summary>
        internal WildShape NormalShape => WildPresets.Bush(Wild.Type, 0, out _);

        /// <summary>How far a bush leans with sloping ground: 1 lies along it, 0 stays upright. Bushes that sit on the ground lie along it.</summary>
        public float Lean => Recipe.Archetype == BushArchetype.Thicket || Invented != null && Recipe.Openness > STANDS_FROM ? UPRIGHT_LEAN : 1f;

        /// <summary>The recipe of one bush of the species.</summary>
        public BushRecipe Bush(int index)
        {
            Recipe.Wild = Invented?.Shape;
            return Recipe.Variant(index, Variety);
        }

        /// <summary>Sets everything to the starting values of a type.</summary>
        public void SetType(BushArchetype type)
        {
            Recipe = BushRecipe.Preset(type, 100 + (int)type * 1000);
            ResetColours();
        }

        /// <summary>The same for an invented bush.</summary>
        public void SetType(WildType type)
        {
            Wild = new WildGrowth { Type = type, Shape = WildPresets.Bush(type, 10000 + (int)type * 1000, out Recipe) };
            ResetColours();
        }

        public override void InventShape() => Wild.Shape = WildPresets.InventBush(NextSeed(Recipe.Seed), out Recipe);

        public override void InventColours() => Paint(WildPresets.InventColours(NextSeed(LeafMid.GetHashCode() ^ BarkLight.GetHashCode() ^ Recipe.Seed)));

        public override void Reseed(int by) => Recipe.Seed += by;

        // Set against the grass they stand in and the trees behind them.
        public override void ResetColours()
        {
            if (Invented != null)
            {
                Paint(WildPresets.Colours(Wild.Type));
                return;
            }
            switch (Recipe.Archetype)
            {
                case BushArchetype.Thicket:
                    LeafDark = new Color32(50, 56, 28, 255);
                    LeafMid = new Color32(74, 80, 34, 255);
                    LeafLight = new Color32(108, 110, 44, 255);
                    LeafTip = new Color32(140, 136, 56, 255);
                    BarkDark = new Color32(58, 50, 42, 255);
                    BarkLight = new Color32(128, 114, 96, 255);
                    break;
                case BushArchetype.Scrub:
                    LeafDark = new Color32(40, 50, 36, 255);
                    LeafMid = new Color32(58, 68, 46, 255);
                    LeafLight = new Color32(82, 92, 58, 255);
                    LeafTip = new Color32(110, 116, 74, 255);
                    BarkDark = new Color32(50, 42, 38, 255);
                    BarkLight = new Color32(108, 92, 80, 255);
                    break;
                default:
                    LeafDark = new Color32(42, 52, 30, 255);
                    LeafMid = new Color32(60, 72, 36, 255);
                    LeafLight = new Color32(90, 102, 46, 255);
                    LeafTip = new Color32(122, 128, 58, 255);
                    BarkDark = new Color32(50, 43, 37, 255);
                    BarkLight = new Color32(112, 98, 84, 255);
                    break;
            }
        }

        protected override string Settings() => Hash128.Compute(string.Join("|", TreeBaker.BUSH_BUILD, JsonUtility.ToJson(Recipe), Variants, new Vector2(Variety, Wind).ToString("F4"),
            LeafDark, LeafMid, LeafLight, LeafTip, BarkDark, BarkLight)).ToString();
    }
}
