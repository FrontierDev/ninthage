#if UNITY_EDITOR
using Debug = Game.Shared.Utility.FormattedDebug;
#endif
using Game.Client.UI.Configuration;
using Game.Client.UI.Skin;
using Game.Client.Utility;
using Game.Shared.Data;
using Game.Shared.Runtime.Actors;
using Game.Shared.Runtime.Items;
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

        internal virtual bool Bind(ItemInstance item, PlayerActor player)
        {
            var definition = item.BaseItem;
            TooltipText.Set(_nameText, definition.DisplayName);
            _nameText.color = RarityColor.GetColor(definition.Quality);
            _icon.sprite = definition.Icon;
            _icon.gameObject.SetActive(definition.Icon != null);
            string category = definition.ItemType switch
            {
                ItemType.Weapon => definition.WeaponType.ToString(),
                ItemType.Armor => $"{definition.ArmorWeight} Armour",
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
    }
}
