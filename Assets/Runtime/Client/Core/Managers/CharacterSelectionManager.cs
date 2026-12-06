using Debug = Game.Shared.Utility.FormattedDebug;
using Game.Client.UI;
using Game.Shared;
using Game.Shared.Data;
using Game.Shared.Persistence;
using System;
using System.Collections.Generic;
using Unity.Cinemachine;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.Serialization;

namespace Game.Client
{
    /// <summary>
    /// Provides the client-side <c>CharacterSelectionManager</c> implementation.
    /// </summary>
    public sealed class CharacterSelectionManager : MonoBehaviour
    {
        private const string BACKGROUND_SCENE_CAMERA_TAG = "BackgroundScene_Camera";
        private const string CHARACTER_SELECTION_SCENE_PATH = "Assets/Scenes/CharacterSelection.unity";
        private const string CHARACTER_CREATION_SCENE_PATH = "Assets/Scenes/CharacterCreation.unity";

        private static CharacterSelectionManager _instance;
        /// <summary>
        /// Gets the shared client-side instance.
        /// </summary>
        public static CharacterSelectionManager Instance => _instance;

        // Internal UI references.
        private UI.UI_CharacterSelectWindow _characterSelectionWindow;

        [FormerlySerializedAs("sceneCamera")]
        [SerializeField] private CinemachineCamera _sceneCamera;

        private static string _desiredCharacterBackgroundScenePath;
        private static string _loadedCharacterBackgroundScenePath;
        private static AsyncOperation _characterBackgroundOperation;
        private static CinemachineCamera _characterBackgroundCamera;
        private static string _pendingCreatedCharacterGUID;

        private CharacterData _selectedCharacter;
        private bool _hasReconciledInitialRoster;

        private void Awake()
        {
            if (_instance != null)
            {
                Debug.Error("CharacterSelectionManager is already initialized!");
                return;
            }
            _instance = this;

            RegisterCharacterBackgroundCamera(_sceneCamera);

            _characterSelectionWindow = UI.UI_CharacterSelectWindow.Instance;
            _characterSelectionWindow.ShowImmediate();

            // Subscribe to character selection-related events.
            Game.Shared.Networking.AccountEndpoint.onCharacterListReceived += OnCharacterListReceived;
            Game.Shared.Networking.AccountEndpoint.onEnteringWorld += OnEnteringWorld;

            if (Game.Client.ClientAccountManager.TryGetCharacterList(out List<CharacterData> characters))
                OnCharacterListReceived(characters);
        }

        private void OnDestroy()
        {
            if (!ReferenceEquals(_instance, this))
                return;

            UnregisterCharacterBackgroundCamera(_sceneCamera);

            Game.Shared.Networking.AccountEndpoint.onCharacterListReceived -= OnCharacterListReceived;
            Game.Shared.Networking.AccountEndpoint.onEnteringWorld -= OnEnteringWorld;
            _instance = null;
        }

        private void Start()
        {
            if (IsCharacterBackgroundCamera(_sceneCamera))
                _sceneCamera.Prioritize();
        }

        internal static void SelectCharacterBackground(CinemachineCamera camera, string raceID)
        {
            if (!CanAcceptCharacterBackgroundRequest(camera, nameof(SelectCharacterBackground)))
                return;

            if (string.IsNullOrEmpty(raceID))
            {
                ClearCharacterSelectionBackground();
                return;
            }

            if (!TryGetCharacterSelectionBackgroundScenePath(raceID, out string scenePath))
            {
                ClearCharacterSelectionBackground();
                return;
            }

            _desiredCharacterBackgroundScenePath = scenePath;
            SettleCharacterBackground();
        }

        internal static void SelectDefaultCharacterBackground(CinemachineCamera camera)
        {
            if (!CanAcceptCharacterBackgroundRequest(camera, nameof(SelectDefaultCharacterBackground)))
                return;

            if (!GameConfigurationManager.IsInitialized)
            {
                Debug.Error("Cannot request default character background before game configuration is initialized.");
                ClearCharacterSelectionBackground();
                return;
            }

            string authoredScenePath;
            try
            {
                authoredScenePath = GameConfigurationManager.Config.DefaultCharacterBackgroundScenePath;
            }
            catch (Exception exception)
            {
                Debug.Error(
                    $"Cannot resolve default character background: {exception.GetType().Name}: {exception.Message}");
                ClearCharacterSelectionBackground();
                return;
            }

            if (!TryValidateCharacterBackgroundScenePath(
                    authoredScenePath,
                    "Default character background",
                    out string scenePath))
            {
                ClearCharacterSelectionBackground();
                return;
            }

            _desiredCharacterBackgroundScenePath = scenePath;
            SettleCharacterBackground();
        }

        private static bool CanAcceptCharacterBackgroundRequest(
            CinemachineCamera camera,
            string requestName)
        {
            if (!IsCharacterBackgroundCamera(camera))
            {
                Debug.Warning($"Ignoring {requestName} from a camera that is not the registered character-screen camera.");
                return false;
            }

            if (!ClientConnectionManager.Initialized || !ClientConnectionManager.Instance.IsPreWorldConnected)
            {
                Debug.Warning($"Ignoring {requestName} while the client is not connected before world entry.");
                return false;
            }

            return true;
        }

        internal static void ClearCharacterSelectionBackground()
        {
            _desiredCharacterBackgroundScenePath = null;
            SettleCharacterBackground();
        }

        internal static void EndCharacterPresentation()
        {
            _desiredCharacterBackgroundScenePath = null;
            _characterBackgroundCamera = null;
            _pendingCreatedCharacterGUID = null;
            SettleCharacterBackground();
        }

        internal static bool TrySetCreatedCharacterSelection(string characterGUID)
        {
            _pendingCreatedCharacterGUID = null;
            if (!Guid.TryParseExact(characterGUID, "D", out Guid parsedGUID) ||
                parsedGUID == Guid.Empty ||
                !string.Equals(parsedGUID.ToString("D"), characterGUID, StringComparison.Ordinal))
            {
                Debug.Error($"Cannot select created character: '{characterGUID}' is not a canonical GUID.");
                return false;
            }

            if (!ClientConnectionManager.Initialized || !ClientConnectionManager.Instance.IsPreWorldConnected)
            {
                Debug.Error("Cannot select created character outside a connected pre-world session.");
                return false;
            }

            if (!ClientAccountManager.TryGetCharacterList(out List<CharacterData> characters))
            {
                Debug.Error(
                    $"Cannot select created character '{characterGUID}' because the current character roster is unavailable.");
                return false;
            }

            int matchingCharacterCount = 0;
            foreach (CharacterData character in characters)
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
                    $"Cannot select created character '{characterGUID}': the current roster contains "
                    + $"{matchingCharacterCount} matching entries; exactly one is required.");
                return false;
            }

            _pendingCreatedCharacterGUID = characterGUID;
            return true;
        }

        private static string ConsumeCreatedCharacterSelection()
        {
            string characterGUID = _pendingCreatedCharacterGUID;
            _pendingCreatedCharacterGUID = null;

            if (string.IsNullOrEmpty(characterGUID))
                return null;

            if (!ClientConnectionManager.Initialized || !ClientConnectionManager.Instance.IsPreWorldConnected)
            {
                Debug.Warning("Discarding the pending created-character selection outside a connected pre-world session.");
                return null;
            }

            return characterGUID;
        }

        internal static void RegisterCharacterBackgroundCamera(CinemachineCamera camera)
        {
            if (camera == null)
            {
                Debug.Error("Cannot register a null character-background camera.");
                return;
            }

            Scene parentScene = camera.gameObject.scene;
            if (!parentScene.IsValid() || !parentScene.isLoaded ||
                (!string.Equals(parentScene.path, CHARACTER_SELECTION_SCENE_PATH, StringComparison.Ordinal) &&
                 !string.Equals(parentScene.path, CHARACTER_CREATION_SCENE_PATH, StringComparison.Ordinal)))
            {
                Debug.Error(
                    $"Cannot register character-background camera from invalid parent scene '{parentScene.path}'.");
                return;
            }

            if (!ClientConnectionManager.Initialized || !ClientConnectionManager.Instance.IsPreWorldConnected)
            {
                Debug.Error(
                    $"Cannot register character-background camera from '{parentScene.path}' while not pre-world connected.");
                return;
            }

            _characterBackgroundCamera = camera;
            string desiredScenePath = _desiredCharacterBackgroundScenePath;
            if (_characterBackgroundOperation != null ||
                string.IsNullOrEmpty(desiredScenePath) ||
                !string.Equals(
                    desiredScenePath,
                    _loadedCharacterBackgroundScenePath,
                    StringComparison.Ordinal))
            {
                return;
            }

            Scene desiredScene = SceneManager.GetSceneByPath(desiredScenePath);
            if (!desiredScene.IsValid() || !desiredScene.isLoaded)
                return;

            if (!TryApplyCharacterBackgroundCameraPose(desiredScene))
            {
                if (string.Equals(
                        _desiredCharacterBackgroundScenePath,
                        desiredScenePath,
                        StringComparison.Ordinal))
                {
                    _desiredCharacterBackgroundScenePath = null;
                }

                SettleCharacterBackground();
            }
        }

        internal static void UnregisterCharacterBackgroundCamera(CinemachineCamera camera)
        {
            if (ReferenceEquals(_characterBackgroundCamera, camera))
                _characterBackgroundCamera = null;
        }

        internal static bool IsCharacterBackgroundCamera(CinemachineCamera camera)
        {
            return camera != null && ReferenceEquals(_characterBackgroundCamera, camera);
        }

        private static bool TryApplyCharacterBackgroundCameraPose(Scene scene)
        {
            if (!scene.IsValid() || !scene.isLoaded)
            {
                Debug.Error(
                    $"Cannot apply character-background camera pose from invalid or unloaded scene '{scene.path}'.");
                return false;
            }

            Transform marker = null;
            int markerCount = 0;
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                foreach (Transform transform in root.GetComponentsInChildren<Transform>(true))
                {
                    if (!transform.CompareTag(BACKGROUND_SCENE_CAMERA_TAG))
                        continue;

                    marker = transform;
                    markerCount++;
                }
            }

            if (markerCount == 0)
            {
                Debug.Error(
                    $"Character-background scene '{scene.path}' has no '{BACKGROUND_SCENE_CAMERA_TAG}' marker.");
                return false;
            }

            if (markerCount > 1)
            {
                Debug.Error(
                    $"Character-background scene '{scene.path}' has {markerCount} '{BACKGROUND_SCENE_CAMERA_TAG}' markers; exactly one is required.");
                return false;
            }

            if (!marker.gameObject.activeInHierarchy)
            {
                Debug.Error(
                    $"Character-background scene '{scene.path}' has an inactive '{BACKGROUND_SCENE_CAMERA_TAG}' marker.");
                return false;
            }

            if (marker.TryGetComponent<Camera>(out _) ||
                marker.TryGetComponent<AudioListener>(out _) ||
                marker.TryGetComponent<CinemachineCamera>(out _))
            {
                Debug.Error(
                    $"Character-background scene '{scene.path}' marker '{BACKGROUND_SCENE_CAMERA_TAG}' must not contain a Camera, AudioListener, or CinemachineCamera component.");
                return false;
            }

            if (_characterBackgroundCamera == null)
                return true;

            _characterBackgroundCamera.transform.SetPositionAndRotation(marker.position, marker.rotation);
            _characterBackgroundCamera.ForceCameraPosition(marker.position, marker.rotation);
            _characterBackgroundCamera.PreviousStateIsValid = false;
            return true;
        }

        private static void SettleCharacterBackground()
        {
            if (_characterBackgroundOperation != null)
                return;

            while (true)
            {
                bool isPreWorldConnected =
                    ClientConnectionManager.Initialized && ClientConnectionManager.Instance.IsPreWorldConnected;
                if (!isPreWorldConnected)
                    _desiredCharacterBackgroundScenePath = null;

                string desiredScenePath = _desiredCharacterBackgroundScenePath;
                string loadedScenePath = _loadedCharacterBackgroundScenePath;

                if (!string.IsNullOrEmpty(loadedScenePath) &&
                    !string.Equals(loadedScenePath, desiredScenePath, StringComparison.Ordinal))
                {
                    Scene scene = SceneManager.GetSceneByPath(loadedScenePath);
                    if (!scene.IsValid() || !scene.isLoaded)
                    {
                        _loadedCharacterBackgroundScenePath = null;
                        continue;
                    }

                    AsyncOperation unloadOperation;
                    try
                    {
                        unloadOperation = SceneManager.UnloadSceneAsync(scene);
                    }
                    catch (Exception exception)
                    {
                        Debug.Error(
                            $"Failed to unload character background '{loadedScenePath}': "
                            + $"{exception.GetType().Name}: {exception.Message}");
                        return;
                    }

                    if (unloadOperation == null)
                    {
                        Debug.Error($"Failed to request unload for character background '{loadedScenePath}'.");
                        return;
                    }

                    _characterBackgroundOperation = unloadOperation;
                    unloadOperation.completed += completedOperation =>
                    {
                        if (!ReferenceEquals(completedOperation, unloadOperation) ||
                            !ReferenceEquals(_characterBackgroundOperation, unloadOperation))
                        {
                            return;
                        }

                        _characterBackgroundOperation = null;
                        Scene unloadedScene = SceneManager.GetSceneByPath(loadedScenePath);
                        if (unloadedScene.IsValid() && unloadedScene.isLoaded)
                        {
                            Debug.Error(
                                $"Character background '{loadedScenePath}' remained loaded after its unload completed.");
                            return;
                        }

                        if (string.Equals(
                                _loadedCharacterBackgroundScenePath,
                                loadedScenePath,
                                StringComparison.Ordinal))
                        {
                            _loadedCharacterBackgroundScenePath = null;
                        }

                        SettleCharacterBackground();
                    };
                    return;
                }

                if (string.IsNullOrEmpty(desiredScenePath))
                    return;

                if (string.Equals(loadedScenePath, desiredScenePath, StringComparison.Ordinal))
                {
                    Scene loadedScene = SceneManager.GetSceneByPath(desiredScenePath);
                    if (!loadedScene.IsValid() || !loadedScene.isLoaded)
                    {
                        Debug.Error(
                            $"Owned character background '{desiredScenePath}' is no longer loaded.");
                        _loadedCharacterBackgroundScenePath = null;
                        if (string.Equals(
                                _desiredCharacterBackgroundScenePath,
                                desiredScenePath,
                                StringComparison.Ordinal))
                        {
                            _desiredCharacterBackgroundScenePath = null;
                        }

                        continue;
                    }

                    if (!TryApplyCharacterBackgroundCameraPose(loadedScene))
                    {
                        if (string.Equals(
                                _desiredCharacterBackgroundScenePath,
                                desiredScenePath,
                                StringComparison.Ordinal))
                        {
                            _desiredCharacterBackgroundScenePath = null;
                        }

                        continue;
                    }

                    return;
                }

                Scene existingScene = SceneManager.GetSceneByPath(desiredScenePath);
                if (existingScene.IsValid() && existingScene.isLoaded)
                {
                    _loadedCharacterBackgroundScenePath = desiredScenePath;
                    continue;
                }

                _loadedCharacterBackgroundScenePath = desiredScenePath;
                AsyncOperation loadOperation;
                try
                {
                    loadOperation = SceneManager.LoadSceneAsync(desiredScenePath, LoadSceneMode.Additive);
                }
                catch (Exception exception)
                {
                    Debug.Error(
                        $"Failed to load character background '{desiredScenePath}': "
                        + $"{exception.GetType().Name}: {exception.Message}");
                    if (string.Equals(
                            _loadedCharacterBackgroundScenePath,
                            desiredScenePath,
                            StringComparison.Ordinal))
                    {
                        _loadedCharacterBackgroundScenePath = null;
                    }

                    if (string.Equals(
                            _desiredCharacterBackgroundScenePath,
                            desiredScenePath,
                            StringComparison.Ordinal))
                    {
                        _desiredCharacterBackgroundScenePath = null;
                    }

                    continue;
                }

                if (loadOperation == null)
                {
                    Debug.Error($"Failed to start character background load for '{desiredScenePath}'.");
                    if (string.Equals(
                            _loadedCharacterBackgroundScenePath,
                            desiredScenePath,
                            StringComparison.Ordinal))
                    {
                        _loadedCharacterBackgroundScenePath = null;
                    }

                    if (string.Equals(
                            _desiredCharacterBackgroundScenePath,
                            desiredScenePath,
                            StringComparison.Ordinal))
                    {
                        _desiredCharacterBackgroundScenePath = null;
                    }

                    continue;
                }

                _characterBackgroundOperation = loadOperation;
                loadOperation.completed += completedOperation =>
                {
                    if (!ReferenceEquals(completedOperation, loadOperation) ||
                        !ReferenceEquals(_characterBackgroundOperation, loadOperation))
                    {
                        return;
                    }

                    _characterBackgroundOperation = null;
                    Scene loadedResult = SceneManager.GetSceneByPath(desiredScenePath);
                    if (!loadedResult.IsValid() || !loadedResult.isLoaded)
                    {
                        Debug.Error(
                            $"Character background '{desiredScenePath}' did not finish loading.");
                        if (string.Equals(
                                _loadedCharacterBackgroundScenePath,
                                desiredScenePath,
                                StringComparison.Ordinal))
                        {
                            _loadedCharacterBackgroundScenePath = null;
                        }

                        if (string.Equals(
                                _desiredCharacterBackgroundScenePath,
                                desiredScenePath,
                                StringComparison.Ordinal))
                        {
                            _desiredCharacterBackgroundScenePath = null;
                        }
                    }

                    SettleCharacterBackground();
                };
                return;
            }
        }

        private static bool TryGetCharacterSelectionBackgroundScenePath(
            string raceID,
            out string scenePath)
        {
            scenePath = null;

            RaceDefinition raceDefinition;
            try
            {
                raceDefinition = RaceDefinitionLibrary.Instance.GetDefinition(raceID);
            }
            catch (Exception exception)
            {
                Debug.Error(
                    $"Cannot resolve character-selection background for race '{raceID}': "
                    + $"{exception.GetType().Name}: {exception.Message}");
                return false;
            }

            if (raceDefinition == null || !raceDefinition.IsPlayable)
            {
                Debug.Error($"No playable race definition exists for character-selection race '{raceID}'.");
                return false;
            }

            return TryValidateCharacterBackgroundScenePath(
                raceDefinition.CharacterSelectionBackgroundScenePath,
                $"Race '{raceID}' character background",
                out scenePath);
        }

        private static bool TryValidateCharacterBackgroundScenePath(
            string authoredScenePath,
            string context,
            out string scenePath)
        {
            scenePath = null;
            if (string.IsNullOrWhiteSpace(authoredScenePath))
            {
                Debug.Error($"{context} has no authored scene path.");
                return false;
            }

            if (!authoredScenePath.StartsWith(
                    RaceDefinition.CHARACTER_SELECTION_BACKGROUND_SCENE_DIRECTORY,
                    StringComparison.Ordinal)
                || !authoredScenePath.EndsWith(".unity", StringComparison.Ordinal))
            {
                Debug.Error(
                    $"{context} has invalid scene path '{authoredScenePath}'. The path must be under "
                    + $"'{RaceDefinition.CHARACTER_SELECTION_BACKGROUND_SCENE_DIRECTORY}' and end with '.unity'.");
                return false;
            }

            int buildIndex = SceneUtility.GetBuildIndexByScenePath(authoredScenePath);
            if (buildIndex < 0 || !string.Equals(
                    SceneUtility.GetScenePathByBuildIndex(buildIndex),
                    authoredScenePath,
                    StringComparison.Ordinal))
            {
                Debug.Error(
                    $"{context} scene path '{authoredScenePath}' is missing, disabled, "
                    + "or not the canonical Build Settings path.");
                return false;
            }

            scenePath = authoredScenePath;
            return true;
        }

        /// <summary>
        /// Executes the client-side <c>SelectCharacter</c> operation.
        /// </summary>
        public void SelectCharacter(CharacterData character)
        {
            if (character == null)
            {
                _selectedCharacter = null;
                SelectCharacterBackground(_sceneCamera, null);
                _characterSelectionWindow.onCharacterSelected?.Invoke(null);
                return;
            }

            if (!Game.Client.ClientAccountManager.TryGetCharacterList(
                    out List<CharacterData> characters))
            {
                return;
            }

            CharacterData currentCharacter = FindCharacterByGUID(characters, character.GUID);
            if (currentCharacter == null)
                return;

            _selectedCharacter = currentCharacter;
            SelectCharacterBackground(_sceneCamera, currentCharacter.RaceID);
            _characterSelectionWindow.onCharacterSelected?.Invoke(currentCharacter);
        }

        private void OnCharacterListReceived(List<CharacterData> characters)
        {
            _characterSelectionWindow.PopulateCharacterList(characters);

            bool hasInitialRoster = !_hasReconciledInitialRoster && characters != null;
            if (hasInitialRoster)
                _hasReconciledInitialRoster = true;

            CharacterData selectedCharacter = null;
            string createdCharacterGUID = hasInitialRoster
                ? ConsumeCreatedCharacterSelection()
                : null;
            if (!string.IsNullOrEmpty(createdCharacterGUID))
            {
                selectedCharacter = FindCharacterByGUID(characters, createdCharacterGUID);
                if (selectedCharacter == null)
                {
                    Debug.Error(
                        $"Created character '{createdCharacterGUID}' is missing from the initial selection roster.");
                    _selectedCharacter = null;
                    SelectCharacterBackground(_sceneCamera, null);
                    _characterSelectionWindow.onCharacterSelected?.Invoke(null);
                    if (ClientConnectionManager.Initialized && ClientConnectionManager.Instance.IsPreWorldConnected)
                        ClientConnectionManager.Instance.LogoutToMainMenu();
                    return;
                }
            }
            else
            {
                if (_selectedCharacter != null)
                    selectedCharacter = FindCharacterByGUID(characters, _selectedCharacter.GUID);

                if (selectedCharacter == null && characters != null && characters.Count > 0)
                    selectedCharacter = characters[0];
            }

            _selectedCharacter = selectedCharacter;
            SelectCharacterBackground(_sceneCamera, _selectedCharacter?.RaceID);
            _characterSelectionWindow.onCharacterSelected?.Invoke(_selectedCharacter);
        }

        private static CharacterData FindCharacterByGUID(
            IReadOnlyList<CharacterData> characters,
            string characterGUID)
        {
            if (characters == null)
                return null;

            for (int index = 0; index < characters.Count; index++)
            {
                CharacterData character = characters[index];
                if (character != null &&
                    string.Equals(character.GUID, characterGUID, StringComparison.Ordinal))
                {
                    return character;
                }
            }

            return null;
        }

        /// <summary>Gets the currently selected account character.</summary>
        public CharacterData SelectedCharacter => _selectedCharacter;

        /// <summary>
        /// Executes the client-side <c>EnterWorld</c> operation.
        /// </summary>
        public void EnterWorld()
        {
            if (_selectedCharacter == null)
            {
                Debug.Warning("No character selected, cannot enter world.");
                return;
            }

            Game.Shared.Networking.AccountEndpoint.Server_RequestEnterWorld(_selectedCharacter.GUID);
        }

        private void OnEnteringWorld(CharacterData characterData, string sceneName)
        {
            Debug.Log("Entering world...");
            SceneManager.UnloadSceneAsync("CharacterSelection");
            UI_Manager.Instance.HideWindow("CharacterSelect");
            UI_Manager.Instance.HideWindow("CharacterCreation");
            UI_Manager.Instance.HideWindow("MainMenu");
            // UI_Manager.Instance.ShowWindow("GameUI");
        }
    }
}
