using System;

namespace Game.Shared.Data
{
    /// <summary>Defines a stat's flat racial growth per character level.</summary>
    [Serializable]
    public struct RaceStatGrowth
    {
        /// <summary>Gets or sets the stat affected by the growth.</summary>
        public ActorStatDefinition Stat;

        /// <summary>Gets or sets the flat growth contributed per level after level one.</summary>
        public float FlatPerLevel;
    }
}
