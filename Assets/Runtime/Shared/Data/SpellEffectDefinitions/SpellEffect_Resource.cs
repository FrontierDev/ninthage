using Game.Shared.Networking;
using Game.Shared.Runtime.Spellcasting;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Scripting.APIUpdating;
using UnityEngine.Serialization;

using Game.Shared.Runtime.Actors;
namespace Game.Shared.Data.SpellEffectDefinitions
{
    [System.Serializable]
    [MovedFrom(true, "Game.Shared.Data", "Game.Shared")]
    /// <summary>Changes an actor resource by a configured amount.</summary>
    public class SpellEffect_Resource : SpellEffectDefinition
    {
        /// <summary>Gets or sets the resource definition.</summary>
        public ResourceDefinition TypedResource;
        /// <summary>Gets or sets the amount to restore or consume.</summary>
        public float Amount; // Positive to restore, negative to consume

        [SerializeField, FormerlySerializedAs("casterEvents")] private List<SpellActorEvent> _casterEvents = new();
        /// <summary>Gets the caster events raised by this effect.</summary>
        public override List<SpellActorEvent> CasterEvents => _casterEvents;

        [SerializeField, FormerlySerializedAs("targetEvents")] private List<SpellActorEvent> _targetEvents = new();
        /// <summary>Gets the target events raised by this effect.</summary>
        public override List<SpellActorEvent> TargetEvents => _targetEvents;

        /// <summary>Creates a copy of this effect.</summary>
        public override SpellEffectDefinition Clone()
        {
            var clone = (SpellEffect_Resource)MemberwiseClone();
            clone.TypedResource = TypedResource;
            clone.Amount = this.Amount;
            clone._casterEvents = new(this._casterEvents);
            clone._targetEvents = new(this._targetEvents);
            return clone;
        }

        /// <summary>Executes the resource change; positive Health restoration uses ordinary healing.</summary>
        public override void Execute(SpellContext ctx, Actor target)
        {
            var resources = target.GetComponent<ActorResourceContainer>();
            string resourceID = TypedResource.DefinitionID;

            if (resourceID == "health" && Amount > 0f)
            {
                Actor source = ctx.Caster;
                float injuryHealingRating = 0f;
                if (source != null && !source.IsRetiredFromServer
                    && source.TryGetComponent<ActorStatContainer>(out var casterStats)
                    && casterStats.TryGetStat("injury_healing", out var stat))
                    injuryHealingRating = Mathf.Max(0f, stat.CurrentValue);

                resources.TryApplyHealthHealing(Amount, injuryHealingRating, out _);
                return;
            }

            if (!resources.TryGetResource(resourceID, out _))
            {
                Debug.LogError($"Attempted to change non-existent resource '{resourceID}' on '{target.Name}'.");
                return;
            }

            resources.AddCurrentValue(resourceID, Amount);
        }
    }
}
