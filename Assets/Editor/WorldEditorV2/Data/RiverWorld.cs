using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// What the World Editor knows about the land rivers cross: the biome (its painted regions, else the imported map) sets how
    /// much water there is and how it comes and goes over the year, the altitude how much of it runs, and the
    /// geology how the rock wears. How much land has drained into a river by there is worked out in RiverCourse_Water.
    /// </summary>
    internal static class RiverWorld
    {
        private const float FLOW_LOW = 1.3f;            // water at sea level and on the highest ground, as shares of the biome's:
        private const float FLOW_HIGH = 0.35f;          // up there more of it lies frozen
        private const float SNOW_FROM = 0.35f;          // share of the way up to the highest ground from which melting snow gives rivers
        private const float SNOW_FULL = 0.8f;           // a season of floods,
        private const float HIGH_FROM = 0.4f;           // share of the way up from which rivers begin to look like upland ones,
        private const float HIGH_FULL = 0.7f;           // and where they do in full
        private const float SNOW_SEASON = 0.75f;        // at least this strong
        private const float ROCK_DEPTH = 2f;            // metres below the ground the rock is read at
        private const float LEDGE_DIP = 35f;            // degrees of tilt at which beds no longer make level steps
        private const float LEDGE_THICK = 25f;          // metres of one kind of rock from which its steps are as broad as they get
        private const float LEDGE_MASSIVE = 0.55f;      // how far rock without beds breaks into steps along its cracks, as a share of level beds

        // By a word in a biome's name; the first that fits. Flow follows the runoff of real climates, with a temperate forest as 1.
        private static readonly (string Word, float Flow, float Season)[] DEFAULTS =
        {
            ("hot desert", 0.12f, 1f), ("cold desert", 0.2f, 0.9f), ("desert", 0.15f, 0.95f), ("savanna", 0.5f, 0.85f), ("steppe", 0.4f, 0.65f),
            ("grassland", 0.5f, 0.55f), ("tropical seasonal", 1.4f, 0.75f), ("tropical", 2.5f, 0.15f), ("temperate rain", 2f, 0.25f), ("temperate", 1f, 0.35f),
            ("taiga", 0.9f, 0.6f), ("tundra", 0.7f, 0.75f), ("glacier", 1.3f, 0.85f), ("wetland", 1.2f, 0.1f)
        };

        private static BiomeRegionGrid _regions;
        private static GeologyField _geology;
        private static string _regionsStamp, _geologyStamp;

        /// <summary>
        /// What the land makes of a river anywhere in the world, or null when the World Editor has saved nothing about it.
        /// <paramref name="problem"/> says what is missing, else null. Adds to the document the biomes it does not have yet.
        /// </summary>
        internal static RiverCourse.Site Open(WaterDocument document, WaterGround ground, out string problem)
        {
            var fields = WaterWind.Fields(out problem);
            BiomeRegionGrid regions = null;
            GeologyField geology = null;
            try
            {
                var key = AzgaarEnvironmentalFields.TerrainKey(Path.Combine(WorldAuthoringDefinition.DATA_PATH, "heightmap.f32"));
                regions = Kept(TerrainTextureStore.StorePath(key), ref _regionsStamp, ref _regions, () => TerrainTextureStore.Open(key)?.Regions);
                geology = Kept(GeologyStore.StorePath(key), ref _geologyStamp, ref _geology, () =>
                {
                    var world = JsonUtility.FromJson<WorldAuthoringDefinition>(File.ReadAllText(Path.Combine(WorldAuthoringDefinition.DATA_PATH, "world.json")));
                    var saved = GeologyStore.Open(world, key, out _);
                    return saved != null ? new GeologyField(saved) : null;
                });
                if (geology == null) problem = Join(problem, "The World Editor has no saved geology for this world, so all rock counts as average.");
            }
            catch (Exception e) when (e is IOException || e is InvalidDataException || e is ArgumentException)
            {
                problem = Join(problem, $"The World Editor's geology or biome regions could not be read: {e.Message}");
            }
            if (fields == null && geology == null) return null;
            AddClimates(document, fields);
            return From(document, fields, regions, geology, float.IsNaN(ground.Sea) ? 0f : ground.Sea, ground.Top);
        }

        /// <summary>Adds a row to the document for every biome of the map that has none, from its name.</summary>
        internal static void AddClimates(WaterDocument document, AzgaarEnvironmentalFields fields)
        {
            for (var i = 0; fields != null && i < fields.BiomeCount && document.Climates.Count < WaterDocument.MAX_CLIMATES; i++)
            {
                var biome = fields.GetBiome(i);
                if (biome.ID == 0 || document.Climates.Exists(climate => climate.BiomeID == biome.ID)) continue;
                document.Climates.Add(Default(biome.ID, biome.Name));
            }
        }

        /// <summary>What a biome starts with.</summary>
        internal static RiverClimate Default(int id, string name)
        {
            var climate = new RiverClimate { BiomeID = id, Name = name };
            foreach (var (word, flow, season) in DEFAULTS)
            {
                if (name.IndexOf(word, StringComparison.OrdinalIgnoreCase) < 0) continue;
                (climate.Flow, climate.Season) = (flow, season);
                break;
            }
            return climate;
        }

        /// <summary>The same from data already read; any of it may be null. <paramref name="sea"/> and <paramref name="top"/> are the world Y of the sea and of the highest ground.</summary>
        internal static RiverCourse.Site From(WaterDocument document, AzgaarEnvironmentalFields fields, BiomeRegionGrid regions, GeologyField geology, float sea, float top)
        {
            var climates = new Dictionary<int, RiverClimate>();
            foreach (var climate in document.Climates) climates[climate.BiomeID] = climate;
            return (place, height) =>
            {
                float flow = RiverSite.AVERAGE_FLOW, season = RiverSite.AVERAGE_SEASON;
                var region = regions?.RegionAt(place.x, place.y) ?? 0;
                int biome = region != 0 ? regions.GetRegion(region).BiomeID : fields?.SampleAt(place.x, place.y).BiomeID ?? 0;
                if (climates.TryGetValue(biome, out var found)) (flow, season) = (found.Flow, found.Season);
                var up = Mathf.Clamp01((height - sea) / Mathf.Max(top - sea, 1f));
                flow *= Mathf.Lerp(FLOW_LOW, FLOW_HIGH, up);
                season = Mathf.Lerp(season, Mathf.Max(season, SNOW_SEASON), RiverCourse.SmoothStep(SNOW_FROM, SNOW_FULL, up));

                float hard = 0f, blocks = RiverSite.AVERAGE_BLOCKS, ledge = 0f;
                if (geology != null && geology.TrySampleAt(place.x, height - ROCK_DEPTH, place.y, out var sample))
                {
                    float competence = (float)sample.Material.Competence, wear = (float)sample.Material.Hydraulic, fracture = (float)sample.Material.Fracture;
                    hard = Mathf.Clamp(0.5f * (competence - 0.6f) / 0.3f + 0.5f * (0.45f - wear) / 0.3f, -1f, 1f);
                    // Strong rock with some cracks falls in blocks; weak rock crumbles.
                    blocks = Mathf.Clamp01(RiverCourse.SmoothStep(0.2f, 0.75f, competence) * Mathf.Lerp(0.6f, 1.1f, fracture) + 0.05f);
                    // Strong rock keeps an edge where it breaks. Level beds break into broad steps, tilted ones into a rough slope, and
                    // rock without beds only along its cracks. Weak rock wears smooth.
                    var beds = sample.HasBedding
                        ? (1f - RiverCourse.SmoothStep(0.3f * LEDGE_DIP, LEDGE_DIP, Mathf.Abs((float)sample.Dip))) * Mathf.Lerp(0.5f, 1f, Mathf.Clamp01((float)sample.EffectiveThickness / LEDGE_THICK))
                        : LEDGE_MASSIVE * Mathf.Lerp(0.7f, 1.2f, fracture);
                    ledge = Mathf.Clamp01(RiverCourse.SmoothStep(0.3f, 0.6f, competence) * beds);
                }
                return new RiverSite(flow, season, hard, blocks, ledge, RiverCourse.SmoothStep(HIGH_FROM, HIGH_FULL, up));
            };
        }

        private static T Kept<T>(string path, ref string stamp, ref T kept, Func<T> read) where T : class
        {
            var now = File.Exists(path) ? path + "|" + FileHashCache.StampOf(path) : null;
            if (now == stamp) return kept;
            stamp = null;
            kept = now != null ? read() : null;
            stamp = now;
            return kept;
        }

        private static string Join(string first, string second) => first == null ? second : first + " " + second;
    }
}
