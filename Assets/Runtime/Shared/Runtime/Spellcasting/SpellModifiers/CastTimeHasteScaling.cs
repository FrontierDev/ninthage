using System;
using System.Linq;
using Game.Shared.Data;
using Debug = Game.Shared.Utility.FormattedDebug;
using UnityEngine.Scripting.APIUpdating;

using Game.Shared.Runtime.Actors;
using Game.Shared.Runtime.Spellcasting;
using Game.Shared.Utility;
namespace Game.Shared.Runtime.Spellcasting.SpellModifiers
{
    /// <summary>Scales spell cast time using actor haste.</summary>
    [Serializable]
    [MovedFrom(true, "Game.Shared", "Game.Shared")]
    public class CastTimeHasteScaling : ISpellModifier
    {
        public int Priority => 100; // runs first — sets the base cooldown
        public string Source => "CastTimeHasteScaling";

        public bool AppliesTo(SpellOverride spell)
            => spell.BaseDefinition.BaseCastTime > 0;

        public void Apply(SpellOverride spell, Actor actor)
        {
            // Legacy rating-based Haste is retired pending explicit modifiers.
        }

        public void Combine(ISpellModifier other) { }
    }
}
