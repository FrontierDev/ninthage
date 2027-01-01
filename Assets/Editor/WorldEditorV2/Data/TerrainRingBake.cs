using System;
using System.Collections.Generic;
using System.IO;
using Game.Client.Rendering;
using Game.Shared.Components;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// Makes the visual copies TerrainRing shows round the camera: for every exported chunk, a prefab of its scene's Terrain
    /// object (the Terrain, its paint, cliff meshes, water, roads and river boulders) with the colliders, talus, grass and
    /// every other component taken off. A copy is remade only when its scene changed. Copies go in the World_Ring group,
    /// one bundle each; what a copy shares with its own scene (the TerrainData and its maps and meshes, water and road
    /// meshes) goes in World_ChunkData, one bundle per asset, so the scene and the copy load the same bundle and nothing is
    /// stored twice. A chunk's copy is remade by itself whenever its scene is saved (export, Apply, roads, water, hand edits),
    /// so the copies never fall behind; the menu (Window > Terrain Far > Bake Visual Terrain) catches anything saved while
    /// this was off, such as scenes changed outside Unity.
    /// </summary>
    [InitializeOnLoad]
    internal static class TerrainRingBake
    {
        internal const string FOLDER = "Assets/Generated/TerrainRing";
        internal const string INDEX_PATH = FOLDER + "/TerrainRing.index.bytes";
        internal const string GROUP = "World_Ring";
        internal const string DATA_GROUP = "World_ChunkData";
        private const string KEYS_PATH = "Library/TerrainRing/keys.json";
        private const string INDEX_LABEL = "TerrainRingIndex";
        private const int VERSION = 1;

        // The components a copy keeps; every other one is taken off.
        private static readonly Type[] KEPT =
        {
            typeof(Transform), typeof(Terrain), typeof(TerrainTileComponent), typeof(TerrainTilePaint),
            typeof(MeshFilter), typeof(MeshRenderer), typeof(LODGroup)
        };

        [Serializable]
        private sealed class Entry
        {
            public int x;
            public int y;
            public string key;
        }

        [Serializable]
        private sealed class Keys
        {
            public List<Entry> entries = new List<Entry>();
        }

        private static readonly HashSet<(int, int)> SAVED = new HashSet<(int, int)>();   // chunks saved since the last catch-up
        private static bool _baking;

        static TerrainRingBake() => EditorSceneManager.sceneSaved += OnSceneSaved;

        // A saved chunk scene queues its chunk; one catch-up runs once Unity is idle, so an export of many tiles remakes
        // their copies together afterwards.
        private static void OnSceneSaved(Scene scene)
        {
            if (_baking || Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode) return;
            if (!TryChunk(scene.path, out var chunk)) return;
            if (SAVED.Count == 0) EditorApplication.delayCall += CatchUp;
            SAVED.Add(chunk);
        }

        private static void CatchUp()
        {
            if (SAVED.Count == 0) return;
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                SAVED.Clear();
                return;
            }
            var only = new HashSet<(int, int)>(SAVED);
            SAVED.Clear();
            Debug.Log(Bake(false, only));
        }

        // The chunk a World_X_Y scene under the export folder holds.
        private static bool TryChunk(string path, out (int, int) chunk)
        {
            chunk = default;
            if (string.IsNullOrEmpty(path) || Path.GetDirectoryName(path)?.Replace('\\', '/') != TerrainChunkExport.SCENE_FOLDER) return false;
            var parts = Path.GetFileNameWithoutExtension(path).Split('_');
            if (parts.Length != 3 || parts[0] != "World" || !int.TryParse(parts[1], out var x) || !int.TryParse(parts[2], out var y)) return false;
            chunk = (x, y);
            return true;
        }

        [MenuItem("Window/Terrain Far/Bake Visual Terrain")]
        private static void BakeMenu() => Debug.Log(Bake(false));

        [MenuItem("Window/Terrain Far/Rebake All Visual Terrain")]
        private static void RebakeMenu() => Debug.Log(Bake(true));

        internal static string PrefabPath(int x, int y) => $"{FOLDER}/TerrainRing_{x}_{y}.prefab";

        // Remakes the copies whose scenes changed (every copy with force). With only, remakes just those chunks' copies and
        // leaves any other out-of-date copy, with its old key, for the next full bake.
        internal static string Bake(bool force, HashSet<(int, int)> only = null)
        {
            var chunks = new List<(int, int)>(TerrainChunkExport.ReadExportedHashes().Keys);
            if (chunks.Count == 0) return "Visual terrain: the export holds no tiles.";
            chunks.Sort();
            Directory.CreateDirectory(FOLDER);
            Directory.CreateDirectory(Path.GetDirectoryName(KEYS_PATH));

            var recorded = new Dictionary<(int, int), string>();
            if (File.Exists(KEYS_PATH))
                foreach (var entry in JsonUtility.FromJson<Keys>(File.ReadAllText(KEYS_PATH)).entries) recorded[(entry.x, entry.y)] = entry.key;

            _baking = true;
            var made = new List<(int, int)>();
            var keys = new Keys();
            int written = 0, missing = 0, done = 0;
            var cancelled = false;
            try
            {
                foreach (var (x, y) in chunks)
                {
                    if (EditorUtility.DisplayCancelableProgressBar("Visual terrain", $"Chunk {x}, {y}  ({done + 1} of {chunks.Count})", (float)done / chunks.Count))
                    {
                        cancelled = true;
                        break;
                    }
                    done++;
                    var scenePath = TerrainChunkExport.ScenePath(x, y);
                    if (!File.Exists(scenePath)) continue;
                    var key = AssetDatabase.GetAssetDependencyHash(scenePath).ToString() + VERSION;
                    var prefabPath = PrefabPath(x, y);
                    var hasOld = recorded.TryGetValue((x, y), out var old);
                    var changed = force || !File.Exists(prefabPath) || !hasOld || old != key;
                    if (changed && only != null && !only.Contains((x, y)))
                    {
                        if (File.Exists(prefabPath))
                        {
                            made.Add((x, y));
                            keys.entries.Add(new Entry { x = x, y = y, key = hasOld ? old : "" });
                        }
                        continue;
                    }
                    if (changed)
                    {
                        if (!Make(scenePath, prefabPath, x, y))
                        {
                            missing++;
                            continue;
                        }
                        written++;
                    }
                    made.Add((x, y));
                    keys.entries.Add(new Entry { x = x, y = y, key = key });
                }
            }
            finally
            {
                _baking = false;
                EditorUtility.ClearProgressBar();
                File.WriteAllText(KEYS_PATH, JsonUtility.ToJson(keys));
            }
            if (cancelled) return $"Visual terrain: cancelled after {written} copy(ies) made.";

            WriteIndex(made);
            AssetDatabase.ImportAsset(INDEX_PATH);
            var shared = Register(made);
            return $"Visual terrain: {made.Count} chunk(s), {written} copy(ies) made, {made.Count - written} unchanged"
                + (missing > 0 ? $", {missing} scene(s) with no Terrain object" : "")
                + $"; {shared} shared asset(s) in {DATA_GROUP}.";
        }

        // One chunk's copy, from its scene. False when the scene has no Terrain object.
        private static bool Make(string scenePath, string prefabPath, int x, int y)
        {
            var scene = SceneManager.GetSceneByPath(scenePath);
            var wasOpen = scene.IsValid() && scene.isLoaded;
            if (!wasOpen) scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive);
            GameObject copy = null;
            try
            {
                GameObject source = null;
                foreach (var root in scene.GetRootGameObjects())
                    if (root.name == TerrainChunkExport.TERRAIN_OBJECT_NAME && root.GetComponent<Terrain>() != null) source = root;
                if (source == null) return false;
                copy = UnityEngine.Object.Instantiate(source, source.transform.position, Quaternion.identity);
                copy.name = $"Terrain Ring {x}_{y}";
                Strip(copy);
                PrefabUtility.SaveAsPrefabAsset(copy, prefabPath);
                return true;
            }
            finally
            {
                if (copy != null) UnityEngine.Object.DestroyImmediate(copy);
                if (!wasOpen) EditorSceneManager.CloseScene(scene, true);
            }
        }

        // Takes off the talus (it builds rocks and colliders when it loads, and is too small to see past the loaded chunks)
        // and every component not in KEPT. Some components need others gone first, so it goes round until none is left.
        private static void Strip(GameObject copy)
        {
            var talus = copy.transform.Find(TerrainChunkExport.TALUS_OBJECT_NAME);
            if (talus != null) UnityEngine.Object.DestroyImmediate(talus.gameObject);
            foreach (var transform in copy.GetComponentsInChildren<Transform>(true))
                GameObjectUtility.RemoveMonoBehavioursWithMissingScript(transform.gameObject);
            for (var pass = 0; pass < 4; pass++)
            {
                var removed = false;
                foreach (var component in copy.GetComponentsInChildren<Component>(true))
                {
                    if (component == null || Array.IndexOf(KEPT, component.GetType()) >= 0) continue;
                    UnityEngine.Object.DestroyImmediate(component);
                    removed = true;
                }
                if (!removed) break;
            }
        }

        // Header: INDEX_MAGIC, VERSION, count (ints); then each chunk's x, y (ints). Little endian.
        private static void WriteIndex(List<(int, int)> chunks)
        {
            using var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(TerrainRing.INDEX_MAGIC);
                writer.Write(TerrainRing.VERSION);
                writer.Write(chunks.Count);
                foreach (var (x, y) in chunks)
                {
                    writer.Write(x);
                    writer.Write(y);
                }
            }
            File.WriteAllBytes(INDEX_PATH, stream.ToArray());
        }

        // Puts the index and the copies in World_Ring and, in World_ChunkData, every asset a copy uses that no group holds
        // yet. Both groups are made from World_Scenes' settings the first time, one bundle per entry. Returns how many
        // assets went in World_ChunkData.
        private static int Register(List<(int, int)> chunks)
        {
            var settings = AddressableAssetSettingsDefaultObject.Settings
                ?? throw new InvalidOperationException("The Addressables settings are not set up.");
            var group = Group(settings, GROUP);
            var dataGroup = Group(settings, DATA_GROUP);

            var index = settings.CreateOrMoveEntry(AssetDatabase.AssetPathToGUID(INDEX_PATH), group, false, false);
            index.SetAddress(TerrainRing.INDEX_ADDRESS, false);
            settings.AddLabel(INDEX_LABEL, false);
            index.SetLabel(INDEX_LABEL, true, false, false);

            var shared = 0;
            foreach (var (x, y) in chunks)
            {
                var prefabPath = PrefabPath(x, y);
                var guid = AssetDatabase.AssetPathToGUID(prefabPath);
                if (string.IsNullOrEmpty(guid)) continue;
                var entry = settings.CreateOrMoveEntry(guid, group, false, false);
                entry.SetAddress(string.Format(TerrainRing.CHUNK_ADDRESS, x, y), false);
                foreach (var path in AssetDatabase.GetDependencies(prefabPath, true))
                {
                    if (path == prefabPath || !path.StartsWith("Assets/", StringComparison.Ordinal)
                        || path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                        || path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) continue;
                    var dependency = AssetDatabase.AssetPathToGUID(path);
                    if (string.IsNullOrEmpty(dependency) || settings.FindAssetEntry(dependency) != null) continue;
                    settings.CreateOrMoveEntry(dependency, dataGroup, false, false).SetAddress(path, false);
                    shared++;
                }
            }
            settings.SetDirty(AddressableAssetSettings.ModificationEvent.BatchModification, null, true, true);
            AssetDatabase.SaveAssets();
            return shared;
        }

        private static AddressableAssetGroup Group(AddressableAssetSettings settings, string name)
        {
            var group = settings.FindGroup(name);
            if (group == null)
            {
                var scenes = settings.FindGroup(TerrainChunkExport.ADDRESSABLE_GROUP)
                    ?? throw new InvalidOperationException($"The Addressables group '{TerrainChunkExport.ADDRESSABLE_GROUP}' does not exist.");
                group = settings.CreateGroup(name, false, false, true, scenes.Schemas);
            }
            var bundled = group.GetSchema<BundledAssetGroupSchema>();
            if (bundled != null) bundled.BundleMode = BundledAssetGroupSchema.BundlePackingMode.PackSeparately;
            return group;
        }
    }
}
