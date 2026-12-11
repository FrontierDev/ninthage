using System;
using System.Collections.Generic;
using Game.Client.UI;
using Game.Shared;
using Game.Shared.Data;
using Game.Shared.Networking;
using Game.Shared.Runtime.Actors;
using PurrNet;
using UnityEngine;

namespace Game.Client.UI.CharacterWindow
{
    /// <summary>Displays fixed character summary entries for the local actor.</summary>
    public sealed class UI_CharacterSummaryPanel : UI_Panel
    {
        [SerializeField] private UI_CharacterSummaryEntry[] _entries;
        [SerializeField] private UI_CharacterSummaryEntry _manaEntry;
        private Actor _boundActor;
        private ActorStatContainer _currentStats;
        private ActorResourceContainer _currentResources;
        private ClassDefinition _classDefinition;
        private UI_CharacterWindow _window;

        protected override void Awake()
        {
            _window = GetComponentInParent<UI_CharacterWindow>(true);
            if (canvasGroup == null)
                throw new InvalidOperationException($"'{name}' requires canvasGroup.");
            if (_window == null)
                throw new InvalidOperationException($"'{name}' requires a parent UI_CharacterWindow.");
            if (_entries == null || _entries.Length == 0)
                throw new InvalidOperationException($"'{name}' requires nonempty _entries.");

            var entries = new HashSet<UI_CharacterSummaryEntry>();
            foreach (var entry in _entries)
            {
                if (entry == null || !entries.Add(entry))
                    throw new InvalidOperationException($"'{name}' requires unique nonnull _entries.");
                entry.ValidateConfiguration();
            }
            if (_manaEntry == null || !entries.Contains(_manaEntry) || !_manaEntry.IsManaEntry())
                throw new InvalidOperationException($"'{name}' requires _manaEntry in _entries with a client-visible mana resource.");

            base.Awake();
            ActorEndpoint.onPlayerActorAssigned += OnPlayerActorAssigned;
            ActorEndpoint.onActorOwnerChanged += OnActorOwnerChanged;
            StatEndpoint.onStatsUpdated += OnStatsUpdated;
            ResourceEndpoint.onResourcesUpdated += OnResourcesUpdated;
            _window.onHideWindow += DismissTooltips;
            OnPlayerActorAssigned(ClientAccountManager.PlayerActor);
        }

        private void OnDestroy()
        {
            ActorEndpoint.onPlayerActorAssigned -= OnPlayerActorAssigned;
            ActorEndpoint.onActorOwnerChanged -= OnActorOwnerChanged;
            StatEndpoint.onStatsUpdated -= OnStatsUpdated;
            ResourceEndpoint.onResourcesUpdated -= OnResourcesUpdated;
            if (_window != null)
                _window.onHideWindow -= DismissTooltips;
            DismissTooltips();
        }

        private void OnPlayerActorAssigned(Actor actor)
        {
            DismissTooltips();
            var character = ClientAccountManager.ActiveCharacter;
            _boundActor = actor != null && character != null ? actor : null;
            _currentStats = _boundActor != null ? _boundActor.GetComponent<ActorStatContainer>() : null;
            _currentResources = _boundActor != null ? _boundActor.GetComponent<ActorResourceContainer>() : null;
            _classDefinition = _boundActor != null ? ClassDefinitionLibrary.Instance.GetDefinition(character.ClassID) : null;
            if (_boundActor != null && _classDefinition == null)
                throw new InvalidOperationException($"'{name}' cannot find class definition '{character.ClassID}' for the local actor.");

            bool showMana = false;
            if (_classDefinition != null)
            {
                foreach (var curve in _classDefinition.ResourceCurves)
                {
                    if (curve.Resource == _manaEntry.PrimaryDefinition)
                    {
                        showMana = true;
                        break;
                    }
                }
            }
            bool visibilityChanged = _manaEntry.gameObject.activeSelf != showMana;
            _manaEntry.gameObject.SetActive(showMana);
            Refresh();
            if (visibilityChanged)
                base.Refresh();
        }

        private void OnStatsUpdated(Actor actor, ActorStatContainer statContainer)
        {
            if (actor != _boundActor || actor != ClientAccountManager.PlayerActor)
                return;
            _currentStats = statContainer;
            Refresh();
        }

        private void OnResourcesUpdated(Actor actor, ActorResourceContainer resources)
        {
            if (actor != _boundActor || actor != ClientAccountManager.PlayerActor)
                return;
            _currentResources = resources;
            Refresh();
        }

        private void OnActorOwnerChanged(Actor actor)
        {
            if (actor != null && actor == _boundActor
                && (NetworkManager.main == null || !actor.Owner.HasValue || actor.Owner.Value != NetworkManager.main.localPlayer))
                OnPlayerActorAssigned(null);
        }

        private void DismissTooltips()
        {
            foreach (var entry in _entries)
                if (entry != null)
                    entry.DismissTooltip();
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
                entry.Refresh(_currentStats, _currentResources, _classDefinition);
        }
    }
}
