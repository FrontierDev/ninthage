using Game.Shared.Data;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.Windows
{
    /// <summary>Editor window for viewing and managing resource definitions.</summary>
    public class ResourceEditorWindow : DataDefinitionEditorWindow<ResourceDefinition, ResourceDefinitionLibrary>
    {
        protected override string DefinitionTypeName => "Resource";
        protected override string AssetDirectoryPath => "Assets/Data/ResourceDefinitions";
        protected override string AssetPrefix => "Resource";

        [MenuItem("Data/Resource Definitions")]
        public static void OpenWindow()
        {
            var window = GetWindow<ResourceEditorWindow>("Resource Definitions");
            window.minSize = new Vector2(600, 400);
            window.Show();
        }

        protected override ResourceDefinitionLibrary GetLibraryInstance()
        {
            return GetAuthoringLibraryAsset<ResourceDefinitionLibrary>();
        }
    }
}
