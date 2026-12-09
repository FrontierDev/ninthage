using System;
using System.Collections.Generic;
using Game.Shared.Runtime.Actors;
using Game.Shared.Utility;
using UnityEngine;
using UnityEngine.Serialization;

namespace Game.Shared.Data
{
    /// <summary>Stores an authored resource capacity curve for one class.</summary>
    [Serializable]
    public sealed class RaceResourceCurve
    {
        [SerializeField] private ClassDefinition _class;
        [SerializeField] private ResourceDefinition _resource;
        [SerializeField] private float _levelOneCapacity;
        [SerializeField] private float _levelSeventyCapacity;
        [SerializeField] private float _exponent;
        [SerializeField] private List<float> _capacities = new();

        /// <summary>Gets the class associated with this curve.</summary>
        public ClassDefinition Class => _class;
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
            if (_class == null || _resource == null || !IsFiniteNonnegative(_levelOneCapacity)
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

    [System.Serializable]
    /// <summary>Defines a faction reputation granted when a character starts.</summary>
    public class PlayerStartingReputation
    {
        /// <summary>Gets or sets the starting faction.</summary>
        public FactionDefinition Faction;
        /// <summary>Gets or sets the starting reputation.</summary>
        public int Reputation;
    }

    /// <summary>Qualitative race information displayed during character creation only.</summary>
    [Serializable]
    public sealed class RacialTraitDescription
    {
        [SerializeField] private string _title;
        [SerializeField, TextArea(2, 4)] private string _description;
        [SerializeField] private Sprite _icon;

        /// <summary>Gets the authored trait title.</summary>
        public string Title => _title;

        /// <summary>Gets the authored qualitative trait description.</summary>
        public string Description => _description;

        /// <summary>Gets the optional trait icon.</summary>
        public Sprite Icon => _icon;
    }

    /// <summary>Cosmetic heritage presentation for a race.</summary>
    [Serializable]
    public sealed class HeritageDescription
    {
        [SerializeField] private string _title;
        [SerializeField] private Sprite _icon;
        [SerializeField, TextArea(2, 4)] private string _description;

        /// <summary>Gets the authored heritage title.</summary>
        public string Title => _title;

        /// <summary>Gets the optional heritage icon.</summary>
        public Sprite Icon => _icon;

        /// <summary>Gets the authored heritage description.</summary>
        public string Description => _description;
    }

    /// <summary>
    /// Defines a player race (e.g. Human, Elf, Dwarf).
    /// </summary>
    [CreateAssetMenu(fileName = "RaceDefinition_", menuName = "NinthAge/Definitions/Race Definition")]
    public class RaceDefinition : DataDefinition
    {
        /// <summary>Directory containing client-only character-selection environment scenes.</summary>
        public const string CHARACTER_SELECTION_BACKGROUND_SCENE_DIRECTORY =
            "Assets/Runtime/Client/Scenes/CharacterSelection/";

        [DefinitionEditorField("General", 0, 30)]
        [SerializeField]
        [TextArea(3, 5)]
        [FormerlySerializedAs("description")]
        private string _description;

        [DefinitionEditorField("General", 0, 20)]
        [SerializeField]
        [FormerlySerializedAs("icon")]
        private Sprite _icon;

        [DefinitionEditorField("General", 0, 40)]
        [SerializeField]
        [FormerlySerializedAs("isPlayable")]
        private bool _isPlayable;

        [DefinitionEditorField("General", 0, 50)]
        [SerializeField]
        [FormerlySerializedAs("defaultPVPFaction")]
        private FactionDefinition _defaultPVPFaction;
        /// <summary>Gets the default player-versus-player faction.</summary>
        public FactionDefinition DefaultPVPFaction => _defaultPVPFaction;

        [DefinitionEditorField("General", 0, 60,
            Label = "Character Selection Background",
            Renderer = "CharacterSelectionBackgroundScene")]
        [SerializeField]
        private string _characterSelectionBackgroundScenePath;

        /// <summary>Gets the authored build scene path for this race's character-selection background.</summary>
        public string CharacterSelectionBackgroundScenePath => _characterSelectionBackgroundScenePath;

        [DefinitionEditorField("General", 0, 70, Label = "Disallowed Classes")]
        [SerializeField]
        private List<ClassDefinition> _disallowedClasses = new();

        /// <summary>Gets the classes explicitly excluded for this race.</summary>
        public IReadOnlyList<ClassDefinition> DisallowedClasses => _disallowedClasses;

        /// <summary>Reports whether this race permits the given class.</summary>
        public bool AllowsClass(ClassDefinition definition) =>
            definition != null && !_disallowedClasses.Contains(definition);

        [DefinitionEditorField("Creation Presentation", 5, 10)]
        [SerializeField] private string _homeland;

        [DefinitionEditorField("Creation Presentation", 5, 20)]
        [TextArea(2, 4)]
        [SerializeField] private string _culture;

        [DefinitionEditorField("Creation Presentation", 5, 30)]
        [SerializeField] private Sprite _creationIllustration;

        /// <summary>Gets the optional creation-presentation homeland.</summary>
        public string Homeland => _homeland;

        /// <summary>Gets the optional creation-presentation culture.</summary>
        public string Culture => _culture;

        /// <summary>Gets the optional creation-presentation illustration.</summary>
        public Sprite CreationIllustration => _creationIllustration;

        [DefinitionEditorField("Creation Presentation", 5, 40, Label = "Racial Traits")]
        [SerializeField] private List<RacialTraitDescription> _racialTraits = new();

        /// <summary>Gets the ordered author-written qualitative race traits.</summary>
        public IReadOnlyList<RacialTraitDescription> RacialTraits => _racialTraits;

        [DefinitionEditorField("Creation Presentation", 5, 50, Label = "Heritages")]
        [SerializeField] private List<HeritageDescription> _heritages = new();

        /// <summary>Gets the ordered cosmetic heritages for this race.</summary>
        public IReadOnlyList<HeritageDescription> Heritages => _heritages;

        [DefinitionEditorField("Starting State", 10, 20, Label = "Starting Location ID")]
        [SerializeField]
        private string _startingLocationID;
        /// <summary>Gets the stable authored starting location ID.</summary>
        public string StartingLocationID => _startingLocationID;

        [DefinitionEditorField("Starting State", 10, 30)]
        [SerializeField]
        [FormerlySerializedAs("startingReputations")]
        private List<PlayerStartingReputation> _startingReputations = new();
        /// <summary>Gets the starting reputation entries.</summary>
        public IReadOnlyList<PlayerStartingReputation> StartingReputations => _startingReputations;

        [DefinitionEditorField("Base Stats", 20, 20, Renderer = "RaceBaseStats")]
        [SerializeField]
        [FormerlySerializedAs("baseStats")]
        private List<ActorStatBaseEntry> _baseStats = new();
        /// <summary>Gets the base stats for the race.</summary>
        public IReadOnlyList<ActorStatBaseEntry> BaseStats => _baseStats;

        [DefinitionEditorField("Resource Curves", 30, 20, Renderer = "RaceResourceCurves")]
        [SerializeField] private List<RaceResourceCurve> _resourceCurves = new();
        /// <summary>Gets the authored class and resource capacity curves.</summary>
        public IReadOnlyList<RaceResourceCurve> ResourceCurves => _resourceCurves?.AsReadOnly();

        /// <summary>Tries to read an authored resource capacity for a class and level.</summary>
        /// <param name="classDefinition">The class associated with the curve.</param>
        /// <param name="resourceDefinition">The resource associated with the curve.</param>
        /// <param name="level">The level to read.</param>
        /// <param name="capacity">The authored capacity, or zero if unavailable.</param>
        /// <returns>Whether a unique valid curve contains the requested level.</returns>
        public bool TryGetResourceCapacity(ClassDefinition classDefinition, ResourceDefinition resourceDefinition, int level, out float capacity)
        {
            capacity = default;
            if (!AllowsClass(classDefinition) || resourceDefinition == null || _resourceCurves == null
                || level < ExperienceCalculator.MIN_LEVEL || level > ExperienceCalculator.MAX_LEVEL)
                return false;

            RaceResourceCurve match = null;
            foreach (RaceResourceCurve curve in _resourceCurves)
            {
                if (curve == null || curve.Class != classDefinition || curve.Resource != resourceDefinition)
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

        /// <summary>
        /// Detailed description of this race.
        /// </summary>
        public string Description => _description;

        /// <summary>
        /// Icon sprite for UI display.
        /// </summary>
        public Sprite Icon => _icon;

        /// <summary>
        /// Indicates if this race is playable by the player.
        /// </summary>
        public bool IsPlayable => _isPlayable;

        /// <inheritdoc />
        public override bool IsValid()
        {
            if (!base.IsValid())
                return false;
            if (_disallowedClasses == null)
            {
                Debug.LogError($"[{GetType().Name}] Race '{DefinitionID}' has a null disallowed classes list");
                return false;
            }

            var disallowedClasses = new HashSet<ClassDefinition>();
            foreach (ClassDefinition classDefinition in _disallowedClasses)
            {
                if (classDefinition == null || !disallowedClasses.Add(classDefinition))
                {
                    Debug.LogError($"[{GetType().Name}] Race '{DefinitionID}' has a null or duplicate disallowed class");
                    return false;
                }
            }
            if (_isPlayable && string.IsNullOrWhiteSpace(_startingLocationID))
            {
                Debug.LogError($"[{GetType().Name}] Playable race '{DefinitionID}' has no StartingLocationID");
                return false;
            }

            if (_resourceCurves == null)
            {
                Debug.LogError($"[{GetType().Name}] Race '{DefinitionID}' has a null resource curve list");
                return false;
            }

            var curveKeys = new HashSet<(ClassDefinition, ResourceDefinition)>();
            foreach (RaceResourceCurve curve in _resourceCurves)
            {
                if (curve == null || !curve.HasValidTable() || !AllowsClass(curve.Class)
                    || !curveKeys.Add((curve.Class, curve.Resource)))
                {
                    Debug.LogError($"[{GetType().Name}] Race '{DefinitionID}' has an invalid, disallowed, or duplicate resource curve");
                    return false;
                }
            }

            return true;
        }

        /// <inheritdoc />
        protected override void OnDefinitionValidate()
        {
            for (int i = 0; _racialTraits != null && i < _racialTraits.Count; i++)
            {
                RacialTraitDescription trait = _racialTraits[i];
                if (trait == null)
                {
                    Debug.LogError($"[{GetType().Name}] Race '{DefinitionID}' has a null racial trait at index {i}.", this);
                    continue;
                }

                if (string.IsNullOrWhiteSpace(trait.Title))
                    Debug.LogError($"[{GetType().Name}] Race '{DefinitionID}' has a racial trait with no title at index {i}.", this);

                if (string.IsNullOrWhiteSpace(trait.Description))
                    Debug.LogError($"[{GetType().Name}] Race '{DefinitionID}' has a racial trait with no description at index {i}.", this);
            }

            if (_heritages == null)
            {
                Debug.LogError($"[{GetType().Name}] Race '{DefinitionID}' has a null heritages list.", this);
                return;
            }

            for (int i = 0; i < _heritages.Count; i++)
            {
                HeritageDescription heritage = _heritages[i];
                if (heritage == null)
                {
                    Debug.LogError($"[{GetType().Name}] Race '{DefinitionID}' has a null heritage at index {i}.", this);
                    continue;
                }

                if (string.IsNullOrWhiteSpace(heritage.Title))
                    Debug.LogError($"[{GetType().Name}] Race '{DefinitionID}' has a heritage with no title at index {i}.", this);

                if (string.IsNullOrWhiteSpace(heritage.Description))
                    Debug.LogError($"[{GetType().Name}] Race '{DefinitionID}' has a heritage with no description at index {i}.", this);
            }
        }

        protected override string AssetPrefix => "Race";
    }
}
