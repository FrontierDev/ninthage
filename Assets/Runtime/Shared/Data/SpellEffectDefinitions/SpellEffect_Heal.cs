using Debug = Game.Shared.Utility.FormattedDebug;
using Game.Shared.Networking;
using Game.Shared.Runtime.Spellcasting;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Scripting.APIUpdating;
using UnityEngine.Serialization;

using Game.Shared.Runtime.Actors;
using Game.Shared.Utility;
namespace Game.Shared.Data.SpellEffectDefinitions
{
    [System.Serializable]
    [MovedFrom(true, "Game.Shared.Data", "Game.Shared")]
    /// <summary>Calculates and applies healing to a spell target.</summary>
    public class SpellEffect_Heal : SpellEffectDefinition
    {
        /// <summary>Gets or sets the base healing amount.</summary>
        public float BaseHealing;
        /// <summary>Gets or sets the stat scaling entries.</summary>
        public List<StatScaling> StatScaling = new();

        /// <summary>Gets or sets whether healing uses a projectile.</summary>
        public bool UsesProjectile = false;
        /// <summary>Gets or sets the projectile addressable path.</summary>
        public string ProjectileAddressablePath;
        /// <summary>Gets or sets the projectile speed.</summary>
        public float ProjectileSpeed;

        /// <summary>Gets or sets whether healing applies an aura.</summary>
        public bool ApplyAura = false;
        /// <summary>Gets or sets the aura applied with healing.</summary>
        public AuraDefinition Aura;
        /// <summary>Gets or sets the aura stack count.</summary>
        public int AuraStacks = 1;

        [SerializeField, FormerlySerializedAs("casterEvents")] private List<SpellActorEvent> _casterEvents = new();
        /// <summary>Gets the caster events raised by this effect.</summary>
        public override List<SpellActorEvent> CasterEvents => _casterEvents;

        [SerializeField, FormerlySerializedAs("targetEvents")] private List<SpellActorEvent> _targetEvents = new();
        /// <summary>Gets the target events raised by this effect.</summary>
        public override List<SpellActorEvent> TargetEvents => _targetEvents;

        /// <summary>Creates a copy of this effect.</summary>
        public override SpellEffectDefinition Clone()
        {
            var clone = (SpellEffect_Heal)MemberwiseClone();

            clone.BaseHealing = this.BaseHealing;
            clone.StatScaling = new(this.StatScaling);
            clone.UsesProjectile = this.UsesProjectile;
            clone.ProjectileAddressablePath = this.ProjectileAddressablePath;
            clone.ProjectileSpeed = this.ProjectileSpeed;
            clone.ApplyAura = this.ApplyAura;
            clone.Aura = this.Aura;
            clone.AuraStacks = this.AuraStacks;
            clone._casterEvents = new(this._casterEvents);
            clone._targetEvents = new(this._targetEvents);

            return clone;
        }

        /// <summary>Calculates and applies the configured healing.</summary>
        public override void Execute(SpellContext ctx, Actor target)
        {
            var casterStats = ctx.Caster.GetComponent<ActorStatContainer>();
            int healing = CalculateHealing(casterStats);
            float injuryHealingRating = casterStats.TryGetStat("injury_healing", out var stat)
                ? Mathf.Max(0f, stat.CurrentValue) : 0f;

            // If this spell effect uses a projectile, we need to delay the healing application
            // until the projectile "hits" the target.
            if (UsesProjectile && ProjectileSpeed > 0f)
            {
                float distance = Vector3.Distance(ctx.Caster.transform.position, target.transform.position);
                float delay = distance / ProjectileSpeed;

                ctx.Caster.GetComponent<ActorVFXController>()
                    ?.PublishProjectile(target, ProjectileAddressablePath, ProjectileSpeed);

                Actor capturedTarget = target;
                ActorEndpoint.onServerSpellCastDelayedAction?.Invoke(delay, () =>
                {
                    if (capturedTarget != null)
                        ApplyHealing(ctx, capturedTarget, healing, injuryHealingRating);
                });
            }
            else
            {
                ApplyHealing(ctx, target, healing, injuryHealingRating);
            }
        }

        private int CalculateHealing(ActorStatContainer casterStats)
        {
            float healing = BaseHealing;
            foreach (var scaling in StatScaling)
            {
                if (casterStats.TryGetStat(scaling.Stat.DefinitionID, out var stat))
                    healing += stat.CurrentValue * scaling.Coefficient;
            }
            healing *= GaussianTable.Next();
            return Mathf.RoundToInt(healing);
        }

        private void ApplyHealing(SpellContext ctx, Actor target, int healing, float injuryHealingRating)
        {
            Actor source = ctx.Caster;
            if (source == null || source.IsRetiredFromServer
                || target == null || target.isDead || target.IsRetiredFromServer)
                return;

            var targetResources = target.GetComponent<ActorResourceContainer>();
            if (!targetResources.TryApplyHealthHealing(healing, injuryHealingRating, out var resolved))
                return;

            if (healing > 0)
            {
                Debug.Log($"{source.name} healed {resolved.AppliedHealth} health for {target.name}.");

                source.PublishCombatLogToObservers(new CombatLogEntry
                {
                    Source = source,
                    Target = target,
                    Amount = Mathf.RoundToInt(resolved.AppliedHealth),
                    EntryType = CombatHistoryEntryType.Heal,
                    ResultType = CombatLogResultType.Hit,
                });
            }

            if (ApplyAura && Aura != null && source != null && !source.IsRetiredFromServer
                && target != null && !target.isDead && !target.IsRetiredFromServer)
                ActorEndpoint.onServerApplyAura?.Invoke(Aura, source, target, AuraStacks);
        }
    }
}
