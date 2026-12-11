using Game.Client.Utility;
using Game.Shared.Data;
using Game.Shared.Runtime.Actors;
using Game.Shared.Runtime.Items;
using System;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;

namespace Game.Client.UI.CharacterWindow
{
    /// <summary>Displays the equipped item in one authored equipment slot.</summary>
    public sealed class UI_CharacterEquipmentEntry : MonoBehaviour,
        IPointerEnterHandler, IPointerExitHandler, IPointerClickHandler
    {
        [SerializeField] private ItemSlot _slot;
        [SerializeField] private TMP_Text _itemNameText;

        private UI_CharacterEquipmentList _list;
        private ItemInstance _item;

        internal ItemSlot Slot => _slot;

        internal void ValidateConfiguration(UI_CharacterEquipmentList list)
        {
            if (_itemNameText == null || !_itemNameText.transform.IsChildOf(transform))
                throw new InvalidOperationException($"'{name}' requires its own item name text.");

            _list = list;
        }

        internal void Refresh(PlayerEquipment equipment, Color emptyColor)
        {
            _item = null;
            if (equipment != null)
                equipment.TryGetItem(_slot, out _item);

            if (_item == null)
            {
                _itemNameText.text = equipment == null ? "—" : "Empty";
                _itemNameText.color = emptyColor;
                DismissTooltip();
                return;
            }

            var definition = _item.BaseItem;
            _itemNameText.text = definition.DisplayName;
            _itemNameText.color = RarityColor.GetColor(definition.Quality);

            if (UI_TooltipWindow.Instance != null && UI_TooltipWindow.Instance.IsOwnedBy(this))
                ShowTooltip();
        }

        internal void DismissTooltip()
        {
            var tooltip = UI_TooltipWindow.Instance;
            if (tooltip != null && tooltip.IsOwnedBy(this))
                tooltip.HideImmediate();
        }

        private void ShowTooltip()
        {
            var tooltip = UI_TooltipWindow.Instance;
            if (_item == null || tooltip == null)
                return;

            var definition = _item.BaseItem;
            tooltip.Show(definition.DisplayName, ItemTooltipFactory.GetOrCreateTooltip(_item),
                definition.Description, definition.Icon, this);
            tooltip.SetPosition(transform, 4f);
        }

        /// <inheritdoc/>
        public void OnPointerEnter(PointerEventData eventData)
        {
            ShowTooltip();
        }

        /// <inheritdoc/>
        public void OnPointerExit(PointerEventData eventData)
        {
            DismissTooltip();
        }

        /// <inheritdoc/>
        public void OnPointerClick(PointerEventData eventData)
        {
            if (eventData.button == PointerEventData.InputButton.Right && _item != null)
                _list.RequestUnequip(_slot, _item);
        }

        private void OnDisable()
        {
            DismissTooltip();
        }
    }
}
