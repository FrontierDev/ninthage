using ClassDefinitionLibrary = Game.Shared.Data.ClassDefinitionLibrary;
using Debug = Game.Shared.Utility.FormattedDebug;
using Game.Shared;
using Game.Shared.Data;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Serialization;

namespace Game.Client.UI
{
    /// <summary>
    /// Provides the client-side <c>UI_CC_RaceListPanel</c> implementation.
    /// </summary>
    public class UI_CC_RaceListPanel : UI_Panel, IListPanel
    {
        [Header("Race List Settings")]
        [FormerlySerializedAs("contentContainer")]
        [SerializeField] private GameObject _contentContainer;
        [FormerlySerializedAs("entryPrefab")]
        [SerializeField] private GameObject _entryPrefab;
        GameObject IListPanel.contentContainer => _contentContainer;
        GameObject IListPanel.entryPrefab => _entryPrefab;

        private RaceDefinitionLibrary _raceDefinitionLibrary;

        /// <summary>
        /// Gets the current list entries.
        /// </summary>
        public List<UI_ListEntry> currentEntries { get; set; } = new();

        private void Initialize()
        {
            if (_raceDefinitionLibrary != null)
                return;

            if (!GameContentBootstrap.IsInitialized)
            {
                Debug.Error("Character Creation UI was shown before required content was published; launch through the normal bootstrap flow.");
                return;
            }

            _raceDefinitionLibrary = RaceDefinitionLibrary.Instance;
            PopulateList();
            UI_CharacterCreationWindow.Instance.onRaceSelected += OnRaceSelected;
        }

        private void OnDestroy()
        {
            if (_raceDefinitionLibrary != null &&
                UI_CharacterCreationWindow.Instance != null)
            {
                UI_CharacterCreationWindow.Instance.onRaceSelected -= OnRaceSelected;
            }
        }

        /// <inheritdoc/>
        public override void Show()
        {
            Initialize();
            base.Show();
        }

        /// <inheritdoc/>
        public override void Refresh()
        {
            PopulateList(true);
        }

        /// <summary>
        /// Executes the client-side <c>PopulateList</c> operation.
        /// </summary>
        public void PopulateList(bool forceClear = false)
        {
            if (_raceDefinitionLibrary == null)
            {
                Debug.Error("Cannot populate the Race List before initialization; launch Character Creation through the normal bootstrap flow.");
                return;
            }

            if (forceClear) ((IListPanel)this).ClearList();

            int _index = 0;
            foreach (var raceDef in _raceDefinitionLibrary.GetAllDefinitions())
            {
                if (raceDef == null || !raceDef.IsPlayable)
                    continue;

                var entryObj = GameObject.Instantiate(_entryPrefab, _contentContainer.transform);
                var entry = entryObj.GetComponent<UI_ListEntry>() as UI_CC_RaceListEntry;
                if (entry == null)
                {
                    Debug.Error("Entry prefab does not have a UI_ListEntry component");
                    continue;
                }

                entry.Initialize(raceDef, _index);
                entry.Register(this);
                _index++;
            }
        }

        private void OnRaceSelected(RaceDefinition def)
        {
            UI_CharacterCreationWindow.Instance.RefreshStage();
        }
    }
}
