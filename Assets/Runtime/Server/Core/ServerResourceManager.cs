using Game.Shared.Data;
using Game.Shared.Networking;
using Game.Shared.Runtime.Actors;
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
    }
}
