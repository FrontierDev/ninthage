using Debug = Game.Shared.Utility.FormattedDebug;
using Game.Shared.Data;
using TMPro;
using Unity.Entities.UniversalDelegates;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Serialization;
using UnityEngine.UI;

namespace Game.Client.UI
{
    /// <summary>
    /// Provides the client-side <c>UI_CC_RaceListEntry</c> implementation.
    /// </summary>
    public sealed class UI_CC_RaceListEntry : UI_ListEntry<RaceDefinition>
    {
        [FormerlySerializedAs("raceIconImage")]
        [SerializeField] private Image _raceIconImage;
        [SerializeField] private GameObject _selectionHighlight;

        /// <summary>
        /// Stores the <c>raceDefinition</c> value.
        /// </summary>
        public RaceDefinition raceDefinition;
        private int _index;

        /// <inheritdoc/>
        public override void Initialize(RaceDefinition _raceDefinition, int _index)
        {
            this._index = _index;
            raceDefinition = _raceDefinition;
            _raceIconImage.sprite = raceDefinition.Icon;

            UI_CharacterCreationWindow.Instance.onRaceSelected += OnRaceSelected;
        }

        private void OnDestroy()
        {
            if (UI_CharacterCreationWindow.Instance != null)
                UI_CharacterCreationWindow.Instance.onRaceSelected -= OnRaceSelected;
        }

        /// <summary>
        /// Handles the <c>OnRaceSelected</c> callback.
        /// </summary>
        public void OnRaceSelected(RaceDefinition def)
        {
            // Focus the selected entry and unfocus others.
            if (def != null && def.DefinitionID == raceDefinition.DefinitionID) Focus();
            else Unfocus();
        }

        /// <inheritdoc/>
        public override void OnClick(PointerEventData eventData)
        {
            CharacterCreationManager.Instance.SelectRace(raceDefinition);
            // Passes to creation manager before updating the UI.
            base.OnClick(eventData); // Play SFX if assigned in the inspector.
        }

        /// <inheritdoc/>
        public override void OnPointerEnter(PointerEventData eventData)
        {
            base.OnPointerEnter(eventData);
        }

        /// <inheritdoc/>
        public override void OnPointerExit(PointerEventData eventData)
        {
            base.OnPointerExit(eventData);
        }

        /// <inheritdoc/>
        public override void Focus()
        {
            isFocused = true;
            _selectionHighlight.SetActive(true);
        }

        /// <inheritdoc/>
        public override void Unfocus()
        {
            isFocused = false;
            _selectionHighlight.SetActive(false);
        }
    }
}
