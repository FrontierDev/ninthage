namespace Game.Client.UI
{
    /// <summary>Retains the old serialized window identity until its assets are removed.</summary>
    public sealed class UI_TooltipWindow : UI_Window
    {
        protected override void Start()
        {
            base.Start();
            if (!Game.Shared.Runtime.Runtime.IsServer())
                HideImmediate();
        }

        /// <inheritdoc/>
        public override void Show() { }

        /// <inheritdoc/>
        public override void ShowImmediate() { }

        /// <inheritdoc/>
        public override void Toggle() { }
    }
}
