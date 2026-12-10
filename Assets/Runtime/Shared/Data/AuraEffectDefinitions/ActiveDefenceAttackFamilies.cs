using System;

namespace Game.Shared.Data.AuraEffectDefinitions
{
    /// <summary>Identifies attack families eligible for a defence.</summary>
    [Flags]
    public enum ActiveDefenceAttackFamilies { Default = 0, Melee = 1, Ranged = 2, Spell = 4, All = 7 }
}
