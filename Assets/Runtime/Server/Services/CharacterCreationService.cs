using Debug = Game.Shared.Utility.FormattedDebug;
using Game.Server.Core;
using Game.Server.Networking;
using Game.Server.Networking.Master;
using Game.Server.Persistence;
using Game.Shared.Data;
using Game.Shared.Persistence;
using Game.Shared.Runtime.Actors;
using Game.Shared.Utility;
using PurrNet;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace Game.Server.Services
{
    /// <summary>Validates and persists character creation requests on the server.</summary>
    public sealed class CharacterCreationService
    {
        /// <summary>Executes one Master-backed character creation request.</summary>
        internal IEnumerator Execute(PlayerID playerID, NewCharacterData characterData)
        {
            if (!ServerConnectionManager.Instance.IsAcceptingCharacterControlPlane)
            {
                NotifyFailure(playerID, "character creation temporarily unavailable");
                yield break;
            }

            if (!ServerConnectionManager.Instance.TryGetAccountContext(playerID, out ConnectedAccountContext accountContext))
            {
                NotifyFailure(playerID, "account session unavailable");
                yield break;
            }

            RaceDefinition raceDefinition = RaceDefinitionLibrary.Instance.GetDefinition(characterData.RaceID);
            ClassDefinition classDefinition = ClassDefinitionLibrary.Instance.GetDefinition(characterData.ClassID);
            if (raceDefinition == null || !raceDefinition.IsPlayable)
            {
                NotifyFailure(playerID, "invalid race");
                yield break;
            }
            if (classDefinition == null)
            {
                NotifyFailure(playerID, "invalid class");
                yield break;
            }
            if (!raceDefinition.AllowsClass(classDefinition))
            {
                NotifyFailure(playerID, "invalid race/class combination");
                yield break;
            }
            List<CharacterCreationPersistenceCommand.InitialAbility> abilities = new();
            if (classDefinition.ClassSpellList == null)
            {
                Debug.Error($"Class '{classDefinition.DefinitionID}' has no valid class spell list.");
                NotifyFailure(playerID, "invalid class configuration");
                yield break;
            }

            SpellDefinitionLibrary spellLibrary = classDefinition.ClassSpellList.Count == 0
                ? null
                : SpellDefinitionLibrary.Instance;
            HashSet<string> abilityDefinitionIDs = new(StringComparer.Ordinal);
            foreach (ClassSpell classSpell in classDefinition.ClassSpellList)
            {
                string abilityDefinitionID = classSpell.spell == null
                    ? null
                    : classSpell.spell.DefinitionID;
                if (classSpell.spell == null
                    || string.IsNullOrWhiteSpace(abilityDefinitionID)
                    || spellLibrary == null
                    || spellLibrary.GetDefinition(abilityDefinitionID) == null
                    || !abilityDefinitionIDs.Add(abilityDefinitionID))
                {
                    Debug.Error(
                        $"Class '{classDefinition.DefinitionID}' has invalid initial spell '{abilityDefinitionID ?? "<null>"}'.");
                    NotifyFailure(playerID, "invalid class configuration");
                    yield break;
                }

                abilities.Add(new CharacterCreationPersistenceCommand.InitialAbility(abilityDefinitionID, 1));
            }
            abilities.Sort((left, right) =>
                string.CompareOrdinal(left.AbilityDefinitionID, right.AbilityDefinitionID));

            List<CharacterCreationPersistenceCommand.InitialWeaponSkill> weaponSkills = new();
            if (classDefinition.WeaponTypes == null)
            {
                Debug.Error($"Class '{classDefinition.DefinitionID}' has no valid weapon type list.");
                NotifyFailure(playerID, "invalid class configuration");
                yield break;
            }

            HashSet<int> weaponTypeValues = new();
            foreach (ItemWeaponType weaponType in classDefinition.WeaponTypes)
            {
                int weaponTypeValue = (int)weaponType;
                if (!Enum.IsDefined(typeof(ItemWeaponType), weaponTypeValue)
                    || weaponTypeValue < 0
                    || !weaponTypeValues.Add(weaponTypeValue))
                {
                    Debug.Error(
                        $"Class '{classDefinition.DefinitionID}' has invalid initial weapon type '{weaponTypeValue}'.");
                    NotifyFailure(playerID, "invalid class configuration");
                    yield break;
                }

                weaponSkills.Add(new CharacterCreationPersistenceCommand.InitialWeaponSkill(
                    weaponTypeValue,
                    1,
                    0));
            }
            weaponSkills.Sort((left, right) => left.WeaponType.CompareTo(right.WeaponType));

            if (string.IsNullOrWhiteSpace(characterData.FirstName)
                || string.IsNullOrWhiteSpace(characterData.LastName))
            {
                NotifyFailure(playerID, "invalid character name");
                yield break;
            }

            if (raceDefinition.DefaultPVPFaction == null
                || string.IsNullOrWhiteSpace(raceDefinition.DefaultPVPFaction.DefinitionID))
            {
                Debug.Error($"Race '{characterData.RaceID}' has no valid default PvP faction.");
                NotifyFailure(playerID, "invalid race configuration");
                yield break;
            }

            if (ServerWorldManager.Instance == null
                || !ServerWorldManager.Instance.CurrentRuntimeContext.IsValid)
            {
                Debug.Error($"Cannot create a character for player {playerID} without a valid public world context.");
                NotifyFailure(playerID, "invalid starting location configuration");
                yield break;
            }

            ActorSpatialContext worldContext = ServerWorldManager.Instance.CurrentRuntimeContext;
            if (accountContext.HomeWorldID != worldContext.WorldID)
            {
                Debug.Error(
                    $"Cannot create a character for account {accountContext.AccountID} because its home WorldID "
                    + $"{accountContext.HomeWorldID} does not match current WorldID {worldContext.WorldID}.");
                NotifyFailure(playerID, "invalid starting location configuration");
                yield break;
            }

            if (!CharacterStartingLocationResolver.TryResolve(
                raceDefinition,
                worldContext,
                out WorldPosition startingPosition,
                out Quaternion startingFacing,
                out string startingLocationFailure))
            {
                Debug.Error(
                    $"Cannot create a character for player {playerID}: {startingLocationFailure}.");
                NotifyFailure(playerID, "invalid starting location configuration");
                yield break;
            }

            List<CharacterCreationPersistenceCommand.InitialReputation> reputations = new();
            if (raceDefinition.StartingReputations != null)
            {
                foreach (PlayerStartingReputation startingReputation in raceDefinition.StartingReputations)
                {
                    if (startingReputation == null
                        || startingReputation.Faction == null
                        || string.IsNullOrWhiteSpace(startingReputation.Faction.DefinitionID))
                    {
                        Debug.Error($"Race '{characterData.RaceID}' has an invalid starting reputation entry.");
                        NotifyFailure(playerID, "invalid race configuration");
                        yield break;
                    }

                    reputations.Add(new CharacterCreationPersistenceCommand.InitialReputation(
                        startingReputation.Faction.DefinitionID,
                        startingReputation.Reputation));
                }
            }

            WorldLocationDefinition startingLocation =
                WorldLocationDefinitionLibrary.Instance.GetDefinition(raceDefinition.StartingLocationID);
            string safeReturnLocationID = startingLocation != null
                && (startingLocation.Purposes & WorldLocationPurpose.SafeReturn) != 0
                ? startingLocation.DefinitionID
                : null;
            float startingHealth = 0f;
            foreach (ClassResourceCurve curve in classDefinition.ResourceCurves)
            {
                if (curve.Resource != null
                    && curve.Resource.DefinitionID == "health"
                    && curve.Capacities != null
                    && curve.Capacities.Count > 0)
                {
                    startingHealth = curve.Capacities[0];
                    break;
                }
            }

            if (!(startingHealth > 0f))
            {
                Debug.Error($"Class '{classDefinition.DefinitionID}' has no positive level 1 health in its resource curves.");
                NotifyFailure(playerID, "invalid class configuration");
                yield break;
            }

            CharacterCreationPersistenceCommand command;
            try
            {
                command = new CharacterCreationPersistenceCommand(
                    characterData.FirstName,
                    characterData.LastName,
                    characterData.RaceID,
                    characterData.ClassID,
                    raceDefinition.DefaultPVPFaction.DefinitionID,
                    new CharacterCreationPersistenceCommand.InitialWorldState(
                        startingLocation.MapID,
                        null,
                        startingPosition.x,
                        startingPosition.y,
                        startingPosition.z,
                        startingFacing.x,
                        startingFacing.y,
                        startingFacing.z,
                        startingFacing.w,
                        safeReturnLocationID),
                    new[]
                    {
                        new CharacterCreationPersistenceCommand.InitialResource("injury", 0f),
                        new CharacterCreationPersistenceCommand.InitialResource("health", startingHealth)
                    },
                    abilities.ToArray(),
                    weaponSkills.ToArray(),
                    reputations.ToArray(),
                    Array.Empty<CharacterCreationPersistenceCommand.InitialItem>());
            }
            catch (Exception exception)
            {
                Debug.Error($"Could not construct character creation command for player {playerID}: {exception.Message}");
                NotifyFailure(playerID, "invalid character request");
                yield break;
            }

            WorldPersistenceCoordinator coordinator;
            try
            {
                coordinator = ServerInitialization.PersistenceCoordinator;
            }
            catch (Exception exception)
            {
                Debug.Error($"Could not access persistence coordinator for character creation by player {playerID}: {exception.Message}");
                NotifyFailure(playerID, "character creation temporarily unavailable");
                yield break;
            }

            if (coordinator == null)
            {
                NotifyFailure(playerID, "character creation temporarily unavailable");
                yield break;
            }

            Task<MasterSessionProtocol.CharacterMutationResponse> creationTask;
            try
            {
                creationTask = coordinator.CreateCharacterAsync(
                    accountContext.GameplaySessionID,
                    command,
                    CancellationToken.None);
            }
            catch (Exception exception)
            {
                Debug.Error($"Could not start character creation for player {playerID}: {exception.Message}");
                NotifyFailure(playerID, "character creation temporarily unavailable");
                yield break;
            }

            while (!creationTask.IsCompleted)
                yield return null;

            MasterSessionProtocol.CharacterMutationResponse sessionMutationResponse;
            try
            {
                sessionMutationResponse = creationTask.GetAwaiter().GetResult();
            }
            catch (Exception exception)
            {
                Debug.Error($"Character creation failed for player {playerID}: {exception.Message}");
                NotifyFailureIfCurrentSession(
                    playerID,
                    accountContext,
                    "character creation temporarily unavailable");
                yield break;
            }

            if (sessionMutationResponse == null
                || sessionMutationResponse.SessionResult != MasterSessionProtocol.GameplaySessionResult.Accepted
                || sessionMutationResponse.PersistenceResponse == null)
            {
                Debug.Error(
                    $"Character creation for player {playerID} returned session result "
                    + $"{sessionMutationResponse?.SessionResult} and persistence result "
                    + $"{sessionMutationResponse?.PersistenceResponse?.Result}.");
                NotifyFailureIfCurrentSession(
                    playerID,
                    accountContext,
                    "character creation temporarily unavailable");
                yield break;
            }

            MasterPersistenceProtocol.CharacterMutationResponse response = sessionMutationResponse.PersistenceResponse;
            switch (response.Result)
            {
                case MasterPersistenceProtocol.PersistenceResult.Accepted:
                    break;
                case MasterPersistenceProtocol.PersistenceResult.InvalidRequest:
                    NotifyFailureIfCurrentSession(playerID, accountContext, "invalid character request");
                    yield break;
                case MasterPersistenceProtocol.PersistenceResult.CharacterLimitReached:
                    NotifyFailureIfCurrentSession(playerID, accountContext, "active character limit reached");
                    yield break;
                case MasterPersistenceProtocol.PersistenceResult.NameConflict:
                    NotifyFailureIfCurrentSession(playerID, accountContext, "full name already in use");
                    yield break;
                case MasterPersistenceProtocol.PersistenceResult.AccountNotFound:
                    NotifyFailureIfCurrentSession(playerID, accountContext, "account unavailable");
                    yield break;
                case MasterPersistenceProtocol.PersistenceResult.PersistenceUnavailable:
                    NotifyFailureIfCurrentSession(
                        playerID,
                        accountContext,
                        "character creation temporarily unavailable");
                    yield break;
                default:
                    Debug.Error($"Character creation for player {playerID} returned unhandled result {response.Result}.");
                    NotifyFailureIfCurrentSession(playerID, accountContext, "character creation failed");
                    yield break;
            }

            string displayName = $"{characterData.FirstName} {characterData.LastName}";
            string successMessage = $"Character '{displayName}' created successfully.";
            string characterGUID = response.CharacterID.HasValue && response.CharacterID.Value != Guid.Empty
                ? response.CharacterID.Value.ToString("D")
                : null;
            if (characterGUID == null)
            {
                Debug.Error(
                    $"Character creation for player {playerID} was accepted, but the created character GUID is unavailable.");
                NotifyAcceptedResult(playerID, accountContext, successMessage, null, null);
                yield break;
            }

            Task<MasterSessionProtocol.CharacterRosterResponse> rosterTask;
            try
            {
                rosterTask = coordinator.GetCharacterRosterAsync(
                    accountContext.GameplaySessionID,
                    accountContext.AccountID,
                    CancellationToken.None);
            }
            catch (Exception exception)
            {
                Debug.Error($"Could not refresh the character roster for player {playerID}: {exception.Message}");
                NotifyAcceptedResult(playerID, accountContext, successMessage, characterGUID, null);
                yield break;
            }

            if (rosterTask == null)
            {
                Debug.Error($"Could not refresh the character roster for player {playerID}: no task was returned.");
                NotifyAcceptedResult(playerID, accountContext, successMessage, characterGUID, null);
                yield break;
            }

            while (!rosterTask.IsCompleted)
                yield return null;

            MasterSessionProtocol.CharacterRosterResponse sessionRosterResponse;
            try
            {
                sessionRosterResponse = rosterTask.GetAwaiter().GetResult();
            }
            catch (Exception exception)
            {
                Debug.Error($"Character roster refresh failed for player {playerID}: {exception.Message}");
                NotifyAcceptedResult(playerID, accountContext, successMessage, characterGUID, null);
                yield break;
            }

            if (sessionRosterResponse == null
                || sessionRosterResponse.SessionResult != MasterSessionProtocol.GameplaySessionResult.Accepted
                || sessionRosterResponse.PersistenceResponse == null
                || sessionRosterResponse.PersistenceResponse.Result
                    != MasterPersistenceProtocol.PersistenceResult.Accepted)
            {
                Debug.Error(
                    $"Character roster refresh for player {playerID} returned session result "
                    + $"{sessionRosterResponse?.SessionResult} and persistence result "
                    + $"{sessionRosterResponse?.PersistenceResponse?.Result}; creation remains successful.");
                NotifyAcceptedResult(playerID, accountContext, successMessage, characterGUID, null);
                yield break;
            }

            List<CharacterData> roster;
            try
            {
                roster = CharacterPersistenceProjection.ToActiveRoster(sessionRosterResponse.PersistenceResponse);
            }
            catch (Exception exception)
            {
                Debug.Error($"Character roster projection failed for player {playerID}: {exception.Message}");
                NotifyAcceptedResult(playerID, accountContext, successMessage, characterGUID, null);
                yield break;
            }

            if (roster == null)
            {
                Debug.Error($"Character roster projection returned no roster for player {playerID}.");
                NotifyAcceptedResult(playerID, accountContext, successMessage, characterGUID, null);
                yield break;
            }

            int matchingCharacterCount = 0;
            foreach (CharacterData character in roster)
            {
                if (character != null &&
                    string.Equals(character.GUID, characterGUID, StringComparison.Ordinal))
                {
                    matchingCharacterCount++;
                }
            }

            if (matchingCharacterCount != 1)
            {
                Debug.Error(
                    $"Character creation for player {playerID} was accepted, but the refreshed roster does not "
                    + $"contain exactly one row with created GUID '{characterGUID}'.");
                NotifyAcceptedResult(playerID, accountContext, successMessage, characterGUID, null);
                yield break;
            }

            NotifyAcceptedResult(playerID, accountContext, successMessage, characterGUID, roster);
        }

        private static void NotifyAcceptedResult(
            PlayerID playerID,
            ConnectedAccountContext accountContext,
            string message,
            string characterGUID,
            List<CharacterData> refreshedRoster)
        {
            if (!IsCurrentCreationSession(playerID, accountContext))
            {
                Debug.Warning(
                    $"Player {playerID} disconnected or changed gameplay session before the accepted character "
                    + "creation result could be sent.");
                return;
            }

            Game.Shared.Networking.AccountEndpoint.Client_NotifyCharacterCreationResult(
                playerID,
                true,
                message,
                characterGUID,
                refreshedRoster);
        }

        private static bool IsCurrentCreationSession(
            PlayerID playerID,
            ConnectedAccountContext accountContext)
        {
            ServerConnectionManager connectionManager = ServerConnectionManager.Instance;
            return connectionManager.IsPlayerConnected(playerID)
                && connectionManager.TryGetAccountContext(
                    playerID,
                    out ConnectedAccountContext currentAccountContext)
                && currentAccountContext.GameplaySessionID == accountContext.GameplaySessionID;
        }

        private static void NotifyFailureIfCurrentSession(
            PlayerID playerID,
            ConnectedAccountContext accountContext,
            string message)
        {
            if (!IsCurrentCreationSession(playerID, accountContext))
            {
                Debug.Warning(
                    $"Player {playerID} disconnected or changed gameplay session before the character creation "
                    + "failure could be sent.");
                return;
            }

            NotifyFailure(playerID, message);
        }

        private static void NotifyFailure(PlayerID playerID, string message)
        {
            Game.Shared.Networking.AccountEndpoint.Client_NotifyCharacterCreationResult(
                playerID,
                false,
                message,
                null,
                null);
        }
    }
}
