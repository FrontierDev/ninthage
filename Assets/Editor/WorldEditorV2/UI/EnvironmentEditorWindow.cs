using UnityEditor;

namespace Game.Editor.WorldEditorV2.UI
{
    /// <summary>The natural things laid onto the exported tiles: water now; trees and other plants later.</summary>
    internal sealed class EnvironmentEditorWindow : LocalTerrainEditorWindow
    {
        private const string TITLE = "Environment Editor";

        protected override string WindowName => TITLE;

        [MenuItem("Tools/Environment Editor")]
        private static void OpenWindow() => GetWindow<EnvironmentEditorWindow>(TITLE);

        protected override LocalTerrainTool[] CreateTools() => new LocalTerrainTool[] { new WaterTool() };
    }
}
