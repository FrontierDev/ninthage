using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Shared.Data
{
    /// <summary>Identifies how a resource's base value is authored.</summary>
    public enum ResourceValueMode { Fixed = 0, Derived = 1 }
    /// <summary>Identifies how a resource's regeneration is authored.</summary>
    public enum ResourceRegenMode { Fixed = 0, Derived = 1 }
    /// <summary>Identifies how a resource is resolved after offline time.</summary>
    public enum ResourceOfflinePolicy { Unchanged = 0, Regenerate = 1, Decay = 2, Reset = 3 }
    /// <summary>Identifies which clients receive resource updates.</summary>
    public enum ResourceReplicationMode { Server = 0, Owner = 1, Observers = 2 }

    /// <summary>Defines the authored settings for a resource.</summary>
    [CreateAssetMenu(fileName = "ResourceDefinition_", menuName = "NinthAge/Definitions/Resource Definition")]
    public class ResourceDefinition : DataDefinition
    {
        [DefinitionEditorField("General", 0, 20)]
        [SerializeField] private Sprite _icon;
        [DefinitionEditorField("General", 0, 30)]
        [SerializeField, TextArea(3, 5)] private string _description;
        [DefinitionEditorField("General", 0, 40)]
        [SerializeField] private Color _barColor = Color.white;
        [DefinitionEditorField("General", 0, 50)]
        [SerializeField] private bool _isSpecial;
        [DefinitionEditorField("General", 0, 60)]
        [SerializeField] private ResourceReplicationMode _replicationMode = ResourceReplicationMode.Owner;
        [DefinitionEditorField("General", 0, 70)]
        [SerializeField] private List<string> _tags = new();

        [DefinitionEditorField("Base Value", 10, 20)]
        [SerializeField] private ResourceValueMode _valueMode;
        [DefinitionEditorField("Base Value", 10, 30)]
        [SerializeField] private float _baseValue;
        [DefinitionEditorField("Base Value", 10, 40)]
        [SerializeField] private ActorStatDefinition _sourceStat;
        [DefinitionEditorField("Base Value", 10, 50)]
        [SerializeField] private ResourceDefinition _sourceResource;
        [DefinitionEditorField("Base Value", 10, 60)]
        [SerializeField] private float _multiplier;
        [DefinitionEditorField("Base Value", 10, 70)]
        [SerializeField] private bool _startsAtZero;

        [DefinitionEditorField("Regeneration", 20, 20)]
        [SerializeField] private ResourceRegenMode _regenMode;
        [DefinitionEditorField("Regeneration", 20, 30)]
        [SerializeField] private float _regenPerSecond;
        [DefinitionEditorField("Regeneration", 20, 40)]
        [SerializeField] private ActorStatDefinition _regenSourceStat;
        [DefinitionEditorField("Regeneration", 20, 50)]
        [SerializeField] private float _regenMultiplier;
        [DefinitionEditorField("Regeneration", 20, 60)]
        [SerializeField] private ResourceOfflinePolicy _offlinePolicy;

        /// <summary>Gets the resource description.</summary>
        public string Description => _description;
        /// <summary>Gets the resource icon.</summary>
        public Sprite Icon => _icon;
        /// <summary>Gets the authored bar color.</summary>
        public Color BarColor => _barColor;
        /// <summary>Gets the base value mode.</summary>
        public ResourceValueMode ValueMode => _valueMode;
        /// <summary>Gets the authored base value.</summary>
        public float BaseValue => _baseValue;
        /// <summary>Gets the source stat.</summary>
        public ActorStatDefinition SourceStat => _sourceStat;
        /// <summary>Gets the source resource.</summary>
        public ResourceDefinition SourceResource => _sourceResource;
        /// <summary>Gets the source multiplier.</summary>
        public float Multiplier => _multiplier;
        /// <summary>Gets whether the resource starts empty.</summary>
        public bool StartsAtZero => _startsAtZero;
        /// <summary>Gets whether this is a special resource.</summary>
        public bool IsSpecial => _isSpecial;
        /// <summary>Gets the regeneration mode.</summary>
        public ResourceRegenMode RegenMode => _regenMode;
        /// <summary>Gets the fixed regeneration rate.</summary>
        public float RegenPerSecond => _regenPerSecond;
        /// <summary>Gets the regeneration source stat.</summary>
        public ActorStatDefinition RegenSourceStat => _regenSourceStat;
        /// <summary>Gets the regeneration multiplier.</summary>
        public float RegenMultiplier => _regenMultiplier;
        /// <summary>Gets the offline policy.</summary>
        public ResourceOfflinePolicy OfflinePolicy => _offlinePolicy;
        /// <summary>Gets the resource replication mode.</summary>
        public ResourceReplicationMode ReplicationMode => _replicationMode;
        /// <summary>Gets the resource tags.</summary>
        public IReadOnlyList<string> Tags => _tags;

        protected override string AssetPrefix => "Resource";

        /// <summary>Validates the authored resource settings.</summary>
        public override bool IsValid()
        {
            if (!base.IsValid())
                return false;

            if (string.IsNullOrWhiteSpace(DefinitionID))
                return Invalid(nameof(DefinitionID), "must not be blank");
            if (!Enum.IsDefined(typeof(ResourceValueMode), _valueMode))
                return Invalid(nameof(ValueMode), "is undefined");
            if (!Enum.IsDefined(typeof(ResourceRegenMode), _regenMode))
                return Invalid(nameof(RegenMode), "is undefined");
            if (!Enum.IsDefined(typeof(ResourceOfflinePolicy), _offlinePolicy))
                return Invalid(nameof(OfflinePolicy), "is undefined");
            if (!Enum.IsDefined(typeof(ResourceReplicationMode), _replicationMode))
                return Invalid(nameof(ReplicationMode), "is undefined");
            if (float.IsNaN(_baseValue) || float.IsInfinity(_baseValue) || _baseValue < 0f)
                return Invalid(nameof(BaseValue), "must be finite and nonnegative");
            if (float.IsNaN(_regenPerSecond) || float.IsInfinity(_regenPerSecond) || _regenPerSecond < 0f)
                return Invalid(nameof(RegenPerSecond), "must be finite and nonnegative");
            if (float.IsNaN(_multiplier) || float.IsInfinity(_multiplier))
                return Invalid(nameof(Multiplier), "must be finite");
            if (float.IsNaN(_regenMultiplier) || float.IsInfinity(_regenMultiplier))
                return Invalid(nameof(RegenMultiplier), "must be finite");

            if (_valueMode == ResourceValueMode.Derived && ((_sourceStat != null) == (_sourceResource != null)))
                return Invalid($"{nameof(SourceStat)}/{nameof(SourceResource)}", "requires exactly one source for a derived value");
            if (_valueMode == ResourceValueMode.Fixed && (_sourceStat != null || _sourceResource != null))
                return Invalid($"{nameof(SourceStat)}/{nameof(SourceResource)}", "must be empty for a fixed value");
            if (_valueMode == ResourceValueMode.Derived && _sourceResource == this)
                return Invalid(nameof(SourceResource), "cannot reference itself");
            if ((_regenMode == ResourceRegenMode.Derived) != (_regenSourceStat != null))
                return Invalid(nameof(RegenSourceStat), "must be assigned only for derived regeneration");

            return true;
        }

        private bool Invalid(string field, string message)
        {
            Debug.LogError($"[ResourceDefinition] Definition '{DefinitionID}' {field} {message}.", this);
            return false;
        }
    }
}
