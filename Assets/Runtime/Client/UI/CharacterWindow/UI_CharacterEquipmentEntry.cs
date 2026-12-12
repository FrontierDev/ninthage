using Game.Client.UI.Tooltip;
using Game.Client.Utility;
using Game.Shared.Data;
using Game.Shared.Runtime.Items;
using System;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;

namespace Game.Client.UI.CharacterWindow
{
    /// <summary>Displays the item occupying one canonical equipment slot.</summary>
    public sealed class UI_CharacterEquipmentEntry : UI_ListEntry<ItemSlot>, IPointerClickHandler
    {
        [SerializeField] private TMP_Text _slotNameText;
        [SerializeField] private TMP_Text _itemNameText;

        private ItemSlot _slot;
        private ItemInstance _item;

        internal ItemSlot Slot => _slot;

        internal void ValidateConfiguration()
        {
            if (canvasGroup == null || button == null || button.gameObject != gameObject
                || _slotNameText == null || _itemNameText == null
                || _slotNameText == _itemNameText
                || !_slotNameText.transform.IsChildOf(transform)
                || !_itemNameText.transform.IsChildOf(transform))
            {
                throw new InvalidOperationException($"'{name}' requires its own button, canvas group and two distinct child labels.");
            }
        }

        /// <inheritdoc/>
        public override void Initialize(ItemSlot data, int index)
        {
            _slot = data;
            _slotNameText.text = data switch
            {
                ItemSlot.Head => "Head",
                ItemSlot.Neck => "Neck",
                ItemSlot.Shoulders => "Shoulders",
                ItemSlot.Chest => "Chest",
                ItemSlot.Hands => "Hands",
                ItemSlot.Waist => "Waist",
                ItemSlot.Legs => "Legs",
                ItemSlot.Feet => "Feet",
                ItemSlot.Back => "Back",
                ItemSlot.Ring1 => "Ring 1",
                ItemSlot.Ring2 => "Ring 2",
                ItemSlot.Trinket => "Trinket",
                ItemSlot.MainHand => "Main Hand",
                ItemSlot.OffHand => "Off Hand",
                _ => throw new ArgumentOutOfRangeException(nameof(data))
            };
        }

        internal void Refresh(ItemInstance item, bool hasEquipment, Color emptyColor)
        {
            _item = item;
            if (_item == null)
            {
                _itemNameText.text = hasEquipment ? "Empty" : "—";
                _itemNameText.color = emptyColor;
                if (UI_TooltipManager.Instance?.IsOwnedBy(this) == true)
                    ShowTooltip();
                return;
            }

            var definition = _item.BaseItem;
            _itemNameText.text = definition.DisplayName;
            _itemNameText.color = RarityColor.GetColor(definition.Quality);
            if (UI_TooltipManager.Instance?.IsOwnedBy(this) == true)
                ShowTooltip();
        }

        private void ShowTooltip() => UI_TooltipManager.Instance?.ShowItem(this, (RectTransform)transform, _item);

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

        /// <inheritdoc/>
        public override void OnClick(PointerEventData eventData = default)
        {
            if (eventData != null && eventData.button == PointerEventData.InputButton.Right)
            {
                if (_item == null)
                    return;

                ((UI_CharacterEquipmentList)parentPanel).RequestUnequip(_slot, _item);
            }

            base.OnClick(eventData);
        }

        /// <inheritdoc/>
        public void OnPointerClick(PointerEventData eventData)
        {
            if (eventData.button == PointerEventData.InputButton.Right)
                OnClick(eventData);
        }
    }
}
