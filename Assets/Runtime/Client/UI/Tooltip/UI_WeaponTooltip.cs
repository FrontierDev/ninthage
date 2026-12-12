#if UNITY_EDITOR
using Debug = Game.Shared.Utility.FormattedDebug;
#endif
using Game.Shared.Data;
using Game.Shared.Runtime.Actors;
using Game.Shared.Runtime.Items;
using System;
using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Game.Client.UI.Tooltip
{
    /// <summary>Displays authored weapon contributions and swing properties.</summary>
    public sealed class UI_WeaponTooltip : UI_ItemTooltipContent
    {
        private static readonly (string AttackID, string PowerID, string Label)[] OFFENCE_FAMILIES =
        {
            ("melee_attack", "melee_ap", "Melee"),
            ("ranged_attack", "ranged_ap", "Ranged"),
            ("spell_attack", "spell_ap", "Spell")
        };

        [SerializeField] private GameObject _offenceGroup;
        [SerializeField] private Image _attackIcon;
        [SerializeField] private TMP_Text _attackValueText;
        [SerializeField] private TMP_Text _powerValueText;
        [SerializeField] private TMP_Text _familyLabelText;
        [SerializeField] private TMP_Text _weaponDamageText;
        [SerializeField] private TMP_Text _swingTimeText;

#if UNITY_EDITOR
        protected override void OnValidate()
        {
            base.OnValidate();
            if (_offenceGroup == null || _attackIcon == null || _attackValueText == null
                || _powerValueText == null || _familyLabelText == null || _weaponDamageText == null || _swingTimeText == null
                || !_offenceGroup.transform.IsChildOf(transform) || _offenceGroup.transform == transform
                || !_attackIcon.transform.IsChildOf(_offenceGroup.transform)
                || !_attackValueText.transform.IsChildOf(_offenceGroup.transform) || !_powerValueText.transform.IsChildOf(_offenceGroup.transform)
                || !_familyLabelText.transform.IsChildOf(_offenceGroup.transform) || !_weaponDamageText.transform.IsChildOf(transform)
                || !_swingTimeText.transform.IsChildOf(transform) || _attackValueText == _powerValueText
                || _attackValueText == _familyLabelText || _attackValueText == _weaponDamageText || _attackValueText == _swingTimeText
                || _powerValueText == _familyLabelText || _powerValueText == _weaponDamageText || _powerValueText == _swingTimeText
                || _familyLabelText == _weaponDamageText || _familyLabelText == _swingTimeText || _weaponDamageText == _swingTimeText)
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
            if (familyIndex >= 0)
            {
                _attackValueText.text = FormatSigned(attack);
                _powerValueText.text = FormatSigned(power);
                _familyLabelText.text = OFFENCE_FAMILIES[familyIndex].Label;
                _attackIcon.sprite = attackDefinition.Icon;
                _offenceGroup.SetActive(true);
            }
            else
            {
                _attackValueText.text = string.Empty;
                _powerValueText.text = string.Empty;
                _familyLabelText.text = string.Empty;
                _attackIcon.sprite = null;
                _offenceGroup.SetActive(false);
            }

            float swing = definition.SwingTimer;
            bool validSwing = !float.IsNaN(swing) && !float.IsInfinity(swing) && swing > 0f;
            TooltipText.Set(_swingTimeText, validSwing ? swing.ToString("0.##", CultureInfo.InvariantCulture) + "s" : null);
            TooltipText.Set(_weaponDamageText, validSwing && familyIndex >= 0
                ? (power * swing / 3f).ToString("0.##", CultureInfo.InvariantCulture) + " damage" : null);
            return dirty;
        }
    }
}
