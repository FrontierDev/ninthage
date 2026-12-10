using System;
using Game.Shared.Runtime.Actors;
using UnityEngine;

namespace Game.Shared.Runtime.Spellcasting.SpellModifiers
{
    /// <summary>Applies an additive percentage-point Haste contribution.</summary>
    [Serializable]
    public sealed class HasteScaling : IScalableModifier
    {
        [SerializeField] private float _hastePercentage;
        [SerializeField] private string _source;

        /// <summary>Gets the Haste contribution in percentage points.</summary>
        public float HastePercentage => _hastePercentage;
        /// <summary>Gets the modifier source.</summary>
        public string Source => _source;
        /// <summary>Gets the modifier priority.</summary>
        public int Priority => 100;

        /// <summary>Initializes an empty Haste modifier.</summary>
        public HasteScaling() { }

        /// <summary>Initializes a Haste modifier.</summary>
        public HasteScaling(string source, float hastePercentage)
        {
            if (float.IsNaN(hastePercentage) || float.IsInfinity(hastePercentage) || hastePercentage < 0f)
                throw new ArgumentOutOfRangeException(nameof(hastePercentage));
            _source = source;
            _hastePercentage = hastePercentage;
        }

        /// <summary>Returns whether this modifier affects the effective timings.</summary>
        public bool AppliesTo(SpellOverride spell) =>
            _hastePercentage > 0f && (spell.CastTime > 0f
                || (spell.BaseDefinition.CooldownScalesWithHaste && spell.Cooldown > 0f));

        /// <summary>Applies Haste to eligible effective timings.</summary>
        public void Apply(SpellOverride spell, Actor actor)
        {
            float divisor = 1f + _hastePercentage / 100f;
            if (spell.CastTime > 0f)
                spell.CastTime /= divisor;
            if (spell.BaseDefinition.CooldownScalesWithHaste && spell.Cooldown > 0f)
                spell.Cooldown /= divisor;
        }

        /// <summary>Scales this contribution by rank.</summary>
        public void Scale(int rank)
        {
            if (rank < 0)
                throw new ArgumentOutOfRangeException(nameof(rank));
            Validate(_hastePercentage);
            float candidate = _hastePercentage * rank;
            Validate(candidate);
            _hastePercentage = candidate;
        }

        /// <summary>Adds another Haste contribution.</summary>
        public void Combine(ISpellModifier other)
        {
            if (other is not HasteScaling haste)
                return;
            Validate(_hastePercentage);
            Validate(haste._hastePercentage);
            float candidate = _hastePercentage + haste._hastePercentage;
            Validate(candidate);
            _hastePercentage = candidate;
        }

        private static void Validate(float value)
        {
            if (float.IsNaN(value) || float.IsInfinity(value) || value < 0f)
                throw new ArgumentOutOfRangeException(nameof(value), "Haste must be finite and nonnegative.");
        }
    }
}
