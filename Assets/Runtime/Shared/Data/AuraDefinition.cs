using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Serialization;

using Game.Shared.Runtime.Actors;
using Game.Shared.Data.AuraTargetDefinitions;
using Game.Shared.Data.AuraEffectDefinitions;
namespace Game.Shared.Data
{
    /// <summary>Defines behaviour executed when an aura changes state.</summary>
    public abstract class AuraBehaviour : ScriptableObject
    {
        /// <summary>Gets the behaviour description shown in the editor.</summary>
        public abstract string Description { get; }
        /// <summary>Applies the behaviour when the aura is applied.</summary>
        public abstract void OnApplied(Actor caster, Actor target, int stacks);
        /// <summary>Removes the behaviour when the aura is removed.</summary>
        public abstract void OnRemoved(Actor caster, Actor target);
    }

    /// <summary>Identifies the aura lifecycle phase for a component.</summary>
    [Serializable]
    public enum AuraPhase
    {
        OnApply,
        OnExpire,
        OnTick,
        OnDispel
    }

    /// <summary>Defines how aura stacks are combined.</summary>
    [Serializable]
    public enum AuraStackBehavior
    {
        RefreshDuration = 0,
        IndependentDuration = 5
    }

    /// <summary>Identifies whether an aura persists across the actor lifetime.</summary>
    public enum AuraPersistencePolicy
    {
        RuntimeOnly = 0,
        PersistAcrossActorLifetime = 1
    }

    /// <summary>Describes one effect and target pair in an aura.</summary>
    [System.Serializable]
    public sealed class AuraComponent : ISerializationCallbackReceiver
    {
        /// <summary>Gets or sets the stable component identifier.</summary>
        [FormerlySerializedAs("Guid")]
        public string GUID;

        /// <summary>Gets or sets when the component executes.</summary>
        [SerializeField] public AuraPhase CastPhase;
        /// <summary>Gets or sets the effect executed by the component.</summary>
        [SerializeReference] public AuraEffectDefinition EffectDefinition;
        /// <summary>Gets or sets the target definition used by the component.</summary>
        [SerializeReference] public AuraTargetDefinition TargetDefinition;

        void ISerializationCallbackReceiver.OnBeforeSerialize()
        {
            if (string.IsNullOrEmpty(GUID))
                GUID = System.Guid.NewGuid().ToString();
        }
        void ISerializationCallbackReceiver.OnAfterDeserialize() { }
    }

    /// <summary>
    /// Defines an aura that can be applied to an actor.
    /// </summary>
    [CreateAssetMenu(fileName = "AuraDefinition_", menuName = "NinthAge/Definitions/Aura Definition")]
    public class AuraDefinition : DataDefinition
    {
        [DefinitionEditorField("General", 0, 20)]
        [SerializeField, FormerlySerializedAs("description")] private string _description;
        [DefinitionEditorField("General", 0, 30)]
        [SerializeField, FormerlySerializedAs("icon")] private Sprite _icon;
        [DefinitionEditorField("General", 0, 50)]
        [SerializeField, FormerlySerializedAs("isDebuff")] private bool _isDebuff;
        [DefinitionEditorField("Timing", 10, 20)]
        [SerializeField, FormerlySerializedAs("baseDuration")] private float _baseDuration;
        [DefinitionEditorField("Timing", 10, 30)]
        [SerializeField, FormerlySerializedAs("baseTickInterval")] private float _baseTickInterval;
        [DefinitionEditorField("General", 0, 20, Section = "Stacking", SectionOrder = 10, Tooltip = "Refresh Duration shares one deadline; Independent Duration tracks each stack deadline.")]
        [SerializeField, FormerlySerializedAs("stackBehavior")] private AuraStackBehavior _stackBehavior = AuraStackBehavior.RefreshDuration;
        [DefinitionEditorField("Timing", 10, 40)]
        [SerializeField] private AuraPersistencePolicy _persistencePolicy = AuraPersistencePolicy.RuntimeOnly;
        [DefinitionEditorField("General", 0, 30, Section = "Stacking", SectionOrder = 10, Tooltip = "The maximum number of accepted stacks for this aura.")]
        [SerializeField, FormerlySerializedAs("maxStacks")] private int _maxStacks = 1;
        [DefinitionEditorField("Modifiers", 30, 20, Label = "Haste per Stack (%)")]
        [SerializeField] private float _hastePercentagePerStack;
        [DefinitionEditorField("General", 0, 40)]
        [SerializeField, FormerlySerializedAs("tags")] private List<string> _tags = new();
        [DefinitionEditorField("Components", 20, 20, Renderer = "AuraComponents")]
        [SerializeField, FormerlySerializedAs("components")] private List<AuraComponent> _components = new();

        [DefinitionEditorField("General", 0, 60)]
        [SerializeField, FormerlySerializedAs("auraBehaviour")] private AuraBehaviour _auraBehaviour;
        /// <summary>Gets the behaviour associated with this aura.</summary>
        public AuraBehaviour AuraBehaviour => _auraBehaviour;

        /// <summary>Gets the aura description.</summary>
        public string Description => _description;
        /// <summary>Gets the aura icon.</summary>
        public Sprite Icon => _icon;
        /// <summary>Gets whether the aura is harmful.</summary>
        public bool IsDebuff => _isDebuff;
        /// <summary>Gets the base aura duration.</summary>
        public float BaseDuration => _baseDuration;
        /// <summary>Gets the base interval between ticks.</summary>
        public float BaseTickInterval => _baseTickInterval;
        /// <summary>Gets the stack behaviour.</summary>
        public AuraStackBehavior StackBehavior => _stackBehavior;
        /// <summary>Gets whether this aura persists across the actor lifetime.</summary>
        public AuraPersistencePolicy PersistencePolicy => _persistencePolicy;
        /// <summary>Gets the maximum number of stacks.</summary>
        public int MaxStacks => _maxStacks;
        /// <summary>Gets the flat Haste percentage-point contribution of each active stack.</summary>
        public float HastePercentagePerStack => _hastePercentagePerStack;
        /// <summary>Gets the aura tags.</summary>
        public IReadOnlyList<string> Tags => _tags;
        /// <summary>Gets the aura components.</summary>
        public IReadOnlyList<AuraComponent> Components => _components;

        /// <summary>Gets whether the aura contains a persistent effect.</summary>
        public bool HasPersistentEffects
        {
            get
            {
                if (_components == null) return false;
                foreach (var component in _components)
                    if (component?.EffectDefinition is AuraPersistentEffectDefinition) return true;
                return false;
            }
        }

        /// <summary>Validates persistent effect identity, target and authoring.</summary>
        public bool HasValidPersistentEffects()
        {
            if (_components == null) return false;
            bool hasConsumable = false;
            bool hasAbsorption = false;
            foreach (var component in _components)
            {
                if (component?.EffectDefinition is not AuraPersistentEffectDefinition effect)
                    continue;
                if (string.IsNullOrWhiteSpace(component.GUID) || component.CastPhase != AuraPhase.OnApply
                    || (component.TargetDefinition != null && component.TargetDefinition.GetType() != typeof(AuraTarget_Target))
                    || !effect.IsValid(this))
                    return false;
                int matches = 0;
                foreach (var other in _components)
                    if (other != null && string.Equals(other.GUID, component.GUID, StringComparison.Ordinal))
                        matches++;
                if (matches != 1) return false;
                if (effect is AuraEffect_Absorb) { hasAbsorption = true; hasConsumable = true; }
                else if (effect is AuraEffect_ActiveDefence) hasConsumable = true;
            }
            if (hasConsumable && (_persistencePolicy != AuraPersistencePolicy.RuntimeOnly
                || _stackBehavior != AuraStackBehavior.RefreshDuration || !float.IsFinite(_baseDuration)
                || _baseDuration <= 0f || (hasAbsorption && _maxStacks != 1)))
                return false;
            return true;
        }

        /// <summary>Checks the authored Haste contribution at maximum stacks.</summary>
        public bool HasValidHaste()
        {
            if (float.IsNaN(_hastePercentagePerStack) || float.IsInfinity(_hastePercentagePerStack)
                || _hastePercentagePerStack < 0f)
                return false;
            if (_hastePercentagePerStack == 0f)
                return true;
            float total = _hastePercentagePerStack * _maxStacks;
            return _maxStacks > 0 && !float.IsNaN(total) && !float.IsInfinity(total) && total >= 0f;
        }

        /// <summary>Validates the aura definition.</summary>
        public override bool IsValid()
        {
            if (!base.IsValid()) return false;
            if (!HasValidHaste())
            {
                Debug.LogError($"[AuraDefinition] Definition '{DefinitionID}' has invalid Haste per stack or maximum stack magnitude.", this);
                return false;
            }
            if (!HasValidPersistentEffects())
            {
                Debug.LogError($"[AuraDefinition] Definition '{DefinitionID}' has invalid persistent effects.", this);
                return false;
            }
            return true;
        }

        protected override string AssetPrefix => "Aura";
    }
}
