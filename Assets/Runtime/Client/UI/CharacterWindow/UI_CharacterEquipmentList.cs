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

namespace Game.Client.UI.CharacterWindow
{
    /// <summary>Refreshes the authored equipment rows from the local player's equipment.</summary>
    public sealed class UI_CharacterEquipmentList : UI_Panel
    {
        private UI_CharacterEquipmentEntry[] _entries = Array.Empty<UI_CharacterEquipmentEntry>();
        private Actor _boundActor;
        private PlayerEquipment _equipment;
        private UI_CharacterWindow _window;
        private Color _emptyColor;

        protected override void Awake()
        {
            _window = GetComponentInParent<UI_CharacterWindow>(true);
            if (_window == null || canvasGroup == null)
                throw new InvalidOperationException($"'{name}' requires a Character window and canvas group.");

            var skin = GetComponentInParent<UI_Skin>(true);
            if (skin == null || skin.Configuration == null)
                throw new InvalidOperationException($"'{name}' requires a parent skin configuration.");

            _emptyColor = skin.Configuration.GetColor(UITokens.Color.MutedText);
            _entries = GetComponentsInChildren<UI_CharacterEquipmentEntry>(true);
            var remainingSlots = new HashSet<ItemSlot>
            {
                ItemSlot.Head, ItemSlot.Neck, ItemSlot.Shoulders, ItemSlot.Back,
                ItemSlot.Chest, ItemSlot.Hands, ItemSlot.Waist, ItemSlot.Legs,
                ItemSlot.Feet, ItemSlot.Ring1, ItemSlot.Ring2, ItemSlot.Trinket,
                ItemSlot.MainHand, ItemSlot.OffHand
            };

            foreach (var entry in _entries)
            {
                if (!remainingSlots.Remove(entry.Slot))
                    throw new InvalidOperationException($"'{name}' has an invalid or duplicate slot '{entry.Slot}'.");

                entry.ValidateConfiguration(this);
            }

            if (remainingSlots.Count != 0)
                throw new InvalidOperationException($"'{name}' is missing required equipment rows.");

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
            foreach (var entry in _entries)
                if (entry != null)
                    entry.DismissTooltip();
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
        public override void Refresh()
        {
            foreach (var entry in _entries)
                entry.Refresh(_equipment, _emptyColor);
        }
    }
}
