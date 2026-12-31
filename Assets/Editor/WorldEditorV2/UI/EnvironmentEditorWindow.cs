using UnityEditor;

namespace Game.Editor.WorldEditorV2.UI
{
    /// <summary>The natural things laid onto the exported tiles: water, and the wilderness painted on them, where the trees, bushes, boulders and logs of each sub-zone grow.</summary>
    internal sealed class EnvironmentEditorWindow : LocalTerrainEditorWindow
    {
        private const string TITLE = "Environment Editor";

        protected override string WindowName => TITLE;

        [MenuItem("Tools/Environment Editor")]
        private static void OpenWindow() => GetWindow<EnvironmentEditorWindow>(TITLE);

        protected override LocalTerrainTool[] CreateTools() => new LocalTerrainTool[] { new WaterTool(), new PlantTool() };
    }
}
