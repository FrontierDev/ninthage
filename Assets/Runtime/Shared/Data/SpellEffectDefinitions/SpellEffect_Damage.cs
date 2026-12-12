using Game.Shared;
using Game.Shared.Data.AuraEffectDefinitions;
using Game.Shared.Networking;
using Game.Shared.Runtime.Spellcasting;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Scripting.APIUpdating;
using UnityEngine.Serialization;

using Game.Shared.Runtime.Actors;
using Game.Shared.Utility;
namespace Game.Shared.Data.SpellEffectDefinitions
{
    /// <summary>Identifies which weapon damage is included in a spell effect.</summary>
    public enum SpellWeaponDamageMode
    {
        None,
        MainHand,
        OffHand,
        Both
    }

    [System.Serializable]
    [MovedFrom(true, "Game.Shared.Data", "Game.Shared")]
    /// <summary>Calculates and applies damage to a spell target.</summary>
    public class SpellEffect_Damage : SpellEffectDefinition
    {
        /// <summary>Gets or sets the base damage.</summary>
        public float BaseDamage;
        /// <summary>Gets or sets the weapon damage contribution.</summary>
        public SpellWeaponDamageMode WeaponDamageMode = SpellWeaponDamageMode.None;
        /// <summary>Gets or sets the stat scaling entries.</summary>
        public List<StatScaling> StatScaling = new();
        /// <summary>Gets or sets the damage schools.</summary>
        public List<DamageSchoolDefinition> DamageSchools = new();
        /// <summary>Gets or sets the hit category.</summary>
        public SpellHitType HitType = SpellHitType.Auto;
        /// <summary>Gets or sets the damage category.</summary>
        public SpellDamageType DamageType = SpellDamageType.Spell;
        /// <summary>Gets or sets whether the effect bypasses hit checks.</summary>
        public bool AlwaysHits = false;
        /// <summary>Gets or sets whether this damage can critically hit.</summary>
        public bool CanCrit = true;

        /// <summary>Gets or sets whether damage uses a projectile.</summary>
        public bool UsesProjectile = false;
        /// <summary>Gets or sets the projectile addressable path.</summary>
        public string ProjectileAddressablePath;
        /// <summary>Gets or sets the projectile speed.</summary>
        public float ProjectileSpeed;

        /// <summary>Gets or sets whether damage applies an aura.</summary>
        public bool ApplyAura = false;
        /// <summary>Gets or sets the aura applied with damage.</summary>
        public AuraDefinition Aura;
        /// <summary>Gets or sets the aura stack count.</summary>
        public int AuraStacks = 1;

        [SerializeField, FormerlySerializedAs("casterEvents")] private List<SpellActorEvent> _casterEvents = new();
        /// <summary>Gets the caster events raised by this effect.</summary>
        public override List<SpellActorEvent> CasterEvents => _casterEvents;

        [SerializeField, FormerlySerializedAs("targetEvents")] private List<SpellActorEvent> _targetEvents = new();
        /// <summary>Gets the target events raised by this effect.</summary>
        public override List<SpellActorEvent> TargetEvents => _targetEvents;

        private const string StatHealth = "health";

        /// <summary>Creates a copy of this effect.</summary>
        public override SpellEffectDefinition Clone()
        {
            var clone = (SpellEffect_Damage)MemberwiseClone();
            clone.BaseDamage = this.BaseDamage;
            clone.WeaponDamageMode = this.WeaponDamageMode;
            clone.HitType = this.HitType;
            clone.DamageType = this.DamageType;
            clone.AlwaysHits = this.AlwaysHits;
            clone.CanCrit = this.CanCrit;
            clone.UsesProjectile = this.UsesProjectile;
            clone.ProjectileAddressablePath = this.ProjectileAddressablePath;
            clone.ProjectileSpeed = this.ProjectileSpeed;
            clone.ApplyAura = this.ApplyAura;
            clone.Aura = this.Aura; // If AuraDefinition is mutable, consider cloning it too
            clone.AuraStacks = this.AuraStacks;

            // Deep copy lists
            clone.StatScaling = this.StatScaling
                .Select(s => new StatScaling
                {
                    Stat = s.Stat, // If Stat is a reference type, clone if needed
                    Coefficient = s.Coefficient
                }).ToList();

            clone.DamageSchools = this.DamageSchools
                .Select(ds => ds) // If DamageSchoolDefinition is mutable, clone if needed
                .ToList();

            clone._casterEvents = new(this._casterEvents);
            clone._targetEvents = new(this._targetEvents);

            return clone;
        }

        /// <summary>Calculates and applies the configured damage.</summary>
        public override void Execute(SpellContext ctx, Actor target)
        {
            var casterStats = ctx.Caster.GetComponent<ActorStatContainer>();
            int damage = CalculateDamage(ctx, casterStats);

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
                        ApplyDamage(ctx, casterStats, capturedTarget, damage);
                });
            }
            else
            {
                ApplyDamage(ctx, casterStats, target, damage);
            }
        }

        private int CalculateDamage(SpellContext ctx, ActorStatContainer casterStats)
        {
            if (ctx.Caster is PlayerActor player
                && ctx.Spell.BaseDefinition == GameConfigurationManager.Config.AutoAttackSpell
                && WeaponDamageMode == SpellWeaponDamageMode.MainHand
                && player.GetComponent<PlayerEquipment>().TryGetItem(ItemSlot.MainHand, out var item)
                && item.BaseItem is ItemDefinition weapon
                && weapon.ItemType == ItemType.Weapon)
            {
                string powerID = weapon.GetWeaponPowerStatID();
                float power = powerID != null && casterStats.TryGetStat(powerID, out var stat)
                    ? stat.CurrentValue : 0f;
                float raw = power * weapon.SwingTimer / 3f;
                return Mathf.RoundToInt(raw * GaussianTable.Next());
            }

            float damage = BaseDamage;

            switch (WeaponDamageMode)
            {
                case SpellWeaponDamageMode.MainHand:
                    damage += casterStats.GetComponent<Actor>().GetWeaponDamage(ItemSlot.MainHand);
                    break;
                case SpellWeaponDamageMode.OffHand:
                    damage += casterStats.GetComponent<Actor>().GetWeaponDamage(ItemSlot.OffHand);
                    break;
                case SpellWeaponDamageMode.Both:
                    damage += casterStats.GetComponent<Actor>().GetWeaponDamage(ItemSlot.MainHand);
                    damage += casterStats.GetComponent<Actor>().GetWeaponDamage(ItemSlot.OffHand);
                    break;
            }

            foreach (var scaling in StatScaling)
            {
                if (casterStats.TryGetStat(scaling.Stat.DefinitionID, out var stat))
                    damage += stat.CurrentValue * scaling.Coefficient;
            }
            damage *= GaussianTable.Next();

            return Mathf.RoundToInt(damage);
        }

        private void ApplyDamage(SpellContext ctx, ActorStatContainer casterStats, Actor target, int damage)
        {
            Actor source = ctx.Caster;
            if (source == null || source.IsRetiredFromServer
                || target == null || target.isDead || target.IsRetiredFromServer)
                return;

            var sourceID = source.ID;
            ActorEndpoint.onServerHostileCombatActivity?.Invoke(source, target);
            if (source == null || source.IsRetiredFromServer
                || target == null || target.isDead || target.IsRetiredFromServer)
                return;

            var targetStats = target.GetComponent<ActorStatContainer>();
            var (attackID, defenceID) = DamageType switch
            {
                SpellDamageType.Melee => ("melee_attack", "bonus_melee_defence"),
                SpellDamageType.Ranged => ("ranged_attack", "bonus_ranged_defence"),
                SpellDamageType.Spell => ("spell_attack", "bonus_spell_defence"),
                _ => throw new System.ArgumentOutOfRangeException(nameof(DamageType), DamageType, "Invalid damage type.")
            };
            float attack = GetFamilyAttack(source, casterStats, attackID);
            string attackBonusID = GetCreatureBonusStatID(target.GetCreatureType(), true);
            string defenceBonusID = GetCreatureBonusStatID(source.GetCreatureType(), false);
            if (attackBonusID != null)
                attack += ReadStat(casterStats, attackBonusID);
            float defence = ReadStat(targetStats, "defence") + ReadStat(targetStats, defenceID);
            if (defenceBonusID != null)
                defence += ReadStat(targetStats, defenceBonusID);
            attack = Mathf.Max(0f, attack);
            defence = Mathf.Max(0f, defence);
            float hitProbability = GetHitProbability(attack, defence);

            if (!AlwaysHits && hitProbability < 1f && Random.value >= hitProbability)
            {
                var defended = new ResolvedDamage(
                    source, sourceID, target, DamageDelivery.Direct, false, ActiveDefenceType.None,
                    CombatLogResultType.Defended, HitType, DamageSchools, Mathf.Max(0f, damage),
                    0f, 0f, default, 0f, 0f, false);
                ActorEndpoint.onServerDamageResolved?.Invoke(defended);
                ActorEndpoint.PublishDamageLog(defended, DamageSchools);
                return;
            }

            bool isCrit = false;
            if (CanCrit)
            {
                float efficiency = source is PlayerActor player ? player.GetCriticalConversionEfficiency() : 1f;
                isCrit = Random.value < GetCriticalProbability(attack, defence, efficiency);
            }

            float magnitude = damage;
            if (isCrit)
            {
                float criticalDamage = casterStats.TryGetStat("critical_damage", out var criticalStat)
                    ? criticalStat.CurrentValue
                    : ActorStatDefinitionLibrary.Instance.GetDefinition("critical_damage").BaseValue;
                magnitude *= Mathf.Max(0f, criticalDamage / 100f);
            }

            var targetResources = target.GetComponent<ActorResourceContainer>();
            if (!targetResources.TryGetResource(StatHealth, out _))
                return;

            int attackerLevel = source.GetLevel();
            var (activeDefence, blockAmount) =
                ActorEndpoint.onServerResolveActiveDefence(source, target, DamageType);
            if (target == null || target.isDead || target.IsRetiredFromServer)
                return;

            if (activeDefence is ActiveDefenceType.Dodge or ActiveDefenceType.Parry)
            {
                var avoided = new ResolvedDamage(
                    source, sourceID, target, DamageDelivery.Direct, isCrit, activeDefence,
                    activeDefence == ActiveDefenceType.Dodge
                        ? CombatLogResultType.Dodged : CombatLogResultType.Parried,
                    HitType, DamageSchools, Mathf.Max(0f, magnitude),
                    0f, 0f, default, 0f, 0f, false);
                ActorEndpoint.onServerDamageResolved?.Invoke(avoided);
                ActorEndpoint.PublishDamageLog(avoided, DamageSchools);
                return;
            }

            float damageAfterResistance = Mathf.Max(0f,
                Mathf.RoundToInt(magnitude * CalculateMitigation(targetStats, attackerLevel)));
            float blockPrevented = activeDefence == ActiveDefenceType.Block
                ? Mathf.Min(blockAmount, damageAfterResistance) : 0f;
            float preAbsorbDamage = damageAfterResistance - blockPrevented;
            AbsorptionResolution absorption = preAbsorbDamage > 0f
                ? ActorEndpoint.onServerConsumeAbsorption(target, DamageSchools, preAbsorbDamage)
                : default;

            if (target == null || target.isDead || target.IsRetiredFromServer)
                return;

            var result = preAbsorbDamage > 0f && absorption.TotalAbsorbed >= preAbsorbDamage
                ? CombatLogResultType.Absorbed
                : activeDefence == ActiveDefenceType.Block
                    ? CombatLogResultType.Blocked
                    : isCrit ? CombatLogResultType.CriticalHit : CombatLogResultType.Hit;

            if (!targetResources.TryCommitHealthDamage(
                source, sourceID, DamageDelivery.Direct, isCrit, activeDefence, result,
                HitType, DamageSchools, Mathf.Max(0f, magnitude), damageAfterResistance,
                blockPrevented, absorption, out var resolved))
                return;

            ActorEndpoint.onServerDamageResolved?.Invoke(resolved);
            InvokeEvents(SpellActorEventTarget.Caster, ctx, source, target);
            InvokeEvents(SpellActorEventTarget.Target, ctx, source, target);
            ActorEndpoint.PublishDamageLog(resolved, DamageSchools);

            if (ApplyAura && Aura != null && source != null && !source.IsRetiredFromServer
                && target != null && !target.isDead && !target.IsRetiredFromServer)
                ActorEndpoint.onServerApplyAura?.Invoke(Aura, source, target, AuraStacks);
        }

        private void InvokeEvents(SpellActorEventTarget mode, SpellContext ctx, Actor source, Actor target)
        {
            if (source == null || source.IsRetiredFromServer
                || target == null || target.IsRetiredFromServer)
                return;

            var events = mode == SpellActorEventTarget.Caster ? CasterEvents : TargetEvents;
            if (events.Count == 0)
                return;

            var actorEvents = (mode == SpellActorEventTarget.Caster ? source : target).GetComponent<ActorEvents>();
            if (actorEvents == null)
                return;

            foreach (var evt in events)
            {
                switch (evt)
                {
                    case SpellActorEvent.onAutoAttackHit:
                        actorEvents.onServerAutoAttackHit?.Invoke(ctx, target);
                        break;
                    case SpellActorEvent.onAutoAttackTaken:
                        actorEvents.onServerAutoAttackTaken?.Invoke(ctx, target);
                        break;
                }

                if (source == null || source.IsRetiredFromServer
                    || target == null || target.IsRetiredFromServer)
                    return;
            }
        }

        private static float ReadStat(ActorStatContainer stats, string id) =>
            stats.TryGetStat(id, out var stat) ? stat.CurrentValue : 0f;

        private float GetFamilyAttack(Actor caster, ActorStatContainer stats, string attackID)
        {
            if (caster is not PlayerActor player
                || DamageType == SpellDamageType.Spell
                || WeaponDamageMode is not (SpellWeaponDamageMode.MainHand or SpellWeaponDamageMode.OffHand)
                || !stats.TryGetStat(attackID, out var family))
                return ReadStat(stats, attackID);

            var equipment = player.GetComponent<PlayerEquipment>();
            var experience = player.GetComponent<PlayerExperience>();
            var slot = WeaponDamageMode == SpellWeaponDamageMode.MainHand ? ItemSlot.MainHand : ItemSlot.OffHand;
            int skillLevel = 0;
            if (equipment.TryGetItem(slot, out var item) && item?.BaseItem != null
                && item.BaseItem.ItemType == ItemType.Weapon)
            {
                var type = item.BaseItem.WeaponType;
                bool matches = DamageType == SpellDamageType.Ranged
                    ? type is ItemWeaponType.Bow or ItemWeaponType.Crossbow or ItemWeaponType.Gun
                    : type is ItemWeaponType.Sword or ItemWeaponType.Axe or ItemWeaponType.Mace
                        or ItemWeaponType.Dagger or ItemWeaponType.Staff;
                if (matches)
                {
                    skillLevel = 1;
                    foreach (var skill in experience.WeaponSkills)
                    {
                        if (skill.WeaponType != type)
                            continue;
                        skillLevel = skill.Level;
                        break;
                    }
                }
            }

            return (2f * skillLevel + family.FlatModifier) * (1f + family.PercentModifier);
        }

        private static string GetCreatureBonusStatID(CreatureType type, bool attack) => type switch
        {
            CreatureType.Aberration => attack ? "attack_vs_aberration" : "defence_vs_aberration",
            CreatureType.Beast => attack ? "attack_vs_beast" : "defence_vs_beast",
            CreatureType.Celestial => attack ? "attack_vs_celestial" : "defence_vs_celestial",
            CreatureType.Construct => attack ? "attack_vs_construct" : "defence_vs_construct",
            CreatureType.Dragon => attack ? "attack_vs_dragon" : "defence_vs_dragon",
            CreatureType.Elemental => attack ? "attack_vs_elemental" : "defence_vs_elemental",
            CreatureType.Fey => attack ? "attack_vs_fey" : "defence_vs_fey",
            CreatureType.Fiend => attack ? "attack_vs_fiend" : "defence_vs_fiend",
            CreatureType.Giant => attack ? "attack_vs_giant" : "defence_vs_giant",
            CreatureType.Humanoid => attack ? "attack_vs_humanoid" : "defence_vs_humanoid",
            CreatureType.Monstrosity => attack ? "attack_vs_monstrosity" : "defence_vs_monstrosity",
            CreatureType.Ooze => attack ? "attack_vs_ooze" : "defence_vs_ooze",
            CreatureType.Plant => attack ? "attack_vs_plant" : "defence_vs_plant",
            CreatureType.Undead => attack ? "attack_vs_undead" : "defence_vs_undead",
            _ => null
        };

        private static float GetHitProbability(float attack, float defence)
        {
            if (attack >= defence)
                return 1f;
            float ratio = attack / defence;
            return 0.05f + 0.95f * ratio * ratio;
        }

        private static float GetCriticalProbability(float attack, float defence, float efficiency)
        {
            double surplus = System.Math.Max(0d, (double)attack - defence);
            double convertedSurplus = efficiency * surplus;
            return (float)(0.04d + 0.36d * convertedSurplus / (100d + convertedSurplus));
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
