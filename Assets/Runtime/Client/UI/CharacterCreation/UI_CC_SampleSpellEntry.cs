using System;
using Game.Shared.Data;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Game.Client.UI.CharacterCreation
{
    /// <summary>Displays one authored sample spell in character creation.</summary>
    public sealed class UI_CC_SampleSpellEntry : MonoBehaviour
    {
        [SerializeField] private Image _iconImage;
        [SerializeField] private TextMeshProUGUI _spellNameText;
        [SerializeField] private TextMeshProUGUI _descriptionText;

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

            _spellNameText.text = spell.DisplayName ?? string.Empty;
            _descriptionText.text = spell.Description ?? string.Empty;
            _iconImage.sprite = spell.Icon;
            _iconImage.enabled = spell.Icon != null;
            if (spell.Icon != null)
                _iconImage.color = Color.white;
        }
    }
}
