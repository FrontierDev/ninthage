namespace Game.Client.UI
{
    /// <summary>
    /// Provides the client-side <c>UI_CC_NextStageButton</c> implementation.
    /// </summary>
    public sealed class UI_CC_NextStageButton : UI_Button
    {
        /// <summary>
        /// Stores the <c>_instance</c> value.
        /// </summary>
        public static UI_CC_NextStageButton _instance;
        /// <summary>
        /// Gets the shared client-side instance.
        /// </summary>
        public static UI_CC_NextStageButton Instance => _instance;

        private void Awake()
        {
            if (_instance != null && _instance != this) return;
            _instance = this;
            Hide();
        }

        private void OnDestroy()
        {
            if (!ReferenceEquals(_instance, this))
                return;

            _instance = null;
        }

        /// <inheritdoc/>
        public override void OnClick(UnityEngine.EventSystems.PointerEventData eventData)
        {
            if (UI_CharacterCreationWindow.Instance == null)
                return;

            var nextStage = (UI_CharacterCreationWindow.CreationStage)
                ((int)UI_CharacterCreationWindow.Instance.CurrentStage + 1);
            if (!UI_CharacterCreationWindow.Instance.TrySetStage(nextStage))
                return;

            base.OnClick(eventData); // Play SFX if assigned in the inspector.
        }

        /// <summary>
        /// Shows or hides this control based on whether the next stage is available.
        /// </summary>
        public void SetAvailable(bool available)
        {
            if (available) Show();
            else Hide();
        }
    }
}
