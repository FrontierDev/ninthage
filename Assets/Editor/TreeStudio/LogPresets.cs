using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>What a wood is painted in.</summary>
    internal struct LogColours
    {
        public Color BarkDark, BarkLight, Wood, Moss, Fungus, Glow;
        public float BarkLost;        // 0 all of the bark is there .. 1 none
        public float Mossy;           // 0 none .. 1 all over the top
        public float CrackGlow;       // deep in the furrows
        public float FungusGlow;
    }

    /// <summary>The woods the studio starts with, and ones that nobody planned. Lying logs are half as thick as the trunks of their trees or less; hollow ones are as thick.</summary>
    internal static class LogPresets
    {
        private const int TYPES = 10;

        internal static bool IsInvented(LogType type) => type >= LogType.Parasol;

        /// <summary>What a type is called in the library. Trees have the plain names.</summary>
        internal static string Name(LogType type) => type == LogType.Driftwood ? "Driftwood" : $"{type} log";

        internal static LogRecipe Of(LogType type, int seed)
        {
            LogRecipe r = new LogRecipe
            {
                Seed = seed, Thickness = 1.1f, Length = 7f, Taper = 0.25f, Bend = 0.25f, Lumpy = 0.35f, Ridged = 0.1f, Stubs = 3, StubLength = 0.7f, Ragged = 0.6f, Bore = 0.76f, HollowSize = 2f,
                StumpHeight = 0.55f, Flare = 0.6f, Roots = 5, Stacked = 6, Fungi = 3, FungusSize = 0.2f
            };
            switch (type)
            {
                case LogType.Broadleaf:
                    r.Thickness = 1.25f; r.Bend = 0.4f; r.Lumpy = 0.5f; r.HollowSize = 2.3f; r.Bore = 0.8f; r.Fungi = 4;
                    break;
                case LogType.Fir:
                    r.Thickness = 0.9f; r.Length = 9f; r.Taper = 0.3f; r.Bend = 0.08f; r.Lumpy = 0.12f; r.Ridged = 0f; r.Stubs = 6; r.StubLength = 0.45f; r.Fungi = 2; r.Bark = LogBark.Plated; r.Flare = 0.45f;
                    break;
                case LogType.Pine:
                    r.Thickness = 1f; r.Length = 8f; r.Bend = 0.15f; r.Lumpy = 0.2f; r.Ridged = 0f; r.Stubs = 3; r.Fungi = 0; r.Bark = LogBark.Plated; r.Flare = 0.4f;
                    break;
                case LogType.Driftwood:
                    r.Thickness = 0.75f; r.Length = 5.5f; r.Taper = 0.5f; r.Bend = 0.7f; r.Lumpy = 0.7f; r.Ridged = 0.35f; r.Twist = 0.35f; r.Stubs = 5; r.StubLength = 1.2f; r.Ragged = 0.35f; r.Fungi = 0; r.Flare = 0.9f;
                    r.HollowSize = 1.7f; r.Bark = LogBark.Bare;
                    break;
                case LogType.Parasol:
                    r.Thickness = 0.95f; r.Length = 6f; r.Bend = 0.5f; r.Ridged = 0.45f; r.Twist = 0.5f; r.Stubs = 2; r.Fungi = 0; r.Flare = 0.8f;
                    break;
                case LogType.Veilwood:
                    r.Thickness = 1.15f; r.Bend = 0.6f; r.Lumpy = 0.6f; r.Ridged = 0.75f; r.Twist = 0.3f; r.Fungi = 5; r.Flare = 1f; r.Roots = 7;
                    break;
                case LogType.Crosier:
                    r.Thickness = 0.8f; r.Length = 6.5f; r.Coil = 0.75f; r.Bend = 0.1f; r.Taper = 0.45f; r.Stubs = 1; r.Fungi = 0; r.Bark = LogBark.Plated; r.Ragged = 0.4f;
                    break;
                case LogType.Capwood:
                    r.Thickness = 1.3f; r.Length = 5f; r.Bend = 0.3f; r.Lumpy = 0.8f; r.Ridged = 0.2f; r.Stubs = 1; r.Fungi = 9; r.FungusSize = 0.38f; r.Bore = 0.82f; r.HollowSize = 2.1f; r.Bark = LogBark.Bare; r.Flare = 0.7f;
                    break;
                case LogType.Glasswood:
                    r.Thickness = 1f; r.Length = 5f; r.Taper = 0.35f; r.Bend = 0f; r.Lumpy = 0f; r.Ridged = 0f; r.Faceted = true; r.Stubs = 4; r.StubLength = 0.9f; r.Ragged = 0.55f; r.Fungi = 0; r.Bark = LogBark.Bare; r.Flare = 0.35f; r.HollowSize = 1.8f;
                    break;
                case LogType.Cinderwood:
                    r.Thickness = 1.1f; r.Length = 6f; r.Bend = 0.45f; r.Lumpy = 0.55f; r.Ridged = 0.3f; r.Twist = 0.4f; r.Stubs = 5; r.StubLength = 0.9f; r.Ragged = 0.9f; r.Fungi = 0; r.Flare = 0.8f;
                    break;
            }
            return r;
        }

        // Bark in the colours of the trees they came from.
        internal static LogColours Colours(LogType type)
        {
            switch (type)
            {
                case LogType.Fir: return Paint(0x302823, 0x705E50, 0x9A8260, 0x5A6A2E, 0xB88450, 0xFFC070, 0.2f, 0.45f, 0f, 0f);
                case LogType.Pine: return Paint(0x382B24, 0x80614C, 0xA48A64, 0x646C34, 0xB88450, 0xFFC070, 0.25f, 0.25f, 0f, 0f);
                case LogType.Driftwood: return Paint(0x5A544C, 0xA89E90, 0xA89E90, 0x6A7040, 0xC0B49C, 0xFFC070, 1f, 0f, 0f, 0f);
                case LogType.Parasol: return Paint(0x5A4A40, 0xB09A84, 0xB89A74, 0x8A8648, 0xC89868, 0xFFC070, 0.3f, 0.1f, 0f, 0f);
                case LogType.Veilwood: return Paint(0x34383A, 0x7E8580, 0x8A8A78, 0x58766B, 0xA8B8A8, 0x9FE0D0, 0.15f, 0.8f, 0f, 0.15f);
                case LogType.Crosier: return Paint(0x2A3A34, 0x6E8C74, 0x9A8CA0, 0x7B5D84, 0xAB889F, 0xD9A0FF, 0.1f, 0.4f, 0f, 0f);
                case LogType.Capwood: return Paint(0x5C5244, 0xB4A68C, 0xC0B090, 0x7A7048, 0xA3603C, 0x7FD8C4, 0f, 0.35f, 0f, 0.6f);
                case LogType.Glasswood: return Paint(0x3A4250, 0x8C98A6, 0x9AB4C6, 0xD0E0E1, 0x8EB1C2, 0x8FD0FF, 0f, 0.2f, 0.35f, 0f);
                case LogType.Cinderwood: return Paint(0x1E1A1C, 0x4C4444, 0x3A302E, 0x5A5452, 0x7A3529, 0xFF6A1E, 0.1f, 0.15f, 1.6f, 0f);
                default: return Paint(0x322A24, 0x7A6A5A, 0x9C8462, 0x5E7030, 0xBE8C54, 0xFFC070, 0.25f, 0.55f, 0f, 0f);
            }
        }

        /// <summary>A shape nobody planned. The same seed always gives the same one.</summary>
        internal static LogRecipe Invent(int seed)
        {
            TreeRng rng = new TreeRng(seed * 19 + 7);
            // Between two shapes that work, and then every number moved.
            LogRecipe r = Of((LogType)Mathf.Min(TYPES - 1, (int)(rng.Value() * TYPES)), seed), other = Of((LogType)Mathf.Min(TYPES - 1, (int)(rng.Value() * TYPES)), seed);
            float share = rng.Range(0.2f, 0.8f);
            float Mixed(float a, float b, float least, float most) => Mathf.Clamp(Mathf.Lerp(a, b, share) * rng.Range(0.65f, 1.45f), least, most);
            r.Thickness = Mathf.Round(Mixed(r.Thickness, other.Thickness, 0.4f, 1.8f) * 100f) * 0.01f;
            r.Length = Mathf.Round(Mixed(r.Length, other.Length, 3f, 11f) * 10f) * 0.1f;
            r.Taper = Mixed(r.Taper, other.Taper, 0.05f, 0.6f);
            r.Bend = Mixed(r.Bend, other.Bend, 0f, 0.9f);
            r.Coil = rng.Chance(0.2f) ? rng.Range(0.3f, 0.9f) : 0f;
            r.Lumpy = Mixed(r.Lumpy, other.Lumpy, 0f, 0.9f);
            r.Ridged = rng.Chance(0.5f) ? rng.Range(0.3f, 0.95f) : Mixed(r.Ridged, other.Ridged, 0f, 0.6f);
            r.Twist = rng.Chance(0.5f) ? rng.Range(0.2f, 0.9f) : 0f;
            r.Faceted = rng.Chance(0.2f);
            r.Stubs = Mathf.RoundToInt(Mixed(r.Stubs, other.Stubs, 0f, 8f));
            r.StubLength = Mixed(r.StubLength, other.StubLength, 0.3f, 1.8f);
            r.Ragged = Mixed(r.Ragged, other.Ragged, 0.15f, 1.1f);
            r.Bore = Mixed(r.Bore, other.Bore, 0.6f, 0.86f);
            r.HollowSize = Mixed(r.HollowSize, other.HollowSize, 1.3f, 2.6f);
            r.StumpHeight = Mixed(r.StumpHeight, other.StumpHeight, 0.25f, 1.4f);
            r.Flare = Mixed(r.Flare, other.Flare, 0.2f, 1.2f);
            r.Roots = Mathf.RoundToInt(Mixed(r.Roots, other.Roots, 3f, 8f));
            r.Stacked = Mathf.RoundToInt(Mixed(r.Stacked, other.Stacked, 3f, LogRecipe.MOST_STACKED));
            r.Fungi = Mathf.RoundToInt(Mixed(r.Fungi, other.Fungi, 0f, 10f));
            r.FungusSize = Mixed(r.FungusSize, other.FungusSize, 0.1f, 0.5f);
            r.Bark = rng.Chance(0.5f) ? r.Bark : other.Bark;
            return r;
        }

        /// <summary>Colours nobody planned.</summary>
        internal static LogColours InventColours(int seed)
        {
            TreeRng rng = new TreeRng(seed * 23 + 11);
            float bark = rng.Chance(0.5f) ? rng.Range(0.04f, 0.12f) : rng.Value(), strong = rng.Range(0.05f, 0.3f), pale = rng.Range(0.3f, 0.72f);
            float wood = rng.Chance(0.6f) ? rng.Range(0.05f, 0.13f) : bark + rng.Range(-0.15f, 0.15f), moss = rng.Chance(0.6f) ? rng.Range(0.16f, 0.32f) : rng.Value(), glow = rng.Value();
            return new LogColours
            {
                BarkDark = FlowerColours.Hue(bark, strong, pale * 0.42f), BarkLight = FlowerColours.Hue(bark, strong * 0.8f, pale), Wood = FlowerColours.Hue(wood, rng.Range(0.1f, 0.4f), rng.Range(0.4f, 0.75f)),
                Moss = FlowerColours.Hue(moss, rng.Range(0.25f, 0.6f), rng.Range(0.3f, 0.5f)), Fungus = FlowerColours.Hue(rng.Value(), rng.Range(0.2f, 0.6f), rng.Range(0.5f, 0.85f)), Glow = FlowerColours.Hue(glow, 0.55f, 1f),
                BarkLost = rng.Range(0f, 0.6f), Mossy = rng.Chance(0.3f) ? 0f : rng.Range(0.1f, 0.9f), CrackGlow = rng.Chance(0.25f) ? rng.Range(0.5f, 1.8f) : 0f, FungusGlow = rng.Chance(0.3f) ? rng.Range(0.3f, 1.5f) : 0f
            };
        }

        private static LogColours Paint(int dark, int light, int wood, int moss, int fungus, int glow, float lost, float mossy, float crackGlow, float fungusGlow) => new LogColours
        {
            BarkDark = Hex(dark), BarkLight = Hex(light), Wood = Hex(wood), Moss = Hex(moss), Fungus = Hex(fungus), Glow = Hex(glow), BarkLost = lost, Mossy = mossy, CrackGlow = crackGlow, FungusGlow = fungusGlow
        };

        private static Color Hex(int rgb) => new Color32((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 255);
    }
}
