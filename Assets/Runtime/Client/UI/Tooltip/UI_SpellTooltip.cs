#if UNITY_EDITOR
using Debug = Game.Shared.Utility.FormattedDebug;
#endif
using Game.Client.Utility;
using Game.Shared;
using Game.Shared.Data;
using Game.Shared.Runtime.Actors;
using System.Globalization;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Game.Client.UI.Tooltip
{
    /// <summary>Displays an authored spell and its effective casting attributes.</summary>
    public sealed class UI_SpellTooltip : MonoBehaviour
    {
        [SerializeField] private TMP_Text _nameText;
        [SerializeField] private TMP_Text _rankText;
        [SerializeField] private GameObject _attributesGroup;
        [SerializeField] private GameObject _row1;
        [SerializeField] private GameObject _costGroup;
        [SerializeField] private Image _costIcon;
        [SerializeField] private TMP_Text _costText;
        [SerializeField] private GameObject _cooldownGroup;
        [SerializeField] private TMP_Text _cooldownText;
        [SerializeField] private GameObject _row2;
        [SerializeField] private GameObject _castGroup;
        [SerializeField] private TMP_Text _castText;
        [SerializeField] private GameObject _rangeGroup;
        [SerializeField] private TMP_Text _rangeText;
        [SerializeField] private GameObject _descriptionDivider;
        [SerializeField] private TMP_Text _descriptionText;

#if UNITY_EDITOR
        private void OnValidate()
        {
            if (_nameText == null || _rankText == null || _attributesGroup == null
                || _row1 == null || _costGroup == null || _costIcon == null || _costText == null
                || _cooldownGroup == null || _cooldownText == null || _row2 == null
                || _castGroup == null || _castText == null || _rangeGroup == null || _rangeText == null
                || _descriptionDivider == null || _descriptionText == null)
            {
                Debug.Error($"'{name}' requires the spell tooltip fields and groups.");
                return;
            }

            bool invalid = _attributesGroup.transform.parent != transform
                || _descriptionDivider.transform.parent != transform
                || _descriptionText.transform.parent != transform
                || _row1.transform.parent != _attributesGroup.transform
                || _row2.transform.parent != _attributesGroup.transform
                || _costGroup.transform.parent != _row1.transform
                || _cooldownGroup.transform.parent != _row1.transform
                || _castGroup.transform.parent != _row2.transform
                || _rangeGroup.transform.parent != _row2.transform
                || !_costIcon.transform.IsChildOf(_costGroup.transform) || _costIcon.transform == _costGroup.transform
                || !_costText.transform.IsChildOf(_costGroup.transform) || _costText.transform == _costGroup.transform
                || !_cooldownText.transform.IsChildOf(_cooldownGroup.transform) || _cooldownText.transform == _cooldownGroup.transform
                || !_castText.transform.IsChildOf(_castGroup.transform) || _castText.transform == _castGroup.transform
                || !_rangeText.transform.IsChildOf(_rangeGroup.transform) || _rangeText.transform == _rangeGroup.transform
                || !_nameText.transform.IsChildOf(transform) || _nameText.transform == transform
                || !_rankText.transform.IsChildOf(transform) || _rankText.transform == transform
                || _nameText.transform.IsChildOf(_attributesGroup.transform)
                || _rankText.transform.IsChildOf(_attributesGroup.transform)
                || _nameText.transform.parent != _rankText.transform.parent
                || _nameText.transform.parent == transform
                || _descriptionDivider == _descriptionText.gameObject;

            var fields = new[] { _nameText, _rankText, _costText, _cooldownText, _castText, _rangeText, _descriptionText };
            for (int i = 0; i < fields.Length; i++)
                for (int j = i + 1; j < fields.Length; j++)
                    invalid |= fields[i] == fields[j];

            var groups = new[] { _attributesGroup, _row1, _costGroup, _cooldownGroup, _row2, _castGroup, _rangeGroup };
            for (int i = 0; i < groups.Length; i++)
            {
                invalid |= groups[i] == _descriptionDivider;
                for (int j = i + 1; j < groups.Length; j++)
                    invalid |= groups[i] == groups[j];
            }

            if (invalid)
                Debug.Error($"'{name}' requires distinct owned spell tooltip fields and groups in the authored hierarchy.");
        }
#endif

        internal bool Bind(SpellDefinition definition, SpellOverride effective,
            int rank, bool resolveDescription)
        {
            TooltipText.Set(_nameText, definition.DisplayName);
            TooltipText.Set(_rankText, rank > 0 ? $"Rank {rank}" : string.Empty);

            float castTime = effective != null ? effective.CastTime : definition.BaseCastTime;
            float cooldown = effective != null ? effective.Cooldown : definition.BaseCooldown;
            if (definition.BaseCooldown == 0f || cooldown <= 0f)
                cooldown = GameConfigurationManager.Config.GlobalCooldownDuration;
            float range = effective != null ? effective.Range : definition.BaseRange;

            string cast = definition.IsChanneled
                ? (castTime > 0f ? $"{Number(castTime)} sec channel" : "Channeled")
                : (castTime > 0f ? $"{Number(castTime)} sec" : "Instant");
            string cooldownText = $"{Number(cooldown)} sec";
            string rangeText = range > 0f ? $"{Number(range)} m" : "0 m";
            var (costText, costIcon) = GetCostPresentation(definition);

            _costIcon.sprite = costIcon;
            _costIcon.gameObject.SetActive(costIcon != null);
            BindAttribute(_costGroup, _costText, costText);
            BindAttribute(_cooldownGroup, _cooldownText, cooldownText);
            BindAttribute(_castGroup, _castText, cast);
            BindAttribute(_rangeGroup, _rangeText, rangeText);

            bool row1Visible = _costGroup.activeSelf || _cooldownGroup.activeSelf;
            bool row2Visible = _castGroup.activeSelf || _rangeGroup.activeSelf;
            _row1.SetActive(row1Visible);
            _row2.SetActive(row2Visible);
            _attributesGroup.SetActive(row1Visible || row2Visible);

            string description = resolveDescription
                ? PlaceholderText.ResolveAll(definition.Description)
                : definition.Description;
            TooltipText.Set(_descriptionText, description);
            _descriptionDivider.SetActive(_descriptionText.gameObject.activeSelf);
            return true;
        }

        private static void BindAttribute(GameObject group, TMP_Text field, string value)
        {
            TooltipText.Set(field, value);
            group.SetActive(field.gameObject.activeSelf);
        }

        private static string Number(float value)
            => value.ToString("0.##", CultureInfo.InvariantCulture);

        private static (string Text, Sprite Icon) GetCostPresentation(SpellDefinition definition)
        {
            var body = new StringBuilder();
            ResourceDefinition resource = null;
            bool mixedResources = false;

            foreach (var cost in definition.BaseResourceCosts)
            {
                if (cost.Amount == 0f)
                    continue;

                if (resource == null)
                    resource = cost.TypedResource;
                else if (resource != cost.TypedResource)
                    mixedResources = true;

                if (body.Length != 0)
                    body.AppendLine();

                body.Append(Number(cost.Amount)).Append(' ')
                    .Append(cost.TypedResource.DisplayName);
            }

            return (body.Length == 0 ? "No cost" : body.ToString(),
                mixedResources || resource == null ? null : resource.Icon);
        }
    }
}
