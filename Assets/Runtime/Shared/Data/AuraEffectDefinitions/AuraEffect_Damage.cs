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
            if (targetStats == null) return;

            var casterStats = ctx.Caster != null ? ctx.Caster.GetComponent<ActorStatContainer>() : null;
            int attackerLevel = ctx.Caster != null ? ctx.Caster.GetLevel() : target.GetLevel();
            float mitigation = CalculateMitigation(targetStats, attackerLevel);

            int stackCount = ctx.Definition.StackBehavior == AuraStackBehavior.IndependentDuration
                ? ctx.Stacks
                : 1;
            int damage = 0;
            for (int stackIndex = 0; stackIndex < stackCount; stackIndex++)
            {
                int stackDamage = CalculateDamage(casterStats);
                stackDamage = Mathf.RoundToInt(stackDamage * mitigation);
                damage += stackDamage;
            }
            if (damage <= 0) return;

            if (TryApplyDamage(ctx.Caster, target, damage, out float appliedDamage, out float absorbed)
                && ctx.Caster != null && !ctx.Caster.IsRetiredFromServer)
            {
                var result = absorbed >= damage ? CombatLogResultType.Absorbed : CombatLogResultType.Hit;
                NotifyDamage(ctx.Caster, target, Mathf.RoundToInt(appliedDamage), result);
            }
        }

        private bool TryApplyDamage(
            Actor source, Actor target, int damage, out float appliedDamage, out float absorbed)
        {
            appliedDamage = 0f;
            absorbed = 0f;
            var targetResources = target.GetComponent<ActorResourceContainer>();
            if (!targetResources.TryGetResource(STAT_HEALTH, out var health))
                return false;

            if (source != null)
            {
                ActorEndpoint.onServerHostileCombatActivity?.Invoke(source, target);
                if (target == null || target.isDead || target.IsRetiredFromServer)
                    return false;
            }

            absorbed = ActorEndpoint.onServerConsumeAbsorption(target, DamageSchools, damage);
            float healthDamage = Mathf.Max(0f, damage - absorbed);
            if (target == null || target.isDead || target.IsRetiredFromServer)
                return false;
            if (!targetResources.TryGetResource(STAT_HEALTH, out health))
                return false;

            if (healthDamage == 0f)
                return true;

            float previousCurrent = health.CurrentValue;
            ResourceInstance committed = targetResources.AddCurrentValue(STAT_HEALTH, -healthDamage);
            appliedDamage = previousCurrent - committed.CurrentValue;

            if (appliedDamage > 0f)
            {
                if (source != null)
                    ActorEndpoint.onServerHostileDamageCommitted?.Invoke(source, target);
                if (target.TryGetComponent<NPCBehavior>(out var npcBehavior))
                    npcBehavior.OnDamaged(source, Mathf.RoundToInt(appliedDamage));
                if (target is NPCActor && !target.isDead)
                    ActorEndpoint.onServerNPCDamaged?.Invoke(target);
            }

            return true;
        }

        private void NotifyDamage(
            Actor source, Actor target, int damage, CombatLogResultType result)
        {
            source.PublishCombatLogToObservers(new CombatLogEntry
            {
                Source = source,
                Target = target,
                Amount = damage,
                EntryType = CombatHistoryEntryType.Damage,
                ResultType = result,
                HitType = SpellHitType.Ability,
                DamageTypes = DamageSchools
            });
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
