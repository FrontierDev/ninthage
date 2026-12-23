using System;
using System.Collections.Generic;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>Holds named texture sets of TerrainLayer slots and their assignment to rocks, biomes and biome regions.</summary>
    internal sealed class TerrainTextureDocument
    {
        internal const int MAX_SETS = 255;
        internal const int MAX_SLOTS = 16;
        internal const int MAX_NAME_LENGTH = 48;

        internal sealed class Slot
        {
            public string Name { get; internal set; }
            public string LayerGuid { get; internal set; }   // "" = unassigned

            internal Slot(string name, string layerGuid)
            {
                Name = CleanName(name);
                LayerGuid = CheckGuid(layerGuid);
            }
        }

        internal sealed class TextureSet
        {
            private readonly List<Slot> _slots = new();

            internal byte ID { get; }
            public string Name { get; internal set; }
            internal IReadOnlyList<Slot> Slots => _slots;
            internal List<Slot> SlotList => _slots;

            internal TextureSet(byte id, string name)
            {
                ID = id;
                Name = CleanName(name);
            }
        }

        private readonly List<TextureSet> _sets = new();
        private readonly Dictionary<string, byte> _rockSets = new(StringComparer.Ordinal);
        private readonly Dictionary<(int Province, string Rock), byte> _provinceRockSets = new();
        private readonly Dictionary<ushort, byte> _biomeSets = new();
        private readonly Dictionary<ushort, byte> _regionSets = new();

        internal TerrainTextureDocument(string sourceKey)
        {
            if (!GeologyDocument.ValidSourceKey(sourceKey)) throw new ArgumentException("Invalid terrain texture source identity.", nameof(sourceKey));
            SourceKey = sourceKey;
        }

        internal string SourceKey { get; }
        internal int Version { get; private set; }
        internal IReadOnlyList<TextureSet> Sets => _sets;
        internal IReadOnlyDictionary<string, byte> RockSets => _rockSets;
        internal string ProvinceGeologyHash { get; private set; }
        internal IReadOnlyDictionary<(int Province, string Rock), byte> ProvinceRockSets => _provinceRockSets;
        internal IReadOnlyDictionary<ushort, byte> BiomeSets => _biomeSets;
        internal BiomeRegionGrid Regions { get; private set; }
        internal string RegionEnvironmentHash { get; private set; }
        internal IReadOnlyDictionary<ushort, byte> RegionSets => _regionSets;

        // A document rebuilt from a file starts at version 0.
        internal void ResetVersion() => Version = 0;

        internal TextureSet FindSet(byte id)
        {
            foreach (var set in _sets)
                if (set.ID == id) return set;
            return null;
        }

        private TextureSet Require(byte id)
            => FindSet(id) ?? throw new ArgumentException("Unknown texture set.", nameof(id));

        private void RequireOptional(byte id)
        {
            if (id != 0) Require(id);
        }

        private static Slot RequireSlot(TextureSet set, int index)
        {
            if (index < 0 || index >= set.Slots.Count) throw new ArgumentOutOfRangeException(nameof(index));
            return set.Slots[index];
        }

        internal TextureSet AddSet(string name)
        {
            for (var id = 1; id <= MAX_SETS; id++)
                if (FindSet((byte)id) == null) return InsertSet((byte)id, name);
            return null;
        }

        // Used when rebuilding a saved document, which keeps its set IDs.
        internal TextureSet AddSet(byte id, string name)
        {
            if (id == 0 || FindSet(id) != null) throw new ArgumentException("Invalid texture set ID.", nameof(id));
            return InsertSet(id, name);
        }

        private TextureSet InsertSet(byte id, string name)
        {
            var set = new TextureSet(id, name);
            var at = _sets.FindIndex(existing => existing.ID > id);
            if (at < 0) _sets.Add(set); else _sets.Insert(at, set);
            Version++;
            return set;
        }

        internal bool RenameSet(byte id, string name)
        {
            var set = Require(id);
            name = CleanName(name);
            if (set.Name == name) return false;
            set.Name = name;
            Version++;
            return true;
        }

        internal bool RemoveSet(byte id)
        {
            _sets.Remove(Require(id));
            RemoveValue(_rockSets, id);
            RemoveValue(_provinceRockSets, id);
            RemoveValue(_biomeSets, id);
            RemoveValue(_regionSets, id);
            if (_provinceRockSets.Count == 0) ProvinceGeologyHash = null;
            Version++;
            return true;
        }

        private static void RemoveValue<TKey>(Dictionary<TKey, byte> map, byte value)
        {
            var keys = new List<TKey>();
            foreach (var pair in map)
                if (pair.Value == value) keys.Add(pair.Key);
            foreach (var key in keys) map.Remove(key);
        }

        internal Slot AddSlot(byte setID, string name)
        {
            var set = Require(setID);
            if (set.Slots.Count >= MAX_SLOTS) return null;
            var slot = new Slot(name, "");
            set.SlotList.Add(slot);
            Version++;
            return slot;
        }

        internal bool RenameSlot(byte setID, int index, string name)
        {
            var slot = RequireSlot(Require(setID), index);
            name = CleanName(name);
            if (slot.Name == name) return false;
            slot.Name = name;
            Version++;
            return true;
        }

        internal bool SetSlotLayer(byte setID, int index, string guid)
        {
            var slot = RequireSlot(Require(setID), index);
            guid = CheckGuid(guid);
            if (slot.LayerGuid == guid) return false;
            slot.LayerGuid = guid;
            Version++;
            return true;
        }

        internal bool RemoveSlot(byte setID, int index)
        {
            var set = Require(setID);
            RequireSlot(set, index);
            set.SlotList.RemoveAt(index);
            Version++;
            return true;
        }

        internal bool MoveSlot(byte setID, int index, int delta)
        {
            if (delta != -1 && delta != 1) throw new ArgumentOutOfRangeException(nameof(delta));
            var set = Require(setID);
            RequireSlot(set, index);
            var target = index + delta;
            if (target < 0 || target >= set.Slots.Count) return false;
            (set.SlotList[index], set.SlotList[target]) = (set.SlotList[target], set.SlotList[index]);
            Version++;
            return true;
        }

        internal bool SetRockSet(string rock, byte setID)
        {
            if (string.IsNullOrEmpty(rock)) throw new ArgumentException("Invalid rock name.", nameof(rock));
            RequireOptional(setID);
            return Assign(_rockSets, rock, setID);
        }

        internal bool SetProvinceRockSet(string geologyHash, int province, string rock, byte setID)
        {
            if (string.IsNullOrEmpty(geologyHash)) throw new ArgumentException("Invalid geology hash.", nameof(geologyHash));
            if (province < 0) throw new ArgumentOutOfRangeException(nameof(province));
            if (string.IsNullOrEmpty(rock)) throw new ArgumentException("Invalid rock name.", nameof(rock));
            RequireOptional(setID);
            if (_provinceRockSets.Count > 0 && ProvinceGeologyHash != geologyHash)
                throw new InvalidOperationException("Clear the province overrides made for an older geology first.");
            var changed = Assign(_provinceRockSets, (province, rock), setID);
            if (setID == 0)
            {
                if (_provinceRockSets.Count == 0) ProvinceGeologyHash = null;
            }
            else ProvinceGeologyHash = geologyHash;
            return changed;
        }

        internal bool ClearProvinceOverrides()
        {
            if (_provinceRockSets.Count == 0) return false;
            _provinceRockSets.Clear();
            ProvinceGeologyHash = null;
            Version++;
            return true;
        }

        internal bool SetBiomeSet(ushort biomeID, byte setID)
        {
            RequireOptional(setID);
            return Assign(_biomeSets, biomeID, setID);
        }

        internal bool ReplaceRegions(BiomeRegionGrid grid, string environmentHash)
        {
            if (grid == null) throw new ArgumentNullException(nameof(grid));
            if (string.IsNullOrEmpty(environmentHash)) throw new ArgumentException("Invalid environment hash.", nameof(environmentHash));
            Regions = grid;
            RegionEnvironmentHash = environmentHash;
            _regionSets.Clear();
            Version++;
            return true;
        }

        internal bool SetRegionSet(ushort regionID, byte setID)
        {
            if (Regions == null) throw new InvalidOperationException("No biome regions have been generated.");
            if (regionID < 1 || regionID > Regions.RegionCount) throw new ArgumentOutOfRangeException(nameof(regionID));
            RequireOptional(setID);
            return Assign(_regionSets, regionID, setID);
        }

        private bool Assign<TKey>(Dictionary<TKey, byte> map, TKey key, byte setID)
        {
            if (setID == 0)
            {
                if (!map.Remove(key)) return false;
            }
            else
            {
                if (map.TryGetValue(key, out var existing) && existing == setID) return false;
                map[key] = setID;
            }
            Version++;
            return true;
        }

        internal byte EffectiveRockSet(string geologyHash, int province, string rock, out bool overridden)
        {
            overridden = false;
            if (geologyHash == ProvinceGeologyHash && _provinceRockSets.TryGetValue((province, rock), out var set))
            {
                overridden = true;
                return set;
            }
            return _rockSets.TryGetValue(rock, out set) ? set : (byte)0;
        }

        internal byte EffectiveRegionSet(ushort regionID, out bool overridden)
        {
            overridden = false;
            if (regionID == 0 || Regions == null) return 0;
            if (_regionSets.TryGetValue(regionID, out var set))
            {
                overridden = true;
                return set;
            }
            return _biomeSets.TryGetValue(Regions.GetRegion(regionID).BiomeID, out set) ? set : (byte)0;
        }

        private static string CleanName(string name)
        {
            name = (name ?? string.Empty).Trim();
            if (name.Length > MAX_NAME_LENGTH) name = name.Substring(0, MAX_NAME_LENGTH);
            return name.Length == 0 ? "Unnamed" : name;
        }

        private static string CheckGuid(string guid)
        {
            if (guid == null) throw new ArgumentException("Invalid TerrainLayer GUID.", nameof(guid));
            if (guid.Length == 0) return guid;
            if (guid.Length != 32) throw new ArgumentException("Invalid TerrainLayer GUID.", nameof(guid));
            foreach (var c in guid)
                if (!(c >= '0' && c <= '9' || c >= 'a' && c <= 'f')) throw new ArgumentException("Invalid TerrainLayer GUID.", nameof(guid));
            return guid;
        }
    }
}
