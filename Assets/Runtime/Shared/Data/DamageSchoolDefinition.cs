using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Serialization;

using Game.Shared.Runtime.Actors;
using Game.Shared.Utility;
namespace Game.Shared.Data
{
    /// <summary>
    /// Defines a player class (e.g. Warrior, Mage, Ranger).
    /// </summary>
    [CreateAssetMenu(fileName = "DamageSchoolDefinition_", menuName = "NinthAge/Definitions/Damage School Definition")]
    public class DamageSchoolDefinition : DataDefinition
    {
        [DefinitionEditorField("General", 0, 20)]
        [SerializeField, FormerlySerializedAs("icon")] private Sprite _icon;

        [DefinitionEditorField("Mitigation", 10, 20, Label = "Resistance Stat")]
        [SerializeField, FormerlySerializedAs("_mitigationRatingStat"), FormerlySerializedAs("mitigationRatingStat")]
        private ActorStatDefinition _resistanceStat;

        /// <summary>Gets the damage school icon.</summary>
        public Sprite Icon => _icon;
        /// <summary>Gets the resistance stat used to calculate mitigation.</summary>
        public ActorStatDefinition ResistanceStat => _resistanceStat;

        /// <summary>Calculates mitigation for the supplied actor stats.</summary>
        public float CalculateMitigation(ActorStatContainer targetStats, int attackerLevel)
        {
            if (_resistanceStat == null || !targetStats.TryGetStat(_resistanceStat.DefinitionID, out var stat))
                return 0f;
            float resistance = Mathf.Max(0f, stat.CurrentValue);
            if (resistance <= 0f)
                return 0f;
            return resistance / (resistance + GetMitigationConstant(attackerLevel));
        }

        private static float GetMitigationConstant(int attackerLevel)
        {
            var curve = GameConfigurationManager.Config.ResistanceMitigationCurve;
            if (curve == null || curve.length == 0)
                throw new InvalidOperationException("ResistanceMitigationCurve must be authored.");
            float constant = curve.Evaluate(attackerLevel);
            if (float.IsNaN(constant) || float.IsInfinity(constant) || constant <= 0f)
                throw new InvalidOperationException("ResistanceMitigationCurve must evaluate to a finite positive value.");
            return constant;
        }

        protected override string AssetPrefix => "DamageSchool";
    }
}
