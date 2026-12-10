using Game.Shared.Networking;
using Game.Shared.Runtime.Spellcasting;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Scripting.APIUpdating;

using Game.Shared.Runtime.Actors;
using Game.Shared.Utility;
namespace Game.Shared.Data.AuraEffectDefinitions
{
    /// <summary>Applies mitigated damage to an aura target.</summary>
    [System.Serializable]
    [MovedFrom(true, "Game.Shared.Data", "Game.Shared")]
    public class AuraEffect_Damage : AuraImmediateEffectDefinition
    {
        /// <summary>Gets the generated effect description.</summary>
        public override string Description => $"Taking {BaseDamage} {string.Join("/", DamageSchools.Select(ds => ds.DisplayName))} damage.";

        /// <summary>Gets or sets the base damage amount.</summary>
        public float BaseDamage;
        /// <summary>Gets or sets stat scaling entries.</summary>
        public List<StatScaling> StatScaling = new();
        /// <summary>Gets or sets the damage schools.</summary>
        public List<DamageSchoolDefinition> DamageSchools = new();

        private const string STAT_HEALTH = "health";

        /// <summary>Executes damage for an aura target.</summary>
        public override void Execute(AuraContext ctx, Actor target)
        {
            if (target == null || target.isDead || target.IsRetiredFromServer)
                return;

            var targetStats = target.GetComponent<ActorStatContainer>();
            if (targetStats == null)
                return;

            Actor source = ctx.Caster;
            if (source != null && source.IsRetiredFromServer)
                source = null;

            var sourceID = ctx.CasterID;
            var delivery = ctx.Phase == AuraPhase.OnTick
                ? DamageDelivery.Periodic : DamageDelivery.ImmediateAura;
            var casterStats = source != null ? source.GetComponent<ActorStatContainer>() : null;
            int attackerLevel = source != null ? source.GetLevel() : target.GetLevel();
            float mitigation = CalculateMitigation(targetStats, attackerLevel);

            int stackCount = ctx.Definition.StackBehavior == AuraStackBehavior.IndependentDuration
                ? ctx.Stacks : 1;
            float rawDamage = 0f;
            int damage = 0;
            for (int stackIndex = 0; stackIndex < stackCount; stackIndex++)
            {
                int stackDamage = CalculateDamage(casterStats);
                rawDamage += stackDamage;
                stackDamage = Mathf.RoundToInt(stackDamage * mitigation);
                damage += stackDamage;
            }

            if (damage <= 0)
                return;

            TryApplyDamage(source, sourceID, delivery, target, Mathf.Max(0f, rawDamage), damage);
        }

        private void TryApplyDamage(
            Actor source, System.Guid sourceID, DamageDelivery delivery,
            Actor target, float rawDamage, int damage)
        {
            var targetResources = target.GetComponent<ActorResourceContainer>();
            if (!targetResources.TryGetResource(STAT_HEALTH, out _))
                return;

            if (source != null && !source.IsRetiredFromServer)
            {
                ActorEndpoint.onServerHostileCombatActivity?.Invoke(source, target);
                if (target == null || target.isDead || target.IsRetiredFromServer)
                    return;
            }

            AbsorptionResolution absorption =
                ActorEndpoint.onServerConsumeAbsorption(target, DamageSchools, damage);

            if (target == null || target.isDead || target.IsRetiredFromServer)
                return;

            var result = absorption.TotalAbsorbed >= damage
                ? CombatLogResultType.Absorbed : CombatLogResultType.Hit;

            if (!targetResources.TryCommitHealthDamage(
                source, sourceID, delivery, false, ActiveDefenceType.None, result,
                SpellHitType.Ability, DamageSchools, rawDamage, damage, 0f, absorption,
                out var resolved))
                return;

            ActorEndpoint.onServerDamageResolved?.Invoke(resolved);
            ActorEndpoint.PublishDamageLog(resolved, DamageSchools);
        }

        private int CalculateDamage(ActorStatContainer casterStats)
        {
            float damage = BaseDamage;
            if (casterStats != null)
            {
                foreach (var scaling in StatScaling)
                {
                    if (casterStats.TryGetStat(scaling.Stat.DefinitionID, out var stat))
                        damage += stat.CurrentValue * scaling.Coefficient;
                }
            }
            damage *= GaussianTable.Next();
            return Mathf.RoundToInt(damage);
        }

        private float CalculateMitigation(ActorStatContainer targetStats, int attackerLevel)
        {
            float maxMitigation = 0f;
            for (int i = 0; i < DamageSchools.Count; i++)
                maxMitigation = Mathf.Max(maxMitigation, DamageSchools[i].CalculateMitigation(targetStats, attackerLevel));
            return 1f - maxMitigation;
        }
    }
}
