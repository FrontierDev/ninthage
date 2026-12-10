using System;
using UnityEngine;

namespace Game.Shared.Data.AuraEffectDefinitions
{
    /// <summary>Defines active defence charges granted by an aura.</summary>
    [Serializable]
    public sealed class AuraEffect_ActiveDefence : AuraPersistentEffectDefinition
    {
        [SerializeField] private ActiveDefenceType _type;
        [SerializeField] private int _maximumCharges = 1;
        [SerializeField] private ActiveDefenceAttackFamilies _attackFamilies;
        [SerializeField] private bool _overrideFacingArc;
        [SerializeField] private float _facingArcDegrees = 180f;

        /// <summary>Gets the active defence type.</summary>
        public ActiveDefenceType Type => _type;
        /// <summary>Gets the maximum charge count.</summary>
        public int MaximumCharges => _maximumCharges;
        /// <summary>Gets the resolved eligible families.</summary>
        public ActiveDefenceAttackFamilies AttackFamilies => _attackFamilies == ActiveDefenceAttackFamilies.Default
            ? (_type == ActiveDefenceType.Parry ? ActiveDefenceAttackFamilies.Melee : ActiveDefenceAttackFamilies.All)
            : _attackFamilies;
        /// <summary>Gets the full facing arc in degrees.</summary>
        public float FacingArcDegrees => _overrideFacingArc ? _facingArcDegrees : (_type == ActiveDefenceType.Dodge ? 360f : 180f);
        /// <summary>Gets the authored effect description.</summary>
        public override string Description => $"{_type}: {_maximumCharges} charges.";

        /// <summary>Validates the effect and its aura lifetime.</summary>
        public override bool IsValid(AuraDefinition definition)
        {
            if (definition == null || definition.PersistencePolicy != AuraPersistencePolicy.RuntimeOnly
                || definition.StackBehavior != AuraStackBehavior.RefreshDuration
                || float.IsNaN(definition.BaseDuration) || float.IsInfinity(definition.BaseDuration) || definition.BaseDuration <= 0f
                || (_type != ActiveDefenceType.Block && _type != ActiveDefenceType.Dodge && _type != ActiveDefenceType.Parry)
                || _maximumCharges <= 0)
                return false;
            var allowed = _type == ActiveDefenceType.Parry ? ActiveDefenceAttackFamilies.Melee : ActiveDefenceAttackFamilies.All;
            if ((AttackFamilies & ~allowed) != 0 || AttackFamilies == ActiveDefenceAttackFamilies.Default)
                return false;
            return !_overrideFacingArc || (!float.IsNaN(_facingArcDegrees) && !float.IsInfinity(_facingArcDegrees)
                && _facingArcDegrees > 0f && _facingArcDegrees <= 360f);
        }
    }
}
