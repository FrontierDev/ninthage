using UnityEngine;
using UnityEngine.UI;

namespace Game.Client.UI
{
    /// <summary>
    /// Provides the client-side <c>UI_CC_StageButton</c> implementation.
    /// </summary>
    public class UI_CC_StageButton : UI_Button
    {
        private static readonly Color ACTIVE_STAGE_COLOR = new Color32(203, 176, 120, 255);

        [SerializeField] private UI_CharacterCreationWindow.CreationStage _targetStage;

        private Color _defaultDisabledColor;

        public UI_CharacterCreationWindow.CreationStage TargetStage => _targetStage;

        private void Awake()
        {
            if (button != null)
                _defaultDisabledColor = button.colors.disabledColor;
        }

        /// <inheritdoc/>
        public override void OnClick(UnityEngine.EventSystems.PointerEventData eventData)
        {
            if (UI_CharacterCreationWindow.Instance == null ||
                !UI_CharacterCreationWindow.Instance.TrySetStage(_targetStage))
            {
                return;
            }

            base.OnClick(eventData); // Play SFX if assigned in the inspector.
        }

        public void UpdateStageState(UI_CharacterCreationWindow.CreationStage currentStage, bool available)
        {
            if (button == null)
                return;

            bool isCurrent = _targetStage == currentStage;
            ColorBlock colors = button.colors;
            colors.disabledColor = isCurrent ? ACTIVE_STAGE_COLOR : _defaultDisabledColor;
            button.colors = colors;
            button.interactable = available && !isCurrent;
        }
    }
}
