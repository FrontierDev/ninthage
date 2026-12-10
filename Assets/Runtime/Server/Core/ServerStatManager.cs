using Actor = Game.Shared.Runtime.Actors.Actor;
using Debug = Game.Shared.Utility.FormattedDebug;
using Game.Shared;
using Game.Shared.Data;
using Game.Shared.Networking;
using Game.Shared.Persistence;
using Game.Shared.Runtime.Actors;
using Game.Shared.Utility;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Server.Core
{
    /// <summary>Maintains server-authoritative actor statistics.</summary>
    public sealed class ServerStatManager : MonoBehaviour
    {
        private static ServerStatManager _instance;
        /// <summary>Gets the active server stat manager.</summary>
        public static ServerStatManager Instance => _instance;
        private static bool _initialized;
        /// <summary>Gets whether the stat manager is initialized.</summary>
        public static bool IsInitialized => _initialized;

        private readonly Dictionary<Actor, Dictionary<string, float>> _currentEquipmentModifiers = new();

        private void Awake()
        {
            if (_instance != null)
            {
                Debug.Error("ServerStatManager is already initialized!");
                return;
            }
            _instance = this;

            // Subscribe to character service events for stat updates
            Game.Shared.Networking.CharacterEndpoint.onUpdateStatsRequest += OnUpdateStatsRequest;
            ActorEndpoint.onServerActorDespawned += UnregisterActor;

            _initialized = true;
        }

        private void OnDestroy()
        {
            Game.Shared.Networking.CharacterEndpoint.onUpdateStatsRequest -= OnUpdateStatsRequest;

            ActorEndpoint.onServerActorDespawned -= UnregisterActor;
            _currentEquipmentModifiers.Clear();
            _instance = null;
            _initialized = false;
        }

        private void OnUpdateStatsRequest(ActorStatContainer container)
        {
            RecalculateActor(container.GetComponent<Actor>());
        }

        internal void RecalculateActor(Actor actor)
        {
            var container = actor.GetComponent<ActorStatContainer>();
            Recalculate(container);
            ServerResourceManager.Instance.Recalculate(actor);
            SendSnapshot(actor);
        }

        /// <summary>Unregisters an actor from server stat updates.</summary>
        /// <param name="actor">The actor to unregister.</param>
        public void UnregisterActor(Actor actor)
        {
            _currentEquipmentModifiers.Remove(actor);
        }

        #region Initialization

        /// <summary>Initializes statistics for an NPC actor.</summary>
        /// <param name="actor">The NPC actor to initialize.</param>
        public void InitializeNPCStats(Actor actor)
        {
            var container = actor.GetComponent<ActorStatContainer>();
            if (container == null) return;

            var npcProfile = actor.GetComponent<NPCStatProfile>();
            if (npcProfile == null)
            {
                Debug.Warning($"NPCStatProfile not found on actor {actor.Name}. No stats initialized.");
                return;
            }

            var allDefs = ActorStatDefinitionLibrary.Instance.GetAllDefinitions();
            float proficiency = 5f * actor.GetLevel();
            for (int i = 0; i < allDefs.Count; i++)
            {
                var def = allDefs[i];
                float baseValue = def.DefinitionID is "melee_attack" or "ranged_attack" or "spell_attack" or "defence"
                    ? proficiency : def.BaseValue;
                container.SetStat(def.DefinitionID, new StatInstance(baseValue, 0, 0, 0, 0));
            }

            foreach (var entry in npcProfile.BaseStats)
            {
                if (entry?.definition != null && container.TryGetStat(entry.definition.DefinitionID, out var stat))
                    stat.SetBaseValue(entry.baseValue);
            }

            Recalculate(container);
        }

        /// <summary>
        /// Initializes player stats from authored definition baselines.
        /// </summary>
        /// <param name="actor"></param>
        public void InitializePlayerStats(Actor actor)
        {
            if (actor == null)
                throw new ArgumentNullException(nameof(actor));

            var container = actor.GetComponent<ActorStatContainer>();
            if (container == null)
                throw new InvalidOperationException($"Actor {actor.Name} has no ActorStatContainer.");

            var playerActor = actor as PlayerActor;
            if (playerActor == null || playerActor.CharacterData == null)
                throw new InvalidOperationException($"PlayerActor or CharacterData is null for actor {actor.Name}.");

            var data = playerActor.CharacterData;
            var race = RaceDefinitionLibrary.Instance.GetDefinition(data.RaceID);
            var playerClass = ClassDefinitionLibrary.Instance.GetDefinition(data.ClassID);

            if (race == null || playerClass == null)
                throw new InvalidOperationException(
                    $"Race or Class definition not found for player {actor.Name} "
                    + $"(Race: {data.RaceID}, Class: {data.ClassID}).");

            // Initialize all stats from library with their definition base values.
            var library = ActorStatDefinitionLibrary.Instance;
            var allDefs = library.GetAllDefinitions();
            for (int i = 0; i < allDefs.Count; i++)
            {
                var def = allDefs[i];
                float baseValue = def.BaseValue;
                container.SetStat(def.DefinitionID,
                    new StatInstance(baseValue, 0, 0, 0, 0));
            }

            Recalculate(container);
        }

        #endregion

        #region Recalculation

        /// <summary>Recalculates the effective statistics in a container.</summary>
        /// <param name="container">The stat container to recalculate.</param>
        public void Recalculate(ActorStatContainer container)
        {
            if (container.GetComponent<Actor>() is PlayerActor player)
                UpdatePlayerIntrinsicAttack(player, container);

            UpdateEquipmentModifiers(container);

            var allDefs = ActorStatDefinitionLibrary.Instance.GetAllDefinitions();
            for (int i = 0; i < allDefs.Count; i++)
            {
                if (!container.TryGetStat(allDefs[i].DefinitionID, out var stat))
                    continue;
                stat.RecalculateEffectiveMax();
            }

            FillAttributesToMax(container);
        }

        private void UpdatePlayerIntrinsicAttack(PlayerActor actor, ActorStatContainer container)
        {
            var equipment = actor.GetComponent<PlayerEquipment>();
            var experience = actor.GetComponent<PlayerExperience>();
            container.GetStat("melee_attack").SetBaseValue(2f * GetEquippedWeaponSkillLevel(equipment, experience, false));
            container.GetStat("ranged_attack").SetBaseValue(2f * GetEquippedWeaponSkillLevel(equipment, experience, true));
            container.GetStat("spell_attack").SetBaseValue(3f * actor.GetLevel());
        }

        private static int GetEquippedWeaponSkillLevel(PlayerEquipment equipment, PlayerExperience experience, bool ranged)
        {
            for (int i = 0; i < 2; i++)
            {
                var slot = i == 0 ? ItemSlot.MainHand : ItemSlot.OffHand;
                if (!equipment.TryGetItem(slot, out var item) || item?.BaseItem == null)
                    continue;

                var definition = item.BaseItem;
                if (definition.ItemType != ItemType.Weapon)
                    continue;

                var type = definition.WeaponType;
                bool matches = ranged
                    ? type is ItemWeaponType.Bow or ItemWeaponType.Crossbow or ItemWeaponType.Gun
                    : type is ItemWeaponType.Sword or ItemWeaponType.Axe or ItemWeaponType.Mace
                        or ItemWeaponType.Dagger or ItemWeaponType.Staff;
                if (!matches)
                    continue;

                foreach (var skill in experience.WeaponSkills)
                {
                    if (skill.WeaponType == type)
                        return skill.Level;
                }

                return 1;
            }

            return 0;
        }

        private void UpdateEquipmentModifiers(ActorStatContainer container)
        {
            var actor = container.GetComponent<Actor>();
            if (actor == null || actor is not PlayerActor) return;

            var equipment = actor.GetComponent<PlayerEquipment>();
            if (equipment == null) return;

            // Remove previous equipment modifiers
            if (_currentEquipmentModifiers.TryGetValue(actor, out var previous))
            {
                foreach (var kvp in previous)
                {
                    if (container.TryGetStat(kvp.Key, out var stat))
                        stat.SetFlatModifier(stat.FlatModifier - kvp.Value);
                }
            }

            // Calculate new equipment modifiers from all equipped items
            var newModifiers = new Dictionary<string, float>();
            foreach (var equippedItem in equipment.Equipment.Values)
            {
                if (equippedItem?.BaseItem?.Stats != null)
                {
                    foreach (var itemStat in equippedItem.BaseItem.Stats)
                    {
                        if (itemStat?.Stat != null)
                        {
                            if (!newModifiers.ContainsKey(itemStat.Stat.DefinitionID))
                                newModifiers[itemStat.Stat.DefinitionID] = 0f;
                            newModifiers[itemStat.Stat.DefinitionID] += itemStat.Value;
                        }
                    }
                }
            }

            // Apply new equipment modifiers
            foreach (var kvp in newModifiers)
            {
                if (container.TryGetStat(kvp.Key, out var stat))
                    stat.SetFlatModifier(stat.FlatModifier + kvp.Value);
            }

            // Cache for next update
            _currentEquipmentModifiers[actor] = newModifiers;
        }

        #endregion

        #region Modifiers

        /// <summary>Adds a flat and percentage modifier to an actor statistic.</summary>
        /// <param name="actor">The actor whose statistic changes.</param>
        /// <param name="statID">The statistic identifier.</param>
        /// <param name="flat">The flat modifier.</param>
        /// <param name="percent">The percentage modifier.</param>
        public void AddModifier(Actor actor, string statID, float flat, float percent)
        {
            var container = actor.GetComponent<ActorStatContainer>();
            if (container == null || !container.TryGetStat(statID, out var stat)) return;
            stat.SetFlatModifier(stat.FlatModifier + flat);
            stat.SetPercentModifier(stat.PercentModifier + percent);
            Recalculate(container);
            SendSnapshot(actor);
        }

        /// <summary>Removes a flat and percentage modifier from an actor statistic.</summary>
        /// <param name="actor">The actor whose statistic changes.</param>
        /// <param name="statID">The statistic identifier.</param>
        /// <param name="flat">The flat modifier.</param>
        /// <param name="percent">The percentage modifier.</param>
        public void RemoveModifier(Actor actor, string statID, float flat, float percent)
        {
            var container = actor.GetComponent<ActorStatContainer>();
            if (container == null || !container.TryGetStat(statID, out var stat)) return;
            stat.SetFlatModifier(stat.FlatModifier - flat);
            stat.SetPercentModifier(stat.PercentModifier - percent);
            Recalculate(container);
            SendSnapshot(actor);
        }

        /// <summary>Sets the current value of an actor statistic.</summary>
        /// <param name="actor">The actor whose statistic changes.</param>
        /// <param name="statID">The statistic identifier.</param>
        /// <param name="value">The new current value.</param>
        public void SetCurrent(Actor actor, string statID, float value)
        {
            var container = actor.GetComponent<ActorStatContainer>();
            if (container == null || !container.TryGetStat(statID, out var stat)) return;
            container.SetStat(statID, new StatInstance(
                stat.BaseValue, stat.FlatModifier, stat.PercentModifier,
                stat.EffectiveMaximum, value));
            SendSnapshot(actor, new[] { statID });
        }

        #endregion

        #region Helpers
        /// <summary>Sends the actor's current stat snapshot to its client.</summary>
        /// <param name="actor">The actor whose stats are sent.</param>
        public void SendSnapshot(Actor actor)
        {
            var container = actor.GetComponent<ActorStatContainer>();
            if (container == null) return;

            // Broadcast observer stats (health, mana, etc.) to all observers except owner.
            var observerSnapshot = container.BuildSnapshot(ActorStatReplicationMode.Observers);
            if (observerSnapshot.Stats.Length > 0)
                container.PublishObserverSnapshot(observerSnapshot);

            // Send owner + observer stats to the owner via TargetRpc.
            if (actor.IsPlayer && actor.Owner.HasValue)
            {
                var ownerSnapshot = container.BuildSnapshot(ActorStatReplicationMode.Owner);
                if (observerSnapshot.Stats.Length > 0)
                    container.PublishOwnerSnapshot(actor.Owner.Value, observerSnapshot);
                if (ownerSnapshot.Stats.Length > 0)
                    container.PublishOwnerSnapshot(actor.Owner.Value, ownerSnapshot);
            }
        }

        private void SendSnapshot(Actor actor, IReadOnlyList<string> changedStatIDs)
        {
            var container = actor.GetComponent<ActorStatContainer>();
            if (container == null) return;

            var observerSnapshot = container.BuildSnapshot(
                ActorStatReplicationMode.Observers,
                changedStatIDs);
            if (observerSnapshot.Stats.Length > 0)
                container.PublishObserverSnapshot(observerSnapshot);

            if (actor.IsPlayer && actor.Owner.HasValue)
            {
                if (observerSnapshot.Stats.Length > 0)
                    container.PublishOwnerSnapshot(actor.Owner.Value, observerSnapshot);

                var ownerSnapshot = container.BuildSnapshot(
                    ActorStatReplicationMode.Owner,
                    changedStatIDs);
                if (ownerSnapshot.Stats.Length > 0)
                    container.PublishOwnerSnapshot(actor.Owner.Value, ownerSnapshot);
            }
        }

        private void FillAttributesToMax(ActorStatContainer container)
        {
            var allDefs = ActorStatDefinitionLibrary.Instance.GetAllDefinitions();
            for (int i = 0; i < allDefs.Count; i++)
            {
                var def = allDefs[i];
                if (!container.TryGetStat(def.DefinitionID, out var stat)) continue;
                container.SetStat(def.DefinitionID, new StatInstance(
                    stat.BaseValue, stat.FlatModifier, stat.PercentModifier,
                    stat.EffectiveMaximum, stat.EffectiveMaximum));
            }
        }

        #endregion
    }
}
