using System;
using System.Collections.Generic;
using Game.Shared.Runtime.Actors;
using UnityEngine;
using UnityEngine.Serialization;

namespace Game.Shared.Data
{
    [System.Serializable]
    /// <summary>Defines a faction reputation granted when a character starts.</summary>
    public class PlayerStartingReputation
    {
        /// <summary>Gets or sets the starting faction.</summary>
        public FactionDefinition Faction;
        /// <summary>Gets or sets the starting reputation.</summary>
        public int Reputation;
    }

    /// <summary>
    /// Defines a player race (e.g. Human, Elf, Dwarf).
    /// </summary>
    [CreateAssetMenu(fileName = "RaceDefinition_", menuName = "NinthAge/Definitions/Race Definition")]
    public class RaceDefinition : DataDefinition
    {
        /// <summary>Directory containing client-only character-selection environment scenes.</summary>
        public const string CHARACTER_SELECTION_BACKGROUND_SCENE_DIRECTORY =
            "Assets/Runtime/Client/Scenes/CharacterSelection/";

        [DefinitionEditorField("General", 0, 30)]
        [SerializeField]
        [TextArea(3, 5)]
        [FormerlySerializedAs("description")]
        private string _description;

        [DefinitionEditorField("General", 0, 20)]
        [SerializeField]
        [FormerlySerializedAs("icon")]
        private Sprite _icon;

        [DefinitionEditorField("General", 0, 40)]
        [SerializeField]
        [FormerlySerializedAs("isPlayable")]
        private bool _isPlayable;

        [DefinitionEditorField("General", 0, 50)]
        [SerializeField]
        [FormerlySerializedAs("defaultPVPFaction")]
        private FactionDefinition _defaultPVPFaction;
        /// <summary>Gets the default player-versus-player faction.</summary>
        public FactionDefinition DefaultPVPFaction => _defaultPVPFaction;

        [DefinitionEditorField("General", 0, 60,
            Label = "Character Selection Background",
            Renderer = "CharacterSelectionBackgroundScene")]
        [SerializeField]
        private string _characterSelectionBackgroundScenePath;

        /// <summary>Gets the authored build scene path for this race's character-selection background.</summary>
        public string CharacterSelectionBackgroundScenePath => _characterSelectionBackgroundScenePath;

        [DefinitionEditorField("General", 0, 70, Label = "Disallowed Classes")]
        [SerializeField]
        private List<ClassDefinition> _disallowedClasses = new();

        /// <summary>Gets the classes explicitly excluded for this race.</summary>
        public IReadOnlyList<ClassDefinition> DisallowedClasses => _disallowedClasses;

        /// <summary>Reports whether this race permits the given class.</summary>
        public bool AllowsClass(ClassDefinition definition) =>
            definition != null && !_disallowedClasses.Contains(definition);

        [DefinitionEditorField("Starting State", 10, 20, Label = "Starting Location ID")]
        [SerializeField]
        private string _startingLocationID;
        /// <summary>Gets the stable authored starting location ID.</summary>
        public string StartingLocationID => _startingLocationID;

        [DefinitionEditorField("Starting State", 10, 30)]
        [SerializeField]
        [FormerlySerializedAs("startingReputations")]
        private List<PlayerStartingReputation> _startingReputations = new();
        /// <summary>Gets the starting reputation entries.</summary>
        public IReadOnlyList<PlayerStartingReputation> StartingReputations => _startingReputations;

        [DefinitionEditorField("Base Stats", 20, 20, Renderer = "RaceBaseStats")]
        [SerializeField]
        [FormerlySerializedAs("baseStats")]
        private List<ActorStatBaseEntry> _baseStats = new();
        /// <summary>Gets the base stats for the race.</summary>
        public IReadOnlyList<ActorStatBaseEntry> BaseStats => _baseStats;

        [DefinitionEditorField("Growth", 30, 20, Renderer = "RaceStatGrowth")]
        [SerializeField]
        private List<RaceStatGrowth> _statGrowthPerLevel = new();

        /// <summary>Gets racial stat growth applied for each level after level one.</summary>
        public IReadOnlyList<RaceStatGrowth> StatGrowthPerLevel => _statGrowthPerLevel;

        /// <summary>
        /// Detailed description of this race.
        /// </summary>
        public string Description => _description;

        /// <summary>
        /// Icon sprite for UI display.
        /// </summary>
        public Sprite Icon => _icon;

        /// <summary>
        /// Indicates if this race is playable by the player.
        /// </summary>
        public bool IsPlayable => _isPlayable;

        /// <inheritdoc />
        public override bool IsValid()
        {
            if (!base.IsValid())
                return false;
            if (_statGrowthPerLevel == null)
            {
                Debug.LogError($"[{GetType().Name}] Race '{DefinitionID}' has a null stat growth list.");
                return false;
            }

            var growthStatIDs = new HashSet<string>();
            ActorStatDefinitionLibrary statLibrary = _statGrowthPerLevel.Count > 0
                ? ActorStatDefinitionLibrary.Instance
                : null;
            foreach (RaceStatGrowth growth in _statGrowthPerLevel)
            {
                if (growth.Stat == null)
                {
                    Debug.LogError($"[{GetType().Name}] Race '{DefinitionID}' has stat growth with no stat definition.");
                    return false;
                }

                if (float.IsNaN(growth.FlatPerLevel) || float.IsInfinity(growth.FlatPerLevel))
                {
                    Debug.LogError($"[{GetType().Name}] Race '{DefinitionID}' has non-finite growth for stat '{growth.Stat.DefinitionID}'.");
                    return false;
                }

                if (string.IsNullOrWhiteSpace(growth.Stat.DefinitionID) ||
                    !ReferenceEquals(statLibrary.GetDefinition(growth.Stat.DefinitionID), growth.Stat))
                {
                    Debug.LogError($"[{GetType().Name}] Race '{DefinitionID}' has noncanonical stat growth reference '{growth.Stat.DefinitionID}'.");
                    return false;
                }

                if (!growthStatIDs.Add(growth.Stat.DefinitionID))
                {
                    Debug.LogError($"[{GetType().Name}] Race '{DefinitionID}' has duplicate growth for stat '{growth.Stat.DefinitionID}'.");
                    return false;
                }
            }

            if (_disallowedClasses == null)
            {
                Debug.LogError($"[{GetType().Name}] Race '{DefinitionID}' has a null disallowed classes list");
                return false;
            }

            var disallowedClasses = new HashSet<ClassDefinition>();
            foreach (ClassDefinition classDefinition in _disallowedClasses)
            {
                if (classDefinition == null || !disallowedClasses.Add(classDefinition))
                {
                    Debug.LogError($"[{GetType().Name}] Race '{DefinitionID}' has a null or duplicate disallowed class");
                    return false;
                }
            }
            if (_isPlayable && string.IsNullOrWhiteSpace(_startingLocationID))
            {
                Debug.LogError($"[{GetType().Name}] Playable race '{DefinitionID}' has no StartingLocationID");
                return false;
            }

            return true;
        }

        protected override string AssetPrefix => "Race";
    }
}
