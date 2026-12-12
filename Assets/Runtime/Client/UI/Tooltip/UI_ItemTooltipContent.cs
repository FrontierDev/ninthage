#if UNITY_EDITOR
using Debug = Game.Shared.Utility.FormattedDebug;
#endif
using Game.Client.UI.Configuration;
using Game.Client.UI.Skin;
using Game.Client.Utility;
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
    /// <summary>Displays an item's identity, description and requirements.</summary>
    public class UI_ItemTooltipContent : MonoBehaviour
    {
        [SerializeField] private TMP_Text _nameText;
        [SerializeField] private TMP_Text _categoryText;
        [SerializeField] private TMP_Text _descriptionText;
        [SerializeField] private TMP_Text _requirementsText;
        [SerializeField] private Image _icon;
        [SerializeField] private UI_Skin _skin;
        private Material _iconMaterialInstance;

        private void Awake()
        {
            _iconMaterialInstance = new Material(_icon.material);
            _icon.material = _iconMaterialInstance;
            UIShaderProperties.SetHover(_icon, false);
            UIShaderProperties.SetPressed(_icon, false);
        }

        private void OnDestroy()
        {
            if (_iconMaterialInstance != null)
                Destroy(_iconMaterialInstance);
        }

#if UNITY_EDITOR
        protected virtual void OnValidate()
        {
            if (_nameText == null || _categoryText == null || _descriptionText == null
                || _requirementsText == null || _icon == null || _skin == null
                || !_nameText.transform.IsChildOf(transform) || !_categoryText.transform.IsChildOf(transform)
                || !_descriptionText.transform.IsChildOf(transform) || !_requirementsText.transform.IsChildOf(transform)
                || !_icon.transform.IsChildOf(transform) || !_skin.transform.IsChildOf(transform)
                || _nameText.transform == transform || _categoryText.transform == transform
                || _descriptionText.transform == transform || _requirementsText.transform == transform
                || _icon.transform == transform
                || _nameText == _categoryText || _nameText == _descriptionText || _nameText == _requirementsText
                || _categoryText == _descriptionText || _categoryText == _requirementsText
                || _descriptionText == _requirementsText || _skin.Configuration == null)
                Debug.Error($"'{name}' requires owned item fields and a configured skin.");

            if (_icon != null && (_icon.material == null
                || !_icon.material.HasProperty("_IconTex") || !_icon.material.HasProperty("_IconAmount")
                || !_icon.material.HasProperty("_RarityColor") || !_icon.material.HasProperty("_RarityAmount")
                || !_icon.material.HasProperty("_HoverAmount") || !_icon.material.HasProperty("_PressedAmount")))
                Debug.Error($"'{name}' requires an icon material with slot shader properties.");
        }
#endif

        protected static float GetStatTotal(ItemDefinition definition, string statID)
        {
            float total = 0f;
            foreach (var entry in definition.Stats)
                if (entry.Stat.DefinitionID == statID)
                    total += entry.Value;
            return total;
        }

        protected static string FormatSigned(float value) =>
            value.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture);

        protected static void BindStats(TMP_Text field, ItemDefinition definition,
            string excludedID1, string excludedID2 = null, string excludedID3 = null)
        {
            var body = new StringBuilder();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in definition.Stats)
            {
                string statID = entry.Stat.DefinitionID;
                if (statID == excludedID1 || statID == excludedID2
                    || statID == excludedID3 || !seen.Add(statID))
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

            TooltipText.Set(field, body.ToString());
        }

        internal virtual bool Bind(ItemInstance item, PlayerActor player)
        {
            var definition = item.BaseItem;
            TooltipText.Set(_nameText, definition.DisplayName);
            _nameText.color = RarityColor.GetColor(definition.Quality);
            var texture = definition.Icon != null ? definition.Icon.texture : null;
            UIShaderProperties.SetIcon(_icon, texture);
            UIShaderProperties.SetIconVisible(_icon, texture != null);
            UIShaderProperties.SetRarityColor(_icon, RarityColor.GetColor(definition.Quality));
            UIShaderProperties.SetRarityVisible(_icon, texture != null);
            _icon.gameObject.SetActive(texture != null);
            string category = definition.ItemType switch
            {
                ItemType.Weapon => GetWeaponCategory(definition),
                ItemType.Armor => GetArmourCategory(definition),
                ItemType.Consumable => "Consumable",
                ItemType.Material => "Material",
                _ => string.Empty
            };
            TooltipText.Set(_categoryText, category);
            TooltipText.Set(_descriptionText, definition.Description);
            var requirements = new StringBuilder();
            string danger = ColorUtility.ToHtmlStringRGB(_skin.Configuration.GetColor(UITokens.Color.Danger));
            foreach (var condition in definition.Conditions)
            {
                string line = condition.GetTooltipLine();
                if (string.IsNullOrWhiteSpace(line))
                    continue;
                if (requirements.Length != 0)
                    requirements.AppendLine();
                if (player != null && player.CharacterData != null && !condition.Evaluate(player))
                    requirements.Append("<color=#").Append(danger).Append('>').Append(line).Append("</color>");
                else
                    requirements.Append(line);
            }
            TooltipText.Set(_requirementsText, requirements.ToString());
            return true;
        }

        private static string GetArmourCategory(ItemDefinition definition)
        {
            var slots = new List<string>();
            foreach (var slot in definition.ValidSlots)
            {
                if (slot == ItemSlot.None)
                    continue;

                string label = slot switch
                {
                    ItemSlot.Ring1 or ItemSlot.Ring2 => "Ring",
                    ItemSlot.MainHand => "Main Hand",
                    ItemSlot.OffHand => "Off Hand",
                    _ => slot.ToString()
                };

                if (!slots.Contains(label))
                    slots.Add(label);
            }

            string category = $"{definition.Quality} {definition.ArmorWeight}";
            return slots.Count == 0
                ? $"{category} Armour"
                : $"{category} {string.Join("/", slots)}";
        }

        private static string GetWeaponCategory(ItemDefinition definition)
        {
            string weaponType = definition.WeaponType.ToString();
            if (definition.IsTwoHanded)
                return $"Two-handed {weaponType.ToLowerInvariant()}";

            bool mainHand = false;
            bool offHand = false;
            foreach (var slot in definition.ValidSlots)
            {
                if (slot == ItemSlot.MainHand)
                    mainHand = true;
                else if (slot == ItemSlot.OffHand)
                    offHand = true;
            }

            if (mainHand && !offHand)
                return $"One-handed {weaponType.ToLowerInvariant()}";
            if (offHand && !mainHand)
                return $"Off-hand {weaponType.ToLowerInvariant()}";

            return weaponType;
        }
    }
}
