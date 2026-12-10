using Game.Shared;
using Game.Shared.Data;
using Game.Shared.Networking;
using Game.Shared.Runtime.Actors;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.Serialization;

namespace Game.Client.UI
{
    /// <summary>
    /// Provides the client-side <c>UI_CharacterResourceBar</c> implementation.
    /// </summary>
    public class UI_CharacterResourceBar : UI_ProgressBar
    {
        [FormerlySerializedAs("playerStatContainer")]
        [SerializeField] private ActorStatContainer _playerStatContainer;
        [FormerlySerializedAs("valueText")]
        [SerializeField] private TMP_Text _valueText;
        [FormerlySerializedAs("percentageText")]
        [SerializeField] private TMP_Text _percentageText;
        [FormerlySerializedAs("trackedResources")]
        [SerializeField] private List<ActorStatDefinition> _trackedResources = new();
        [SerializeField] private List<ResourceDefinition> _resourceDefinitions = new();

        private ActorResourceContainer _resources;
        private Actor _boundActor;

        private void Awake()
        {
            ActorEndpoint.onPlayerActorAssigned += OnPlayerActorAssigned;
            ActorEndpoint.onActorOwnerChanged += OnActorOwnerChanged;
            ResourceEndpoint.onResourcesUpdated += OnResourcesUpdated;
            SetMaterial(graphics.material);
            OnPlayerActorAssigned(ClientAccountManager.PlayerActor);
        }

        protected override void OnDestroy()
        {
            ActorEndpoint.onPlayerActorAssigned -= OnPlayerActorAssigned;
            ActorEndpoint.onActorOwnerChanged -= OnActorOwnerChanged;
            ResourceEndpoint.onResourcesUpdated -= OnResourcesUpdated;
            base.OnDestroy();
        }

        private void OnPlayerActorAssigned(Actor actor)
        {
            _boundActor = actor;
            _resources = actor != null ? actor.GetComponent<ActorResourceContainer>() : null;
            Refresh();
        }

        private void OnActorOwnerChanged(Actor actor)
        {
            if (actor == _boundActor && (!actor.Owner.HasValue || actor.Owner.Value != PurrNet.NetworkManager.main.localPlayer))
                OnPlayerActorAssigned(null);
        }

        private void OnResourcesUpdated(Actor actor, ActorResourceContainer resources)
        {
            if (actor == _boundActor && actor == ClientAccountManager.PlayerActor)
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
