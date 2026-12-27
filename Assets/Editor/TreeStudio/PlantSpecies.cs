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
        public bool NeedsSaving => _savedAs != Settings();

        /// <summary>Notes that the prefabs were written with the settings as they are now.</summary>
        public void MarkSaved() => _savedAs = Settings();

        /// <summary>For a copy, which has no prefabs of its own yet.</summary>
        public virtual void ForgetPrefabs() => _savedAs = "";

        /// <summary>Gives other plants with the same settings.</summary>
        public abstract void Reseed(int by);

        /// <summary>Sets only the colours to the starting values of its type.</summary>
        public abstract void ResetColours();

        /// <summary>A text that differs when anything the prefabs depend on does.</summary>
        protected abstract string Settings();
    }
}
