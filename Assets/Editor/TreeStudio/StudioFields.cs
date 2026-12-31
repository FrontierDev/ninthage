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

        internal event Action ShapeChanged, LookChanged, HomesChanged;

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
        internal void Choice(VisualElement parent, string label, string tooltip, string[] names, Func<int> get, Action<int> set) =>
            AddChoice(parent, label, tooltip, names, get, value => ChangeShape(() => set(value)));

        /// <summary>One of a few named choices that is saved, but leaves the shape as it is.</summary>
        internal void LookChoice(VisualElement parent, string label, string tooltip, string[] names, Func<int> get, Action<int> set) =>
            AddChoice(parent, label, tooltip, names, get, value => ChangeLook(() => set(value)));

        /// <summary>One of a few named choices that only says how the view shows things, and is not saved with them.</summary>
        internal void ViewChoice(VisualElement parent, string label, string tooltip, string[] names, Func<int> get, Action<int> set) =>
            AddChoice(parent, label, tooltip, names, get, value =>
            {
                set(value);
                LookChanged?.Invoke();
            });

        private void AddChoice(VisualElement parent, string label, string tooltip, string[] names, Func<int> get, Action<int> choose)
        {
            var field = new DropdownField(label, new List<string>(names), get()) { tooltip = tooltip };
            field.style.marginLeft = 0f;
            LocalTerrainUI.Name(field.labelElement);
            field.RegisterValueChangedCallback(changed => choose(Array.IndexOf(names, changed.newValue)));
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

        /// <summary>Names that are each in a list or not. A click puts one in or takes it out.</summary>
        internal void Homes(VisualElement parent, IEnumerable<string> names, Func<List<string>> list)
        {
            var row = LocalTerrainUI.Row(true);
            foreach (var name in names)
            {
                var chip = LocalTerrainUI.Button(name, "Click to put it here, or to take it away again.", () =>
                {
                    Change(() =>
                    {
                        if (!list().Remove(name)) list().Add(name);
                    });
                    HomesChanged?.Invoke();
                });
                chip.style.height = 20f;
                chip.style.fontSize = 11f;
                chip.style.paddingLeft = chip.style.paddingRight = 8f;
                row.Add(chip);
                AddSync(() => chip.style.backgroundColor = LocalTerrainUI.RowColour(list().Contains(name)));
            }
            parent.Add(row);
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
