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
    }

    /// <summary>Owns the resources of an actor independently of its stats.</summary>
    [DisallowMultipleComponent]
    public sealed class ActorResourceContainer : MonoBehaviour
    {
        private readonly Dictionary<string, ResourceInstance> _resources = new(StringComparer.Ordinal);

        /// <summary>Gets the actor's resource entries.</summary>
        public IEnumerable<KeyValuePair<string, ResourceInstance>> All => _resources;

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

        /// <summary>Restores validated current resource values before player admission.</summary>
        /// <param name="currentValues">Applicable resource IDs and restored current values.</param>
        public void RestoreCurrentValues(IReadOnlyDictionary<string, float> currentValues)
        {
            if (!NetworkManager.isServerStatic)
                throw new InvalidOperationException("Resource restoration requires server authority.");
            if (currentValues == null)
                throw new ArgumentNullException(nameof(currentValues));

            foreach (var entry in currentValues)
            {
                if (!TryGetResource(entry.Key, out _)
                    || float.IsNaN(entry.Value) || float.IsInfinity(entry.Value))
                    throw new InvalidOperationException($"Invalid restored resource '{entry.Key}'.");
            }

            foreach (var entry in currentValues)
            {
                ResourceInstance previous = _resources[entry.Key];
                _resources[entry.Key] = new ResourceInstance(
                    previous.IntrinsicMaximum, previous.EffectiveMaximum, entry.Value);
            }
        }
    }
}
