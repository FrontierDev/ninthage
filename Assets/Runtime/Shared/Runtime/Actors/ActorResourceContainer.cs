using Debug = Game.Shared.Utility.FormattedDebug;
using Game.Shared.Data;
using Game.Shared.Networking;
using System;
using System.Collections.Generic;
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

    /// <summary>Owns the resources of an actor independently of its stats.</summary>
    [DisallowMultipleComponent]
    public sealed class ActorResourceContainer : MonoBehaviour
    {
        private const string RESOURCE_HEALTH = "health";
        private Actor _actor;
        private bool _initialized;
        private readonly Dictionary<string, ResourceInstance> _resources = new(StringComparer.Ordinal);

        /// <summary>Gets the actor's resource entries.</summary>
        public IEnumerable<KeyValuePair<string, ResourceInstance>> All => _resources;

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

            if (actor is PlayerActor
                && (!initialResources.TryGetValue(RESOURCE_HEALTH, out var health)
                    || health.IntrinsicMaximum <= 0f))
                throw new InvalidOperationException($"Player '{actor.Name}' requires a positive Health capacity.");

            foreach (var entry in initialResources)
                _resources.Add(entry.Key, entry.Value);

            _actor = actor;
            _initialized = true;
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

            if (resourceID == RESOURCE_HEALTH && committed.CurrentValue <= 0f && !_actor.isDead)
            {
                Debug.Log($"{_actor.Name} has died.");
                _actor.isDead = true;
                ActorEndpoint.onServerStopAutoAttack?.Invoke(_actor);
                ActorEndpoint.onActorDeath?.Invoke(_actor);
                return _resources[resourceID];
            }

            return committed;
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
    }
}
