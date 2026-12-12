using Game.Shared.Data;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Game.Client.UI.Tooltip
{
    /// <summary>Projects authored item definitions into tooltip presentation values.</summary>
    public static class ItemTooltipPresentation
    {
        private static readonly (string AttackID, string PowerID)[] OFFENCE_FAMILIES =
        {
            ("melee_attack", "melee_ap"),
            ("ranged_attack", "ranged_ap"),
            ("spell_attack", "spell_ap")
        };

        private static readonly string[] RESISTANCE_IDS =
        {
            "physical_resistance",
            "air_resistance",
            "earth_resistance",
            "fire_resistance",
            "water_resistance",
            "spirit_resistance"
        };

        /// <summary>Gets the aggregate value of an authored stat.</summary>
        public static float GetStatTotal(ItemDefinition definition, string statID)
        {
            float total = 0f;
            foreach (var entry in definition.Stats)
                if (entry.Stat.DefinitionID == statID)
                    total += entry.Value;
            return total;
        }

        /// <summary>Formats a signed tooltip value.</summary>
        public static string FormatSigned(float value) =>
            value.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture);

        /// <summary>Gets the item category label.</summary>
        public static string GetCategory(ItemDefinition definition) => definition.ItemType switch
        {
            ItemType.Weapon => GetWeaponCategory(definition),
            ItemType.Armor => GetArmourCategory(definition),
            ItemType.Consumable => "Consumable",
            ItemType.Material => "Material",
            _ => string.Empty
        };

        /// <summary>Gets aggregate nonzero stat text excluding the specified IDs.</summary>
        public static string GetStatsText(ItemDefinition definition, string excludedID1,
            string excludedID2 = null, string excludedID3 = null)
        {
            var body = new StringBuilder();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in definition.Stats)
            {
                string statID = entry.Stat.DefinitionID;
                if (statID == excludedID1 || statID == excludedID2 || statID == excludedID3 || !seen.Add(statID))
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
            return body.ToString();
        }

        /// <summary>Gets the raw item swing damage for the supplied power and interval.</summary>
        public static float GetSwingDamage(float power, float swing) => power * swing / 3f;

        /// <summary>Gets damage per second derived from power.</summary>
        public static float GetDerivedDPS(float power) => power / 3f;

        /// <summary>Gets attack ID, attack and power totals; a null ID means no contribution.</summary>
        public static (string AttackID, float Attack, float Power) GetWeaponContribution(ItemDefinition definition)
        {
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

            return (familyIndex >= 0 ? OFFENCE_FAMILIES[familyIndex].AttackID : null, attack, power);
        }

        /// <summary>Gets two resistance IDs and values; a null ID denotes an unused slot.</summary>
        public static (string FirstID, float FirstValue, string SecondID, float SecondValue)
            GetResistanceContributions(ItemDefinition definition)
        {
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

            return (firstID, firstValue, secondID, secondValue);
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
