using System;
using System.Collections.Generic;
using System.Globalization;
using Game.Client.UI;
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
            _primaryValueText.text = ValueText(_primaryDefinition);
            if (_secondaryValueText != null)
                _secondaryValueText.text = ValueText(_secondaryDefinition);
            if (UI_TooltipWindow.Instance != null && UI_TooltipWindow.Instance.IsOwnedBy(this))
                ShowTooltip();
        }

        internal void DismissTooltip()
        {
            if (UI_TooltipWindow.Instance != null && UI_TooltipWindow.Instance.IsOwnedBy(this))
                UI_TooltipWindow.Instance.HideImmediate();
        }

        /// <inheritdoc/>
        public void OnPointerEnter(PointerEventData eventData)
        {
            ShowTooltip();
        }

        /// <inheritdoc/>
        public void OnPointerExit(PointerEventData eventData)
        {
            DismissTooltip();
        }

        private void OnDisable()
        {
            DismissTooltip();
        }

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

        private string ValueText(DataDefinition definition)
        {
            return TryReadValue(definition, _stats, _resources, out float value)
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
            var tooltip = UI_TooltipWindow.Instance;
            if (tooltip == null)
                return;

            var lines = new List<UI_TooltipLine>();
            var seen = new HashSet<DataDefinition>();
            AddDefinition(lines, seen, _primaryDefinition, _primaryLabel);
            if (_secondaryValueText != null)
            {
                if (_secondaryDefinition != null && seen.Contains(_secondaryDefinition))
                    AddLine(lines, _secondaryLabel, ValueText(_secondaryDefinition));
                else
                    AddDefinition(lines, seen, _secondaryDefinition, _secondaryLabel);
            }

            if (_primaryDefinition is ResourceDefinition resourceDefinition)
            {
                ResourceInstance resource = default;
                bool available = resourceDefinition.ReplicationMode != ResourceReplicationMode.Server
                    && _resources != null && _resources.TryGetResource(resourceDefinition.DefinitionID, out resource);
                AddLine(lines, "Current", available ? FormatValue(resourceDefinition, resource.CurrentValue) : "—");
                AddLine(lines, "Intrinsic maximum", available ? FormatValue(resourceDefinition, resource.IntrinsicMaximum) : "—");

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
                    AddLine(lines, "Intrinsic recovery / 5s in combat" + suffix,
                        recoveryAvailable ? FormatValue(resourceDefinition, resource.IntrinsicMaximum * inCombat * 5f) : "—");
                    AddLine(lines, "Intrinsic recovery / 5s out of combat" + suffix,
                        recoveryAvailable ? FormatValue(resourceDefinition, resource.IntrinsicMaximum * outOfCombat * 5f) : "—");
                }
            }

            if (_detailDefinitions != null)
                foreach (var definition in _detailDefinitions)
                    AddDefinition(lines, seen, definition, definition.DisplayName);

            tooltip.Show(_heading, lines.ToArray(), string.Empty, _icon != null ? _icon.sprite : null, this);
            tooltip.SetPosition(transform, 4f);
        }

        private void AddDefinition(List<UI_TooltipLine> lines, HashSet<DataDefinition> seen,
            DataDefinition definition, string label)
        {
            if (definition != null && !seen.Add(definition))
                return;
            AddLine(lines, label, ValueText(definition));
            string description = definition is ActorStatDefinition stat ? stat.Description
                : definition is ResourceDefinition resource ? resource.Description : null;
            if (!string.IsNullOrEmpty(description))
                lines.Add(new UI_TooltipLine { text = new[] { PlaceholderText.ResolveAll(description) } });
        }

        private static void AddLine(List<UI_TooltipLine> lines, string label, string value)
        {
            lines.Add(new UI_TooltipLine { text = new[] { label, value } });
        }
    }
}
