#if UNITY_EDITOR
using Debug = Game.Shared.Utility.FormattedDebug;
#endif
using Game.Shared.Data;
using Game.Shared.Runtime.Actors;
using Game.Shared.Runtime.Items;
using System;
using System.Collections.Generic;
using System.Text;
using TMPro;
using UnityEngine;

namespace Game.Client.UI.Tooltip
{
    /// <summary>Displays an armour item's defensive contributions.</summary>
    public sealed class UI_ArmourTooltip : UI_ItemTooltipContent
    {
        [SerializeField] private UI_TooltipStatRow _defence;
        [SerializeField] private UI_TooltipStatRow _parry;
        [SerializeField] private UI_TooltipStatRow _block;
        [SerializeField] private UI_TooltipStatRow _dodge;
        [SerializeField] private UI_TooltipStatRow _physical;
        [SerializeField] private UI_TooltipStatRow _air;
        [SerializeField] private UI_TooltipStatRow _earth;
        [SerializeField] private UI_TooltipStatRow _fire;
        [SerializeField] private UI_TooltipStatRow _water;
        [SerializeField] private UI_TooltipStatRow _spirit;
        [SerializeField] private GameObject _activeDefenceGroup;
        [SerializeField] private GameObject _resistanceGroup;
        [SerializeField] private TMP_Text _additionalDefenceText;

#if UNITY_EDITOR
        protected override void OnValidate()
        {
            base.OnValidate();
            if (_activeDefenceGroup == null || _resistanceGroup == null || _additionalDefenceText == null
                || _activeDefenceGroup == _resistanceGroup
                || !_activeDefenceGroup.transform.IsChildOf(transform) || !_resistanceGroup.transform.IsChildOf(transform)
                || _activeDefenceGroup.transform == transform || _resistanceGroup.transform == transform
                || !_additionalDefenceText.transform.IsChildOf(transform) || _additionalDefenceText.transform == transform)
            {
                Debug.Error($"'{name}' requires owned defence groups and additional text.");
                return;
            }

            var rows = new[] { _defence, _parry, _block, _dodge, _physical, _air, _earth, _fire, _water, _spirit };
            var seen = new HashSet<UI_TooltipStatRow>();
            foreach (var row in rows)
            {
                if (row == null || row.transform == transform || !row.transform.IsChildOf(transform) || !seen.Add(row))
                {
                    Debug.Error($"'{name}' requires ten distinct owned stat rows.");
                    return;
                }
            }
            if (!_parry.transform.IsChildOf(_activeDefenceGroup.transform)
                || _parry.gameObject == _activeDefenceGroup || _block.gameObject == _activeDefenceGroup
                || _dodge.gameObject == _activeDefenceGroup
                || !_block.transform.IsChildOf(_activeDefenceGroup.transform)
                || !_dodge.transform.IsChildOf(_activeDefenceGroup.transform)
                || !_physical.transform.IsChildOf(_resistanceGroup.transform)
                || _physical.gameObject == _resistanceGroup || _air.gameObject == _resistanceGroup
                || _earth.gameObject == _resistanceGroup || _fire.gameObject == _resistanceGroup
                || _water.gameObject == _resistanceGroup || _spirit.gameObject == _resistanceGroup
                || !_air.transform.IsChildOf(_resistanceGroup.transform)
                || !_earth.transform.IsChildOf(_resistanceGroup.transform)
                || !_fire.transform.IsChildOf(_resistanceGroup.transform)
                || !_water.transform.IsChildOf(_resistanceGroup.transform)
                || !_spirit.transform.IsChildOf(_resistanceGroup.transform))
                Debug.Error($"'{name}' requires active-defence and resistance rows in their groups.");
        }
#endif

        internal override bool Bind(ItemInstance item, PlayerActor player)
        {
            base.Bind(item, player);
            var definition = item.BaseItem;
            _defence.Bind(GetStatTotal(definition, "defence"));
            float parry = GetStatTotal(definition, "parry");
            float block = GetStatTotal(definition, "block");
            float dodge = GetStatTotal(definition, "dodge");
            _parry.Bind(parry);
            _block.Bind(block);
            _dodge.Bind(dodge);
            _activeDefenceGroup.SetActive(parry != 0f || block != 0f || dodge != 0f);
            float physical = GetStatTotal(definition, "physical_resistance");
            float air = GetStatTotal(definition, "air_resistance");
            float earth = GetStatTotal(definition, "earth_resistance");
            float fire = GetStatTotal(definition, "fire_resistance");
            float water = GetStatTotal(definition, "water_resistance");
            float spirit = GetStatTotal(definition, "spirit_resistance");
            _physical.Bind(physical);
            _air.Bind(air);
            _earth.Bind(earth);
            _fire.Bind(fire);
            _water.Bind(water);
            _spirit.Bind(spirit);
            _resistanceGroup.SetActive(physical != 0f || air != 0f || earth != 0f || fire != 0f || water != 0f || spirit != 0f);
            BindAdditionalDefence(definition);
            return true;
        }

        private void BindAdditionalDefence(ItemDefinition definition)
        {
            var body = new StringBuilder();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            string[] families = { "bonus_melee_defence", "bonus_ranged_defence", "bonus_spell_defence" };
            foreach (string id in families)
            {
                foreach (var entry in definition.Stats)
                {
                    if (entry.Stat.DefinitionID != id || !seen.Add(id))
                        continue;
                    float value = GetStatTotal(definition, id);
                    if (value != 0f)
                    {
                        if (body.Length != 0) body.AppendLine();
                        body.Append(entry.Stat.DisplayName).Append(": ").Append(FormatSigned(value));
                    }
                }
            }

            var creatureStats = new List<ActorStatDefinition>();
            foreach (var entry in definition.Stats)
                if (entry.Stat.CreatureBonusKind == ActorStatCreatureBonusKind.Defence && seen.Add(entry.Stat.DefinitionID))
                    creatureStats.Add(entry.Stat);
            creatureStats.Sort((left, right) => string.CompareOrdinal(left.DefinitionID, right.DefinitionID));
            foreach (var stat in creatureStats)
            {
                float value = GetStatTotal(definition, stat.DefinitionID);
                if (value == 0f) continue;
                if (body.Length != 0) body.AppendLine();
                body.Append(stat.DisplayName).Append(": ").Append(FormatSigned(value));
            }
            TooltipText.Set(_additionalDefenceText, body.ToString());
        }
    }
}
