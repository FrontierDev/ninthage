using Debug = Game.Shared.Utility.FormattedDebug;
using Game.Shared;
using Game.Shared.Data;
using Game.Shared.Data.AuraEffectDefinitions;
using Game.Shared.Networking;
using Game.Shared.Runtime.Spellcasting;
using System;
using System.Collections.Generic;
using System.Linq;
using PurrNet;
using UnityEngine;

namespace Game.Shared.Runtime.Actors
{
    /// <summary>Contains an actor resource's intrinsic, effective and current values.</summary>
    public readonly struct ResourceInstance
    {
        /// <summary>Gets the intrinsic maximum resource value.</summary>
        public float IntrinsicMaximum { get; }
        /// <summary>Gets the effective maximum resource value.</summary>
        public float EffectiveMaximum { get; }
        /// <summary>Gets the current resource value.</summary>
        public float CurrentValue { get; }

        /// <summary>Creates a resource value with its current amount clamped to the effective maximum.</summary>
        /// <param name="intrinsicMaximum">The nonnegative intrinsic maximum.</param>
        /// <param name="effectiveMaximum">The nonnegative effective maximum.</param>
        /// <param name="currentValue">The current amount before clamping.</param>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when a value is nonfinite or a maximum is negative.</exception>
        public ResourceInstance(float intrinsicMaximum, float effectiveMaximum, float currentValue)
        {
            if (float.IsNaN(intrinsicMaximum) || float.IsInfinity(intrinsicMaximum) || intrinsicMaximum < 0f)
                throw new ArgumentOutOfRangeException(nameof(intrinsicMaximum), "Intrinsic maximum must be finite and nonnegative.");
            if (float.IsNaN(effectiveMaximum) || float.IsInfinity(effectiveMaximum) || effectiveMaximum < 0f)
                throw new ArgumentOutOfRangeException(nameof(effectiveMaximum), "Effective maximum must be finite and nonnegative.");
            if (float.IsNaN(currentValue) || float.IsInfinity(currentValue))
                throw new ArgumentOutOfRangeException(nameof(currentValue), "Current value must be finite.");

            IntrinsicMaximum = intrinsicMaximum;
            EffectiveMaximum = effectiveMaximum;
            CurrentValue = Mathf.Clamp(currentValue, 0f, effectiveMaximum);
        }

        private ResourceInstance(ResourceInstance previous, float currentValue)
        {
            IntrinsicMaximum = previous.IntrinsicMaximum;
            EffectiveMaximum = previous.EffectiveMaximum;
            CurrentValue = Mathf.Clamp(currentValue, 0f, EffectiveMaximum);
        }

        internal ResourceInstance WithCurrentValue(float currentValue)
        {
            return new ResourceInstance(this, currentValue);
        }
    }

    /// <summary>Represents one immutable, directly applied resource capacity modifier.</summary>
    public sealed class ResourceCapacityModifier
    {
        /// <summary>Gets the affected resource.</summary>
        public ResourceDefinition Resource { get; }
        /// <summary>Gets the signed flat capacity contribution.</summary>
        public float FlatModifier { get; }
        /// <summary>Gets the signed fractional percentage contribution.</summary>
        public float PercentModifier { get; }

        /// <summary>Creates a typed capacity modifier for a gameplay source.</summary>
        /// <param name="resource">The affected resource.</param>
        /// <param name="flatModifier">The signed flat contribution.</param>
        /// <param name="percentModifier">The signed fractional percentage contribution.</param>
        public ResourceCapacityModifier(
            ResourceDefinition resource, float flatModifier, float percentModifier)
        {
            if (resource == null)
                throw new ArgumentNullException(nameof(resource));
            if (resource.DefinitionID == "injury")
                throw new ArgumentException("Injury capacity is derived from Health.", nameof(resource));
            if (float.IsNaN(flatModifier) || float.IsInfinity(flatModifier))
                throw new ArgumentOutOfRangeException(nameof(flatModifier));
            if (float.IsNaN(percentModifier) || float.IsInfinity(percentModifier))
                throw new ArgumentOutOfRangeException(nameof(percentModifier));

            Resource = resource;
            FlatModifier = flatModifier;
            PercentModifier = percentModifier;
        }
    }

    /// <summary>Owns the resources of an actor independently of its stats.</summary>
    [DisallowMultipleComponent]
    public sealed class ActorResourceContainer : MonoBehaviour
    {
        private const string RESOURCE_HEALTH = "health";
        private const string RESOURCE_INJURY = "injury";
        private Actor _actor;
        private bool _initialized;
        private bool _replicationEnabled;
        private readonly Dictionary<string, ResourceInstance> _resources = new(StringComparer.Ordinal);
        private readonly List<ResourceCapacityModifier> _capacityModifiers = new();

        /// <summary>Gets the actor's resource entries.</summary>
        public IEnumerable<KeyValuePair<string, ResourceInstance>> All => _resources;

        /// <summary>Gets the active temporary capacity contributions.</summary>
        public IReadOnlyList<ResourceCapacityModifier> CapacityModifiers => _capacityModifiers;

        /// <summary>Adds one temporary capacity contribution from a gameplay source.</summary>
        /// <param name="modifier">The unique modifier instance owned by that source.</param>
        public void AddCapacityModifier(ResourceCapacityModifier modifier)
        {
            if (modifier == null)
                throw new ArgumentNullException(nameof(modifier));
            if (_capacityModifiers.Contains(modifier))
                throw new InvalidOperationException("Capacity modifier is already applied.");

            _capacityModifiers.Add(modifier);
        }

        /// <summary>Removes the contribution owned by a gameplay source.</summary>
        /// <param name="modifier">The same instance supplied when applying the contribution.</param>
        /// <returns>Whether the contribution was present.</returns>
        public bool RemoveCapacityModifier(ResourceCapacityModifier modifier)
        {
            return _capacityModifiers.Remove(modifier);
        }

        /// <summary>Restores a rejected modifier removal at its original position.</summary>
        public void RestoreCapacityModifier(int index, ResourceCapacityModifier modifier)
        {
            _capacityModifiers.Insert(index, modifier);
        }

        /// <summary>Initializes the actor's authoritative resource set before admission.</summary>
        /// <param name="initialResources">The resolved resource instances for this actor.</param>
        public void InitializeResources(IReadOnlyDictionary<string, ResourceInstance> initialResources)
        {
            if (!NetworkManager.isServerStatic)
                throw new InvalidOperationException("Resource initialization requires server authority.");
            if (_initialized)
                throw new InvalidOperationException("Resources have already been initialized.");
            if (initialResources == null)
                throw new ArgumentNullException(nameof(initialResources));

            Actor actor = GetComponent<Actor>();
            var library = ResourceDefinitionLibrary.Instance;
            foreach (var entry in initialResources)
            {
                if (string.IsNullOrWhiteSpace(entry.Key) || !library.HasDefinition(entry.Key))
                    throw new InvalidOperationException($"Unknown resource '{entry.Key}' for {actor.Name}.");
            }

            if (actor is PlayerActor && !initialResources.ContainsKey(RESOURCE_HEALTH))
                throw new InvalidOperationException($"Player '{actor.Name}' requires a Health resource.");

            if (initialResources.ContainsKey(RESOURCE_HEALTH) != initialResources.ContainsKey(RESOURCE_INJURY))
                throw new InvalidOperationException("Health and Injury resource membership must be initialized together.");

            foreach (var entry in initialResources)
                _resources.Add(entry.Key, entry.Value);

            _actor = actor;
            _initialized = true;
        }

        /// <summary>Applies resolved maxima while preserving current resource amounts.</summary>
        /// <param name="capacities">The complete resolved set for this initialized actor.</param>
        public void ApplyCapacities(IReadOnlyDictionary<string, ResourceInstance> capacities)
        {
            if (capacities.Count != _resources.Count)
                throw new InvalidOperationException("Recalculation cannot change resource membership.");

            var replacements = new Dictionary<string, ResourceInstance>(StringComparer.Ordinal);
            foreach (var entry in capacities)
            {
                ResourceInstance previous = _resources[entry.Key];
                replacements.Add(entry.Key, entry.Value.WithCurrentValue(previous.CurrentValue));
            }

            List<ResourceSnapshotEntry> observerChanges = null;
            List<ResourceSnapshotEntry> ownerChanges = null;
            foreach (var entry in replacements)
            {
                ResourceInstance previous = _resources[entry.Key];
                _resources[entry.Key] = entry.Value;

                if (!_replicationEnabled
                    || (previous.IntrinsicMaximum == entry.Value.IntrinsicMaximum
                        && previous.EffectiveMaximum == entry.Value.EffectiveMaximum
                        && previous.CurrentValue == entry.Value.CurrentValue))
                    continue;

                ResourceReplicationMode mode = GetReplicationMode(entry.Key);
                if (mode == ResourceReplicationMode.Observers)
                    (observerChanges ??= new()).Add(CreateEntry(entry.Key, entry.Value));
                else if (mode == ResourceReplicationMode.Owner)
                    (ownerChanges ??= new()).Add(CreateEntry(entry.Key, entry.Value));
            }

            if (observerChanges != null)
                _actor.PublishResourceSnapshot(
                    new ResourceSnapshot { Entries = observerChanges.ToArray() }, ResourceReplicationMode.Observers);
            if (ownerChanges != null)
                _actor.PublishResourceSnapshot(
                    new ResourceSnapshot { Entries = ownerChanges.ToArray() }, ResourceReplicationMode.Owner);
        }

        /// <summary>Gets an initialized resource by its identifier.</summary>
        /// <param name="resourceID">The resource definition identifier.</param>
        /// <returns>The current authoritative resource instance.</returns>
        public ResourceInstance GetResource(string resourceID) => _resources[resourceID];

        /// <summary>Sets the current value of an initialized resource on the server.</summary>
        /// <param name="resourceID">The resource definition identifier.</param>
        /// <param name="value">The new amount before clamping.</param>
        /// <returns>The committed resource instance.</returns>
        public ResourceInstance SetCurrentValue(string resourceID, float value)
        {
            return CommitCurrentValue(resourceID, _resources[resourceID], value);
        }

        /// <summary>Changes the current value of an initialized resource on the server.</summary>
        /// <param name="resourceID">The resource definition identifier.</param>
        /// <param name="amount">The signed amount to add.</param>
        /// <returns>The committed resource instance.</returns>
        public ResourceInstance AddCurrentValue(string resourceID, float amount)
        {
            ResourceInstance previous = _resources[resourceID];
            return CommitCurrentValue(resourceID, previous, previous.CurrentValue + amount);
        }

        private ResourceInstance CommitCurrentValue(
            string resourceID, ResourceInstance previous, float value)
        {
            if (float.IsNaN(value) || float.IsInfinity(value))
                throw new ArgumentOutOfRangeException(nameof(value), "Current value must be finite.");

            ResourceInstance committed = previous.WithCurrentValue(value);
            _resources[resourceID] = committed;
            return CompleteCurrentValueCommit(resourceID, previous, committed);
        }

        private ResourceInstance CompleteCurrentValueCommit(
            string resourceID, ResourceInstance previous, ResourceInstance committed)
        {
            if (resourceID == RESOURCE_HEALTH && committed.CurrentValue <= 0f && !_actor.isDead)
            {
                _actor.isDead = true;
                if (_resources[RESOURCE_INJURY].CurrentValue > 0f)
                    SetCurrentValue(RESOURCE_INJURY, 0f);

                Debug.Log($"{_actor.Name} has died.");
                ActorEndpoint.onServerStopAutoAttack?.Invoke(_actor);
                ActorEndpoint.onActorDeath?.Invoke(_actor);
                committed = _resources[resourceID];
            }

            if (_replicationEnabled && _actor != null && committed.CurrentValue != previous.CurrentValue)
                _actor.PublishResourceEntry(CreateEntry(resourceID, committed), GetReplicationMode(resourceID));

            return committed;
        }

        /// <summary>Commits one landed damage resolution and captures Health loss before outward callbacks.</summary>
        internal bool TryCommitHealthDamage(
            Actor source, Guid sourceID, DamageDelivery delivery, bool isCritical,
            ActiveDefenceType activeDefence, CombatLogResultType resultType,
            SpellHitType hitType, IReadOnlyList<DamageSchoolDefinition> damageSchools,
            float rawDamage, float damageAfterResistance, float blockPrevented,
            AbsorptionResolution absorption, out ResolvedDamage resolved)
        {
            resolved = default;
            if (_actor == null || _actor.isDead || _actor.IsRetiredFromServer
                || !_resources.TryGetValue(RESOURCE_HEALTH, out var health))
                return false;

            float requestedDamage = Mathf.Max(0f,
                damageAfterResistance - blockPrevented - absorption.TotalAbsorbed);
            var committed = requestedDamage > 0f
                ? health.WithCurrentValue(health.CurrentValue - requestedDamage)
                : health;
            float appliedDamage = health.CurrentValue - committed.CurrentValue;
            float overkill = Mathf.Max(0f, requestedDamage - health.CurrentValue);
            bool lethal = requestedDamage > 0f && committed.CurrentValue <= 0f;

            NPCBehavior npcBehavior = null;
            ResourceInstance committedInjury = default;
            float injuryAdded = 0f;

            if (requestedDamage > 0f)
            {
                _resources[RESOURCE_HEALTH] = committed;

                if (appliedDamage > 0f && _actor.TryGetComponent(out npcBehavior))
                    npcBehavior.RecordDamageThreat(source, appliedDamage);

                if (!lethal && appliedDamage > 0f)
                    injuryAdded = CommitGeneratedInjury(
                        source, delivery, isCritical, appliedDamage, out committedInjury);
            }

            resolved = new ResolvedDamage(
                source, sourceID, _actor, delivery, isCritical, activeDefence,
                resultType, hitType, damageSchools, rawDamage, damageAfterResistance,
                blockPrevented, absorption, appliedDamage, overkill, lethal, injuryAdded);

            if (requestedDamage == 0f)
                return true;

            CompleteCurrentValueCommit(RESOURCE_HEALTH, health, committed);

            if (injuryAdded > 0f && _replicationEnabled && _actor != null)
                _actor.PublishResourceEntry(
                    CreateEntry(RESOURCE_INJURY, committedInjury), GetReplicationMode(RESOURCE_INJURY));

            if (appliedDamage <= 0f || _actor == null || _actor.IsRetiredFromServer)
                return true;

            if (source != null && !source.IsRetiredFromServer)
                ActorEndpoint.onServerHostileDamageCommitted?.Invoke(source, _actor);

            if (_actor == null || _actor.IsRetiredFromServer)
                return true;

            if (delivery == DamageDelivery.Direct && npcBehavior != null
                && source != null && !source.IsRetiredFromServer)
                npcBehavior.onDamaged?.Invoke(source, Mathf.RoundToInt(appliedDamage));

            if (!lethal && _actor != null && !_actor.isDead && !_actor.IsRetiredFromServer
                && _actor is NPCActor)
                ActorEndpoint.onServerNPCDamaged?.Invoke(_actor);

            return true;
        }

        private float CommitGeneratedInjury(
            Actor source, DamageDelivery delivery, bool isCritical, float appliedDamage,
            out ResourceInstance committedInjury)
        {
            committedInjury = default;
            if (source == null || source.IsRetiredFromServer)
                return 0f;

            var injury = _resources[RESOURCE_INJURY];
            float capacity = injury.EffectiveMaximum;
            float current = injury.CurrentValue;
            if (current >= capacity)
                return 0f;

            var config = GameConfigurationManager.Config;
            float coefficient;
            if (source is PlayerActor)
            {
                if (delivery != DamageDelivery.Direct || !isCritical)
                    return 0f;

                coefficient = config.PlayerInjuryGenerationCoefficient;
            }
            else if (source is NPCActor && source.TryGetComponent<NPCStatProfile>(out var profile))
            {
                var category = delivery switch
                {
                    DamageDelivery.Direct => isCritical
                        ? NPCInjuryEligibility.CriticalDirect
                        : NPCInjuryEligibility.NormalDirect,
                    DamageDelivery.Periodic => NPCInjuryEligibility.Periodic,
                    _ => NPCInjuryEligibility.None
                };
                if ((profile.InjuryEligibility & category) == NPCInjuryEligibility.None)
                    return 0f;

                coefficient = profile.InjuryGenerationCoefficient;
            }
            else
            {
                return 0f;
            }

            if (coefficient == 0f)
                return 0f;

            double added = Math.Min((double)capacity - current,
                (double)appliedDamage * coefficient
                * (1d - (double)config.InjuryDiminishingCoefficient * current / capacity));
            committedInjury = injury.WithCurrentValue((float)(current + added));
            float actualAdded = committedInjury.CurrentValue - current;
            if (actualAdded > 0f)
                _resources[RESOURCE_INJURY] = committedInjury;

            return actualAdded;
        }

        /// <summary>Commits ordinary Health healing and independent Injury removal from one pre-heal snapshot.</summary>
        internal bool TryApplyHealthHealing(
            float rawHealing, float injuryHealingRating,
            out (float RawHealing, float InjurySuppressed, float AppliedHealth,
                float Overhealing, float InjuryRemoved) resolved)
        {
            resolved = default;
            if (_actor == null || _actor.isDead || _actor.IsRetiredFromServer
                || !_resources.TryGetValue(RESOURCE_HEALTH, out var health)
                || health.EffectiveMaximum <= 0f)
                return false;

            if (!float.IsFinite(rawHealing))
                throw new ArgumentOutOfRangeException(nameof(rawHealing), "Healing must be finite.");

            if (rawHealing <= 0f)
                return true;

            var injury = _resources[RESOURCE_INJURY];
            var config = GameConfigurationManager.Config;
            float healthHealing = rawHealing
                * Mathf.Clamp01(1f - injury.CurrentValue / health.EffectiveMaximum);
            float requestedRemoval = (float)Math.Min(injury.CurrentValue,
                (double)rawHealing * config.InjuryHealingConversionCeiling
                * injuryHealingRating / ((double)injuryHealingRating + config.InjuryHealingHalfSaturation));

            var committedHealth = health.WithCurrentValue((float)Math.Min(
                health.EffectiveMaximum, (double)health.CurrentValue + healthHealing));
            float appliedHealth = committedHealth.CurrentValue - health.CurrentValue;
            if (appliedHealth > 0f)
                _resources[RESOURCE_HEALTH] = committedHealth;

            var committedInjury = injury.WithCurrentValue(injury.CurrentValue - requestedRemoval);
            float removed = injury.CurrentValue - committedInjury.CurrentValue;
            if (removed > 0f)
                _resources[RESOURCE_INJURY] = committedInjury;

            resolved = (rawHealing, rawHealing - healthHealing, appliedHealth,
                Mathf.Max(0f, healthHealing - appliedHealth), removed);

            if (_replicationEnabled)
            {
                if (appliedHealth > 0f)
                    _actor.PublishResourceEntry(
                        CreateEntry(RESOURCE_HEALTH, committedHealth), GetReplicationMode(RESOURCE_HEALTH));
                if (removed > 0f)
                    _actor.PublishResourceEntry(
                        CreateEntry(RESOURCE_INJURY, committedInjury), GetReplicationMode(RESOURCE_INJURY));
            }

            return true;
        }

        /// <summary>Tries to get a resource by its definition identifier.</summary>
        /// <param name="resourceID">The resource definition identifier.</param>
        /// <param name="resource">The resource value, or default if unavailable.</param>
        /// <returns>Whether the resource exists.</returns>
        public bool TryGetResource(string resourceID, out ResourceInstance resource)
        {
            if (string.IsNullOrWhiteSpace(resourceID))
            {
                resource = default;
                return false;
            }

            return _resources.TryGetValue(resourceID, out resource);
        }

        /// <summary>Restores resolved current resource values before player admission.</summary>
        /// <param name="currentValues">Fully resolved, finite current values for applicable resources.</param>
        public void RestoreCurrentValues(IReadOnlyDictionary<string, float> currentValues)
        {
            if (!NetworkManager.isServerStatic)
                throw new InvalidOperationException("Resource restoration requires server authority.");
            foreach (var entry in currentValues)
            {
                ResourceInstance previous = _resources[entry.Key];
                _resources[entry.Key] = previous.WithCurrentValue(entry.Value);
            }
        }

        private static ResourceSnapshotEntry CreateEntry(string resourceID, ResourceInstance resource)
        {
            return new ResourceSnapshotEntry
            {
                ResourceID = resourceID,
                IntrinsicMaximum = resource.IntrinsicMaximum,
                EffectiveMaximum = resource.EffectiveMaximum,
                CurrentValue = resource.CurrentValue
            };
        }

        private static ResourceReplicationMode GetReplicationMode(string resourceID)
        {
            return ResourceDefinitionLibrary.Instance.GetDefinition(resourceID).ReplicationMode;
        }

        private ResourceSnapshot BuildResourceSnapshot(ResourceReplicationMode mode)
        {
            var entries = new List<ResourceSnapshotEntry>();
            foreach (var entry in _resources)
            {
                if (GetReplicationMode(entry.Key) == mode)
                    entries.Add(CreateEntry(entry.Key, entry.Value));
            }

            return new ResourceSnapshot { Entries = entries.ToArray() };
        }

        /// <summary>Enables publication after initialization and admission restoration.</summary>
        public void EnableReplication()
        {
            _replicationEnabled = true;
            _actor.PublishResourceSnapshot(
                BuildResourceSnapshot(ResourceReplicationMode.Observers), ResourceReplicationMode.Observers);
            BootstrapOwner();
        }

        /// <summary>Stops publication before authoritative retirement.</summary>
        public void DisableReplication()
        {
            _replicationEnabled = false;
        }

        internal void BootstrapObserver(PlayerID player)
        {
            if (!_replicationEnabled)
                return;

            _actor.PublishResourceSnapshot(
                BuildResourceSnapshot(ResourceReplicationMode.Observers), ResourceReplicationMode.Observers, player);
            if (_actor.Owner == player)
                _actor.PublishResourceSnapshot(
                    BuildResourceSnapshot(ResourceReplicationMode.Owner), ResourceReplicationMode.Owner, player);
        }

        internal void BootstrapOwner()
        {
            if (!_replicationEnabled || !_actor.Owner.HasValue)
                return;

            _actor.PublishResourceSnapshot(
                BuildResourceSnapshot(ResourceReplicationMode.Owner), ResourceReplicationMode.Owner);
        }

        /// <summary>Bootstraps an observing current owner reclaiming a live actor.</summary>
        public void BootstrapOwnerForReconnect(PlayerID player)
        {
            if (_actor.Owner != player)
                throw new InvalidOperationException("Reconnect bootstrap requires the current owner.");
            if (_actor.GetComponent<NetworkIdentity>().observers.Contains(player))
                BootstrapObserver(player);
        }

        internal void ApplyReplicatedEntry(Actor actor, ResourceSnapshotEntry entry)
        {
            _resources[entry.ResourceID] = new ResourceInstance(
                entry.IntrinsicMaximum, entry.EffectiveMaximum, entry.CurrentValue);
            ResourceEndpoint.onResourcesUpdated?.Invoke(actor, this);
        }

        internal void ApplyReplicatedSnapshot(Actor actor, ResourceSnapshot snapshot)
        {
            foreach (var entry in snapshot.Entries)
                _resources[entry.ResourceID] = new ResourceInstance(
                    entry.IntrinsicMaximum, entry.EffectiveMaximum, entry.CurrentValue);

            ResourceEndpoint.onResourcesUpdated?.Invoke(actor, this);
        }

        internal void ClearOwnerResources(Actor actor)
        {
            var ownerIDs = new List<string>();
            foreach (var entry in _resources)
            {
                if (GetReplicationMode(entry.Key) == ResourceReplicationMode.Owner)
                    ownerIDs.Add(entry.Key);
            }

            foreach (string resourceID in ownerIDs)
                _resources.Remove(resourceID);

            if (ownerIDs.Count > 0)
                ResourceEndpoint.onResourcesUpdated?.Invoke(actor, this);
        }
    }
}
