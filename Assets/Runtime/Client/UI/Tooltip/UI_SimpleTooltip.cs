#if UNITY_EDITOR
using Debug = Game.Shared.Utility.FormattedDebug;
#endif
using TMPro;
using UnityEngine;

namespace Game.Client.UI.Tooltip
{
    /// <summary>Displays optional plain tooltip title, body and usage instruction.</summary>
    public sealed class UI_SimpleTooltip : MonoBehaviour
    {
        [SerializeField] private CanvasGroup _canvasGroup;
        [SerializeField] private TMP_Text _titleText;
        [SerializeField] private TMP_Text _bodyText;
        [SerializeField] private TMP_Text _usageText;

        internal CanvasGroup Group => _canvasGroup;

#if UNITY_EDITOR
        private void OnValidate()
        {
            if (_canvasGroup == null || _canvasGroup.gameObject != gameObject
                || _titleText == null || _bodyText == null || _usageText == null
                || _titleText == _bodyText
                || _titleText == _usageText
                || _bodyText == _usageText
                || !_titleText.transform.IsChildOf(transform)
                || !_bodyText.transform.IsChildOf(transform)
                || !_usageText.transform.IsChildOf(transform)
                || _titleText.transform == transform
                || _bodyText.transform == transform
                || _usageText.transform == transform)
            {
                Debug.Error(
                    $"'{name}' requires its canvas group and three distinct descendant text fields.");
            }
        }
#endif

        internal bool Bind(string title, string body, string usage)
        {
            bool changed = TooltipText.Set(_titleText, title);
            changed |= TooltipText.Set(_bodyText, body);
            changed |= TooltipText.Set(_usageText, usage);
            return changed;
        }
    }
}
