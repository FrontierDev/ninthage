using Game.Client.UI.Tooltip;
using Game.Client.Utility;
using Game.Shared;
using Game.Shared.Data;
using Game.Shared.Networking;
using Game.Shared.Runtime.Actors;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Serialization;
using UnityEngine.UI;

namespace Game.Client.UI
{
    /// <summary>
    /// Provides the client-side <c>UI_CharacterStatEntry</c> implementation.
    /// </summary>
    public sealed class UI_CharacterStatEntry : UI_ListEntry<ActorStatDefinition>
    {
        [FormerlySerializedAs("statNameText")]
        [SerializeField] private TextMeshProUGUI _statNameText;
        [FormerlySerializedAs("currentValueText")]
        [SerializeField] private TextMeshProUGUI _currentValueText;
        [FormerlySerializedAs("statIcon")]
        [SerializeField] private Image _statIcon;

        /// <summary>
        /// Stores the <c>statDefinition</c> value.
        /// </summary>
        public ActorStatDefinition statDefinition;
        private ResourceDefinition _resourceDefinition;
        private int _index;

        /// <summary>
        /// Sets the value managed by <c>SetStat</c>.
        /// </summary>
        public void SetStat(StatSnapshotEntry statEntry)
        {
            _statNameText.text = statEntry.StatID; // In a real implementation, you'd want to localize this.
            _currentValueText.text = statEntry.EffectiveMax.ToString("0");
        }

        /// <summary>
        /// Executes the client-side <c>Refresh</c> operation.
        /// </summary>
        public void Refresh(ActorStatContainer statContainer)
        {
            if (statDefinition == null)
                return;

            if (statContainer != null
                && statContainer.TryGetStat(statDefinition.DefinitionID, out var stat))
                _currentValueText.text = stat.CurrentValue.ToString("0");

            if (UI_TooltipManager.Instance?.IsOwnedBy(this) == true)
                ShowTooltip();
        }

        /// <summary>Refreshes the typed resource row from replicated values.</summary>
        public void Refresh(ActorResourceContainer resources)
        {
            if (_resourceDefinition == null)
                return;

            _currentValueText.text = resources != null
                && resources.TryGetResource(_resourceDefinition.DefinitionID, out var resource)
                ? resource.EffectiveMaximum.ToString("0")
                : "—";
            if (UI_TooltipManager.Instance?.IsOwnedBy(this) == true)
                ShowTooltip();
        }

        /// <inheritdoc/>
        public override void Initialize(ActorStatDefinition _statDefinition, int _index)
        {
            UI_TooltipManager.Instance?.Hide(this);
            this._index = _index;
            statDefinition = _statDefinition;
            _resourceDefinition = null;
            InitializePresentation(statDefinition.DisplayName, statDefinition.Icon);
            _currentValueText.text = "0";
        }

        /// <summary>Initializes a row for an explicitly authored resource.</summary>
        public void Initialize(ResourceDefinition definition, int index)
        {
            UI_TooltipManager.Instance?.Hide(this);
            _index = index;
            statDefinition = null;
            _resourceDefinition = definition;
            InitializePresentation(definition.DisplayName, definition.Icon);
        }

        private void InitializePresentation(string displayName, Sprite icon)
        {
            _statNameText.text = displayName;
            _currentValueText.text = "—";
            if (_statIcon == null)
                return;

            _statIcon.gameObject.SetActive(icon != null);
            if (icon != null)
                _statIcon.sprite = icon;
        }

        /// <inheritdoc/>
        public override void OnClick(UnityEngine.EventSystems.PointerEventData eventData)
        {
            // No click behavior for stat entries in this implementation.
        }

        /// <inheritdoc/>
        public override void OnPointerEnter(PointerEventData eventData)
        {
            base.OnPointerEnter(eventData);
            ShowTooltip();
        }

        /// <inheritdoc/>
        public override void OnPointerExit(PointerEventData eventData)
        {
            base.OnPointerExit(eventData);
            UI_TooltipManager.Instance?.Hide(this);
        }

        private void OnDisable() => UI_TooltipManager.Instance?.Hide(this);

        private void ShowTooltip()
        {
            if (_resourceDefinition != null)
                UI_TooltipManager.Instance?.ShowSimple(this, (RectTransform)transform,
                    _resourceDefinition.DisplayName, PlaceholderText.ResolveAll(_resourceDefinition.Description));
            else if (statDefinition != null)
                UI_TooltipManager.Instance?.ShowSimple(this, (RectTransform)transform,
                    statDefinition.DisplayName, PlaceholderText.ResolveAll(statDefinition.Description));
        }

        /// <summary>
        /// Sets the value managed by <c>SetStatValue</c>.
        /// </summary>
        public void SetStatValue(float current)
        {
            _currentValueText.text = $"{current:0}";
        }
    }
}
