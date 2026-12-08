using System;
using Debug = Game.Shared.Utility.FormattedDebug;
using Game.Shared;
using Game.Shared.Data;
using UnityEngine;
using UnityEngine.UI;

namespace Game.Client.UI
{
    /// <summary>Displays in-session appearance choices for character creation.</summary>
    public sealed class UI_CC_AppearancePanel : MonoBehaviour
    {
        [SerializeField] private Image _illustrationImage;
        [SerializeField] private GameObject _illustrationPlaceholder;

        [SerializeField] private Button _maleButton;
        [SerializeField] private Button _femaleButton;
        [SerializeField] private GameObject _maleSelectionHighlight;
        [SerializeField] private GameObject _femaleSelectionHighlight;

        [SerializeField] private Button _bodyTypeButton;
        [SerializeField] private Button _hairButton;
        [SerializeField] private GameObject _bodyTypeSelectionHighlight;
        [SerializeField] private GameObject _hairSelectionHighlight;

        [SerializeField] private GameObject _bodyTypePlaceholderPanel;
        [SerializeField] private GameObject _hairPlaceholderPanel;

        private void Start()
        {
            if (_illustrationImage == null || _illustrationPlaceholder == null ||
                _maleButton == null || _femaleButton == null ||
                _maleSelectionHighlight == null || _femaleSelectionHighlight == null ||
                _bodyTypeButton == null || _hairButton == null ||
                _bodyTypeSelectionHighlight == null || _hairSelectionHighlight == null ||
                _bodyTypePlaceholderPanel == null || _hairPlaceholderPanel == null)
            {
                throw new InvalidOperationException(
                    "Appearance Selection requires illustration, sex button, category button, highlight and placeholder references.");
            }

            UI_CharacterCreationWindow window = UI_CharacterCreationWindow.Instance;
            if (window == null)
            {
                Debug.Error("Appearance Selection requires a character-creation window; open character creation through the normal startup flow.");
                OnRaceSelected(null);
                _maleSelectionHighlight.SetActive(false);
                _femaleSelectionHighlight.SetActive(false);
                _bodyTypeSelectionHighlight.SetActive(false);
                _hairSelectionHighlight.SetActive(false);
                _bodyTypePlaceholderPanel.SetActive(false);
                _hairPlaceholderPanel.SetActive(false);
                return;
            }

            _maleButton.onClick.AddListener(OnMaleSelected);
            _femaleButton.onClick.AddListener(OnFemaleSelected);
            _bodyTypeButton.onClick.AddListener(OnBodyTypeSelected);
            _hairButton.onClick.AddListener(OnHairSelected);
            window.onRaceSelected += OnRaceSelected;

            CharacterCreationManager manager = CharacterCreationManager.Instance;
            string raceID = manager != null && GameContentBootstrap.IsInitialized
                ? manager.GetCurrentRaceID() : null;
            OnRaceSelected(string.IsNullOrEmpty(raceID) ? null : RaceDefinitionLibrary.Instance.GetDefinition(raceID));
            RefreshSexSelection();
            OnBodyTypeSelected();
        }

        private void OnDestroy()
        {
            if (_maleButton != null) _maleButton.onClick.RemoveListener(OnMaleSelected);
            if (_femaleButton != null) _femaleButton.onClick.RemoveListener(OnFemaleSelected);
            if (_bodyTypeButton != null) _bodyTypeButton.onClick.RemoveListener(OnBodyTypeSelected);
            if (_hairButton != null) _hairButton.onClick.RemoveListener(OnHairSelected);
            if (UI_CharacterCreationWindow.Instance != null)
                UI_CharacterCreationWindow.Instance.onRaceSelected -= OnRaceSelected;
        }

        private void OnRaceSelected(RaceDefinition race)
        {
            if (race == null)
            {
                _illustrationImage.sprite = null;
                _illustrationImage.enabled = false;
                _illustrationPlaceholder.SetActive(false);
                return;
            }

            _illustrationImage.sprite = race.CreationIllustration;
            _illustrationImage.enabled = race.CreationIllustration != null;
            if (race.CreationIllustration != null)
                _illustrationImage.color = Color.white;
            _illustrationPlaceholder.SetActive(race.CreationIllustration == null);
        }

        private void OnMaleSelected()
        {
            CharacterCreationManager manager = CharacterCreationManager.Instance;
            if (manager != null && manager.SelectSex(CharacterSex.Male))
                RefreshSexSelection();
        }

        private void OnFemaleSelected()
        {
            CharacterCreationManager manager = CharacterCreationManager.Instance;
            if (manager != null && manager.SelectSex(CharacterSex.Female))
                RefreshSexSelection();
        }

        private void RefreshSexSelection()
        {
            CharacterCreationManager manager = CharacterCreationManager.Instance;
            CharacterSex sex = manager != null ? manager.GetSelectedSex() : CharacterSex.Unset;
            _maleSelectionHighlight.SetActive(sex == CharacterSex.Male);
            _femaleSelectionHighlight.SetActive(sex == CharacterSex.Female);
        }

        private void OnBodyTypeSelected()
        {
            _bodyTypeSelectionHighlight.SetActive(true);
            _hairSelectionHighlight.SetActive(false);
            _bodyTypePlaceholderPanel.SetActive(true);
            _hairPlaceholderPanel.SetActive(false);
        }

        private void OnHairSelected()
        {
            _bodyTypeSelectionHighlight.SetActive(false);
            _hairSelectionHighlight.SetActive(true);
            _bodyTypePlaceholderPanel.SetActive(false);
            _hairPlaceholderPanel.SetActive(true);
        }
    }
}
