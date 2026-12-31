using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEngine;

namespace Game.Editor.Build
{
    /// <summary>
    /// Puts every asset that two or more Addressables bundles depend on, and that no group holds yet, into the "Shared Assets"
    /// group, packed into one bundle. Without it each bundle takes its own copy: on 31 Dec 2026 every chunk scene bundle
    /// carried about 100 MB of shared terrain textures and shaders, and chunk scenes and the Actors group copied about 110 MB
    /// of character textures between them. This does what Addressables' "Check Duplicate Bundle Dependencies" fix does, but
    /// reads the asset database's dependency records instead of running a dry-run build, so it takes seconds. Safe to run
    /// again after adding chunks or assets: it only adds what is missing and never moves an asset out of another group.
    /// </summary>
    internal static class SharedAssetsGroup
    {
        internal const string SHARED_GROUP = "Shared Assets";
        internal const string TEMPLATE_GROUP = "World_Scenes";   // the new group copies this group's schemas
        private const int MIN_BUNDLES = 2;
        private const int DIALOG_LINES = 25;

        [MenuItem("Tools/Addressables/Gather Shared Assets")]
        private static void GatherMenu()
        {
            var settings = AddressableAssetSettingsDefaultObject.Settings;
            if (settings == null)
            {
                EditorUtility.DisplayDialog(SHARED_GROUP, "The Addressables settings are not set up.", "OK");
                return;
            }

            var shared = FindShared(settings, out var cancelled);
            if (cancelled) return;
            if (shared.Count == 0)
            {
                EditorUtility.DisplayDialog(SHARED_GROUP, "Nothing to add: no asset outside a group is used by two or more bundles.", "OK");
                return;
            }
            var listing = string.Join("\n", shared.Take(DIALOG_LINES).Select(pair => $"{pair.Value} bundles  {pair.Key}"));
            if (shared.Count > DIALOG_LINES) listing += $"\n... and {shared.Count - DIALOG_LINES} more (all listed in the Console).";
            if (!EditorUtility.DisplayDialog(SHARED_GROUP, $"Add {shared.Count} shared asset(s) to '{SHARED_GROUP}'?\n\n{listing}", "Add", "Cancel"))
                return;

            var group = settings.FindGroup(SHARED_GROUP);
            if (group == null)
            {
                var template = settings.FindGroup(TEMPLATE_GROUP) ?? settings.DefaultGroup;
                group = settings.CreateGroup(SHARED_GROUP, false, false, false, template.Schemas);
                group.GetSchema<BundledAssetGroupSchema>().BundleMode = BundledAssetGroupSchema.BundlePackingMode.PackTogether;
            }
            foreach (var pair in shared)
                settings.CreateOrMoveEntry(AssetDatabase.AssetPathToGUID(pair.Key), group, false, false);
            settings.SetDirty(AddressableAssetSettings.ModificationEvent.BatchModification, null, true, true);
            AssetDatabase.SaveAssets();
            Debug.Log($"{SHARED_GROUP}: added {shared.Count} asset(s):\n" + string.Join("\n", shared.Select(pair => $"{pair.Value} bundles  {pair.Key}")));
        }

        // Asset path -> number of bundles that depend on it, for assets in no group that MIN_BUNDLES or more bundles use,
        // most-shared first. A Pack Separately group makes one bundle per entry; any other packing makes one per group (by
        // label for Pack Together By Label). Folder entries are skipped and named in the Console.
        private static List<KeyValuePair<string, int>> FindShared(AddressableAssetSettings settings, out bool cancelled)
        {
            cancelled = false;
            var entries = new List<(AddressableAssetEntry Entry, string Bundle)>();
            foreach (var group in settings.groups)
            {
                if (group == null) continue;
                var schema = group.GetSchema<BundledAssetGroupSchema>();
                if (schema == null) continue;   // not built into bundles (for example Built In Data)
                foreach (var entry in group.entries)
                {
                    var bundle = schema.BundleMode switch
                    {
                        BundledAssetGroupSchema.BundlePackingMode.PackSeparately => $"{group.Name}/{entry.guid}",
                        BundledAssetGroupSchema.BundlePackingMode.PackTogetherByLabel => $"{group.Name}/{string.Join(",", entry.labels.OrderBy(label => label, StringComparer.Ordinal))}",
                        _ => group.Name
                    };
                    entries.Add((entry, bundle));
                }
            }

            var bundlesOf = new Dictionary<string, HashSet<string>>();
            try
            {
                for (var i = 0; i < entries.Count; i++)
                {
                    var (entry, bundle) = entries[i];
                    var root = entry.AssetPath;
                    if (EditorUtility.DisplayCancelableProgressBar(SHARED_GROUP, root, (float)i / entries.Count))
                    {
                        cancelled = true;
                        return new List<KeyValuePair<string, int>>();
                    }
                    if (AssetDatabase.IsValidFolder(root))
                    {
                        Debug.LogWarning($"{SHARED_GROUP}: skipped folder entry {root}; its assets' dependencies are not counted.");
                        continue;
                    }
                    foreach (var path in AssetDatabase.GetDependencies(root, true))
                    {
                        if (path == root) continue;
                        if (!bundlesOf.TryGetValue(path, out var bundles)) bundlesOf[path] = bundles = new HashSet<string>();
                        bundles.Add(bundle);
                    }
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            var shared = new List<KeyValuePair<string, int>>();
            foreach (var pair in bundlesOf)
            {
                if (pair.Value.Count < MIN_BUNDLES || !Bundleable(pair.Key)) continue;
                if (settings.FindAssetEntry(AssetDatabase.AssetPathToGUID(pair.Key)) != null) continue;
                shared.Add(new KeyValuePair<string, int>(pair.Key, pair.Value.Count));
            }
            shared.Sort((a, b) => b.Value != a.Value ? b.Value.CompareTo(a.Value) : string.CompareOrdinal(a.Key, b.Key));
            return shared;
        }

        // Scripts, scenes, shader includes, editor-only assets and folders never go in a bundle as their own asset.
        private static bool Bundleable(string path)
        {
            if (path.Contains("/Editor/") || path.EndsWith(".hlsl", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".cginc", StringComparison.OrdinalIgnoreCase)) return false;
            var type = AssetDatabase.GetMainAssetTypeAtPath(path);
            return type != null && type != typeof(MonoScript) && type != typeof(SceneAsset) && type != typeof(DefaultAsset);
        }
    }
}
