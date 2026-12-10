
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
    /// Provides the client-side <c>UI_InstabilityBar</c> implementation.
    /// </summary>
    public class UI_InstabilityBar : UI_ProgressBar, ISpecialResourceBar
    {
        [FormerlySerializedAs("playerStatContainer")]
        [SerializeField] private ActorStatContainer _playerStatContainer;
        private Actor _boundActor;
        private ActorResourceContainer _resources;

        /// <summary>
        /// Executes the client-side <c>Initialize</c> operation.
        /// </summary>
        public void Initialize(Actor playerActor)
        {
            ResourceEndpoint.onResourcesUpdated -= OnResourcesUpdated;
            _boundActor = playerActor;
            _resources = playerActor != null
                ? playerActor.GetComponent<ActorResourceContainer>() : null;
            SetMaterial(graphics.material);
            ResourceEndpoint.onResourcesUpdated += OnResourcesUpdated;
            Refresh();
        }

        protected override void OnDestroy()
        {
            ResourceEndpoint.onResourcesUpdated -= OnResourcesUpdated;
            base.OnDestroy();
        }

        private void OnResourcesUpdated(Actor actor, ActorResourceContainer resources)
        {
            if (actor == _boundActor)
                Refresh();
        }

        private void Refresh()
        {
            if (_resources != null && _resources.TryGetResource("instability", out var resource))
            {
                SetProgress(resource.EffectiveMaximum > 0f
                    ? resource.CurrentValue / resource.EffectiveMaximum : 0f);
                SetColor(ResourceDefinitionLibrary.Instance.GetDefinition("instability").BarColor);
                Show();
                return;
            }

            SetProgress(0f);
            Hide();
        }
    }
}
