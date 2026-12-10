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

        protected override bool SupportsTags => true;

        protected override IReadOnlyList<string> GetTags(ActorStatDefinition definition)
        {
            return definition.Tags;
        }

        protected override bool MatchesSearchFilter(ActorStatDefinition definition, string lowerFilter)
        {
            if (!string.IsNullOrEmpty(definition.Description) && definition.Description.ToLower().Contains(lowerFilter))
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
