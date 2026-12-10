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
    }
}
