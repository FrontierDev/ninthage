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
            var (attackID, attack, power) = ItemTooltipPresentation.GetWeaponContribution(definition);
            bool hasFamily = attackID != null;
            ActorStatDefinition attackDefinition = null;
            if (hasFamily)
            {
                attackDefinition = ActorStatDefinitionLibrary.Instance.GetDefinition(attackID);
                if (attackDefinition == null)
                    throw new InvalidOperationException($"Weapon '{definition.DefinitionID}' requires stat '{attackID}'.");
            }

            bool dirty = base.Bind(item, player);

            _attackIcon.sprite = hasFamily ? attackDefinition.Icon : null;
            _attackValueText.text = hasFamily ? ItemTooltipPresentation.FormatSigned(attack) : string.Empty;
            _attackGroup.SetActive(hasFamily);

            float swing = definition.SwingTimer;
            bool validSwing = !float.IsNaN(swing) && !float.IsInfinity(swing) && swing > 0f;
            bool showDamage = hasFamily && validSwing;

            TooltipText.Set(_weaponDamageText, showDamage
                ? ItemTooltipPresentation.GetSwingDamage(power, swing).ToString("0.##", CultureInfo.InvariantCulture)
                : string.Empty);
            _weaponDamageRow.SetActive(showDamage);

            TooltipText.Set(_swingTimeText, validSwing
                ? swing.ToString("0.0#", CultureInfo.InvariantCulture)
                : string.Empty);
            _swingTimeRow.SetActive(validSwing);

            _offenceGroup.SetActive(hasFamily || validSwing);

            BindStats(_statsText, definition, attackID);
            return dirty;
        }
    }
}
