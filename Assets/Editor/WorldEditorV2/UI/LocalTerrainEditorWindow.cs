using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.Editor.WorldEditorV2.UI
{
    /// <summary>
    /// A window that edits what lies on the exported tiles, in the Scene view: one tab for each LocalTerrainTool, with Save and
    /// Revert for the tab that is open. Each kind of window (Environment, Infrastructure, Gameplay) lists its own tools. Only the
    /// window used last draws and handles its open tab in the Scene view, so two open windows never answer the same click.
    /// </summary>
    internal abstract class LocalTerrainEditorWindow : EditorWindow
    {
        private static LocalTerrainEditorWindow _active;   // the window used last: the one whose open tab owns the Scene view

        [SerializeField] private int _open;   // index of the tab that is open
        private LocalTerrainTool[] _tools;
        private readonly List<Button> _tabs = new();
        private readonly List<VisualElement> _panels = new();
        private VisualElement _dot;
        private Label _state;
        private Button _save, _revert;

        private LocalTerrainTool Open => _tools[_open];

        /// <summary>Name on the window's tab and in its dialogs.</summary>
        protected abstract string WindowName { get; }

        /// <summary>The window's tools, one per tab, in tab order. Called once each time the window is enabled.</summary>
        protected abstract LocalTerrainTool[] CreateTools();

        private void OnEnable()
        {
            minSize = new Vector2(340f, 360f);
            saveChangesMessage = $"The {WindowName} has unsaved changes. Save them?";
            _tools = CreateTools();
            _open = Mathf.Clamp(_open, 0, _tools.Length - 1);
            foreach (var tool in _tools)
            {
                tool.Enable();
                tool.StateChanged += Sync;
            }
            if (_active == null) _active = this;
            SceneView.duringSceneGui += OnSceneGui;
        }

        private void OnDisable()
        {
            SceneView.duringSceneGui -= OnSceneGui;
            if (_active == this) _active = null;
            foreach (var tool in _tools)
            {
                tool.StateChanged -= Sync;
                tool.Disable();
            }
            SceneView.RepaintAll();
        }

        private void CreateGUI()
        {
            _tabs.Clear();
            _panels.Clear();
            rootVisualElement.Clear();

            var bar = new Toolbar();
            bar.style.height = 26f;
            bar.style.flexShrink = 0f;
            for (var i = 0; i < _tools.Length; i++)
            {
                var index = i;
                var tab = LocalTerrainUI.Tab(_tools[i].Title, () => Show(index));
                _tabs.Add(tab);
                bar.Add(tab);
            }
            bar.Add(LocalTerrainUI.Spring());
            _dot = LocalTerrainUI.Dot(LocalTerrainUI.WarningColour);
            _state = LocalTerrainUI.Muted("");
            _state.style.marginRight = 8f;
            _state.style.alignSelf = Align.Center;
            _revert = LocalTerrainUI.BarButton("Revert", "Drops the changes since the last save.", Revert);
            _save = LocalTerrainUI.BarButton("Save", "Saves the changes. The tiles stay as they are until you apply.", SaveChanges);
            bar.Add(_dot);
            bar.Add(_state);
            bar.Add(_revert);
            bar.Add(_save);
            rootVisualElement.Add(bar);

            foreach (var tool in _tools)
            {
                var panel = tool.Build();
                panel.style.flexGrow = 1f;
                panel.style.flexBasis = 0f;
                _panels.Add(panel);
                rootVisualElement.Add(panel);
            }
            Show(_open);
        }

        private void Show(int index)
        {
            if (index != _open) Open.Leave();
            _open = index;
            _active = this;
            for (var i = 0; i < _tools.Length; i++)
            {
                LocalTerrainUI.MarkTab(_tabs[i], i == _open);
                LocalTerrainUI.Show(_panels[i], i == _open);
            }
            Sync();
            SceneView.RepaintAll();
        }

        private void OnFocus()
        {
            if (_tools == null) return;
            if (_active != this)
            {
                if (_active != null) _active.Open.Leave();
                _active = this;
                SceneView.RepaintAll();
            }
            foreach (var tool in _tools) tool.Focus();
        }

        private void Update()
        {
            foreach (var tool in _tools) tool.Update();
        }

        private void OnSceneGui(SceneView view)
        {
            if (_active == this) Open.OnSceneGui(view);
        }

        public override void SaveChanges()
        {
            foreach (var tool in _tools)
                if (tool.Dirty && !tool.Save()) return;
            base.SaveChanges();
            Sync();
        }

        private void Revert()
        {
            if (EditorUtility.DisplayDialog(WindowName, $"Drop the unsaved changes in {Open.Title}?", "Drop them", "Keep them")) Open.Reload();
        }

        private void Sync()
        {
            hasUnsavedChanges = Array.Exists(_tools, tool => tool.Dirty);
            if (_state == null) return;
            var dirty = Open.Dirty;
            _state.text = dirty ? "Unsaved changes" : "Saved";
            LocalTerrainUI.Show(_dot, dirty);
            _save.SetEnabled(hasUnsavedChanges);
            _revert.SetEnabled(dirty);
        }
    }
}
