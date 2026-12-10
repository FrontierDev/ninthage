using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Shared.Data.AuraEffectDefinitions
{
    /// <summary>Defines an absorption pool granted by an aura.</summary>
    [Serializable]
    public sealed class AuraEffect_Absorb : AuraPersistentEffectDefinition
    {
        [SerializeField] private float _baseAbsorption;
        [SerializeField] private List<StatScaling> _statScaling = new();
        [SerializeField] private List<DamageSchoolDefinition> _damageSchools = new();

        /// <summary>Gets the base absorption capacity.</summary>
        public float BaseAbsorption => _baseAbsorption;
        /// <summary>Gets the stat scaling contributions.</summary>
        public IReadOnlyList<StatScaling> StatScaling => _statScaling;
        /// <summary>Gets eligible schools; an empty list is universal.</summary>
        public IReadOnlyList<DamageSchoolDefinition> DamageSchools => _damageSchools;
        /// <summary>Gets the authored effect description.</summary>
        public override string Description => $"Absorbs {_baseAbsorption} damage ({(_damageSchools == null || _damageSchools.Count == 0 ? "all schools" : string.Join("/", _damageSchools.ConvertAll(s => s != null ? s.DisplayName : "missing")))}).";

        /// <summary>Validates the authored effect payload.</summary>
        public override bool IsValid(AuraDefinition definition)
        {
            if (!float.IsFinite(_baseAbsorption) || _baseAbsorption < 0f)
                return false;
            if (_statScaling == null || _damageSchools == null)
                return false;
            foreach (var scaling in _statScaling)
                if (scaling == null || scaling.Stat == null || !float.IsFinite(scaling.Coefficient))
                    return false;
            foreach (var school in _damageSchools)
                if (school == null) return false;
            return true;
        }
    }
}
