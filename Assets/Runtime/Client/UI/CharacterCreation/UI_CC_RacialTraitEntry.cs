using System;
using Game.Shared.Data;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Game.Client.UI.CharacterCreation
{
    /// <summary>
    /// Binds one authored qualitative racial trait to its character-creation row.
    /// </summary>
    public sealed class UI_CC_RacialTraitEntry : MonoBehaviour
    {
        [SerializeField] private TextMeshProUGUI _titleText;
        [SerializeField] private TextMeshProUGUI _descriptionText;
        [SerializeField] private Image _iconImage;
        [SerializeField] private GameObject _iconPlaceholder;

        /// <summary>Displays the supplied authored racial trait.</summary>
        /// <param name="trait">The qualitative trait data to display.</param>
        /// <exception cref="ArgumentNullException">The trait is null.</exception>
        /// <exception cref="InvalidOperationException">The trait data or serialized UI references are invalid.</exception>
        public void Bind(RacialTraitDescription trait)
        {
            if (trait == null)
                throw new ArgumentNullException(nameof(trait), "A racial trait row cannot bind a null trait.");

            if (string.IsNullOrWhiteSpace(trait.Title))
                throw new InvalidOperationException("A racial trait row requires an authored title.");

            if (string.IsNullOrWhiteSpace(trait.Description))
                throw new InvalidOperationException("A racial trait row requires an authored description.");

            if (_titleText == null)
                throw new InvalidOperationException("Racial trait entry is missing its title text reference.");

            if (_descriptionText == null)
                throw new InvalidOperationException("Racial trait entry is missing its description text reference.");

            if (_iconImage == null)
                throw new InvalidOperationException("Racial trait entry is missing its icon image reference.");

            if (_iconPlaceholder == null)
                throw new InvalidOperationException("Racial trait entry is missing its icon placeholder reference.");

            _titleText.text = trait.Title;
            _descriptionText.text = trait.Description;
            _iconImage.sprite = trait.Icon;
            _iconImage.enabled = trait.Icon != null;
            _iconPlaceholder.SetActive(trait.Icon == null);
        }
    }
}
