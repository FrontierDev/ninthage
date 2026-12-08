using System;
using Game.Shared.Data;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Game.Client.UI.CharacterCreation
{
    /// <summary>Displays one authored class specialisation in character creation.</summary>
    public sealed class UI_CC_ClassSpecialisationEntry : MonoBehaviour
    {
        [SerializeField] private Image _iconImage;
        [SerializeField] private GameObject _iconPlaceholder;
        [SerializeField] private TextMeshProUGUI _nameText;
        [SerializeField] private TextMeshProUGUI _descriptionText;

        /// <summary>Binds the specialisation's name, icon and description.</summary>
        public void Bind(ClassSpecialisation specialisation)
        {
            if (string.IsNullOrWhiteSpace(specialisation.name))
                throw new ArgumentException("A specialisation entry requires a nonblank name.", nameof(specialisation));
            if (_iconImage == null || _iconPlaceholder == null || _nameText == null || _descriptionText == null)
                throw new InvalidOperationException("Class specialisation entry requires an icon image, icon placeholder, name text and description text.");

            _nameText.text = specialisation.name;
            _descriptionText.text = string.IsNullOrWhiteSpace(specialisation.description)
                ? "Description not authored" : specialisation.description;
            _iconImage.sprite = specialisation.icon;
            _iconImage.enabled = specialisation.icon != null;
            if (specialisation.icon != null)
                _iconImage.color = Color.white;
            _iconPlaceholder.SetActive(specialisation.icon == null);
        }
    }
}
