using CharacterData = Game.Shared.Persistence.CharacterData;
using Debug = Game.Shared.Utility.FormattedDebug;
using PurrNet;
using System;
using System.Collections.Generic;

namespace Game.Shared.Networking
{
    /// <summary>
    /// Handles player account-related RPCs, including character-list publication and
    /// client requests for character account-management actions.
    /// </summary>
    public static class AccountEndpoint
    {
        // Client callbacks.
        /// <summary>Raised when the client receives its character list.</summary>
        public static Action<List<CharacterData>> onCharacterListReceived;
        /// <summary>Raised when the client is instructed to enter the world.</summary>
        public static Action<CharacterData, string> onEnteringWorld;
        /// <summary>Raised after the client has entered the world.</summary>
        public static Action onEnteredWorld;
        /// <summary>Raised when the client is preparing to reclaim a live character actor.</summary>
        public static Action<CharacterData> onPreparingCharacterReclaim;
        /// <summary>Raised with persistence acceptance, canonical created GUID (or null), and refreshed-roster readiness.</summary>
        public static Action<bool, string, bool> onCharacterCreationResult;

        // Server callbacks
        /// <summary>Raised when the server receives a character creation request.</summary>
        public static Action<PlayerID, Game.Shared.Persistence.NewCharacterData> onCharacterCreationRequest;
        /// <summary>Raised when the server receives an enter-world request.</summary>
        public static Action<PlayerID, string> onEnterWorldRequest;
        /// <summary>Raised when the server receives a request to leave the current character world.</summary>
        public static Action<PlayerID> onLeaveWorldRequest;

        [TargetRpc]
        /// <summary>Sends the character list to a client.</summary>
        public static void Client_UpdateCharacterList(PlayerID target, List<CharacterData> characterList, RPCInfo rpcInfo = default)
        {
            NetworkingPerformanceMetrics.RecordRpcHandlerInvocation(
                NetworkingPerformanceMetrics.RPC_ACCOUNT_CLIENT_UPDATE_CHARACTER_LIST_HANDLER_INVOCATION_COUNT);
            Debug.Log($"Received character list with {characterList.Count} characters.");
            onCharacterListReceived?.Invoke(characterList);
        }

        [ServerRpc]
        /// <summary>Requests character creation on the server.</summary>
        public static void Server_TryCreateCharacter(Game.Shared.Persistence.NewCharacterData newCharacterData, RPCInfo rpcInfo = default)
        {
            NetworkingPerformanceMetrics.RecordRpcHandlerInvocation(
                NetworkingPerformanceMetrics.RPC_ACCOUNT_SERVER_TRY_CREATE_CHARACTER_HANDLER_INVOCATION_COUNT);
            Debug.Log($"Received request to create character '{newCharacterData.FirstName} {newCharacterData.LastName}' from player {rpcInfo.sender}.");
            onCharacterCreationRequest?.Invoke(rpcInfo.sender, newCharacterData);
        }

        [TargetRpc]
        /// <summary>Notifies a client of the character creation result and refreshed roster.</summary>
        /// <param name="target">The client receiving the result.</param>
        /// <param name="success">Whether persistence accepted character creation.</param>
        /// <param name="message">The result message to log.</param>
        /// <param name="characterGUID">The canonical GUID of the created character, or null when unavailable.</param>
        /// <param name="refreshedRoster">The refreshed authoritative roster, or null when unavailable.</param>
        /// <param name="rpcInfo">RPC metadata.</param>
        public static void Client_NotifyCharacterCreationResult(
            PlayerID target,
            bool success,
            string message,
            string characterGUID,
            List<CharacterData> refreshedRoster,
            RPCInfo rpcInfo = default)
        {
            NetworkingPerformanceMetrics.RecordRpcHandlerInvocation(
                NetworkingPerformanceMetrics.RPC_ACCOUNT_CLIENT_NOTIFY_CHARACTER_CREATION_RESULT_HANDLER_INVOCATION_COUNT);
            if (success)
            {
                Debug.Log($"Character creation successful: {message}");

                int matchingCharacterCount = 0;
                if (!string.IsNullOrEmpty(characterGUID) && refreshedRoster != null)
                {
                    foreach (CharacterData character in refreshedRoster)
                    {
                        if (character != null &&
                            string.Equals(character.GUID, characterGUID, StringComparison.Ordinal))
                        {
                            matchingCharacterCount++;
                        }
                    }
                }

                if (matchingCharacterCount != 1)
                {
                    Debug.Error(
                        $"character created but refreshed roster is unavailable. Message: '{message}', "
                        + $"GUID: '{characterGUID ?? "<null>"}'.");
                    onCharacterCreationResult?.Invoke(true, characterGUID, false);
                    return;
                }

                onCharacterListReceived?.Invoke(refreshedRoster);
                onCharacterCreationResult?.Invoke(true, characterGUID, true);
            }
            else
            {
                Debug.Warning($"Character creation failed: {message}");
                onCharacterCreationResult?.Invoke(false, null, false);
            }
        }

        [ServerRpc]
        /// <summary>Requests entry into the world for a character.</summary>
        public static void Server_RequestEnterWorld(string characterGUID, RPCInfo rpcInfo = default)
        {
            NetworkingPerformanceMetrics.RecordRpcHandlerInvocation(
                NetworkingPerformanceMetrics.RPC_ACCOUNT_SERVER_REQUEST_ENTER_WORLD_HANDLER_INVOCATION_COUNT);
            Debug.Log($"Received request to enter world with character ID {characterGUID} from player {rpcInfo.sender}.");
            onEnterWorldRequest?.Invoke(rpcInfo.sender, characterGUID);
        }

        [ServerRpc]
        /// <summary>Requests normal logout from the current admitted character.</summary>
        public static void Server_RequestLeaveWorld(RPCInfo rpcInfo = default)
        {
            onLeaveWorldRequest?.Invoke(rpcInfo.sender);
        }

        [TargetRpc]
        /// <summary>Prepares the client to receive ownership of a reclaimed live character.</summary>
        public static void Client_PrepareCharacterReclaim(
            PlayerID target,
            CharacterData characterData,
            RPCInfo rpcInfo = default)
        {
            onPreparingCharacterReclaim?.Invoke(characterData);
        }

        [TargetRpc]
        /// <summary>Instructs a client to enter the world scene.</summary>
        public static void Client_EnterWorld(PlayerID target, CharacterData characterData, string sceneName, RPCInfo rpcInfo = default)
        {
            NetworkingPerformanceMetrics.RecordRpcHandlerInvocation(
                NetworkingPerformanceMetrics.RPC_ACCOUNT_CLIENT_ENTER_WORLD_HANDLER_INVOCATION_COUNT);
            Debug.Log($"Received command to enter world with scene '{sceneName}'.");
            onEnteringWorld?.Invoke(characterData, sceneName);
        }
    }
}
