using Debug = Game.Shared.Utility.FormattedDebug;
using Game.Server.Networking.Master;
using Game.Shared;
using Game.Shared.Data;
using Game.Shared.Networking;
using Game.Shared.Runtime.Actors;
using Game.Shared.Utility;
using PurrNet;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Server.Core
{
    /// <summary>Manages server-side actor resource lifecycle and calculations.</summary>
    public sealed class ServerResourceManager : MonoBehaviour
    {
        private const float REGEN_TICK_INTERVAL = 1f;
        private const string RESOURCE_HEALTH = "health";
        private const string RESOURCE_INJURY = "injury";
        private const string RESOURCE_MANA = "mana";
        private const string STAT_HEALTH_RECOVERY = "hp_regen";
        private const string STAT_MANA_RECOVERY = "mana_regen";
        private static ServerResourceManager _instance;
        private float _regenTimer;
        private readonly Dictionary<Actor, RegisteredActor> _registeredActors = new();
        private readonly List<KeyValuePair<Actor, RegisteredActor>> _regenSnapshot = new();

        /// <summary>Gets the active resource manager.</summary>
        public static ServerResourceManager Instance => _instance;
        /// <summary>Gets whether the resource manager has completed initialization.</summary>
        public static bool IsInitialized => _instance != null;

        private sealed class RegisteredActor
        {
            internal ActorResourceContainer Resources { get; }
            internal ActorStatContainer Stats { get; }
            internal ResourceDefinition[] Definitions { get; }
            internal ClassDefinition PlayerClass { get; }

            internal RegisteredActor(
                ActorResourceContainer resources,
                ActorStatContainer stats,
                ResourceDefinition[] definitions,
                ClassDefinition playerClass)
            {
                Resources = resources;
                PlayerClass = playerClass;
                Stats = stats;
                Definitions = definitions;
            }
        }

        private void Awake()
        {
            if (_instance != null)
                throw new InvalidOperationException("ServerResourceManager is already initialized.");

            ResourceDefinition health = ResourceDefinitionLibrary.Instance.GetDefinition(RESOURCE_HEALTH);
            if (health == null || health.OfflinePolicy != ResourceOfflinePolicy.Unchanged)
                throw new InvalidOperationException("Health must use the Unchanged offline policy.");

            var injury = ResourceDefinitionLibrary.Instance.GetDefinition(RESOURCE_INJURY);
            if (injury == null || !injury.StartsAtZero
                || injury.OfflinePolicy != ResourceOfflinePolicy.Unchanged
                || injury.RegenMode != ResourceRegenMode.Fixed || injury.RegenPerSecond != 0f
                || injury.ReplicationMode != ResourceReplicationMode.Observers)
                throw new InvalidOperationException("Injury requires zero initial value, zero fixed regeneration, Unchanged offline policy and observer replication.");

            foreach (var definition in ClassDefinitionLibrary.Instance.GetAllDefinitions())
            {
                if (!definition.IsValid())
                    throw new InvalidOperationException($"Invalid class definition '{definition.DefinitionID}'.");
            }

            foreach (var definition in ItemDefinitionLibrary.Instance.GetAllDefinitions())
            {
                if (definition.ResourceCapacityBonuses.Count > 0 && !definition.IsValid())
                    throw new InvalidOperationException($"Invalid resource capacity bonuses on item '{definition.DefinitionID}'.");
            }

            ActorEndpoint.onServerActorDespawned += UnregisterActor;
            _instance = this;
        }

        private void OnDestroy()
        {
            if (!ReferenceEquals(_instance, this))
                return;

            ActorEndpoint.onServerActorDespawned -= UnregisterActor;
            foreach (var registration in _registeredActors.Values)
                registration.Resources.DisableReplication();
            _registeredActors.Clear();
            _regenSnapshot.Clear();
            _regenTimer = 0f;
            _instance = null;
        }

        private void Update()
        {
            if (_registeredActors.Count == 0)
            {
                _regenTimer = 0f;
                return;
            }

            _regenTimer += Time.deltaTime;
            if (_regenTimer < REGEN_TICK_INTERVAL)
                return;

            float elapsed = _regenTimer;
            _regenTimer = 0f;
            TickRegen(elapsed);
        }

        /// <summary>Registers an actor after resource initialization and admission restoration.</summary>
        /// <param name="actor">The initialized authoritative actor.</param>
        public void RegisterActor(Actor actor)
        {
            var resources = actor.GetComponent<ActorResourceContainer>();
            var stats = actor.GetComponent<ActorStatContainer>();
            var definitions = new List<ResourceDefinition>();
            var library = ResourceDefinitionLibrary.Instance;
            foreach (var entry in resources.All)
                definitions.Add(library.GetDefinition(entry.Key));

            ClassDefinition playerClass = null;
            if (actor is PlayerActor player)
            {
                string classID = player.CharacterData.ClassID;
                playerClass = ClassDefinitionLibrary.Instance.GetDefinition(classID);
                if (playerClass == null)
                    throw new InvalidOperationException($"Class definition '{classID}' not found for resource registration.");
            }
            _registeredActors.Add(actor,
                new RegisteredActor(resources, stats, definitions.ToArray(), playerClass));
            try
            {
                resources.EnableReplication();
            }
            catch
            {
                resources.DisableReplication();
                _registeredActors.Remove(actor);
                throw;
            }
        }

        /// <summary>Stops resource processing for the actor; already removed is a no-op.</summary>
        /// <param name="actor">The retiring actor.</param>
        public void UnregisterActor(Actor actor)
        {
            if (_registeredActors.Remove(actor, out var registration))
                registration.Resources.DisableReplication();
        }

        /// <summary>Initializes a player's resources from the current authored capacities.</summary>
        /// <param name="actor">The player whose ordinary stats and equipment are initialized.</param>
        public void InitializePlayerResources(PlayerActor actor)
        {
            var initialResources = ResolvePlayerResources(actor);
            actor.GetComponent<ActorResourceContainer>().InitializeResources(initialResources);
        }

        /// <summary>Initializes a non-player actor's authored resource capacities.</summary>
        /// <param name="actor">The non-player actor whose ordinary stats are initialized.</param>
        public void InitializeNPCResources(Actor actor)
        {
            var profile = actor.GetComponent<NPCStatProfile>();
            if (profile != null)
            {
                if (!(profile.InjuryCapFraction >= 0f && profile.InjuryCapFraction <= 1f))
                    throw new InvalidOperationException("Invalid NPC Injury cap fraction.");

                if (!float.IsFinite(profile.InjuryGenerationCoefficient)
                    || profile.InjuryGenerationCoefficient < 0f
                    || (profile.InjuryEligibility & ~NPCInjuryEligibility.All) != NPCInjuryEligibility.None)
                    throw new InvalidOperationException("Invalid NPC Injury generation configuration.");

                foreach (var entry in profile.ResourceCapacities)
                    if (entry.Resource.DefinitionID == RESOURCE_INJURY)
                        throw new InvalidOperationException("NPC Injury capacity is derived from Health.");
            }

            var initialResources = ResolveNPCResources(actor);
            actor.GetComponent<ActorResourceContainer>().InitializeResources(initialResources);
        }

        /// <summary>Resolves saved current values using the initialized resources' offline policies.</summary>
        /// <param name="actor">The player whose resources have been initialized but not admitted.</param>
        /// <param name="resources">The accepted Master resource rows.</param>
        /// <param name="observedAtUtc">The canonical UTC observation time.</param>
        internal void ApplyOfflineResourcePolicies(
            PlayerActor actor,
            MasterPersistenceProtocol.CharacterResourceState[] resources,
            DateTimeOffset observedAtUtc,
            bool isDead)
        {
            var container = actor.GetComponent<ActorResourceContainer>();
            var stats = actor.GetComponent<ActorStatContainer>();
            var library = ResourceDefinitionLibrary.Instance;

            Dictionary<string, float> pendingChanges = new(StringComparer.Ordinal);
            foreach (MasterPersistenceProtocol.CharacterResourceState row in resources)
            {
                if (float.IsNaN(row.CurrentValue) || float.IsInfinity(row.CurrentValue)
                    || row.LastAuthoritativeUpdateUtc.Offset != TimeSpan.Zero)
                    throw new InvalidOperationException("Invalid saved resource value or timestamp.");

                ResourceDefinition definition = library.GetDefinition(row.ResourceDefinitionID);
                if (definition == null)
                    throw new InvalidOperationException($"Unknown resource '{row.ResourceDefinitionID}'.");

                if (!container.TryGetResource(row.ResourceDefinitionID, out ResourceInstance resource))
                {
                    Debug.Warning($"Saved resource '{row.ResourceDefinitionID}' is not applicable to {actor.Name}; durable value retained.");
                    continue;
                }

                double elapsedSeconds = row.LastAuthoritativeUpdateUtc > observedAtUtc
                    ? 0d : (observedAtUtc - row.LastAuthoritativeUpdateUtc).TotalSeconds;
                double resolved = Math.Max(0d, row.CurrentValue);

                switch (definition.OfflinePolicy)
                {
                    case ResourceOfflinePolicy.Unchanged:
                        break;
                    case ResourceOfflinePolicy.Regenerate:
                    case ResourceOfflinePolicy.Decay:
                        float rate = ResolveRegenRate(definition, stats);
                        if (float.IsNaN(rate) || float.IsInfinity(rate)
                            || (definition.OfflinePolicy == ResourceOfflinePolicy.Regenerate && rate < 0f)
                            || (definition.OfflinePolicy == ResourceOfflinePolicy.Decay && rate > 0f))
                            throw new InvalidOperationException($"Invalid offline rate for '{row.ResourceDefinitionID}'.");

                        resolved += (double)rate * elapsedSeconds;
                        break;
                    case ResourceOfflinePolicy.Reset:
                        resolved = definition.StartsAtZero ? 0f : resource.EffectiveMaximum;
                        break;
                    default:
                        throw new InvalidOperationException($"Unknown offline policy for '{row.ResourceDefinitionID}'.");
                }

                pendingChanges.Add(row.ResourceDefinitionID,
                    row.ResourceDefinitionID == RESOURCE_INJURY && isDead
                        ? 0f
                        : (float)Math.Max(0d, Math.Min(resource.EffectiveMaximum, resolved)));
            }

            if (!pendingChanges.ContainsKey(RESOURCE_INJURY))
                throw new InvalidOperationException("Required saved Injury resource is missing.");

            container.RestoreCurrentValues(pendingChanges);
        }

        /// <summary>Recalculates the capacities of an initialized actor.</summary>
        /// <param name="actor">The registered actor whose authoritative inputs changed.</param>
        public void Recalculate(Actor actor)
        {
            RegisteredActor registration = _registeredActors[actor];
            Dictionary<string, ResourceInstance> capacities = actor is PlayerActor player
                ? ResolvePlayerResources(player)
                : ResolveNPCResources(actor);

            registration.Resources.ApplyCapacities(capacities);
        }

        /// <summary>Adds a temporary capacity modifier and applies its resolved effect.</summary>
        public void AddCapacityModifier(Actor actor, ResourceCapacityModifier modifier)
        {
            if (!NetworkManager.isServerStatic)
                throw new InvalidOperationException("Capacity modifiers require server authority.");
            RegisteredActor registration = _registeredActors[actor];
            registration.Resources.AddCapacityModifier(modifier);
            if (!registration.Resources.TryGetResource(modifier.Resource.DefinitionID, out _))
                return;

            Dictionary<string, ResourceInstance> capacities;
            try
            {
                capacities = actor is PlayerActor player
                    ? ResolvePlayerResources(player) : ResolveNPCResources(actor);
            }
            catch
            {
                registration.Resources.RemoveCapacityModifier(modifier);
                throw;
            }
            try
            {
                registration.Resources.ApplyCapacities(capacities);
            }
            catch
            {
                actor.RetireFromServer();
                throw;
            }
        }

        /// <summary>Removes a temporary capacity modifier and applies its resolved effect.</summary>
        public bool RemoveCapacityModifier(Actor actor, ResourceCapacityModifier modifier)
        {
            if (!NetworkManager.isServerStatic)
                throw new InvalidOperationException("Capacity modifiers require server authority.");
            RegisteredActor registration = _registeredActors[actor];
            var modifiers = registration.Resources.CapacityModifiers;
            int index = -1;
            for (int i = 0; i < modifiers.Count; i++)
            {
                if (ReferenceEquals(modifiers[i], modifier))
                {
                    index = i;
                    break;
                }
            }
            if (index < 0)
                return false;

            registration.Resources.RemoveCapacityModifier(modifier);
            if (!registration.Resources.TryGetResource(modifier.Resource.DefinitionID, out _))
                return true;

            Dictionary<string, ResourceInstance> capacities;
            try
            {
                capacities = actor is PlayerActor player
                    ? ResolvePlayerResources(player) : ResolveNPCResources(actor);
            }
            catch
            {
                registration.Resources.RestoreCapacityModifier(index, modifier);
                throw;
            }
            try
            {
                registration.Resources.ApplyCapacities(capacities);
            }
            catch
            {
                actor.RetireFromServer();
                throw;
            }
            return true;
        }

        /// <summary>Resets a registered actor's resources to their authored starting values.</summary>
        /// <param name="actor">The actor to reset.</param>
        /// <returns>Whether a registered actor was reset.</returns>
        public bool ResetResources(Actor actor)
        {
            if (!_registeredActors.TryGetValue(actor, out var registration))
                return false;

            foreach (ResourceDefinition definition in registration.Definitions)
            {
                string resourceID = definition.DefinitionID;
                if (resourceID == RESOURCE_INJURY)
                    continue;
                ResourceInstance resource = registration.Resources.GetResource(resourceID);
                float value = definition.StartsAtZero ? 0f : resource.EffectiveMaximum;
                bool mayInvokeDeath = resourceID == RESOURCE_HEALTH && value <= 0f && !actor.isDead;
                registration.Resources.SetCurrentValue(resourceID, value);
                if (mayInvokeDeath
                    && (!_registeredActors.TryGetValue(actor, out var currentRegistration)
                        || !ReferenceEquals(currentRegistration, registration)))
                    return false;
            }

            return true;
        }

        private void TickRegen(float elapsed)
        {
            _regenSnapshot.Clear();
            _regenSnapshot.AddRange(_registeredActors);

            try
            {
                foreach (var entry in _regenSnapshot)
                {
                    Actor actor = entry.Key;
                    RegisteredActor registration = entry.Value;
                    if (!_registeredActors.TryGetValue(actor, out var currentRegistration)
                        || !ReferenceEquals(currentRegistration, registration))
                        continue;

                    bool inCombat = false;
                    if (registration.PlayerClass != null)
                    {
                        if (actor.isDead)
                            continue;
                        var eligibility = ServerLogoutEligibilityManager.Instance;
                        if (eligibility == null)
                            throw new InvalidOperationException("ServerLogoutEligibilityManager is required for player recovery.");
                        inCombat = eligibility.IsInCombat(actor.ID);
                    }

                    bool hasHealth = registration.Resources.TryGetResource(RESOURCE_HEALTH, out var health);
                    float healthRecoveryMultiplier = hasHealth
                        ? health.EffectiveMaximum > 0f
                            ? Mathf.Clamp01(1f - registration.Resources.GetResource(RESOURCE_INJURY).CurrentValue
                                / health.EffectiveMaximum)
                            : 0f
                        : 1f;

                    foreach (ResourceDefinition definition in registration.Definitions)
                    {
                        string resourceID = definition.DefinitionID;
                        if (resourceID == RESOURCE_INJURY || (resourceID == RESOURCE_HEALTH && actor.isDead))
                            continue;
                        ResourceInstance resource = registration.Resources.GetResource(resourceID);
                        float rate = registration.PlayerClass != null
                            && (resourceID == RESOURCE_HEALTH || resourceID == RESOURCE_MANA)
                            ? ResolvePlayerRecoveryRate(registration, resource, resourceID, inCombat)
                            : ResolveRegenRate(definition, registration.Stats);
                        if (resourceID == RESOURCE_HEALTH && rate > 0f)
                            rate *= healthRecoveryMultiplier;
                        if (rate == 0f)
                            continue;

                        if ((rate > 0f && resource.CurrentValue >= resource.EffectiveMaximum)
                            || (rate < 0f && resource.CurrentValue <= 0f))
                            continue;

                        float next = resource.CurrentValue + rate * elapsed;
                        bool mayInvokeDeath = resourceID == RESOURCE_HEALTH
                            && next <= 0f && !actor.isDead;
                        registration.Resources.SetCurrentValue(resourceID, next);

                        if (mayInvokeDeath
                            && (!_registeredActors.TryGetValue(actor, out currentRegistration)
                                || !ReferenceEquals(currentRegistration, registration)))
                            break;
                    }

                    if (!hasHealth || actor == null || actor.isDead || actor.IsRetiredFromServer
                        || !registration.Stats.TryGetStat("injury_recovery", out var recovery)
                        || recovery.CurrentValue <= 0f
                        || !_registeredActors.TryGetValue(actor, out currentRegistration)
                        || !ReferenceEquals(currentRegistration, registration))
                        continue;

                    var injury = registration.Resources.GetResource(RESOURCE_INJURY);
                    float removed = (float)Math.Min(injury.CurrentValue,
                        (double)recovery.CurrentValue / 5d * elapsed);
                    if (removed > 0f)
                        registration.Resources.AddCurrentValue(RESOURCE_INJURY, -removed);
                }
            }
            finally
            {
                _regenSnapshot.Clear();
            }
        }

        private static float ResolvePlayerRecoveryRate(
            RegisteredActor registration, ResourceInstance resource, string resourceID, bool inCombat)
        {
            bool health = resourceID == RESOURCE_HEALTH;
            var definition = registration.PlayerClass;
            float fraction = health
                ? (inCombat ? definition.HealthRecoveryInCombatPerSecond : definition.HealthRecoveryOutOfCombatPerSecond)
                : (inCombat ? definition.ManaRecoveryInCombatPerSecond : definition.ManaRecoveryOutOfCombatPerSecond);
            string statID = health ? STAT_HEALTH_RECOVERY : STAT_MANA_RECOVERY;
            float additional = registration.Stats.TryGetStat(statID, out var stat) ? stat.CurrentValue / 5f : 0f;
            return resource.IntrinsicMaximum * fraction + additional;
        }

        private static float ResolveRegenRate(
            ResourceDefinition definition, ActorStatContainer stats)
        {
            if (definition.RegenMode == ResourceRegenMode.Fixed)
                return definition.RegenPerSecond;

            return stats.TryGetStat(definition.RegenSourceStat.DefinitionID, out var source)
                ? source.EffectiveMaximum * definition.RegenMultiplier
                : 0f;
        }

        private static void AddInjuryCapacity(
            Dictionary<string, ResourceInstance> resources, float fraction)
        {
            if (!resources.TryGetValue(RESOURCE_HEALTH, out var health))
                return;

            resources.Add(RESOURCE_INJURY, new ResourceInstance(
                health.IntrinsicMaximum * fraction,
                health.EffectiveMaximum * fraction,
                0f));
        }

        private Dictionary<string, ResourceInstance> ResolvePlayerResources(PlayerActor actor)
        {
            var definition = ClassDefinitionLibrary.Instance.GetDefinition(actor.CharacterData.ClassID);
            int levelIndex = actor.GetLevel() - ExperienceCalculator.MIN_LEVEL;
            var modifiers = CollectCapacityModifiers(actor);

            Dictionary<string, ResourceInstance> resources = new(StringComparer.Ordinal);
            foreach (var curve in definition.ResourceCurves)
            {
                ResourceDefinition resource = curve.Resource;
                modifiers.TryGetValue(resource, out var contribution);

                resources.Add(resource.DefinitionID, ResolveCapacity(
                    resource, curve.Capacities[levelIndex],
                    contribution.Flat, contribution.Percent));
            }

            AddInjuryCapacity(resources, GameConfigurationManager.Config.PlayerInjuryCapFraction);

            return resources;
        }

        private Dictionary<string, ResourceInstance> ResolveNPCResources(Actor actor)
        {
            Dictionary<string, ResourceInstance> resources = new(StringComparer.Ordinal);
            var profile = actor.GetComponent<NPCStatProfile>();
            if (profile == null)
                return resources;
            var modifiers = CollectCapacityModifiers(actor);

            foreach (var entry in profile.ResourceCapacities)
            {
                ResourceDefinition resource = entry.Resource;
                modifiers.TryGetValue(resource, out var contribution);

                resources.Add(resource.DefinitionID, ResolveCapacity(
                    resource, entry.Value, contribution.Flat, contribution.Percent));
            }

            AddInjuryCapacity(resources, profile.InjuryCapFraction);

            return resources;
        }

        private static Dictionary<ResourceDefinition, (double Flat, double Percent)> CollectCapacityModifiers(
            Actor actor)
        {
            Dictionary<ResourceDefinition, (double Flat, double Percent)> modifiers = new();

            void Add(ResourceDefinition resource, double flat, double percent)
            {
                modifiers.TryGetValue(resource, out var previous);
                modifiers[resource] = (previous.Flat + flat, previous.Percent + percent);
            }

            if (actor is PlayerActor)
            {
                var equipment = actor.GetComponent<PlayerEquipment>();
                foreach (var slot in equipment.Equipment)
                {
                    if (slot.Value == null)
                        continue;

                    foreach (var entry in slot.Value.BaseItem.ResourceCapacityBonuses)
                        Add(entry.Resource, entry.Value, 0d);
                }
            }

            var resources = actor.GetComponent<ActorResourceContainer>();
            foreach (var modifier in resources.CapacityModifiers)
                Add(modifier.Resource, modifier.FlatModifier, modifier.PercentModifier);

            return modifiers;
        }

        private static ResourceInstance ResolveCapacity(
            ResourceDefinition definition, float intrinsic, double flat, double percent)
        {
            float effective = (float)Math.Max(0d, (intrinsic + flat) * (1d + percent));

            if (definition.DefinitionID == "health"
                && (intrinsic <= 0f || effective <= 0f))
                throw new InvalidOperationException("Health capacity must remain positive.");

            return new ResourceInstance(
                intrinsic, effective, definition.StartsAtZero ? 0f : effective);
        }
    }
}
