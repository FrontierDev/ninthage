using Debug = Game.Shared.Utility.FormattedDebug;
using Game.Client.UI.CharacterCreation;
using Game.Shared.Data;
using System;
using System.Collections.Generic;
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
        [SerializeField] private Transform _traitsContainer;
        [SerializeField] private UI_CC_RacialTraitEntry _traitEntryPrefab;
        [SerializeField] private TextMeshProUGUI _traitsEmptyState;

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
            bool anyTraitReferenceAssigned = _traitsContainer != null ||
                                             _traitEntryPrefab != null ||
                                             _traitsEmptyState != null;
            bool hasCompleteTraitReferences = _traitsContainer != null &&
                                              _traitEntryPrefab != null &&
                                              _traitsEmptyState != null;
            if (anyTraitReferenceAssigned && !hasCompleteTraitReferences)
                throw new InvalidOperationException("Race Info racial-trait references must be assigned together.");

            if (hasCompleteTraitReferences && !(_traitsContainer is RectTransform))
                throw new InvalidOperationException("Race Info traits container must use a RectTransform.");

            if (hasCompleteTraitReferences)
            {
                for (int i = _traitsContainer.childCount - 1; i >= 0; i--)
                {
                    Transform child = _traitsContainer.GetChild(i);
                    if (child.GetComponent<UI_CC_RacialTraitEntry>() == null)
                        continue;

                    child.gameObject.SetActive(false);
                    Destroy(child.gameObject);
                }

                _traitsEmptyState.text = string.Empty;
                _traitsEmptyState.gameObject.SetActive(false);
            }

            if (def == null)
            {
                _raceNameText.text = string.Empty;
                _raceDescriptionText.text = string.Empty;
                _raceIconImage.sprite = null;
                _raceIconImage.enabled = false;
                if (_homelandText != null)
                    _homelandText.text = string.Empty;
                if (_cultureText != null)
                    _cultureText.text = string.Empty;
                if (_creationIllustrationImage != null)
                {
                    _creationIllustrationImage.sprite = null;
                    _creationIllustrationImage.enabled = false;
                }
                if (_iconPlaceholder != null)
                    _iconPlaceholder.SetActive(false);
                if (_creationIllustrationPlaceholder != null)
                    _creationIllustrationPlaceholder.SetActive(false);
                if (_bodyScrollRect != null)
                    _bodyScrollRect.verticalNormalizedPosition = 1f;
                return;
            }

            _raceNameText.text = def.DisplayName;
            _raceDescriptionText.text = def.Description ?? string.Empty;
            _raceIconImage.sprite = def.Icon;
            _raceIconImage.enabled = def.Icon != null;
            if (_iconPlaceholder != null)
                _iconPlaceholder.SetActive(def.Icon == null);
            if (_homelandText != null)
                _homelandText.text = string.IsNullOrWhiteSpace(def.Homeland) ? "Not authored" : def.Homeland;
            if (_cultureText != null)
                _cultureText.text = string.IsNullOrWhiteSpace(def.Culture) ? "Not authored" : def.Culture;
            if (_creationIllustrationImage != null)
            {
                _creationIllustrationImage.sprite = def.CreationIllustration;
                _creationIllustrationImage.enabled = def.CreationIllustration != null;
            }
            if (_creationIllustrationPlaceholder != null)
                _creationIllustrationPlaceholder.SetActive(def.CreationIllustration == null);

            if (hasCompleteTraitReferences)
            {
                IReadOnlyList<RacialTraitDescription> traits = def.RacialTraits;
                if (traits == null || traits.Count == 0)
                {
                    _traitsEmptyState.text = "No racial traits authored";
                    _traitsEmptyState.gameObject.SetActive(true);
                }
                else
                {
                    for (int i = 0; i < traits.Count; i++)
                    {
                        RacialTraitDescription trait = traits[i];
                        if (trait == null ||
                            string.IsNullOrWhiteSpace(trait.Title) ||
                            string.IsNullOrWhiteSpace(trait.Description))
                        {
                            throw new InvalidOperationException(
                                $"Race '{def.DefinitionID}' has an invalid racial trait at index {i}.");
                        }
                    }

                    _traitsEmptyState.gameObject.SetActive(false);
                    for (int i = 0; i < traits.Count; i++)
                    {
                        UI_CC_RacialTraitEntry entry = Instantiate(_traitEntryPrefab, _traitsContainer);
                        try
                        {
                            entry.Bind(traits[i]);
                        }
                        catch
                        {
                            Destroy(entry.gameObject);
                            throw;
                        }
                    }
                }
            }

            Refresh();
            if (_bodyScrollRect != null)
            {
                if (hasCompleteTraitReferences && _bodyScrollRect.content != null)
                    LayoutRebuilder.ForceRebuildLayoutImmediate(_bodyScrollRect.content);

                _bodyScrollRect.verticalNormalizedPosition = 1f;
            }
        }
    }
}
