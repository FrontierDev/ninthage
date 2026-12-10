using Game.Shared.Runtime.Actors;
using Game.Shared.Runtime.Spellcasting;

namespace Game.Shared.Data
{
    /// <summary>Defines an aura effect executed at a lifecycle phase.</summary>
    public abstract class AuraImmediateEffectDefinition : AuraEffectDefinition
    {
        /// <summary>Executes the effect against a target.</summary>
        public abstract void Execute(AuraContext ctx, Actor target);
    }
}
