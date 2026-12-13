using Game.Editor.WorldEditorV2.Data;
using Game.Editor.WorldEditorV2.Heightmaps;
using Game.Shared.Components;
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Game.Editor.WorldEditorV2.Scenes
{
    /// <summary>Owns explicit loading and saving of isolated V2 terrain authoring scenes.</summary>
    public sealed class TerrainTileSceneService
    {
        /// <summary>Gets the isolated directory for V2 authoring scenes.</summary>
        public const string SCENE_PATH = "Assets/Scenes/WorldEditorV2";
        /// <summary>Gets the persistent detailed terrain directory.</summary>
        public const string TERRAIN_DATA_PATH = "Assets/Data/Terrain/WorldEditorV2/Tiles";
        private const int MAX_LOADED_TILES = 9;
        private const double MAX_ABSOLUTE_COORDINATE = 1048576d;
        private readonly HeightmapTileProvider _provider;
        private readonly TerrainHeightmapResampler _resampler;
        private readonly Material _waterMaterial;

        /// <summary>Creates a service borrowing the committed processed source.</summary>
        public TerrainTileSceneService(HeightmapTileProvider provider, TerrainHeightmapResampler resampler, Material waterMaterial)
        {
            if (provider == null || !provider.IsProcessed || provider.Processing == null)
                throw new ArgumentException("Process Heightmap before loading terrain.", nameof(provider));
            _provider = provider; _resampler = resampler; _waterMaterial = waterMaterial;
        }

        /// <summary>Gets the unique authoring scene path for a coordinate.</summary>
        public static string GetScenePath(Vector2Int chunk) => FormattableString.Invariant($"{SCENE_PATH}/World_{chunk.x}_{chunk.y}.unity");
        /// <summary>Gets the unique detailed terrain asset path.</summary>
        public static string GetTerrainDataPath(Vector2Int chunk) => FormattableString.Invariant($"{TERRAIN_DATA_PATH}/Terrain_{chunk.x}_{chunk.y}.asset");

        /// <summary>Gets whether a complete scene and terrain-data pair exists.</summary>
        public bool IsGenerated(Vector2Int chunk)
        {
            var scenePath = GetScenePath(chunk); var dataPath = GetTerrainDataPath(chunk);
            var scene = File.Exists(scenePath) || AssetDatabase.LoadAssetAtPath<SceneAsset>(scenePath) != null;
            var data = File.Exists(dataPath) || AssetDatabase.LoadAssetAtPath<TerrainData>(dataPath) != null;
            if (scene != data) throw new InvalidDataException($"Inconsistent terrain scene/data pair: '{scenePath}' and '{dataPath}'.");
            return scene;
        }

        /// <summary>Gets whether the authoring scene is loaded.</summary>
        public bool IsLoaded(Vector2Int chunk) => SceneManager.GetSceneByPath(GetScenePath(chunk)).isLoaded;

        /// <summary>Gets whether the loaded scene or its terrain data has unsaved changes.</summary>
        public bool IsModified(Vector2Int chunk)
        {
            var scene = SceneManager.GetSceneByPath(GetScenePath(chunk));
            return scene.isLoaded && (scene.isDirty || EditorUtility.IsDirty(GetLoadedTerrain(chunk).terrainData));
        }

        /// <summary>Counts loaded V2 authoring scenes.</summary>
        public int CountLoaded()
        {
            var count = 0;
            for (var i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (scene.isLoaded && string.Equals(Path.GetDirectoryName(scene.path)?.Replace('\\', '/'), SCENE_PATH, StringComparison.Ordinal)) count++;
            }
            return count;
        }

        /// <summary>Resolves and validates a loaded terrain scene, or returns null if not loaded.</summary>
        public Terrain GetLoadedTerrain(Vector2Int chunk)
        {
            var scene = SceneManager.GetSceneByPath(GetScenePath(chunk));
            if (!scene.isLoaded) return null;
            TerrainTileComponent tile = null;
            foreach (var root in scene.GetRootGameObjects())
            {
                var candidate = root.GetComponent<TerrainTileComponent>();
                if (candidate == null) continue;
                if (tile != null || candidate.TileX != chunk.x || candidate.TileZ != chunk.y)
                    throw new InvalidDataException($"Invalid terrain tile root in '{scene.path}'.");
                tile = candidate;
            }
            if (tile == null) throw new InvalidDataException($"Missing terrain tile root in '{scene.path}'.");
            Terrain terrain = null;
            foreach (Transform child in tile.transform)
            {
                var candidate = child.GetComponent<Terrain>();
                if (candidate == null) continue;
                if (terrain != null) throw new InvalidDataException($"Multiple direct terrains in '{scene.path}'.");
                terrain = candidate;
            }
            var definition = _provider.Definition;
            var expectedSize = new Vector3(definition.ChunkSize, definition.MaxHeight - definition.MinHeight, definition.ChunkSize);
            if (terrain == null || terrain.terrainData == null || AssetDatabase.GetAssetPath(terrain.terrainData) != GetTerrainDataPath(chunk)
                || terrain.terrainData.heightmapResolution != WorldAuthoringDefinition.HEIGHTMAP_RESOLUTION
                || terrain.terrainData.size != expectedSize || terrain.GetComponent<TerrainCollider>() == null
                || terrain.GetComponent<TerrainCollider>().terrainData != terrain.terrainData)
                throw new InvalidDataException($"Invalid terrain data or collider in '{scene.path}'.");
            return terrain;
        }

        /// <summary>Loads an existing tile or creates one from the processed raster.</summary>
        public Terrain Load(Vector2Int chunk)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Terrain authoring is unavailable in Play Mode.");
            var definition = _provider.Definition;
            if (!definition.ContainsChunk(chunk)) throw new ArgumentOutOfRangeException(nameof(chunk), "Chunk is outside the world.");
            var size = definition.ChunkSize;
            if (Math.Abs(((double)chunk.x - 0.5d) * size) > MAX_ABSOLUTE_COORDINATE
                || Math.Abs(((double)chunk.x + 0.5d) * size) > MAX_ABSOLUTE_COORDINATE
                || Math.Abs(((double)chunk.y - 0.5d) * size) > MAX_ABSOLUTE_COORDINATE
                || Math.Abs(((double)chunk.y + 0.5d) * size) > MAX_ABSOLUTE_COORDINATE)
                throw new InvalidOperationException("Terrain exceeds the supported editor precision range.");
            if (IsLoaded(chunk)) return GetLoadedTerrain(chunk);
            if (CountLoaded() >= MAX_LOADED_TILES) throw new InvalidOperationException("At most nine V2 terrain scenes can be loaded.");
            var generated = IsGenerated(chunk);
            RejectConflictingTerrain(chunk);
            if (!generated)
            {
                if (_resampler == null) throw new InvalidOperationException("Terrain generation shaders are unavailable.");
                if (_waterMaterial == null) throw new InvalidOperationException("Editor water material is missing.");
                _resampler.ValidateCapabilities();
                if (File.Exists(GetScenePath(chunk) + ".meta") || File.Exists(GetTerrainDataPath(chunk) + ".meta"))
                    throw new IOException($"Existing asset metadata prevents terrain creation for {chunk}.");
                EnsureAssetFolder(SCENE_PATH); EnsureAssetFolder(TERRAIN_DATA_PATH);
            }
            var previous = SceneManager.GetActiveScene();
            var scene = default(Scene);
            var completed = false;
            var ownsData = false;
            var ownsScene = false;
            try
            {
                if (generated)
                {
                    scene = EditorSceneManager.OpenScene(GetScenePath(chunk), OpenSceneMode.Additive);
                    var existing = GetLoadedTerrain(chunk);
                    completed = true;
                    WarnEdges(chunk, existing);
                    RefreshNeighbors();
                    return existing;
                }
                scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
                var terrain = CreateTerrain(chunk, scene, out ownsData);
                AssetDatabase.SaveAssetIfDirty(terrain.terrainData);
                if (EditorUtility.IsDirty(terrain.terrainData)) throw new IOException($"Failed to save terrain data '{GetTerrainDataPath(chunk)}'.");
                if (File.Exists(GetScenePath(chunk)) || File.Exists(GetScenePath(chunk) + ".meta")
                    || AssetDatabase.LoadAssetAtPath<SceneAsset>(GetScenePath(chunk)) != null)
                    throw new IOException($"Scene appeared during terrain creation: '{GetScenePath(chunk)}'.");
                ownsScene = true;
                if (!EditorSceneManager.SaveScene(scene, GetScenePath(chunk))) throw new IOException($"Failed to save scene '{GetScenePath(chunk)}'.");
                if (!File.Exists(GetTerrainDataPath(chunk)) || !File.Exists(GetScenePath(chunk)))
                    throw new IOException($"Terrain scene/data pair was not saved: '{GetScenePath(chunk)}', '{GetTerrainDataPath(chunk)}'.");
                completed = true;
                WarnEdges(chunk, terrain);
                RefreshNeighbors();
                return terrain;
            }
            catch (Exception exception)
            {
                if (!completed)
                {
                    var failures = new List<string>();
                    var closeFailed = false;
                    try
                    {
                        closeFailed = scene.IsValid() && scene.isLoaded && (!generated || !scene.isDirty)
                            && !EditorSceneManager.CloseScene(scene, true);
                    }
                    catch (Exception cleanupException)
                    {
                        closeFailed = true;
                        exception.Data["Scene cleanup failure"] = cleanupException;
                    }
                    if (closeFailed) failures.Add(GetScenePath(chunk));
                    if (!generated && !closeFailed)
                    {
                        var scenePath = GetScenePath(chunk); var dataPath = GetTerrainDataPath(chunk);
                        try
                        {
                            if (ownsScene && (File.Exists(scenePath) || AssetDatabase.LoadAssetAtPath<SceneAsset>(scenePath) != null)
                                && !AssetDatabase.DeleteAsset(scenePath)) failures.Add(scenePath);
                        }
                        catch (Exception cleanupException) { failures.Add(scenePath); exception.Data["Scene asset cleanup failure"] = cleanupException; }
                        try
                        {
                            if (ownsData && (File.Exists(dataPath) || AssetDatabase.LoadAssetAtPath<TerrainData>(dataPath) != null)
                                && !AssetDatabase.DeleteAsset(dataPath)) failures.Add(dataPath);
                        }
                        catch (Exception cleanupException) { failures.Add(dataPath); exception.Data["Terrain data cleanup failure"] = cleanupException; }
                    }
                    if (failures.Count > 0) throw new IOException($"Terrain creation cleanup failed for: {string.Join(", ", failures)}", exception);
                }
                throw;
            }
            finally { if (previous.IsValid() && previous.isLoaded) SceneManager.SetActiveScene(previous); }
        }

        private void RejectConflictingTerrain(Vector2Int chunk)
        {
            var size = _provider.Definition.ChunkSize;
            var minX = (chunk.x - 0.5d) * size; var minZ = (chunk.y - 0.5d) * size;
            for (var i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded || string.Equals(Path.GetDirectoryName(scene.path)?.Replace('\\', '/'), SCENE_PATH, StringComparison.Ordinal)) continue;
                foreach (var root in scene.GetRootGameObjects())
                    foreach (var terrain in root.GetComponentsInChildren<Terrain>(true))
                    {
                        if (terrain.terrainData == null) continue;
                        var origin = terrain.GetPosition(); var extent = terrain.terrainData.size;
                        if (origin.x < minX + size && origin.x + extent.x > minX
                            && origin.z < minZ + size && origin.z + extent.z > minZ)
                            throw new InvalidOperationException($"Close conflicting terrain scene '{scene.path}' before loading {chunk}.");
                    }
            }
        }

        private static void EnsureAssetFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path)) return;
            var parent = Path.GetDirectoryName(path)?.Replace('\\', '/');
            EnsureAssetFolder(parent);
            if (string.IsNullOrEmpty(AssetDatabase.CreateFolder(parent, Path.GetFileName(path))))
                throw new IOException($"Failed to create asset folder '{path}'.");
        }

        private Terrain CreateTerrain(Vector2Int chunk, Scene scene, out bool ownsData)
        {
            ownsData = false;
            var definition = _provider.Definition;
            var data = new TerrainData { heightmapResolution = WorldAuthoringDefinition.HEIGHTMAP_RESOLUTION,
                size = new Vector3(definition.ChunkSize, definition.MaxHeight - definition.MinHeight, definition.ChunkSize) };
            try
            {
                _resampler.Apply(data, chunk);
                var path = GetTerrainDataPath(chunk);
                if (File.Exists(path) || File.Exists(path + ".meta") || AssetDatabase.LoadAssetAtPath<TerrainData>(path) != null)
                    throw new IOException($"Terrain data appeared during generation: '{path}'.");
                ownsData = true;
                AssetDatabase.CreateAsset(data, path);
            }
            catch { if (!AssetDatabase.Contains(data)) UnityEngine.Object.DestroyImmediate(data); throw; }
            var root = new GameObject(FormattableString.Invariant($"Chunk_{chunk.x}_{chunk.y}"));
            SceneManager.MoveGameObjectToScene(root, scene);
            var size = definition.ChunkSize;
            root.transform.position = new Vector3((float)(((double)chunk.x - 0.5d) * size), definition.MinHeight, (float)(((double)chunk.y - 0.5d) * size));
            var tile = root.AddComponent<TerrainTileComponent>(); tile.TileX = chunk.x; tile.TileZ = chunk.y;
            var terrainObject = Terrain.CreateTerrainGameObject(data);
            SceneManager.MoveGameObjectToScene(terrainObject, scene);
            terrainObject.name = FormattableString.Invariant($"Terrain_{chunk.x}_{chunk.y}");
            terrainObject.transform.SetParent(root.transform, false); terrainObject.transform.localPosition = Vector3.zero;
            var terrain = terrainObject.GetComponent<Terrain>(); terrain.allowAutoConnect = false; terrain.drawInstanced = true;
            terrainObject.GetComponent<TerrainCollider>().terrainData = data;
            CreateWaterSurface(root.transform, size, _provider.Processing.SeaLevel - definition.MinHeight);
            EditorSceneManager.MarkSceneDirty(scene);
            return terrain;
        }

        private void CreateWaterSurface(Transform root, int size, float localSeaLevel)
        {
            var water = GameObject.CreatePrimitive(PrimitiveType.Plane);
            SceneManager.MoveGameObjectToScene(water, root.gameObject.scene);
            water.name = "Water";
            water.transform.SetParent(root, false);
            water.transform.localPosition = new Vector3(size * 0.5f, localSeaLevel, size * 0.5f);
            water.transform.localScale = new Vector3(size / 10f, 1f, size / 10f);
            UnityEngine.Object.DestroyImmediate(water.GetComponent<Collider>());
            water.GetComponent<MeshRenderer>().sharedMaterial = _waterMaterial;
        }

        /// <summary>Saves a loaded tile and closes only its authoring scene.</summary>
        public bool SaveAndUnload(Vector2Int chunk)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Terrain authoring is unavailable in Play Mode.");
            var scene = SceneManager.GetSceneByPath(GetScenePath(chunk));
            if (!scene.isLoaded) return true;
            if (SceneManager.sceneCount <= 1) throw new InvalidOperationException("Open another scene before unloading the last scene.");
            var terrain = GetLoadedTerrain(chunk);
            if (IsModified(chunk))
            {
                var directions = new[] { Vector2Int.left, Vector2Int.right, Vector2Int.up, Vector2Int.down };
                foreach (var direction in directions)
                {
                    var neighbour = chunk + direction;
                    if (_provider.Definition.ContainsChunk(neighbour) && !IsLoaded(neighbour))
                        Debug.LogWarning($"Tile {chunk} has an unloaded neighbour {neighbour}; edge edits require both neighbours loaded.");
                }
            }
            terrain.terrainData.SyncHeightmap();
            AssetDatabase.SaveAssetIfDirty(terrain.terrainData);
            if (EditorUtility.IsDirty(terrain.terrainData)) return false;
            if (!EditorSceneManager.SaveScene(scene)) return false;
            if (!EditorSceneManager.CloseScene(scene, true)) return false;
            RefreshNeighbors();
            return true;
        }

        /// <summary>Reconnects currently loaded V2 terrain neighbours.</summary>
        public void RefreshNeighbors()
        {
            var terrains = new Dictionary<Vector2Int, Terrain>();
            for (var i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded || !string.Equals(Path.GetDirectoryName(scene.path)?.Replace('\\', '/'), SCENE_PATH, StringComparison.Ordinal)) continue;
                TerrainTileComponent tile = null;
                foreach (var root in scene.GetRootGameObjects())
                {
                    var candidate = root.GetComponent<TerrainTileComponent>();
                    if (candidate == null) continue;
                    if (tile != null) throw new InvalidDataException($"Multiple tile roots in '{scene.path}'.");
                    tile = candidate;
                }
                if (tile == null) throw new InvalidDataException($"Missing tile root in '{scene.path}'.");
                var chunk = new Vector2Int(tile.TileX, tile.TileZ);
                if (GetScenePath(chunk) != scene.path || terrains.ContainsKey(chunk)) throw new InvalidDataException($"Invalid or duplicate tile scene '{scene.path}'.");
                terrains.Add(chunk, GetLoadedTerrain(chunk));
            }
            foreach (var entry in terrains)
            {
                var c = entry.Key;
                terrains.TryGetValue(new Vector2Int(c.x - 1, c.y), out var west);
                terrains.TryGetValue(new Vector2Int(c.x, c.y + 1), out var north);
                terrains.TryGetValue(new Vector2Int(c.x + 1, c.y), out var east);
                terrains.TryGetValue(new Vector2Int(c.x, c.y - 1), out var south);
                entry.Value.SetNeighbors(west, north, east, south);
            }
        }

        private void WarnEdges(Vector2Int chunk, Terrain terrain)
        {
            var directions = new[] { Vector2Int.left, Vector2Int.right, Vector2Int.up, Vector2Int.down };
            foreach (var direction in directions)
            {
                var otherChunk = chunk + direction;
                if (!IsLoaded(otherChunk)) continue;
                var other = GetLoadedTerrain(otherChunk);
                const int N = WorldAuthoringDefinition.HEIGHTMAP_RESOLUTION;
                var horizontal = direction.x != 0;
                var a = horizontal ? terrain.terrainData.GetHeights(direction.x < 0 ? 0 : N - 1, 0, 1, N)
                    : terrain.terrainData.GetHeights(0, direction.y < 0 ? 0 : N - 1, N, 1);
                var b = horizontal ? other.terrainData.GetHeights(direction.x < 0 ? N - 1 : 0, 0, 1, N)
                    : other.terrainData.GetHeights(0, direction.y < 0 ? N - 1 : 0, N, 1);
                for (var i = 0; i < N; i++)
                    if (Math.Abs((horizontal ? a[i, 0] : a[0, i]) - (horizontal ? b[i, 0] : b[0, i])) > 1f / 65535f)
                    { Debug.LogWarning($"Terrain edges differ between {chunk} and {otherChunk}; both are preserved."); break; }
            }
        }
    }
}
