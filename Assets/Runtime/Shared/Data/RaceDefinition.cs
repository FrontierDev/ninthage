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
