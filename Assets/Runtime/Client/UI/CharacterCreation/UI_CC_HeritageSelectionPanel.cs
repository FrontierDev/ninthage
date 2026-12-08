using System;
using System.Collections.Generic;
using Debug = Game.Shared.Utility.FormattedDebug;
using Game.Shared;
using Game.Shared.Data;
using TMPro;
using UnityEngine;

namespace Game.Client.UI
{
    /// <summary>Displays the current race's cosmetic heritage choices.</summary>
    public sealed class UI_CC_HeritageSelectionPanel : MonoBehaviour
    {
        [SerializeField] private RectTransform _entriesContainer;
        [SerializeField] private UI_CC_HeritageEntry _entryPrefab;
        [SerializeField] private TextMeshProUGUI _titleText;
        [SerializeField] private TextMeshProUGUI _descriptionText;
        [SerializeField] private TextMeshProUGUI _emptyStateText;

        private readonly List<UI_CC_HeritageEntry> _entries = new();

        private void Start()
        {
            if (_entriesContainer == null || _entryPrefab == null ||
                _descriptionText == null || _emptyStateText == null)
            {
                throw new InvalidOperationException(
                    "Heritage Selection requires an entries container, entry prefab, description text and empty-state text.");
            }

            UI_CharacterCreationWindow window = UI_CharacterCreationWindow.Instance;
            if (window == null)
            {
                Debug.Error("Heritage Selection requires a character-creation window; open character creation through the normal startup flow.");
                OnRaceSelected(null);
                if (_titleText != null) _titleText.text = string.Empty;
                _descriptionText.text = string.Empty;
                return;
            }

            window.onRaceSelected += OnRaceSelected;
            CharacterCreationManager manager = CharacterCreationManager.Instance;
            if (manager == null || !GameContentBootstrap.IsInitialized)
            {
                if (manager == null)
                    Debug.Error("Heritage Selection requires CharacterCreationManager; open character creation through the normal startup flow.");
                else
                    Debug.Error("Character Creation UI was shown before required content was published; launch through the normal bootstrap flow.");
                OnRaceSelected(null);
                return;
            }

            string raceID = manager.GetCurrentRaceID();
            OnRaceSelected(string.IsNullOrEmpty(raceID) ? null : RaceDefinitionLibrary.Instance.GetDefinition(raceID));
        }

        private void OnDestroy()
        {
            if (UI_CharacterCreationWindow.Instance != null)
                UI_CharacterCreationWindow.Instance.onRaceSelected -= OnRaceSelected;
        }

        private void OnRaceSelected(RaceDefinition race)
        {
            foreach (UI_CC_HeritageEntry entry in _entries)
            {
                entry.gameObject.SetActive(false);
                Destroy(entry.gameObject);
            }
            _entries.Clear();

            IReadOnlyList<HeritageDescription> heritages = race != null ? race.Heritages : null;
            if (heritages != null)
            {
                for (int i = 0; i < heritages.Count; i++)
                {
                    UI_CC_HeritageEntry entry = Instantiate(_entryPrefab, _entriesContainer);
                    entry.Initialize(heritages[i], i, OnHeritageSelected);
                    _entries.Add(entry);
                }
            }

            _emptyStateText.text = _entries.Count == 0 ? "No heritages authored" : string.Empty;
            _emptyStateText.gameObject.SetActive(_entries.Count == 0);
            RefreshSelection();
        }

        private void OnHeritageSelected(int index)
        {
            CharacterCreationManager manager = CharacterCreationManager.Instance;
            if (manager != null && manager.SelectHeritage(index))
                RefreshSelection();
        }

        private void RefreshSelection()
        {
            CharacterCreationManager manager = CharacterCreationManager.Instance;
            if (manager == null || !GameContentBootstrap.IsInitialized)
            {
                foreach (UI_CC_HeritageEntry entry in _entries)
                    entry.SetSelected(false);
                if (_titleText != null)
                    _titleText.text = string.Empty;
                _descriptionText.text = _entries.Count > 0 ? "Select a heritage" : string.Empty;
                return;
            }

            int selectedIndex = manager.GetSelectedHeritageIndex();
            for (int i = 0; i < _entries.Count; i++)
                _entries[i].SetSelected(i == selectedIndex);

            HeritageDescription selected = manager.GetSelectedHeritage();
            if (_titleText != null)
                _titleText.text = selected == null ? string.Empty :
                    (string.IsNullOrWhiteSpace(selected.Title) ? "Title not authored" : selected.Title);
            _descriptionText.text = selected != null ? selected.Description :
                (_entries.Count > 0 ? "Select a heritage" : string.Empty);
        }
    }
}
