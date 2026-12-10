using Game.Shared;
using Game.Shared.Data;
using Game.Shared.Networking;
using Game.Shared.Runtime.Actors;
using System.Collections.Generic;
using System.Linq;
using Unity.Entities.UniversalDelegates;
using UnityEngine;
using UnityEngine.Serialization;

namespace Game.Client.UI
{
    /// <summary>
    /// Provides the client-side <c>UI_CharacterSpecialBar</c> implementation.
    /// </summary>
    public sealed class UI_CharacterSpecialBar : UI_Panel, IListPanel
    {
        private static UI_CharacterSpecialBar _instance;
        /// <summary>
        /// Gets the shared client-side instance.
        /// </summary>
        public static UI_CharacterSpecialBar Instance => _instance;

        private Actor _boundActor;
        private ActorResourceContainer _resources;
        private ResourceDefinition _trackedResource;

        [FormerlySerializedAs("container")]
        [SerializeField] private GameObject _container;
        [FormerlySerializedAs("counterPrefab")]
        [SerializeField] private UI_SpecialResourceCounter _counterPrefab;
        [FormerlySerializedAs("counters")]
        [SerializeField] private List<Sprite> _counters;
        GameObject IListPanel.contentContainer => _container;
        GameObject IListPanel.entryPrefab => _counterPrefab.gameObject;
        /// <summary>
        /// Gets the current list entries.
        /// </summary>
        public List<UI_ListEntry> currentEntries { get; set; } = new();

        private int _currentMax = 0;
        private int _currentValue = 0;

        protected override void Awake()
        {
            if (_instance != null && _instance != this)
            {
                Destroy(this.gameObject);
                return;
            }

            ActorEndpoint.onPlayerActorAssigned += OnPlayerActorAssigned;
            ActorEndpoint.onActorOwnerChanged += OnActorOwnerChanged;
            ResourceEndpoint.onResourcesUpdated += OnResourcesUpdated;

            _instance = this;
            OnPlayerActorAssigned(ClientAccountManager.PlayerActor);
        }

        private void OnDestroy()
        {
            if (_instance != this)
                return;

            ActorEndpoint.onPlayerActorAssigned -= OnPlayerActorAssigned;
            ActorEndpoint.onActorOwnerChanged -= OnActorOwnerChanged;
            ResourceEndpoint.onResourcesUpdated -= OnResourcesUpdated;
            _instance = null;
        }

        private void OnPlayerActorAssigned(Actor playerActor)
        {
            foreach (var entry in currentEntries)
                Destroy(entry.gameObject);
            currentEntries.Clear();
            _currentMax = 0;
            _currentValue = 0;
            _boundActor = playerActor;
            _resources = playerActor != null
                ? playerActor.GetComponent<ActorResourceContainer>() : null;
            _trackedResource = null;

            if (playerActor != null)
            {
                var definition = ClassDefinitionLibrary.Instance.GetDefinition(
                    ClientAccountManager.ActiveCharacter.ClassID);
                if (definition.ClassBehaviour == null || definition.ClassBehaviour.ResourcePrefab == null)
                {
                    _trackedResource = definition.ResourceCurves
                        .Select(curve => curve.Resource)
                        .FirstOrDefault(resource => resource.IsSpecial
                            && resource.ReplicationMode != ResourceReplicationMode.Server);
                }
            }

            Refresh();
        }

        private void OnActorOwnerChanged(Actor actor)
        {
            if (actor == _boundActor
                && (!actor.Owner.HasValue || actor.Owner.Value != PurrNet.NetworkManager.main.localPlayer))
                OnPlayerActorAssigned(null);
        }

        private void OnResourcesUpdated(Actor actor, ActorResourceContainer resources)
        {
            if (actor == _boundActor && actor == ClientAccountManager.PlayerActor)
                Refresh();
        }

        /// <inheritdoc/>
        public override void Refresh()
        {
            ResourceInstance resource = default;
            bool visible = _resources != null && _trackedResource != null
                && _resources.TryGetResource(_trackedResource.DefinitionID, out resource);
            canvasGroup.alpha = visible ? 1f : 0f;
            canvasGroup.blocksRaycasts = false;
            canvasGroup.interactable = false;
            if (!visible)
                return;

            base.Refresh();
            int maximum = Mathf.FloorToInt(resource.EffectiveMaximum);
            if (maximum != _currentMax)
            {
                _currentMax = maximum;
                PopulateList(true);
            }

            _currentValue = Mathf.FloorToInt(resource.CurrentValue);
            for (int i = 0; i < currentEntries.Count; i++)
            {
                if (currentEntries[i] is UI_SpecialResourceCounter counter)
                    counter.SetFilled(i < _currentValue);
            }
        }

        /// <summary>
        /// Executes the client-side <c>PopulateList</c> operation.
        /// </summary>
        public void PopulateList(bool forceClear = false)
        {
            if (forceClear)
            {
                foreach (var entry in currentEntries)
                {
                    Destroy(entry.gameObject);
                }
                currentEntries.Clear();
            }

            int index = 0;
            for (int i = 0; i < _currentMax; i++)
            {
                var entry = Instantiate(_counterPrefab, _container.transform);
                entry.Initialize(_trackedResource.Icon, index);
                entry.Register(this);
                index++;
            }
        }
    }
}
