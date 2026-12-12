#if UNITY_EDITOR
using Debug = Game.Shared.Utility.FormattedDebug;
#endif
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Game.Client.UI.Tooltip
{
    /// <summary>Displays optional plain tooltip title, body and usage instruction.</summary>
    public sealed class UI_SimpleTooltip : MonoBehaviour
    {
        [SerializeField] private CanvasGroup _canvasGroup;
        [SerializeField] private TMP_Text _titleText;
        [SerializeField] private TMP_Text _bodyText;
        [SerializeField] private TMP_Text _usageText;
        [SerializeField] private float _maxWidth = 400f;

        private VerticalLayoutGroup _layoutGroup;
        private bool _hasBoundContent;

        internal CanvasGroup Group => _canvasGroup;

        private void Awake()
        {
            _layoutGroup = GetComponent<VerticalLayoutGroup>();
        }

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

            var layoutGroup = GetComponent<VerticalLayoutGroup>();
            if (layoutGroup == null)
            {
                Debug.Error($"'{name}' requires a VerticalLayoutGroup.");
            }
            else if (float.IsNaN(_maxWidth) || float.IsInfinity(_maxWidth)
                || _maxWidth <= layoutGroup.padding.horizontal)
            {
                Debug.Error(
                    $"'{name}' requires a finite maximum width greater than its horizontal padding.");
            }
        }
#endif

        internal bool Bind(string title, string body, string usage)
        {
            bool changed = TooltipText.Set(_titleText, title);
            changed |= TooltipText.Set(_bodyText, body);
            changed |= TooltipText.Set(_usageText, usage);

            if (!changed && _hasBoundContent)
                return false;

            float preferredWidth = 0f;

            if (_titleText.gameObject.activeSelf)
                preferredWidth = Mathf.Max(preferredWidth, _titleText.preferredWidth);

            if (_bodyText.gameObject.activeSelf)
                preferredWidth = Mathf.Max(preferredWidth, _bodyText.preferredWidth);

            if (_usageText.gameObject.activeSelf)
                preferredWidth = Mathf.Max(preferredWidth, _usageText.preferredWidth);

            float width = Mathf.Min(
                _maxWidth,
                Mathf.Ceil(preferredWidth + _layoutGroup.padding.horizontal));

            var rect = (RectTransform)transform;
            rect.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width);

            _hasBoundContent = true;
            return true;
        }
    }
}
