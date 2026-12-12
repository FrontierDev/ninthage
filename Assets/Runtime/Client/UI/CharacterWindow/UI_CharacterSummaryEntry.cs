using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Game.Client.UI.Tooltip;
using Game.Client.Utility;
using Game.Shared.Data;
using Game.Shared.Runtime.Actors;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Game.Client.UI.CharacterWindow
{
    /// <summary>Displays one authored character summary entry and its details.</summary>
    public sealed class UI_CharacterSummaryEntry : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
    {
        [SerializeField] private string _heading;
        [SerializeField] private string _primaryLabel;
        [SerializeField] private string _secondaryLabel;
        [SerializeField] private DataDefinition _primaryDefinition;
        [SerializeField] private DataDefinition _secondaryDefinition;
        [SerializeField] private DataDefinition[] _detailDefinitions;
        [SerializeField] private Image _icon;
        [SerializeField] private TMP_Text _primaryValueText;
        [SerializeField] private TMP_Text _secondaryValueText;

        private ActorStatContainer _stats;
        private ActorResourceContainer _resources;
        private ClassDefinition _classDefinition;

        internal DataDefinition PrimaryDefinition => _primaryDefinition;

        internal void ValidateConfiguration()
        {
            if (string.IsNullOrWhiteSpace(_heading))
                throw new InvalidOperationException($"'{name}' requires _heading.");
            if (string.IsNullOrWhiteSpace(_primaryLabel))
                throw new InvalidOperationException($"'{name}' requires _primaryLabel.");
            if (_primaryValueText == null)
                throw new InvalidOperationException($"'{name}' requires _primaryValueText.");
            bool hasSecondaryLabel = !string.IsNullOrWhiteSpace(_secondaryLabel);
            if (hasSecondaryLabel != (_secondaryValueText != null))
                throw new InvalidOperationException($"'{name}' requires _secondaryLabel and _secondaryValueText together.");
            if (!hasSecondaryLabel && _secondaryDefinition != null)
                throw new InvalidOperationException($"'{name}' cannot have _secondaryDefinition without a secondary field.");

            ValidateDefinition(_primaryDefinition, nameof(_primaryDefinition));
            ValidateDefinition(_secondaryDefinition, nameof(_secondaryDefinition));
            if (_detailDefinitions != null)
            {
                foreach (var definition in _detailDefinitions)
                {
                    if (definition == null)
                        throw new InvalidOperationException($"'{name}' requires nonnull _detailDefinitions elements.");
                    ValidateDefinition(definition, nameof(_detailDefinitions));
                }
            }

            if (_icon != null)
            {
                Sprite sprite = DefinitionIcon(_primaryDefinition) ?? DefinitionIcon(_secondaryDefinition);
                if (sprite != null)
                    _icon.sprite = sprite;
                _icon.enabled = _icon.sprite != null;
            }
        }

        private void ValidateDefinition(DataDefinition definition, string field)
        {
            if (definition != null && !(definition is ActorStatDefinition) && !(definition is ResourceDefinition))
                throw new InvalidOperationException($"'{name}' has an unsupported definition in {field}.");
        }

        internal bool IsManaEntry() =>
            _primaryDefinition is ResourceDefinition resource
            && resource.DefinitionID == "mana"
            && resource.ReplicationMode != ResourceReplicationMode.Server;

        internal void Refresh(ActorStatContainer stats, ActorResourceContainer resources, ClassDefinition classDefinition)
        {
            _stats = stats;
            _resources = resources;
            _classDefinition = classDefinition;
            _primaryValueText.text = ValueText(_primaryDefinition, stats, resources);
            if (_secondaryValueText != null)
                _secondaryValueText.text = ValueText(_secondaryDefinition, stats, resources);
            if (UI_TooltipManager.Instance?.IsOwnedBy(this) == true)
                ShowTooltip();
        }

        internal void DismissTooltip() => UI_TooltipManager.Instance?.Hide(this);

        /// <inheritdoc/>
        public void OnPointerEnter(PointerEventData eventData) => ShowTooltip();

        /// <inheritdoc/>
        public void OnPointerExit(PointerEventData eventData) => DismissTooltip();

        private void OnDisable() => DismissTooltip();

        private static bool TryReadValue(DataDefinition definition, ActorStatContainer stats,
            ActorResourceContainer resources, out float value)
        {
            value = 0f;
            if (definition is ActorStatDefinition statDefinition
                && statDefinition.ReplicationMode != ActorStatReplicationMode.Server
                && stats != null && stats.TryGetStat(statDefinition.DefinitionID, out var stat))
            {
                value = stat.CurrentValue;
                return true;
            }
            else if (definition is ResourceDefinition resourceDefinition
                && resourceDefinition.ReplicationMode != ResourceReplicationMode.Server
                && resources != null && resources.TryGetResource(resourceDefinition.DefinitionID, out var resource))
            {
                value = resource.EffectiveMaximum;
                return true;
            }
            return false;
        }

        private static string FormatValue(DataDefinition definition, float value)
        {
            return value.ToString("0.##", CultureInfo.InvariantCulture)
                + (definition != null && definition.DefinitionID == "critical_damage" && definition is ActorStatDefinition ? "%" : "");
        }

        private string ValueText(DataDefinition definition, ActorStatContainer stats, ActorResourceContainer resources)
        {
            return TryReadValue(definition, stats, resources, out float value)
                ? FormatValue(definition, value) : "—";
        }

        private static Sprite DefinitionIcon(DataDefinition definition)
        {
            if (definition is ActorStatDefinition stat)
                return stat.Icon;
            if (definition is ResourceDefinition resource)
                return resource.Icon;
            return null;
        }

        private void ShowTooltip()
        {
            var tooltip = UI_TooltipManager.Instance;
            if (tooltip == null)
                return;

            var body = new StringBuilder();
            var seen = new HashSet<DataDefinition>();
            AddDefinition(body, seen, _primaryDefinition, _primaryLabel);
            if (_secondaryValueText != null)
            {
                if (_secondaryDefinition != null && seen.Contains(_secondaryDefinition))
                    AddLine(body, _secondaryLabel, ValueText(_secondaryDefinition, _stats, _resources));
                else
                    AddDefinition(body, seen, _secondaryDefinition, _secondaryLabel);
            }

            if (_primaryDefinition is ResourceDefinition resourceDefinition)
            {
                ResourceInstance resource = default;
                bool available = resourceDefinition.ReplicationMode != ResourceReplicationMode.Server
                    && _resources != null && _resources.TryGetResource(resourceDefinition.DefinitionID, out resource);
                AddLine(body, "Current", available ? FormatValue(resourceDefinition, resource.CurrentValue) : "—");
                AddLine(body, "Intrinsic maximum", available ? FormatValue(resourceDefinition, resource.IntrinsicMaximum) : "—");

                bool health = resourceDefinition.DefinitionID == "health";
                bool mana = resourceDefinition.DefinitionID == "mana";
                if (health || mana)
                {
                    bool recoveryAvailable = available && _classDefinition != null;
                    float inCombat = health ? _classDefinition?.HealthRecoveryInCombatPerSecond ?? 0f
                        : _classDefinition?.ManaRecoveryInCombatPerSecond ?? 0f;
                    float outOfCombat = health ? _classDefinition?.HealthRecoveryOutOfCombatPerSecond ?? 0f
                        : _classDefinition?.ManaRecoveryOutOfCombatPerSecond ?? 0f;
                    string suffix = health ? " (before Injury suppression)" : "";
                    AddLine(body, "Intrinsic recovery / 5s in combat" + suffix,
                        recoveryAvailable ? FormatValue(resourceDefinition, resource.IntrinsicMaximum * inCombat * 5f) : "—");
                    AddLine(body, "Intrinsic recovery / 5s out of combat" + suffix,
                        recoveryAvailable ? FormatValue(resourceDefinition, resource.IntrinsicMaximum * outOfCombat * 5f) : "—");
                }
            }

            if (_detailDefinitions != null)
                foreach (var definition in _detailDefinitions)
                    AddDefinition(body, seen, definition, definition.DisplayName);

            tooltip.ShowSimple(this, (RectTransform)transform, _heading, body.ToString());
        }

        private static void AddLine(StringBuilder body, string label, string value)
        {
            if (body.Length != 0)
                body.AppendLine();
            body.Append(label).Append(": ").Append(value);
        }

        private void AddDefinition(StringBuilder body, HashSet<DataDefinition> seen,
            DataDefinition definition, string label)
        {
            if (definition != null && !seen.Add(definition))
                return;
            AddLine(body, label, ValueText(definition, _stats, _resources));
            string description = definition is ActorStatDefinition stat ? stat.Description
                : definition is ResourceDefinition resource ? resource.Description : null;
            if (!string.IsNullOrEmpty(description))
                body.AppendLine().Append(PlaceholderText.ResolveAll(description));
        }
    }
}
