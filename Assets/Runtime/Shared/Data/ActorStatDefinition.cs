using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Serialization;

namespace Game.Shared.Data
{
    /// <summary>Identifies how a stat's base value is calculated.</summary>
    public enum ActorStatBaseValueMode { Fixed, Derived, Rating }
    /// <summary>Identifies which clients receive stat updates.</summary>
    public enum ActorStatReplicationMode { Server, Owner, Observers }

    /// <summary>Identifies the combat contribution of a creature-specific statistic.</summary>
    public enum ActorStatCreatureBonusKind
    {
        None = 0,
        Attack = 1,
        Defence = 2
    }

    /// <summary>
    /// Defines a stat that an actor can have.
    /// </summary>
    [CreateAssetMenu(fileName = "ActorStatDefinition_", menuName = "NinthAge/Definitions/Actor Stat Definition")]
    public class ActorStatDefinition : DataDefinition
    {
        [DefinitionEditorField("General", 0, 30)]
        [SerializeField]
        [TextArea(3, 5)]
        [FormerlySerializedAs("description")]
        private string _description;

        [DefinitionEditorField("General", 0, 20)]
        [SerializeField]
        [FormerlySerializedAs("icon")]
        private Sprite _icon;
        /// <summary>Gets the stat icon.</summary>
        public Sprite Icon => _icon;

        [DefinitionEditorField("Base Value", 10, 20)]
        [SerializeField]
        [FormerlySerializedAs("baseValueMode")]
        private ActorStatBaseValueMode _baseValueMode;

        [DefinitionEditorField("Base Value", 10, 30, ShowWhenField = nameof(_baseValueMode), ShowWhenValues = new string[] { nameof(ActorStatBaseValueMode.Fixed) })]
        [SerializeField]
        [FormerlySerializedAs("baseValue")]
        private float _baseValue;

        [DefinitionEditorField("Base Value", 10, 40, ShowWhenField = nameof(_baseValueMode), ShowWhenValues = new string[] { nameof(ActorStatBaseValueMode.Derived), nameof(ActorStatBaseValueMode.Rating) })]
        [SerializeField]
        [FormerlySerializedAs("sourceStat")]
        private ActorStatDefinition _sourceStat;

        [DefinitionEditorField("Base Value", 10, 50, ShowWhenField = nameof(_baseValueMode), ShowWhenValues = new string[] { nameof(ActorStatBaseValueMode.Derived), nameof(ActorStatBaseValueMode.Rating) }, Renderer = "ActorStatMultiplier")]
        [SerializeField]
        [FormerlySerializedAs("multiplier")]
        private float _multiplier = 0f;

        [DefinitionEditorField("General", 0, 50)]
        [SerializeField]
        [FormerlySerializedAs("replicationMode")]
        private ActorStatReplicationMode _replicationMode = ActorStatReplicationMode.Owner;
        /// <summary>Gets the stat replication mode.</summary>
        public ActorStatReplicationMode ReplicationMode => _replicationMode;

        [DefinitionEditorField("General", 0, 60)]
        [SerializeField]
        [FormerlySerializedAs("tags")]
        private List<string> _tags = new();
        /// <summary>Gets the tags assigned to this stat.</summary>
        public List<string> Tags => _tags;

        [DefinitionEditorField("General", 0, 70, Label = "Creature Bonus Kind")]
        [SerializeField] private ActorStatCreatureBonusKind _creatureBonusKind;

        [DefinitionEditorField("General", 0, 80, Label = "Creature Type",
            ShowWhenField = nameof(_creatureBonusKind),
            ShowWhenValues = new string[]
            {
                nameof(ActorStatCreatureBonusKind.Attack),
                nameof(ActorStatCreatureBonusKind.Defence)
            })]
        [SerializeField] private CreatureType _creatureType;

        /// <summary>Gets the combat contribution of a creature-specific statistic.</summary>
        public ActorStatCreatureBonusKind CreatureBonusKind => _creatureBonusKind;

        /// <summary>Gets the broad creature type to which the statistic applies.</summary>
        public CreatureType CreatureType => _creatureType;

        /// <summary>
        /// Detailed description of this stat. This may appear in the character sheet.
        /// </summary>
        public string Description => _description;

        /// <summary>
        /// Determines how the base value of this stat is calculated (e.g. fixed value, derived from other stats).
        /// This can be used to control how the stat is initialized and updated.
        /// </summary>
        public ActorStatBaseValueMode BaseValueMode => _baseValueMode;

        /// <summary>
        /// The base value of this stat. Its meaning depends on the BaseValueMode (e.g. fixed value, multiplier, etc.).
        /// This can be used as the starting point for calculating the current value of the stat.
        /// </summary>
        public float BaseValue => _baseValue;

        /// <summary>
        /// For derived stats, this is the source stat that this stat is based on.
        /// This can be used to establish dependencies between stats and control how derived stats are calculated.
        /// </summary>
        public ActorStatDefinition SourceStat => _sourceStat;

        /// <summary>
        /// Multiplier applied to the source stat to calculate the derived stat's value.
        /// This can be used to scale the effect of the source stat on the derived stat.
        /// </summary>
        public float Multiplier => _multiplier;

        protected override string AssetPrefix => "ActorStat";

        /// <summary>Validates the authored creature-specific stat configuration.</summary>
        public override bool IsValid()
        {
            if (!base.IsValid())
                return false;

            if (!Enum.IsDefined(typeof(ActorStatCreatureBonusKind), _creatureBonusKind))
            {
                Debug.LogError($"[ActorStatDefinition] Definition '{DefinitionID}' has invalid CreatureBonusKind value {(int)_creatureBonusKind}.", this);
                return false;
            }

            if (!Enum.IsDefined(typeof(CreatureType), _creatureType))
            {
                Debug.LogError($"[ActorStatDefinition] Definition '{DefinitionID}' has invalid CreatureType value {(int)_creatureType}.", this);
                return false;
            }

            if (_creatureBonusKind == ActorStatCreatureBonusKind.None)
            {
                if (_creatureType != Game.Shared.Data.CreatureType.None)
                {
                    Debug.LogError($"[ActorStatDefinition] Definition '{DefinitionID}' must have CreatureType None when CreatureBonusKind is None.", this);
                    return false;
                }

                if (DefinitionID.StartsWith("attack_vs_", StringComparison.Ordinal)
                    || DefinitionID.StartsWith("defence_vs_", StringComparison.Ordinal))
                {
                    Debug.LogError($"[ActorStatDefinition] Definition '{DefinitionID}' uses a reserved creature bonus ID without scoped metadata.", this);
                    return false;
                }

                return true;
            }

            if (_creatureType == Game.Shared.Data.CreatureType.None)
            {
                Debug.LogError($"[ActorStatDefinition] Definition '{DefinitionID}' must specify a CreatureType for its creature bonus.", this);
                return false;
            }

            if (BaseValueMode != ActorStatBaseValueMode.Fixed)
            {
                Debug.LogError($"[ActorStatDefinition] Definition '{DefinitionID}' must use Fixed BaseValueMode for a creature bonus.", this);
                return false;
            }

            if (BaseValue != 0f)
            {
                Debug.LogError($"[ActorStatDefinition] Definition '{DefinitionID}' must have BaseValue 0 for a creature bonus.", this);
                return false;
            }

            if (SourceStat != null)
            {
                Debug.LogError($"[ActorStatDefinition] Definition '{DefinitionID}' must have no SourceStat for a creature bonus.", this);
                return false;
            }

            if (Multiplier != 0f)
            {
                Debug.LogError($"[ActorStatDefinition] Definition '{DefinitionID}' must have Multiplier 0 for a creature bonus.", this);
                return false;
            }

            string prefix = _creatureBonusKind == ActorStatCreatureBonusKind.Attack ? "attack_vs_" : "defence_vs_";
            string expectedID = prefix + _creatureType.ToString().ToLowerInvariant();
            if (!string.Equals(DefinitionID, expectedID, StringComparison.Ordinal))
            {
                Debug.LogError($"[ActorStatDefinition] Definition '{DefinitionID}' must use ID '{expectedID}' for its creature bonus.", this);
                return false;
            }

            return true;
        }
    }
}
