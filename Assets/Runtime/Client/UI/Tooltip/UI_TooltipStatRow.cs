#if UNITY_EDITOR
using Debug = Game.Shared.Utility.FormattedDebug;
#endif
using System.Globalization;
using TMPro;
using UnityEngine;

namespace Game.Client.UI.Tooltip
{
    /// <summary>Displays one authored item-stat row.</summary>
    public sealed class UI_TooltipStatRow : MonoBehaviour
    {
        [SerializeField] private TMP_Text _valueText;

#if UNITY_EDITOR
        private void OnValidate()
        {
            if (_valueText == null || !_valueText.transform.IsChildOf(transform))
                Debug.Error($"'{name}' requires an owned value text.");
        }
#endif

        internal bool Bind(float value)
        {
            string text = value.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture);
            bool visible = value != 0f;
            bool dirty = _valueText.text != text || gameObject.activeSelf != visible;
            _valueText.text = text;
            gameObject.SetActive(visible);
            return dirty;
        }
    }
}
