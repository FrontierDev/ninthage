using TMPro;

namespace Game.Client.UI.Tooltip
{
    internal static class TooltipText
    {
        internal static bool Set(TMP_Text field, string value)
        {
            value = string.IsNullOrWhiteSpace(value) ? string.Empty : value;
            bool visible = value.Length != 0;
            bool changed = field.text != value || field.gameObject.activeSelf != visible;
            if (field.text != value)
                field.text = value;
            if (field.gameObject.activeSelf != visible)
                field.gameObject.SetActive(visible);
            return changed;
        }
    }
}
