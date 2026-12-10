using Game.Shared.Data;
using Game.Shared.Networking;
using Game.Shared.Runtime.Actors;
using Game.Shared.Utility;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Server.Core
{
    /// <summary>Manages server-side actor resource lifecycle and calculations.</summary>
    public sealed class ServerResourceManager : MonoBehaviour
    {
        private static ServerResourceManager _instance;
        private readonly Dictionary<Actor, RegisteredActor> _registeredActors = new();

        /// <summary>Gets the active resource manager.</summary>
        public static ServerResourceManager Instance => _instance;
        /// <summary>Gets whether the resource manager has completed initialization.</summary>
        public static bool IsInitialized => _instance != null;

        private sealed class RegisteredActor
        {
            internal ActorResourceContainer Resources { get; }
            internal ActorStatContainer Stats { get; }
            internal ResourceDefinition[] Definitions { get; }

            internal RegisteredActor(
                ActorResourceContainer resources,
                ActorStatContainer stats,
                ResourceDefinition[] definitions)
            {
                Resources = resources;
                Stats = stats;
                Definitions = definitions;
            }
        }

        private void Awake()
        {
            if (_instance != null)
                throw new InvalidOperationException("ServerResourceManager is already initialized.");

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
            _registeredActors.Clear();
            _instance = null;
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

            _registeredActors.Add(actor,
                new RegisteredActor(resources, stats, definitions.ToArray()));
        }

        /// <summary>Stops resource processing for the actor; already removed is a no-op.</summary>
        /// <param name="actor">The retiring actor.</param>
        public void UnregisterActor(Actor actor)
        {
            _registeredActors.Remove(actor);
        }

        /// <summary>Initializes a player's resources from the current authored capacities.</summary>
        /// <param name="actor">The player whose ordinary stats and equipment are initialized.</param>
        public void InitializePlayerResources(PlayerActor actor)
        {
            var initialResources = ResolvePlayerResources(actor);
            actor.GetComponent<ActorResourceContainer>().InitializeResources(initialResources);
        }

        /// <summary>Initializes an NPC's resources from its authored resource capacities.</summary>
        /// <param name="actor">The NPC whose ordinary stats are initialized.</param>
        public void InitializeNPCResources(NPCActor actor)
        {
            var initialResources = ResolveNPCResources(actor);
            actor.GetComponent<ActorResourceContainer>().InitializeResources(initialResources);
        }

        /// <summary>Recalculates the capacities of an initialized actor.</summary>
        /// <param name="actor">The registered actor whose authoritative inputs changed.</param>
        public void Recalculate(Actor actor)
        {
            RegisteredActor registration = _registeredActors[actor];
            Dictionary<string, ResourceInstance> capacities = actor is PlayerActor player
                ? ResolvePlayerResources(player)
                : ResolveNPCResources((NPCActor)actor);

            registration.Resources.ApplyCapacities(capacities);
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

            return resources;
        }

        private Dictionary<string, ResourceInstance> ResolveNPCResources(NPCActor actor)
        {
            var profile = actor.GetComponent<NPCStatProfile>();
            var modifiers = CollectCapacityModifiers(actor);

            Dictionary<string, ResourceInstance> resources = new(StringComparer.Ordinal);
            foreach (var entry in profile.ResourceCapacities)
            {
                ResourceDefinition resource = entry.Resource;
                modifiers.TryGetValue(resource, out var contribution);

                resources.Add(resource.DefinitionID, ResolveCapacity(
                    resource, entry.Value, contribution.Flat, contribution.Percent));
            }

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
