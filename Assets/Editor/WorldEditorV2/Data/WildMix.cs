using System;
using System.Collections.Generic;
using Game.Editor.TreeStudio;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>One thing a sub-zone's wilderness holds: a form of a tree, bush, boulder or log of the Tree Studio's library, how often and how close.</summary>
    [Serializable]
    internal sealed class WildItem
    {
        /// <summary>The GUID of the species asset (a TreeSpecies, BushSpecies, RockSpecies or LogSpecies).</summary>
        public string Species = "";
        /// <summary>Index into PlacementPrefabs.Forms of the species.</summary>
        public int Form;
        public PresetSpot Spot = PresetSpot.InGroups;
        /// <summary>On average, in a hectare of painted wilderness, before the wilderness area's Density.</summary>
        public float PerHectare = 10f;
        /// <summary>Metres round its middle that nothing else of its group stands in; also how far it keeps from roads.</summary>
        public float Room = 2f;
        /// <summary>Degrees: none is placed on ground steeper than this.</summary>
        public float MaxSlope = 35f;
        public float LeastScale = 0.9f, MostScale = 1.1f;

        /// <summary>The species asset, or null when it is gone.</summary>
        internal StudioEntry Entry() => string.IsNullOrEmpty(Species) ? null : AssetDatabase.LoadAssetAtPath<StudioEntry>(AssetDatabase.GUIDToAssetPath(Species));
    }

    /// <summary>
    /// What grows in a sub-zone's wilderness: the trees, bushes, boulders and logs, and how they gather into loose groups with open
    /// ground between them. Set in the Gameplay Editor's Zones tab and saved with the sub-zone (ZoneLayout). The Environment Editor's
    /// Wilderness tab paints where wilderness is; each spot there takes the mix of the sub-zone it lies in (PlantDocument.Lay).
    /// </summary>
    [Serializable]
    internal sealed class WildMix
    {
        public float GroupSpacing = 48f;   // metres between the middles of neighbouring groups
        public float GroupRadius = 14f;    // metres: how far a group's members stand from its middle
        public float Clearings = 0.25f;    // share of the places for a group that stay open ground
        public List<WildItem> Items = new();

        /// <summary>The reason the mix breaks the rules, or null when it keeps them. A species that is gone is not a rule: it is skipped where it would be placed.</summary>
        internal string Problem()
        {
            if (!(GroupSpacing >= PlacementPreset.LEAST_SPACING && GroupSpacing <= PlacementPreset.MOST_SPACING)) return "its wilderness group spacing is out of bounds.";
            if (!(GroupRadius >= PlacementPreset.LEAST_RADIUS && GroupRadius <= GroupSpacing)) return "its wilderness group radius is out of bounds.";
            if (!(Clearings >= 0f && Clearings <= PlacementPreset.MOST_CLEARINGS)) return "its wilderness share of clearings is out of bounds.";
            if (Items == null || Items.Count > PlacementPreset.MOST_ITEMS) return $"its wilderness has more than {PlacementPreset.MOST_ITEMS} things.";
            foreach (var item in Items)
            {
                if (item == null || item.Species == null || item.Form < 0) return "its wilderness has an empty thing.";
                if (!(item.PerHectare >= 0f && item.PerHectare <= PresetItem.MOST_PER_HECTARE)
                    || !(item.Room >= PresetItem.LEAST_ROOM && item.Room <= PresetItem.MOST_ROOM)
                    || !(item.MaxSlope >= 0f && item.MaxSlope <= 90f)
                    || !(item.LeastScale >= PresetItem.LEAST_SCALE && item.LeastScale <= item.MostScale && item.MostScale <= PresetItem.MOST_SCALE)
                    || !Enum.IsDefined(typeof(PresetSpot), item.Spot))
                    return "its wilderness has a thing with a number out of bounds.";
            }
            return null;
        }

        /// <summary>Whether anything would be placed: at least one thing with a number a hectare above 0.</summary>
        internal bool Grows => Items != null && Items.Exists(item => item != null && item.PerHectare > 0f);

        /// <summary>A copy, for "Copy from".</summary>
        internal WildMix Copy() => JsonUtility.FromJson<WildMix>(JsonUtility.ToJson(this));
    }

    /// <summary>
    /// The sub-zones' mixes as PlacementPresets, which PlacementLayout lays out: made once each and kept until <see cref="Dispose"/>.
    /// They are never saved as assets.
    /// </summary>
    internal sealed class WildMixes : IDisposable
    {
        private readonly Dictionary<int, PlacementPreset> _presets = new();
        private readonly Dictionary<string, StudioEntry> _species = new();

        /// <summary>The sub-zone's mix, or null when it grows nothing or breaks the rules.</summary>
        internal PlacementPreset Get(LayoutSubzone subzone)
        {
            if (_presets.TryGetValue(subzone.ID, out var preset)) return preset;
            var mix = subzone.Wilderness;
            if (mix == null || !mix.Grows || mix.Problem() != null) return _presets[subzone.ID] = null;
            preset = ScriptableObject.CreateInstance<PlacementPreset>();
            preset.hideFlags = HideFlags.HideAndDontSave;
            preset.name = subzone.Name;
            preset.GroupSpacing = mix.GroupSpacing;
            preset.GroupRadius = mix.GroupRadius;
            preset.Clearings = mix.Clearings;
            foreach (var item in mix.Items)
                preset.Items.Add(new PresetItem
                {
                    Species = Species(item.Species), Form = item.Form, Spot = item.Spot, PerHectare = item.PerHectare, Room = item.Room,
                    MaxSlope = item.MaxSlope, LeastScale = item.LeastScale, MostScale = item.MostScale
                });
            return _presets[subzone.ID] = preset;
        }

        private StudioEntry Species(string guid)
        {
            if (_species.TryGetValue(guid, out var entry)) return entry;
            return _species[guid] = string.IsNullOrEmpty(guid) ? null : AssetDatabase.LoadAssetAtPath<StudioEntry>(AssetDatabase.GUIDToAssetPath(guid));
        }

        public void Dispose()
        {
            foreach (var preset in _presets.Values)
                if (preset != null) UnityEngine.Object.DestroyImmediate(preset);
            _presets.Clear();
            _species.Clear();
        }
    }
}
