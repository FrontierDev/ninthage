using Debug = Game.Shared.Utility.FormattedDebug;
using Game.Shared.Utility;
using Game.Shared.Runtime.Spellcasting;
using Game.Shared.Networking;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Serialization;

using Game.Shared.Runtime.Actors;
namespace Game.Shared.Data.ClassBehaviours
{
    // SorcererClassBehaviour.cs — one asset handles all sorcerer passives
    /// <summary>Implements the Sorcerer class passive behaviour.</summary>
    [CreateAssetMenu(menuName = "NinthAge/Class Behaviours/Sorcerer")]
    public class SorcererClassBehaviour : ClassBehaviour
    {
        private const float UNSTABLE_THRESHOLD = 0.4f;
        private const float CRITICAL_THRESHOLD = 0.8f;
        private const float UNSTABLE_DAMAGE_PER_TICK = 1f;
        private const float CRITICAL_DAMAGE_PER_TICK = 5f;
        private const float DECAY_DELAY = 6f;      // seconds after last instability cast before decay begins
        private const float DECAY_PER_SECOND = 3f;   // instability lost per second whilst decaying

        [SerializeField, FormerlySerializedAs("instabilityDamageSchool")] private DamageSchoolDefinition _instabilityDamageSchool;

        // Per-actor timestamp of the last instability-generating spell cast.
        // ScriptableObject is shared, so we key by actor instance.
        private readonly Dictionary<Actor, float> _lastInstabilityTime = new();

        private struct RiftData
        {
            /// <summary>Gets or sets the rift's placement context.</summary>
            public ActorSpatialContext SpatialContext;
            /// <summary>Gets or sets the rift's authoritative absolute world position.</summary>
            public WorldPosition Position;
            /// <summary>Gets or sets the rift radius.</summary>
            public float Radius;
            /// <summary>Gets or sets the rift visual effect identifier.</summary>
            public int VFXID;
        }
        private readonly Dictionary<Actor, RiftData> _activeRifts = new();

        [SerializeField, FormerlySerializedAs("resourcePrefab")] private GameObject _resourcePrefab;
        /// <summary>Gets the Sorcerer resource prefab.</summary>
        public override GameObject ResourcePrefab => _resourcePrefab;

        /// <summary>Activates Sorcerer event handlers and tickers.</summary>
        public override void OnActivate(PlayerActor actor)
        {
            actor.GetComponent<ActorEvents>().onServerSpellCastComplete += OnServerSpellCastComplete;

            // Start a permanent 1s monitor ticker that handles instability decay.
            _lastInstabilityTime[actor] = float.MaxValue; // no cast yet — decay is immediately eligible but instability is 0 so no-ops
            ActorEndpoint.onServerAddTicker?.Invoke(actor, 1f, float.MaxValue, "sorcerer_instability_decay",
                OnInstabilityDecayTick, null);
        }

        /// <summary>Deactivates Sorcerer event handlers and tickers.</summary>
        public override void OnDeactivate(PlayerActor actor)
        {
            actor.GetComponent<ActorEvents>().onServerSpellCastComplete -= OnServerSpellCastComplete;

            _lastInstabilityTime.Remove(actor);
            _activeRifts.Remove(actor);

            // Remove any active instability and rift tickers.
            ActorEndpoint.onServerRemoveTickerByTag?.Invoke(actor, "sorcerer_instability_decay");
            ActorEndpoint.onServerRemoveTickerByTag?.Invoke(actor, "sorcerer_unstable");
            ActorEndpoint.onServerRemoveTickerByTag?.Invoke(actor, "sorcerer_critical");
            ActorEndpoint.onServerRemoveTickerByTag?.Invoke(actor, "sorcerer_rift");
        }

        private void OnServerSpellCastComplete(SpellContext ctx)
        {
            // Generate instability if the spell has the "instability" tag. 
            if (ctx.Spell.BaseDefinition.Tags.Any(tag => tag == "instability"))
            {
                GenerateInstability(ctx.Caster, 10f);
            }

            // If the spell has the "rift" tag, pulse an existing rift if present 
            // (placing a new one is handled by a separate spell effect that calls PlaceRift).
            if (ctx.Spell.BaseDefinition.Tags.Any(tag => tag == "pulse_rift"))
            {
                if (_activeRifts.TryGetValue(ctx.Caster, out var rift))
                    PulseRift(ctx.Caster, rift);
            }
        }

        /// <summary>
        /// Registers a Rift.
        /// </summary>
        /// <param name="caster"></param>
        /// <param name="spatialContext">The placement world, map and instance context.</param>
        /// <param name="position">The authoritative absolute placement position.</param>
        /// <param name="duration"></param>
        /// <param name="radius"></param>
        /// <param name="vfxID"></param>
        public void RegisterRift(
            Actor caster,
            ActorSpatialContext spatialContext,
            WorldPosition position,
            float duration,
            float radius,
            int vfxID)
        {
            if (caster == null)
                throw new ArgumentNullException(nameof(caster));
            if (!spatialContext.IsValid)
                throw new ArgumentException("A valid Rift placement context is required.", nameof(spatialContext));
            if (!position.IsFinite)
                throw new ArgumentException("A finite Rift placement position is required.", nameof(position));
            if (float.IsNaN(duration) || float.IsInfinity(duration) || duration < 0f)
                throw new ArgumentOutOfRangeException(nameof(duration), duration, "Rift duration must be finite and nonnegative.");
            if (float.IsNaN(radius) || float.IsInfinity(radius) || radius < 0f)
                throw new ArgumentOutOfRangeException(nameof(radius), radius, "Rift radius must be finite and nonnegative.");

            _activeRifts[caster] = new RiftData
            {
                SpatialContext = spatialContext,
                Position = position,
                Radius = radius,
                VFXID = vfxID
            };

            // Replace any existing rift ticker.
            ActorEndpoint.onServerRemoveTickerByTag?.Invoke(caster, "sorcerer_rift");
            ActorEndpoint.onServerAddTicker?.Invoke(caster, duration, duration, "sorcerer_rift",
                null, a => _activeRifts.Remove(a));
        }

        /// <summary>
        /// Applies rift damage to all valid targets within the active rift area.
        /// </summary>
        /// <param name="caster"></param>
        /// <param name="rift"></param>
        private void PulseRift(Actor caster, RiftData rift)
        {
            var query = ActorEndpoint.onServerQueryActorsInRange
                ?? throw new InvalidOperationException(
                    "Rift pulse requires the authoritative server spatial query bridge.");

            List<Actor> targets = query(
                rift.SpatialContext,
                rift.Position,
                rift.Radius);

            foreach (Actor target in targets)
            {
                if (target == null)
                    throw new InvalidOperationException("The Rift spatial query returned a null actor.");

                if (ReferenceEquals(target, caster) || target.isDead)
                    continue;

                ApplyRiftPulseDamage(caster, target);
            }

            caster.GetComponent<ActorVFXController>()?.PublishTriggerEffect(rift.VFXID);
        }


        /// <summary>
        /// Applies rift damage to a target actor.
        /// </summary>
        /// <param name="source"></param>
        /// <param name="target"></param>
        private static void ApplyRiftPulseDamage(Actor source, Actor target)
        {
            ActorEndpoint.onServerHostileCombatActivity?.Invoke(source, target);
            var resources = target.GetComponent<ActorResourceContainer>();
            if (!resources.TryGetResource("health", out var health))
                return;

            const float damage = 10f;
            float previousCurrent = health.CurrentValue;
            ResourceInstance committed = resources.AddCurrentValue("health", -damage);
            float committedDamage = previousCurrent - committed.CurrentValue;
            if (committedDamage > 0f)
                ActorEndpoint.onServerHostileDamageCommitted?.Invoke(source, target);

            if (target is NPCActor && !target.isDead)
                ActorEndpoint.onServerNPCDamaged?.Invoke(target);
        }

        /// <summary>
        /// Generates instability for the caster, applying appropriate tickers for 
        /// damage over time and state changes.
        /// </summary>
        /// <param name="actor"></param>
        /// <param name="amount"></param>
        private void GenerateInstability(Actor actor, float amount)
        {
            Debug.Log($"Generating {amount} instability for {actor.name}");

            _lastInstabilityTime[actor] = Time.time;

            var resources = actor.GetComponent<ActorResourceContainer>();
            ResourceInstance previous = resources.GetResource("instability");
            ResourceInstance committed = resources.AddCurrentValue("instability", amount);

            float oldPercent = previous.EffectiveMaximum > 0f
                ? previous.CurrentValue / previous.EffectiveMaximum : 0f;
            float newPercent = committed.EffectiveMaximum > 0f
                ? committed.CurrentValue / committed.EffectiveMaximum : 0f;

            UpdateInstabilityState(actor, oldPercent, newPercent);
        }

        /// <summary>
        /// Updates the actor's state based on their current instability percentage, 
        /// adding or removing tickers as necessary.
        /// </summary>
        /// <param name="actor"></param>
        /// <param name="oldPercent"></param>
        /// <param name="newPercent"></param>
        private void UpdateInstabilityState(Actor actor, float oldPercent, float newPercent)
        {
            bool wasCritical = oldPercent >= CRITICAL_THRESHOLD;
            bool wasUnstable = oldPercent >= UNSTABLE_THRESHOLD && !wasCritical;
            bool nowCritical = newPercent >= CRITICAL_THRESHOLD;
            bool nowUnstable = newPercent >= UNSTABLE_THRESHOLD && !nowCritical;

            // Remove states that no longer apply.
            if (wasCritical && !nowCritical)
                ActorEndpoint.onServerRemoveTickerByTag?.Invoke(actor, "sorcerer_critical");
            if (wasUnstable && !nowUnstable)
                ActorEndpoint.onServerRemoveTickerByTag?.Invoke(actor, "sorcerer_unstable");

            // Add states that are newly entered.
            if (nowCritical && !wasCritical)
                ActorEndpoint.onServerAddTicker?.Invoke(actor, 1f, float.MaxValue, "sorcerer_critical",
                    a => ApplyInstabilityDamage(a, CRITICAL_DAMAGE_PER_TICK), null);
            if (nowUnstable && !wasUnstable)
                ActorEndpoint.onServerAddTicker?.Invoke(actor, 1f, float.MaxValue, "sorcerer_unstable",
                    a => ApplyInstabilityDamage(a, UNSTABLE_DAMAGE_PER_TICK), null);
        }

        /// <summary>
        /// Handles instability decay.
        /// </summary>
        /// <param name="actor"></param>
        private void OnInstabilityDecayTick(Actor actor)
        {
            if (actor == null) return;
            if (!_lastInstabilityTime.TryGetValue(actor, out float lastTime)) return;
            if (Time.time - lastTime < DECAY_DELAY) return;

            var resources = actor.GetComponent<ActorResourceContainer>();
            ResourceInstance previous = resources.GetResource("instability");
            if (previous.CurrentValue <= 0f)
                return;

            float oldPercent = previous.CurrentValue / previous.EffectiveMaximum;
            ResourceInstance committed = resources.AddCurrentValue("instability", -DECAY_PER_SECOND);
            float newPercent = committed.EffectiveMaximum > 0f
                ? committed.CurrentValue / committed.EffectiveMaximum : 0f;

            UpdateInstabilityState(actor, oldPercent, newPercent);
        }

        /// <summary>
        /// Deals instability damage to the actor, called by tickers when in unstable/critical states.
        /// </summary>
        /// <param name="actor">The actor receiving instability damage.</param>
        /// <param name="damage">The amount of instability damage to apply.</param>
        private void ApplyInstabilityDamage(Actor actor, float damage)
        {
            if (actor == null) return;
            var resources = actor.GetComponent<ActorResourceContainer>();
            resources.AddCurrentValue("health", -damage);

            actor.PublishCombatLogToTarget(actor.Owner.Value, new CombatLogEntry
            {
                Source = actor,
                Target = actor,
                Amount = (int)damage,
                EntryType = CombatHistoryEntryType.Damage,
                ResultType = CombatLogResultType.Hit,
                HitType = SpellHitType.Ability,
                DamageTypes = _instabilityDamageSchool != null
                    ? new() { _instabilityDamageSchool }
                    : new()
            });
        }
    }
}
