using Debug = Game.Shared.Utility.FormattedDebug;
using Game.Shared;
using Game.Shared.Data;
using Game.Shared.Networking;
using Game.Shared.Runtime.Actors;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Serialization;

namespace Game.Client.UI
{
    /// <summary>
    /// Provides the client-side <c>UI_CharacterFocusStatsPanel</c> implementation.
    /// </summary>
    public sealed class UI_CharacterFocusStatsPanel : UI_Panel, IListPanel
    {
        private static UI_CharacterFocusStatsPanel _instance;
        /// <summary>
        /// Gets the shared client-side instance.
        /// </summary>
        public static UI_CharacterFocusStatsPanel Instance => _instance;

        [FormerlySerializedAs("container")]
        [SerializeField] private GameObject _container;
        [FormerlySerializedAs("statEntryPrefab")]
        [SerializeField] private UI_CharacterStatEntry _statEntryPrefab;
        GameObject IListPanel.contentContainer => _container;
        GameObject IListPanel.entryPrefab => _statEntryPrefab.gameObject;
        /// <summary>
        /// Gets the current list entries.
        /// </summary>
        public List<UI_ListEntry> currentEntries { get; set; } = new();

        private IReadOnlyList<DataDefinition> _focusDefinitions = System.Array.Empty<DataDefinition>();
        private Actor _boundActor;
        private ActorStatContainer _currentStats;
        private ActorResourceContainer _currentResources;

        protected override void Awake()
        {
            _instance = this;

            StatEndpoint.onStatsUpdated += OnStatsUpdated;
            ActorEndpoint.onPlayerActorAssigned += OnPlayerActorAssigned;
            ResourceEndpoint.onResourcesUpdated += OnResourcesUpdated;
            ActorEndpoint.onActorOwnerChanged += OnActorOwnerChanged;

            base.Awake();
            OnPlayerActorAssigned(ClientAccountManager.PlayerActor);
        }

        private void OnDestroy()
        {
            StatEndpoint.onStatsUpdated -= OnStatsUpdated;
            ActorEndpoint.onPlayerActorAssigned -= OnPlayerActorAssigned;
            ResourceEndpoint.onResourcesUpdated -= OnResourcesUpdated;
            ActorEndpoint.onActorOwnerChanged -= OnActorOwnerChanged;
            if (_instance == this)
                _instance = null;
        }

        private void OnPlayerActorAssigned(Actor actor)
        {
            _boundActor = actor;
            _currentStats = actor != null ? actor.GetComponent<ActorStatContainer>() : null;
            _currentResources = actor != null ? actor.GetComponent<ActorResourceContainer>() : null;
            _focusDefinitions = actor != null
                ? ClassDefinitionLibrary.Instance.GetDefinition(
                    ClientAccountManager.GetCharacterData().ClassID).FocusDefinitions
                : System.Array.Empty<DataDefinition>();
            PopulateList(true);
            Refresh();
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
            if (actor == _boundActor
                && (!actor.Owner.HasValue || actor.Owner.Value != PurrNet.NetworkManager.main.localPlayer))
                OnPlayerActorAssigned(null);
        }

        /// <inheritdoc/>
        public override void Refresh()
        {
            base.Refresh();

            foreach (var entry in currentEntries)
            {
                if (entry is UI_CharacterStatEntry statEntry)
                {
                    statEntry.Refresh(_currentStats);
                    statEntry.Refresh(_currentResources);
                }
            }
        }

        private void ClearEntries()
        {
            foreach (var entry in currentEntries)
            {
                Destroy(entry.gameObject);
            }
            currentEntries.Clear();
        }

        /// <summary>
        /// Executes the client-side <c>PopulateList</c> operation.
        /// </summary>
        public void PopulateList(bool forceClear = false)
        {
            if (forceClear)
                ClearEntries();
            if (_boundActor == null)
                return;

            var classDefinition = ClassDefinitionLibrary.Instance.GetDefinition(
                ClientAccountManager.GetCharacterData().ClassID);
            int index = 0;
            foreach (DataDefinition definition in _focusDefinitions)
            {
                if (definition is ActorStatDefinition stat && stat.Category != ActorStatCategory.Resource)
                {
                    var entry = Instantiate(_statEntryPrefab, _container.transform);
                    entry.Initialize(stat, index++);
                    entry.Register(this);
                }
                else if (definition is ResourceDefinition resource
                    && resource.ReplicationMode != ResourceReplicationMode.Server)
                {
                    if (!classDefinition.ResourceCurves.Any(curve => curve.Resource == resource))
                        continue;

                    var entry = Instantiate(_statEntryPrefab, _container.transform);
                    entry.Initialize(resource, index++);
                    entry.Register(this);
                }
            }
        }
    }
}
