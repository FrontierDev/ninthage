using System;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>
    /// One kind of ground flower or mushroom. It has no prefabs: saving writes it into the table the grass renderer draws from, with
    /// the biomes it grows in.
    /// </summary>
    public sealed class GroundSpecies : StudioEntry
    {
        public const int BUILD = 1;   // raise it when the numbers in the table mean something else, so every kind counts as unsaved

        public GroundType Type;
        public GroundRecipe Recipe = new();
        public GroundColours Colours;
        [SerializeField, HideInInspector] private int _shapeSeed = 1, _lookSeed = 1;

        protected override Enum Origin => Type;

        public override Color Swatch => Colours.Middle;

        /// <summary>Sets everything to the starting values of a type.</summary>
        internal void SetType(GroundType type)
        {
            Type = type;
            Recipe = GroundRecipe.Preset(type);
            Colours = GroundColours.Preset(type);
            _shapeSeed = _lookSeed = 1 + (int)type * 1000;
        }

        internal void ResetColours() => Colours = GroundColours.Preset(Type);

        public override void InventShape()
        {
            _shapeSeed = NextSeed(_shapeSeed);
            var stand = Recipe.Stand;
            var cap = Recipe.Form == GroundForm.Cap;
            Recipe = GroundRecipe.Invent(_shapeSeed);
            Recipe.Stand = stand;
            // The colour under a cap is that of gills, and otherwise that of leaves.
            if (cap != (Recipe.Form == GroundForm.Cap)) InventColours();
        }

        internal void InventColours()
        {
            _lookSeed = NextSeed(_lookSeed);
            Colours = GroundColours.Invent(_lookSeed, Recipe.Form == GroundForm.Cap);
        }

        public override void Invent()
        {
            Recipe.Stand = GroundStand.Either;
            InventShape();
            InventColours();
        }

        public override void Reseed(int by)
        {
            _shapeSeed += by;
            _lookSeed += by;
        }

        /// <summary>The kind as the shaders read it (FloraRead in GroundFlora.hlsl).</summary>
        internal void Pack(Vector4[] into, int at)
        {
            var r = Recipe;
            into[at] = new Vector4((int)r.Form, r.Height, r.HeadRadius, r.StemRadius);
            into[at + 1] = new Vector4(r.Petals, r.Point, r.Cup, r.Heart);
            into[at + 2] = new Vector4(r.Rings, r.Nod, r.Lean, r.LeafLength);
            into[at + 3] = Pack(Colours.Foot, r.Stripe);
            into[at + 4] = Pack(Colours.Middle, r.Spots);
            into[at + 5] = Pack(Colours.Rim, 0f);
            into[at + 6] = Pack(Colours.Heart, r.Amount);
            into[at + 7] = Pack(Colours.Stem, r.PatchSize);
            into[at + 8] = Pack(Colours.Under, 0f);
            into[at + 9] = new Vector4((int)r.Stand, r.Cluster, r.Uneven, r.Stiff);
        }

        private static Vector4 Pack(Color colour, float w)
        {
            var linear = colour.linear;
            return new Vector4(linear.r, linear.g, linear.b, w);
        }

        protected override string Settings()
        {
            var numbers = new Vector4[GroundRecipe.STRIDE];
            Pack(numbers, 0);
            return Hash128.Compute(string.Join("|", BUILD, string.Join(";", Array.ConvertAll(numbers, v => v.ToString("F4"))), string.Join(";", Homes.Biomes))).ToString();
        }
    }
}
