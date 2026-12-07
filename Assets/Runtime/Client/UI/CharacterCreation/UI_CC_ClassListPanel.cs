using ClassDefinitionLibrary = Game.Shared.Data.ClassDefinitionLibrary;
using Debug = Game.Shared.Utility.FormattedDebug;
using Game.Shared.Data;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Serialization;

namespace Game.Client.UI
{
    /// <summary>
    /// Provides the client-side <c>UI_CC_ClassListPanel</c> implementation.
    /// </summary>
    public class UI_CC_ClassListPanel : UI_Panel, IListPanel
    {
        [Header("Character List Settings")]
        [FormerlySerializedAs("contentContainer")]
        [SerializeField] private GameObject _contentContainer;
        [FormerlySerializedAs("entryPrefab")]
        [SerializeField] private GameObject _entryPrefab;
        GameObject IListPanel.contentContainer => _contentContainer;
        GameObject IListPanel.entryPrefab => _entryPrefab;

        private ClassDefinitionLibrary _classDefinitionLibrary;

        /// <summary>
        /// Gets the current list entries.
        /// </summary>
        public List<UI_ListEntry> currentEntries { get; set; } = new();

        private void Initialize()
        {
            if (_classDefinitionLibrary != null)
                return;

            _classDefinitionLibrary = ClassDefinitionLibrary.Instance;
            PopulateList();
            UI_CharacterCreationWindow.Instance.onClassSelected += OnClassSelected;
            UI_CharacterCreationWindow.Instance.onRaceSelected += OnRaceSelected;
        }

        private void OnDestroy()
        {
            if (_classDefinitionLibrary != null &&
                UI_CharacterCreationWindow.Instance != null)
            {
                UI_CharacterCreationWindow.Instance.onClassSelected -= OnClassSelected;
                UI_CharacterCreationWindow.Instance.onRaceSelected -= OnRaceSelected;
            }
        }

        /// <inheritdoc/>
        public override void Refresh()
        {
            PopulateList(true);
        }

        /// <inheritdoc/>
        public override void Show()
        {
            Initialize();
            base.Show();
        }

        /// <summary>
        /// Executes the client-side <c>PopulateList</c> operation.
        /// </summary>
        public void PopulateList(bool forceClear = false)
        {
            if (forceClear)
            {
                ((IListPanel)this).ClearList();
                currentEntries.Clear();
            }

            CharacterCreationManager manager = CharacterCreationManager.Instance;
            if (manager == null || string.IsNullOrEmpty(manager.GetCurrentRaceID()))
                return;

            RaceDefinition race = RaceDefinitionLibrary.Instance.GetDefinition(manager.GetCurrentRaceID());
            if (race == null)
            {
                Debug.Error($"Cannot populate classes for unknown race '{manager.GetCurrentRaceID()}'.");
                return;
            }

            int _index = 0;
            foreach (var classDef in _classDefinitionLibrary.GetAllDefinitions())
            {
                if (!race.AllowsClass(classDef))
                    continue;

                var entryObj = GameObject.Instantiate(_entryPrefab, _contentContainer.transform);
                var entry = entryObj.GetComponent<UI_ListEntry>() as UI_CC_ClassListEntry;
                if (entry == null)
                {
                    Debug.Error("Entry prefab does not have a UI_ListEntry component");
                    continue;
                }

                entry.Initialize(classDef, _index);
                entry.Register(this);
                if (classDef.DefinitionID == manager.GetCurrentClassID())
                    entry.Focus();
                _index++;
            }
        }

        private void OnClassSelected(ClassDefinition def)
        {
            UI_CharacterCreationWindow.Instance.RefreshStage();
        }

        private void OnRaceSelected(RaceDefinition def)
        {
            int entryIndex = 0;
            if (def != null)
            {
                foreach (ClassDefinition classDefinition in _classDefinitionLibrary.GetAllDefinitions())
                {
                    if (!def.AllowsClass(classDefinition))
                        continue;

                    if (entryIndex >= currentEntries.Count ||
                        currentEntries[entryIndex] is not UI_CC_ClassListEntry entry ||
                        !object.ReferenceEquals(entry.classDefinition, classDefinition))
                    {
                        PopulateList(true);
                        return;
                    }
                    entryIndex++;
                }
            }

            if (entryIndex == currentEntries.Count)
                return;
            PopulateList(true);
        }
    }
}
