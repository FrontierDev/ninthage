using Debug = Game.Shared.Utility.FormattedDebug;
using Game.Shared.Data;
using Game.Shared.Data.AuraEffectDefinitions;
using Game.Shared.Networking;
using Game.Shared.Runtime.Spellcasting;
using Game.Shared.Runtime.Spellcasting.SpellModifiers;
using Game.Shared.Utility;
using PurrNet;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using UnityEngine.Serialization;

namespace Game.Shared.Runtime.Actors
{
    /// <summary>Contains a spell definition and its runtime modifier state.</summary>
    public sealed class SpellOverride
    {
        /// <summary>Gets the base spell definition.</summary>
        public SpellDefinition BaseDefinition;

        /// <summary>Gets or sets the effective spell range.</summary>
        public float Range;
        /// <summary>Gets or sets the effective cooldown.</summary>
        public float Cooldown;
        /// <summary>Gets or sets the effective cast time.</summary>
        public float CastTime;
        /// <summary>Gets or sets the effective tick count.</summary>
        public float TotalTicks;
        /// <summary>Gets or sets whether this transient request carries a ground target.</summary>
        public bool HasWorldPositionTarget;
        /// <summary>Gets or sets the transient absolute ground target position for the current request.</summary>
        public WorldPosition WorldPositionTarget;

        /// <summary>Gets the cloned runtime components.</summary>
        public List<SpellComponent> Components = new();

        /// <summary>Initializes a runtime override from a base definition.</summary>
        public SpellOverride(SpellDefinition baseDefinition)
        {
            BaseDefinition = baseDefinition;
            Range = baseDefinition.BaseRange;
            Cooldown = baseDefinition.BaseCooldown;
            CastTime = baseDefinition.BaseCastTime;
            TotalTicks = baseDefinition.BaseTotalTicks;

            // Create initial components from the base definition.
            Components.Clear();
            foreach (var compDef in baseDefinition.BaseComponents)
            {
                var comp = new SpellComponent
                {
                    CastPhase = compDef.CastPhase,
                    TargetDefinition = compDef.TargetDefinition?.Clone(), // Clone the target definition to allow for modifications by modifiers without affecting the base definition.
                    EffectDefinition = compDef.EffectDefinition?.Clone()
                };
                Components.Add(comp);
            }
        }
    }

    [RequireComponent(typeof(Actor))]
    /// <summary>Manages an actor's known spells and effective spell modifiers.</summary>
    public sealed class ActorSpellcaster : NetworkBehaviour
    {
        /// <summary>
        /// The base spell IDs known by the actor.
        /// </summary>
        [SerializeField, FormerlySerializedAs("knownSpellIDs")] private List<string> _knownSpellIDs = new();
        /// <summary>Gets the spell identifiers known by the actor.</summary>
        public IReadOnlyList<string> KnownSpellIDs => _knownSpellIDs;

        [SerializeField, FormerlySerializedAs("spells")] private Dictionary<string, SpellOverride> _spells = new();
        /// <summary>Gets the actor's runtime spell overrides.</summary>
        public IReadOnlyDictionary<string, SpellOverride> Spells => _spells;

        private readonly Dictionary<string, List<ISpellModifier>> _modifiersBySource = new();
        /// <summary>Gets all modifiers currently applied to the actor.</summary>
        public IReadOnlyList<ISpellModifier> SpellModifiers => _modifiersBySource.Values.SelectMany(l => l).ToList();

        private bool _isCasting;
        /// <summary>Gets whether the actor is currently casting.</summary>
        public bool IsCasting => _isCasting;

        private void Awake()
        {
            // Update spell overrides whenever equipment, talents or stats change.
            CharacterEndpoint.onClientEquipmentUpdated += RecalculateOverrides;
            CharacterEndpoint.onClientTalentsUpdated += RecalculateOverrides;
        }

        #region Spell Management
        /// <summary>Adds a spell to the actor's known spells.</summary>
        public void LearnSpell(string spellID)
        {
            var spellDef = SpellDefinitionLibrary.Instance.GetDefinition(spellID);
            if (spellDef == null)
            {
                Debug.Warning($"Attempted to learn unknown spell ID '{spellID}'.");
                return;
            }

            if (!_knownSpellIDs.Contains(spellID))
                _knownSpellIDs.Add(spellID);

            if (!_spells.ContainsKey(spellID))
            {
                RegisterSpellOverride(spellID, spellDef);
                RecalculateOverrides();
            }
        }

        /// <summary>Loads known spells and their default runtime modifiers.</summary>
        public void LoadKnownSpells(List<string> spellIDs)
        {
            _knownSpellIDs.AddRange(spellIDs);
            foreach (var id in spellIDs)
            {
                var spellDef = SpellDefinitionLibrary.Instance.GetDefinition(id);
                if (spellDef == null)
                {
                    Debug.Warning($"Attempted to load unknown spell ID '{id}'.");
                    continue;
                }

                RegisterSpellOverride(id, spellDef);
            }

            // Load modifiers.
            AddModifier("WeaponSwingTimerCooldown", new WeaponSwingTimerCooldown());
        }

        /// <summary>Publishes the live known-spell and base-modifier state to its current owner.</summary>
        public void PublishOwnerBootstrap(PlayerID playerID)
        {
            if (!owner.HasValue || owner.Value != playerID)
                throw new System.InvalidOperationException("Known-spell bootstrap requires the current owner.");

            Client_ReplaceKnownSpells(playerID, new List<string>(_knownSpellIDs));
        }

        [TargetRpc]
        public void Client_ReplaceKnownSpells(
            PlayerID target,
            List<string> spellIDs,
            RPCInfo rpcInfo = default)
        {
            if (Game.Shared.Runtime.Runtime.IsServer())
                return;
            _knownSpellIDs.Clear();
            _spells.Clear();
            _modifiersBySource.Clear();
            foreach (string spellID in spellIDs)
            {
                SpellDefinition spellDefinition = SpellDefinitionLibrary.Instance.GetDefinition(spellID);
                if (spellDefinition == null)
                    continue;

                _knownSpellIDs.Add(spellID);
                RegisterSpellOverride(spellID, spellDefinition);
            }

            AddModifier("WeaponSwingTimerCooldown", new WeaponSwingTimerCooldown());
            foreach (var aura in GetComponent<Actor>().GetActiveAuras())
            {
                if (aura.Definition == null || aura.Duration <= 0f)
                    continue;

                float hastePercentagePerStack = AuraEffect_Haste.GetTotalPercentagePerStack(aura.Definition);
                if (hastePercentagePerStack > 0f)
                    SetAuraHaste(aura.InstancedID, hastePercentagePerStack, aura.Stacks);
            }
        }

        private void RegisterSpellOverride(string spellID, SpellDefinition spellDef)
        {
            // Create the initial override.
            _spells.Add(spellID, new SpellOverride(spellDef));
        }
        #endregion

        #region Spell Modifiers
        /// <summary>Sets an aura instance's Haste contribution.</summary>
        public void SetAuraHaste(int instanceID, float percentagePerStack, int stacks)
        {
            if (instanceID < 0) throw new System.ArgumentOutOfRangeException(nameof(instanceID));
            if (stacks <= 0) throw new System.ArgumentOutOfRangeException(nameof(stacks));
            float total = percentagePerStack * stacks;
            if (float.IsNaN(percentagePerStack) || float.IsInfinity(percentagePerStack) || percentagePerStack < 0f
                || float.IsNaN(total) || float.IsInfinity(total) || total < 0f)
                throw new System.ArgumentOutOfRangeException(nameof(percentagePerStack));
            string source = $"aura_{instanceID}";
            if (total == 0f)
            {
                RemoveAuraHaste(instanceID);
                return;
            }
            if (_modifiersBySource.TryGetValue(source, out var modifiers))
            {
                var existing = modifiers.OfType<HasteScaling>().FirstOrDefault();
                if (existing != null && existing.HastePercentage == total)
                    return;
            }
            AddModifier(source, new HasteScaling(source, percentagePerStack), stacks);
        }

        /// <summary>Removes an aura instance's Haste contribution.</summary>
        public void RemoveAuraHaste(int instanceID)
        {
            if (instanceID < 0) throw new System.ArgumentOutOfRangeException(nameof(instanceID));
            string source = $"aura_{instanceID}";
            if (_modifiersBySource.TryGetValue(source, out var modifiers))
            {
                var existing = modifiers.OfType<HasteScaling>().FirstOrDefault();
                if (existing != null)
                    RemoveModifier(source, existing);
            }
        }

        /// <summary>Adds or replaces a spell modifier from a source.</summary>
        public void AddModifier(string source, ISpellModifier modifier, int rank = 1)
        {
            if (string.IsNullOrEmpty(source) || modifier == null) return;

            // Clone incoming modifier so we don't mutate shared assets
            var clone = CloneModifier(modifier, source);

            if (clone is IScalableModifier scalable)
                scalable.Scale(rank);

            if (!_modifiersBySource.TryGetValue(source, out var list))
            {
                list = new();
                _modifiersBySource[source] = list;
            }

            // If a modifier of the same concrete type already exists for this source, replace it.
            var existing = list.FirstOrDefault(m => m.GetType() == clone.GetType());
            if (existing != null)
            {
                var idx = list.IndexOf(existing);
                list[idx] = clone;
            }
            else
            {
                list.Add(clone);
            }

            RecalculateOverrides();
        }

        /// <summary>Removes a spell modifier from a source.</summary>
        public void RemoveModifier(string source, ISpellModifier modifier)
        {
            if (string.IsNullOrEmpty(source) || modifier == null) return;

            if (!_modifiersBySource.TryGetValue(source, out var list)) return;

            // Remove by concrete type so callers can pass asset instances
            list.RemoveAll(m => m.GetType() == modifier.GetType());
            if (list.Count == 0)
                _modifiersBySource.Remove(source);

            RecalculateOverrides();
        }

        private static ISpellModifier CloneModifier(ISpellModifier modifier, string source)
        {
            if (modifier == null) return null;
            try
            {
                var json = JsonUtility.ToJson(modifier);
                var clone = (ISpellModifier)JsonUtility.FromJson(json, modifier.GetType());
                // Try to set internal backing field/property named 'source' so modifier.Source reflects origin
                try
                {
                    var t = clone.GetType();
                    var field = t.GetField("_source", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                        ?? t.GetField("source", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                    if (field != null && field.FieldType == typeof(string)) field.SetValue(clone, source);
                    else
                    {
                        var prop = t.GetProperty("Source");
                        if (prop != null && prop.CanWrite && prop.PropertyType == typeof(string)) prop.SetValue(clone, source);
                    }
                }
                catch { }

                return clone;
            }
            catch
            {
                // Fallback: if JsonUtility fails, try shallow copy via Activator (may lose field values)
                try { return (ISpellModifier)System.Activator.CreateInstance(modifier.GetType()); } catch { return modifier; }
            }
        }
        /// <summary>Rebuilds effective spell overrides from base definitions and modifiers.</summary>
        public void RecalculateOverrides()
        {
            var actor = GetComponent<Actor>();
            var modifiers = new List<ISpellModifier>();
            HasteScaling combinedHaste = null;
            foreach (var sourceModifiers in _modifiersBySource.Values)
            {
                foreach (var modifier in sourceModifiers)
                {
                    if (modifier is HasteScaling haste)
                    {
                        combinedHaste ??= new HasteScaling("CombinedHaste", 0f);
                        combinedHaste.Combine(haste);
                    }
                    else
                        modifiers.Add(modifier);
                }
            }
            if (combinedHaste != null)
                modifiers.Add(combinedHaste);
            var sorted = modifiers.OrderBy(m => m.Priority).ToList();

            foreach (var spell in _spells.Values)
            {
                // Reset to base
                spell.Range = spell.BaseDefinition.BaseRange;
                spell.Cooldown = spell.BaseDefinition.BaseCooldown;
                spell.CastTime = spell.BaseDefinition.BaseCastTime;
                spell.TotalTicks = spell.BaseDefinition.BaseTotalTicks;

                spell.Components.Clear();
                foreach (var compDef in spell.BaseDefinition.BaseComponents)
                {
                    var comp = new SpellComponent
                    {
                        CastPhase = compDef.CastPhase,
                        TargetDefinition = compDef.TargetDefinition?.Clone(),
                        EffectDefinition = compDef.EffectDefinition?.Clone()
                    };
                    spell.Components.Add(comp);
                }

                // Apply modifiers
                foreach (var mod in sorted)
                {
                    if (mod.AppliesTo(spell))
                        mod.Apply(spell, actor);

                }
            }
        }
        #endregion

        #region Spell Casting
        [ServerRpc(requireOwnership: true)]
        public void Server_RequestSpellCast(string spellID, RPCInfo rpcInfo = default)
        {
            ActorEndpoint.RecordRpcHandlerInvocation(NetworkingPerformanceMetrics.RPC_ACTOR_SERVER_SPELL_CAST_HANDLER_INVOCATION_COUNT);
            if (!CanCastSpell(spellID, out var spellDef)) return;

            Debug.Log($"Actor {name} is casting spell '{spellID}'");
            ActorEndpoint.onServerSpellCastStarted?.Invoke(GetComponent<Actor>(), spellDef);
        }

        [ServerRpc(requireOwnership: true)]
        public void Server_RequestGroundSpellCast(string spellID, WorldPosition groundPosition, RPCInfo rpcInfo = default)
        {
            ActorEndpoint.RecordRpcHandlerInvocation(NetworkingPerformanceMetrics.RPC_ACTOR_SERVER_SPELL_CAST_HANDLER_INVOCATION_COUNT);
            if (!CanCastSpell(spellID, out var spellDef)) return;

            if (!groundPosition.IsFinite)
            {
                Debug.Warning($"Actor {name} attempted to cast ground spell '{spellID}' with a non-finite world position.");
                return;
            }

            Debug.Log($"Actor {name} is casting ground spell '{spellID}' at {groundPosition}");
            spellDef.HasWorldPositionTarget = true;
            spellDef.WorldPositionTarget = groundPosition;
            try
            {
                ActorEndpoint.onServerSpellCastStarted?.Invoke(GetComponent<Actor>(), spellDef);
            }
            finally
            {
                spellDef.HasWorldPositionTarget = false;
                spellDef.WorldPositionTarget = default;
            }
        }

        /// <summary>
        /// Server-authoritative spell cast for NPCs and server-driven systems (no ownership required).
        /// </summary>
        public void ServerOnly_RequestSpellCast(string spellID)
        {
            if (!CanCastSpell(spellID, out var spellDef)) return;

            Debug.Log($"Actor {name} is casting spell '{spellID}'");
            ActorEndpoint.onServerSpellCastStarted?.Invoke(GetComponent<Actor>(), spellDef);
        }

        [ServerRpc(requireOwnership: true)]
        public void Server_CancelSpellCast(RPCInfo rpcInfo = default)
        {
            ActorEndpoint.RecordRpcHandlerInvocation(NetworkingPerformanceMetrics.RPC_ACTOR_SERVER_SPELL_CAST_HANDLER_INVOCATION_COUNT);
            var actor = GetComponent<Actor>();
            ActorEndpoint.onServerRequestSpellCastCancel?.Invoke(actor);
        }

        [ServerOnly]
        private bool CanCastSpell(string spellID, out SpellOverride spell)
        {
            spell = null;

            // ❓ Does the caster know this spell?
            if (!_knownSpellIDs.Contains(spellID))
            {
                Debug.Warning($"Actor {name} attempted to cast a spell that they do not know '{spellID}'.");
                return false;
            }

            // ❓ Is the spell in the override cache?
            if (!_spells.TryGetValue(spellID, out var spellOverride))
            {
                Debug.Warning($"Spell '{spellID}' is known but not in override cache for actor {name}.");
                return false;
            }

            // Get the base definition for validation checks
            var spellDef = spellOverride.BaseDefinition;
            if (spellDef == null)
            {
                Debug.Warning($"Spell '{spellID}' has no BaseDefinition for actor {name}.");
                return false;
            }

            // Check the spell definition to see if any of its components require a target,
            // and if so, ensure we have one.
            if (spellDef.BaseComponents.Any(c => c.TargetDefinition.RequiresTarget))
            {
                // ❓ Target check
                if (GetComponent<Actor>().Target == null)
                {
                    Debug.Warning($"Actor {name} attempted to cast '{spellID}' which requires a target, but no target was selected.");
                    return false;
                }

                // Authoritative world-space range is validated by ServerSpellCastManager,
                // which owns access to canonical server positions.
            }

            spell = spellOverride;
            return true;
        }

        /// <summary>
        /// This is called on clients to trigger the visual/audio effects of a spell cast. 
        /// It is invoked by the server on all clients when a spell cast starts, and can be used to update UI elements, play animations, spawn particle effects, etc. The finalCastTime parameter indicates when the spell will actually go off, allowing clients to synchronize their effects with the server's timing. Note that this is purely for client-side visuals and does not contain any game logic or validation - all game logic should be handled on the server in Server_RequestSpellCast and related methods.
        /// </summary>
        /// <param name="spellID"></param>
        /// <param name="finalCastTime"></param>
        /// <param name="rpcInfo"></param>
        [ObserversRpc]
        public void Observers_StartSpellCast(string spellID, float finalCastTime, RPCInfo rpcInfo = default)
        {
            ActorEndpoint.RecordRpcHandlerInvocation(NetworkingPerformanceMetrics.RPC_ACTOR_CLIENT_SPELL_CAST_HANDLER_INVOCATION_COUNT);
            ApplySpellCastStartOnClient(spellID, finalCastTime);
        }

        /// <summary>Publishes the current cast presentation privately to a newly added observer.</summary>
        /// <exception cref="InvalidOperationException">Thrown when called outside the server.</exception>
        public void PublishActiveCastBootstrap(
            PlayerID playerID,
            string spellID,
            float remainingCastTime)
        {
            if (!NetworkManager.isServerStatic)
                throw new InvalidOperationException("Only the server may publish active cast bootstraps.");

            NetworkingPerformanceMetrics.RecordCombatCriticalTargetPublication();
            Client_BootstrapSpellCast(playerID, spellID, remainingCastTime);
        }

        [TargetRpc]
        public void Client_BootstrapSpellCast(
            PlayerID playerID,
            string spellID,
            float remainingCastTime,
            RPCInfo info = default)
        {
            ActorEndpoint.RecordRpcHandlerInvocation(NetworkingPerformanceMetrics.RPC_ACTOR_CLIENT_SPELL_CAST_HANDLER_INVOCATION_COUNT);
            ApplySpellCastStartOnClient(spellID, remainingCastTime);
        }

        private void ApplySpellCastStartOnClient(string spellID, float finalCastTime)
        {
            _isCasting = true;
            ActorEndpoint.onSpellCastStarted?.Invoke(GetComponent<Actor>(), spellID, finalCastTime);
        }



        [ObserversRpc]
        public void Observers_TickSpellCast(string spellID)
        {
            ActorEndpoint.RecordRpcHandlerInvocation(NetworkingPerformanceMetrics.RPC_ACTOR_CLIENT_SPELL_CAST_HANDLER_INVOCATION_COUNT);
            // TO DO...
        }

        [ObserversRpc]
        public void Observers_InterruptSpellCast(string spellID)
        {
            ActorEndpoint.RecordRpcHandlerInvocation(NetworkingPerformanceMetrics.RPC_ACTOR_CLIENT_SPELL_CAST_HANDLER_INVOCATION_COUNT);
            _isCasting = false;
            ActorEndpoint.onSpellCastInterrupted?.Invoke(GetComponent<Actor>());
        }

        [ObserversRpc]
        public void Observers_FinishSpellCast(string spellID)
        {
            ActorEndpoint.RecordRpcHandlerInvocation(NetworkingPerformanceMetrics.RPC_ACTOR_CLIENT_SPELL_CAST_HANDLER_INVOCATION_COUNT);
            _isCasting = false;
            ActorEndpoint.onSpellCastCompleted?.Invoke(GetComponent<Actor>());
        }

        [ObserversRpc]
        public void Observers_ReceiveCombatLog(Actor target, int damageAmount, List<DamageSchoolDefinition> damageTypes)
        {
            ActorEndpoint.RecordRpcHandlerInvocation(NetworkingPerformanceMetrics.RPC_ACTOR_CLIENT_COMBAT_LOG_HANDLER_INVOCATION_COUNT);
            // This method is called on the caster's client to show a damage popup when a spell hits a target. 
            // The damage amount and types are passed in so that the client can display the appropriate visuals (e.g. different colors or icons for different damage types). 
            // The actual implementation of the popup is up to the client - this could involve instantiating a prefab, updating a UI element, etc.
        }

        [TargetRpc]
        public void Client_StartGlobalCooldown(PlayerID playerID, float duration, RPCInfo info = default)
        {
            ActorEndpoint.RecordRpcHandlerInvocation(NetworkingPerformanceMetrics.RPC_ACTOR_CLIENT_COOLDOWN_HANDLER_INVOCATION_COUNT);
            ActorEndpoint.onStartGlobalCooldown?.Invoke();
        }

        [TargetRpc]
        public void Client_StartSpellCooldown(PlayerID playerID, string spellID, float duration, RPCInfo info = default)
        {
            ActorEndpoint.RecordRpcHandlerInvocation(NetworkingPerformanceMetrics.RPC_ACTOR_CLIENT_COOLDOWN_HANDLER_INVOCATION_COUNT);
            ActorEndpoint.onStartCooldown?.Invoke(spellID, duration);
        }
        #endregion
    }
}
