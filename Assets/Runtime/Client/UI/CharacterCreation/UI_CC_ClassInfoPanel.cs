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
    /// Provides the client-side <c>UI_CC_ClassInfoPanel</c> implementation.
    /// </summary>
    public class UI_CC_ClassInfoPanel : UI_Panel
    {
        private const int MAX_INFO_ENTRIES = 3;

        [Header("UI References")]
        [FormerlySerializedAs("classNameText")]
        [SerializeField] private TextMeshProUGUI _classNameText;
        [FormerlySerializedAs("classDescriptionText")]
        [SerializeField] private TextMeshProUGUI _classDescriptionText;
        [FormerlySerializedAs("classIconImage")]
        [SerializeField] private Image _classIconImage;
        [SerializeField] private TextMeshProUGUI _rolesText;
        [SerializeField] private TextMeshProUGUI _strengthsText;
        [SerializeField] private TextMeshProUGUI _armorWeightText;
        [SerializeField] private TextMeshProUGUI _weaponTypesText;
        [SerializeField] private Transform _sampleSpellsContainer;
        [SerializeField] private UI_CC_SampleSpellEntry _sampleSpellEntryPrefab;
        [SerializeField] private TextMeshProUGUI _sampleSpellsEmptyText;
        [SerializeField] private Transform _specialisationsContainer;
        [SerializeField] private UI_CC_ClassSpecialisationEntry _specialisationEntryPrefab;
        [SerializeField] private TextMeshProUGUI _specialisationsEmptyText;
        [SerializeField] private GameObject _iconPlaceholder;
        [SerializeField] private RectTransform _fixedBodyContent;
        [SerializeField] private Image _creationIllustrationImage;
        [SerializeField] private GameObject _creationIllustrationPlaceholder;

        private readonly List<UI_CC_SampleSpellEntry> _sampleSpellEntries = new();
        private readonly List<UI_CC_ClassSpecialisationEntry> _specialisationEntries = new();

        private void Start()
        {
            UI_CharacterCreationWindow.Instance.onClassSelected += OnClassSelected;
        }

        private void OnDestroy()
        {
            if (UI_CharacterCreationWindow.Instance != null)
                UI_CharacterCreationWindow.Instance.onClassSelected -= OnClassSelected;
        }

        private void OnClassSelected(ClassDefinition def)
        {
            ClearSampleSpellEntries();
            ClearSpecialisationEntries();
            ClearAvailablePresentationValues();

            bool anyIllustrationReferenceAssigned = _creationIllustrationImage != null ||
                _creationIllustrationPlaceholder != null;
            bool hasCompleteIllustrationReferences = _creationIllustrationImage != null &&
                _creationIllustrationPlaceholder != null;
            if (anyIllustrationReferenceAssigned && !hasCompleteIllustrationReferences)
            {
                string missingReference = _creationIllustrationImage == null
                    ? nameof(_creationIllustrationImage)
                    : nameof(_creationIllustrationPlaceholder);
                Debug.Error($"Class Info illustration references are incomplete; missing {missingReference}. Illustration rendering is skipped until both references are assigned.");
            }

            bool anySpecialisationReferenceAssigned = _specialisationsContainer != null ||
                _specialisationEntryPrefab != null || _specialisationsEmptyText != null;
            bool hasCompleteSpecialisationReferences = _specialisationsContainer != null &&
                _specialisationEntryPrefab != null && _specialisationsEmptyText != null;
            if (anySpecialisationReferenceAssigned && !hasCompleteSpecialisationReferences)
            {
                var missingReferences = new List<string>();
                if (_specialisationsContainer == null) missingReferences.Add(nameof(_specialisationsContainer));
                if (_specialisationEntryPrefab == null) missingReferences.Add(nameof(_specialisationEntryPrefab));
                if (_specialisationsEmptyText == null) missingReferences.Add(nameof(_specialisationsEmptyText));
                Debug.Error($"Class Info specialisation references are incomplete; missing {string.Join(", ", missingReferences)}. Specialisation rendering is skipped until all three references are assigned.");
            }

            bool anyPresentationReferenceAssigned = _rolesText != null || _strengthsText != null ||
                _armorWeightText != null || _weaponTypesText != null ||
                _sampleSpellsContainer != null || _sampleSpellEntryPrefab != null ||
                _sampleSpellsEmptyText != null || _iconPlaceholder != null;
            bool hasCompletePresentationReferences = _rolesText != null && _strengthsText != null &&
                _armorWeightText != null && _weaponTypesText != null &&
                _sampleSpellsContainer != null && _sampleSpellEntryPrefab != null &&
                _sampleSpellsEmptyText != null && _iconPlaceholder != null;

            if (anyPresentationReferenceAssigned && !hasCompletePresentationReferences)
            {
                var missingReferences = new List<string>();
                if (_rolesText == null) missingReferences.Add(nameof(_rolesText));
                if (_strengthsText == null) missingReferences.Add(nameof(_strengthsText));
                if (_armorWeightText == null) missingReferences.Add(nameof(_armorWeightText));
                if (_weaponTypesText == null) missingReferences.Add(nameof(_weaponTypesText));
                if (_sampleSpellsContainer == null) missingReferences.Add(nameof(_sampleSpellsContainer));
                if (_sampleSpellEntryPrefab == null) missingReferences.Add(nameof(_sampleSpellEntryPrefab));
                if (_sampleSpellsEmptyText == null) missingReferences.Add(nameof(_sampleSpellsEmptyText));
                if (_iconPlaceholder == null) missingReferences.Add(nameof(_iconPlaceholder));
                Debug.Error($"Class Info presentation references are incomplete; missing {string.Join(", ", missingReferences)}. Dynamic rendering is skipped until all eight references are assigned.");
            }

            if (def == null)
            {
                if (hasCompleteIllustrationReferences)
                {
                    _creationIllustrationImage.sprite = null;
                    _creationIllustrationImage.enabled = false;
                    _creationIllustrationPlaceholder.SetActive(false);
                }

                _classNameText.text = string.Empty;
                _classDescriptionText.text = string.Empty;
                _classIconImage.sprite = null;
                _classIconImage.enabled = false;
                if (_rolesText != null) _rolesText.text = string.Empty;
                if (_strengthsText != null) _strengthsText.text = string.Empty;
                if (_armorWeightText != null) _armorWeightText.text = string.Empty;
                if (_weaponTypesText != null) _weaponTypesText.text = string.Empty;
                if (_sampleSpellsEmptyText != null)
                {
                    _sampleSpellsEmptyText.text = string.Empty;
                    _sampleSpellsEmptyText.gameObject.SetActive(false);
                }
                if (_iconPlaceholder != null)
                    _iconPlaceholder.SetActive(false);
                return;
            }

            if (hasCompleteIllustrationReferences)
            {
                _creationIllustrationImage.sprite = def.CreationIllustration;
                _creationIllustrationImage.enabled = def.CreationIllustration != null;
                if (def.CreationIllustration != null)
                    _creationIllustrationImage.color = Color.white;
                _creationIllustrationPlaceholder.SetActive(def.CreationIllustration == null);
            }

            _classNameText.text = def.DisplayName;
            _classDescriptionText.text = def.Description ?? string.Empty;
            _classIconImage.sprite = def.Icon;
            _classIconImage.enabled = def.Icon != null;
            if (def.Icon != null)
                _classIconImage.color = Color.white;
            if (hasCompletePresentationReferences)
                _iconPlaceholder.SetActive(def.Icon == null);

            if (anyPresentationReferenceAssigned && !hasCompletePresentationReferences)
            {
                Refresh();
                return;
            }

            if (hasCompletePresentationReferences)
            {
                if (!(_sampleSpellsContainer is RectTransform))
                    throw new InvalidOperationException("Class Info sample-spells container must use a RectTransform.");

                BindCreationPresentation(def);
            }

            Refresh();
            if (_fixedBodyContent != null)
                LayoutRebuilder.ForceRebuildLayoutImmediate(_fixedBodyContent);
        }

        private void BindCreationPresentation(ClassDefinition def)
        {
            var roleLabels = new List<string>();
            var roles = def.CreationRoles;
            var seenRoles = new HashSet<ClassCreationRole>();
            for (int i = 0; i < roles.Count; i++)
            {
                ClassCreationRole role = roles[i];
                if (!Enum.IsDefined(typeof(ClassCreationRole), role) || !seenRoles.Add(role))
                {
                    Debug.Error($"Class '{def.DefinitionID}' has an invalid or duplicate creation role at index {i}; omitting it from Class Info.");
                    continue;
                }

                roleLabels.Add(role switch
                {
                    ClassCreationRole.Tank => "Tank",
                    ClassCreationRole.Healer => "Healer",
                    ClassCreationRole.RangedDamage => "Ranged Damage",
                    ClassCreationRole.MeleeDamage => "Melee Damage",
                    _ => string.Empty
                });
            }
            _rolesText.text = roleLabels.Count == 0 ? "Not authored" : string.Join(" / ", roleLabels);

            var strengthLines = new List<string>();
            var strengths = def.Strengths;
            if (strengths.Count > MAX_INFO_ENTRIES)
                Debug.Warning($"Class '{def.DefinitionID}' has {strengths.Count} strengths; additional authored strengths are not displayed in Class Info.");
            for (int i = 0; i < strengths.Count && strengthLines.Count < MAX_INFO_ENTRIES; i++)
            {
                if (string.IsNullOrWhiteSpace(strengths[i]))
                {
                    Debug.Error($"Class '{def.DefinitionID}' has a blank strength at index {i}; omitting it from Class Info.");
                    continue;
                }

                strengthLines.Add($"• {strengths[i]}");
            }
            _strengthsText.text = strengthLines.Count == 0 ? "No strengths authored" : string.Join("\n", strengthLines);

            ItemArmorWeightClass armor = def.PrimaryArmorWeight;
            _armorWeightText.text = !Enum.IsDefined(typeof(ItemArmorWeightClass), armor) || armor == ItemArmorWeightClass.Cosmetic
                ? "Not authored"
                : armor.ToString();

            var weaponLabels = new List<string>();
            var weaponTypes = def.WeaponTypes;
            for (int i = 0; i < weaponTypes.Count; i++)
            {
                if (!Enum.IsDefined(typeof(ItemWeaponType), weaponTypes[i]))
                {
                    Debug.Error($"Class '{def.DefinitionID}' has an undefined weapon type at index {i}; omitting it from Class Info.");
                    continue;
                }
                weaponLabels.Add(weaponTypes[i].ToString());
            }
            _weaponTypesText.text = weaponLabels.Count == 0 ? "None authored" : string.Join(" / ", weaponLabels);

            BindSampleSpells(def);
            if (_specialisationsContainer != null && _specialisationEntryPrefab != null &&
                _specialisationsEmptyText != null)
            {
                if (!(_specialisationsContainer is RectTransform))
                    throw new InvalidOperationException("Class Info specialisations container must use a RectTransform.");

                BindSpecialisations(def);
            }
        }

        private void BindSpecialisations(ClassDefinition def)
        {
            IReadOnlyList<ClassSpecialisation> specialisations = def.Specialisations;
            if (specialisations.Count > MAX_INFO_ENTRIES)
                Debug.Warning($"Class '{def.DefinitionID}' has {specialisations.Count} specialisations; only the first {MAX_INFO_ENTRIES} are displayed in Class Info.");
            for (int i = 0; i < specialisations.Count && i < MAX_INFO_ENTRIES; i++)
            {
                ClassSpecialisation specialisation = specialisations[i];
                if (string.IsNullOrWhiteSpace(specialisation.name))
                {
                    Debug.Error($"Class '{def.DefinitionID}' has a blank specialisation name at index {i}; omitting it from Class Info.");
                    continue;
                }

                UI_CC_ClassSpecialisationEntry entry = Instantiate(_specialisationEntryPrefab, _specialisationsContainer);
                try
                {
                    entry.Bind(specialisation);
                    _specialisationEntries.Add(entry);
                }
                catch
                {
                    entry.gameObject.SetActive(false);
                    Destroy(entry.gameObject);
                    throw;
                }
            }

            _specialisationsEmptyText.text = _specialisationEntries.Count == 0 ? "No specialisations authored" : string.Empty;
            _specialisationsEmptyText.gameObject.SetActive(_specialisationEntries.Count == 0);
        }

        private void BindSampleSpells(ClassDefinition def)
        {
            IReadOnlyList<SpellDefinition> sampleSpells = def.SampleSpells;
            if (sampleSpells.Count > MAX_INFO_ENTRIES)
                Debug.Warning($"Class '{def.DefinitionID}' has {sampleSpells.Count} sample spells; only the first {MAX_INFO_ENTRIES} are displayed in Class Info.");
            var seenSpells = new HashSet<SpellDefinition>();
            int renderedCount = 0;
            for (int i = 0; i < sampleSpells.Count && i < MAX_INFO_ENTRIES; i++)
            {
                SpellDefinition spell = sampleSpells[i];
                bool isClassSpell = spell != null && def.ClassSpellList != null &&
                    def.ClassSpellList.Exists(classSpell => classSpell.spell == spell);
                if (spell == null || !seenSpells.Add(spell) || !isClassSpell)
                {
                    Debug.Error($"Class '{def.DefinitionID}' has an invalid sample spell reference at index {i}; omitting it from Class Info.");
                    continue;
                }

                UI_CC_SampleSpellEntry entry = Instantiate(_sampleSpellEntryPrefab, _sampleSpellsContainer);
                try
                {
                    entry.Bind(spell);
                    _sampleSpellEntries.Add(entry);
                    renderedCount++;
                }
                catch
                {
                    entry.gameObject.SetActive(false);
                    Destroy(entry.gameObject);
                    throw;
                }
            }

            _sampleSpellsEmptyText.text = renderedCount == 0 ? "No sample spells authored" : string.Empty;
            _sampleSpellsEmptyText.gameObject.SetActive(renderedCount == 0);
        }

        private void ClearSampleSpellEntries()
        {
            for (int i = _sampleSpellEntries.Count - 1; i >= 0; i--)
            {
                UI_CC_SampleSpellEntry entry = _sampleSpellEntries[i];
                if (entry == null)
                    continue;

                entry.gameObject.SetActive(false);
                Destroy(entry.gameObject);
            }
            _sampleSpellEntries.Clear();
        }

        private void ClearAvailablePresentationValues()
        {
            if (_rolesText != null) _rolesText.text = string.Empty;
            if (_strengthsText != null) _strengthsText.text = string.Empty;
            if (_armorWeightText != null) _armorWeightText.text = string.Empty;
            if (_weaponTypesText != null) _weaponTypesText.text = string.Empty;
            if (_sampleSpellsEmptyText != null)
            {
                _sampleSpellsEmptyText.text = string.Empty;
                _sampleSpellsEmptyText.gameObject.SetActive(false);
            }
            if (_specialisationsEmptyText != null)
            {
                _specialisationsEmptyText.text = string.Empty;
                _specialisationsEmptyText.gameObject.SetActive(false);
            }
        }

        private void ClearSpecialisationEntries()
        {
            for (int i = _specialisationEntries.Count - 1; i >= 0; i--)
            {
                UI_CC_ClassSpecialisationEntry entry = _specialisationEntries[i];
                if (entry == null)
                    continue;

                entry.gameObject.SetActive(false);
                Destroy(entry.gameObject);
            }
            _specialisationEntries.Clear();
        }
    }
}
