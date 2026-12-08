using Debug = Game.Shared.Utility.FormattedDebug;
using Game.Shared.Data;
using System;
using Unity.Cinemachine;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.Serialization;

namespace Game.Client
{
    /// <summary>
    /// Provides the client-side <c>CharacterCreationManager</c> implementation.
    /// </summary>
    public sealed class CharacterCreationManager : MonoBehaviour
    {
        private static CharacterCreationManager _instance;
        /// <summary>
        /// Gets the shared client-side instance.
        /// </summary>
        public static CharacterCreationManager Instance => _instance;

        // Internal UI references.
        private UI.UI_CharacterCreationWindow _characterCreationWindow;

        [FormerlySerializedAs("sceneCamera")]
        [SerializeField] private CinemachineCamera _sceneCamera;

        [Header("Selected Options")]
        [FormerlySerializedAs("_selectedClassId")]
        [SerializeField] private string _selectedClassID;
        [FormerlySerializedAs("_selectedRaceId")]
        [SerializeField] private string _selectedRaceID;

        private int _selectedHeritageIndex = -1;
        private CharacterSex _selectedSex = CharacterSex.Unset;
        private bool _creationRequestPending;

        /// <summary>
        /// Gets whether a character-creation request is awaiting its server result.
        /// </summary>
        public bool IsCreationRequestPending => _creationRequestPending;

        private void Awake()
        {
            if (_instance != null)
            {
                Debug.Error("CharacterCreationManager is already initialized!");
                return;
            }
            _instance = this;

            CharacterSelectionManager.RegisterCharacterBackgroundCamera(_sceneCamera);
            _selectedRaceID = string.Empty;
            _selectedClassID = string.Empty;
            _selectedHeritageIndex = -1;
            _selectedSex = CharacterSex.Unset;
            _creationRequestPending = false;
            CharacterSelectionManager.SelectDefaultCharacterBackground(_sceneCamera);

            _characterCreationWindow = UI.UI_CharacterCreationWindow.Instance;
            _characterCreationWindow.BeginCreation();
            _characterCreationWindow.ShowImmediate();

            // Subscribe to character creation-related events.
            Game.Shared.Networking.AccountEndpoint.onCharacterCreationResult += OnCharacterCreationResult;
        }

        private void OnDestroy()
        {
            if (!ReferenceEquals(_instance, this))
                return;

            CharacterSelectionManager.UnregisterCharacterBackgroundCamera(_sceneCamera);
            Game.Shared.Networking.AccountEndpoint.onCharacterCreationResult -= OnCharacterCreationResult;
            _instance = null;
        }

        private void Start()
        {
            if (CharacterSelectionManager.IsCharacterBackgroundCamera(_sceneCamera))
                _sceneCamera.Prioritize();
        }

        /// <summary>
        /// Executes the client-side <c>SelectClass</c> operation.
        /// </summary>
        public void SelectClass(ClassDefinition def)
        {
            if (def == null || string.IsNullOrEmpty(def.DefinitionID) || string.IsNullOrEmpty(_selectedRaceID))
            {
                Debug.Warning("Cannot select a class without a class definition and selected race.");
                return;
            }

            ClassDefinition currentClass = ClassDefinitionLibrary.Instance.GetDefinition(def.DefinitionID);
            RaceDefinition currentRace = RaceDefinitionLibrary.Instance.GetDefinition(_selectedRaceID);
            if (!ReferenceEquals(def, currentClass) || currentRace == null || !currentRace.IsPlayable ||
                !currentRace.AllowsClass(currentClass))
            {
                Debug.Warning($"Cannot select class '{def.DefinitionID}' for race '{_selectedRaceID}'.");
                return;
            }

            Debug.Log($"Selected class: {def.DefinitionID}");
            _selectedClassID = def.DefinitionID;
            _characterCreationWindow.onClassSelected?.Invoke(def);
        }

        /// <summary>
        /// Gets the value provided by <c>GetCurrentClassID</c>.
        /// </summary>
        public string GetCurrentClassID() { return _selectedClassID; }

        /// <summary>
        /// Executes the client-side <c>SelectRace</c> operation.
        /// </summary>
        public void SelectRace(RaceDefinition def)
        {
            if (def == null)
            {
                Debug.Warning("Cannot select a null race definition.");
                return;
            }

            RaceDefinition currentDefinition;
            try
            {
                currentDefinition = RaceDefinitionLibrary.Instance.GetDefinition(def.DefinitionID);
            }
            catch (Exception exception)
            {
                Debug.Warning(
                    $"Cannot select race '{def.DefinitionID}' because the current race library is unavailable: "
                    + $"{exception.GetType().Name}: {exception.Message}");
                return;
            }

            if (!def.IsPlayable || !ReferenceEquals(def, currentDefinition))
            {
                Debug.Warning(
                    $"Cannot select race '{def.DefinitionID}': the choice is not a playable definition from the current race library.");
                return;
            }

            if (!string.IsNullOrEmpty(_selectedClassID))
            {
                ClassDefinition selectedClass = ClassDefinitionLibrary.Instance.GetDefinition(_selectedClassID);
                if (!def.AllowsClass(selectedClass))
                {
                    _selectedClassID = string.Empty;
                    _characterCreationWindow.onClassSelected?.Invoke(null);
                }
            }

            if (_selectedRaceID != def.DefinitionID)
                _selectedHeritageIndex = -1;
            _selectedRaceID = def.DefinitionID;
            CharacterSelectionManager.SelectCharacterBackground(_sceneCamera, def.DefinitionID);
            Debug.Log($"Selected race: {def.DefinitionID}");
            _characterCreationWindow.onRaceSelected?.Invoke(def);
        }

        /// <summary>
        /// Gets the value provided by <c>GetCurrentRaceID</c>.
        /// </summary>
        public string GetCurrentRaceID() { return _selectedRaceID; }

        /// <summary>Attempts to select the character's in-session sex presentation.</summary>
        public bool SelectSex(CharacterSex sex)
        {
            if (_creationRequestPending || (sex != CharacterSex.Male && sex != CharacterSex.Female))
                return false;

            if (_selectedSex != sex)
                _selectedSex = sex;
            return true;
        }

        /// <summary>Gets the selected in-session character sex.</summary>
        public CharacterSex GetSelectedSex() { return _selectedSex; }

        /// <summary>Attempts to select a cosmetic heritage for the current race.</summary>
        public bool SelectHeritage(int index)
        {
            if (_creationRequestPending)
            {
                Debug.Warning("Cannot select a heritage while character creation is pending.");
                return false;
            }

            if (string.IsNullOrEmpty(_selectedRaceID))
            {
                Debug.Warning("Cannot select a heritage without a selected race.");
                return false;
            }

            RaceDefinition race;
            try
            {
                race = RaceDefinitionLibrary.Instance.GetDefinition(_selectedRaceID);
            }
            catch (Exception exception)
            {
                Debug.Warning($"Cannot select a heritage for race '{_selectedRaceID}': "
                    + $"the current race library is unavailable: {exception.GetType().Name}: {exception.Message}");
                return false;
            }

            if (race == null || !race.IsPlayable || race.DefinitionID != _selectedRaceID ||
                race.Heritages == null || index < 0 || index >= race.Heritages.Count ||
                race.Heritages[index] == null || string.IsNullOrWhiteSpace(race.Heritages[index].Description))
            {
                Debug.Warning($"Cannot select heritage at index {index} for race '{_selectedRaceID}'.");
                return false;
            }

            if (_selectedHeritageIndex != index)
                _selectedHeritageIndex = index;
            return true;
        }

        /// <summary>Gets the selected in-session heritage index, or -1.</summary>
        public int GetSelectedHeritageIndex() { return _selectedHeritageIndex; }

        /// <summary>Gets the selected heritage, or null when none is selected.</summary>
        public HeritageDescription GetSelectedHeritage()
        {
            if (_selectedHeritageIndex < 0 || string.IsNullOrEmpty(_selectedRaceID))
                return null;

            RaceDefinition race = RaceDefinitionLibrary.Instance.GetDefinition(_selectedRaceID);
            return race != null && race.Heritages != null && _selectedHeritageIndex < race.Heritages.Count
                ? race.Heritages[_selectedHeritageIndex] : null;
        }

        /// <summary>
        /// Executes the client-side <c>CreateCharacter</c> operation.
        /// </summary>
        public void CreateCharacter(string firstName, string lastName)
        {
            if (_creationRequestPending)
            {
                Debug.Warning("Character creation is already pending.");
                return;
            }

            if (string.IsNullOrEmpty(_selectedClassID) || string.IsNullOrEmpty(_selectedRaceID))
            {
                Debug.Error("Cannot create character: Class or Race not selected.");
                return;
            }

            _creationRequestPending = true;
            Game.Shared.Networking.AccountEndpoint.Server_TryCreateCharacter(new Game.Shared.Persistence.NewCharacterData
            {
                FirstName = firstName,
                LastName = lastName,
                ClassID = _selectedClassID,
                RaceID = _selectedRaceID
            });
        }

        private void OnCharacterCreationResult(bool success, string characterGUID, bool rosterReady)
        {
            if (!ReferenceEquals(_instance, this) || !_creationRequestPending)
                return;

            if (!success)
            {
                _creationRequestPending = false;
                return;
            }

            if (!rosterReady)
            {
                HandleAcceptedCharacterCreationUnavailable(
                    "Character creation was persisted, but its created identity or refreshed roster is unavailable.");
                return;
            }

            if (!CharacterSelectionManager.TrySetCreatedCharacterSelection(characterGUID))
            {
                HandleAcceptedCharacterCreationUnavailable(
                    $"Character creation was persisted, but created character '{characterGUID}' could not be selected.");
                return;
            }

            // Unload the character creation screen 
            // and load the character selection screen, which should now have the new character in the list.
            AsyncOperation selectionLoadOperation;
            try
            {
                SceneManager.UnloadSceneAsync("CharacterCreation");
                selectionLoadOperation = SceneManager.LoadSceneAsync("CharacterSelection", LoadSceneMode.Additive);
            }
            catch (Exception exception)
            {
                FailCharacterSelectionTransition(exception.Message);
                return;
            }

            if (selectionLoadOperation == null)
            {
                FailCharacterSelectionTransition("Unity returned no load operation.");
                return;
            }

            UI.UI_Manager.Instance.HideWindow("CharacterCreation");
            UI.UI_Manager.Instance.ShowWindow("CharacterSelect");
        }

        private void HandleAcceptedCharacterCreationUnavailable(string reason)
        {
            Debug.Error(
                $"{reason} Reconnect is required before continuing; do not retry character creation.");
            if (ClientConnectionManager.Initialized && ClientConnectionManager.Instance.IsPreWorldConnected)
                ClientConnectionManager.Instance.LogoutToMainMenu();
        }

        private void FailCharacterSelectionTransition(string reason)
        {
            Debug.Error(
                $"Character creation was persisted, but loading Character Selection failed ({reason}). "
                + "Reconnect is required; do not retry character creation.");
            CharacterSelectionManager.EndCharacterPresentation();
            if (ClientConnectionManager.Initialized && ClientConnectionManager.Instance.IsPreWorldConnected)
                ClientConnectionManager.Instance.LogoutToMainMenu();
        }
    }
}
