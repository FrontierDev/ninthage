using Game.Shared.Data;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.Windows
{
    public class DamageSchoolEditorWindow : DataDefinitionEditorWindow<DamageSchoolDefinition, DamageSchoolDefinitionLibrary>
    {
        protected override string DefinitionTypeName => "Damage School";
        protected override string AssetDirectoryPath => "Assets/Data/DamageSchoolDefinitions";
        protected override string AssetPrefix => "DamageSchool";

        [MenuItem("Data/Damage School Definitions")]
        public static void OpenWindow()
        {
            var window = GetWindow<DamageSchoolEditorWindow>("Damage School Definitions");
            window.minSize = new Vector2(600, 400);
            window.Show();
        }

        protected override DamageSchoolDefinitionLibrary GetLibraryInstance()
        {
            return GetAuthoringLibraryAsset<DamageSchoolDefinitionLibrary>();
        }

        protected override void DrawAfterDefinitionTab(string tab, SerializedObject serializedObject)
        {
            if (tab != "Mitigation")
                return;

            EditorGUILayout.Space();
            if (GUILayout.Button("Preview Scaling"))
                RatingScalingPreviewWindow.Show(serializedObject.FindProperty("_ratingPerPercent").floatValue);
        }
    }
}
