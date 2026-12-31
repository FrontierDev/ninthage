using UnityEditor;

namespace Game.Editor.WorldEditorV2.UI
{
    /// <summary>Gameplay data laid onto the exported tiles: zones and sub-zones (with what grows in their wilderness), and points of interest.</summary>
    internal sealed class GameplayEditorWindow : LocalTerrainEditorWindow
    {
        private const string TITLE = "Gameplay Editor";

        protected override string WindowName => TITLE;

        [MenuItem("Tools/Gameplay Editor")]
        private static void OpenWindow() => GetWindow<GameplayEditorWindow>(TITLE);

        protected override LocalTerrainTool[] CreateTools() => new LocalTerrainTool[] { new ZoneTool(), new PoiTool() };
    }
}
