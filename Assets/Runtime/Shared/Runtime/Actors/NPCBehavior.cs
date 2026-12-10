using Game.Shared.Data;
using Game.Shared.Data.Dialogue;
using PurrNet;
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;

namespace Game.Shared.Runtime.Actors
{
    /// <summary>Defines one NPC loot table and its number of rolls.</summary>
    [System.Serializable]
    public class NPCLootTableEntry
    {
        [SerializeField] private LootTableDefinition lootTable;
        /// <summary>Gets the loot table definition.</summary>
        public LootTableDefinition LootTable => lootTable;

        [SerializeField, Range(0f, 1f)] private int rolls = 1;
        /// <summary>Gets the number of rolls.</summary>
        public int Rolls => rolls;
    }

    /// <summary>Manages shared NPC combat, threat, dialogue, and loot state.</summary>
    public class NPCBehavior : NetworkBehaviour
    {
        private readonly Dictionary<PlayerActor, double> _threatTable = new();

        /// <summary>Gets accumulated damage threat by exact player actor lifetime.</summary>
        public IReadOnlyDictionary<PlayerActor, double> ThreatTable => _threatTable;

        [SerializeField] private int baseExperience = 100;
        /// <summary>Gets the experience awarded by this NPC.</summary>
        public int BaseExperience => baseExperience;

        [Tooltip("The range at which this NPC will become aggressive towards other units.")]
        [SerializeField] private float aggroRange = 0f;
        /// <summary>Gets the aggression range.</summary>
        public float AggroRange => aggroRange;

        [SerializeField] private float aggroDelay = 3f;
        /// <summary>Gets the aggression delay.</summary>
        public float AggroDelay => aggroDelay;

        [SerializeField] private FactionDefinition combatFaction;
        /// <summary>Gets the NPC's combat faction.</summary>
        public FactionDefinition CombatFaction => combatFaction;

        [SerializeField] private DialogueDefinition dialogue;
        /// <summary>Gets the NPC dialogue definition.</summary>
        public DialogueDefinition Dialogue => dialogue;

        [SerializeField] private List<NPCLootTableEntry> lootTable = new();
        /// <summary>Gets the configured loot entries.</summary>
        public IReadOnlyList<NPCLootTableEntry> LootTable => lootTable;

        /// <summary>Raised when the NPC dies.</summary>
        public Action onDeath;
        /// <summary>Raised for direct hits with rounded actual Health loss; does not record threat.</summary>
        public Action<Actor, int> onDamaged;

        private void Awake()
        {
            onDeath += OnDeath;
        }

        /// <summary>
        /// Handles the NPC's death, such as playing death animations and notifying clients.
        /// </summary>
        private void OnDeath()
        {
            GetComponent<NetworkAnimator>().SetTrigger("Death");

            if (!Game.Shared.Runtime.Runtime.IsServer())
                return;

            var agent = GetComponent<NavMeshAgent>();
            if (agent != null && agent.enabled)
                agent.isStopped = true;
        }

        /// <summary>Records actual Health loss as damage threat before any death or damage notification.</summary>
        internal void RecordDamageThreat(Actor source, float appliedDamage)
        {
            if (source is not PlayerActor playerSource || playerSource == null
                || playerSource.IsRetiredFromServer)
                return;

            _threatTable.TryGetValue(playerSource, out double previous);
            _threatTable[playerSource] = previous + appliedDamage;
        }

        /// <summary>Removes one player actor lifetime from this NPC's threat table.</summary>
        /// <param name="player">The exact player actor lifetime to remove.</param>
        /// <returns>Whether the player was present in the threat table.</returns>
        public bool RemoveThreatSource(PlayerActor player)
        {
            if (player == null)
                return false;

            return _threatTable.Remove(player);
        }

        /// <summary>Clears all entries from this NPC's threat table.</summary>
        public void ClearThreat()
        {
            _threatTable.Clear();
        }
    }
}
