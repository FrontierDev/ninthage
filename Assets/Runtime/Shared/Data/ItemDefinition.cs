using System;
using System.Collections.Generic;
using Game.Shared.Data.Conditions;
using UnityEngine;
using UnityEngine.Serialization;

namespace Game.Shared.Data
{
    /// <summary>
    /// Defines the equipment slot(s) that an item can be equipped in.
    /// Items can be equipped in multiple slots (e.g., ring 1, ring 2).
    /// </summary>
    public enum ItemSlot
    {
        None = 0,
        Head = 1,
        Shoulders = 2,
        Chest = 3,
        // Legacy persisted slot. No new equips; remove after the migration issues.
        Tabard = 4,
        Hands = 5,
        Legs = 6,
        Feet = 7,
        Ring1 = 8,
        Trinket = 9,
        Back = 10,
        MainHand = 11,
        OffHand = 12,
        Waist = 13,
        Neck = 14,
        Ring2 = 15,
    }

    /// <summary>
    /// Defines the type/category of an item, which can affect how it's used and what stats it has.
    /// </summary>
    public enum ItemType
    {
        None = 0,
        Weapon = 1,
        Armor = 2,
        Consumable = 3,
        Material = 4
    }

    /// <summary>
    /// Defines the weapon type for Weapon (ItemType == 1) items, which can affect what stats 
    /// they have and what skills can use them.
    /// </summary>
    public enum ItemWeaponType
    {
        None = 0,
        Sword = 1,
        Axe = 2,
        Mace = 3,
        Dagger = 4,
        Staff = 5,
        Bow = 6,
        Crossbow = 7,
        Gun = 8
    }

    /// <summary>
    /// Weight class for Armor (ItemType == 2) items.
    /// </summary>
    public enum ItemArmorWeightClass
    {
        Cosmetic = 0,
        Light = 1,
        Medium = 2,
        Heavy = 3
    }

    /// <summary>
    /// Flags that define the uniqueness of an item.
    /// </summary>
    public enum ItemUniqueFlag
    {
        None = 0,
        UniqueEquipped = 1,  // Only one instance can be equipped at a time
        UniqueOwned = 2      // Only one instance can be owned at a time (including inventory, bank, etc.)
    }

    /// <summary>
    /// Flags that define the binding behavior of an item (e.g., when it becomes soulbound).
    /// </summary>
    public enum ItemBindingFlag
    {
        None = 0,
        BindOnPickup = 1,    // Item becomes soulbound when picked up
        BindOnEquip = 2,      // Item becomes soulbound when equipped
        BindOnUse = 3,       // Item becomes soulbound when used (e.g., right-click in inventory)
        QuestItem = 4
    }

    /// <summary>
    /// Defines the quality/rarity of an item, which can affect its color in the UI and other mechanics.
    /// </summary>
    /// </summary>
    public enum ItemQuality
    {
        Poor,
        Common,
        Uncommon,
        Rare,
        Epic,
        Legendary
    }

    [System.Serializable]
    /// <summary>Defines a stat value granted by an item.</summary>
    public class ItemStat
    {
        [SerializeField, FormerlySerializedAs("stat")] private ActorStatDefinition _stat;
        [SerializeField, FormerlySerializedAs("value")] private float _value;

        /// <summary>Gets the stat affected by this entry.</summary>
        public ActorStatDefinition Stat => _stat;
        /// <summary>Gets the stat value granted by this entry.</summary>
        public float Value => _value;
    }

    /// <summary>
    /// Defines an item that can be equipped in a specific slot.
    /// </summary>
    [CreateAssetMenu(fileName = "ItemDefinition_", menuName = "NinthAge/Definitions/Item Definition")]
    public class ItemDefinition : DataDefinition
    {
        [DefinitionEditorField("General", 0, 20)]
        [SerializeField, FormerlySerializedAs("quality")] private ItemQuality _quality;
        [DefinitionEditorField("General", 0, 30)]
        [SerializeField, FormerlySerializedAs("icon")] private Sprite _icon;
        [DefinitionEditorField("General", 0, 40)]
        [SerializeField, FormerlySerializedAs("description")] private string _description;
        [DefinitionEditorField("General", 0, 50)]
        [SerializeField, FormerlySerializedAs("itemSetKey")] private string _itemSetKey;

        [DefinitionEditorField("Equipment", 10, 20, Section = "Unique Restrictions", SectionOrder = 20)]
        [SerializeField, FormerlySerializedAs("uniqueFlag")] private ItemUniqueFlag _uniqueFlag = ItemUniqueFlag.None;
        [DefinitionEditorField("Trading", 30, 20, Section = "Item Binding", SectionOrder = 30)]
        [SerializeField, FormerlySerializedAs("bindingFlag")] private ItemBindingFlag _bindingFlag = ItemBindingFlag.None;
        [DefinitionEditorField("Trading", 30, 20, Section = "Stacking", SectionOrder = 0)]
        [SerializeField, FormerlySerializedAs("canStack")] private bool _canStack = true;
        [DefinitionEditorField("Trading", 30, 30, Section = "Stacking", SectionOrder = 0, ShowWhenField = nameof(_canStack), ShowWhenValues = new string[] { "true" })]
        [SerializeField, FormerlySerializedAs("maxStackSize")] private int _maxStackSize = 99;
        [DefinitionEditorField("Trading", 30, 20, Section = "Trading Rules", SectionOrder = 10)]
        [SerializeField, FormerlySerializedAs("canTrade")] private bool _canTrade = true;
        [DefinitionEditorField("Trading", 30, 30, Section = "Trading Rules", SectionOrder = 10)]
        [SerializeField, FormerlySerializedAs("canSell")] private bool _canSell = true;
        [DefinitionEditorField("Trading", 30, 40, Section = "Trading Rules", SectionOrder = 10, ShowWhenField = nameof(_canSell), ShowWhenValues = new string[] { "true" })]
        [SerializeField, FormerlySerializedAs("sellPrice")] private int _sellPrice = 0;
        [DefinitionEditorField("Trading", 30, 20, Section = "Modifications", SectionOrder = 20)]
        [SerializeField, FormerlySerializedAs("canDisenchant")] private bool _canDisenchant = true;

        [DefinitionEditorField("General", 0, 15, Label = "Item Type", Renderer = "ItemType")]
        [SerializeField, FormerlySerializedAs("itemType")] private ItemType _itemType = ItemType.None;
        [DefinitionEditorField("Equipment", 10, 10, Section = "Equipment Configuration", SectionOrder = 0, ShowWhenField = nameof(_itemType), ShowWhenValues = new string[] { nameof(ItemType.Weapon) }, Label = "Weapon Type")]
        [SerializeField, FormerlySerializedAs("weaponType")] private ItemWeaponType _weaponType = ItemWeaponType.None;
        [DefinitionEditorField("Equipment", 10, 15, Section = "Equipment Configuration", SectionOrder = 0, ShowWhenField = nameof(_itemType), ShowWhenValues = new string[] { nameof(ItemType.Armor) }, Label = "Armour Weight")]
        [SerializeField, FormerlySerializedAs("armorWeight")] private ItemArmorWeightClass _armorWeight = ItemArmorWeightClass.Cosmetic;

        [DefinitionEditorField("Equipment", 10, 20, Section = "Equipment Configuration", SectionOrder = 0, ShowWhenField = nameof(_itemType), ShowWhenValues = new string[] { nameof(ItemType.Weapon) }, Label = "Two-Handed")]
        [SerializeField, FormerlySerializedAs("isTwoHanded")] private bool _isTwoHanded = false; // For weapons, indicates if it requires two hands to equip
        [DefinitionEditorField("Equipment", 10, 50, Section = "Equipment Configuration", SectionOrder = 0, ShowWhenField = nameof(_itemType), ShowWhenValues = new string[] { nameof(ItemType.Weapon) }, Label = "Swing Interval (s)")]
        [SerializeField, FormerlySerializedAs("swingTimer")] private float _swingTimer = 1.0f; // For weapons, the time in seconds between attacks (used for stat calculations)
        [DefinitionEditorField("Equipment", 10, 40, Section = "Equipment Configuration", SectionOrder = 0, ShowWhenField = nameof(_itemType), ShowWhenValues = new string[] { nameof(ItemType.Weapon) }, Label = "Damage School")]
        [SerializeField, FormerlySerializedAs("damageSchool")] private DamageSchoolDefinition _damageSchool; // For weapons, the damage school it belongs to (used for stat calculations)

        [DefinitionEditorField("Equipment", 10, 30, Section = "Equipment Configuration", SectionOrder = 0, Renderer = "ItemSlots")]
        [SerializeField, FormerlySerializedAs("validSlots")] private List<ItemSlot> _validSlots = new();
        [DefinitionEditorField("Stats", 20, 20, Renderer = "ItemStats")]
        [SerializeField, FormerlySerializedAs("stats")] private List<ItemStat> _stats = new();

        [DefinitionEditorField("Stats", 20, 25, Label = "Additional Resource Capacity", Renderer = "ItemResourceCapacity")]
        [SerializeField] private List<ResourceCapacityEntry> _resourceCapacityBonuses = new();

        [DefinitionEditorField("Conditions", 25, 20, Renderer = "ItemConditions")]
        [SerializeReference, FormerlySerializedAs("conditions")] private List<ConditionDefinition> _conditions = new();


        /// <summary>Gets the item's quality.</summary>
        public ItemQuality Quality => _quality;
        /// <summary>Gets the item's quality using the legacy rarity name.</summary>
        public ItemQuality Rarity => _quality;
        /// <summary>Gets the item's icon.</summary>
        public Sprite Icon => _icon;
        /// <summary>Gets the item's description.</summary>
        public string Description => _description;
        /// <summary>Gets the item set key.</summary>
        public string ItemSetKey => _itemSetKey;

        /// <summary>Gets the item's category.</summary>
        public ItemType ItemType => _itemType;
        /// <summary>Gets the item's weapon type.</summary>
        public ItemWeaponType WeaponType => _weaponType;
        /// <summary>Gets the item's armor weight class.</summary>
        public ItemArmorWeightClass ArmorWeight => _armorWeight;

        /// <summary>Gets whether the item requires two hands.</summary>
        public bool IsTwoHanded => _isTwoHanded;
        /// <summary>Gets the weapon's swing timer in seconds.</summary>
        public float SwingTimer => _swingTimer;
        /// <summary>Gets the weapon's damage school.</summary>
        public DamageSchoolDefinition DamageSchool => _damageSchool;

        /// <summary>Gets the item's uniqueness rules.</summary>
        public ItemUniqueFlag UniqueFlag => _uniqueFlag;
        /// <summary>Gets whether the item can stack.</summary>
        public bool CanStack => _canStack;
        /// <summary>Gets the maximum stack size.</summary>
        public int MaxStackSize => _maxStackSize;
        /// <summary>Gets whether the item can be traded.</summary>
        public bool CanTrade => _canTrade;
        /// <summary>Gets whether the item can be sold.</summary>
        public bool CanSell => _canSell;
        /// <summary>Gets the item's sell price.</summary>
        public int SellPrice => _sellPrice;
        /// <summary>Gets whether the item can be disenchanted.</summary>
        public bool CanDisenchant => _canDisenchant;

        /// <summary>Gets the valid equipment slots.</summary>
        public IReadOnlyList<ItemSlot> ValidSlots => _validSlots;
        /// <summary>Gets the item's stat entries.</summary>
        public IReadOnlyList<ItemStat> Stats => _stats;
        /// <summary>Gets the flat resource capacity amounts granted while equipped.</summary>
        public IReadOnlyList<ResourceCapacityEntry> ResourceCapacityBonuses => _resourceCapacityBonuses;
        /// <summary>Gets the conditions required to use the item.</summary>
        public IReadOnlyList<ConditionDefinition> Conditions => _conditions;

        /// <summary>Gets the Power stat ID for an authored weapon family, or null when no family is authored.</summary>
        public string GetWeaponPowerStatID()
        {
            if (_itemType != ItemType.Weapon)
                return null;

            foreach (var entry in _stats)
            {
                switch (entry.Stat.DefinitionID)
                {
                    case "melee_attack":
                    case "melee_ap":
                        return "melee_ap";
                    case "ranged_attack":
                    case "ranged_ap":
                        return "ranged_ap";
                    case "spell_attack":
                    case "spell_ap":
                        return "spell_ap";
                }
            }
            return null;
        }

        /// <summary>Gets this weapon definition's raw swing damage contribution, excluding actor bonuses.</summary>
        public float GetWeaponDamage()
        {
            string powerID = GetWeaponPowerStatID();
            if (powerID == null)
                return 0f;

            float power = 0f;
            foreach (var entry in _stats)
                if (entry.Stat.DefinitionID == powerID)
                    power += entry.Value;
            return power * _swingTimer / 3f;
        }

        /// <inheritdoc />
        public override bool IsValid()
        {
            if (!base.IsValid())
                return false;

            if (_stats == null)
                return false;

            foreach (var entry in _stats)
                if (entry == null || entry.Stat == null
                    || float.IsNaN(entry.Value) || float.IsInfinity(entry.Value))
                    return false;

            if (_itemType == ItemType.Weapon)
            {
                if (float.IsNaN(_swingTimer) || float.IsInfinity(_swingTimer) || _swingTimer <= 0f)
                    return false;

                int family = 0;
                foreach (var entry in _stats)
                {
                    int candidate = entry?.Stat?.DefinitionID switch
                    {
                        "melee_attack" or "melee_ap" => 1,
                        "ranged_attack" or "ranged_ap" => 2,
                        "spell_attack" or "spell_ap" => 3,
                        _ => 0
                    };

                    if (candidate == 0)
                        continue;
                    if (family != 0 && family != candidate)
                        return false;
                    family = candidate;
                }
            }

            var resistances = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in _stats)
            {
                string statID = entry?.Stat?.DefinitionID;
                switch (statID)
                {
                    case "physical_resistance":
                    case "air_resistance":
                    case "earth_resistance":
                    case "fire_resistance":
                    case "water_resistance":
                    case "spirit_resistance":
                        resistances.Add(statID);
                        if (resistances.Count > 2)
                            return false;
                        break;
                }
            }

            foreach (var entry in _resourceCapacityBonuses)
            {
                if (entry == null || entry.Resource == null
                    || float.IsNaN(entry.Value) || float.IsInfinity(entry.Value))
                    return false;

                if (entry.Resource.DefinitionID == "injury"
                    || (_itemType == ItemType.Weapon && entry.Resource.DefinitionID == "health"))
                    return false;
            }

            return true;
        }

        protected override string AssetPrefix => "Item";

        /// <summary>
        /// Validates an item for common configuration errors.
        /// Returns true if valid, false if there are validation issues.
        /// </summary>
        public bool Validate()
        {
            // Basic validations
            if (string.IsNullOrEmpty(DisplayName))
                return false;

            if (_icon == null)
                return false;

            if (_validSlots == null || _validSlots.Count == 0)
                return false;

            // Weapon validations
            if (_itemType == ItemType.Weapon)
            {
                if (_weaponType == ItemWeaponType.None)
                    return false;

                if (float.IsNaN(_swingTimer) || float.IsInfinity(_swingTimer) || _swingTimer <= 0f)
                    return false;

                if (_damageSchool == null)
                    return false;

                // Weapons shouldn't be stackable
                if (_canStack)
                    return false;
            }

            // Armor validations
            if (_itemType == ItemType.Armor)
            {
                if (_armorWeight == ItemArmorWeightClass.Cosmetic)
                    return false;

                // Armor shouldn't be stackable
                if (_canStack)
                    return false;

                // Armor can't be two-handed
                if (_isTwoHanded)
                    return false;
            }

            // Consumable/Material validations
            if (_itemType == ItemType.Consumable || _itemType == ItemType.Material)
            {
                // These should be stackable
                if (!_canStack)
                    return false;

                // Can't be two-handed
                if (_isTwoHanded)
                    return false;
            }

            return true;
        }
    }
}
