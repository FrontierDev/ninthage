using System;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>The forms every wood comes in. Each is a tab of the studio.</summary>
    public enum LogForm { Broken, Hollow, Sawn, Stump, Pile }

    /// <summary>What a wood starts from: the trees of the studio, and wood that has lain in water or sun.</summary>
    public enum LogType { Broadleaf, Fir, Pine, Driftwood, Parasol, Veilwood, Crosier, Capwood, Glasswood, Cinderwood }

    /// <summary>How the outside looks close up. Must match the pictures of <see cref="WoodRelief"/>.</summary>
    public enum LogBark { Furrowed, Plated, Bare }

    /// <summary>
    /// The shape of the logs of one wood, in numbers. Lengths are in metres. A log lies along its own X axis, with the thick end at -X;
    /// a stump stands on its foot.
    /// </summary>
    [Serializable]
    public struct LogRecipe
    {
        internal const int MOST_STACKED = 10;

        public int Seed;
        public float Thickness;      // across the thick end of a broken log
        public float Length;         // of a broken log
        public float Taper;          // how much thinner the other end is, as a share
        public float Bend;           // 0 straight .. 1 a wide bow
        public float Coil;           // 0 none .. 1 wound like a spring
        public float Lumpy;          // swellings and dents
        public float Ridged;         // ridges along it
        public float Twist;          // how far the ridges wind round it
        public bool Faceted;         // six flat sides with sharp edges, like a crystal
        public int Stubs;            // what is left of its branches
        public float StubLength;     // in thicknesses
        public float Ragged;         // how far splinters stick out where it broke
        public float Bore;           // the hole through a hollow one, as a share of its thickness
        public float HollowSize;     // how many times thicker a hollow one is
        public float StumpHeight;    // in thicknesses
        public float Flare;          // how far a stump spreads into its roots
        public int Roots;
        public int Stacked;          // logs in a pile
        public int Fungi;            // shelves of fungus on each log and stump
        public float FungusSize;     // metres
        public LogBark Bark;

        /// <summary>One log of a wood: the same kind, but no two alike.</summary>
        internal LogRecipe Variant(LogForm form, int index, float variety)
        {
            LogRecipe r = this;
            r.Seed = Seed + index * 7 + (int)form * 211;
            TreeRng rng = new TreeRng(r.Seed);
            float Vary(float value, float by) => value * Mathf.Max(0.25f, 1f + by * variety * rng.Range(-1f, 1f));
            r.Thickness = Vary(Thickness, 0.28f);
            r.Length = Vary(Length, 0.35f);
            r.Bend = Vary(Bend, 0.8f);
            r.Taper = Mathf.Clamp(Vary(Taper, 0.4f), 0f, 0.8f);
            r.StumpHeight = Vary(StumpHeight, 0.4f);
            r.Flare = Vary(Flare, 0.25f);
            r.Roots = Mathf.Max(3, Mathf.RoundToInt(Vary(Roots, 0.25f)));
            r.Stubs = Mathf.RoundToInt(Vary(Stubs, 0.5f));
            r.Fungi = Mathf.RoundToInt(Vary(Fungi, 0.7f));
            r.Stacked = Mathf.Clamp(Mathf.RoundToInt(Vary(Stacked, 0.35f)), 2, MOST_STACKED);
            switch (form)
            {
                case LogForm.Hollow:
                    r.Thickness *= HollowSize;
                    r.Length *= 0.85f;
                    r.Stubs = Mathf.Min(r.Stubs, 2);
                    break;
                case LogForm.Sawn:
                    r.Length *= 0.6f;
                    r.Bend *= 0.5f;
                    r.Stubs = 0;
                    r.Ragged = 0f;
                    break;
                case LogForm.Stump:
                    r.Thickness *= 1.35f;
                    if (index % 2 == 0) r.Ragged = 0f;   // every other one was felled, the rest broke off
                    break;
                case LogForm.Pile:
                    r.Thickness *= 0.55f;
                    r.Length *= 0.6f;
                    r.Bend *= 0.25f;
                    r.Lumpy *= 0.5f;
                    r.Coil = 0f;
                    r.Stubs = 0;
                    r.Ragged = 0f;
                    r.Fungi = Mathf.Min(r.Fungi, 2);
                    break;
            }
            return r;
        }

        /// <summary>How far a lying log is sunk into the ground. The floor of a hollow one is level with the ground, so that players can walk in.</summary>
        internal float Sunk(LogForm form) => form == LogForm.Hollow ? Thickness * 0.5f * (1f - Bore) + 0.02f : Thickness * (form == LogForm.Pile ? 0.1f : 0.17f);

        /// <summary>How far a stump goes down, so that it can stand on a slope.</summary>
        internal float StumpFoot => Thickness * 0.45f;
    }
}
