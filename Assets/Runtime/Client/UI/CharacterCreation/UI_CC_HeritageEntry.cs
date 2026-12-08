using System;
using Game.Shared.Data;
using UnityEngine;
using UnityEngine.UI;

namespace Game.Client.UI
{
    /// <summary>Displays and selects one cosmetic heritage icon.</summary>
    public sealed class UI_CC_HeritageEntry : MonoBehaviour
    {
        [SerializeField] private Button _button;
        [SerializeField] private Image _iconImage;
        [SerializeField] private GameObject _selectionHighlight;
        [SerializeField] private GameObject _iconPlaceholder;

        private int _index;
        private Action<int> _onSelected;

        /// <summary>Binds an authored heritage and its selection callback.</summary>
        public void Initialize(HeritageDescription heritage, int index, Action<int> onSelected)
        {
            if (_button == null || _iconImage == null || _selectionHighlight == null || _iconPlaceholder == null)
            {
                throw new InvalidOperationException(
                    "Heritage Entry requires a button, icon image, selection highlight and icon placeholder.");
            }

            _index = index;
            _onSelected = onSelected;
            _iconImage.sprite = heritage != null ? heritage.Icon : null;
            _iconImage.enabled = _iconImage.sprite != null;
            _iconPlaceholder.SetActive(_iconImage.sprite == null);
            _button.onClick.RemoveListener(OnClick);
            _button.onClick.AddListener(OnClick);
        }

        private void OnDestroy()
        {
            if (_button != null)
                _button.onClick.RemoveListener(OnClick);
        }

        /// <summary>Sets the entry's selection highlight.</summary>
        public void SetSelected(bool selected)
        {
            _selectionHighlight.SetActive(selected);
        }

        private void OnClick()
        {
            _onSelected?.Invoke(_index);
        }
    }
}
