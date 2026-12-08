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
        private const int MAX_INFO_ENTRIES = 3;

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
        [SerializeField] private RectTransform _fixedBodyContent;
        [SerializeField] private Transform _traitsContainer;
        [SerializeField] private UI_CC_RacialTraitEntry _traitEntryPrefab;
        [SerializeField] private TextMeshProUGUI _traitsEmptyState;
        [SerializeField] private Transform _heritagesContainer;
        [SerializeField] private UI_CC_RaceHeritageInfoEntry _heritageInfoEntryPrefab;
        [SerializeField] private TextMeshProUGUI _heritagesEmptyState;

        private readonly List<UI_CC_RaceHeritageInfoEntry> _heritageEntries = new();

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
            ClearHeritageEntries();
            if (_heritagesEmptyState != null)
            {
                _heritagesEmptyState.text = string.Empty;
                _heritagesEmptyState.gameObject.SetActive(false);
            }

            bool anyHeritageReferenceAssigned = _heritagesContainer != null ||
                _heritageInfoEntryPrefab != null || _heritagesEmptyState != null;
            bool hasCompleteHeritageReferences = _heritagesContainer != null &&
                _heritageInfoEntryPrefab != null && _heritagesEmptyState != null;
            if (anyHeritageReferenceAssigned && !hasCompleteHeritageReferences)
            {
                var missingReferences = new List<string>();
                if (_heritagesContainer == null) missingReferences.Add(nameof(_heritagesContainer));
                if (_heritageInfoEntryPrefab == null) missingReferences.Add(nameof(_heritageInfoEntryPrefab));
                if (_heritagesEmptyState == null) missingReferences.Add(nameof(_heritagesEmptyState));
                Debug.Error($"Race Info heritage references are incomplete; missing {string.Join(", ", missingReferences)}. Heritage rendering is skipped until all three references are assigned.");
            }
            if (hasCompleteHeritageReferences && !(_heritagesContainer is RectTransform))
                throw new InvalidOperationException("Race Info heritages container must use a RectTransform.");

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
                Refresh();
                if (_fixedBodyContent != null)
                    LayoutRebuilder.ForceRebuildLayoutImmediate(_fixedBodyContent);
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
                    if (traits.Count > MAX_INFO_ENTRIES)
                        Debug.Warning($"Race '{def.DefinitionID}' has {traits.Count} racial traits; only the first {MAX_INFO_ENTRIES} are displayed in Race Info.");
                    for (int i = 0; i < traits.Count && i < MAX_INFO_ENTRIES; i++)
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
                    for (int i = 0; i < traits.Count && i < MAX_INFO_ENTRIES; i++)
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

            if (hasCompleteHeritageReferences)
                BindHeritages(def);

            Refresh();
            if (_fixedBodyContent != null)
                LayoutRebuilder.ForceRebuildLayoutImmediate(_fixedBodyContent);
        }

        private void BindHeritages(RaceDefinition def)
        {
            IReadOnlyList<HeritageDescription> heritages = def.Heritages;
            if (heritages != null)
            {
                if (heritages.Count > MAX_INFO_ENTRIES)
                    Debug.Warning($"Race '{def.DefinitionID}' has {heritages.Count} heritages; only the first {MAX_INFO_ENTRIES} valid entries are displayed in Race Info.");

                for (int i = 0; i < heritages.Count && _heritageEntries.Count < MAX_INFO_ENTRIES; i++)
                {
                    HeritageDescription heritage = heritages[i];
                    if (heritage == null || string.IsNullOrWhiteSpace(heritage.Description))
                    {
                        Debug.Error($"Race '{def.DefinitionID}' has an invalid heritage at index {i}; omitting it from Race Info.");
                        continue;
                    }

                    UI_CC_RaceHeritageInfoEntry entry = Instantiate(_heritageInfoEntryPrefab, _heritagesContainer);
                    try
                    {
                        entry.Bind(heritage);
                        _heritageEntries.Add(entry);
                    }
                    catch
                    {
                        entry.gameObject.SetActive(false);
                        Destroy(entry.gameObject);
                        throw;
                    }
                }
            }

            _heritagesEmptyState.text = _heritageEntries.Count == 0 ? "No heritages authored" : string.Empty;
            _heritagesEmptyState.gameObject.SetActive(_heritageEntries.Count == 0);
        }

        private void ClearHeritageEntries()
        {
            foreach (UI_CC_RaceHeritageInfoEntry entry in _heritageEntries)
            {
                if (entry == null)
                    continue;

                entry.gameObject.SetActive(false);
                Destroy(entry.gameObject);
            }
            _heritageEntries.Clear();
        }
    }
}
