using System;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.Editor.WorldEditorV2.UI
{
    /// <summary>The look of the Local Terrain Editor: its colours, and the parts its panels are made of.</summary>
    internal static class LocalTerrainUI
    {
        private const float LABEL_WIDTH = 104f;
        private const string SECTION_KEY = "NinthAge.LocalTerrainEditor.Section.";

        private static readonly Color CLEAR = new(0f, 0f, 0f, 0f);

        private static Color Shade(float dark, float light) => EditorGUIUtility.isProSkin ? new Color(dark, dark, dark) : new Color(light, light, light);
        internal static Color WarningColour => EditorGUIUtility.isProSkin ? new Color(0.95f, 0.68f, 0.2f) : new Color(0.75f, 0.4f, 0f);
        internal static Color GoodColour => EditorGUIUtility.isProSkin ? new Color(0.38f, 0.75f, 0.45f) : new Color(0.15f, 0.5f, 0.2f);
        private static Color CardColour => Shade(0.255f, 0.84f);
        private static Color LineColour => Shade(0.14f, 0.62f);
        private static Color WellColour => Shade(0.19f, 0.89f);
        private static Color HoverColour => Shade(0.29f, 0.8f);
        private static Color MutedColour => Shade(0.6f, 0.36f);
        private static Color AccentColour => EditorGUIUtility.isProSkin ? new Color(0.17f, 0.36f, 0.53f) : new Color(0.42f, 0.65f, 0.9f);
        private static Color AccentHoverColour => EditorGUIUtility.isProSkin ? new Color(0.21f, 0.44f, 0.65f) : new Color(0.5f, 0.71f, 0.94f);

        internal static void Show(VisualElement element, bool shown) => element.style.display = shown ? DisplayStyle.Flex : DisplayStyle.None;

        internal static VisualElement Row(bool wraps = false)
        {
            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            row.style.flexShrink = 0f;
            if (wraps) row.style.flexWrap = Wrap.Wrap;
            return row;
        }

        /// <summary>Takes up the room that is left in a row, so what comes after it lies on the right.</summary>
        internal static VisualElement Spring()
        {
            var spring = new VisualElement();
            spring.style.flexGrow = 1f;
            return spring;
        }

        /// <summary>A raised box.</summary>
        internal static VisualElement Card()
        {
            var card = new VisualElement();
            card.style.backgroundColor = CardColour;
            card.style.flexShrink = 0f;
            Pad(card.style, 8f, 8f);
            Border(card.style, LineColour, 1f, 4f);
            return card;
        }

        /// <summary>A sunken scrolling box.</summary>
        internal static ScrollView Well()
        {
            var well = new ScrollView();
            well.style.backgroundColor = WellColour;
            Border(well.style, LineColour, 1f, 4f);
            return well;
        }

        internal static Label Heading(string text)
        {
            var label = new Label(text);
            label.style.unityFontStyleAndWeight = FontStyle.Bold;
            return label;
        }

        internal static Label Muted(string text)
        {
            var label = new Label(text);
            label.style.color = MutedColour;
            label.style.fontSize = 11f;
            label.style.whiteSpace = WhiteSpace.Normal;
            return label;
        }

        internal static VisualElement Dot(Color colour)
        {
            var dot = new VisualElement();
            dot.style.width = dot.style.height = 8f;
            dot.style.flexShrink = 0f;
            dot.style.marginRight = 6f;
            dot.style.alignSelf = Align.Center;
            dot.style.backgroundColor = colour;
            Round(dot.style, 4f);
            return dot;
        }

        internal static Button Button(string text, string tooltip, Action clicked)
        {
            var button = new Button(clicked) { text = text, tooltip = tooltip };
            button.style.height = 22f;
            button.style.marginLeft = 0f;
            button.style.marginRight = 4f;
            button.style.marginTop = button.style.marginBottom = 2f;
            button.style.paddingLeft = button.style.paddingRight = 10f;
            return button;
        }

        /// <summary>The one button of a panel that finishes the job.</summary>
        internal static Button MainButton(string text, string tooltip, Action clicked)
        {
            var button = Button(text, tooltip, clicked);
            button.style.unityFontStyleAndWeight = FontStyle.Bold;
            button.style.color = EditorGUIUtility.isProSkin ? Color.white : Color.black;
            Hover(button, () => AccentColour, () => AccentHoverColour);
            return button;
        }

        internal static Button BarButton(string text, string tooltip, Action clicked)
        {
            var button = new ToolbarButton(clicked) { text = text, tooltip = tooltip };
            button.style.paddingLeft = button.style.paddingRight = 10f;
            button.style.unityTextAlign = TextAnchor.MiddleCenter;
            return button;
        }

        internal static Button Tab(string text, Action clicked)
        {
            var tab = BarButton(text, "", clicked);
            tab.style.paddingLeft = tab.style.paddingRight = 16f;
            return tab;
        }

        internal static void MarkTab(Button tab, bool open)
        {
            tab.style.unityFontStyleAndWeight = open ? FontStyle.Bold : FontStyle.Normal;
            tab.style.borderBottomWidth = 2f;
            tab.style.borderBottomColor = open ? AccentHoverColour : CLEAR;
        }

        /// <summary>A part of a panel that folds away under its title, and stays that way for the next thing selected.</summary>
        internal static Foldout Section(string title, bool open = true)
        {
            var key = SECTION_KEY + title;
            var section = new Foldout { text = title, value = SessionState.GetBool(key, open) };
            section.RegisterValueChangedCallback(changed =>
            {
                // Toggles inside the section send the same event up through it.
                if (changed.target == section) SessionState.SetBool(key, changed.newValue);
            });
            var header = section.Q<Toggle>();
            header.style.unityFontStyleAndWeight = FontStyle.Bold;
            header.style.marginLeft = 0f;
            header.style.marginTop = 0f;
            header.style.marginBottom = 4f;
            section.contentContainer.style.unityFontStyleAndWeight = FontStyle.Normal;
            section.contentContainer.style.marginLeft = 4f;
            section.style.flexShrink = 0f;
            section.style.paddingTop = 8f;
            section.style.paddingBottom = 6f;
            section.style.borderTopWidth = 1f;
            section.style.borderTopColor = LineColour;
            return section;
        }

        /// <summary>
        /// A slider with its number beside it. A Reset button shows while it is not at <paramref name="normal"/>. The returned
        /// action shows the value again after something else has changed it.
        /// </summary>
        internal static Action Slider(VisualElement parent, string label, string tooltip, float from, float to, float normal, Func<float> get, Action<float> set)
            => Slider(parent, label, tooltip, from, to, () => normal, get, set);

        /// <summary>The same for a normal value that can change.</summary>
        internal static Action Slider(VisualElement parent, string label, string tooltip, float from, float to, Func<float> normal, Func<float> get, Action<float> set)
        {
            var row = Row();
            var slider = new Slider(label, from, to) { showInputField = true, tooltip = tooltip };
            slider.style.flexGrow = 1f;
            slider.style.flexShrink = 1f;
            slider.style.marginLeft = 0f;
            Name(slider.labelElement);
            var reset = new Button { text = "Reset" };
            reset.style.fontSize = 10f;
            reset.style.width = 44f;
            reset.style.height = 18f;
            reset.style.marginLeft = 4f;
            reset.style.marginRight = 0f;
            reset.style.paddingLeft = reset.style.paddingRight = 0f;
            row.Add(slider);
            row.Add(reset);
            parent.Add(row);

            void Sync()
            {
                if (slider.value != get()) slider.SetValueWithoutNotify(get());
                reset.tooltip = $"Back to {normal():0.##}.";
                reset.style.visibility = Mathf.Approximately(get(), normal()) ? Visibility.Hidden : Visibility.Visible;
            }
            slider.RegisterValueChangedCallback(changed =>
            {
                set(changed.newValue);
                Sync();
            });
            reset.clicked += () =>
            {
                set(normal());
                Sync();
            };
            Sync();
            return Sync;
        }

        /// <summary>A number that takes effect when Enter is pressed or the field is left.</summary>
        internal static Action Number(VisualElement parent, string label, string tooltip, Func<float> get, Action<float> set)
        {
            var field = new FloatField(label) { isDelayed = true, tooltip = tooltip };
            field.style.marginLeft = 0f;
            Name(field.labelElement);
            field.RegisterValueChangedCallback(changed => set(changed.newValue));
            parent.Add(field);
            void Sync() => field.SetValueWithoutNotify(Mathf.Round(get() * 100f) / 100f);
            Sync();
            return Sync;
        }

        /// <summary>A line that says something about the selection. The returned action writes it again; it is left out while there is nothing to say.</summary>
        internal static Action Fact(VisualElement parent, string label, string tooltip, Func<string> get)
        {
            var row = Row();
            row.tooltip = tooltip;
            row.style.alignItems = Align.FlexStart;
            row.style.marginBottom = 3f;
            var name = Muted(label);
            Name(name);
            var value = new Label();
            value.style.flexGrow = 1f;
            value.style.flexBasis = 0f;
            value.style.whiteSpace = WhiteSpace.Normal;
            row.Add(name);
            row.Add(value);
            parent.Add(row);
            void Sync()
            {
                var text = get();
                Show(row, !string.IsNullOrEmpty(text));
                value.text = text ?? "";
            }
            Sync();
            return Sync;
        }

        /// <summary>What a key or click does in the Scene view.</summary>
        internal static void Hint(VisualElement parent, string keys, string does)
        {
            var row = Row();
            row.style.alignItems = Align.FlexStart;
            row.style.marginBottom = 3f;
            var name = Heading(keys);
            name.style.fontSize = 11f;
            Name(name);
            var text = Muted(does);
            text.style.flexGrow = 1f;
            text.style.flexBasis = 0f;
            row.Add(name);
            row.Add(text);
            parent.Add(row);
        }

        /// <summary>Colours an element, and colours it again under the mouse.</summary>
        internal static void Hover(VisualElement element, Func<Color> normal, Func<Color> over)
        {
            element.style.backgroundColor = normal();
            element.RegisterCallback<MouseEnterEvent>(_ => element.style.backgroundColor = over());
            element.RegisterCallback<MouseLeaveEvent>(_ => element.style.backgroundColor = normal());
        }

        internal static Color RowColour(bool selected) => selected ? AccentColour : CLEAR;
        internal static Color RowHoverColour(bool selected) => selected ? AccentColour : HoverColour;

        internal static void Pad(IStyle style, float x, float y)
        {
            style.paddingLeft = style.paddingRight = x;
            style.paddingTop = style.paddingBottom = y;
        }

        internal static void Border(IStyle style, Color colour, float width, float radius)
        {
            style.borderLeftWidth = style.borderRightWidth = style.borderTopWidth = style.borderBottomWidth = width;
            style.borderLeftColor = style.borderRightColor = style.borderTopColor = style.borderBottomColor = colour;
            Round(style, radius);
        }

        private static void Round(IStyle style, float radius)
            => style.borderTopLeftRadius = style.borderTopRightRadius = style.borderBottomLeftRadius = style.borderBottomRightRadius = radius;

        // Every label column in a panel has the same width.
        internal static void Name(VisualElement label)
        {
            label.style.width = label.style.minWidth = LABEL_WIDTH;
            label.style.flexShrink = 0f;
        }
    }
}
