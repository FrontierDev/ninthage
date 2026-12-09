using Game.Shared;
using Game.Shared.Data;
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

        private void Awake()
        {
            SetMaterial(graphics.material);
            Game.Shared.Networking.ActorEndpoint.onClientLateTargetedActorChanged += OnClientLateTargetedActorChanged;
            Game.Shared.Networking.StatEndpoint.onStatsUpdated += OnStatsUpdated;
        }

        private void OnStatsUpdated(Actor actor, ActorStatContainer statContainer)
        {
            if (ClientAccountManager.PlayerActor == null) return;

            if (ClientAccountManager.PlayerActor.Target == actor)
            {
                foreach (var resourceDef in _trackedResources)
                {
                    if (statContainer.TryGetStat(resourceDef.DefinitionID, out StatInstance stat))
                    {
                        float progress = stat.EffectiveMaximum > 0 ? stat.CurrentValue / stat.EffectiveMaximum : 0f;
                        SetProgress(progress);

                        if (_valueText != null)
                            _valueText.text = $"{stat.CurrentValue:0}";

                        if (_percentageText != null)
                            _percentageText.text = $"{progress * 100:0}%";

                        return;
                    }
                }

                SetProgress(0f);
            }
        }

        private void OnClientLateTargetedActorChanged(Game.Shared.Runtime.Actors.Actor oldTarget, Game.Shared.Runtime.Actors.Actor newTarget)
        {
            if (ClientAccountManager.PlayerActor == null) return;

            if (newTarget != null)
            {
                var actorStatContainer = newTarget.GetComponent<ActorStatContainer>();

                foreach (var resourceDef in _trackedResources)
                {
                    if (actorStatContainer.TryGetStat(resourceDef.DefinitionID, out StatInstance stat))
                    {
                        float progress = stat.EffectiveMaximum > 0 ? stat.CurrentValue / stat.EffectiveMaximum : 0f;
                        SetProgress(progress);

                        if (_valueText != null)
                            _valueText.text = $"{stat.CurrentValue:0}";

                        if (_percentageText != null)
                            _percentageText.text = $"{progress * 100:0}%";

                        Show();
                        return;
                    }
                }

                Hide();
            }
            else
            {
                Hide();
            }
        }

    }
}
