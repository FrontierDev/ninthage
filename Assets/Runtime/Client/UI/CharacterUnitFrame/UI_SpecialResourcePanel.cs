using Game.Shared;
using Game.Shared.Data;
using Game.Shared.Data.ClassBehaviours;
using Game.Shared.Networking;
using Game.Shared.Runtime.Actors;
using System.Linq;
using UnityEngine;

namespace Game.Client.UI
{
    /// <summary>
    /// Defines the client-side <c>ISpecialResourceBar</c> contract.
    /// </summary>
    public interface ISpecialResourceBar
    {
        /// <summary>
        /// Initializes the special-resource bar for the specified player actor.
        /// </summary>
        void Initialize(Actor playerActor);
    }

    /// <summary>
    /// Provides the client-side <c>UI_SpecialResourcePanel</c> implementation.
    /// </summary>
    public sealed class UI_SpecialResourcePanel : UI_Panel
    {
        private static UI_SpecialResourcePanel _instance;
        private GameObject _activeResourceBar;
        private Actor _boundActor;
        private GameObject _resourcePrefab;
        private ResourceDefinition _trackedResource;
        /// <summary>
        /// Gets the shared client-side instance.
        /// </summary>
        public static UI_SpecialResourcePanel Instance => _instance;

        protected override void Awake()
        {
            base.Awake();
            _instance = this;
            ResourceEndpoint.onResourcesUpdated += OnResourcesUpdated;
            ActorEndpoint.onActorOwnerChanged += OnActorOwnerChanged;
        }

        private void OnDestroy()
        {
            ResourceEndpoint.onResourcesUpdated -= OnResourcesUpdated;
            ActorEndpoint.onActorOwnerChanged -= OnActorOwnerChanged;
            if (_instance == this)
                _instance = null;
        }

        /// <summary>
        /// Handles the <c>OnPlayerActorAssigned</c> callback.
        /// </summary>
        public void OnPlayerActorAssigned(Actor playerActor)
        {
            if (Game.Shared.Runtime.Runtime.IsServer())
                return;

            if (_activeResourceBar != null)
                Destroy(_activeResourceBar);
            _activeResourceBar = null;
            _boundActor = playerActor;
            _trackedResource = null;
            _resourcePrefab = null;

            if (playerActor != null)
            {
                var definition = ClassDefinitionLibrary.Instance.GetDefinition(
                    ClientAccountManager.ActiveCharacter.ClassID);
                _resourcePrefab = definition.ClassBehaviour != null
                    ? definition.ClassBehaviour.ResourcePrefab : null;
                _trackedResource = definition.ResourceCurves
                    .Select(curve => curve.Resource)
                    .FirstOrDefault(resource => resource.IsSpecial
                        && resource.ReplicationMode != ResourceReplicationMode.Server);
            }

            RefreshResourceBar();
        }

        private void OnResourcesUpdated(Actor actor, ActorResourceContainer resources)
        {
            if (actor == _boundActor && actor == ClientAccountManager.PlayerActor)
                RefreshResourceBar();
        }

        private void OnActorOwnerChanged(Actor actor)
        {
            if (actor == _boundActor
                && (!actor.Owner.HasValue || actor.Owner.Value != PurrNet.NetworkManager.main.localPlayer))
                OnPlayerActorAssigned(null);
        }

        private void RefreshResourceBar()
        {
            bool visible = _boundActor != null && _resourcePrefab != null
                && _trackedResource != null
                && _boundActor.GetComponent<ActorResourceContainer>().TryGetResource(
                    _trackedResource.DefinitionID, out _);

            canvasGroup.alpha = visible ? 1f : 0f;
            canvasGroup.blocksRaycasts = visible;
            canvasGroup.interactable = visible;
            if (!visible || _activeResourceBar != null)
                return;

            _activeResourceBar = Instantiate(_resourcePrefab, transform);
            _activeResourceBar.transform.SetSiblingIndex(0);
            _activeResourceBar.GetComponent<ISpecialResourceBar>()?.Initialize(_boundActor);
        }
    }
}
