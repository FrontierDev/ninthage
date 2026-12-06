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

        private enum CharacterBackgroundPhase
        {
            Idle,
            Preloading,
            Ready,
            Releasing,
            ReleaseFailed
        }

        private static CharacterSelectionManager _instance;
        /// <summary>
        /// Gets the shared client-side instance.
        /// </summary>
        public static CharacterSelectionManager Instance => _instance;

        // Internal UI references.
        private UI.UI_CharacterSelectWindow _characterSelectionWindow;

        [FormerlySerializedAs("sceneCamera")]
        [SerializeField] private CinemachineCamera _sceneCamera;

        private static CharacterBackgroundPhase _characterBackgroundPhase;
        private static readonly Dictionary<string, (Scene Scene, GameObject Root, Transform CameraMarker)>
            CHARACTER_BACKGROUNDS = new(StringComparer.Ordinal);
        private static List<string> _characterBackgroundPreloadPaths;
        private static string _activeCharacterBackgroundScenePath;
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
            if (string.IsNullOrEmpty(raceID))
            {
                if (!CanAcceptCharacterBackgroundRequest(camera, nameof(SelectCharacterBackground), false))
                    return;

                ClearCharacterSelectionBackground();
                return;
            }

            if (!CanAcceptCharacterBackgroundRequest(camera, nameof(SelectCharacterBackground), true))
                return;

            if (!TryGetCharacterSelectionBackgroundScenePath(raceID, out string scenePath))
            {
                ClearCharacterSelectionBackground();
                return;
            }

            ActivateCharacterBackground(scenePath, camera);
        }

        internal static void SelectDefaultCharacterBackground(CinemachineCamera camera)
        {
            if (!CanAcceptCharacterBackgroundRequest(camera, nameof(SelectDefaultCharacterBackground), true))
                return;

            string scenePath;
            try
            {
                scenePath = GameConfigurationManager.Config.DefaultCharacterBackgroundScenePath;
            }
            catch (Exception exception)
            {
                Debug.Error(
                    $"Cannot resolve default character background: {exception.GetType().Name}: {exception.Message}");
                ClearCharacterSelectionBackground();
                return;
            }

            ActivateCharacterBackground(scenePath, camera);
        }

        private static bool CanAcceptCharacterBackgroundRequest(
            CinemachineCamera camera,
            string requestName,
            bool requireReadyBackgrounds)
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

            if (requireReadyBackgrounds && !AreCharacterBackgroundsReady)
            {
                Debug.Error($"Ignoring {requestName} before character backgrounds are ready.");
                return false;
            }

            return true;
        }

        internal static void ClearCharacterSelectionBackground()
        {
            DeactivateActiveCharacterBackground();
        }

        internal static void EndCharacterPresentation()
        {
            DeactivateActiveCharacterBackground();
            _characterBackgroundCamera = null;
            _pendingCreatedCharacterGUID = null;
            _characterBackgroundPreloadPaths = null;

            if (_characterBackgroundPhase == CharacterBackgroundPhase.Idle &&
                CHARACTER_BACKGROUNDS.Count == 0 &&
                _characterBackgroundOperation == null)
            {
                return;
            }

            _characterBackgroundPhase = CharacterBackgroundPhase.Releasing;
            if (_characterBackgroundOperation == null)
                ReleaseNextCharacterBackground();
        }

        internal static bool IsCharacterBackgroundPreloadInProgress =>
            _characterBackgroundPhase == CharacterBackgroundPhase.Preloading;

        internal static bool AreCharacterBackgroundsReady =>
            _characterBackgroundPhase == CharacterBackgroundPhase.Ready;

        internal static bool IsCharacterBackgroundReleaseInProgress =>
            _characterBackgroundPhase == CharacterBackgroundPhase.Releasing;

        internal static float CharacterBackgroundPreloadProgress
        {
            get
            {
                if (_characterBackgroundPhase == CharacterBackgroundPhase.Ready)
                    return 1f;
                if (_characterBackgroundPhase != CharacterBackgroundPhase.Preloading ||
                    _characterBackgroundPreloadPaths == null ||
                    _characterBackgroundPreloadPaths.Count == 0)
                {
                    return 0f;
                }

                float currentLoadProgress = _characterBackgroundOperation == null
                    ? 0f
                    : Mathf.Clamp01(_characterBackgroundOperation.progress / 0.9f);
                return Mathf.Clamp01(
                    (CHARACTER_BACKGROUNDS.Count + currentLoadProgress) /
                    _characterBackgroundPreloadPaths.Count);
            }
        }

        internal static bool BeginCharacterBackgroundPreload()
        {
            if (_characterBackgroundPhase != CharacterBackgroundPhase.Idle)
            {
                Debug.Error(
                    $"Cannot begin character-background preload while phase is {_characterBackgroundPhase}.");
                return false;
            }

            if (!ClientConnectionManager.Initialized || !ClientConnectionManager.Instance.IsPreWorldConnected)
            {
                Debug.Error("Cannot preload character backgrounds outside a connected pre-world session.");
                return false;
            }

            if (CHARACTER_BACKGROUNDS.Count != 0 || _characterBackgroundOperation != null)
            {
                Debug.Error("Cannot preload character backgrounds before previous owned state is released.");
                return false;
            }

            List<string> preloadPaths = new();
            HashSet<string> distinctPaths = new(StringComparer.Ordinal);
            string defaultScenePath;
            try
            {
                defaultScenePath = GameConfigurationManager.Config.DefaultCharacterBackgroundScenePath;
            }
            catch (Exception exception)
            {
                Debug.Error(
                    $"Cannot resolve default character background for preload: "
                    + $"{exception.GetType().Name}: {exception.Message}");
                return false;
            }

            if (!TryValidateCharacterBackgroundScenePath(
                    defaultScenePath,
                    "Default character background",
                    out string validatedDefaultScenePath))
            {
                return false;
            }

            distinctPaths.Add(validatedDefaultScenePath);
            preloadPaths.Add(validatedDefaultScenePath);

            IReadOnlyList<RaceDefinition> raceDefinitions;
            try
            {
                raceDefinitions = RaceDefinitionLibrary.Instance.GetAllDefinitions();
            }
            catch (Exception exception)
            {
                Debug.Error(
                    $"Cannot resolve playable race backgrounds for preload: "
                    + $"{exception.GetType().Name}: {exception.Message}");
                return false;
            }

            if (raceDefinitions == null)
            {
                Debug.Error("Cannot preload character backgrounds because the race definition list is unavailable.");
                return false;
            }

            List<string> raceScenePaths = new();
            foreach (RaceDefinition raceDefinition in raceDefinitions)
            {
                if (raceDefinition == null || !raceDefinition.IsPlayable)
                    continue;

                if (!TryValidateCharacterBackgroundScenePath(
                        raceDefinition.CharacterSelectionBackgroundScenePath,
                        $"Race '{raceDefinition.DefinitionID}' character background",
                        out string raceScenePath))
                {
                    return false;
                }

                if (distinctPaths.Add(raceScenePath))
                    raceScenePaths.Add(raceScenePath);
            }

            raceScenePaths.Sort(StringComparer.Ordinal);
            preloadPaths.AddRange(raceScenePaths);

            foreach (string scenePath in preloadPaths)
            {
                Scene loadedScene = SceneManager.GetSceneByPath(scenePath);
                if (loadedScene.IsValid() && loadedScene.isLoaded)
                {
                    Debug.Error(
                        $"Cannot preload character background '{scenePath}' because it is already loaded "
                        + "by an unowned scene operation.");
                    return false;
                }
            }

            _characterBackgroundPreloadPaths = preloadPaths;
            _characterBackgroundPhase = CharacterBackgroundPhase.Preloading;
            PreloadNextCharacterBackground();
            return true;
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
            if (!parentScene.IsValid() ||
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
            if (_characterBackgroundPhase != CharacterBackgroundPhase.Ready ||
                string.IsNullOrEmpty(_activeCharacterBackgroundScenePath))
                return;

            if (!CHARACTER_BACKGROUNDS.TryGetValue(
                    _activeCharacterBackgroundScenePath,
                    out (Scene Scene, GameObject Root, Transform CameraMarker) background) ||
                !IsCharacterBackgroundLive(background))
            {
                Debug.Error(
                    $"Cannot hand off character-background camera because active background "
                    + $"'{_activeCharacterBackgroundScenePath}' is no longer available.");
                ClearCharacterSelectionBackground();
                return;
            }

            ApplyCharacterBackgroundCameraPose(camera, background.CameraMarker);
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

        private static void ApplyCharacterBackgroundCameraPose(
            CinemachineCamera camera,
            Transform marker)
        {
            if (camera == null || marker == null)
                return;

            camera.transform.SetPositionAndRotation(marker.position, marker.rotation);
            camera.ForceCameraPosition(marker.position, marker.rotation);
            camera.PreviousStateIsValid = false;
        }

        private static bool IsCharacterBackgroundLive(
            (Scene Scene, GameObject Root, Transform CameraMarker) background)
        {
            return background.Scene.IsValid() && background.Scene.isLoaded &&
                background.Root != null && background.CameraMarker != null &&
                background.Root.scene == background.Scene &&
                background.CameraMarker.gameObject.scene == background.Scene;
        }

        private static void PreloadNextCharacterBackground()
        {
            if (_characterBackgroundPhase != CharacterBackgroundPhase.Preloading ||
                _characterBackgroundOperation != null)
            {
                return;
            }

            if (!ClientConnectionManager.Initialized || !ClientConnectionManager.Instance.IsPreWorldConnected)
            {
                EndCharacterPresentation();
                return;
            }

            if (_characterBackgroundPreloadPaths == null)
            {
                Debug.Error("Character-background preload lost its ordered path plan.");
                EndCharacterPresentation();
                return;
            }

            if (CHARACTER_BACKGROUNDS.Count == _characterBackgroundPreloadPaths.Count)
            {
                _characterBackgroundPreloadPaths = null;
                _characterBackgroundPhase = CharacterBackgroundPhase.Ready;
                return;
            }

            string scenePath = _characterBackgroundPreloadPaths[CHARACTER_BACKGROUNDS.Count];
            AsyncOperation loadOperation;
            try
            {
                loadOperation = SceneManager.LoadSceneAsync(scenePath, LoadSceneMode.Additive);
            }
            catch (Exception exception)
            {
                Debug.Error(
                    $"Failed to start character-background preload for '{scenePath}': "
                    + $"{exception.GetType().Name}: {exception.Message}");
                EndCharacterPresentation();
                return;
            }

            if (loadOperation == null)
            {
                Debug.Error($"Failed to start character-background preload for '{scenePath}': no load operation was returned.");
                EndCharacterPresentation();
                return;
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
                Scene loadedScene = SceneManager.GetSceneByPath(scenePath);
                bool sceneLoaded = loadedScene.IsValid() && loadedScene.isLoaded;
                GameObject root = null;
                Transform cameraMarker = null;
                bool presentationValid = false;
                if (sceneLoaded)
                {
                    try
                    {
                        presentationValid = TryGetCharacterBackgroundPresentation(
                            loadedScene,
                            out root,
                            out cameraMarker);
                    }
                    catch (Exception exception)
                    {
                        Debug.Error(
                            $"Character-background scene '{scenePath}' presentation validation threw "
                            + $"{exception.GetType().Name}: {exception.Message}");
                    }
                }

                if (sceneLoaded)
                    CHARACTER_BACKGROUNDS[scenePath] = (loadedScene, root, cameraMarker);

                if (root != null && root.activeSelf)
                    root.SetActive(false);

                if (_characterBackgroundPhase != CharacterBackgroundPhase.Preloading)
                {
                    ReleaseNextCharacterBackground();
                    return;
                }

                if (!ClientConnectionManager.Initialized || !ClientConnectionManager.Instance.IsPreWorldConnected)
                {
                    EndCharacterPresentation();
                    return;
                }

                if (!sceneLoaded)
                {
                    Debug.Error($"Character-background scene '{scenePath}' did not finish loading.");
                    EndCharacterPresentation();
                    return;
                }

                if (!presentationValid)
                {
                    Debug.Error($"Character-background scene '{scenePath}' has invalid presentation structure.");
                    EndCharacterPresentation();
                    return;
                }

                PreloadNextCharacterBackground();
            };
        }

        private static void ReleaseNextCharacterBackground()
        {
            if (_characterBackgroundPhase != CharacterBackgroundPhase.Releasing ||
                _characterBackgroundOperation != null)
            {
                return;
            }

            if (CHARACTER_BACKGROUNDS.Count == 0)
            {
                _characterBackgroundPreloadPaths = null;
                _activeCharacterBackgroundScenePath = null;
                _characterBackgroundPhase = CharacterBackgroundPhase.Idle;
                return;
            }

            string scenePath = null;
            (Scene Scene, GameObject Root, Transform CameraMarker) background = default;
            foreach (KeyValuePair<string, (Scene Scene, GameObject Root, Transform CameraMarker)> entry
                     in CHARACTER_BACKGROUNDS)
            {
                scenePath = entry.Key;
                background = entry.Value;
                break;
            }

            if (background.Root != null && background.Root.activeSelf)
                background.Root.SetActive(false);

            Scene currentScene = SceneManager.GetSceneByPath(scenePath);
            if (!currentScene.IsValid() || !currentScene.isLoaded || currentScene.handle != background.Scene.handle)
            {
                CHARACTER_BACKGROUNDS.Remove(scenePath);
                ReleaseNextCharacterBackground();
                return;
            }

            AsyncOperation unloadOperation;
            try
            {
                unloadOperation = SceneManager.UnloadSceneAsync(background.Scene);
            }
            catch (Exception exception)
            {
                Debug.Error(
                    $"Failed to unload owned character-background scene '{scenePath}': "
                    + $"{exception.GetType().Name}: {exception.Message}");
                _characterBackgroundPhase = CharacterBackgroundPhase.ReleaseFailed;
                return;
            }

            if (unloadOperation == null)
            {
                Debug.Error($"Failed to request unload for owned character-background scene '{scenePath}'.");
                _characterBackgroundPhase = CharacterBackgroundPhase.ReleaseFailed;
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
                Scene remainingScene = SceneManager.GetSceneByPath(scenePath);
                if (remainingScene.IsValid() && remainingScene.isLoaded &&
                    remainingScene.handle == background.Scene.handle)
                {
                    Debug.Error(
                        $"Owned character-background scene '{scenePath}' remained loaded after unload completed.");
                    _characterBackgroundPhase = CharacterBackgroundPhase.ReleaseFailed;
                    return;
                }

                CHARACTER_BACKGROUNDS.Remove(scenePath);
                ReleaseNextCharacterBackground();
            };
        }

        private static bool TryGetCharacterBackgroundPresentation(
            Scene scene,
            out GameObject root,
            out Transform cameraMarker)
        {
            root = null;
            cameraMarker = null;
            if (!scene.IsValid() || !scene.isLoaded)
            {
                Debug.Error(
                    $"Cannot validate character-background presentation for invalid or unloaded scene '{scene.path}'.");
                return false;
            }

            GameObject[] roots = scene.GetRootGameObjects();
            if (roots.Length != 1)
            {
                Debug.Error(
                    $"Character-background scene '{scene.path}' has {roots.Length} roots; exactly one is required.");
                return false;
            }

            root = roots[0];
            int markerCount = 0;
            foreach (Transform transform in root.GetComponentsInChildren<Transform>(true))
            {
                if (!transform.CompareTag(BACKGROUND_SCENE_CAMERA_TAG))
                    continue;

                cameraMarker = transform;
                markerCount++;
            }

            if (markerCount != 1)
            {
                Debug.Error(
                    $"Character-background scene '{scene.path}' has {markerCount} "
                    + $"'{BACKGROUND_SCENE_CAMERA_TAG}' markers; exactly one is required.");
                cameraMarker = null;
                return false;
            }

            Transform ancestor = cameraMarker;
            while (ancestor != null && ancestor != root.transform)
            {
                if (!ancestor.gameObject.activeSelf)
                {
                    Debug.Error(
                        $"Character-background scene '{scene.path}' has an inactive ancestor below its root "
                        + $"for '{BACKGROUND_SCENE_CAMERA_TAG}'.");
                    cameraMarker = null;
                    return false;
                }

                ancestor = ancestor.parent;
            }

            if (ancestor != root.transform)
            {
                Debug.Error(
                    $"Character-background scene '{scene.path}' marker '{BACKGROUND_SCENE_CAMERA_TAG}' "
                    + "is not a descendant of its environment root.");
                cameraMarker = null;
                return false;
            }

            if (cameraMarker.TryGetComponent<Camera>(out _) ||
                cameraMarker.TryGetComponent<AudioListener>(out _) ||
                cameraMarker.TryGetComponent<CinemachineCamera>(out _))
            {
                Debug.Error(
                    $"Character-background scene '{scene.path}' marker '{BACKGROUND_SCENE_CAMERA_TAG}' "
                    + "must not contain a Camera, AudioListener, or CinemachineCamera component.");
                cameraMarker = null;
                return false;
            }

            return true;
        }

        private static void ActivateCharacterBackground(string scenePath, CinemachineCamera camera)
        {
            if (string.IsNullOrEmpty(scenePath))
            {
                Debug.Error("Cannot activate a character background without an authored scene path.");
                ClearCharacterSelectionBackground();
                return;
            }

            if (!CHARACTER_BACKGROUNDS.TryGetValue(
                    scenePath,
                    out (Scene Scene, GameObject Root, Transform CameraMarker) background) ||
                !IsCharacterBackgroundLive(background))
            {
                Debug.Error(
                    $"Character background '{scenePath}' is not resident and valid in this pre-world session.");
                ClearCharacterSelectionBackground();
                return;
            }

            if (string.Equals(
                    _activeCharacterBackgroundScenePath,
                    scenePath,
                    StringComparison.Ordinal))
            {
                if (!background.Root.activeSelf)
                    background.Root.SetActive(true);

                ApplyCharacterBackgroundCameraPose(camera, background.CameraMarker);
                return;
            }

            DeactivateActiveCharacterBackground();
            background.Root.SetActive(true);
            _activeCharacterBackgroundScenePath = scenePath;
            ApplyCharacterBackgroundCameraPose(camera, background.CameraMarker);
        }

        private static void DeactivateActiveCharacterBackground()
        {
            if (string.IsNullOrEmpty(_activeCharacterBackgroundScenePath))
                return;

            if (CHARACTER_BACKGROUNDS.TryGetValue(
                    _activeCharacterBackgroundScenePath,
                    out (Scene Scene, GameObject Root, Transform CameraMarker) background) &&
                background.Root != null &&
                background.Root.activeSelf)
            {
                background.Root.SetActive(false);
            }

            _activeCharacterBackgroundScenePath = null;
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

            scenePath = raceDefinition.CharacterSelectionBackgroundScenePath;
            return true;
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
