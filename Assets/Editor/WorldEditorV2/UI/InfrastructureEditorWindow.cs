using UnityEditor;

namespace Game.Editor.WorldEditorV2.UI
{
    /// <summary>What people built on the exported tiles: roads now; town layouts later.</summary>
    internal sealed class InfrastructureEditorWindow : LocalTerrainEditorWindow
    {
        private const string TITLE = "Infrastructure Editor";

        protected override string WindowName => TITLE;

        [MenuItem("Tools/Infrastructure Editor")]
        private static void OpenWindow() => GetWindow<InfrastructureEditorWindow>(TITLE);

        protected override LocalTerrainTool[] CreateTools() => new LocalTerrainTool[] { new RoadTool() };
    }
}
