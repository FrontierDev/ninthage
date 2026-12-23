using System;
using System.Collections.Generic;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>Holds the weighted terrain material variants of each fixed slot of every rock, province rock, biome and biome region.</summary>
    internal sealed class TerrainTextureDocument
    {
        internal enum RockSurface : byte { RockFace = 0, Scree = 1 }
        internal enum GroundCover : byte { Grass = 0, Dirt = 1, ForestFloor = 2, Sand = 3, Gravel = 4, Mud = 5 }
        internal static readonly string[] ROCK_SURFACE_NAMES = { "Rock face", "Scree" };
        internal static readonly string[] GROUND_COVER_NAMES = { "Grass", "Dirt", "Forest floor", "Sand", "Gravel", "Mud" };
        internal const int ROCK_SURFACES = 2, GROUND_COVERS = 6;
        internal const int MAX_VARIANTS = 8;

        internal readonly struct SlotVariant : IEquatable<SlotVariant>
        {
            internal SlotVariant(string materialGuid, byte weight) { MaterialGuid = materialGuid; Weight = weight; }
            internal string MaterialGuid { get; }   // TerrainMaterial asset GUID, 32 lowercase hex
            internal byte Weight { get; }           // 1..100
            public bool Equals(SlotVariant other) => Weight == other.Weight && string.Equals(MaterialGuid, other.MaterialGuid, StringComparison.Ordinal);
            public override bool Equals(object obj) => obj is SlotVariant other && Equals(other);
            public override int GetHashCode() => HashCode.Combine(MaterialGuid, Weight);
        }

        // Each value holds ROCK_SURFACES or GROUND_COVERS slots, each a variant list; an empty list = not assigned / no override.
        // An entry is removed when all of its GUIDs are "".
        private readonly Dictionary<string, SlotVariant[][]> _rockSlots = new(StringComparer.Ordinal);
        private readonly Dictionary<(int Province, string Rock), SlotVariant[][]> _provinceSlots = new();
        private readonly Dictionary<ushort, SlotVariant[][]> _biomeSlots = new();
        private readonly Dictionary<ushort, SlotVariant[][]> _regionSlots = new();

        internal TerrainTextureDocument(string sourceKey)
        {
            if (!GeologyDocument.ValidSourceKey(sourceKey)) throw new ArgumentException("Invalid terrain texture source identity.", nameof(sourceKey));
            SourceKey = sourceKey;
        }

        internal string SourceKey { get; }
        internal int Version { get; private set; }
        internal IReadOnlyDictionary<string, SlotVariant[][]> RockSlots => _rockSlots;   // also read by the store
        internal string ProvinceGeologyHash { get; private set; }
        internal IReadOnlyDictionary<(int Province, string Rock), SlotVariant[][]> ProvinceSlots => _provinceSlots;
        internal IReadOnlyDictionary<ushort, SlotVariant[][]> BiomeSlots => _biomeSlots;
        internal BiomeRegionGrid Regions { get; private set; }
        internal string RegionEnvironmentHash { get; private set; }
        internal IReadOnlyDictionary<ushort, SlotVariant[][]> RegionSlots => _regionSlots;

        // A document rebuilt from a file starts at version 0.
        internal void ResetVersion() => Version = 0;

        internal bool SetRockSlot(string rock, RockSurface surface, IReadOnlyList<SlotVariant> variants)
        {
            if (string.IsNullOrEmpty(rock)) throw new ArgumentException("Invalid rock name.", nameof(rock));
            return Put(_rockSlots, rock, (int)surface, ROCK_SURFACES, variants);
        }

        internal bool SetProvinceSlot(string geologyHash, int province, string rock, RockSurface surface, IReadOnlyList<SlotVariant> variants)
        {
            if (string.IsNullOrEmpty(geologyHash)) throw new ArgumentException("Invalid geology hash.", nameof(geologyHash));
            if (province < 0) throw new ArgumentOutOfRangeException(nameof(province));
            if (string.IsNullOrEmpty(rock)) throw new ArgumentException("Invalid rock name.", nameof(rock));
            if (_provinceSlots.Count > 0 && ProvinceGeologyHash != geologyHash)
                throw new InvalidOperationException("Clear the province overrides made for an older geology first.");
            var changed = Put(_provinceSlots, (province, rock), (int)surface, ROCK_SURFACES, variants);
            if (variants.Count != 0) ProvinceGeologyHash = geologyHash;
            else if (_provinceSlots.Count == 0) ProvinceGeologyHash = null;
            return changed;
        }

        internal bool ClearProvinceOverrides()
        {
            if (_provinceSlots.Count == 0) return false;
            _provinceSlots.Clear();
            ProvinceGeologyHash = null;
            Version++;
            return true;
        }

        internal bool SetBiomeSlot(ushort biomeID, GroundCover cover, IReadOnlyList<SlotVariant> variants)
            => Put(_biomeSlots, biomeID, (int)cover, GROUND_COVERS, variants);

        internal bool ReplaceRegions(BiomeRegionGrid grid, string environmentHash)
        {
            if (grid == null) throw new ArgumentNullException(nameof(grid));
            if (string.IsNullOrEmpty(environmentHash)) throw new ArgumentException("Invalid environment hash.", nameof(environmentHash));
            Regions = grid;
            RegionEnvironmentHash = environmentHash;
            _regionSlots.Clear();
            Version++;
            return true;
        }

        internal bool SetRegionSlot(ushort regionID, GroundCover cover, IReadOnlyList<SlotVariant> variants)
        {
            if (Regions == null) throw new InvalidOperationException("No biome regions have been generated.");
            if (regionID < 1 || regionID > Regions.RegionCount) throw new ArgumentOutOfRangeException(nameof(regionID));
            return Put(_regionSlots, regionID, (int)cover, GROUND_COVERS, variants);
        }

        private bool Put<TKey>(Dictionary<TKey, SlotVariant[][]> map, TKey key, int slot, int length, IReadOnlyList<SlotVariant> variants)
        {
            var next = CheckVariants(variants);
            if (slot < 0 || slot >= length) throw new ArgumentOutOfRangeException(nameof(slot));
            map.TryGetValue(key, out var current);
            var existing = current != null ? current[slot] : Array.Empty<SlotVariant>();
            if (existing.AsSpan().SequenceEqual(next)) return false;
            var slots = current != null ? (SlotVariant[][])current.Clone() : NewEmpty(length);
            slots[slot] = next;
            if (Array.TrueForAll(slots, value => value.Length == 0)) map.Remove(key);
            else map[key] = slots;
            Version++;
            return true;
        }

        private static SlotVariant[][] NewEmpty(int length)
        {
            var slots = new SlotVariant[length][];
            Array.Fill(slots, Array.Empty<SlotVariant>());
            return slots;
        }

        // Validates and returns a copy.
        private static SlotVariant[] CheckVariants(IReadOnlyList<SlotVariant> variants)
        {
            if (variants == null) throw new ArgumentException("Invalid variant list.", nameof(variants));
            if (variants.Count > MAX_VARIANTS) throw new ArgumentException("Too many variants in one slot.", nameof(variants));
            var copy = new SlotVariant[variants.Count];
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < copy.Length; i++)
            {
                var variant = variants[i];
                if (variant.Weight < 1 || variant.Weight > 100) throw new ArgumentException("Variant weight must be 1 to 100.", nameof(variants));
                if (CheckGuid(variant.MaterialGuid).Length == 0) throw new ArgumentException("Invalid terrain material GUID.", nameof(variants));
                if (!seen.Add(variant.MaterialGuid)) throw new ArgumentException("A terrain material appears twice in one slot.", nameof(variants));
                copy[i] = variant;
            }
            return copy;
        }

        internal IReadOnlyList<SlotVariant> RockSlot(string rock, RockSurface s)
            => _rockSlots.TryGetValue(rock, out var slots) ? slots[(int)s] : Array.Empty<SlotVariant>();

        internal IReadOnlyList<SlotVariant> EffectiveRockSlot(string geologyHash, int province, string rock, RockSurface s, out bool overridden)
        {
            overridden = false;
            if (geologyHash == ProvinceGeologyHash && _provinceSlots.TryGetValue((province, rock), out var slots)
                && slots[(int)s].Length != 0)
            {
                overridden = true;
                return slots[(int)s];
            }
            return RockSlot(rock, s);
        }

        internal IReadOnlyList<SlotVariant> BiomeSlot(ushort biomeID, GroundCover c)
            => _biomeSlots.TryGetValue(biomeID, out var slots) ? slots[(int)c] : Array.Empty<SlotVariant>();

        internal IReadOnlyList<SlotVariant> EffectiveRegionSlot(ushort regionID, GroundCover c, out bool overridden)
        {
            overridden = false;
            if (regionID == 0 || Regions == null) return Array.Empty<SlotVariant>();
            if (_regionSlots.TryGetValue(regionID, out var slots) && slots[(int)c].Length != 0)
            {
                overridden = true;
                return slots[(int)c];
            }
            return BiomeSlot(Regions.GetRegion(regionID).BiomeID, c);
        }

        // Every distinct material GUID used anywhere in the document, including stale province overrides.
        internal IEnumerable<string> MaterialGuids()
        {
            var guids = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var slots in _rockSlots.Values) Collect(guids, slots);
            foreach (var slots in _provinceSlots.Values) Collect(guids, slots);
            foreach (var slots in _biomeSlots.Values) Collect(guids, slots);
            foreach (var slots in _regionSlots.Values) Collect(guids, slots);
            return guids;
        }

        private static void Collect(SortedSet<string> guids, SlotVariant[][] slots)
        {
            foreach (var slot in slots)
                foreach (var variant in slot) guids.Add(variant.MaterialGuid);
        }

        private static string CheckGuid(string guid)
        {
            if (guid == null) throw new ArgumentException("Invalid terrain material GUID.", nameof(guid));
            if (guid.Length == 0) return guid;
            if (guid.Length != 32) throw new ArgumentException("Invalid terrain material GUID.", nameof(guid));
            foreach (var c in guid)
                if (!(c >= '0' && c <= '9' || c >= 'a' && c <= 'f')) throw new ArgumentException("Invalid terrain material GUID.", nameof(guid));
            return guid;
        }
    }
}
