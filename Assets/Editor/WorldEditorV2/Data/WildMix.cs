using System;
using System.Collections.Generic;
using Game.Editor.TreeStudio;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>How wooded a sub-zone or wilderness area is.</summary>
    internal enum WildTrees { None = 0, Scattered = 1, OpenWoodland = 2, Woodland = 3, Forest = 4, DenseForest = 5 }

    /// <summary>
    /// What grows in a sub-zone (LayoutSubzone.Wilderness) or a painted wilderness area outside the sub-zones (PlantArea.Growth):
    /// five amounts, nothing more. The species are picked from the Tree Studio's library by the biomes under the place and the
    /// species' "where it grows" (StudioHomes), less any left out by hand (<see cref="Excluded"/>); spacing, size, slope limits and
    /// grouping follow from the amounts (<see cref="Preset"/>).
    /// </summary>
    [Serializable]
    internal sealed class WildMix
    {
        internal const int MOST_AMOUNT = 3;
        internal const int MOST_EXCLUDED = 256;
        internal static readonly string[] TREE_NAMES = { "None", "Scattered", "Open woodland", "Woodland", "Forest", "Dense forest" };
        internal static readonly string[] UNDERGROWTH_NAMES = { "None", "Light", "Medium", "Thick" };
        internal static readonly string[] AMOUNT_NAMES = { "None", "Few", "Some", "Many" };

        public WildTrees Trees = WildTrees.None;
        /// <summary>0..3: bushes, and saplings where there are trees.</summary>
        public int Undergrowth;
        /// <summary>0..3: boulders.</summary>
        public int Rocks;
        /// <summary>0..3: logs and stumps, and dead and fallen trees where there are trees.</summary>
        public int Deadwood;
        /// <summary>0..3: water herbs (gathered by herbalists) by the shore and in the water, and boulders and logs sunk in it where there are rocks or deadwood.</summary>
        public int Water;
        /// <summary>GUIDs of species assets that would suit the place but are left out of it.</summary>
        public List<string> Excluded = new();

        internal bool Grows => Trees != WildTrees.None || Undergrowth > 0 || Rocks > 0 || Deadwood > 0 || Water > 0;

        /// <summary>The reason the mix breaks the rules, or null when it keeps them.</summary>
        internal string Problem()
        {
            if (!Enum.IsDefined(typeof(WildTrees), Trees)) return "its trees setting is unknown.";
            if (Undergrowth < 0 || Undergrowth > MOST_AMOUNT || Rocks < 0 || Rocks > MOST_AMOUNT || Deadwood < 0 || Deadwood > MOST_AMOUNT
                || Water < 0 || Water > MOST_AMOUNT)
                return "its undergrowth, rocks, deadwood or water plants is out of 0..3.";
            if (Excluded == null || Excluded.Count > MOST_EXCLUDED || Excluded.Exists(string.IsNullOrEmpty)) return "its list of left-out species is invalid.";
            return null;
        }

        internal WildMix Copy() => JsonUtility.FromJson<WildMix>(JsonUtility.ToJson(this));

        #region Species

        /// <summary>Every tree, bush, boulder and log of the Tree Studio's library, by kind and then name.</summary>
        internal static List<StudioEntry> Library()
        {
            var library = new List<StudioEntry>();
            foreach (var guid in AssetDatabase.FindAssets($"t:{nameof(StudioEntry)}"))
            {
                var entry = AssetDatabase.LoadAssetAtPath<StudioEntry>(AssetDatabase.GUIDToAssetPath(guid));
                if (entry != null && PlacementPrefabs.Placeable(entry)) library.Add(entry);
            }
            library.Sort((a, b) =>
            {
                var kinds = string.CompareOrdinal(PlacementPrefabs.KindName(a), PlacementPrefabs.KindName(b));
                return kinds != 0 ? kinds : string.CompareOrdinal(a.name, b.name);
            });
            return library;
        }

        /// <summary>The species of the library that grow in one of the biomes, or in the zone (by name), whether left out or not.</summary>
        internal static List<StudioEntry> Suited(List<StudioEntry> library, IReadOnlyCollection<string> biomes, string zone)
        {
            var suited = new List<StudioEntry>();
            foreach (var entry in library)
            {
                var homes = entry.Homes;
                if (homes == null) continue;
                var fits = !string.IsNullOrEmpty(zone) && homes.Zones.Contains(zone);
                foreach (var biome in biomes) fits |= homes.Biomes.Contains(biome);
                if (fits) suited.Add(entry);
            }
            return suited;
        }

        internal static string Guid(UnityEngine.Object asset) => AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(asset));

        /// <summary>
        /// The biomes of the World Editor's environmental data under a place, the most common first: those under at least a tenth of
        /// the places of a grid over <paramref name="bounds"/> that are <paramref name="inside"/> (all of the grid when none is), and
        /// always the most common. Empty when that data can't be read.
        /// </summary>
        internal static List<string> Biomes(Rect bounds, Func<Vector2, bool> inside)
        {
            const int SIDE = 12;
            var fields = WaterWind.Fields(out _);
            if (fields == null) return new List<string>();
            var counts = new Dictionary<string, int>();
            var total = 0;
            for (var pass = 0; pass < 2 && total == 0; pass++)
                for (var k = 0; k < SIDE; k++)
                    for (var i = 0; i < SIDE; i++)
                    {
                        var place = new Vector2(bounds.xMin + (i + 0.5f) * bounds.width / SIDE, bounds.yMin + (k + 0.5f) * bounds.height / SIDE);
                        if (pass == 0 && !inside(place)) continue;
                        var name = fields.BiomeName(fields.SampleAt(place.x, place.y).BiomeID);
                        counts[name] = counts.TryGetValue(name, out var count) ? count + 1 : 1;
                        total++;
                    }
            var names = new List<string>(counts.Keys);
            names.Sort((a, b) => counts[a] != counts[b] ? counts[b].CompareTo(counts[a]) : string.CompareOrdinal(a, b));
            for (var i = names.Count - 1; i > 0; i--)
                if (counts[names[i]] * 10 < total) names.RemoveAt(i);
            return names;
        }

        #endregion

        #region Amounts

        // By WildTrees: grown trees a hectare, metres between groups, group radius, share of clearings.
        private static readonly (float PerHectare, float Spacing, float Radius, float Clearings)[] TREES =
        {
            (0f, 200f, 1f, 0.9f), (3f, 60f, 6f, 0.55f), (14f, 44f, 10f, 0.4f), (40f, 34f, 13f, 0.25f), (100f, 26f, 13f, 0.1f), (180f, 20f, 12f, 0.03f)
        };
        private static readonly float[] BUSHES = { 0f, 6f, 18f, 40f }, SAPLINGS = { 0f, 1.5f, 4f, 8f };      // a hectare, by Undergrowth
        private static readonly float[] BOULDERS = { 0f, 0.8f, 2.5f, 7f };                                  // a hectare, by Rocks
        private static readonly float[] ROCK_SIZES = { 0.55f, 0.33f, 0.12f };                               // share by RockSize
        private static readonly float[] LOGS = { 0f, 1f, 3f, 7f }, DEAD = { 0f, 0.2f, 0.6f, 1.5f }, FALLEN = { 0f, 0.3f, 1f, 2.5f };   // by Deadwood
        private static readonly (int Form, float Share)[] LOG_FORMS = { ((int)LogForm.Broken, 0.45f), ((int)LogForm.Hollow, 0.2f), ((int)LogForm.Stump, 0.35f) };
        // By Water: patches of water herbs a hectare of the ground that suits them (shared between the water species; each is a herb
        // that herbalists gather, so they are few), and boulders and broken logs sunk in the water a hectare of it, where the mix has
        // rocks or deadwood.
        private static readonly float[] WATER_PLANTS = { 0f, 5f, 12f, 30f }, SUNKEN_ROCKS = { 0f, 4f, 10f, 24f }, SUNKEN_LOGS = { 0f, 1f, 3f, 6f };
        private const float LEAST_SCALE = 0.85f, MOST_SCALE = 1.15f;

        /// <summary>
        /// The mix as a PlacementPreset for PlacementLayout, with the given species (suited, less those left out): each amount is
        /// shared evenly between the species of its kind. It may hold more than PlacementPreset.MOST_ITEMS items, which only limits
        /// presets made by hand. Never saved as an asset; the caller destroys it. Null when nothing grows.
        /// </summary>
        internal PlacementPreset Preset(string name, List<StudioEntry> species)
        {
            if (!Grows) return null;
            var preset = ScriptableObject.CreateInstance<PlacementPreset>();
            preset.hideFlags = HideFlags.HideAndDontSave;
            preset.name = name;
            var trees = TREES[(int)Trees];
            (preset.GroupSpacing, preset.GroupRadius, preset.Clearings) = (trees.Spacing, trees.Radius, trees.Clearings);
            var wooded = Trees != WildTrees.None;
            var around = wooded ? PresetSpot.AroundGroups : PresetSpot.Between;

            void Share(List<StudioEntry> kind, int form, PresetSpot spot, float perHectare)
            {
                if (perHectare <= 0f || kind.Count == 0) return;
                foreach (var entry in kind)
                {
                    var item = PlacementPrefabs.NewItem(entry, form, spot, Mathf.Min(perHectare / kind.Count, PresetItem.MOST_PER_HECTARE));
                    (item.LeastScale, item.MostScale) = (LEAST_SCALE, MOST_SCALE);
                    preset.Items.Add(item);
                }
            }

            var treeKinds = species.FindAll(entry => entry is TreeSpecies);
            var bushes = species.FindAll(entry => entry is BushSpecies);
            var rocks = species.FindAll(entry => entry is RockSpecies);
            var logs = species.FindAll(entry => entry is LogSpecies);
            var water = species.FindAll(entry => entry is WaterSpecies);
            Share(treeKinds, (int)TreeForm.Grown, PresetSpot.InGroups, trees.PerHectare);
            if (wooded) Share(treeKinds, (int)TreeForm.Sapling, PresetSpot.AroundGroups, SAPLINGS[Undergrowth]);
            Share(bushes, 0, around, BUSHES[Undergrowth]);
            for (var size = 0; size < ROCK_SIZES.Length; size++) Share(rocks, size, PresetSpot.Between, BOULDERS[Rocks] * ROCK_SIZES[size]);
            foreach (var (form, share) in LOG_FORMS) Share(logs, form, around, LOGS[Deadwood] * share);
            if (wooded)
            {
                Share(treeKinds, (int)TreeForm.Dead, PresetSpot.InGroups, DEAD[Deadwood]);
                Share(treeKinds, (int)TreeForm.Fallen, PresetSpot.AroundGroups, FALLEN[Deadwood]);
            }
            Share(water, 0, PresetSpot.Water, WATER_PLANTS[Water]);
            if (Rocks > 0)
                for (var size = 0; size < 2; size++) Share(rocks, size, PresetSpot.Water, SUNKEN_ROCKS[Water] * (size == 0 ? 0.65f : 0.35f));
            if (Deadwood > 0) Share(logs, (int)LogForm.Broken, PresetSpot.Water, SUNKEN_LOGS[Water]);
            return preset;
        }

        #endregion
    }

    /// <summary>
    /// The mixes of the areas of one PlantDocument as PlacementPresets: the species picked for each area once (by the biomes under
    /// it and its sub-zone's zone), kept until <see cref="Dispose"/>. They are never saved as assets.
    /// </summary>
    internal sealed class WildMixes : IDisposable
    {
        private readonly Dictionary<int, (PlacementPreset Preset, List<StudioEntry> Species)> _areas = new();
        private List<StudioEntry> _library;

        /// <summary>The area's mix as a preset, or null when nothing grows there (or its sub-zone is gone).</summary>
        internal PlacementPreset Get(PlantArea area, ZoneLayout layout) => Find(area, layout).Preset;

        /// <summary>The species the area's mix uses: suited to where it is, less those left out.</summary>
        internal List<StudioEntry> Species(PlantArea area, ZoneLayout layout) => Find(area, layout).Species;

        private (PlacementPreset Preset, List<StudioEntry> Species) Find(PlantArea area, ZoneLayout layout)
        {
            if (_areas.TryGetValue(area.ID, out var found)) return found;
            var (mix, biomes, zone) = Where(area, layout);
            if (mix == null || !mix.Grows || mix.Problem() != null) return _areas[area.ID] = (null, new List<StudioEntry>());
            _library ??= WildMix.Library();
            var species = WildMix.Suited(_library, biomes, zone);
            species.RemoveAll(entry => mix.Excluded.Contains(WildMix.Guid(entry)));
            return _areas[area.ID] = (mix.Preset(area.Name, species), species);
        }

        /// <summary>The mix that rules an area (its sub-zone's, or its own), the biomes under the ground it fills, and its zone's name.</summary>
        internal static (WildMix Mix, List<string> Biomes, string Zone) Where(PlantArea area, ZoneLayout layout)
        {
            if (layout == null) return (null, new List<string>(), null);
            if (area.FillsSubzone > 0)
            {
                var subzone = layout.FindSubzone(area.FillsSubzone, out var zone);
                if (subzone == null) return (null, new List<string>(), null);
                return (subzone.Wilderness, WildMix.Biomes(subzone.Bounds(), place => layout.Locate(place, out _) == subzone), zone.Name);
            }
            return (area.Growth, WildMix.Biomes(area.Bounds(), place => area.Contains(place) && layout.Locate(place, out _) == null), null);
        }

        public void Dispose()
        {
            foreach (var (preset, _) in _areas.Values)
                if (preset != null) UnityEngine.Object.DestroyImmediate(preset);
            _areas.Clear();
            _library = null;
        }
    }
}
