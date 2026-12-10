using System;
using System.Collections.Generic;
using Game.Shared.Data;
using Game.Shared.Utility;
using UnityEngine;

namespace Game.Shared
{
    /// <summary>
    /// Master game configuration.
    /// Contains only essential tunable parameters.
    /// </summary>
    [CreateAssetMenu(menuName = "NinthAge/Config/Game Configuration", fileName = "GameConfiguration")]
    public class GameConfiguration : ScriptableObject
    {
        [Header("Persistence Settings")]
        [SerializeField]
        /// <summary>Gets or sets the player persistence file path.</summary>
        public string PlayerDataFilePath = "player_data.json";
        [SerializeField]
        /// <summary>Gets or sets whether player data is cleared at startup.</summary>
        public bool ClearPlayerDataOnStart = false;

        [Header("World Settings")]
        [SerializeField]
        /// <summary>Gets or sets the shared horizontal size in metres for origin/network position cells and authored environment tiles.</summary>
        public int ChunkSize = 256;

        [Header("Spatial Index Settings")]
        [SerializeField]
        /// <summary>Gets or sets the independent broad-phase spatial-index cell width in metres.</summary>
        public float SpatialIndexCellWidth = 64f;
        [SerializeField]
        /// <summary>Gets or sets the actor visibility entry radius in metres.</summary>
        public float ActorVisibilityEntryRadius = 80f;
        [SerializeField]
        /// <summary>Gets or sets the actor visibility exit radius in metres.</summary>
        public float ActorVisibilityExitRadius = 96f;
        [SerializeField]
        /// <summary>Gets or sets the NPC Full entry radius in metres.</summary>
        public float NPCFullEntryRadius = 40f;
        [SerializeField]
        /// <summary>Gets or sets the NPC Full exit radius in metres.</summary>
        public float NPCFullExitRadius = 48f;

        [Header("Physics Settings")]
        [SerializeField]
        /// <summary>Gets or sets the movement gravity.</summary>
        public float Gravity = -9.81f;
        [SerializeField]
        /// <summary>Gets or sets the ground detection radius.</summary>
        public float GroundDetectionRadius = 0.5f;
        [SerializeField]
        /// <summary>Gets or sets the layer mask name used for ground detection.</summary>
        public string GroundDetectionMaskName = "Terrain"; // Default to layer 0 (can be changed in the editor)
        [SerializeField]
        /// <summary>Gets or sets the layer mask for solid colliders that block character arrival, separate from ground-support detection.</summary>
        public LayerMask CharacterArrivalBlockingMask;

        [Header("Movement Settings")]
        /// <summary>Gets or sets the maximum fall speed.</summary>
        public float MaxFallSpeed = 50f;

        [Header("Spellcasting Settings")]
        /// <summary>Gets or sets the spell range buffer used during channel ticks.</summary>
        public float SpellCastRangeTickBuffer = 2.0f; // Extra range buffer to account for movement and latency
        /// <summary>Gets or sets the spell range buffer used at cast end.</summary>
        public float SpellCastRangeEndBuffer = 5.0f; // Additional buffer for the final range check at cast end
        /// <summary>Gets or sets the optional spell hit chance stat.</summary>
        public ActorStatDefinition SpellHitChanceStat; // Optional stat to determine hit chance for damaging spells
        /// <summary>Gets or sets the optional melee hit chance stat.</summary>
        public ActorStatDefinition MeleeHitChanceStat; // Optional stat to determine hit chance for melee attacks
        /// <summary>Gets or sets the optional ranged hit chance stat.</summary>
        public ActorStatDefinition RangedHitChanceStat; // Optional stat to determine hit chance for ranged attacks
        /// <summary>Gets or sets the base miss chance percentage.</summary>
        public float BaseMissChance = 5f; // Base miss chance percentage if no stat is defined
        /// <summary>Gets or sets the miss chance penalty per level difference.</summary>
        public float MissChancePerLevelPenalty = 1f; // Additional miss chance per level difference between caster and target
        /// <summary>Gets or sets the maximum miss chance percentage.</summary>
        public float MaximumMissChance = 99f;
        /// <summary>Gets or sets the melee critical chance stat.</summary>
        public ActorStatDefinition MeleeCritChanceStat;
        /// <summary>Gets or sets the ranged critical chance stat.</summary>
        public ActorStatDefinition RangedCritChanceStat;
        /// <summary>Gets or sets the spell critical chance stat.</summary>
        public ActorStatDefinition SpellCritChanceStat;
        /// <summary>Gets or sets the optional critical resistance stat.</summary>
        public ActorStatDefinition CritResistanceStat; // Optional stat to reduce incoming crit chance
        /// <summary>Gets or sets the base critical chance percentage.</summary>
        public float BaseCritChance = 5f;
        /// <summary>Gets or sets the critical chance penalty per level.</summary>
        public float CritChancePerLevelPenalty = 1f; // Crit chance reduction per level the target is above you
        /// <summary>Gets or sets the critical damage multiplier.</summary>
        public float CritDamageMultiplier = 1.5f;

        /// <summary>Gets or sets the global cooldown duration.</summary>
        public float GlobalCooldownDuration = 1.0f;

        [Header("Combat Settings")]
        [SerializeField] private float _resistanceMitigationMinLevelK;
        [SerializeField] private float _resistanceMitigationMaxLevelK;
        [SerializeField] private float _resistanceMitigationExponent;
        [SerializeField] private List<float> _resistanceMitigationTable = new();

        [Header("Server Simulation Settings")]
        [SerializeField]
        /// <summary>Gets or sets the authoritative server simulation tick duration in seconds.</summary>
        public float ServerSimulationTickDuration = 0.05f;
        [SerializeField]
        /// <summary>Gets or sets the maximum number of overdue simulation ticks executed in one Unity frame.</summary>
        public int ServerSimulationMaxCatchUpTicks = 4;
        [SerializeField]
        /// <summary>Gets or sets the lower-rate NPC proximity and aggro decision interval in seconds.</summary>
        public float NPCAggroDecisionIntervalSeconds = 0.2f;

        [Header("Session Lifecycle Settings")]
        [SerializeField]
        /// <summary>Gets or sets the minimum disconnect grace duration in seconds.</summary>
        public float DisconnectGraceSeconds = 30f;
        [SerializeField]
        /// <summary>Gets or sets the ordinary non-safe logout countdown in seconds.</summary>
        public float LogoutCountdownSeconds = 20f;
        [SerializeField]
        /// <summary>Gets or sets the authoritative combat-lock duration in seconds.</summary>
        public float CombatLockSeconds = 5f;
        [SerializeField]
        /// <summary>Gets or sets the authoritative hostile-damage lock duration in seconds.</summary>
        public float HostileDamageLockSeconds = 5f;

        [Header("Item Quality Colors")]
        /// <summary>Gets or sets the poor item color.</summary>
        public Color PoorColor = new(0.62f, 0.62f, 0.62f, 1f);
        /// <summary>Gets or sets the common item color.</summary>
        public Color CommonColor = new(1f, 1f, 1f, 1f);
        /// <summary>Gets or sets the uncommon item color.</summary>
        public Color UncommonColor = new(0.12f, 1f, 0f, 1f);
        /// <summary>Gets or sets the rare item color.</summary>
        public Color RareColor = new(0f, 0.44f, 0.87f, 1f);
        /// <summary>Gets or sets the epic item color.</summary>
        public Color EpicColor = new(0.64f, 0.21f, 0.93f, 1f);
        /// <summary>Gets or sets the legendary item color.</summary>
        public Color LegendaryColor = new(1f, 0.5f, 0f, 1f);

        [Header("Auto-Attack Settings")]
        /// <summary>Gets or sets the configured auto-attack spell.</summary>
        public SpellDefinition AutoAttackSpell;

        [Header("Connection Settings")]
        [SerializeField]
        /// <summary>Gets or sets the server address.</summary>
        public string ServerAddress = "127.0.0.1";
        [SerializeField]
        /// <summary>Gets or sets the server port.</summary>
        public ushort ServerPort = 8888;
        [SerializeField]
        /// <summary>Gets or sets the public Master Server base URL used by the game client.</summary>
        public string MasterServerURL = "http://127.0.0.1:5080";

        [Header("Character Presentation")]
        [SerializeField]
        private string _defaultCharacterBackgroundScenePath;

        /// <summary>Gets the default local background before a character-creation race is selected.</summary>
        public string DefaultCharacterBackgroundScenePath => _defaultCharacterBackgroundScenePath;

        /// <summary>Validates the fixed shared 256 metre origin, network and authored environment grid.</summary>
        /// <exception cref="InvalidOperationException">Thrown when <see cref="ChunkSize"/> is not exactly 256.</exception>
        public void ValidateWorldGridConfiguration()
        {
            if (ChunkSize != 256)
            {
                throw new InvalidOperationException(
                    $"{nameof(ChunkSize)} must be exactly 256 metres for the shared world grid.");
            }
        }

        /// <summary>
        /// Validates the spatial-index and actor-visibility settings required by the authoritative server.
        /// </summary>
        /// <exception cref="InvalidOperationException">
        /// Thrown when a spatial setting is non-finite, non-positive, or has an exit radius below the entry radius.
        /// </exception>
        public void ValidateSpatialConfiguration()
        {
            ValidatePositiveFinite(SpatialIndexCellWidth, nameof(SpatialIndexCellWidth));
            ValidatePositiveFinite(ActorVisibilityEntryRadius, nameof(ActorVisibilityEntryRadius));
            ValidatePositiveFinite(ActorVisibilityExitRadius, nameof(ActorVisibilityExitRadius));
            ValidatePositiveFinite(NPCFullEntryRadius, nameof(NPCFullEntryRadius));
            ValidatePositiveFinite(NPCFullExitRadius, nameof(NPCFullExitRadius));

            if (ActorVisibilityExitRadius < ActorVisibilityEntryRadius)
            {
                throw new InvalidOperationException(
                    $"{nameof(ActorVisibilityExitRadius)} must be greater than or equal to {nameof(ActorVisibilityEntryRadius)}.");
            }

            if (NPCFullExitRadius < NPCFullEntryRadius)
            {
                throw new InvalidOperationException(
                    $"{nameof(NPCFullExitRadius)} must be greater than or equal to {nameof(NPCFullEntryRadius)}.");
            }

            if (NPCFullExitRadius > ActorVisibilityEntryRadius)
            {
                throw new InvalidOperationException(
                    $"{nameof(NPCFullExitRadius)} must be less than or equal to {nameof(ActorVisibilityEntryRadius)}.");
            }
        }

        /// <summary>Validates the session lifecycle durations used by authoritative logout policy.</summary>
        /// <exception cref="InvalidOperationException">
        /// Thrown when a duration is non-finite or below its required minimum.
        /// </exception>
        public void ValidateSessionLifecycleConfiguration()
        {
            ValidatePositiveFinite(DisconnectGraceSeconds, nameof(DisconnectGraceSeconds));
            ValidatePositiveFinite(LogoutCountdownSeconds, nameof(LogoutCountdownSeconds));
            ValidatePositiveFinite(CombatLockSeconds, nameof(CombatLockSeconds));
            ValidatePositiveFinite(HostileDamageLockSeconds, nameof(HostileDamageLockSeconds));

            if (DisconnectGraceSeconds < 30f)
            {
                throw new InvalidOperationException(
                    $"{nameof(DisconnectGraceSeconds)} must be greater than or equal to 30 seconds.");
            }
        }

        /// <summary>Gets the saved resistance mitigation constant for an attacker level.</summary>
        public float GetResistanceMitigationConstant(int attackerLevel)
        {
            int level = Mathf.Clamp(attackerLevel, ExperienceCalculator.MIN_LEVEL, ExperienceCalculator.MAX_LEVEL);
            return _resistanceMitigationTable[level - ExperienceCalculator.MIN_LEVEL];
        }

        /// <summary>Validates the authored resistance mitigation coefficients and table.</summary>
        public void ValidateResistanceMitigationConfiguration()
        {
            if (_resistanceMitigationTable == null || _resistanceMitigationTable.Count == 0)
                throw new InvalidOperationException("Resistance mitigation table is not authored; use Save Curve in the GameConfiguration Inspector.");

            ValidatePositiveFinite(_resistanceMitigationMinLevelK, nameof(_resistanceMitigationMinLevelK));
            ValidatePositiveFinite(_resistanceMitigationMaxLevelK, nameof(_resistanceMitigationMaxLevelK));
            ValidatePositiveFinite(_resistanceMitigationExponent, nameof(_resistanceMitigationExponent));
            if (_resistanceMitigationMaxLevelK < _resistanceMitigationMinLevelK)
                throw new InvalidOperationException("_resistanceMitigationMaxLevelK must be at least _resistanceMitigationMinLevelK.");
            int count = ExperienceCalculator.MAX_LEVEL - ExperienceCalculator.MIN_LEVEL + 1;
            if (_resistanceMitigationTable.Count != count)
                throw new InvalidOperationException("_resistanceMitigationTable has an invalid number of levels.");
            for (int i = 0; i < count; i++)
            {
                float value = _resistanceMitigationTable[i];
                ValidatePositiveFinite(value, $"_resistanceMitigationTable level {ExperienceCalculator.MIN_LEVEL + i}");
                if (i > 0 && value < _resistanceMitigationTable[i - 1])
                    throw new InvalidOperationException($"_resistanceMitigationTable decreases at level {ExperienceCalculator.MIN_LEVEL + i}.");
            }
            if (_resistanceMitigationTable[0] != _resistanceMitigationMinLevelK
                || _resistanceMitigationTable[count - 1] != _resistanceMitigationMaxLevelK)
                throw new InvalidOperationException("_resistanceMitigationTable endpoints must match the authored coefficients.");
        }

        private static void ValidatePositiveFinite(float value, string settingName)
        {
            if (float.IsNaN(value) || float.IsInfinity(value) || value <= 0f)
            {
                throw new InvalidOperationException($"{settingName} must be finite and strictly positive.");
            }
        }
    }
}
