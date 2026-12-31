using System;
using System.Collections.Generic;
using Game.Shared.Components;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;

namespace Game.Client.Rendering
{
    /// <summary>
    /// Shows the real terrain of the chunks round the camera, out to a ring of 3 x 3, 5 x 5, 7 x 7 or 9 x 9 chunks, whether
    /// or not the server has their chunk scenes loaded. Each chunk is a visual copy of its scene's Terrain object, made by
    /// TerrainRingBake: the Terrain with its paint, cliff meshes, water, roads and river boulders, without colliders, plants,
    /// talus or grass. Where a chunk's own scene is loaded its terrain is drawn and the copy is hidden, so moving never
    /// leaves a gap. The copies sit under one root that follows the floating origin (world = drawn position +
    /// _NAWorldOffset). The size is kept between sessions; change it on this object in Play Mode or through RingSize.
    /// Client only: nothing is made in batch mode.
    /// </summary>
    [DefaultExecutionOrder(1000)]
    public sealed class TerrainRing : MonoBehaviour
    {
        public enum Size { Three = 3, Five = 5, Seven = 7, Nine = 9 }

        public const string INDEX_ADDRESS = "TerrainRing/Index";       // TerrainRingBake writes these
        public const string CHUNK_ADDRESS = "TerrainRing/C_{0}_{1}";
        public const int INDEX_MAGIC = 0x5254414E;                     // "NATR"
        public const int VERSION = 1;
        public const int MOST_REACH = 4;                               // chunks out from the camera's chunk at Size.Nine
        private const string SIZE_PREF = "NinthAge.TerrainRing.Size";
        private const float WORLD_OFFSET = FarTerrain.WORLD_OFFSET;    // chunk (x, z) covers WORLD_OFFSET + 256 x .. + 256
        private const int CHUNK_METRES = 256;
        private const int MOST_LOADING = 2;                            // copies being loaded at once
        private const int KEEP_MARGIN = 1;                             // chunks past the ring a copy is kept before release

        private static readonly int WORLD_OFFSET_ID = Shader.PropertyToID("_NAWorldOffset");
        private static readonly HashSet<Terrain> VISUAL = new();

        [SerializeField] private Size _size = Size.Nine;

        private sealed class Copy
        {
            public AsyncOperationHandle<GameObject> Handle;
            public GameObject Instance;
            public Terrain Terrain;
            public bool Released;
        }

        private readonly Dictionary<(int, int), Copy> _copies = new();
        private readonly HashSet<(int, int)> _available = new();
        private readonly HashSet<(int, int)> _real = new();
        private readonly List<(int, int)> _scratch = new();
        private AsyncOperationHandle<TextAsset> _indexHandle;
        private Transform _root;
        private bool _started, _failed;
        private int _loading;
        private Size _applied;

        /// <summary>The ring, once it is running.</summary>
        public static TerrainRing Current { get; private set; }

        /// <summary>The ring's size in chunks per side: 3, 5, 7 or 9. Kept between sessions.</summary>
        public static Size RingSize
        {
            get => Current != null ? Current._size : Stored();
            set
            {
                PlayerPrefs.SetInt(SIZE_PREF, (int)value);
                if (Current != null) Current._size = value;
            }
        }

        /// <summary>Whether a terrain is one of the ring's copies rather than a loaded chunk scene's own.</summary>
        public static bool IsVisual(Terrain terrain) => terrain != null && VISUAL.Contains(terrain);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            if (Application.isBatchMode) return;
            var host = new GameObject("Terrain Ring");
            DontDestroyOnLoad(host);
            host.AddComponent<TerrainRing>();
        }

        private static Size Stored()
        {
            var stored = PlayerPrefs.GetInt(SIZE_PREF, (int)Size.Nine);
            return Enum.IsDefined(typeof(Size), stored) ? (Size)stored : Size.Nine;
        }

        private void Awake()
        {
            Current = this;
            _size = Stored();
            _applied = _size;
            _root = new GameObject("Terrain Ring Chunks").transform;
            _root.SetParent(transform, false);
        }

        private void Start() => _indexHandle = Addressables.LoadAssetAsync<TextAsset>(INDEX_ADDRESS);

        private void OnValidate()
        {
            if (!Application.isPlaying || Current != this || _size == _applied) return;
            PlayerPrefs.SetInt(SIZE_PREF, (int)_size);
        }

        private void OnDestroy()
        {
            foreach (var copy in _copies.Values) Release(copy);
            _copies.Clear();
            if (_indexHandle.IsValid()) Addressables.Release(_indexHandle);
            if (Current == this) Current = null;
        }

        private void LateUpdate()
        {
            if (_failed) return;
            if (!_started && !TryStart()) return;
            var camera = Camera.main;
            if (camera == null) return;
            if (_size != _applied)
            {
                _applied = _size;
                Debug.Log($"[TerrainRing] Showing {(int)_size} x {(int)_size} chunks of terrain.");
            }

            // The copies keep their world places; the root takes the floating origin off them.
            Vector3 origin = Shader.GetGlobalVector(WORLD_OFFSET_ID);
            _root.localPosition = -origin;
            var position = camera.transform.position;
            int cx = Mathf.FloorToInt((position.x + origin.x - WORLD_OFFSET) / CHUNK_METRES);
            int cz = Mathf.FloorToInt((position.z + origin.z - WORLD_OFFSET) / CHUNK_METRES);
            var reach = ((int)_size - 1) / 2;

            // Copies past the ring go.
            _scratch.Clear();
            foreach (var key in _copies.Keys)
                if (Math.Max(Math.Abs(key.Item1 - cx), Math.Abs(key.Item2 - cz)) > reach + KEEP_MARGIN) _scratch.Add(key);
            foreach (var key in _scratch)
            {
                Release(_copies[key]);
                _copies.Remove(key);
            }

            // Missing ones load, nearest first.
            while (_loading < MOST_LOADING)
            {
                var best = (int.MinValue, int.MinValue);
                var bestDistance = int.MaxValue;
                for (var z = cz - reach; z <= cz + reach; z++)
                    for (var x = cx - reach; x <= cx + reach; x++)
                    {
                        if (_copies.ContainsKey((x, z)) || !_available.Contains((x, z))) continue;
                        var distance = (x - cx) * (x - cx) + (z - cz) * (z - cz);
                        if (distance < bestDistance)
                        {
                            bestDistance = distance;
                            best = (x, z);
                        }
                    }
                if (bestDistance == int.MaxValue) break;
                Load(best);
            }

            // A chunk whose own scene is loaded shows its own terrain; its copy is hidden until the scene goes.
            _real.Clear();
            foreach (var terrain in Terrain.activeTerrains)
                if (terrain != null && !VISUAL.Contains(terrain) && terrain.TryGetComponent<TerrainTileComponent>(out var tile))
                    _real.Add((tile.TileX, tile.TileZ));
            foreach (var pair in _copies)
            {
                var copy = pair.Value;
                if (copy.Instance == null) continue;
                var show = !_real.Contains(pair.Key);
                if (copy.Instance.activeSelf != show) copy.Instance.SetActive(show);
            }
        }

        // Reads the index (the chunks that have a copy) once it has loaded.
        private bool TryStart()
        {
            if (!_indexHandle.IsValid() || !_indexHandle.IsDone) return false;
            var index = _indexHandle.Status == AsyncOperationStatus.Succeeded ? _indexHandle.Result : null;
            var bytes = index != null ? index.bytes : null;
            if (bytes == null || bytes.Length < 12 || BitConverter.ToInt32(bytes, 0) != INDEX_MAGIC || BitConverter.ToInt32(bytes, 4) != VERSION)
            {
                Debug.LogWarning("[TerrainRing] No visual terrain: bake it with Window > Terrain Far > Bake Visual Terrain and build Addressables.");
                _failed = true;
                return false;
            }
            var count = BitConverter.ToInt32(bytes, 8);
            for (var i = 0; i < count && 12 + 8 * i + 8 <= bytes.Length; i++)
                _available.Add((BitConverter.ToInt32(bytes, 12 + 8 * i), BitConverter.ToInt32(bytes, 16 + 8 * i)));
            _started = true;
            return true;
        }

        private void Load((int, int) key)
        {
            var copy = new Copy();
            _copies[key] = copy;
            _loading++;
            copy.Handle = Addressables.InstantiateAsync(string.Format(CHUNK_ADDRESS, key.Item1, key.Item2), _root, false);
            copy.Handle.Completed += handle =>
            {
                _loading--;
                if (handle.Status != AsyncOperationStatus.Succeeded || handle.Result == null)
                {
                    Debug.LogWarning($"[TerrainRing] Chunk {key.Item1}, {key.Item2} could not be loaded.");
                    return;
                }
                if (copy.Released)
                {
                    Addressables.ReleaseInstance(handle);
                    return;
                }
                copy.Instance = handle.Result;
                copy.Terrain = copy.Instance.GetComponent<Terrain>();
                if (copy.Terrain != null) VISUAL.Add(copy.Terrain);
                if (_real.Contains(key)) copy.Instance.SetActive(false);
            };
        }

        private static void Release(Copy copy)
        {
            copy.Released = true;
            if (copy.Terrain != null) VISUAL.Remove(copy.Terrain);
            if (copy.Instance != null) Addressables.ReleaseInstance(copy.Handle);
            copy.Instance = null;
            copy.Terrain = null;
        }
    }
}
