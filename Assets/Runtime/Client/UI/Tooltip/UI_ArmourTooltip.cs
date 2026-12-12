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
    /// <summary>Displays an armour item's defensive contributions.</summary>
    public sealed class UI_ArmourTooltip : UI_ItemTooltipContent
    {
        private static readonly string[] RESISTANCE_IDS =
        {
            "physical_resistance",
            "air_resistance",
            "earth_resistance",
            "fire_resistance",
            "water_resistance",
            "spirit_resistance"
        };

        [SerializeField] private GameObject _defensiveGroup;
        [SerializeField] private GameObject _defenceGroup;
        [SerializeField] private TMP_Text _defenceValueText;
        [SerializeField] private GameObject _physicalResistanceGroup;
        [SerializeField] private Image _physicalResistanceIcon;
        [SerializeField] private TMP_Text _physicalResistanceValueText;
        [SerializeField] private GameObject _additionalResistanceGroup;
        [SerializeField] private Image _additionalResistanceIcon;
        [SerializeField] private TMP_Text _additionalResistanceValueText;
        [SerializeField] private TMP_Text _statsText;

#if UNITY_EDITOR
        protected override void OnValidate()
        {
            base.OnValidate();
            if (_defensiveGroup == null || _defenceGroup == null || _defenceValueText == null
                || _physicalResistanceGroup == null || _physicalResistanceIcon == null || _physicalResistanceValueText == null
                || _additionalResistanceGroup == null || _additionalResistanceIcon == null || _additionalResistanceValueText == null
                || _statsText == null
                || !_defensiveGroup.transform.IsChildOf(transform) || _defensiveGroup.transform == transform
                || _defenceGroup.transform.parent != _defensiveGroup.transform
                || _physicalResistanceGroup.transform.parent != _defensiveGroup.transform
                || _additionalResistanceGroup.transform.parent != _defensiveGroup.transform
                || _defenceGroup == _physicalResistanceGroup || _defenceGroup == _additionalResistanceGroup
                || _physicalResistanceGroup == _additionalResistanceGroup
                || !_defenceValueText.transform.IsChildOf(_defenceGroup.transform) || _defenceValueText.transform == _defenceGroup.transform
                || !_physicalResistanceIcon.transform.IsChildOf(_physicalResistanceGroup.transform) || _physicalResistanceIcon.transform == _physicalResistanceGroup.transform
                || !_physicalResistanceValueText.transform.IsChildOf(_physicalResistanceGroup.transform) || _physicalResistanceValueText.transform == _physicalResistanceGroup.transform
                || !_additionalResistanceIcon.transform.IsChildOf(_additionalResistanceGroup.transform) || _additionalResistanceIcon.transform == _additionalResistanceGroup.transform
                || !_additionalResistanceValueText.transform.IsChildOf(_additionalResistanceGroup.transform) || _additionalResistanceValueText.transform == _additionalResistanceGroup.transform
                || !_statsText.transform.IsChildOf(transform) || _statsText.transform == transform
                || _statsText.transform.IsChildOf(_defensiveGroup.transform)
                || _defenceValueText == _physicalResistanceValueText || _defenceValueText == _additionalResistanceValueText || _defenceValueText == _statsText
                || _physicalResistanceValueText == _additionalResistanceValueText || _physicalResistanceValueText == _statsText || _additionalResistanceValueText == _statsText)
                Debug.Error($"'{name}' requires distinct owned armour fields.");
        }
#endif

        internal override bool Bind(ItemInstance item, PlayerActor player)
        {
            bool dirty = base.Bind(item, player);
            var definition = item.BaseItem;

            float defence = GetStatTotal(definition, "defence");
            _defenceValueText.text = defence != 0f
                ? FormatSigned(defence) : string.Empty;
            _defenceGroup.SetActive(defence != 0f);

            string firstID = null;
            string secondID = null;
            float firstValue = 0f;
            float secondValue = 0f;

            foreach (string statID in RESISTANCE_IDS)
            {
                float value = GetStatTotal(definition, statID);
                if (value == 0f)
                    continue;

                if (firstID == null)
                {
                    firstID = statID;
                    firstValue = value;
                }
                else
                {
                    secondID = statID;
                    secondValue = value;
                }
            }

            // One non-physical resistance occupies the additional slot.
            // Two non-physical resistances use both slots, in canonical order.
            if (firstID != null && firstID != RESISTANCE_IDS[0] && secondID == null)
            {
                secondID = firstID;
                secondValue = firstValue;
                firstID = null;
                firstValue = 0f;
            }

            BindResistance(_physicalResistanceGroup, _physicalResistanceIcon,
                _physicalResistanceValueText, firstID, firstValue);
            BindResistance(_additionalResistanceGroup, _additionalResistanceIcon,
                _additionalResistanceValueText, secondID, secondValue);

            _defensiveGroup.SetActive(defence != 0f || firstID != null || secondID != null);
            BindStats(_statsText, definition, "defence", firstID, secondID);
            return dirty;
        }

        private static void BindResistance(GameObject group, Image icon,
            TMP_Text valueText, string statID, float value)
        {
            if (statID == null)
            {
                icon.sprite = null;
                valueText.text = string.Empty;
                group.SetActive(false);
                return;
            }

            var stat = ActorStatDefinitionLibrary.Instance.GetDefinition(statID);
            if (stat == null)
                throw new InvalidOperationException($"Missing resistance stat definition '{statID}'.");

            icon.sprite = stat.Icon;
            valueText.text = value.ToString("0.##", CultureInfo.InvariantCulture);
            group.SetActive(true);
        }
    }
}
