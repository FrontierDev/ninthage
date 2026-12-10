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
    /// Provides the client-side <c>UI_CharacterStatList</c> implementation.
    /// </summary>
    public sealed class UI_CharacterStatList : UI_Panel, IListPanel
    {
        private static UI_CharacterStatList _instance;
        /// <summary>
        /// Gets the shared client-side instance.
        /// </summary>
        public static UI_CharacterStatList Instance => _instance;

        [FormerlySerializedAs("container")]
        [SerializeField] private GameObject _container;
        [FormerlySerializedAs("statEntryPrefab")]
        [SerializeField] private GameObject _statEntryPrefab;
        GameObject IListPanel.contentContainer => _container;
        GameObject IListPanel.entryPrefab => _statEntryPrefab.gameObject;
        /// <summary>
        /// Gets the current list entries.
        /// </summary>
        public List<UI_ListEntry> currentEntries { get; set; } = new();

        [FormerlySerializedAs("statDefinitions")]
        [SerializeField] private List<ActorStatDefinition> _statDefinitions = new();
        [FormerlySerializedAs("focusStatDefinitions")]
        [SerializeField] private List<ActorStatDefinition> _focusStatDefinitions = new();
        [FormerlySerializedAs("relevantStatDefinitions")]
        [SerializeField] private List<ActorStatDefinition> _relevantStatDefinitions = new();
        private IReadOnlyList<DataDefinition> _focusDefinitions = System.Array.Empty<DataDefinition>();
        private IReadOnlyList<ClassResourceCurve> _resourceCurves = System.Array.Empty<ClassResourceCurve>();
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
            if (actor != null)
            {
                var definition = ClassDefinitionLibrary.Instance.GetDefinition(
                    ClientAccountManager.GetCharacterData().ClassID);
                _focusDefinitions = definition.FocusDefinitions;
                _resourceCurves = definition.ResourceCurves;
                _relevantStatDefinitions = new List<ActorStatDefinition>(definition.RelevantStats);
            }
            else
            {
                _focusDefinitions = System.Array.Empty<DataDefinition>();
                _resourceCurves = System.Array.Empty<ClassResourceCurve>();
                _relevantStatDefinitions.Clear();
            }

            PopulateList(true);
            Refresh();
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

            int index = 0;
            foreach (var curve in _resourceCurves)
            {
                ResourceDefinition resource = curve.Resource;
                if (resource.ReplicationMode == ResourceReplicationMode.Server)
                    continue;

                var entry = Instantiate(_statEntryPrefab, _container.transform)
                    .GetComponent<UI_CharacterStatEntry>();
                entry.Initialize(resource, index++);
                entry.Register(this);
            }

            foreach (var statDef in _statDefinitions)
            {
                if (statDef == null || statDef.Category == ActorStatCategory.Resource)
                    continue;
                if (!_focusDefinitions.Contains(statDef) && !_relevantStatDefinitions.Contains(statDef))
                    continue;

                var entry = Instantiate(_statEntryPrefab, _container.transform)
                    .GetComponent<UI_CharacterStatEntry>();
                entry.Initialize(statDef, index++);
                entry.Register(this);
            }
        }
    }
}
