using System;
using Game.Shared.Data;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Game.Client.UI.CharacterCreation
{
    /// <summary>Displays one cosmetic heritage in Race Info.</summary>
    public sealed class UI_CC_RaceHeritageInfoEntry : MonoBehaviour
    {
        [SerializeField] private Image _iconImage;
        [SerializeField] private GameObject _iconPlaceholder;
        [SerializeField] private TextMeshProUGUI _titleText;
        [SerializeField] private TextMeshProUGUI _descriptionText;

        /// <summary>Binds an authored heritage's icon and description.</summary>
        public void Bind(HeritageDescription heritage)
        {
            if (heritage == null)
                throw new ArgumentNullException(nameof(heritage));
            if (string.IsNullOrWhiteSpace(heritage.Description))
                throw new InvalidOperationException("A heritage info entry requires an authored description.");
            if (_iconImage == null || _iconPlaceholder == null || _descriptionText == null)
                throw new InvalidOperationException("Race heritage info entry requires an icon image, icon placeholder and description text.");

            if (_titleText != null)
                _titleText.text = string.IsNullOrWhiteSpace(heritage.Title) ? "Title not authored" : heritage.Title;
            _descriptionText.text = heritage.Description;
            _iconImage.sprite = heritage.Icon;
            _iconImage.enabled = heritage.Icon != null;
            if (heritage.Icon != null)
                _iconImage.color = Color.white;
            _iconPlaceholder.SetActive(heritage.Icon == null);
        }
    }
}
