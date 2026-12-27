using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>What every kind of plant the studio saves has in common: how many different ones it gives, its colours and its wind.</summary>
    public abstract class PlantSpecies : ScriptableObject
    {
        [Range(1, 8)] public int Variants = 4;
        [Range(0f, 1.5f)] public float Variety = 1f;
        public Color LeafDark, LeafMid, LeafLight, LeafTip;
        public Color BarkDark, BarkLight;
        [Range(0f, 1f)] public float Wind = 0.35f;
        [SerializeField, HideInInspector] private string _savedAs = "";   // the settings its prefabs were written with

        /// <summary>Whether the prefabs are missing, or older than the settings or the generator.</summary>
        public bool NeedsSaving => _savedAs != AllSettings();

        /// <summary>Notes that the prefabs were written with the settings as they are now.</summary>
        public void MarkSaved() => _savedAs = AllSettings();

        /// <summary>What an invented tree or bush has beside its recipe. Null for known ones.</summary>
        public virtual WildGrowth Invented => null;

        /// <summary>The colour that stands for it in the library.</summary>
        public virtual Color Swatch => LeafTip;

        /// <summary>For a copy, which has no prefabs of its own yet.</summary>
        public virtual void ForgetPrefabs() => _savedAs = "";

        /// <summary>Gives other plants with the same settings.</summary>
        public abstract void Reseed(int by);

        /// <summary>Sets only the colours to the starting values of its type.</summary>
        public abstract void ResetColours();

        /// <summary>Another shape that nobody planned. The next one comes from the seed of this one.</summary>
        public abstract void InventShape();

        /// <summary>Other colours that nobody planned.</summary>
        public abstract void InventColours();

        /// <summary>Gives an invented tree or bush all its colours.</summary>
        protected void Paint(WildColours colours)
        {
            LeafDark = colours.LeafDark;
            LeafMid = colours.LeafMid;
            LeafLight = colours.LeafLight;
            LeafTip = colours.LeafTip;
            BarkDark = colours.BarkDark;
            BarkLight = colours.BarkLight;
            Invented.Glow = colours.Glow;
            Invented.GlowStrength = colours.GlowStrength;
            Invented.BarkGlow = colours.BarkGlow;
        }

        /// <summary>The seed after this one. Kept small, because variants count on from it.</summary>
        protected static int NextSeed(int seed) => (int)(new TreeRng(seed).Next() % 1000000u);

        /// <summary>A text that differs when anything the prefabs depend on does.</summary>
        protected abstract string Settings();

        private string AllSettings() => Invented == null ? Settings() : Hash128.Compute(string.Join("|", TreeBaker.WILD_BUILD, Settings(), JsonUtility.ToJson(Invented))).ToString();
    }
}
