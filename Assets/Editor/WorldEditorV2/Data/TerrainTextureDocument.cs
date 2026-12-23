using System;
using System.Collections.Generic;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>Holds the weighted terrain material variants of each fixed slot of every rock, province rock, biome and biome region.</summary>
    internal sealed class TerrainTextureDocument
    {
        internal enum RockSurface : byte { RockFace = 0, Scree = 1 }
        internal enum GroundCover : byte { Grass = 0, Dirt = 1, ForestFloor = 2, Sand = 3, Gravel = 4, Mud = 5, Snow = 6, Ice = 7 }
        internal static readonly string[] ROCK_SURFACE_NAMES = { "Rock face", "Scree" };
        internal static readonly string[] GROUND_COVER_NAMES = { "Grass", "Dirt", "Forest floor", "Sand", "Gravel", "Mud", "Snow", "Ice" };
        internal const int ROCK_SURFACES = 2, GROUND_COVERS = 8;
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

        // Slider values for the painting rules. The constructor input and ToArray() use the declaration order of the fields below.
        internal readonly struct PaintRules : IEquatable<PaintRules>
        {
            internal const int COUNT = 19;
            private static readonly float[] MIN = { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0.001f, 0.001f, 0, 0, 0, -500, -40, 4, 0 };
            private static readonly float[] MAX = { 90, 90, 90, 90, 90, 4, 90, 90, 4, 30, 100, 100, 30, 255, 4, 9000, 20, 400, 256 };
            private static readonly float[] DEFAULTS = { 35, 50, 25, 25, 40, 0.2f, 25, 35, 1, 4, 0.5f, 2, 2, 40, 0.5f, 1800, -2, 40, 48 };

            // degrees
            internal readonly float RockSlopeStart, RockSlopeFull;
            internal readonly float RidgeRockSlopeStart;
            internal readonly float ScreeSlopeMin, ScreeSlopeMax;
            internal readonly float ScreeDepositMetres;
            internal readonly float DirtSlopeStart, DirtSlopeFull;
            internal readonly float DirtErodedMetres;
            internal readonly float MudSlopeMax;
            internal readonly float MudFlowKm2;
            internal readonly float GravelFlowKm2;
            internal readonly float GravelSlopeMin;
            internal readonly float ShoreMetres;
            internal readonly float BarDepositMetres;
            internal readonly float SnowLineMetres;
            internal readonly float SnowTemperatureC;
            internal readonly float VariantPatchMetres;
            internal readonly float RegionBorderMetres;

            // Clamps every value to its range. Each Full/Max is forced to at least its Start/Min + 0.5, so a Start/Min stops at 89.5.
            internal PaintRules(ReadOnlySpan<float> values)
            {
                if (values.Length != COUNT) throw new ArgumentException("Wrong number of painting rule values.", nameof(values));
                Span<float> v = stackalloc float[COUNT];
                for (var i = 0; i < COUNT; i++)
                {
                    if (!float.IsFinite(values[i])) throw new ArgumentException("Painting rule values must be finite.", nameof(values));
                    v[i] = Math.Clamp(values[i], MIN[i], MAX[i]);
                }
                foreach (var start in new[] { 0, 3, 6 })
                {
                    v[start] = Math.Min(v[start], 89.5f);
                    v[start + 1] = Math.Max(v[start + 1], v[start] + 0.5f);
                }
                RockSlopeStart = v[0]; RockSlopeFull = v[1];
                RidgeRockSlopeStart = v[2];
                ScreeSlopeMin = v[3]; ScreeSlopeMax = v[4];
                ScreeDepositMetres = v[5];
                DirtSlopeStart = v[6]; DirtSlopeFull = v[7];
                DirtErodedMetres = v[8];
                MudSlopeMax = v[9];
                MudFlowKm2 = v[10];
                GravelFlowKm2 = v[11];
                GravelSlopeMin = v[12];
                ShoreMetres = v[13];
                BarDepositMetres = v[14];
                SnowLineMetres = v[15];
                SnowTemperatureC = v[16];
                VariantPatchMetres = v[17];
                RegionBorderMetres = v[18];
            }

            internal static PaintRules Default => new PaintRules(DEFAULTS);

            internal float[] ToArray() => new[]
            {
                RockSlopeStart, RockSlopeFull, RidgeRockSlopeStart, ScreeSlopeMin, ScreeSlopeMax, ScreeDepositMetres,
                DirtSlopeStart, DirtSlopeFull, DirtErodedMetres, MudSlopeMax, MudFlowKm2, GravelFlowKm2, GravelSlopeMin,
                ShoreMetres, BarDepositMetres, SnowLineMetres, SnowTemperatureC, VariantPatchMetres, RegionBorderMetres
            };

            public bool Equals(PaintRules other) => ToArray().AsSpan().SequenceEqual(other.ToArray());
            public override bool Equals(object obj) => obj is PaintRules other && Equals(other);
            public override int GetHashCode()
            {
                var hash = new HashCode();
                foreach (var value in ToArray()) hash.Add(value);
                return hash.ToHashCode();
            }
        }

        // Each value holds ROCK_SURFACES or GROUND_COVERS slots, each a variant list; an empty list = not assigned / no override.
        // An entry is removed when all of its GUIDs are "".
        private readonly Dictionary<string, SlotVariant[][]> _rockSlots = new(StringComparer.Ordinal);
        private readonly Dictionary<(int Province, string Rock), SlotVariant[][]> _provinceSlots = new();
        private readonly Dictionary<ushort, SlotVariant[][]> _biomeSlots = new();
        private readonly Dictionary<ushort, SlotVariant[][]> _regionSlots = new();
        private readonly Dictionary<ushort, GroundCover> _mainCovers = new();   // only biomes whose main cover differs from the default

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
        internal IReadOnlyDictionary<ushort, GroundCover> MainCovers => _mainCovers;   // read by the store
        internal PaintRules Rules { get; private set; } = PaintRules.Default;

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

        internal static GroundCover DefaultMainCover(string biomeName)
        {
            if (string.IsNullOrEmpty(biomeName)) return GroundCover.Grass;
            if (string.Equals(biomeName, "Hot desert", StringComparison.OrdinalIgnoreCase)) return GroundCover.Sand;
            if (string.Equals(biomeName, "Cold desert", StringComparison.OrdinalIgnoreCase)
                || string.Equals(biomeName, "Tundra", StringComparison.OrdinalIgnoreCase)) return GroundCover.Gravel;
            if (string.Equals(biomeName, "Glacier", StringComparison.OrdinalIgnoreCase)) return GroundCover.Snow;
            if (string.Equals(biomeName, "Wetland", StringComparison.OrdinalIgnoreCase)) return GroundCover.Mud;
            if (biomeName.IndexOf("forest", StringComparison.OrdinalIgnoreCase) >= 0
                || biomeName.IndexOf("Taiga", StringComparison.OrdinalIgnoreCase) >= 0) return GroundCover.ForestFloor;
            return GroundCover.Grass;
        }

        internal GroundCover MainCover(ushort biomeID, string biomeName)
            => _mainCovers.TryGetValue(biomeID, out var cover) ? cover : DefaultMainCover(biomeName);

        // The entry is removed when the cover equals the default for the name.
        internal bool SetMainCover(ushort biomeID, string biomeName, GroundCover cover)
        {
            if ((int)cover >= GROUND_COVERS) throw new ArgumentOutOfRangeException(nameof(cover));
            if (cover == DefaultMainCover(biomeName))
            {
                if (!_mainCovers.Remove(biomeID)) return false;
            }
            else
            {
                if (_mainCovers.TryGetValue(biomeID, out var current) && current == cover) return false;
                _mainCovers[biomeID] = cover;
            }
            Version++;
            return true;
        }

        // For the store: a file holds only the entries that differed from the default, and no environment names are known there.
        internal void RestoreMainCover(ushort biomeID, GroundCover cover)
        {
            if ((int)cover >= GROUND_COVERS) throw new ArgumentOutOfRangeException(nameof(cover));
            _mainCovers.Add(biomeID, cover);
        }

        internal bool SetRules(PaintRules rules)
        {
            if (Rules.Equals(rules)) return false;
            Rules = rules;
            Version++;
            return true;
        }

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
