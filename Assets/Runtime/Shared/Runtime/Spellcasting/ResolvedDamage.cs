using Game.Shared.Data;
using Game.Shared.Data.AuraEffectDefinitions;
using Game.Shared.Networking;
using Game.Shared.Runtime.Actors;
using System;
using System.Collections.Generic;

namespace Game.Shared.Runtime.Spellcasting
{
    /// <summary>Identifies the delivery path of a resolved damage effect.</summary>
    public enum DamageDelivery
    {
        Direct,
        Periodic,
        ImmediateAura
    }

    /// <summary>Captures one absorption component's committed consumption.</summary>
    public readonly struct AbsorptionConsumption
    {
        /// <summary>Gets the consumed aura instance ID.</summary>
        public int AuraInstanceID { get; }
        /// <summary>Gets the authored aura definition ID.</summary>
        public string AuraDefinitionID { get; }
        /// <summary>Gets the authored absorption component GUID.</summary>
        public string ComponentGUID { get; }
        /// <summary>Gets the original aura source actor ID.</summary>
        public Guid SourceID { get; }
        /// <summary>Gets the damage consumed from this pool.</summary>
        public float AbsorbedDamage { get; }
        /// <summary>Gets the pool capacity immediately after this consumption.</summary>
        public float RemainingCapacity { get; }

        /// <summary>Captures the pool's committed result before retirement callbacks.</summary>
        public AbsorptionConsumption(
            int auraInstanceID, string auraDefinitionID, string componentGUID,
            Guid sourceID, float absorbedDamage, float remainingCapacity)
        {
            AuraInstanceID = auraInstanceID;
            AuraDefinitionID = auraDefinitionID;
            ComponentGUID = componentGUID;
            SourceID = sourceID;
            AbsorbedDamage = absorbedDamage;
            RemainingCapacity = remainingCapacity;
        }
    }

    /// <summary>Contains the aggregate absorption and ordered per-pool snapshots for one hit.</summary>
    public readonly struct AbsorptionResolution
    {
        private readonly IReadOnlyList<AbsorptionConsumption> _consumptions;

        /// <summary>Gets the total absorbed amount, not the remaining damage.</summary>
        public float TotalAbsorbed { get; }
        /// <summary>Gets the immutable snapshots in actual consumption order.</summary>
        public IReadOnlyList<AbsorptionConsumption> Consumptions =>
            _consumptions ?? Array.Empty<AbsorptionConsumption>();

        /// <summary>Captures the total and the completed read-only consumption list.</summary>
        public AbsorptionResolution(
            float totalAbsorbed, IReadOnlyList<AbsorptionConsumption> consumptions)
        {
            TotalAbsorbed = totalAbsorbed;
            _consumptions = consumptions;
        }
    }

    /// <summary>Contains server-side facts for one completed damage resolution.</summary>
    public readonly struct ResolvedDamage
    {
        /// <summary>Gets the source actor reference, which may be absent or subsequently retired.</summary>
        public Actor Source { get; }
        /// <summary>Gets the source identity captured for the effect.</summary>
        public Guid SourceID { get; }
        /// <summary>Gets the target actor reference, which may subsequently retire.</summary>
        public Actor Target { get; }
        /// <summary>Gets the target identity captured before callbacks.</summary>
        public Guid TargetID { get; }
        /// <summary>Gets the delivery path.</summary>
        public DamageDelivery Delivery { get; }
        /// <summary>Gets whether the conditional critical roll succeeded, independently of avoidance.</summary>
        public bool IsCritical { get; }
        /// <summary>Gets the selected active defence.</summary>
        public ActiveDefenceType ActiveDefence { get; }
        /// <summary>Gets the existing single-result combat-log projection.</summary>
        public CombatLogResultType ResultType { get; }
        /// <summary>Gets whether the attack landed, including a fully prevented hit.</summary>
        public bool IsLanded => ResultType is CombatLogResultType.Hit
            or CombatLogResultType.CriticalHit or CombatLogResultType.Blocked
            or CombatLogResultType.Absorbed;
        /// <summary>Gets the existing hit category.</summary>
        public SpellHitType HitType { get; }
        /// <summary>Gets the effect's borrowed read-only damage school metadata.</summary>
        public IReadOnlyList<DamageSchoolDefinition> DamageSchools { get; }
        /// <summary>Gets sampled raw damage after any critical magnitude, before Resistance.</summary>
        public float RawDamage { get; }
        /// <summary>Gets damage remaining after Resistance and existing magnitude rounding.</summary>
        public float DamageAfterResistance { get; }
        /// <summary>Gets the actual flat damage prevented by Block.</summary>
        public float BlockPrevented { get; }
        /// <summary>Gets the amount entering absorption resolution.</summary>
        public float PreAbsorbDamage => DamageAfterResistance - BlockPrevented;
        /// <summary>Gets total absorption and its ordered provenance.</summary>
        public AbsorptionResolution Absorption { get; }
        /// <summary>Gets the Health amount actually lost in the committed mutation.</summary>
        public float AppliedHealthDamage { get; }
        /// <summary>Gets the actual committed Injury added by this hit before outward callbacks.</summary>
        public float InjuryAdded { get; }
        /// <summary>Gets damage beyond the Health available at commitment.</summary>
        public float Overkill { get; }
        /// <summary>Gets whether this mutation caused the alive-to-dead transition.</summary>
        public bool IsLethal { get; }

        /// <summary>Captures one completed result before outward callbacks.</summary>
        internal ResolvedDamage(
            Actor source, Guid sourceID, Actor target,
            DamageDelivery delivery, bool isCritical, ActiveDefenceType activeDefence,
            CombatLogResultType resultType, SpellHitType hitType,
            IReadOnlyList<DamageSchoolDefinition> damageSchools,
            float rawDamage, float damageAfterResistance, float blockPrevented,
            AbsorptionResolution absorption, float appliedHealthDamage, float overkill,
            bool isLethal, float injuryAdded = 0f)
        {
            Source = source;
            SourceID = sourceID;
            Target = target;
            TargetID = target.ID;
            Delivery = delivery;
            IsCritical = isCritical;
            ActiveDefence = activeDefence;
            ResultType = resultType;
            HitType = hitType;
            DamageSchools = damageSchools;
            RawDamage = rawDamage;
            DamageAfterResistance = damageAfterResistance;
            BlockPrevented = blockPrevented;
            Absorption = absorption;
            AppliedHealthDamage = appliedHealthDamage;
            Overkill = overkill;
            IsLethal = isLethal;
            InjuryAdded = injuryAdded;
        }
    }
}
