using Debug = Game.Shared.Utility.FormattedDebug;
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
    /// <summary>Applies healing to an aura target.</summary>
    [System.Serializable]
    [MovedFrom(true, "Game.Shared.Data", "Game.Shared")]
    public class AuraEffect_Heal : AuraImmediateEffectDefinition
    {
        /// <summary>Gets the generated effect description.</summary>
        public override string Description => $"Healing {BaseHealing} health per tick.";

        /// <summary>Gets or sets the base healing amount.</summary>
        public float BaseHealing;
        /// <summary>Gets or sets stat scaling entries.</summary>
        public List<StatScaling> StatScaling = new();

        /// <summary>Executes healing for an aura target.</summary>
        public override void Execute(AuraContext ctx, Actor target)
        {
            if (target == null || target.isDead || target.IsRetiredFromServer)
                return;

            Actor source = ctx.Caster;
            if (source != null && source.IsRetiredFromServer)
                source = null;
            var casterStats = source != null ? source.GetComponent<ActorStatContainer>() : null;

            int stackCount = ctx.Definition.StackBehavior == AuraStackBehavior.IndependentDuration
                ? ctx.Stacks
                : 1;
            int healing = 0;
            for (int stackIndex = 0; stackIndex < stackCount; stackIndex++)
                healing += CalculateHealing(casterStats);
            if (healing <= 0) return;

            float injuryHealingRating = casterStats != null
                && casterStats.TryGetStat("injury_healing", out var stat)
                ? Mathf.Max(0f, stat.CurrentValue) : 0f;
            var resources = target.GetComponent<ActorResourceContainer>();
            if (resources.TryApplyHealthHealing(healing, injuryHealingRating, out var resolved)
                && source != null && !source.IsRetiredFromServer)
                NotifyHealing(source, target, Mathf.RoundToInt(resolved.AppliedHealth));
        }

        private void NotifyHealing(Actor source, Actor target, int healing)
        {
            source.PublishCombatLogToObservers(new CombatLogEntry
            {
                Source = source,
                Target = target,
                Amount = healing,
                EntryType = CombatHistoryEntryType.Heal,
                ResultType = CombatLogResultType.Hit,
            });
        }

        private int CalculateHealing(ActorStatContainer casterStats)
        {
            float healing = BaseHealing;
            if (casterStats != null)
            {
                foreach (var scaling in StatScaling)
                {
                    if (casterStats.TryGetStat(scaling.Stat.DefinitionID, out var stat))
                        healing += stat.CurrentValue * scaling.Coefficient;
                }
            }
            healing *= GaussianTable.Next();
            return Mathf.RoundToInt(healing);
        }
    }
}
