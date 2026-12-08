using UnityEngine.EventSystems;

namespace Game.Client.UI.CharacterCreation
{
    /// <summary>
    /// Navigates to the previous character-creation stage.
    /// </summary>
    public sealed class UI_CC_BackStageButton : UI_Button
    {
        /// <inheritdoc/>
        public override void OnClick(PointerEventData eventData)
        {
            UI_CharacterCreationWindow window = UI_CharacterCreationWindow.Instance;
            if (window == null || window.CurrentStage == UI_CharacterCreationWindow.CreationStage.Race)
                return;

            var previousStage = (UI_CharacterCreationWindow.CreationStage)((int)window.CurrentStage - 1);
            if (!window.TrySetStage(previousStage))
                return;

            base.OnClick(eventData);
        }

        /// <summary>
        /// Sets whether the previous stage is available.
        /// </summary>
        public void SetAvailable(bool available)
        {
            Show();
            button.interactable = available;
        }
    }
}
