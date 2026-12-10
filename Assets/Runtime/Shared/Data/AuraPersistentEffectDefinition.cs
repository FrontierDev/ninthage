namespace Game.Shared.Data
{
    /// <summary>Defines persistent state granted while an aura is active.</summary>
    public abstract class AuraPersistentEffectDefinition : AuraEffectDefinition
    {
        /// <summary>Validates the effect in its owning aura.</summary>
        public abstract bool IsValid(AuraDefinition definition);
    }
}
