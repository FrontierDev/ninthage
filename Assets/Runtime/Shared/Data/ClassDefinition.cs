using System;
using System.Collections.Generic;
using System.Linq;
using Game.Shared.Data.ClassBehaviours;
using Game.Shared.Runtime.Actors;
using UnityEngine;
using UnityEngine.Serialization;

namespace Game.Shared.Data
{
    /// <summary>Defines an authored base value for a resource.</summary>
    [Serializable]
    public sealed class ResourceBaseEntry
    {
        /// <summary>Gets or sets the resource definition.</summary>
        public ResourceDefinition definition;
        /// <summary>Gets or sets the base resource value.</summary>
        public float baseValue;
    }

    /// <summary>Preserves an authored legacy resource growth coefficient.</summary>
    [Serializable]
    public struct LegacyResourceGrowthEntry
    {
        /// <summary>Gets or sets the resource affected by the growth.</summary>
        public ResourceDefinition resource;
        /// <summary>Gets or sets the flat growth per level.</summary>
        public float flatPerLevel;
    }

    /// <summary>Defines stat growth for a class level.</summary>
    [Serializable]
    public struct ClassStatGrowth
    {
        /// <summary>Gets or sets the stat affected by the growth.</summary>
        public ActorStatDefinition stat;
        /// <summary>Gets or sets the flat growth per level.</summary>
        public float flatPerLevel;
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

        [DefinitionEditorField("Growth", 20, 20, Renderer = "ClassStatGrowth")]
        [SerializeField, FormerlySerializedAs("statGrowthPerLevel")] private List<ClassStatGrowth> _statGrowthPerLevel = new();

        [DefinitionEditorField("Base Stats", 10, 20, Renderer = "ClassBaseStats")]
        [SerializeField, FormerlySerializedAs("baseStats")] private List<ActorStatBaseEntry> _baseStats = new();
        [DefinitionEditorField("Base Stats", 10, 30)]
        [SerializeField] private List<ResourceBaseEntry> _resourceBases = new();
        [DefinitionEditorField("Growth", 20, 30, Hidden = true)]
        [SerializeField] private List<LegacyResourceGrowthEntry> _legacyResourceGrowth = new();

        [DefinitionEditorField("Spells", 30, 20, Renderer = "ClassSpells")]
        [SerializeField, FormerlySerializedAs("classSpellList")] private List<ClassSpell> _classSpellList = new();

        [DefinitionEditorField("Focus Stats", 40, 20, Renderer = "ClassFocusStats")]
        [SerializeField, FormerlySerializedAs("focusStats")] private List<ActorStatDefinition> _focusStats = new();
        [DefinitionEditorField("Focus Stats", 40, 30, Renderer = "ClassRelevantStats")]
        [SerializeField, FormerlySerializedAs("relevantStats")] private List<ActorStatDefinition> _relevantStats = new();
        [DefinitionEditorField("Focus Stats", 40, 40)]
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

        /// <summary>
        /// Stat growth per level for this class.
        /// </summary>
        public List<ClassStatGrowth> StatGrowthPerLevel => _statGrowthPerLevel;
        /// <summary>Gets the spells available to the class.</summary>
        public List<ClassSpell> ClassSpellList => _classSpellList;
        /// <summary>Gets the class base stats.</summary>
        public IReadOnlyList<ActorStatBaseEntry> BaseStats => _baseStats;
        /// <summary>Gets the class base resource entries.</summary>
        public IReadOnlyList<ResourceBaseEntry> ResourceBases => _resourceBases;
        /// <summary>Gets the staged legacy resource growth coefficients.</summary>
        public IReadOnlyList<LegacyResourceGrowthEntry> LegacyResourceGrowth => _legacyResourceGrowth;
        /// <summary>Gets the class focus stats.</summary>
        public IReadOnlyList<ActorStatDefinition> FocusStats => _focusStats;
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

        protected override string AssetPrefix => "Class";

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
