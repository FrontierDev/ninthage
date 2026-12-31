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
        [SerializeField, HideInInspector] private int _homesRepair;       // RepairHomes has looked at it (HOMES_REPAIR)

        private const int HOMES_REPAIR = 1;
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

        /// <summary>For a new, still empty asset: marks Homes as filled in, so a library scan before its type is set leaves it alone.</summary>
        public void Begin()
        {
            _settled = true;
            _homesRepair = HOMES_REPAIR;
        }

        /// <summary>Gives a new entry, once its type is set, the usual biomes of that type.</summary>
        public void UseUsualHomes()
        {
            _settled = true;
            Homes.Biomes.Clear();
            Homes.Biomes.AddRange(StudioHomes.Usual(Origin));
        }

        /// <summary>
        /// Once per entry: gives back the usual biomes of its type to an entry that was given those of the first type of its kind
        /// instead, because the library was scanned between making its asset and setting its type (invented trees and bushes, logs
        /// and boulders got the biomes of Broadleaf, Shrub or Fieldstone). Biomes chosen by hand are left alone. Returns whether
        /// anything changed.
        /// </summary>
        public bool RepairHomes()
        {
            if (_homesRepair >= HOMES_REPAIR) return false;
            _homesRepair = HOMES_REPAIR;
            var own = StudioHomes.Usual(Origin);
            var first = (Enum)Enum.ToObject(Origin.GetType(), 0);
            var wrong = Same(Homes.Biomes, StudioHomes.Usual(first)) || Same(Homes.Biomes, StudioHomes.Usual(TreeArchetype.RoundBroadleaf))
                || Same(Homes.Biomes, StudioHomes.Usual(BushArchetype.Shrub));
            if (wrong && own.Length > 0 && !Same(Homes.Biomes, own))
            {
                Homes.Biomes.Clear();
                Homes.Biomes.AddRange(own);
            }
            return true;
        }

        private static bool Same(System.Collections.Generic.List<string> list, string[] names)
        {
            if (list.Count != names.Length) return false;
            for (var i = 0; i < names.Length; i++)
                if (list[i] != names[i]) return false;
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
