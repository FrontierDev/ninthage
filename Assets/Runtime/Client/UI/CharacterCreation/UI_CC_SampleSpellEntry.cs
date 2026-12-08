using System;
using Game.Shared.Data;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Game.Client.UI.CharacterCreation
{
    /// <summary>Displays one authored sample spell in character creation.</summary>
    public sealed class UI_CC_SampleSpellEntry : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
    {
        [SerializeField] private Image _iconImage;
        [SerializeField] private TextMeshProUGUI _spellNameText;
        [SerializeField] private TextMeshProUGUI _descriptionText;

        private SpellDefinition _spell;
        private bool _ownsTooltip;

        /// <summary>Binds the display name, icon and description of a sample spell.</summary>
        /// <param name="spell">The class spell to display.</param>
        /// <exception cref="ArgumentNullException">The spell reference is null.</exception>
        /// <exception cref="InvalidOperationException">A required UI reference is missing.</exception>
        public void Bind(SpellDefinition spell)
        {
            if (spell == null)
                throw new ArgumentNullException(nameof(spell), "A sample spell row cannot bind a null spell.");
            if (_iconImage == null)
                throw new InvalidOperationException("Sample spell entry is missing its icon image reference.");
            if (_spellNameText == null)
                throw new InvalidOperationException("Sample spell entry is missing its spell-name text reference.");
            if (_descriptionText == null)
                throw new InvalidOperationException("Sample spell entry is missing its description text reference.");

            _spell = spell;
            _spellNameText.text = spell.DisplayName ?? string.Empty;
            _descriptionText.text = spell.Description ?? string.Empty;
            _iconImage.sprite = spell.Icon;
            _iconImage.enabled = spell.Icon != null;
            if (spell.Icon != null)
                _iconImage.color = Color.white;
        }

        /// <inheritdoc/>
        public void OnPointerEnter(PointerEventData eventData)
        {
            if (_spell == null)
                throw new InvalidOperationException("Sample spell entry must be bound before showing its tooltip.");

            UI_TooltipWindow tooltip = UI_TooltipWindow.Instance;
            if (tooltip == null)
                throw new InvalidOperationException("Sample spell entry cannot show its tooltip because UI_TooltipWindow.Instance is unavailable.");

            tooltip.Show(
                _spell.DisplayName,
                new UI_TooltipLine[]
                {
                    new UI_TooltipLine { text = new[] { _spell.Description } }
                },
                string.Empty,
                _spell.Icon);
            tooltip.SetPosition(transform);
            _ownsTooltip = true;
        }

        /// <inheritdoc/>
        public void OnPointerExit(PointerEventData eventData) => HideOwnedTooltip();

        private void OnDisable() => HideOwnedTooltip();

        private void HideOwnedTooltip()
        {
            if (!_ownsTooltip)
                return;

            _ownsTooltip = false;
            if (UI_TooltipWindow.Instance != null)
                UI_TooltipWindow.Instance.Hide();
        }
    }
}
