using System;
using System.Collections.Generic;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>Holds the TerrainLayer assigned to each fixed slot of every rock, province rock, biome and biome region.</summary>
    internal sealed class TerrainTextureDocument
    {
        internal enum RockSurface : byte { RockFace = 0, Scree = 1 }
        internal enum GroundCover : byte { Grass = 0, Dirt = 1, ForestFloor = 2, Sand = 3, Gravel = 4, Mud = 5 }
        internal static readonly string[] ROCK_SURFACE_NAMES = { "Rock face", "Scree" };
        internal static readonly string[] GROUND_COVER_NAMES = { "Grass", "Dirt", "Forest floor", "Sand", "Gravel", "Mud" };
        internal const int ROCK_SURFACES = 2, GROUND_COVERS = 6;

        // Each value is a GUID array of length ROCK_SURFACES or GROUND_COVERS; "" = not assigned / no override.
        // An entry is removed when all of its GUIDs are "".
        private readonly Dictionary<string, string[]> _rockLayers = new(StringComparer.Ordinal);
        private readonly Dictionary<(int Province, string Rock), string[]> _provinceLayers = new();
        private readonly Dictionary<ushort, string[]> _biomeLayers = new();
        private readonly Dictionary<ushort, string[]> _regionLayers = new();

        internal TerrainTextureDocument(string sourceKey)
        {
            if (!GeologyDocument.ValidSourceKey(sourceKey)) throw new ArgumentException("Invalid terrain texture source identity.", nameof(sourceKey));
            SourceKey = sourceKey;
        }

        internal string SourceKey { get; }
        internal int Version { get; private set; }
        internal IReadOnlyDictionary<string, string[]> RockLayers => _rockLayers;   // also read by the store
        internal string ProvinceGeologyHash { get; private set; }
        internal IReadOnlyDictionary<(int Province, string Rock), string[]> ProvinceLayers => _provinceLayers;
        internal IReadOnlyDictionary<ushort, string[]> BiomeLayers => _biomeLayers;
        internal BiomeRegionGrid Regions { get; private set; }
        internal string RegionEnvironmentHash { get; private set; }
        internal IReadOnlyDictionary<ushort, string[]> RegionLayers => _regionLayers;

        // A document rebuilt from a file starts at version 0.
        internal void ResetVersion() => Version = 0;

        internal bool SetRockLayer(string rock, RockSurface surface, string guid)
        {
            if (string.IsNullOrEmpty(rock)) throw new ArgumentException("Invalid rock name.", nameof(rock));
            return Put(_rockLayers, rock, (int)surface, ROCK_SURFACES, guid);
        }

        internal bool SetProvinceLayer(string geologyHash, int province, string rock, RockSurface surface, string guid)
        {
            if (string.IsNullOrEmpty(geologyHash)) throw new ArgumentException("Invalid geology hash.", nameof(geologyHash));
            if (province < 0) throw new ArgumentOutOfRangeException(nameof(province));
            if (string.IsNullOrEmpty(rock)) throw new ArgumentException("Invalid rock name.", nameof(rock));
            if (_provinceLayers.Count > 0 && ProvinceGeologyHash != geologyHash)
                throw new InvalidOperationException("Clear the province overrides made for an older geology first.");
            var changed = Put(_provinceLayers, (province, rock), (int)surface, ROCK_SURFACES, guid);
            if (guid.Length != 0) ProvinceGeologyHash = geologyHash;
            else if (_provinceLayers.Count == 0) ProvinceGeologyHash = null;
            return changed;
        }

        internal bool ClearProvinceOverrides()
        {
            if (_provinceLayers.Count == 0) return false;
            _provinceLayers.Clear();
            ProvinceGeologyHash = null;
            Version++;
            return true;
        }

        internal bool SetBiomeLayer(ushort biomeID, GroundCover cover, string guid)
            => Put(_biomeLayers, biomeID, (int)cover, GROUND_COVERS, guid);

        internal bool ReplaceRegions(BiomeRegionGrid grid, string environmentHash)
        {
            if (grid == null) throw new ArgumentNullException(nameof(grid));
            if (string.IsNullOrEmpty(environmentHash)) throw new ArgumentException("Invalid environment hash.", nameof(environmentHash));
            Regions = grid;
            RegionEnvironmentHash = environmentHash;
            _regionLayers.Clear();
            Version++;
            return true;
        }

        internal bool SetRegionLayer(ushort regionID, GroundCover cover, string guid)
        {
            if (Regions == null) throw new InvalidOperationException("No biome regions have been generated.");
            if (regionID < 1 || regionID > Regions.RegionCount) throw new ArgumentOutOfRangeException(nameof(regionID));
            return Put(_regionLayers, regionID, (int)cover, GROUND_COVERS, guid);
        }

        private bool Put<TKey>(Dictionary<TKey, string[]> map, TKey key, int slot, int length, string guid)
        {
            guid = CheckGuid(guid);
            if (slot < 0 || slot >= length) throw new ArgumentOutOfRangeException(nameof(slot));
            map.TryGetValue(key, out var current);
            if ((current != null ? current[slot] : "") == guid) return false;
            var next = current != null ? (string[])current.Clone() : NewEmpty(length);
            next[slot] = guid;
            if (Array.TrueForAll(next, value => value.Length == 0)) map.Remove(key);
            else map[key] = next;
            Version++;
            return true;
        }

        private static string[] NewEmpty(int length)
        {
            var values = new string[length];
            Array.Fill(values, "");
            return values;
        }

        internal string RockLayer(string rock, RockSurface s)
            => _rockLayers.TryGetValue(rock, out var layers) ? layers[(int)s] : "";

        internal string EffectiveRockLayer(string geologyHash, int province, string rock, RockSurface s, out bool overridden)
        {
            overridden = false;
            if (geologyHash == ProvinceGeologyHash && _provinceLayers.TryGetValue((province, rock), out var layers)
                && layers[(int)s].Length != 0)
            {
                overridden = true;
                return layers[(int)s];
            }
            return RockLayer(rock, s);
        }

        internal string BiomeLayer(ushort biomeID, GroundCover c)
            => _biomeLayers.TryGetValue(biomeID, out var layers) ? layers[(int)c] : "";

        internal string EffectiveRegionLayer(ushort regionID, GroundCover c, out bool overridden)
        {
            overridden = false;
            if (regionID == 0 || Regions == null) return "";
            if (_regionLayers.TryGetValue(regionID, out var layers) && layers[(int)c].Length != 0)
            {
                overridden = true;
                return layers[(int)c];
            }
            return BiomeLayer(Regions.GetRegion(regionID).BiomeID, c);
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
