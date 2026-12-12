using Game.Shared.Data;
using Game.Shared.Networking;
using Game.Shared.Persistence;
using Game.Shared.Runtime;
using Guid = System.Guid;
using PurrNet;
using UnityEngine;

namespace Game.Shared.Runtime.Actors
{
    /// <summary>Represents a player-controlled actor and its persisted character state.</summary>
    [RequireComponent(typeof(NetworkIdentity))]
    public class PlayerActor : Actor, IInteractable
    {
        /// <summary>Gets whether this actor is a player.</summary>
        public override bool IsPlayer => true;

        private CharacterData _characterData;
        private ClassDefinition _serverClassDefinition;
        /// <summary>Gets the loaded character data.</summary>
        public CharacterData CharacterData => _characterData;

        [SerializeField] public readonly SyncVar<int> level = new();
        [SerializeField] public readonly SyncVar<string> classID = new();
        [SerializeField] public readonly SyncVar<string> raceID = new();
        [SerializeField] public readonly SyncVar<string> characterName = new();
        [SerializeField] public readonly SyncVar<string> PVPFactionID = new();
        [SerializeField] private readonly SyncVar<string> _title = new();

        /// <summary>Gets the character title replicated to this actor's observers.</summary>
        public string Title => _title.value ?? string.Empty;

        // This is done on the SERVER.
        public void SetCharacterData(CharacterData data)
        {
            if (Game.Shared.Runtime.Runtime.IsServer())
            {
                var classDefinition = ClassDefinitionLibrary.Instance.GetDefinition(data.ClassID);
                if (classDefinition == null)
                    throw new System.InvalidOperationException($"Class definition '{data.ClassID}' not found for actor '{Name}'.");
                _serverClassDefinition = classDefinition;
            }
            _characterData = data;

            // Push to SyncVars so observers get current values
            if (Game.Shared.Runtime.Runtime.IsServer())
            {
                level.value = data.Level;
                classID.value = data.ClassID;
                raceID.value = data.RaceID;
                characterName.value = data.Name;
                _title.value = data.Title ?? string.Empty;
            PVPFactionID.value = data.PVPFactionID;

                GetComponent<ActorSpellcaster>().LoadKnownSpells(data.KnownSpellIDs);
                GetComponent<PlayerInventory>().LoadInventory(data);
                GetComponent<PlayerEquipment>().LoadEquipment(data);
                GetComponent<PlayerExperience>().LoadExperience(data);
                GetComponent<PlayerTalents>().LoadTalents(data);
                GetComponent<PlayerReputation>().LoadReputations(data);
                GetComponent<PlayerQuests>().LoadQuests(data);
            }
        }

        /// <summary>Gets critical conversion efficiency for an authoritative admitted player.</summary>
        public float GetCriticalConversionEfficiency()
        {
            if (_serverClassDefinition == null)
                throw new System.InvalidOperationException($"Actor '{Name}' has no admitted class definition.");
            return _serverClassDefinition.CriticalConversionEfficiency;
        }

        /// <summary>Gets equipped weapon damage for a slot.</summary>
        public override float GetWeaponDamage(ItemSlot slot)
        {
            if (GetComponent<PlayerEquipment>().TryGetItem(slot, out var item))
            {
                var itemDef = item.BaseItem;
                if (itemDef != null)
                {
                    return (itemDef.DamagePerSecond * itemDef.SwingTimer);
                }
            }

            return 0;
        }

        /// <summary>Gets the equipped weapon swing timer for a slot.</summary>
        public override float GetWeaponSwingTimer(ItemSlot slot)
        {
            if (GetComponent<PlayerEquipment>().TryGetItem(slot, out var item))
            {
                var itemDef = item.BaseItem;
                if (itemDef != null)
                {
                    return itemDef.SwingTimer;
                }
            }

            return 1.6f;
        }

        /// <summary>Gets the player's character name.</summary>
        public override string GetName()
        {
            return characterName.value;
        }

        /// <summary>Gets the player's current level.</summary>
        public override int GetLevel()
        {
            return level.value;
        }

        /// <summary>Gets the creature classification of a player character.</summary>
        public override CreatureType GetCreatureType() => CreatureType.Humanoid;

        /// <summary>Gets the player's combat faction.</summary>
        public override FactionDefinition GetCombatFaction()
        {
            return GetComponent<PlayerReputation>().PVPFaction;
        }
    }
}
