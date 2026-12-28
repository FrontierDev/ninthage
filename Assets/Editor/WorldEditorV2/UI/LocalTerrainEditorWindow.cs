using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.Editor.WorldEditorV2.UI
{
    /// <summary>
    /// Edits what lies on the exported tiles, in the Scene view: one tab for each LocalTerrainTool. The window itself has the
    /// tabs, and Save and Revert for the tab that is open.
    /// </summary>
    internal sealed class LocalTerrainEditorWindow : EditorWindow
    {
        private const string TITLE = "Local Terrain Editor";

        [SerializeField] private int _open;   // index of the tab that is open
        private LocalTerrainTool[] _tools;
        private readonly List<Button> _tabs = new();
        private readonly List<VisualElement> _panels = new();
        private VisualElement _dot;
        private Label _state;
        private Button _save, _revert;

        private LocalTerrainTool Open => _tools[_open];

        [MenuItem("Tools/Local Terrain Editor")]
        private static void OpenWindow() => GetWindow<LocalTerrainEditorWindow>(TITLE);

        private void OnEnable()
        {
            minSize = new Vector2(340f, 360f);
            saveChangesMessage = "The Local Terrain Editor has unsaved changes. Save them?";
            _tools = new LocalTerrainTool[]
            {
                new WaterTool(),
                new RoadTool(),
                new TerrainFeatureTool()
            };
            _open = Mathf.Clamp(_open, 0, _tools.Length - 1);
            foreach (var tool in _tools)
            {
                tool.Enable();
                tool.StateChanged += Sync;
            }
            SceneView.duringSceneGui += OnSceneGui;
        }

        private void OnDisable()
        {
            SceneView.duringSceneGui -= OnSceneGui;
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
            foreach (var tool in _tools) tool.Focus();
        }

        private void Update()
        {
            foreach (var tool in _tools) tool.Update();
        }

        private void OnSceneGui(SceneView view) => Open.OnSceneGui(view);

        public override void SaveChanges()
        {
            foreach (var tool in _tools)
                if (tool.Dirty && !tool.Save()) return;
            base.SaveChanges();
            Sync();
        }

        private void Revert()
        {
            if (EditorUtility.DisplayDialog(TITLE, $"Drop the unsaved changes in {Open.Title}?", "Drop them", "Keep them")) Open.Reload();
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
