using Game.Editor.WorldEditorV2.Data;
using Game.Editor.WorldEditorV2.Heightmaps;
using Game.Shared.Components;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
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
        /// <summary>Gets the editor-only archive root for removed terrain chunks.</summary>
        public const string ARCHIVE_PATH = "Assets/Data/Terrain/WorldEditorV2Archive";
        private const int MAX_LOADED_TILES = 9;
        private const double MAX_ABSOLUTE_COORDINATE = 1048576d;
        private readonly HeightmapTileProvider _provider;
        private readonly RegionalHeightmapProvider _regionalProvider;
        private readonly RegionalSynthesisDefinition _regionalSettings;
        private readonly TerrainHeightmapResampler _resampler;
        private readonly Material _waterMaterial;
        private readonly Dictionary<Vector2Int, TileDisplayState> _displayStates = new();
        private readonly SortedDictionary<int, List<int>> _displayRows = new();
        private readonly Dictionary<Vector2Int, (Scene scene, TerrainData data)> _displayLoaded = new();
        private readonly Dictionary<Vector2Int, string> _displayErrors = new();
        private readonly HashSet<Vector2Int> _displaySceneFiles = new();
        private readonly HashSet<Vector2Int> _displayDataFiles = new();
        private readonly HashSet<Vector2Int> _displayOrphanMeta = new();

        /// <summary>Describes the cached, read-only display state of an authored tile.</summary>
        public readonly struct TileDisplayState
        {
            /// <summary>Gets whether both authored files exist.</summary>
            public bool Generated { get; }
            /// <summary>Gets whether the authoring scene is loaded.</summary>
            public bool Loaded { get; }
            /// <summary>Gets whether loaded data or scene is dirty.</summary>
            public bool Modified { get; }
            /// <summary>Gets whether the tile has an inconsistent pair or scene.</summary>
            public bool Inconsistent { get; }
            /// <summary>Gets the inconsistency diagnostic.</summary>
            public string Error { get; }

            /// <summary>Initializes the display state.</summary>
            public TileDisplayState(bool generated, bool loaded, bool modified, bool inconsistent, string error)
            {
                Generated = generated; Loaded = loaded; Modified = modified; Inconsistent = inconsistent; Error = error;
            }
        }

        /// <summary>Gets whether either authoring output path currently exists.</summary>
        public bool HasAuthoredOutput { get; private set; }

        private bool TryParseDisplayPath(string path, bool scene, out Vector2Int chunk)
        {
            chunk = default;
            path = path.Replace('\\', '/');
            var name = Path.GetFileNameWithoutExtension(path);
            var parts = name.Split('_');
            if (parts.Length != 3 || parts[0] != (scene ? "World" : "Terrain")
                || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var x)
                || !int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var z)) return false;
            chunk = new Vector2Int(x, z);
            return _provider.Definition.ContainsChunk(chunk)
                && StringComparer.Ordinal.Equals(path, scene ? GetScenePath(chunk) : GetTerrainDataPath(chunk));
        }

        private void ScanDisplayFiles(string directory, bool scene, HashSet<Vector2Int> files, HashSet<Vector2Int> metadata)
        {
            if (!Directory.Exists(directory)) return;
            foreach (var path in Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly))
            {
                var normalized = path.Replace('\\', '/');
                if (normalized.EndsWith(".meta", StringComparison.Ordinal))
                {
                    if (TryParseDisplayPath(normalized.Substring(0, normalized.Length - 5), scene, out var chunk)) metadata.Add(chunk);
                }
                else if (TryParseDisplayPath(normalized, scene, out var chunk)) files.Add(chunk);
            }
        }

        /// <summary>Refreshes the sparse display projection of authored files.</summary>
        public void RefreshDisplayAssets()
        {
            var scenes = new HashSet<Vector2Int>(); var data = new HashSet<Vector2Int>();
            var sceneMeta = new HashSet<Vector2Int>(); var dataMeta = new HashSet<Vector2Int>();
            var hasOutput = Directory.Exists(SCENE_PATH) || File.Exists(SCENE_PATH)
                || Directory.Exists(TERRAIN_DATA_PATH) || File.Exists(TERRAIN_DATA_PATH);
            ScanDisplayFiles(SCENE_PATH, true, scenes, sceneMeta);
            ScanDisplayFiles(TERRAIN_DATA_PATH, false, data, dataMeta);
            sceneMeta.ExceptWith(scenes); dataMeta.ExceptWith(data); sceneMeta.UnionWith(dataMeta);
            _displaySceneFiles.Clear(); _displaySceneFiles.UnionWith(scenes);
            _displayDataFiles.Clear(); _displayDataFiles.UnionWith(data);
            _displayOrphanMeta.Clear(); _displayOrphanMeta.UnionWith(sceneMeta);
            HasAuthoredOutput = hasOutput;
            RebuildDisplayStates();
        }

        /// <summary>Refreshes the loaded-scene projection without changing scenes.</summary>
        public void RefreshDisplayScenes()
        {
            var loaded = new Dictionary<Vector2Int, (Scene scene, TerrainData data)>();
            var errors = new Dictionary<Vector2Int, string>();
            for (var i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded || !TryParseDisplayPath(scene.path, true, out var chunk)) continue;
                TerrainData data = null;
                try { data = GetLoadedTerrain(chunk).terrainData; }
                catch (Exception exception) { errors[chunk] = exception.Message; }
                loaded.Add(chunk, (scene, data));
            }
            _displayLoaded.Clear(); foreach (var entry in loaded) _displayLoaded.Add(entry.Key, entry.Value);
            _displayErrors.Clear(); foreach (var entry in errors) _displayErrors.Add(entry.Key, entry.Value);
            RebuildDisplayStates();
        }

        private void RebuildDisplayStates()
        {
            var keys = new HashSet<Vector2Int>(_displaySceneFiles);
            keys.UnionWith(_displayDataFiles); keys.UnionWith(_displayOrphanMeta); keys.UnionWith(_displayLoaded.Keys);
            var membershipChanged = _displayStates.Count != keys.Count;
            if (!membershipChanged)
                foreach (var key in keys)
                    if (!_displayStates.ContainsKey(key)) { membershipChanged = true; break; }
            _displayStates.Clear();
            if (membershipChanged) _displayRows.Clear();
            foreach (var chunk in keys)
            {
                var sceneFile = _displaySceneFiles.Contains(chunk); var dataFile = _displayDataFiles.Contains(chunk);
                var loaded = _displayLoaded.TryGetValue(chunk, out var entry);
                var invalid = _displayErrors.TryGetValue(chunk, out var error);
                var inconsistent = sceneFile != dataFile || _displayOrphanMeta.Contains(chunk) || invalid || (loaded && !(sceneFile && dataFile));
                if (!invalid && inconsistent) error = $"Inconsistent terrain scene/data pair or orphan metadata: '{GetScenePath(chunk)}' and '{GetTerrainDataPath(chunk)}'.";
                var modified = loaded && (entry.scene.isDirty || (entry.data != null && EditorUtility.IsDirty(entry.data)));
                _displayStates.Add(chunk, new TileDisplayState(sceneFile && dataFile && !_displayOrphanMeta.Contains(chunk), loaded, modified, inconsistent, error));
                if (membershipChanged)
                {
                    if (!_displayRows.TryGetValue(chunk.y, out var row)) { row = new List<int>(); _displayRows.Add(chunk.y, row); }
                    row.Add(chunk.x);
                }
            }
            if (membershipChanged) foreach (var row in _displayRows.Values) row.Sort();
        }

        /// <summary>Updates dirty state using cached loaded references only.</summary>
        public bool RefreshDisplayDirtyStates()
        {
            var refresh = false; var changed = false;
            foreach (var entry in _displayLoaded)
            {
                var chunk = entry.Key; var scene = entry.Value.scene; var data = entry.Value.data;
                if (!scene.isLoaded || (data == null && !_displayErrors.ContainsKey(chunk))) { refresh = true; continue; }
                var state = _displayStates[chunk];
                var modified = scene.isDirty || (data != null && EditorUtility.IsDirty(data));
                if (modified == state.Modified) continue;
                _displayStates[chunk] = new TileDisplayState(state.Generated, state.Loaded, modified, state.Inconsistent, state.Error);
                changed = true;
            }
            if (refresh) { RefreshDisplayScenes(); return true; }
            return changed;
        }

        /// <summary>Gets cached display state for a coordinate.</summary>
        public TileDisplayState GetDisplayState(Vector2Int chunk)
            => _displayStates.TryGetValue(chunk, out var state) ? state : default;

        /// <summary>Enumerates indexed coordinates inside inclusive chunk bounds.</summary>
        public IEnumerable<Vector2Int> EnumerateDisplayChunks(int minX, int maxX, int minZ, int maxZ)
        {
            foreach (var pair in _displayRows)
            {
                if (pair.Key < minZ) continue;
                if (pair.Key > maxZ) break;
                var index = pair.Value.BinarySearch(minX);
                if (index < 0) index = ~index;
                for (; index < pair.Value.Count && pair.Value[index] <= maxX; index++)
                    yield return new Vector2Int(pair.Value[index], pair.Key);
            }
        }

        /// <summary>Creates a service borrowing the committed processed source.</summary>
        public TerrainTileSceneService(HeightmapTileProvider provider, RegionalHeightmapProvider regionalProvider,
            RegionalSynthesisDefinition regionalSettings, TerrainHeightmapResampler resampler, Material waterMaterial)
        {
            if (provider == null || !provider.IsProcessed || provider.Processing == null)
                throw new ArgumentException("Process Heightmap before loading terrain.", nameof(provider));
            _provider = provider; _regionalProvider = regionalProvider; _regionalSettings = regionalSettings;
            _resampler = resampler; _waterMaterial = waterMaterial;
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

        /// <summary>Checks the committed profile and existing regional cores before a load-selection generation action.</summary>
        public void ValidateGenerationAdmission()
        {
            if (_regionalProvider == null || _regionalSettings == null || _resampler == null)
                throw new InvalidOperationException("Commit valid regional generation settings before creating terrain.");
            _regionalSettings.ValidateCurrent(_provider);
            if (!_regionalSettings.DeviceMatches) throw new InvalidOperationException("The graphics device differs from the committed regional profile; new terrain generation is disabled.");
            var regions = new HashSet<Vector2Int>();
            var authored = GetGeneratedChunksForReset();
            foreach (var chunk in authored) regions.Add(RegionalHeightmapProvider.GetRegion(_provider.Definition, chunk));
            using var verifier = new RegionalHeightmapProvider(_provider, _regionalSettings, null);
            foreach (var region in regions)
            {
                var path = Path.Combine(RegionalSynthesisDefinition.DATA_PATH, "regions", _regionalSettings.Revision,
                    FormattableString.Invariant($"Region_{region.x}_{region.y}.bin"));
                if (!File.Exists(path) || !verifier.TryRead(region, out _, out _))
                    throw new IOException($"Regional core for {region} is missing while authored tiles exist; recover '{path}'.");
            }
            foreach (var chunk in authored) ValidateGenerationRevision(chunk);
        }

        private void ValidateLoadedRevision(Terrain terrain)
        {
            var revision = terrain.transform.parent.GetComponent<TerrainTileComponent>().GenerationRevision;
            if (!string.IsNullOrEmpty(revision) && _regionalSettings != null && revision != _regionalSettings.Revision)
                throw new InvalidDataException($"Terrain '{terrain.gameObject.scene.path}' has a different generation revision; recover the matching profile.");
            for (var i = 0; i < SceneManager.sceneCount; i++)
            {
                var otherScene = SceneManager.GetSceneAt(i);
                if (!otherScene.isLoaded || otherScene == terrain.gameObject.scene || !TryParseDisplayPath(otherScene.path, true, out var otherChunk)) continue;
                var other = GetLoadedTerrain(otherChunk);
                var otherRevision = other.transform.parent.GetComponent<TerrainTileComponent>().GenerationRevision;
                if (!string.Equals(revision, otherRevision, StringComparison.Ordinal))
                    throw new InvalidOperationException($"Terrain '{terrain.gameObject.scene.path}' and '{otherScene.path}' have incompatible generation revisions. Preserve and recover the matching authoring session.");
            }
        }

        private void ValidateAdjacentGeneration(Vector2Int chunk)
        {
            for (var dz = -1; dz <= 1; dz++)
                for (var dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dz == 0) continue;
                    var neighbour = new Vector2Int(chunk.x + dx, chunk.y + dz);
                    if (!_provider.Definition.ContainsChunk(neighbour) || !IsGenerated(neighbour)) continue;
                    ValidateGenerationRevision(neighbour);
                }
        }

        private void ValidateGenerationRevision(Vector2Int chunk)
        {
            var scene = SceneManager.GetSceneByPath(GetScenePath(chunk));
            var opened = !scene.isLoaded;
            if (opened) scene = EditorSceneManager.OpenScene(GetScenePath(chunk), OpenSceneMode.Additive);
            try
            {
                var terrain = GetLoadedTerrain(chunk);
                var tile = terrain.transform.parent.GetComponent<TerrainTileComponent>();
                if (tile.GenerationRevision != _regionalSettings.Revision)
                    throw new InvalidOperationException($"Chunk {chunk} is legacy or has a different generation revision; recover or archive it before generating new terrain.");
                ValidateResetPlacement(chunk, terrain, tile);
            }
            finally
            {
                if (opened && scene.isLoaded)
                {
                    if (scene.isDirty) throw new InvalidOperationException($"Scene '{scene.path}' became dirty during revision verification and remains open; save or recover it.");
                    if (!EditorSceneManager.CloseScene(scene, true)) throw new IOException($"Could not close inspected scene '{scene.path}'.");
                }
            }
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
            if (IsLoaded(chunk)) { var loaded = GetLoadedTerrain(chunk); ValidateLoadedRevision(loaded); return loaded; }
            if (CountLoaded() >= MAX_LOADED_TILES) throw new InvalidOperationException("At most nine V2 terrain scenes can be loaded.");
            var generated = IsGenerated(chunk);
            RejectConflictingTerrain(chunk);
            float[] samples = null;
            if (!generated)
            {
                if (_regionalProvider == null || _regionalSettings == null || _resampler == null) throw new InvalidOperationException("Commit valid regional generation settings before creating terrain.");
                _regionalSettings.ValidateCurrent(_provider);
                if (!_regionalSettings.DeviceMatches) throw new InvalidOperationException("The graphics device differs from the committed regional profile.");
                for (var i = 0; i < SceneManager.sceneCount; i++)
                {
                    var loadedScene = SceneManager.GetSceneAt(i);
                    if (!loadedScene.isLoaded || !TryParseDisplayPath(loadedScene.path, true, out var loadedChunk)) continue;
                    var loaded = GetLoadedTerrain(loadedChunk);
                    if (loaded.transform.parent.GetComponent<TerrainTileComponent>().GenerationRevision != _regionalSettings.Revision)
                        throw new InvalidOperationException($"Loaded terrain '{loadedScene.path}' is legacy or has a different revision; unload it before new generation.");
                }
                if (_waterMaterial == null) throw new InvalidOperationException("Editor water material is missing.");
                _resampler.ValidateCapabilities();
                if (Directory.Exists(GetScenePath(chunk)) || Directory.Exists(GetTerrainDataPath(chunk))
                    || File.Exists(GetScenePath(chunk) + ".meta") || File.Exists(GetTerrainDataPath(chunk) + ".meta"))
                    throw new IOException($"Existing asset metadata prevents terrain creation for {chunk}.");
                ValidateAdjacentGeneration(chunk);
                samples = _resampler.Prepare(chunk);
                _regionalSettings.ValidateCurrent(_provider);
                if (!_regionalSettings.DeviceMatches) throw new InvalidOperationException("The graphics device differs from the committed regional profile.");
                var region = RegionalHeightmapProvider.GetRegion(_provider.Definition, chunk);
                var corePath = Path.Combine(RegionalSynthesisDefinition.DATA_PATH, "regions", _regionalSettings.Revision,
                    FormattableString.Invariant($"Region_{region.x}_{region.y}.bin"));
                if (!File.Exists(corePath)) throw new IOException($"Regional core is missing after preparation; recover '{corePath}'.");
                if (!samples.SequenceEqual(ReadResetSamples(chunk)))
                    throw new InvalidDataException($"Regional core '{corePath}' changed during preparation; recover it before generating terrain.");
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
                    ValidateLoadedRevision(existing);
                    completed = true;
                    WarnEdges(chunk, existing);
                    RefreshNeighbors();
                    return existing;
                }
                scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
                var terrain = CreateTerrain(chunk, scene, samples, out ownsData);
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

        /// <summary>Restores selected loaded terrains from the committed processed source as one undoable edit.</summary>
        public bool ResetHeights(IReadOnlyCollection<Vector2Int> chunks)
        {
            if (chunks == null) throw new ArgumentNullException(nameof(chunks));
            var ordered = chunks.OrderBy(c => c.y).ThenBy(c => c.x).ToArray();
            if (ordered.Length == 0 || ordered.Length > MAX_LOADED_TILES || ordered.Distinct().Count() != ordered.Length)
                throw new ArgumentException("Select one to nine distinct loaded chunks.", nameof(chunks));
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Terrain authoring is unavailable in Play Mode.");
            if (_resampler == null || _regionalProvider == null || _regionalSettings == null)
                throw new InvalidOperationException("A committed regional profile and terrain generation shaders are required to reset heights.");
            _regionalSettings.ValidateCurrent(_provider);
            _resampler.ValidateCapabilities();
            var targets = new Dictionary<Vector2Int, (Scene scene, Terrain terrain, TerrainData data, TerrainTileComponent tile)>();
            var distinctData = new HashSet<TerrainData>();
            var candidates = new Dictionary<Vector2Int, float[,]>();
            var neighbours = new Dictionary<Vector2Int, TerrainData>();
            try
            {
                foreach (var chunk in ordered)
                {
                    if (EditorUtility.DisplayCancelableProgressBar("Reset terrain heights", $"Checking {chunk}", 0f)) return false;
                    if (!_provider.Definition.ContainsChunk(chunk) || !IsGenerated(chunk))
                        throw new InvalidOperationException($"Chunk {chunk} is outside the world or is not generated.");
                    var scene = SceneManager.GetSceneByPath(GetScenePath(chunk));
                    var terrain = GetLoadedTerrain(chunk);
                    if (!scene.isLoaded || terrain == null) throw new InvalidOperationException($"Load chunk {chunk} before resetting heights.");
                    var data = terrain.terrainData;
                    var tile = terrain.transform.parent.GetComponent<TerrainTileComponent>();
                    if (tile.GenerationRevision != _regionalSettings.Revision)
                        throw new InvalidOperationException($"Chunk {chunk} is legacy or has a different generation revision; recover the matching profile or archive it.");
                    ValidateResetPlacement(chunk, terrain, tile);
                    if (!File.Exists(GetScenePath(chunk)) || !File.Exists(GetScenePath(chunk) + ".meta")
                        || !File.Exists(GetTerrainDataPath(chunk)) || !File.Exists(GetTerrainDataPath(chunk) + ".meta")
                        || AssetDatabase.LoadAssetAtPath<SceneAsset>(GetScenePath(chunk)) == null
                        || !AssetDatabase.GetDependencies(GetScenePath(chunk), false).Contains(GetTerrainDataPath(chunk)))
                        throw new InvalidDataException($"Scene and terrain data do not form a valid pair for {chunk}.");
                    if (scene.isDirty || EditorUtility.IsDirty(data))
                        throw new InvalidOperationException($"Save scene and terrain data for {chunk} before resetting heights.");
                    if (!distinctData.Add(data)) throw new InvalidDataException($"Terrain data is shared by multiple selected chunks, including {chunk}.");
                    targets.Add(chunk, (scene, terrain, data, tile));
                }
                for (var i = 0; i < ordered.Length; i++)
                {
                    var chunk = ordered[i];
                    if (EditorUtility.DisplayCancelableProgressBar("Reset terrain heights", $"Preparing {chunk}", (float)i / ordered.Length)) return false;
                    candidates.Add(chunk, PrepareResetHeights(chunk, targets[chunk].data));
                }
                if (!ValidateResetBoundaries(ordered, candidates, neighbours)) return false;
                if (EditorUtility.DisplayCancelableProgressBar("Reset terrain heights", "Ready to apply heights", 1f)) return false;
                _regionalSettings.ValidateCurrent(_provider);
                foreach (var chunk in ordered)
                {
                    var target = targets[chunk];
                    if (EditorApplication.isPlayingOrWillChangePlaymode || !IsGenerated(chunk) || !target.scene.isLoaded
                        || SceneManager.GetSceneByPath(GetScenePath(chunk)) != target.scene || target.scene.isDirty
                        || EditorUtility.IsDirty(target.data) || GetLoadedTerrain(chunk) != target.terrain
                        || target.terrain.terrainData != target.data || target.terrain.transform.parent != target.tile.transform
                        || target.tile.GenerationRevision != _regionalSettings.Revision)
                        throw new InvalidOperationException($"Chunk {chunk} changed during preparation; save and retry.");
                    ValidateResetPlacement(chunk, target.terrain, target.tile);
                }
                foreach (var entry in neighbours)
                {
                    if (!IsGenerated(entry.Key))
                    {
                        if (entry.Value != null || File.Exists(GetScenePath(entry.Key) + ".meta")
                            || File.Exists(GetTerrainDataPath(entry.Key) + ".meta"))
                            throw new InvalidOperationException($"Neighbour {entry.Key} changed during preparation.");
                        continue;
                    }
                    var data = AssetDatabase.LoadAssetAtPath<TerrainData>(GetTerrainDataPath(entry.Key));
                    if (entry.Value == null || data != entry.Value || EditorUtility.IsDirty(data))
                        throw new InvalidOperationException($"Neighbour {entry.Key} changed during preparation; save and retry.");
                    var terrain = GetLoadedTerrain(entry.Key);
                    if (terrain == null || terrain.transform.parent.GetComponent<TerrainTileComponent>().GenerationRevision != _regionalSettings.Revision)
                        throw new InvalidOperationException($"Neighbour {entry.Key} was unloaded or its revision changed; retry the reset.");
                    ValidateResetPlacement(entry.Key, terrain, terrain.transform.parent.GetComponent<TerrainTileComponent>());
                }
                Undo.IncrementCurrentGroup();
                var group = Undo.GetCurrentGroup();
                Undo.SetCurrentGroupName("Reset V2 Terrain Heights");
                try
                {
                    foreach (var chunk in ordered)
                    {
                        var target = targets[chunk];
                        Undo.RegisterCompleteObjectUndo(target.data, "Reset V2 Terrain Heights");
                        Undo.RegisterCompleteObjectUndo(target.tile, "Reset V2 Terrain Heights");
                    }
                    foreach (var chunk in ordered) targets[chunk].data.SetHeights(0, 0, candidates[chunk]);
                    foreach (var chunk in ordered) VerifyResetHeights(chunk, targets[chunk].data, candidates[chunk]);
                    foreach (var chunk in ordered)
                    {
                        var target = targets[chunk];
                        target.tile.HasBeenEroded = false;
                        target.tile.LastErosionProfileUsed = "";
                        EditorUtility.SetDirty(target.data);
                        EditorUtility.SetDirty(target.tile);
                        if (!EditorSceneManager.MarkSceneDirty(target.scene)) throw new IOException($"Could not mark scene for {chunk} dirty.");
                    }
                    Undo.CollapseUndoOperations(group);
                }
                catch (Exception exception)
                {
                    try { Undo.RevertAllDownToGroup(group); }
                    catch (Exception rollback) { throw new InvalidOperationException($"Height reset failed: {exception.Message}. Undo rollback also failed: {rollback.Message}", exception); }
                    throw;
                }
                return true;
            }
            finally { EditorUtility.ClearProgressBar(); }
        }

        private void ValidateResetPlacement(Vector2Int chunk, Terrain terrain, TerrainTileComponent tile)
        {
            var definition = _provider.Definition;
            var expected = new Vector3((float)(((double)chunk.x - 0.5d) * definition.ChunkSize), definition.MinHeight,
                (float)(((double)chunk.y - 0.5d) * definition.ChunkSize));
            var expectedSize = new Vector3(definition.ChunkSize, definition.MaxHeight - definition.MinHeight, definition.ChunkSize);
            var root = tile.transform;
            if (!terrain.terrainData.size.Equals(expectedSize) || root.parent != null || !root.position.Equals(expected) || !root.rotation.Equals(Quaternion.identity)
                || !root.localScale.Equals(Vector3.one) || !terrain.transform.localPosition.Equals(Vector3.zero)
                || !terrain.transform.localRotation.Equals(Quaternion.identity) || !terrain.transform.localScale.Equals(Vector3.one))
                throw new InvalidDataException($"Invalid terrain placement for chunk {chunk}.");
        }

        private float[,] PrepareResetHeights(Vector2Int chunk, TerrainData target)
        {
            var temporary = new TerrainData();
            try
            {
                temporary.hideFlags = HideFlags.HideAndDontSave;
                temporary.heightmapResolution = target.heightmapResolution;
                temporary.size = target.size;
                _resampler.Apply(temporary, ReadResetSamples(chunk));
                const int N = WorldAuthoringDefinition.HEIGHTMAP_RESOLUTION;
                var heights = temporary.GetHeights(0, 0, N, N);
                foreach (var value in heights)
                    if (!float.IsFinite(value) || value < 0f || value > 1f)
                        throw new InvalidDataException($"Invalid generated heights for {chunk}.");
                return heights;
            }
            finally { UnityEngine.Object.DestroyImmediate(temporary); }
        }

        private float[] ReadResetSamples(Vector2Int chunk)
        {
            var region = RegionalHeightmapProvider.GetRegion(_provider.Definition, chunk);
            var path = Path.Combine(RegionalSynthesisDefinition.DATA_PATH, "regions", _regionalSettings.Revision,
                FormattableString.Invariant($"Region_{region.x}_{region.y}.bin"));
            using var reader = new RegionalHeightmapProvider(_provider, _regionalSettings, null);
            if (!File.Exists(path) || !reader.TryRead(region, out var core, out var size))
                throw new IOException($"Regional core for {region} is missing; recover '{path}' before resetting {chunk}.");
            var offset = chunk - _provider.Definition.MinChunk - region * RegionalHeightmapProvider.REGION_CHUNKS;
            var samples = new float[129 * 129];
            for (var z = 0; z < 129; z++)
                Array.Copy(core, (offset.y * 128 + z) * size.x + offset.x * 128, samples, z * 129, 129);
            return samples;
        }

        private bool ValidateResetBoundaries(Vector2Int[] chunks, Dictionary<Vector2Int, float[,]> candidates,
            Dictionary<Vector2Int, TerrainData> neighbours)
        {
            const int N = WorldAuthoringDefinition.HEIGHTMAP_RESOLUTION;
            var expectedSize = new Vector3(_provider.Definition.ChunkSize, _provider.Definition.MaxHeight - _provider.Definition.MinHeight,
                _provider.Definition.ChunkSize);
            foreach (var chunk in chunks)
                for (var dz = -1; dz <= 1; dz++)
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        if (dx == 0 && dz == 0) continue;
                        var neighbour = new Vector2Int(chunk.x + dx, chunk.y + dz);
                        if (!_provider.Definition.ContainsChunk(neighbour)) continue;
                        if (EditorUtility.DisplayCancelableProgressBar("Reset terrain heights", $"Checking boundary {chunk} / {neighbour}", 0.9f)) return false;
                        var selected = candidates.TryGetValue(neighbour, out var other);
                        TerrainData data = null;
                        if (!selected)
                        {
                            var scenePath = GetScenePath(neighbour); var dataPath = GetTerrainDataPath(neighbour);
                            if (!IsGenerated(neighbour))
                            {
                                if (File.Exists(scenePath + ".meta") || File.Exists(dataPath + ".meta"))
                                    throw new InvalidDataException($"Orphan metadata for neighbouring chunk {neighbour}.");
                                neighbours[neighbour] = null;
                                continue;
                            }
                            var terrain = GetLoadedTerrain(neighbour);
                            if (terrain == null) throw new InvalidOperationException($"Load generated neighbour {neighbour} before resetting {chunk} to verify its revision.");
                            if (terrain.transform.parent.GetComponent<TerrainTileComponent>().GenerationRevision != _regionalSettings.Revision)
                                throw new InvalidOperationException($"Neighbour {neighbour} is legacy or has a different generation revision; reset of {chunk} is not supported.");
                            data = terrain.terrainData;
                            if (!File.Exists(scenePath) || !File.Exists(scenePath + ".meta") || !File.Exists(dataPath)
                                || !File.Exists(dataPath + ".meta") || data == null || AssetDatabase.LoadAssetAtPath<SceneAsset>(scenePath) == null
                                || !AssetDatabase.GetDependencies(scenePath, false).Contains(dataPath)
                                || data.heightmapResolution != N || !data.size.Equals(expectedSize))
                                throw new InvalidDataException($"Invalid neighbouring scene/data pair or terrain size at {neighbour}.");
                            if (EditorUtility.IsDirty(data)) throw new InvalidOperationException($"Save neighbouring terrain data for {neighbour} before resetting {chunk}.");
                            if (terrain != null) ValidateResetPlacement(neighbour, terrain, terrain.transform.parent.GetComponent<TerrainTileComponent>());
                            neighbours[neighbour] = data;
                        }
                        var x = dx > 0 ? N - 1 : 0; var nx = dx > 0 ? 0 : N - 1;
                        var z = dz > 0 ? N - 1 : 0; var nz = dz > 0 ? 0 : N - 1;
                        float[,] strip = null;
                        if (!selected)
                            strip = dx == 0 ? data.GetHeights(0, nz, N, 1)
                                : dz == 0 ? data.GetHeights(nx, 0, 1, N) : data.GetHeights(nx, nz, 1, 1);
                        var count = dx != 0 && dz != 0 ? 1 : N;
                        for (var i = 0; i < count; i++)
                        {
                            var cx = dx == 0 ? i : x; var cz = dz == 0 ? i : z;
                            var value = selected ? other[dz == 0 ? i : nz, dx == 0 ? i : nx]
                                : strip[dx == 0 ? 0 : dz == 0 ? i : 0, dx == 0 ? i : 0];
                            if (candidates[chunk][cz, cx] != value)
                                throw new InvalidOperationException($"Height boundary mismatch between {chunk} and {neighbour} at sample ({cx}, {cz}); include the neighbour or repair the edge first.");
                        }
                    }
            return true;
        }

        private static void VerifyResetHeights(Vector2Int chunk, TerrainData data, float[,] candidate)
        {
            const int N = WorldAuthoringDefinition.HEIGHTMAP_RESOLUTION;
            var left = data.GetHeights(0, 0, 1, N); var right = data.GetHeights(N - 1, 0, 1, N);
            var bottom = data.GetHeights(0, 0, N, 1); var top = data.GetHeights(0, N - 1, N, 1);
            for (var i = 0; i < N; i++)
                if (left[i, 0] != candidate[i, 0] || right[i, 0] != candidate[i, N - 1]
                    || bottom[0, i] != candidate[0, i] || top[0, i] != candidate[N - 1, i])
                    throw new InvalidDataException($"Native height write did not preserve the boundary of {chunk} at sample {i}.");
            var middle = N / 2;
            if (data.GetHeights(middle, middle, 1, 1)[0, 0] != candidate[middle, middle])
                throw new InvalidDataException($"Native height write did not preserve the interior of {chunk}.");
        }

        /// <summary>Enumerates complete canonical pairs for an explicit reset command.</summary>
        public Vector2Int[] GetGeneratedChunksForReset()
        {
            var scenes = ScanArchiveInventory(SCENE_PATH, true);
            var data = ScanArchiveInventory(TERRAIN_DATA_PATH, false);
            if (!scenes.SetEquals(data))
                throw new InvalidDataException($"Incomplete terrain pairs in '{SCENE_PATH}' and '{TERRAIN_DATA_PATH}'. Restore missing files before archiving.");
            return scenes.OrderBy(c => c.y).ThenBy(c => c.x).ToArray();
        }

        private HashSet<Vector2Int> ScanArchiveInventory(string directory, bool scene)
        {
            var result = new HashSet<Vector2Int>();
            if (File.Exists(directory) || (!Directory.Exists(directory) && File.Exists(directory + ".meta")))
                throw new IOException($"Invalid output path or orphan folder metadata at '{directory}'. Restore or relocate it before archiving.");
            if (!Directory.Exists(directory)) return result;
            if (!File.Exists(directory + ".meta"))
                throw new IOException($"Missing folder metadata for '{directory}'. Restore it before archiving.");
            foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
            {
                var path = entry.Replace('\\', '/');
                if (Directory.Exists(path)) throw new IOException($"Unexpected directory '{path}'. Move it to a safe location before archiving.");
                var meta = path.EndsWith(".meta", StringComparison.Ordinal);
                var primary = meta ? path.Substring(0, path.Length - 5) : path;
                if (!TryParseDisplayPath(primary, scene, out var chunk) || !File.Exists(primary) || !File.Exists(primary + ".meta"))
                    throw new IOException($"Unexpected, noncanonical or orphan file '{path}'. Restore or relocate it before archiving.");
                if (!meta) result.Add(chunk);
            }
            return result;
        }

        /// <summary>Moves the specified generated pairs into a recoverable archive batch.</summary>
        public string ArchiveChunks(IReadOnlyCollection<Vector2Int> chunks, bool resetAll)
        {
            if (chunks == null) throw new ArgumentNullException(nameof(chunks));
            var ordered = chunks.OrderBy(c => c.y).ThenBy(c => c.x).ToArray();
            if (ordered.Distinct().Count() != ordered.Length || (!resetAll && (ordered.Length == 0 || ordered.Length > 64)))
                throw new ArgumentException("Select between one and 64 distinct chunks.", nameof(chunks));
            var batch = $"{ARCHIVE_PATH}/{DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fffffff", CultureInfo.InvariantCulture)}_{Guid.NewGuid():N}";
            var sources = new List<(string path, string destination, string guid)>();
            ValidateArchive(ordered, resetAll, batch, sources);
            if (ordered.Length == 0 && !Directory.Exists(SCENE_PATH) && !Directory.Exists(TERRAIN_DATA_PATH)) return null;

            var previous = SceneManager.GetActiveScene();
            var closed = new List<Vector2Int>();
            var completed = new List<(string from, string to, string guid)>();
            try
            {
                // Admission is repeated immediately before the first mutation.
                var rechecked = new List<(string path, string destination, string guid)>();
                ValidateArchive(ordered, resetAll, batch, rechecked);
                if (!sources.SequenceEqual(rechecked)) throw new IOException("Archive sources changed during admission. Retry the command.");
                EnsureAssetFolder(batch + "/Scenes");
                EnsureAssetFolder(batch + "/TerrainData");
                var targetPaths = new HashSet<string>(ordered.Select(GetScenePath), StringComparer.Ordinal);
                if (previous.isLoaded && targetPaths.Contains(previous.path))
                {
                    for (var i = 0; i < SceneManager.sceneCount; i++)
                    {
                        var other = SceneManager.GetSceneAt(i);
                        if (other.isLoaded && !targetPaths.Contains(other.path))
                        {
                            if (!SceneManager.SetActiveScene(other)) throw new IOException("Could not activate a non-target scene.");
                            break;
                        }
                    }
                }
                foreach (var chunk in ordered)
                {
                    var scene = SceneManager.GetSceneByPath(GetScenePath(chunk));
                    if (!scene.isLoaded) continue;
                    if (scene.isDirty || EditorUtility.IsDirty(GetLoadedTerrain(chunk).terrainData))
                        throw new InvalidOperationException($"Save '{scene.path}' and its terrain data before archiving.");
                    if (!EditorSceneManager.CloseScene(scene, true)) throw new IOException($"Could not close '{scene.path}'.");
                    closed.Add(chunk);
                }
                foreach (var source in sources)
                {
                    if (!File.Exists(source.path) || !File.Exists(source.path + ".meta")
                        || AssetDatabase.AssetPathToGUID(source.path) != source.guid || File.Exists(source.destination)
                        || Directory.Exists(source.destination) || File.Exists(source.destination + ".meta"))
                        throw new IOException($"Archive source or destination changed: '{source.path}' -> '{source.destination}'.");
                }
                foreach (var chunk in ordered)
                    if (EditorUtility.IsDirty(AssetDatabase.LoadAssetAtPath<TerrainData>(GetTerrainDataPath(chunk))))
                        throw new InvalidOperationException($"Terrain data became dirty while closing '{GetScenePath(chunk)}'. Save it before archiving.");
                if (resetAll && !GetGeneratedChunksForReset().SequenceEqual(ordered))
                    throw new IOException("The generated chunk inventory changed while closing scenes.");
                foreach (var source in sources) MoveForArchive(source.path, source.destination, completed);
                foreach (var folder in new[] { SCENE_PATH, TERRAIN_DATA_PATH })
                    if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
                        MoveForArchive(folder, batch + (folder == SCENE_PATH ? "/EmptyScenesFolder" : "/EmptyTerrainDataFolder"), completed);
                if (resetAll && (Directory.Exists(SCENE_PATH) || File.Exists(SCENE_PATH) || File.Exists(SCENE_PATH + ".meta")
                    || Directory.Exists(TERRAIN_DATA_PATH) || File.Exists(TERRAIN_DATA_PATH) || File.Exists(TERRAIN_DATA_PATH + ".meta")))
                    throw new IOException("Active output paths still contain unexpected content.");
            }
            catch (Exception exception)
            {
                var failures = new List<string>();
                for (var i = completed.Count - 1; i >= 0; i--)
                {
                    var move = completed[i];
                    try
                    {
                        var error = AssetDatabase.MoveAsset(move.to, move.from);
                        if (!string.IsNullOrEmpty(error) || AssetDatabase.AssetPathToGUID(move.from) != move.guid
                            || (!File.Exists(move.from) && !Directory.Exists(move.from)) || !File.Exists(move.from + ".meta")
                            || File.Exists(move.to) || Directory.Exists(move.to) || File.Exists(move.to + ".meta"))
                            failures.Add($"'{move.to}' -> '{move.from}': {error}");
                    }
                    catch (Exception rollback) { failures.Add($"'{move.to}' -> '{move.from}': {rollback.Message}"); }
                }
                foreach (var chunk in closed)
                {
                    try
                    {
                        foreach (var path in new[] { GetScenePath(chunk), GetTerrainDataPath(chunk) })
                        {
                            var original = sources.First(source => source.path == path);
                            if (!File.Exists(path) || !File.Exists(path + ".meta") || AssetDatabase.AssetPathToGUID(path) != original.guid)
                                throw new IOException($"Original asset and GUID were not restored: '{path}'.");
                        }
                        var reopened = EditorSceneManager.OpenScene(GetScenePath(chunk), OpenSceneMode.Additive);
                        if (!reopened.isLoaded) throw new IOException("Scene did not reopen.");
                    }
                    catch (Exception reopen) { failures.Add($"Reopen '{GetScenePath(chunk)}': {reopen.Message}"); }
                }
                try
                {
                    var restored = previous.isLoaded ? previous : SceneManager.GetSceneByPath(previous.path);
                    if (restored.isLoaded && !SceneManager.SetActiveScene(restored)) failures.Add($"Restore active scene '{previous.path}'.");
                }
                catch (Exception restore) { failures.Add($"Restore active scene '{previous.path}': {restore.Message}"); }
                throw new IOException($"Archive failed: {exception.Message}. Archive batch: '{batch}'. "
                    + (failures.Count == 0 ? "Completed moves were restored." : $"Manual recovery required: {string.Join("; ", failures)}"), exception);
            }
            try { RefreshNeighbors(); }
            catch (Exception exception) { Debug.LogWarning($"Archive committed at '{batch}', but neighbour refresh failed: {exception.Message}"); }
            return batch;
        }

        private void ValidateArchive(Vector2Int[] chunks, bool resetAll, string batch, List<(string path, string destination, string guid)> sources)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Terrain authoring is unavailable in Play Mode.");
            if (resetAll && !GetGeneratedChunksForReset().SequenceEqual(chunks))
                throw new InvalidOperationException("The generated chunk inventory changed; review and confirm Reset All again.");
            if (Directory.Exists(batch) || File.Exists(batch) || File.Exists(batch + ".meta")) throw new IOException($"Archive destination exists: '{batch}'.");
            var paths = new HashSet<string>(chunks.Select(GetScenePath), StringComparer.Ordinal);
            var targets = new HashSet<TerrainData>();
            var dependenciesByScene = new Dictionary<string, string[]>(StringComparer.Ordinal);
            if (Directory.Exists(SCENE_PATH))
                foreach (var path in Directory.EnumerateFiles(SCENE_PATH, "*.unity", SearchOption.TopDirectoryOnly))
                {
                    var scenePath = path.Replace('\\', '/');
                    dependenciesByScene.Add(scenePath, AssetDatabase.GetDependencies(scenePath, false));
                }
            foreach (var chunk in chunks)
            {
                if (!_provider.Definition.ContainsChunk(chunk) || !IsGenerated(chunk))
                    throw new InvalidOperationException($"Chunk {chunk} is outside the world or is not generated.");
                var scenePath = GetScenePath(chunk); var dataPath = GetTerrainDataPath(chunk);
                var sceneAsset = AssetDatabase.LoadAssetAtPath<SceneAsset>(scenePath);
                var data = AssetDatabase.LoadAssetAtPath<TerrainData>(dataPath);
                foreach (var path in new[] { scenePath, dataPath })
                {
                    var guid = AssetDatabase.AssetPathToGUID(path);
                    var destination = batch + (path == scenePath ? "/Scenes/" : "/TerrainData/") + Path.GetFileName(path);
                    if (!File.Exists(path) || !File.Exists(path + ".meta") || string.IsNullOrEmpty(guid)
                        || File.Exists(destination) || Directory.Exists(destination) || File.Exists(destination + ".meta"))
                        throw new IOException($"Missing source, metadata or GUID, or destination occupied: '{path}' -> '{destination}'.");
                    sources.Add((path, destination, guid));
                }
                if (sceneAsset == null || data == null || !dependenciesByScene.TryGetValue(scenePath, out var dependencies)
                    || !dependencies.Contains(dataPath))
                    throw new InvalidDataException($"Scene '{scenePath}' does not reference its paired terrain data '{dataPath}'.");
                if (EditorBuildSettings.scenes.Any(s => s.path == scenePath)) throw new InvalidOperationException($"Remove '{scenePath}' from build settings before archiving.");
                var loaded = SceneManager.GetSceneByPath(scenePath);
                if ((loaded.isLoaded && (loaded.isDirty || GetLoadedTerrain(chunk).terrainData != data)) || EditorUtility.IsDirty(data))
                    throw new InvalidOperationException($"Save '{scenePath}' and its terrain data before archiving.");
                targets.Add(data);
            }
            foreach (var entry in dependenciesByScene)
                foreach (var chunk in chunks)
                    if (entry.Key != GetScenePath(chunk) && entry.Value.Contains(GetTerrainDataPath(chunk)))
                        throw new InvalidOperationException($"Active scene '{entry.Key}' references terrain data selected for archive.");
            foreach (var folder in new[] { SCENE_PATH, TERRAIN_DATA_PATH })
            {
                if (!Directory.Exists(folder)) continue;
                var removed = new HashSet<string>(sources.Where(source => Path.GetDirectoryName(source.path)?.Replace('\\', '/') == folder)
                    .SelectMany(source => new[] { source.path, source.path + ".meta" }), StringComparer.Ordinal);
                if (Directory.EnumerateFileSystemEntries(folder).All(path => removed.Contains(path.Replace('\\', '/')))
                    && (!File.Exists(folder + ".meta") || string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(folder))))
                    throw new IOException($"Missing or invalid folder metadata for '{folder}'. Restore it before archiving.");
            }
            var otherLoaded = false; var targetLoaded = false;
            for (var i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded) continue;
                if (paths.Contains(scene.path)) { targetLoaded = true; continue; }
                otherLoaded = true;
                foreach (var root in scene.GetRootGameObjects())
                {
                    foreach (var terrain in root.GetComponentsInChildren<Terrain>(true))
                        if (targets.Contains(terrain.terrainData)) throw new InvalidOperationException($"Loaded scene '{scene.path}' references terrain selected for archive.");
                    foreach (var collider in root.GetComponentsInChildren<TerrainCollider>(true))
                        if (targets.Contains(collider.terrainData)) throw new InvalidOperationException($"Loaded scene '{scene.path}' references terrain selected for archive.");
                }
            }
            if (targetLoaded && !otherLoaded) throw new InvalidOperationException("Open another scene before archiving all loaded scenes.");
        }

        private static void MoveForArchive(string from, string to, List<(string from, string to, string guid)> completed)
        {
            var guid = AssetDatabase.AssetPathToGUID(from);
            if (string.IsNullOrEmpty(guid) || File.Exists(to) || Directory.Exists(to) || File.Exists(to + ".meta"))
                throw new IOException($"Cannot archive '{from}' to '{to}'.");
            var error = AssetDatabase.MoveAsset(from, to);
            if (!string.IsNullOrEmpty(error)) throw new IOException($"Move '{from}' to '{to}' failed: {error}");
            completed.Add((from, to, guid));
            if (AssetDatabase.AssetPathToGUID(to) != guid || File.Exists(from) || Directory.Exists(from) || File.Exists(from + ".meta")
                || (!File.Exists(to) && !Directory.Exists(to)) || !File.Exists(to + ".meta"))
                throw new IOException($"Archive move could not be verified: '{from}' -> '{to}'.");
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

        private Terrain CreateTerrain(Vector2Int chunk, Scene scene, float[] samples, out bool ownsData)
        {
            ownsData = false;
            var definition = _provider.Definition;
            var data = new TerrainData { heightmapResolution = WorldAuthoringDefinition.HEIGHTMAP_RESOLUTION,
                size = new Vector3(definition.ChunkSize, definition.MaxHeight - definition.MinHeight, definition.ChunkSize) };
            try
            {
                _resampler.Apply(data, samples);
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
            tile.GenerationRevision = _regionalSettings.Revision;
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
                ValidateLoadedRevision(entry.Value);
                var c = entry.Key;
                var revision = entry.Value.transform.parent.GetComponent<TerrainTileComponent>().GenerationRevision;
                if (!string.IsNullOrEmpty(revision) && _regionalSettings == null)
                {
                    entry.Value.SetNeighbors(null, null, null, null);
                    continue;
                }
                if (!string.IsNullOrEmpty(revision) && revision != _regionalSettings.Revision)
                    throw new InvalidOperationException($"Cannot link terrain {c} without its matching regional profile; recover the profile first.");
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
