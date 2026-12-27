using System;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>One entry of the studio's library as it is saved: how many different models it gives, where they belong, and whether its prefabs are up to date.</summary>
    public abstract class StudioEntry : ScriptableObject
    {
        [Range(1, 8)] public int Variants = 4;
        [Range(0f, 1.5f)] public float Variety = 1f;
        public StudioHomes Homes = new();                 // not part of the settings: the prefabs don't depend on it
        [SerializeField, HideInInspector] private bool _settled;          // Homes was filled in once; what is there since is the user's
        [SerializeField, HideInInspector] private string _savedAs = "";   // the settings its prefabs were written with

        /// <summary>Whether the prefabs are missing, or older than the settings or the generator.</summary>
        public bool NeedsSaving => _savedAs != AllSettings();

        /// <summary>Notes that the prefabs were written with the settings as they are now.</summary>
        public void MarkSaved() => _savedAs = AllSettings();

        /// <summary>The type it started from.</summary>
        protected abstract Enum Origin { get; }

        /// <summary>The colour that stands for it in the library.</summary>
        public abstract Color Swatch { get; }

        /// <summary>Gives an entry that never had any the usual biomes of its type, or leaves it without. Returns whether it changed anything.</summary>
        public bool Settle(bool usual = true)
        {
            if (_settled) return false;
            _settled = true;
            if (usual) Homes.Biomes.AddRange(StudioHomes.Usual(Origin));
            return true;
        }

        /// <summary>For a copy, which has no prefabs of its own yet.</summary>
        public virtual void ForgetPrefabs() => _savedAs = "";

        /// <summary>Gives other models with the same settings.</summary>
        public abstract void Reseed(int by);

        /// <summary>Another shape that nobody planned. The next one comes from the seed of this one.</summary>
        public abstract void InventShape();

        /// <summary>Everything about it that nobody planned.</summary>
        public virtual void Invent() => InventShape();

        /// <summary>The seed after this one. Kept small, because variants count on from it.</summary>
        protected static int NextSeed(int seed) => (int)(new TreeRng(seed).Next() % 1000000u);

        /// <summary>A text that differs when anything the prefabs depend on does.</summary>
        protected abstract string Settings();

        /// <summary>The same, with whatever only some entries have.</summary>
        protected virtual string AllSettings() => Settings();
    }
}
