using Game.Shared.Data;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.Windows
{
    /// <summary>
    /// Editor window for viewing and managing race definitions.
    /// </summary>
    public class RaceEditorWindow : DataDefinitionEditorWindow<RaceDefinition, RaceDefinitionLibrary>
    {
        // Pending explorer window opens deferred to next frame
        private System.Action pendingExplorerOpen;

        protected override string DefinitionTypeName => "Race";
        protected override string AssetDirectoryPath => "Assets/Data/RaceDefinitions";
        protected override string AssetPrefix => "Race";

        [MenuItem("Data/Race Definitions")]
        public static void OpenWindow()
        {
            var window = GetWindow<RaceEditorWindow>("Race Definitions");
            window.minSize = new Vector2(600, 400);
            window.Show();
        }

        protected override RaceDefinitionLibrary GetLibraryInstance()
        {
            return GetAuthoringLibraryAsset<RaceDefinitionLibrary>();
        }

        protected override bool DrawCustomDefinitionField(string renderer, SerializedProperty property, GUIContent label)
        {
            if (renderer != "RaceBaseStats")
                return base.DrawCustomDefinitionField(renderer, property, label);

            DrawBaseStats(property);
            return true;
        }

        protected override void DrawAfterDefinitionPanel()
        {
            if (pendingExplorerOpen == null)
                return;

            System.Action action = pendingExplorerOpen;
            pendingExplorerOpen = null;
            action.Invoke();
        }

        protected override void OnDefinitionDetailSelectionChanged()
        {
            pendingExplorerOpen = null;
        }

        private void DrawBaseStats(SerializedProperty arrayProp)
        {
            RaceDefinition target = Selected;
            string propertyPath = arrayProp.propertyPath;
            DrawStatArrayHeader("Base Stats", arrayProp, () => OpenStatExplorer(target, propertyPath));

            if (arrayProp.arraySize == 0)
            {
                DrawInlineArrayEmpty();
                return;
            }

            EditorGUI.indentLevel++;
            var bgRect = EditorGUILayout.BeginVertical();
            EditorGUI.DrawRect(bgRect, new Color(0f, 0f, 0f, 0.08f));

            for (int i = 0; i < arrayProp.arraySize; i++)
            {
                var element = arrayProp.GetArrayElementAtIndex(i);
                var defProp = element.FindPropertyRelative("definition");
                var valueProp = element.FindPropertyRelative("baseValue");
                var currentDef = defProp.objectReferenceValue as ActorStatDefinition;

                EditorGUILayout.BeginHorizontal();

                string displayText = currentDef != null ? currentDef.DefinitionID : "None";
                EditorGUILayout.LabelField(displayText, EditorStyles.textField, GUILayout.ExpandWidth(true));
                EditorGUILayout.PropertyField(valueProp, GUIContent.none, GUILayout.Width(80));

                bool shouldDelete = DrawInlineRemoveButton();

                EditorGUILayout.EndHorizontal();

                if (shouldDelete)
                {
                    arrayProp.DeleteArrayElementAtIndex(i);
                    break;
                }

                if (i < arrayProp.arraySize - 1)
                    DrawInlineSeparator();
            }

            EditorGUILayout.EndVertical();
            EditorGUI.indentLevel--;
        }

        private void OpenStatExplorer(RaceDefinition target, string propertyPath)
        {
            var library = GetAuthoringLibraryAsset<ActorStatDefinitionLibrary>();
            if (library == null)
            {
                EditorUtility.DisplayDialog("Error", "Could not load ActorStatDefinitionLibrary", "OK");
                return;
            }

            DefinitionExplorerWindow.Open(library, selectedStat => AddBaseStat(target, propertyPath, selectedStat));
        }

        private void AddBaseStat(RaceDefinition target, string propertyPath, ActorStatDefinition selectedStat)
        {
            if (target == null)
            {
                EditorUtility.DisplayDialog("Race No Longer Available", "The race selected when the stat picker opened no longer exists.", "OK");
                return;
            }

            if (selectedStat == null)
            {
                EditorUtility.DisplayDialog("Stat No Longer Available", "The selected actor stat no longer exists.", "OK");
                return;
            }

            var serializedTarget = new SerializedObject(target);
            serializedTarget.Update();
            SerializedProperty arrayProp = serializedTarget.FindProperty(propertyPath);
            if (arrayProp == null || !arrayProp.isArray)
            {
                EditorUtility.DisplayDialog("Unable to Add Stat", $"The base stat list '{propertyPath}' is no longer available on race '{target.DefinitionID}'.", "OK");
                return;
            }

            for (int i = 0; i < arrayProp.arraySize; i++)
            {
                SerializedProperty definitionProperty = arrayProp.GetArrayElementAtIndex(i).FindPropertyRelative("definition");
                if (definitionProperty != null && definitionProperty.objectReferenceValue == selectedStat)
                {
                    EditorUtility.DisplayDialog("Already Added", $"Stat '{selectedStat.DefinitionID}' is already in this list.", "OK");
                    return;
                }
            }

            int newIndex = arrayProp.arraySize;
            arrayProp.arraySize++;
            SerializedProperty newEntry = arrayProp.GetArrayElementAtIndex(newIndex);
            SerializedProperty definition = newEntry.FindPropertyRelative("definition");
            SerializedProperty baseValue = newEntry.FindPropertyRelative("baseValue");
            if (definition == null || baseValue == null)
            {
                EditorUtility.DisplayDialog("Unable to Add Stat", "The base stat entry does not expose the expected definition and base value fields.", "OK");
                return;
            }

            definition.objectReferenceValue = selectedStat;
            baseValue.floatValue = 0f;
            if (serializedTarget.ApplyModifiedProperties())
                EditorUtility.SetDirty(target);
        }

        // --- Inline array helpers ---



        private void DrawStatArrayHeader(string label, SerializedProperty arrayProp, System.Action onAddClicked = null)
        {
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField($"{label} ({arrayProp.arraySize})", EditorStyles.boldLabel);

            if (GUILayout.Button(EditorGUIUtility.IconContent("d_Toolbar Plus"), GUIStyle.none, GUILayout.Width(18), GUILayout.Height(18)))
            {
                pendingExplorerOpen = onAddClicked;
            }
            EditorGUILayout.EndHorizontal();
        }

        private void DrawInlineArrayEmpty()
        {
            EditorGUI.indentLevel++;
            EditorGUILayout.LabelField("Empty", EditorStyles.centeredGreyMiniLabel);
            EditorGUI.indentLevel--;
        }

        private bool DrawInlineRemoveButton()
        {
            return GUILayout.Button(EditorGUIUtility.IconContent("d_Toolbar Minus"), GUIStyle.none, GUILayout.Width(18), GUILayout.Height(18));
        }

        private void DrawInlineSeparator()
        {
            var rect = EditorGUILayout.GetControlRect(false, 1);
            EditorGUI.DrawRect(rect, new Color(0.5f, 0.5f, 0.5f, 0.3f));
        }

        protected override bool MatchesSearchFilter(RaceDefinition definition, string lowerFilter)
        {
            return (!string.IsNullOrEmpty(definition.Description) && definition.Description.ToLower().Contains(lowerFilter)) ||
                   (definition.Icon != null && definition.Icon.name.ToLower().Contains(lowerFilter));
        }
    }
}
