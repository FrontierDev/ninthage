using System;
using UnityEngine;

namespace Game.Shared.Data.AuraEffectDefinitions
{
    /// <summary>Defines flat Haste percentage points contributed by each accepted aura stack.</summary>
    [Serializable]
    public sealed class AuraEffect_Haste : AuraPersistentEffectDefinition
    {
        [SerializeField] private float _percentagePerStack;

        /// <summary>Gets the authored Haste contribution per accepted stack.</summary>
        public float PercentagePerStack => _percentagePerStack;

        /// <summary>Gets the authored effect description.</summary>
        public override string Description => $"+{_percentagePerStack}% Haste per stack.";

        /// <summary>Validates the authored contribution during definition validation.</summary>
        public override bool IsValid(AuraDefinition definition) =>
            float.IsFinite(_percentagePerStack) && _percentagePerStack >= 0f;

        /// <summary>Gets the sum of authored Haste percentage points per stack, from a validated definition.</summary>
        public static float GetTotalPercentagePerStack(AuraDefinition definition)
        {
            double total = 0d;
            foreach (var component in definition.Components)
            {
                if (component?.EffectDefinition is AuraEffect_Haste haste)
                    total += haste.PercentagePerStack;
            }

            return (float)total;
        }
    }
}
