using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>What the rocks of the library can start from: first shapes that every land has, then ones that only this world has.</summary>
    public enum RockType { Fieldstone, Boulder, Block, Slab, Outcrop, Tor, Crag, Needle, Columns, Arch, Fangs, Shards, Ringstone, Totem }

    internal static class RockPresets
    {
        internal static bool IsInvented(RockType type) => type >= RockType.Fangs;

        internal static RockRecipe Of(RockType type, int seed)
        {
            RockRecipe r = new RockRecipe { Seed = seed, Masses = 1, Length = 0.85f, Height = 0.6f, Surface = RockSurface.Weathered };
            switch (type)
            {
                case RockType.Fieldstone:
                    r.Width = 0.9f; r.Height = 0.42f; r.Length = 0.8f; r.Masses = 1; r.Round = 0.55f; r.Square = 0.3f; r.Rough = 0.35f;
                    break;
                case RockType.Boulder:
                    r.Width = 2.8f; r.Height = 0.62f; r.Length = 0.8f; r.Masses = 2; r.Spread = 0.35f; r.Uneven = 0.8f; r.Round = 0.5f; r.Square = 0.35f; r.Rough = 0.4f;
                    r.Bed = 0.42f; r.Joint = 0.7f; r.Dip = 24f; r.Blocky = 0.15f; r.Broken = 0.1f; r.Cleft = 0.35f;
                    break;
                case RockType.Block:
                    r.Width = 3f; r.Height = 0.7f; r.Length = 0.85f; r.Masses = 3; r.Spread = 0.5f; r.Uneven = 0.7f; r.Round = 0.12f; r.Square = 0.85f; r.Rough = 0.15f; r.Lean = 0.12f;
                    r.Bed = 0.35f; r.Joint = 0.4f; r.Dip = 10f; r.Blocky = 0.35f; r.Broken = 0.3f; r.Cleft = 0.35f; r.Surface = RockSurface.Cracked;
                    break;
                case RockType.Slab:
                    r.Width = 5.5f; r.Height = 0.17f; r.Length = 0.7f; r.Masses = 3; r.Spread = 0.8f; r.Uneven = 0.5f; r.Round = 0.2f; r.Square = 0.85f; r.Rough = 0.1f; r.Lean = 0.05f;
                    r.Bed = 0.1f; r.Joint = 0.45f; r.Dip = 13f; r.Blocky = 0.4f; r.Broken = 0.3f; r.Cleft = 0.3f; r.Surface = RockSurface.Layered;
                    break;
                case RockType.Outcrop:
                    r.Width = 9f; r.Height = 0.36f; r.Length = 0.6f; r.Masses = 4; r.Spread = 0.85f; r.Uneven = 0.6f; r.Round = 0.2f; r.Square = 0.8f; r.Rough = 0.18f; r.Taper = 0.25f;
                    r.Bed = 0.16f; r.Joint = 0.34f; r.Dip = 12f; r.Blocky = 0.4f; r.Broken = 0.4f; r.Cleft = 0.4f; r.Surface = RockSurface.Layered;
                    break;
                case RockType.Tor:
                    r.Width = 6f; r.Height = 1f; r.Length = 0.7f; r.Masses = 3; r.Spread = 0.6f; r.Uneven = 0.6f; r.Round = 0.7f; r.Square = 0.75f; r.Rough = 0.15f; r.Taper = 0.15f;
                    r.Bed = 0.36f; r.Joint = 0.6f; r.Dip = 8f; r.Blocky = 0.3f; r.Broken = 0.3f; r.Cleft = 0.8f;
                    break;
                case RockType.Crag:
                    r.Width = 12f; r.Height = 0.8f; r.Length = 0.65f; r.Masses = 5; r.Spread = 0.75f; r.Uneven = 0.65f; r.Round = 0.12f; r.Square = 0.6f; r.Rough = 0.2f; r.Taper = 0.4f;
                    r.Bed = 0.24f; r.Joint = 0.22f; r.Dip = 20f; r.Blocky = 0.4f; r.Broken = 0.45f; r.Cleft = 0.35f; r.Surface = RockSurface.Cracked;
                    break;
                case RockType.Needle:
                    r.Width = 4.5f; r.Height = 2.3f; r.Length = 0.8f; r.Masses = 4; r.Spread = 0.7f; r.Uneven = 0.8f; r.Round = 0.18f; r.Square = 0.4f; r.Rough = 0.2f; r.Taper = 0.75f; r.Lean = 0.08f;
                    r.Bed = 0.45f; r.Joint = 0.4f; r.Dip = 18f; r.Blocky = 0.5f; r.Broken = 0.3f; r.Cleft = 0.3f; r.Surface = RockSurface.Cracked;
                    break;
                case RockType.Columns:
                    r.Width = 6f; r.Height = 0.62f; r.Length = 0.75f; r.Masses = 4; r.Spread = 0.8f; r.Uneven = 0.55f; r.Round = 0.08f; r.Square = 0.5f; r.Rough = 0.12f; r.Taper = 0.1f;
                    r.Bed = 3f; r.Joint = 0.2f; r.Dip = 7f; r.Blocky = 0.5f; r.Broken = 0.6f; r.Cleft = 0.45f; r.Surface = RockSurface.Cracked;
                    break;
                case RockType.Arch:
                    r.Width = 10f; r.Height = 0.7f; r.Length = 0.32f; r.Masses = 3; r.Spread = 0.45f; r.Uneven = 0.4f; r.Round = 0.4f; r.Square = 0.75f; r.Rough = 0.4f; r.Taper = 0.15f;
                    r.Bed = 0.12f; r.Joint = 0.3f; r.Dip = 5f; r.Blocky = 0.4f; r.Broken = 0.25f; r.Cleft = 0.35f; r.Hole = 0.8f; r.Surface = RockSurface.Layered;
                    break;
                case RockType.Fangs:
                    r.Width = 5f; r.Height = 1.1f; r.Length = 0.8f; r.Masses = 7; r.Spread = 1f; r.Uneven = 0.6f; r.Round = 0.25f; r.Square = 0f; r.Rough = 0.25f; r.Taper = 0.95f; r.Lean = 0.1f; r.Fan = -0.45f;
                    break;
                case RockType.Shards:
                    r.Width = 4.5f; r.Height = 0.95f; r.Length = 0.8f; r.Masses = 9; r.Spread = 1f; r.Uneven = 0.75f; r.Round = 0f; r.Square = 0.55f; r.Rough = 0f; r.Taper = 0.6f; r.Lean = 0.15f; r.Fan = 0.6f;
                    r.Surface = RockSurface.Cracked;
                    break;
                case RockType.Ringstone:
                    r.Width = 5f; r.Height = 1.15f; r.Length = 0.3f; r.Masses = 1; r.Round = 0.9f; r.Square = 0f; r.Rough = 0.3f; r.Lean = 0.08f; r.Hole = 0.75f; r.Window = 1f;
                    r.Bed = 0.4f; r.Joint = 0.4f; r.Dip = 35f; r.Blocky = 0.1f; r.Broken = 0.15f; r.Cleft = 0.25f;
                    break;
                case RockType.Totem:
                    r.Width = 2.6f; r.Height = 2.6f; r.Length = 0.95f; r.Masses = 1; r.Round = 0.8f; r.Square = 0.4f; r.Rough = 0.25f; r.Lean = 0.05f;
                    r.Bed = 0.55f; r.Joint = 1.4f; r.Dip = 6f; r.Blocky = 0.25f; r.Broken = 0.3f; r.Cleft = 0.9f;
                    break;
            }
            return r;
        }

        /// <summary>A shape nobody planned. The same seed always gives the same one.</summary>
        internal static RockRecipe Invent(int seed)
        {
            TreeRng rng = new TreeRng(seed * 17 + 3);
            float Some(float low, float high) => rng.Range(low, high);
            // Something of a shape that is known to hold together, then every number moved, some of them far.
            RockRecipe r = Of((RockType)(int)Some(0f, 13.99f), seed), other = Of((RockType)(int)Some(1f, 13.99f), seed);
            float share = Some(0.25f, 0.75f);
            float Mixed(float a, float b, float least, float most) => Mathf.Clamp(Mathf.Lerp(a, b, share) * Some(0.7f, 1.35f), least, most);
            r.Width = Mathf.Round(Mixed(r.Width, other.Width, 1f, 14f) * 10f) * 0.1f;
            r.Height = Mixed(r.Height, other.Height, 0.18f, 2.4f);
            r.Length = Mixed(r.Length, other.Length, 0.35f, 1f);
            r.Masses = Mathf.Clamp(Mathf.RoundToInt(Mixed(r.Masses, other.Masses, 1f, 9f)), 1, RockRecipe.MOST_MASSES);
            r.Spread = Mathf.Max(Mixed(r.Spread, other.Spread, 0f, 1f), r.Masses > 2 ? 0.45f : 0f);
            r.Uneven = Mixed(r.Uneven, other.Uneven, 0.2f, 0.9f);
            r.Square = Mixed(r.Square, other.Square, 0f, 1f);
            r.Round = Mixed(r.Round, other.Round, 0f, 1f);
            r.Rough = Mixed(r.Rough, other.Rough, 0f, 0.5f);
            r.Taper = Mixed(r.Taper, other.Taper, 0f, 1f);
            r.Lean = Some(0f, 1f) < 0.35f ? Some(0.15f, 0.45f) : Mixed(r.Lean, other.Lean, 0f, 0.3f);
            r.Fan = Mixed(r.Fan, other.Fan, -0.5f, 0.7f);
            r.Bed = Mixed(Mathf.Max(r.Bed, 0.15f), Mathf.Max(other.Bed, 0.15f), 0.12f, 1.2f);
            r.Joint = Mixed(Mathf.Max(r.Joint, 0.2f), Mathf.Max(other.Joint, 0.2f), 0.15f, 1.5f);
            r.Dip = Some(0f, 40f);
            r.Blocky = Mixed(r.Blocky, other.Blocky, 0f, 0.8f);
            r.Broken = Mixed(r.Broken, other.Broken, 0f, 0.6f);
            r.Cleft = Mixed(r.Cleft, other.Cleft, 0f, 1f);
            r.Hole = r.Masses <= 3 && Some(0f, 1f) < 0.3f ? Some(0.55f, 0.8f) : 0f;
            r.Window = Some(0f, 1f) < 0.5f ? 0f : 1f;
            if (r.Hole > 0f) r.Length = Mathf.Min(r.Length, 0.45f);
            r.Surface = Some(0f, 1f) < 0.5f ? r.Surface : other.Surface;
            return r;
        }
    }
}
