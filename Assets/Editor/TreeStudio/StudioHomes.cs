using System;
using System.Collections.Generic;

namespace Game.Editor.TreeStudio
{
    /// <summary>Where in the world something of the studio belongs: any number of biomes and zones, by name.</summary>
    [Serializable]
    public sealed class StudioHomes
    {
        /// <summary>The biomes of the world data, from hot to cold.</summary>
        internal static readonly string[] BIOMES =
        {
            "Hot desert", "Savanna", "Tropical seasonal forest", "Tropical rainforest", "Grassland", "Temperate deciduous forest", "Temperate rainforest",
            "Wetland", "Cold desert", "Taiga", "Tundra", "Glacier", "Cursed"
        };

        public List<string> Biomes = new();
        public List<string> Zones = new();   // as they are named in the World Editor

        /// <summary>Whether two things can stand in the same place.</summary>
        internal bool Shares(StudioHomes other) => Biomes.Exists(other.Biomes.Contains) || Zones.Exists(other.Zones.Contains);

        /// <summary>The biomes something of this type starts with.</summary>
        internal static string[] Usual(Enum type) => type switch
        {
            TreeArchetype.RoundBroadleaf => new[] { "Temperate deciduous forest", "Grassland", "Temperate rainforest" },
            TreeArchetype.TieredFir => new[] { "Taiga", "Temperate rainforest" },
            TreeArchetype.TallPine => new[] { "Taiga", "Temperate deciduous forest" },
            WildType.Parasol => new[] { "Savanna", "Tropical seasonal forest" },
            WildType.Veilwood => new[] { "Wetland", "Temperate rainforest" },
            WildType.Crosier => new[] { "Tropical rainforest", "Tropical seasonal forest" },
            WildType.Capwood => new[] { "Wetland", "Cursed" },
            WildType.Glasswood => new[] { "Glacier", "Cold desert" },
            WildType.Cinderwood => new[] { "Hot desert", "Cursed" },
            BushArchetype.Shrub => new[] { "Temperate deciduous forest", "Grassland", "Tropical seasonal forest" },
            BushArchetype.Thicket => new[] { "Temperate deciduous forest", "Temperate rainforest", "Tropical rainforest" },
            BushArchetype.Scrub => new[] { "Savanna", "Grassland", "Cold desert", "Tundra" },
            WildType.Fountain => new[] { "Savanna", "Tropical rainforest" },
            WildType.Bramble => new[] { "Wetland", "Cursed" },
            WildType.Thimble => new[] { "Wetland", "Temperate rainforest" },
            WildType.Geode => new[] { "Glacier", "Cold desert", "Cursed" },
            WildType.Mourner => new[] { "Tropical seasonal forest", "Savanna" },
            FlowerType.Daisy => new[] { "Grassland", "Temperate deciduous forest" },
            FlowerType.Poppy => new[] { "Grassland", "Savanna" },
            FlowerType.Bluebell => new[] { "Temperate deciduous forest", "Temperate rainforest" },
            FlowerType.Lupin => new[] { "Grassland", "Taiga", "Tundra" },
            FlowerType.Yarrow => new[] { "Grassland", "Cold desert", "Tundra" },
            FlowerType.Lantern => new[] { "Wetland", "Cursed" },
            FlowerType.Whorl => new[] { "Tropical rainforest", "Tropical seasonal forest" },
            FlowerType.Ember => new[] { "Hot desert", "Cursed" },
            FlowerType.Shard => new[] { "Glacier", "Cold desert" },
            FlowerType.Horn => new[] { "Tropical rainforest", "Wetland" },
            WaterType.Reed => new[] { "Wetland", "Grassland", "Temperate deciduous forest" },
            WaterType.Bulrush => new[] { "Wetland", "Temperate deciduous forest", "Savanna" },
            WaterType.Rush => new[] { "Wetland", "Grassland", "Taiga", "Tundra" },
            WaterType.Butterbur => new[] { "Temperate deciduous forest", "Temperate rainforest", "Grassland" },
            WaterType.Marigold => new[] { "Wetland", "Grassland", "Taiga", "Temperate deciduous forest" },
            WaterType.Waterlily => new[] { "Wetland", "Temperate deciduous forest", "Grassland", "Taiga" },
            WaterType.Crowfoot => new[] { "Grassland", "Temperate deciduous forest", "Temperate rainforest" },
            WaterType.Eelgrass => new[] { "Wetland", "Grassland", "Temperate deciduous forest", "Taiga" },
            WaterType.Lampreed => new[] { "Tropical rainforest", "Cursed" },
            WaterType.Dewcup => new[] { "Tropical rainforest", "Tropical seasonal forest", "Temperate rainforest" },
            WaterType.Moonpad => new[] { "Tropical rainforest", "Tropical seasonal forest" },
            WaterType.Veilweed => new[] { "Tropical rainforest", "Cursed" },
            WaterType.Murkfan => new[] { "Tropical seasonal forest", "Cursed" },
            WaterType.Chimney => new[] { "Tropical rainforest", "Glacier", "Cursed" },
            GroundType.MeadowDaisy => new[] { "Grassland", "Temperate deciduous forest" },
            GroundType.Buttercup => new[] { "Grassland", "Temperate deciduous forest", "Wetland" },
            GroundType.Clover => new[] { "Grassland", "Temperate deciduous forest" },
            GroundType.Violet => new[] { "Temperate deciduous forest", "Temperate rainforest" },
            GroundType.Harebell => new[] { "Grassland", "Taiga", "Tundra" },
            GroundType.Heather => new[] { "Taiga", "Tundra" },
            GroundType.Windflower => new[] { "Temperate deciduous forest", "Temperate rainforest", "Taiga" },
            GroundType.CottonGrass => new[] { "Wetland", "Tundra" },
            GroundType.Gazania => new[] { "Savanna", "Hot desert" },
            GroundType.BrownCap => new[] { "Temperate deciduous forest", "Temperate rainforest", "Taiga" },
            GroundType.RedCap => new[] { "Taiga", "Temperate deciduous forest" },
            GroundType.InkCap => new[] { "Temperate rainforest", "Grassland", "Wetland" },
            GroundType.Puffball => new[] { "Savanna", "Cold desert", "Grassland" },
            GroundType.Frostcup => new[] { "Glacier", "Cold desert", "Tundra" },
            GroundType.Snowbead => new[] { "Glacier", "Cold desert" },
            GroundType.Duneflare => new[] { "Hot desert" },
            GroundType.Sunspur => new[] { "Hot desert", "Savanna" },
            GroundType.Rainveil => new[] { "Tropical rainforest", "Tropical seasonal forest" },
            GroundType.Tuftstar => new[] { "Tropical seasonal forest", "Savanna", "Tropical rainforest" },
            GroundType.Mossbell => new[] { "Temperate rainforest", "Wetland", "Tropical rainforest" },
            GroundType.Ashcap => new[] { "Cursed" },
            GroundType.Paledrop => new[] { "Cursed" },
            RockType.Fieldstone => new[] { "Grassland", "Temperate deciduous forest", "Taiga", "Tundra" },
            RockType.Boulder => new[] { "Grassland", "Temperate deciduous forest", "Temperate rainforest", "Taiga", "Tundra" },
            RockType.Block => new[] { "Taiga", "Tundra", "Cold desert" },
            RockType.Slab => new[] { "Grassland", "Savanna", "Cold desert" },
            RockType.Outcrop => new[] { "Grassland", "Savanna", "Hot desert", "Cold desert" },
            RockType.Tor => new[] { "Grassland", "Savanna", "Taiga" },
            RockType.Crag => new[] { "Taiga", "Tundra", "Temperate rainforest" },
            RockType.Needle => new[] { "Tropical rainforest", "Hot desert" },
            RockType.Columns => new[] { "Tundra", "Temperate rainforest" },
            RockType.Arch => new[] { "Hot desert", "Savanna" },
            RockType.Fangs => new[] { "Cursed", "Wetland" },
            RockType.Shards => new[] { "Glacier", "Cold desert", "Cursed" },
            RockType.Ringstone => new[] { "Tropical rainforest", "Cursed" },
            RockType.Totem => new[] { "Hot desert", "Tropical seasonal forest" },
            LogType.Broadleaf => new[] { "Temperate deciduous forest", "Grassland", "Temperate rainforest" },
            LogType.Fir => new[] { "Taiga", "Temperate rainforest" },
            LogType.Pine => new[] { "Taiga", "Temperate deciduous forest" },
            LogType.Driftwood => new[] { "Wetland", "Hot desert", "Cold desert", "Tundra" },
            LogType.Parasol => new[] { "Savanna", "Tropical seasonal forest" },
            LogType.Veilwood => new[] { "Wetland", "Temperate rainforest" },
            LogType.Crosier => new[] { "Tropical rainforest", "Tropical seasonal forest" },
            LogType.Capwood => new[] { "Wetland", "Cursed" },
            LogType.Glasswood => new[] { "Glacier", "Cold desert" },
            LogType.Cinderwood => new[] { "Hot desert", "Cursed" },
            _ => Array.Empty<string>()
        };
    }
}
