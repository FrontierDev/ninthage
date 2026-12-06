using Game.Shared.Data;
using Game.Shared.Runtime.Actors;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.Windows
{
    /// <summary>
    /// Editor window for viewing and managing actor stat definitions.
    /// </summary>
    public class ActorStatEditorWindow : DataDefinitionEditorWindow<ActorStatDefinition, ActorStatDefinitionLibrary>
    {
        protected override string DefinitionTypeName => "Actor Stat";
        protected override string AssetDirectoryPath => "Assets/Data/ActorStatDefinitions";
        protected override string AssetPrefix => "ActorStat";

        [MenuItem("Data/Actor Stat Definitions")]
        public static void OpenWindow()
        {
            var window = GetWindow<ActorStatEditorWindow>("Actor Stat Definitions");
            window.minSize = new Vector2(600, 400);
            window.Show();
        }

        protected override ActorStatDefinitionLibrary GetLibraryInstance()
        {
            return GetAuthoringLibraryAsset<ActorStatDefinitionLibrary>();
        }

        protected override bool DrawCustomDefinitionField(string renderer, SerializedProperty property, GUIContent label)
        {
            if (renderer != "ActorStatMultiplier")
                return base.DrawCustomDefinitionField(renderer, property, label);

            SerializedProperty modeProperty = property.serializedObject.FindProperty("_baseValueMode");
            if (modeProperty == null || modeProperty.enumValueIndex < 0 || modeProperty.enumValueIndex >= modeProperty.enumNames.Length)
            {
                EditorGUILayout.HelpBox("ActorStatDefinition._baseValueMode: serialized property is missing or has an invalid enum value.", MessageType.Error);
                return true;
            }

            bool isRating = modeProperty.enumNames[modeProperty.enumValueIndex] == nameof(ActorStatBaseValueMode.Rating);
            GUIContent resolvedLabel = isRating ? new GUIContent("Rating Per Percent", label.tooltip) : label;
            EditorGUILayout.PropertyField(property, resolvedLabel, includeChildren: true);

            if (isRating && GUILayout.Button("Preview Scaling"))
                RatingScalingPreviewWindow.Show(property.floatValue);

            return true;
        }

        protected override bool SupportsTags => true;

        protected override IReadOnlyList<string> GetTags(ActorStatDefinition definition)
        {
            return definition.Tags;
        }

        protected override bool MatchesSearchFilter(ActorStatDefinition definition, string lowerFilter)
        {
            if ((!string.IsNullOrEmpty(definition.Description) && definition.Description.ToLower().Contains(lowerFilter)) ||
                   definition.Category.ToString().ToLower().Contains(lowerFilter))
                return true;

            if (definition.Tags != null)
            {
                foreach (var tag in definition.Tags)
                {
                    if (!string.IsNullOrEmpty(tag) && tag.ToLower().Contains(lowerFilter))
                        return true;
                }
            }

            return false;
        }
    }
}
