using Game.Shared.Data;
using Game.Shared.Networking;
using Game.Shared.Persistence;
using PurrNet;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Serialization;

namespace Game.Shared.Runtime.Actors
{
    /// <summary>Manages a player's learned talents and specialisation points.</summary>
    public sealed class PlayerTalents : NetworkBehaviour
    {
        [SerializeField, FormerlySerializedAs("talents")] private Dictionary<TalentDefinition, int> _talents = new();
        /// <summary>Gets learned talents and their ranks.</summary>
        public IReadOnlyDictionary<TalentDefinition, int> Talents => _talents;

        // Talent points
        private Dictionary<ClassSpecialisation, int> _spentTalentPointsBySpecialisation = new();
        /// <summary>Gets the number of spent talent points.</summary>
        public int SpentTalentPoints => _spentTalentPointsBySpecialisation.Values.Sum();
        /// <summary>Gets the number of unspent talent points.</summary>
        public int GetUnspentTalentPoints() { return GetMaximumTalentPoints() - SpentTalentPoints; }

        private void Awake()
        {
            // Registration to events...
        }

        /// <summary>Gets the maximum talent points available from the actor's level.</summary>
        public int GetMaximumTalentPoints()
        {
            var level = GetComponent<Actor>().GetLevel();
            return Mathf.Clamp(level - 9, 0, int.MaxValue);
        }

        /// <summary>Gets points spent in a specialisation.</summary>
        public int GetSpentTalentPoints(ClassSpecialisation spec)
        {
            return _spentTalentPointsBySpecialisation.TryGetValue(spec, out var points) ? points : 0;
        }

        #region Talent Management
        /// <summary>Loads talents from persisted character data.</summary>
        public void LoadTalents(CharacterData data)
        {
            ClearTalentModifiers();
            _talents.Clear();
            _spentTalentPointsBySpecialisation.Clear();
            foreach (var entry in data.SavedTalents)
            {
                var def = TalentDefinitionLibrary.Instance.GetDefinition(entry.TalentID);
                if (def != null && !IsValidLearnedRank(def, entry.Rank))
                    Debug.LogWarning($"Ignoring invalid rank {entry.Rank} for talent '{entry.TalentID}' (maximum {def.MaxRank}).");
                if (IsValidLearnedRank(def, entry.Rank))
                {
                    _talents.Add(def, entry.Rank);
                    AddSpentPoints(def, entry.Rank);

                    foreach (var mod in def.Modifiers)
                        GetComponent<ActorSpellcaster>().AddModifier($"talent_{def.DefinitionID}", mod, entry.Rank);

                    if (def.TalentBehaviour != null)
                        def.TalentBehaviour.OnActivate(GetComponent<PlayerActor>());
                }
            }

            if (!Game.Shared.Runtime.Runtime.IsServer())
                CharacterEndpoint.onClientTalentsUpdated?.Invoke();
            else
                GetComponent<ActorSpellcaster>().RecalculateOverrides();
        }

        /// <summary>Adds or updates a talent rank.</summary>
        public void AddTalent(string talentID, int rank)
        {
            var def = TalentDefinitionLibrary.Instance.GetDefinition(talentID);
            if (!IsValidLearnedRank(def, rank)) return;
            if (_talents.TryGetValue(def, out int currentRank) && currentRank == rank) return;

            var rankDelta = rank - (_talents.ContainsKey(def) ? _talents[def] : 0);
            if (_talents.ContainsKey(def))
                _talents[def] = rank; // Update existing talent rank
            else
                _talents.Add(def, rank); // Add new talent

            if (def.AssociatedSpecialisations.Count > 0)
            {
                var spec = def.AssociatedSpecialisations[0];
                if (_spentTalentPointsBySpecialisation.ContainsKey(spec))
                    _spentTalentPointsBySpecialisation[spec] += rankDelta;
                else
                    _spentTalentPointsBySpecialisation.Add(spec, rankDelta);
            }

            foreach (var mod in def.Modifiers)
            {
                GetComponent<ActorSpellcaster>().AddModifier($"talent_{def.DefinitionID}", mod, rank);
            }

            if (def.TalentBehaviour != null)
                def.TalentBehaviour.OnActivate(GetComponent<PlayerActor>());
        }

        /// <summary>Removes a learned talent.</summary>
        public void RemoveTalent(string talentID)
        {
            var def = TalentDefinitionLibrary.Instance.GetDefinition(talentID);
            if (def == null) return;

            if (_talents.TryGetValue(def, out int oldRank))
            {
                _talents.Remove(def);
                if (def.AssociatedSpecialisations.Count > 0)
                {
                    var spec = def.AssociatedSpecialisations[0];
                    if (_spentTalentPointsBySpecialisation.ContainsKey(spec))
                        _spentTalentPointsBySpecialisation[spec] -= oldRank;
                }
                foreach (var mod in def.Modifiers)
                    GetComponent<ActorSpellcaster>().RemoveModifier($"talent_{def.DefinitionID}", mod);

                if (def.TalentBehaviour != null)
                    def.TalentBehaviour.OnDeactivate(GetComponent<PlayerActor>());
            }
        }

        private static bool IsValidLearnedRank(TalentDefinition definition, int rank) =>
            definition != null && rank >= 1 && rank <= definition.MaxRank;

        private void ClearTalentModifiers()
        {
            var spellcaster = GetComponent<ActorSpellcaster>();
            foreach (var talent in _talents)
            {
                var def = talent.Key;
                foreach (var mod in def.Modifiers)
                    spellcaster.RemoveModifier($"talent_{def.DefinitionID}", mod);
            }
        }

        private void AddSpentPoints(TalentDefinition def, int rank)
        {
            if (def.AssociatedSpecialisations.Count == 0)
                return;
            var spec = def.AssociatedSpecialisations[0];
            if (_spentTalentPointsBySpecialisation.TryGetValue(spec, out int points))
                _spentTalentPointsBySpecialisation[spec] = points + rank;
            else
                _spentTalentPointsBySpecialisation.Add(spec, rank);
        }

        /// <summary>Publishes the complete live talent state to its current owner.</summary>
        public void PublishOwnerBootstrap(PlayerID playerID)
        {
            if (!owner.HasValue || owner.Value != playerID)
                throw new System.InvalidOperationException("Talent bootstrap requires the current owner.");

            List<SavedTalentEntry> talents = new(_talents.Count);
            foreach (KeyValuePair<TalentDefinition, int> talent in _talents)
            {
                if (talent.Key == null || string.IsNullOrWhiteSpace(talent.Key.DefinitionID))
                    throw new System.InvalidOperationException("Live talent state contained an invalid definition.");

                talents.Add(new SavedTalentEntry
                {
                    TalentID = talent.Key.DefinitionID,
                    Rank = talent.Value
                });
            }

            Client_UpdateTalents(playerID, talents);
        }
        #endregion

        #region Talent RPCs
        [ServerRpc]
        /// <summary>Requests that the server add a talent rank.</summary>
        public void Server_RequestAddTalent(string talentID, int rank, RPCInfo rpcInfo = default)
        {
            // TODO: Validate first...
            AddTalent(talentID, rank);

            NetworkingPerformanceMetrics.RecordOwnerPrivateTargetPublication();
            PublishOwnerBootstrap(rpcInfo.sender);
        }

        [ServerRpc]
        /// <summary>Requests that the server remove or update a talent.</summary>
        public void Server_RequestRemoveTalent(string talentID, int rank, RPCInfo rpcInfo = default)
        {
            // TODO: Validate first...
            if (rank == 0) RemoveTalent(talentID);
            else if (rank > 0) AddTalent(talentID, rank);

            NetworkingPerformanceMetrics.RecordOwnerPrivateTargetPublication();
            PublishOwnerBootstrap(rpcInfo.sender);
        }

        [TargetRpc]
        /// <summary>Applies a talent update on a client.</summary>
        public void Client_UpdateTalents(PlayerID target, List<SavedTalentEntry> updatedTalents, RPCInfo rpcInfo = default)
        {
            if (Game.Shared.Runtime.Runtime.IsServer())
            {
                CharacterEndpoint.onClientTalentsUpdated?.Invoke();
                return;
            }

            ClearTalentModifiers();
            _talents.Clear();
            _spentTalentPointsBySpecialisation.Clear();
            foreach (var entry in updatedTalents)
            {
                var def = TalentDefinitionLibrary.Instance.GetDefinition(entry.TalentID);
                if (def != null && !IsValidLearnedRank(def, entry.Rank))
                    Debug.LogWarning($"Ignoring invalid rank {entry.Rank} for talent '{entry.TalentID}' (maximum {def.MaxRank}).");
                if (IsValidLearnedRank(def, entry.Rank))
                {
                    _talents.Add(def, entry.Rank);
                    AddSpentPoints(def, entry.Rank);

                    foreach (var mod in def.Modifiers)
                        GetComponent<ActorSpellcaster>().AddModifier($"talent_{def.DefinitionID}", mod, entry.Rank);
                }
            }

            CharacterEndpoint.onClientTalentsUpdated?.Invoke();
        }
        #endregion
    }
}
