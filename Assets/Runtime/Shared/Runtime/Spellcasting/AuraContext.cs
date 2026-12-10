using Game.Shared.Data;
using Game.Shared.Runtime.Actors;
using System;
using System.Collections.Generic;

namespace Game.Shared.Runtime.Spellcasting
{
    /// <summary>Contains mutable state for an aura execution.</summary>
    public sealed class AuraContext
    {
        private Dictionary<string, int> _remainingDefenceCharges;
        private Dictionary<string, (float Maximum, float Remaining)> _absorptionPools;

        /// <summary>Gets whether this instance has consumable effect state.</summary>
        public bool HasConsumableEffects => (_remainingDefenceCharges?.Count ?? 0) > 0 || (_absorptionPools?.Count ?? 0) > 0;

        /// <summary>Gets whether all consumable effects have been exhausted.</summary>
        public bool AreConsumableEffectsExhausted
        {
            get
            {
                if (!HasConsumableEffects) return false;
                if (_remainingDefenceCharges != null)
                    foreach (int remaining in _remainingDefenceCharges.Values)
                        if (remaining > 0) return false;
                if (_absorptionPools != null)
                    foreach (var pool in _absorptionPools.Values)
                        if (pool.Remaining > 0f) return false;
                return true;
            }
        }

        /// <summary>Replaces the staged component states, transferring ownership to this context.</summary>
        public void SetConsumableEffectStates(Dictionary<string, int> charges, Dictionary<string, (float Maximum, float Remaining)> pools)
        {
            _remainingDefenceCharges = charges;
            _absorptionPools = pools;
        }

        /// <summary>Gets the remaining charges for a component.</summary>
        public int GetRemainingDefenceCharges(string componentGUID) =>
            _remainingDefenceCharges != null && _remainingDefenceCharges.TryGetValue(componentGUID, out int remaining) ? remaining : 0;

        /// <summary>Consumes one charge and returns the remaining count.</summary>
        public int ConsumeDefenceCharge(string componentGUID)
        {
            int remaining = GetRemainingDefenceCharges(componentGUID);
            if (remaining > 0) _remainingDefenceCharges[componentGUID] = --remaining;
            return remaining;
        }

        /// <summary>Gets the maximum and remaining capacity of a component's pool.</summary>
        public bool TryGetAbsorptionPool(string componentGUID, out float maximum, out float remaining)
        {
            if (_absorptionPools != null && _absorptionPools.TryGetValue(componentGUID, out var pool))
            {
                maximum = pool.Maximum;
                remaining = pool.Remaining;
                return true;
            }
            maximum = remaining = 0f;
            return false;
        }

        /// <summary>Consumes up to the requested damage and returns the committed pool remainder on positive consumption.</summary>
        public float ConsumeAbsorption(string componentGUID, float damage, out float remainingCapacity)
        {
            remainingCapacity = 0f;
            if (damage <= 0f || _absorptionPools == null
                || !_absorptionPools.TryGetValue(componentGUID, out var pool)
                || pool.Remaining <= 0f)
                return 0f;

            float consumed = Math.Min(pool.Remaining, damage);
            remainingCapacity = pool.Remaining - consumed;
            _absorptionPools[componentGUID] = (pool.Maximum, remainingCapacity);
            return consumed;
        }

        /// <summary>Discards all consumable effect state.</summary>
        public void ClearConsumableEffectStates()
        {
            _remainingDefenceCharges = null;
            _absorptionPools = null;
        }

        /// <summary>Gets or sets the current aura phase.</summary>
        public AuraPhase Phase = AuraPhase.OnApply;

        /// <summary>Gets or sets the original aura definition.</summary>
        public AuraDefinition Definition;
        /// <summary>Gets or sets the actor that applied the aura.</summary>
        public Actor Caster;
        /// <summary>Gets the stable identifier of the actor that applied the aura.</summary>
        public Guid CasterID;
        /// <summary>Gets or sets the actor affected by the aura.</summary>
        public Actor Target;
        /// <summary>Gets the stable identifier of the actor affected by the aura.</summary>
        public Guid TargetID;
        /// <summary>Gets the stable persistence identifier of this aura instance.</summary>
        public Guid PersistentAuraID { get; private set; }

        // Mutable copies from AuraDefinition
        /// <summary>Gets or sets the current duration.</summary>
        public float Duration;
        /// <summary>Gets or sets the current tick interval.</summary>
        public float TickInterval;
        /// <summary>Gets or sets the current stack count.</summary>
        public int Stacks;

        /// <summary>
        /// Absolute expiry ticks for independent-duration stacks. This list is null for
        /// refresh-duration auras and is managed only by the authoritative server aura owner.
        /// </summary>
        [NonSerialized]
        public List<long> StackExpiryTickIDs;

        /// <summary>Initializes an empty aura context.</summary>
        public AuraContext() { }
        /// <summary>Initializes an aura context from its definition and actors.</summary>
        public AuraContext(
            AuraDefinition definition,
            Actor caster,
            Actor target,
            Guid persistentAuraID = default)
        {
            Definition = definition;
            Caster = caster;
            CasterID = caster != null ? caster.ID : Guid.Empty;
            Target = target;
            TargetID = target != null ? target.ID : Guid.Empty;
            PersistentAuraID = persistentAuraID;
            Duration = definition.BaseDuration;
            TickInterval = definition.BaseTickInterval;
            Stacks = 1;
        }

        // Per-component overrides (keyed by AuraComponent.GUID)
        /// <summary>Gets component-specific runtime overrides.</summary>
        public Dictionary<string, SpellComponentOverrides> ComponentOverrides = new();

        /// <summary>Gets or creates overrides for a component.</summary>
        public SpellComponentOverrides GetOrCreateOverrides(string componentGUID)
        {
            if (!ComponentOverrides.TryGetValue(componentGUID, out var overrides))
            {
                overrides = new SpellComponentOverrides();
                ComponentOverrides[componentGUID] = overrides;
            }
            return overrides;
        }
    }
}
