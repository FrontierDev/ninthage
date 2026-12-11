using Game.Client.UI.Configuration;
using Game.Client.UI.Skin;
using Game.Shared;
using Game.Shared.Data;
using Game.Shared.Networking;
using Game.Shared.Runtime.Actors;
using Game.Shared.Runtime.Items;
using PurrNet;
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace Game.Client.UI.CharacterWindow
{
    /// <summary>Populates and refreshes the local player's canonical equipment slots.</summary>
    public sealed class UI_CharacterEquipmentList : UI_Panel, IListPanel
    {
        private static readonly ItemSlot[] SLOT_ORDER =
        {
            ItemSlot.Head, ItemSlot.Neck, ItemSlot.Shoulders, ItemSlot.Chest,
            ItemSlot.Hands, ItemSlot.Waist, ItemSlot.Legs, ItemSlot.Feet,
            ItemSlot.Back, ItemSlot.Ring1, ItemSlot.Ring2, ItemSlot.Trinket,
            ItemSlot.MainHand, ItemSlot.OffHand
        };

        [SerializeField] private GameObject _contentContainer;
        [SerializeField] private UI_CharacterEquipmentEntry _entryPrefab;

        GameObject IListPanel.contentContainer => _contentContainer;
        GameObject IListPanel.entryPrefab => _entryPrefab.gameObject;

        /// <summary>Gets the registered rows displayed by this list.</summary>
        public List<UI_ListEntry> currentEntries { get; set; } = new();

        private Actor _boundActor;
        private PlayerEquipment _equipment;
        private UI_CharacterWindow _window;
        private Color _emptyColor;

        protected override void Awake()
        {
            _window = GetComponentInParent<UI_CharacterWindow>(true);
            if (_window == null || canvasGroup == null)
                throw new InvalidOperationException($"'{name}' requires a Character window and canvas group.");

            if (_contentContainer == null || _entryPrefab == null
                || !(_contentContainer.transform is RectTransform)
                || !_contentContainer.transform.IsChildOf(transform)
                || _contentContainer.transform.childCount != 0)
            {
                throw new InvalidOperationException($"'{name}' requires an empty owned content container and entry prefab.");
            }

            _entryPrefab.ValidateConfiguration();

            var skin = GetComponentInParent<UI_Skin>(true);
            if (skin == null || skin.Configuration == null)
                throw new InvalidOperationException($"'{name}' requires a parent skin configuration.");

            _emptyColor = skin.Configuration.GetColor(UITokens.Color.MutedText);

            PopulateList();
            base.Awake();

            ActorEndpoint.onPlayerActorAssigned += OnPlayerActorAssigned;
            ActorEndpoint.onActorOwnerChanged += OnActorOwnerChanged;
            CharacterEndpoint.onClientEquipmentUpdated += OnEquipmentUpdated;
            _window.onHideWindow += DismissTooltips;

            OnPlayerActorAssigned(ClientAccountManager.PlayerActor);
        }

        private void OnDestroy()
        {
            ActorEndpoint.onPlayerActorAssigned -= OnPlayerActorAssigned;
            ActorEndpoint.onActorOwnerChanged -= OnActorOwnerChanged;
            CharacterEndpoint.onClientEquipmentUpdated -= OnEquipmentUpdated;
            if (_window != null)
                _window.onHideWindow -= DismissTooltips;

            DismissTooltips();
        }

        private void OnPlayerActorAssigned(Actor actor)
        {
            DismissTooltips();
            _boundActor = actor != null && ClientAccountManager.ActiveCharacter != null ? actor : null;
            _equipment = _boundActor != null ? _boundActor.GetComponent<PlayerEquipment>() : null;

            if (_boundActor != null && _equipment == null)
                throw new InvalidOperationException($"'{name}' requires PlayerEquipment on the assigned actor.");

            Refresh();
        }

        private void OnActorOwnerChanged(Actor actor)
        {
            if (actor != null && actor == _boundActor
                && (NetworkManager.main == null || !actor.Owner.HasValue
                    || actor.Owner.Value != NetworkManager.main.localPlayer))
            {
                OnPlayerActorAssigned(null);
            }
        }

        private void OnEquipmentUpdated()
        {
            if (_boundActor != null && _boundActor == ClientAccountManager.PlayerActor)
                Refresh();
        }

        private void DismissTooltips()
        {
            foreach (var entry in currentEntries)
            {
                if (entry != null)
                    ((UI_CharacterEquipmentEntry)entry).DismissTooltip();
            }
        }

        internal void RequestUnequip(ItemSlot slot, ItemInstance displayedItem)
        {
            if (_boundActor == null || _boundActor != ClientAccountManager.PlayerActor
                || NetworkManager.main == null || !_boundActor.Owner.HasValue
                || _boundActor.Owner.Value != NetworkManager.main.localPlayer)
            {
                return;
            }

            if (_equipment.TryGetItem(slot, out var currentItem) && ReferenceEquals(currentItem, displayedItem))
                _equipment.Server_RequestUnequipItem(slot);
        }

        /// <inheritdoc/>
        public override void OnShow()
        {
            base.OnShow();
            Refresh();
        }

        /// <inheritdoc/>
        public override void OnHide()
        {
            DismissTooltips();
            base.OnHide();
        }

        /// <inheritdoc/>
        public void PopulateList(bool forceClear = false)
        {
            if (forceClear)
            {
                DismissTooltips();
                foreach (var entry in currentEntries)
                {
                    entry.gameObject.SetActive(false);
                    Destroy(entry.gameObject);
                }
                currentEntries.Clear();
            }

            if (currentEntries.Count == 0)
            {
                foreach (var slot in SLOT_ORDER)
                {
                    var entry = Instantiate(_entryPrefab, _contentContainer.transform);
                    entry.Initialize(slot, currentEntries.Count);
                    entry.Register(this);
                }

                Refresh();
                LayoutRebuilder.ForceRebuildLayoutImmediate((RectTransform)_contentContainer.transform);
            }
            else
            {
                Refresh();
            }
        }

        /// <inheritdoc/>
        public override void Refresh()
        {
            foreach (UI_CharacterEquipmentEntry entry in currentEntries)
            {
                ItemInstance item = null;
                if (_equipment != null)
                    _equipment.TryGetItem(entry.Slot, out item);

                entry.Refresh(item, _equipment != null, _emptyColor);
            }
        }
    }
}
