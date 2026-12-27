using System;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>One kind of rock as the Tree Studio saves it. It comes in three sizes, and has no colours: it wears those of the place it stands in.</summary>
    public sealed class RockSpecies : StudioEntry
    {
        internal const float USUAL_STEP = 2f, USUAL_OVERGROWN = 0.3f;

        private static readonly Color KNOWN = new Color32(134, 130, 122, 255), INVENTED = new Color32(122, 128, 156, 255);

        public RockType Type;
        public bool Invented;                                     // exists only in this world
        public RockRecipe Recipe;                                 // of the medium size
        public RockRecipe Start;                                  // the recipe it began with, which the sliders go back to
        [Range(1.3f, 3.5f)] public float Step = USUAL_STEP;       // the large size is so many times the medium one, and that so many times the small one
        [Range(0f, 1f)] public float Overgrown = USUAL_OVERGROWN;

        protected override Enum Origin => Type;

        public override Color Swatch => Invented ? INVENTED : KNOWN;

        /// <summary>The recipe of one rock of the species.</summary>
        internal RockRecipe Rock(RockSize size, int index) => Recipe.Variant(size, index, Variety, Step);

        /// <summary>Sets everything to the starting values of a type.</summary>
        internal void SetType(RockType type)
        {
            Type = type;
            Invented = RockPresets.IsInvented(type);
            Recipe = Start = RockPresets.Of(type, 100 + (int)type * 1000);
        }

        public override void InventShape()
        {
            Invented = true;
            Recipe = Start = RockPresets.Invent(NextSeed(Recipe.Seed));
        }

        public override void Reseed(int by) => Recipe.Seed += by;

        protected override string Settings() =>
            Hash128.Compute(string.Join("|", TreeBaker.ROCK_BUILD, JsonUtility.ToJson(Recipe), Variants, new Vector3(Variety, Step, Overgrown).ToString("F4"))).ToString();
    }
}
