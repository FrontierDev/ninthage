using System;
using System.Collections.Generic;
using System.Linq;
using Game.Shared.Data.ClassBehaviours;
using Game.Shared.Runtime.Actors;
using Game.Shared.Utility;
using UnityEngine;
using UnityEngine.Serialization;

namespace Game.Shared.Data
{
    /// <summary>Stores an authored resource capacity curve for one class.</summary>
    [Serializable]
    public sealed class ClassResourceCurve
    {
        [SerializeField] private ResourceDefinition _resource;
        [SerializeField] private float _levelOneCapacity;
        [SerializeField] private float _levelSeventyCapacity;
        [SerializeField] private float _exponent;
        [SerializeField] private List<float> _capacities = new();

        /// <summary>Gets the resource associated with this curve.</summary>
        public ResourceDefinition Resource => _resource;
        /// <summary>Gets the level-one capacity coefficient.</summary>
        public float LevelOneCapacity => _levelOneCapacity;
        /// <summary>Gets the level-seventy capacity coefficient.</summary>
        public float LevelSeventyCapacity => _levelSeventyCapacity;
        /// <summary>Gets the curve exponent.</summary>
        public float Exponent => _exponent;
        /// <summary>Gets the generated capacities in level order.</summary>
        public IReadOnlyList<float> Capacities => _capacities?.AsReadOnly();

        internal bool HasValidTable()
        {
            if (_resource == null || !IsFiniteNonnegative(_levelOneCapacity)
                || !IsFiniteNonnegative(_levelSeventyCapacity) || _levelSeventyCapacity < _levelOneCapacity
                || float.IsNaN(_exponent) || float.IsInfinity(_exponent) || _exponent <= 0f
                || _capacities == null || _capacities.Count != ExperienceCalculator.MAX_LEVEL - ExperienceCalculator.MIN_LEVEL + 1)
                return false;

            float previous = 0f;
            for (int i = 0; i < _capacities.Count; i++)
            {
                float value = _capacities[i];
                if (!IsFiniteNonnegative(value) || (i > 0 && value < previous))
                    return false;
                previous = value;
            }

            return _capacities[0] == _levelOneCapacity && _capacities[_capacities.Count - 1] == _levelSeventyCapacity;
        }

        private static bool IsFiniteNonnegative(float value) =>
            !float.IsNaN(value) && !float.IsInfinity(value) && value >= 0f;
    }

    /// <summary>Defines a spell available to a class.</summary>
    [Serializable]
    public struct ClassSpell
    {
        /// <summary>Gets or sets the class spell.</summary>
        public SpellDefinition spell;
        /// <summary>Gets or sets the minimum level required to use the spell.</summary>
        public int levelRequirement;
    }

    /// <summary>Defines a class specialisation and its associated content.</summary>
    [Serializable]
    public struct ClassSpecialisation
    {
        /// <summary>Gets or sets the specialisation name.</summary>
        public string name;
        /// <summary>Gets or sets the specialisation description.</summary>
        public string description;
        /// <summary>Gets or sets the specialisation icon.</summary>
        public Sprite icon;
        /// <summary>Gets or sets the spells in this specialisation.</summary>
        public List<SpellDefinition> spells;
        /// <summary>Gets or sets the talents in this specialisation.</summary>
        public List<TalentDefinition> talents;
        /// <summary>Gets or sets the display color.</summary>
        public Color color;
    }

    /// <summary>Creation-screen role labels; not combat/equip authority.</summary>
    public enum ClassCreationRole
    {
        Tank = 0,
        Healer = 1,
        RangedDamage = 2,
        MeleeDamage = 3
    }

    /// <summary>
    /// Defines a player class (e.g. Warrior, Mage, Ranger).
    /// </summary>
    [CreateAssetMenu(fileName = "ClassDefinition_", menuName = "NinthAge/Definitions/Class Definition")]
    public class ClassDefinition : DataDefinition
    {
        [DefinitionEditorField("General", 0, 30)]
        [SerializeField, TextArea(3, 5), FormerlySerializedAs("description")] private string _description;

        [DefinitionEditorField("General", 0, 20)]
        [SerializeField, FormerlySerializedAs("icon")] private Sprite _icon;

        [DefinitionEditorField("Base Stats", 10, 20, Renderer = "ClassBaseStats")]
        [SerializeField, FormerlySerializedAs("baseStats")] private List<ActorStatBaseEntry> _baseStats = new();
        [DefinitionEditorField("Resource Curves", 25, 20, Renderer = "ClassResourceCurves")]
        [SerializeField] private List<ClassResourceCurve> _resourceCurves = new();

        [DefinitionEditorField("Recovery", 26, 20, Label = "Health: In Combat (Fraction/s)")]
        [SerializeField] private float _healthRecoveryInCombatPerSecond;
        [DefinitionEditorField("Recovery", 26, 30, Label = "Health: Out of Combat (Fraction/s)")]
        [SerializeField] private float _healthRecoveryOutOfCombatPerSecond;
        [DefinitionEditorField("Recovery", 26, 40, Label = "Mana: In Combat (Fraction/s)")]
        [SerializeField] private float _manaRecoveryInCombatPerSecond;
        [DefinitionEditorField("Recovery", 26, 50, Label = "Mana: Out of Combat (Fraction/s)")]
        [SerializeField] private float _manaRecoveryOutOfCombatPerSecond;

        [DefinitionEditorField("Combat", 27, 20, Label = "Excess Attack Critical Conversion Efficiency")]
        [SerializeField] private float _criticalConversionEfficiency = 1f;

        [DefinitionEditorField("Spells", 30, 20, Renderer = "ClassSpells")]
        [SerializeField, FormerlySerializedAs("classSpellList")] private List<ClassSpell> _classSpellList = new();

        [DefinitionEditorField("Focus Stats", 40, 30, Renderer = "ClassRelevantStats")]
        [SerializeField, FormerlySerializedAs("relevantStats")] private List<ActorStatDefinition> _relevantStats = new();
        [DefinitionEditorField("Focus Stats", 40, 40, Label = "Focus Definitions")]
        [SerializeField] private List<DataDefinition> _focusDefinitions = new();
        [DefinitionEditorField("Weapon Types", 50, 20, Renderer = "ClassWeaponTypes")]
        [SerializeField, FormerlySerializedAs("weaponTypes")] private List<ItemWeaponType> _weaponTypes = new();
        [DefinitionEditorField("Specialisations", 60, 20, Renderer = "ClassSpecialisations")]
        [SerializeField, FormerlySerializedAs("specialisations")] private List<ClassSpecialisation> _specialisations = new();

        [DefinitionEditorField("General", 0, 40)]
        [SerializeField, FormerlySerializedAs("classBehaviour")] private ClassBehaviour _classBehaviour;

        [DefinitionEditorField("Creation Presentation", 70, 10)]
        [SerializeField] private List<ClassCreationRole> _creationRoles = new();
        [DefinitionEditorField("Creation Presentation", 70, 20)]
        [SerializeField] private List<string> _strengths = new();
        [DefinitionEditorField("Creation Presentation", 70, 30)]
        [SerializeField] private ItemArmorWeightClass _primaryArmorWeight;
        [DefinitionEditorField("Creation Presentation", 70, 40)]
        [SerializeField, TextArea(3, 5)] private string _mechanicsDescription;
        [DefinitionEditorField("Creation Presentation", 70, 50)]
        [SerializeField] private List<SpellDefinition> _sampleSpells = new();
        [DefinitionEditorField("Creation Presentation", 70, 60)]
        [SerializeField] private Sprite _creationIllustration;

        /// <summary>
        /// Detailed description of this class.
        /// </summary>
        public string Description => _description;

        /// <summary>
        /// Icon sprite for UI display.
        /// </summary>
        public Sprite Icon => _icon;

        /// <summary>Gets the spells available to the class.</summary>
        public List<ClassSpell> ClassSpellList => _classSpellList;
        /// <summary>Gets the class base stats.</summary>
        public IReadOnlyList<ActorStatBaseEntry> BaseStats => _baseStats;
        /// <summary>Gets the authored resource capacity curves for this class.</summary>
        public IReadOnlyList<ClassResourceCurve> ResourceCurves => _resourceCurves?.AsReadOnly();
        /// <summary>Gets the in-combat Health recovery fraction per second.</summary>
        public float HealthRecoveryInCombatPerSecond => _healthRecoveryInCombatPerSecond;
        /// <summary>Gets the out-of-combat Health recovery fraction per second.</summary>
        public float HealthRecoveryOutOfCombatPerSecond => _healthRecoveryOutOfCombatPerSecond;
        /// <summary>Gets the in-combat Mana recovery fraction per second.</summary>
        public float ManaRecoveryInCombatPerSecond => _manaRecoveryInCombatPerSecond;
        /// <summary>Gets the out-of-combat Mana recovery fraction per second.</summary>
        public float ManaRecoveryOutOfCombatPerSecond => _manaRecoveryOutOfCombatPerSecond;
        /// <summary>Gets the multiplier applied to surplus Attack for direct-hit critical conversion.</summary>
        public float CriticalConversionEfficiency => _criticalConversionEfficiency;

        /// <summary>Reads the stored capacity for a resource at the specified level.</summary>
        /// <param name="resourceDefinition">The resource definition.</param>
        /// <param name="level">The character level.</param>
        /// <param name="capacity">The stored capacity, or zero when unavailable.</param>
        /// <returns>Whether a unique valid curve contains the requested level.</returns>
        public bool TryGetResourceCapacity(ResourceDefinition resourceDefinition, int level, out float capacity)
        {
            capacity = default;
            if (resourceDefinition == null || _resourceCurves == null
                || level < ExperienceCalculator.MIN_LEVEL || level > ExperienceCalculator.MAX_LEVEL)
                return false;

            ClassResourceCurve match = null;
            foreach (var curve in _resourceCurves)
            {
                if (curve == null || curve.Resource != resourceDefinition)
                    continue;
                if (match != null || !curve.HasValidTable())
                    return false;
                match = curve;
            }

            if (match == null)
                return false;

            capacity = match.Capacities[level - ExperienceCalculator.MIN_LEVEL];
            return true;
        }
        /// <summary>Gets the staged mixed focus definitions in presentation order.</summary>
        public IReadOnlyList<DataDefinition> FocusDefinitions => _focusDefinitions;
        /// <summary>Gets the class relevant stats.</summary>
        public IReadOnlyList<ActorStatDefinition> RelevantStats => _relevantStats;
        /// <summary>Gets the weapon types supported by the class.</summary>
        public IReadOnlyList<ItemWeaponType> WeaponTypes => _weaponTypes;
        /// <summary>Gets the class specialisations.</summary>
        public IReadOnlyList<ClassSpecialisation> Specialisations => _specialisations;
        /// <summary>Gets the class behaviour.</summary>
        public ClassBehaviour ClassBehaviour => _classBehaviour;
        /// <summary>Gets the authored character-creation role labels.</summary>
        public IReadOnlyList<ClassCreationRole> CreationRoles => _creationRoles;
        /// <summary>Gets the authored qualitative class strengths.</summary>
        public IReadOnlyList<string> Strengths => _strengths;
        /// <summary>Gets the descriptive primary armour presentation.</summary>
        public ItemArmorWeightClass PrimaryArmorWeight => _primaryArmorWeight;
        /// <summary>Gets the authored mechanics overview.</summary>
        public string MechanicsDescription => _mechanicsDescription;
        /// <summary>Gets the curated sample spells for character creation.</summary>
        public IReadOnlyList<SpellDefinition> SampleSpells => _sampleSpells;
        /// <summary>Gets the optional creation-presentation illustration.</summary>
        public Sprite CreationIllustration => _creationIllustration;

        private bool ValidRecoveryRate(float value, string field)
        {
            if (!float.IsNaN(value) && !float.IsInfinity(value) && value >= 0f)
                return true;
            Debug.LogError($"[{GetType().Name}] Class '{DefinitionID}' has invalid {field}; it must be finite and nonnegative.");
            return false;
        }

        protected override string AssetPrefix => "Class";

        /// <inheritdoc />
        public override bool IsValid()
        {
            if (!base.IsValid())
                return false;
            if (float.IsNaN(_criticalConversionEfficiency) || float.IsInfinity(_criticalConversionEfficiency)
                || _criticalConversionEfficiency < 0f)
            {
                Debug.LogError($"[{GetType().Name}] Class '{DefinitionID}' has invalid {nameof(_criticalConversionEfficiency)}.");
                return false;
            }
            if (!ValidRecoveryRate(_healthRecoveryInCombatPerSecond, nameof(_healthRecoveryInCombatPerSecond))
                || !ValidRecoveryRate(_healthRecoveryOutOfCombatPerSecond, nameof(_healthRecoveryOutOfCombatPerSecond))
                || !ValidRecoveryRate(_manaRecoveryInCombatPerSecond, nameof(_manaRecoveryInCombatPerSecond))
                || !ValidRecoveryRate(_manaRecoveryOutOfCombatPerSecond, nameof(_manaRecoveryOutOfCombatPerSecond)))
                return false;
            if (_resourceCurves == null)
            {
                Debug.LogError($"[{GetType().Name}] Class '{DefinitionID}' has a null resource curve list");
                return false;
            }

            var keys = new HashSet<ResourceDefinition>();
            foreach (var curve in _resourceCurves)
            {
                if (curve == null || !curve.HasValidTable() || curve.Resource.DefinitionID == "injury" || !keys.Add(curve.Resource))
                {
                    Debug.LogError($"[{GetType().Name}] Class '{DefinitionID}' has an invalid or duplicate resource curve");
                    return false;
                }
            }

            return true;
        }

        protected override void OnDefinitionValidate()
        {
            for (int i = 0; i < _classSpellList.Count; i++)
            {
                var classSpell = _classSpellList[i];
                if (classSpell.spell == null)
                    continue;

                var assoc = classSpell.spell.AssociatedClasses;
                bool hasClass = assoc != null && assoc.Contains(this);
                if (!hasClass)
                {
                    classSpell.spell.AddAssociatedClass(this);
                }
            }

            for (int i = 0; i < _specialisations.Count; i++)
            {
                var spec = _specialisations[i];

                if (string.IsNullOrEmpty(spec.name))
                    Debug.LogWarning($"Class {DefinitionID} has a specialisation with an empty name.");

                if (spec.talents == null)
                    continue;

                for (int t = 0; t < spec.talents.Count; t++)
                {
                    var talent = spec.talents[t];
                    if (talent == null)
                        continue;

                    var assoc = talent.AssociatedSpecialisations;
                    bool hasSpec = assoc != null && assoc.Contains(spec);
                    if (!hasSpec)
                    {
                        talent.AddAssociatedSpecialisation(spec);
                    }
                }
            }

            var seenRoles = new HashSet<ClassCreationRole>();
            for (int i = 0; i < _creationRoles.Count; i++)
            {
                ClassCreationRole role = _creationRoles[i];
                if (!Enum.IsDefined(typeof(ClassCreationRole), role))
                    Debug.LogWarning($"Class {DefinitionID} has an undefined creation role at index {i}: {(int)role}.");
                else if (!seenRoles.Add(role))
                    Debug.LogWarning($"Class {DefinitionID} has duplicate creation role '{role}' at index {i}.");
            }

            for (int i = 0; i < _strengths.Count; i++)
            {
                if (string.IsNullOrWhiteSpace(_strengths[i]))
                    Debug.LogWarning($"Class {DefinitionID} has a blank creation strength at index {i}.");
            }

            var seenSampleSpells = new HashSet<SpellDefinition>();
            for (int i = 0; i < _sampleSpells.Count; i++)
            {
                SpellDefinition spell = _sampleSpells[i];
                if (spell == null)
                {
                    Debug.LogWarning($"Class {DefinitionID} has a null sample spell at index {i}.");
                    continue;
                }

                if (!seenSampleSpells.Add(spell))
                    Debug.LogWarning($"Class {DefinitionID} has duplicate sample spell '{spell.DefinitionID}' at index {i}.");

                bool isClassSpell = _classSpellList != null && _classSpellList.Exists(classSpell => classSpell.spell == spell);
                if (!isClassSpell)
                    Debug.LogWarning($"Class {DefinitionID} sample spell '{spell.DefinitionID}' is not in the class spell list.");
            }
        }
    }
}
