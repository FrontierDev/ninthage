#if UNITY_EDITOR
using Debug = Game.Shared.Utility.FormattedDebug;
#endif
using Game.Shared.Data;
using Game.Shared.Runtime.Actors;
using Game.Shared.Runtime.Items;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Game.Client.UI.Tooltip
{
    /// <summary>Displays authored weapon contributions and swing properties.</summary>
    public sealed class UI_WeaponTooltip : UI_ItemTooltipContent
    {
        private static readonly (string AttackID, string PowerID)[] OFFENCE_FAMILIES =
        {
            ("melee_attack", "melee_ap"),
            ("ranged_attack", "ranged_ap"),
            ("spell_attack", "spell_ap")
        };

        [SerializeField] private GameObject _offenceGroup;
        [SerializeField] private GameObject _attackGroup;
        [SerializeField] private Image _attackIcon;
        [SerializeField] private TMP_Text _attackValueText;
        [SerializeField] private GameObject _weaponDamageRow;
        [SerializeField] private TMP_Text _weaponDamageText;
        [SerializeField] private GameObject _swingTimeRow;
        [SerializeField] private TMP_Text _swingTimeText;
        [SerializeField] private TMP_Text _statsText;

#if UNITY_EDITOR
        protected override void OnValidate()
        {
            base.OnValidate();
            if (_offenceGroup == null || _attackGroup == null || _attackIcon == null || _attackValueText == null
                || _weaponDamageRow == null || _weaponDamageText == null || _swingTimeRow == null
                || _swingTimeText == null || _statsText == null
                || !_offenceGroup.transform.IsChildOf(transform) || _offenceGroup.transform == transform
                || !_attackGroup.transform.IsChildOf(_offenceGroup.transform) || _attackGroup == _offenceGroup
                || !_weaponDamageRow.transform.IsChildOf(_offenceGroup.transform) || _weaponDamageRow == _offenceGroup
                || !_swingTimeRow.transform.IsChildOf(_offenceGroup.transform) || _swingTimeRow == _offenceGroup
                || _attackGroup == _weaponDamageRow || _attackGroup == _swingTimeRow || _weaponDamageRow == _swingTimeRow
                || !_attackIcon.transform.IsChildOf(_attackGroup.transform) || _attackIcon.transform == _attackGroup.transform
                || !_attackValueText.transform.IsChildOf(_attackGroup.transform) || _attackValueText.transform == _attackGroup.transform
                || !_weaponDamageText.transform.IsChildOf(_weaponDamageRow.transform) || _weaponDamageText.transform == _weaponDamageRow.transform
                || !_swingTimeText.transform.IsChildOf(_swingTimeRow.transform) || _swingTimeText.transform == _swingTimeRow.transform
                || !_statsText.transform.IsChildOf(transform) || _statsText.transform == transform
                || _statsText.transform.IsChildOf(_offenceGroup.transform)
                || _attackValueText == _weaponDamageText || _attackValueText == _swingTimeText || _attackValueText == _statsText
                || _weaponDamageText == _swingTimeText || _weaponDamageText == _statsText || _swingTimeText == _statsText)
                Debug.Error($"'{name}' requires distinct owned weapon fields.");
        }
#endif

        internal override bool Bind(ItemInstance item, PlayerActor player)
        {
            var definition = item.BaseItem;
            int familyIndex = -1;
            float attack = 0f;
            float power = 0f;
            for (int i = 0; i < OFFENCE_FAMILIES.Length; i++)
            {
                float candidateAttack = GetStatTotal(definition, OFFENCE_FAMILIES[i].AttackID);
                float candidatePower = GetStatTotal(definition, OFFENCE_FAMILIES[i].PowerID);
                if (candidateAttack == 0f && candidatePower == 0f)
                    continue;
                if (familyIndex != -1)
                    throw new InvalidOperationException($"Weapon '{definition.DefinitionID}' has multiple offensive families.");
                familyIndex = i;
                attack = candidateAttack;
                power = candidatePower;
            }

            ActorStatDefinition attackDefinition = null;
            if (familyIndex >= 0)
            {
                attackDefinition = ActorStatDefinitionLibrary.Instance.GetDefinition(OFFENCE_FAMILIES[familyIndex].AttackID);
                if (attackDefinition == null)
                    throw new InvalidOperationException($"Weapon '{definition.DefinitionID}' requires stat '{OFFENCE_FAMILIES[familyIndex].AttackID}'.");
            }

            bool dirty = base.Bind(item, player);
            bool hasFamily = familyIndex >= 0;

            _attackIcon.sprite = hasFamily ? attackDefinition.Icon : null;
            _attackValueText.text = hasFamily ? FormatSigned(attack) : string.Empty;
            _attackGroup.SetActive(hasFamily);

            float swing = definition.SwingTimer;
            bool validSwing = !float.IsNaN(swing) && !float.IsInfinity(swing) && swing > 0f;
            bool showDamage = hasFamily && validSwing;

            TooltipText.Set(_weaponDamageText, showDamage
                ? (power * swing / 3f).ToString("0.##", CultureInfo.InvariantCulture)
                : string.Empty);
            _weaponDamageRow.SetActive(showDamage);

            TooltipText.Set(_swingTimeText, validSwing
                ? swing.ToString("0.0#", CultureInfo.InvariantCulture)
                : string.Empty);
            _swingTimeRow.SetActive(validSwing);

            _offenceGroup.SetActive(hasFamily || validSwing);

            BindStats(definition, hasFamily ? OFFENCE_FAMILIES[familyIndex].AttackID : null);
            return dirty;
        }

        private void BindStats(ItemDefinition definition, string attackID)
        {
            var body = new StringBuilder();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in definition.Stats)
            {
                string statID = entry.Stat.DefinitionID;
                if (statID == attackID || !seen.Add(statID))
                    continue;

                float value = GetStatTotal(definition, statID);
                if (value == 0f)
                    continue;

                if (body.Length != 0)
                    body.AppendLine();

                body.Append(FormatSigned(value));
                if (statID == "critical_damage")
                    body.Append('%');

                body.Append(' ').Append(entry.Stat.DisplayName);
            }

            TooltipText.Set(_statsText, body.ToString());
        }
    }
}
