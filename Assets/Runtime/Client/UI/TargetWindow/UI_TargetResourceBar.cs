using Game.Shared;
using Game.Shared.Data;
using Game.Shared.Networking;
using Game.Shared.Runtime.Actors;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using Unity.Entities.UniversalDelegates;
using UnityEngine;
using UnityEngine.Serialization;

namespace Game.Client.UI
{
    /// <summary>
    /// Provides the client-side <c>UI_TargetResourceBar</c> implementation.
    /// </summary>
    public sealed class UI_TargetResourceBar : UI_ProgressBar
    {
        [FormerlySerializedAs("trackedResources")]
        [SerializeField] private List<ActorStatDefinition> _trackedResources = new();
        [SerializeField] private List<ResourceDefinition> _resourceDefinitions = new();
        [FormerlySerializedAs("valueText")]
        [SerializeField] private TMP_Text _valueText;
        [FormerlySerializedAs("percentageText")]
        [SerializeField] private TMP_Text _percentageText;

        private Actor _boundTarget;
        private ActorResourceContainer _resources;

        private void Awake()
        {
            SetMaterial(graphics.material);
            ActorEndpoint.onClientLateTargetedActorChanged += OnClientLateTargetedActorChanged;
            ActorEndpoint.onPlayerActorAssigned += OnPlayerActorAssigned;
            ActorEndpoint.onActorOwnerChanged += OnActorOwnerChanged;
            ResourceEndpoint.onResourcesUpdated += OnResourcesUpdated;
            OnPlayerActorAssigned(ClientAccountManager.PlayerActor);
        }

        protected override void OnDestroy()
        {
            ActorEndpoint.onClientLateTargetedActorChanged -= OnClientLateTargetedActorChanged;
            ActorEndpoint.onPlayerActorAssigned -= OnPlayerActorAssigned;
            ActorEndpoint.onActorOwnerChanged -= OnActorOwnerChanged;
            ResourceEndpoint.onResourcesUpdated -= OnResourcesUpdated;
            base.OnDestroy();
        }

        private void OnPlayerActorAssigned(Actor actor)
        {
            BindTarget(actor != null ? actor.Target : null);
        }

        private void OnActorOwnerChanged(Actor actor)
        {
            if (ClientAccountManager.PlayerActor == null
                || (actor == ClientAccountManager.PlayerActor
                    && (!actor.Owner.HasValue || actor.Owner.Value != PurrNet.NetworkManager.main.localPlayer)))
                BindTarget(null);
        }

        private void OnClientLateTargetedActorChanged(Actor oldTarget, Actor newTarget)
        {
            BindTarget(ClientAccountManager.PlayerActor != null ? newTarget : null);
        }

        private void BindTarget(Actor actor)
        {
            _boundTarget = actor;
            _resources = actor != null ? actor.GetComponent<ActorResourceContainer>() : null;
            Refresh();
        }

        private void OnResourcesUpdated(Actor actor, ActorResourceContainer resources)
        {
            if (actor == _boundTarget)
                Refresh();
        }

        private void Refresh()
        {
            if (_resources != null)
            {
                foreach (var definition in _resourceDefinitions)
                {
                    if (definition == null
                        || !_resources.TryGetResource(definition.DefinitionID, out var resource))
                        continue;

                    float progress = resource.EffectiveMaximum > 0f
                        ? resource.CurrentValue / resource.EffectiveMaximum : 0f;
                    SetColor(definition.BarColor);
                    SetProgress(progress);
                    if (_valueText != null)
                        _valueText.text = $"{resource.CurrentValue:0}";
                    if (_percentageText != null)
                        _percentageText.text = $"{progress * 100f:0}%";
                    Show();
                    return;
                }
            }

            SetProgress(0f);
            if (_valueText != null)
                _valueText.text = string.Empty;
            if (_percentageText != null)
                _percentageText.text = string.Empty;
            Hide();
        }

    }
}
