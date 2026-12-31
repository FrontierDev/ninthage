using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>Where in a group, or between the groups, something of a mix stands. Water: laid by the shore and in the water, not by
    /// the groups (water plants by their habit, sunken boulders and logs on the bed).</summary>
    public enum PresetSpot { InGroups = 0, AroundGroups = 1, Between = 2, Water = 3 }

    /// <summary>One thing a mix places: a form of a tree, bush, boulder or log of the library, how often and how close.</summary>
    [Serializable]
    public sealed class PresetItem
    {
        internal const float MOST_PER_HECTARE = 400f;
        internal const float LEAST_ROOM = 0.2f, MOST_ROOM = 30f;
        internal const float LEAST_SCALE = 0.5f, MOST_SCALE = 2f;

        public StudioEntry Species;                    // a TreeSpecies, BushSpecies, RockSpecies or LogSpecies
        public int Form;                               // index into PlacementPrefabs.Forms(Species)
        public PresetSpot Spot = PresetSpot.InGroups;
        public float PerHectare = 10f;                 // on average, over the whole area, before the area's Density
        public float Room = 2f;                        // metres round its middle that nothing else of its group stands in
        public float MaxSlope = 35f;                   // degrees: none is placed on ground steeper than this
        public float LeastScale = 0.9f, MostScale = 1.1f;
    }

    /// <summary>
    /// A placement preset: a mix of trees, bushes, boulders and logs, and how they gather into loose groups with open ground between
    /// them, as PlacementLayout lays it out. Made from a sub-zone's wilderness mix (WildMixes) and never saved as an asset.
    /// <see cref="Homes"/> is not used.
    /// </summary>
    public sealed class PlacementPreset : ScriptableObject
    {
        internal const float LEAST_SPACING = 6f, MOST_SPACING = 200f;
        internal const float LEAST_RADIUS = 1f;
        internal const float MOST_CLEARINGS = 0.9f;
        internal const int MOST_ITEMS = 32;

        public StudioHomes Homes = new();
        public float GroupSpacing = 48f;   // metres between the middles of neighbouring groups
        public float GroupRadius = 14f;    // metres: how far a group's members stand from its middle
        public float Clearings = 0.25f;    // share of the places for a group that stay open ground
        public List<PresetItem> Items = new();

        /// <summary>
        /// The reason the preset can't be laid out, or null when it can. Only this is checked: an item whose species is gone or has
        /// no saved prefabs is skipped where it is placed, and said so there.
        /// </summary>
        internal string Problem()
        {
            if (!(GroupSpacing >= LEAST_SPACING && GroupSpacing <= MOST_SPACING)) return $"{name}: the group spacing is out of bounds.";
            if (!(GroupRadius >= LEAST_RADIUS && GroupRadius <= GroupSpacing)) return $"{name}: the group radius is out of bounds.";
            if (!(Clearings >= 0f && Clearings <= MOST_CLEARINGS)) return $"{name}: the share of clearings is out of bounds.";
            if (Items == null || Items.Count > MOST_ITEMS) return $"{name}: it has more than {MOST_ITEMS} items.";
            foreach (var item in Items)
            {
                if (item == null) return $"{name}: an item is empty.";
                if (!(item.PerHectare >= 0f && item.PerHectare <= PresetItem.MOST_PER_HECTARE)
                    || !(item.Room >= PresetItem.LEAST_ROOM && item.Room <= PresetItem.MOST_ROOM)
                    || !(item.MaxSlope >= 0f && item.MaxSlope <= 90f)
                    || !(item.LeastScale >= PresetItem.LEAST_SCALE && item.LeastScale <= item.MostScale && item.MostScale <= PresetItem.MOST_SCALE)
                    || !Enum.IsDefined(typeof(PresetSpot), item.Spot))
                    return $"{name}: an item has a number out of bounds.";
            }
            return null;
        }

        /// <summary>The colour that stands for it in the library: that of its first item.</summary>
        internal Color Swatch => Items.Count > 0 && Items[0] != null && Items[0].Species != null ? Items[0].Species.Swatch : new Color(0.55f, 0.6f, 0.5f);
    }
}
