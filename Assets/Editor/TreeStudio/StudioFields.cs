using System;
using System.Collections.Generic;
using Game.Editor.WorldEditorV2.UI;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace Game.Editor.TreeStudio
{
    /// <summary>
    /// The controls in the studio's settings. Every change goes through Undo, shows in the other controls that depend on it, and
    /// says whether the models have to be built again or only coloured.
    /// </summary>
    internal sealed class StudioFields
    {
        private const float RESET_WIDTH = 48f;   // of the Reset button beside a slider, so the numbers line up

        private readonly List<Action> _syncs = new();
        private Object _target;

        internal event Action ShapeChanged, LookChanged;

        /// <summary>Forgets the controls, for a new set that edits this object.</summary>
        internal void Start(Object target)
        {
            _syncs.Clear();
            _target = target;
        }

        /// <summary>Shows all values again.</summary>
        internal void Sync()
        {
            foreach (var sync in _syncs) sync();
        }

        /// <summary>A number that changes the shape.</summary>
        internal void Shape(VisualElement parent, string label, string tooltip, float from, float to, float normal, Func<float> get, Action<float> set) =>
            _syncs.Add(LocalTerrainUI.Slider(parent, label, tooltip, from, to, normal, get, value => ChangeShape(() => set(value))));

        /// <summary>A number that changes only the materials.</summary>
        internal void Look(VisualElement parent, string label, string tooltip, float from, float to, float normal, Func<float> get, Action<float> set) =>
            _syncs.Add(LocalTerrainUI.Slider(parent, label, tooltip, from, to, normal, get, value => ChangeLook(() => set(value))));

        /// <summary>How many different models there are.</summary>
        internal void Count(VisualElement parent, string label, string tooltip, int from, int to, Func<int> get, Action<int> set)
        {
            var count = new SliderInt(label, from, to) { showInputField = true, tooltip = tooltip };
            count.style.marginLeft = 0f;
            count.style.marginRight = RESET_WIDTH + 3f;
            LocalTerrainUI.Name(count.labelElement);
            count.RegisterValueChangedCallback(changed => ChangeShape(() => set(Mathf.Clamp(changed.newValue, from, to))));
            parent.Add(count);
            AddSync(() => count.SetValueWithoutNotify(get()));
        }

        /// <summary>One of a few named choices that changes the shape.</summary>
        internal void Choice(VisualElement parent, string label, string tooltip, string[] names, Func<int> get, Action<int> set)
        {
            var field = new DropdownField(label, new List<string>(names), get()) { tooltip = tooltip };
            field.style.marginLeft = 0f;
            LocalTerrainUI.Name(field.labelElement);
            field.RegisterValueChangedCallback(changed => ChangeShape(() => set(Array.IndexOf(names, changed.newValue))));
            parent.Add(field);
            AddSync(() => field.SetValueWithoutNotify(names[get()]));
        }

        internal void Colour(VisualElement parent, string label, Func<Color> get, Action<Color> set)
        {
            var field = new ColorField(label) { showAlpha = false };
            field.style.marginLeft = 0f;
            LocalTerrainUI.Name(field.labelElement);
            field.RegisterValueChangedCallback(changed => ChangeLook(() => set(changed.newValue)));
            parent.Add(field);
            AddSync(() => field.SetValueWithoutNotify(get()));
        }

        internal void ChangeShape(Action change)
        {
            Change(change);
            ShapeChanged?.Invoke();
        }

        internal void ChangeLook(Action change)
        {
            Change(change);
            LookChanged?.Invoke();
        }

        private void Change(Action change)
        {
            Undo.RecordObject(_target, "Edit in Tree Studio");
            change();
            EditorUtility.SetDirty(_target);
            Sync();
        }

        private void AddSync(Action sync)
        {
            sync();
            _syncs.Add(sync);
        }
    }
}
