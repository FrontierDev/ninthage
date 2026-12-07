using Debug = Game.Shared.Utility.FormattedDebug;
using Game.Shared.Data;
using TMPro;
using UnityEngine;
using UnityEngine.Serialization;
using UnityEngine.UI;

namespace Game.Client.UI
{
    /// <summary>
    /// Provides the client-side <c>UI_CC_RaceInfoPanel</c> implementation.
    /// </summary>
    public class UI_CC_RaceInfoPanel : UI_Panel
    {
        [Header("UI References")]
        [FormerlySerializedAs("raceNameText")]
        [SerializeField] private TextMeshProUGUI _raceNameText;
        [FormerlySerializedAs("raceDescriptionText")]
        [SerializeField] private TextMeshProUGUI _raceDescriptionText;
        [FormerlySerializedAs("raceIconImage")]
        [SerializeField] private Image _raceIconImage;
        [SerializeField] private TextMeshProUGUI _homelandText;
        [SerializeField] private TextMeshProUGUI _cultureText;
        [SerializeField] private Image _creationIllustrationImage;
        [SerializeField] private GameObject _creationIllustrationPlaceholder;
        [SerializeField] private GameObject _iconPlaceholder;
        [SerializeField] private ScrollRect _bodyScrollRect;

        private void Start()
        {
            UI_CharacterCreationWindow.Instance.onRaceSelected += OnRaceSelected;
        }

        private void OnDestroy()
        {
            if (UI_CharacterCreationWindow.Instance != null)
                UI_CharacterCreationWindow.Instance.onRaceSelected -= OnRaceSelected;
        }

        private void OnRaceSelected(RaceDefinition def)
        {
            if (def == null)
            {
                _raceNameText.text = string.Empty;
                _raceDescriptionText.text = string.Empty;
                _homelandText.text = string.Empty;
                _cultureText.text = string.Empty;
                _raceIconImage.sprite = null;
                _raceIconImage.enabled = false;
                _creationIllustrationImage.sprite = null;
                _creationIllustrationImage.enabled = false;
                _iconPlaceholder.SetActive(false);
                _creationIllustrationPlaceholder.SetActive(false);
                _bodyScrollRect.verticalNormalizedPosition = 1f;
                return;
            }

            _raceNameText.text = def.DisplayName;
            _raceDescriptionText.text = def.Description ?? string.Empty;
            _raceIconImage.sprite = def.Icon;
            _raceIconImage.enabled = def.Icon != null;
            _iconPlaceholder.SetActive(def.Icon == null);
            _homelandText.text = string.IsNullOrWhiteSpace(def.Homeland) ? "Not authored" : def.Homeland;
            _cultureText.text = string.IsNullOrWhiteSpace(def.Culture) ? "Not authored" : def.Culture;
            _creationIllustrationImage.sprite = def.CreationIllustration;
            _creationIllustrationImage.enabled = def.CreationIllustration != null;
            _creationIllustrationPlaceholder.SetActive(def.CreationIllustration == null);
            _bodyScrollRect.verticalNormalizedPosition = 1f;
            Refresh();
        }
    }
}
