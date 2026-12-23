using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>Creates or updates one terrain material per texture set in the selected folders, matching maps by file name.</summary>
    internal static class TerrainMaterialBulkCreator
    {
        private enum MapKind { Albedo, NormalGL, NormalDX, Smoothness, Roughness, Occlusion, Height }

        private static readonly (string Suffix, MapKind Kind)[] SUFFIXES = BuildSuffixes();
        private static readonly Regex RESOLUTION = new(@"[_-]\d+[kK](?:[_-][A-Za-z0-9]+)?$", RegexOptions.Compiled);

        private sealed class TextureSet
        {
            internal string Folder, Name;
            internal readonly Dictionary<MapKind, string> Maps = new();   // first path in ordinal order; one normal map per set
            internal readonly List<string> Duplicates = new();
        }

        private static (string, MapKind)[] BuildSuffixes()
        {
            var table = new (string[] Names, MapKind Kind)[]
            {
                (new[] { "Base_Color", "BaseColor", "Albedo", "Diffuse", "Diff", "Color", "Col" }, MapKind.Albedo),
                (new[] { "Normal", "NormalGL", "Nor_GL", "Normal_GL", "Nrm", "Nor" }, MapKind.NormalGL),
                (new[] { "NormalDX", "Nor_DX", "Normal_DX" }, MapKind.NormalDX),
                (new[] { "Smoothness", "Gloss", "Glossiness" }, MapKind.Smoothness),
                (new[] { "Roughness", "Rough" }, MapKind.Roughness),
                (new[] { "AO", "AmbientOcclusion", "Occlusion" }, MapKind.Occlusion),
                (new[] { "Height", "Displacement", "Disp" }, MapKind.Height),
            };
            return table.SelectMany(row => row.Names.Select(name => (name, row.Kind)))
                .OrderByDescending(entry => entry.name.Length).ToArray();
        }

        [MenuItem("Assets/NinthAge/Create Terrain Materials From Textures", true)]
        private static bool Validate()
            => Selection.assetGUIDs.Any(guid =>
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                return AssetDatabase.IsValidFolder(path) || AssetDatabase.GetMainAssetTypeAtPath(path) == typeof(Texture2D);
            });

        [MenuItem("Assets/NinthAge/Create Terrain Materials From Textures")]
        private static void Create()
        {
            var sets = Group(CollectTexturePaths());
            var created = 0;
            var updated = 0;
            var cancelled = false;
            var skipped = new List<string>();
            var duplicates = new List<string>();
            var log = new List<string>();
            AssetDatabase.StartAssetEditing();
            try
            {
                for (var i = 0; i < sets.Count; i++)
                {
                    var set = sets[i];
                    if (EditorUtility.DisplayCancelableProgressBar("Terrain materials", set.Name, (float)i / sets.Count))
                    {
                        cancelled = true;
                        break;
                    }
                    duplicates.AddRange(set.Duplicates);
                    if (!set.Maps.ContainsKey(MapKind.Albedo))
                    {
                        skipped.Add(set.Name + " (no albedo)");
                        continue;
                    }
                    var path = set.Folder + "/TerrainMaterial_" + set.Name + ".asset";
                    var existing = AssetDatabase.LoadAssetAtPath<TerrainMaterial>(path);
                    var material = existing != null ? existing : ScriptableObject.CreateInstance<TerrainMaterial>();
                    Assign(material, set);
                    if (existing != null)
                    {
                        EditorUtility.SetDirty(material);
                        updated++;
                        log.Add("Updated " + path);
                    }
                    else
                    {
                        AssetDatabase.CreateAsset(material, path);
                        created++;
                        log.Add("Created " + path);
                    }
                    FixImportSettings(set);
                }
            }
            finally
            {
                AssetDatabase.StopAssetEditing();
                EditorUtility.ClearProgressBar();
            }
            AssetDatabase.SaveAssets();

            var summary = new StringBuilder($"Created {created}, updated {updated} terrain materials.");
            if (skipped.Count > 0) summary.Append(" Skipped: ").Append(string.Join(", ", skipped)).Append('.');
            if (duplicates.Count > 0) summary.Append(" Duplicates ignored: ").Append(string.Join(", ", duplicates)).Append('.');
            if (cancelled) summary.Append(" Cancelled.");
            foreach (var line in log) Debug.Log(line);
            Debug.Log(summary.ToString());
            EditorUtility.DisplayDialog("Terrain materials", summary.ToString(), "OK");
        }

        private static List<string> CollectTexturePaths()
        {
            var paths = new SortedSet<string>(StringComparer.Ordinal);
            var folders = new List<string>();
            foreach (var guid in Selection.assetGUIDs)
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (AssetDatabase.IsValidFolder(path)) folders.Add(path);
                else if (AssetDatabase.GetMainAssetTypeAtPath(path) == typeof(Texture2D)) paths.Add(path);
            }
            if (folders.Count > 0)
                foreach (var guid in AssetDatabase.FindAssets("t:Texture2D", folders.ToArray()))
                    paths.Add(AssetDatabase.GUIDToAssetPath(guid));
            return paths.ToList();
        }

        // Groups matched textures by (folder, set name); unmatched textures are ignored.
        private static List<TextureSet> Group(List<string> paths)
        {
            var sets = new Dictionary<(string, string), TextureSet>();
            var order = new List<TextureSet>();
            foreach (var path in paths)
            {
                if (!Match(path, out var setName, out var kind)) continue;
                var folder = System.IO.Path.GetDirectoryName(path).Replace('\\', '/');
                var key = (folder, setName.ToLowerInvariant());
                if (!sets.TryGetValue(key, out var set))
                {
                    set = new TextureSet { Folder = folder, Name = setName };
                    sets.Add(key, set);
                    order.Add(set);
                }
                var isNormal = kind == MapKind.NormalGL || kind == MapKind.NormalDX;
                if (isNormal ? set.Maps.ContainsKey(MapKind.NormalGL) || set.Maps.ContainsKey(MapKind.NormalDX) : set.Maps.ContainsKey(kind))
                {
                    set.Duplicates.Add(path);
                    continue;
                }
                set.Maps[kind] = path;
            }
            return order;
        }

        private static bool Match(string path, out string setName, out MapKind kind)
        {
            setName = null;
            kind = default;
            var name = RESOLUTION.Replace(System.IO.Path.GetFileNameWithoutExtension(path), "");
            foreach (var (suffix, suffixKind) in SUFFIXES)
            {
                if (name.Length <= suffix.Length + 1 || !name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) continue;
                var separator = name[name.Length - suffix.Length - 1];
                if (separator != '_' && separator != '-') continue;
                setName = RESOLUTION.Replace(name.Substring(0, name.Length - suffix.Length), "").TrimEnd('_', '-');
                if (setName.Length == 0) continue;
                kind = suffixKind;
                return true;
            }
            return false;
        }

        private static void Assign(TerrainMaterial material, TextureSet set)
        {
            Texture2D Load(MapKind kind) => set.Maps.TryGetValue(kind, out var path) ? AssetDatabase.LoadAssetAtPath<Texture2D>(path) : null;

            var directX = set.Maps.ContainsKey(MapKind.NormalDX);
            var normal = Load(directX ? MapKind.NormalDX : MapKind.NormalGL);
            var smoothness = Load(MapKind.Smoothness);
            material.EditorAssignMaps(Load(MapKind.Albedo), normal,
                directX ? TerrainMaterial.NormalConvention.DirectX : TerrainMaterial.NormalConvention.OpenGL,
                smoothness != null ? smoothness : Load(MapKind.Roughness),
                smoothness != null ? TerrainMaterial.SurfaceMapKind.Smoothness : TerrainMaterial.SurfaceMapKind.Roughness,
                Load(MapKind.Occlusion), Load(MapKind.Height));
        }

        // Applies only the settings that differ, and reimports only changed importers.
        private static void FixImportSettings(TextureSet set)
        {
            var directX = set.Maps.ContainsKey(MapKind.NormalDX);
            Fix(set, MapKind.Albedo, importer =>
            {
                if (importer.sRGBTexture) return false;
                importer.sRGBTexture = true;
                return true;
            });
            Fix(set, directX ? MapKind.NormalDX : MapKind.NormalGL, importer =>
            {
                if (importer.textureType == TextureImporterType.NormalMap) return false;
                importer.textureType = TextureImporterType.NormalMap;
                return true;
            });
            var smoothness = set.Maps.ContainsKey(MapKind.Smoothness);
            foreach (var kind in new[] { smoothness ? MapKind.Smoothness : MapKind.Roughness, MapKind.Occlusion, MapKind.Height })
                Fix(set, kind, importer =>
                {
                    var changed = false;
                    if (importer.textureType != TextureImporterType.Default) { importer.textureType = TextureImporterType.Default; changed = true; }
                    if (importer.sRGBTexture) { importer.sRGBTexture = false; changed = true; }
                    return changed;
                });
        }

        private static void Fix(TextureSet set, MapKind kind, Func<TextureImporter, bool> apply)
        {
            if (!set.Maps.TryGetValue(kind, out var path)) return;
            if (AssetImporter.GetAtPath(path) is TextureImporter importer && apply(importer)) importer.SaveAndReimport();
        }
    }
}
