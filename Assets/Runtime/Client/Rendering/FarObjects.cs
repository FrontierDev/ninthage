using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Game.Shared.Components;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.Rendering;
using UnityEngine.ResourceManagement.AsyncOperations;

namespace Game.Client.Rendering
{
    /// <summary>
    /// Draws the trees and large rocks beyond the loaded chunk scenes as impostors, out to RANGE metres, from what
    /// FarObjectsBake wrote (World_Far Addressables group): one tile file per km² listing every placed tree or rock of 3 m
    /// or more (place, prototype, scale), and one impostor per prototype, 64 views over the upper hemisphere (8 x 8,
    /// hemi-octahedral) of its albedo and normal, in two texture arrays on the material. Nothing is drawn inside a loaded
    /// chunk, where the real trees and rocks are. Beyond THIN_FROM metres a share (THIN_FROM / d)² of them is kept, each
    /// grown by up to MOST_GROWTH so forests stay closed. The kept set is rebuilt on a worker thread when the camera has
    /// moved REBUILD_METRES or the loaded chunks change, and drawn in one instanced call of a single quad; the shader
    /// stands each one on the far ground (the far terrain's own heights), faces it to the camera and blends the four
    /// nearest views. Client only: nothing is made in batch mode.
    /// </summary>
    public sealed class FarObjects : MonoBehaviour
    {
        private const string INDEX_ADDRESS = "FarObjects/Index";        // FarObjectsBake.INDEX_ADDRESS
        private const string MATERIAL_ADDRESS = "FarObjects/Material";  // FarObjectsBake.MATERIAL_ADDRESS
        private const string TILE_ADDRESS = "FarObjects/T_{0}_{1}";     // FarObjectsBake.TILE_ADDRESS
        private const int INDEX_MAGIC = 0x58424F46, TILE_MAGIC = 0x4A424F46, VERSION = 1;   // FarObjectsBake
        private const int HEADER_BYTES = 5 * sizeof(int);
        private const int RECORD_BYTES = 8;
        private const float POSITION_STEPS = 64f;      // tile-local metres to the stored ushort (FarObjectsBake)
        private const float SCALE_STEPS = 4096f;       // scale to the stored ushort (FarObjectsBake)
        private const int TILE_METRES = 1024;          // FarObjectsBake.TILE_METRES (= a level 0 far terrain tile)
        private const float WORLD_OFFSET = FarTerrain.WORLD_OFFSET;
        private const int CHUNK_METRES = 256;
        public const float RANGE = 4000f;
        private const float THIN_FROM = 2000f;
        private const float MOST_GROWTH = 2f;
        private const float REBUILD_METRES = 64f;
        private const int MAX_INSTANCES = 1 << 18;

        private static readonly int OBJECTS_ID = Shader.PropertyToID("_FarObjects");
        private static readonly int PROTOS_ID = Shader.PropertyToID("_FarProtos");
        private static readonly int RANGE_ID = Shader.PropertyToID("_FarObjectRange");
        private static readonly int WORLD_OFFSET_ID = Shader.PropertyToID("_NAWorldOffset");   // ClientPositionManager's floating origin

        // One loaded tile: its objects in world metres, read once and never changed (the worker reads them).
        private sealed class Tile
        {
            public float[] X, Z, Scale;
            public ushort[] Proto;
        }

        private struct Instance   // _FarObjects, 16 bytes: x, z, scale, prototype | seed << 16
        {
            public float X, Z, Scale;
            public uint ProtoSeed;
        }

        private readonly Dictionary<(int, int), Tile> _tiles = new();
        private readonly Dictionary<(int, int), AsyncOperationHandle<TextAsset>> _loads = new();
        private readonly HashSet<(int, int)> _present = new();
        private readonly HashSet<(int, int)> _loadedChunks = new();
        private readonly List<(int, int)> _scratch = new();
        private AsyncOperationHandle<TextAsset> _indexHandle;
        private AsyncOperationHandle<Material> _materialHandle;
        private Material _material;
        private Mesh _quad;
        private GraphicsBuffer _instances, _protos;
        private MaterialPropertyBlock _properties;
        private Task<Instance[]> _building;
        private int _count;
        private Vector2 _builtEye = new(float.MaxValue, float.MaxValue);
        private bool _dirty, _started, _failed;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            if (Application.isBatchMode) return;
            var host = new GameObject("Far Objects");
            DontDestroyOnLoad(host);
            host.AddComponent<FarObjects>();
        }

        private void Start()
        {
            _indexHandle = Addressables.LoadAssetAsync<TextAsset>(INDEX_ADDRESS);
            _materialHandle = Addressables.LoadAssetAsync<Material>(MATERIAL_ADDRESS);
        }

        private void OnDestroy()
        {
            foreach (var handle in _loads.Values)
                if (handle.IsValid()) Addressables.Release(handle);
            _loads.Clear();
            if (_indexHandle.IsValid()) Addressables.Release(_indexHandle);
            if (_materialHandle.IsValid()) Addressables.Release(_materialHandle);
            _instances?.Release();
            _protos?.Release();
            if (_quad != null) Destroy(_quad);
        }

        private void Update()
        {
            if (_failed) return;
            if (!_started && !TryStart()) return;
            var camera = Camera.main;
            if (camera == null) return;
            // Objects are kept in world metres; the camera's world place is its position plus the floating origin.
            var position = camera.transform.position;
            Vector3 origin = Shader.GetGlobalVector(WORLD_OFFSET_ID);
            var eye = new Vector2(position.x + origin.x, position.z + origin.z);

            RequestTiles(eye);
            UpdateTiles();
            if (LoadedChunksChanged()) _dirty = true;
            if ((eye - _builtEye).sqrMagnitude > REBUILD_METRES * REBUILD_METRES) _dirty = true;

            if (_building != null && _building.IsCompleted)
            {
                var built = _building.Status == TaskStatus.RanToCompletion ? _building.Result : null;
                _building = null;
                if (built != null) Upload(built);
            }
            if (_dirty && _building == null)
            {
                _dirty = false;
                _builtEye = eye;
                var tiles = new List<Tile>(_tiles.Values);
                var chunks = new HashSet<(int, int)>(_loadedChunks);
                _building = Task.Run(() => Build(tiles, chunks, eye));
            }

            if (_count == 0) return;
            var far = FarTerrain.Current;
            if (far == null || !far.Share(_properties)) return;   // the far ground's heights place every object
            _properties.SetBuffer(OBJECTS_ID, _instances);
            _properties.SetBuffer(PROTOS_ID, _protos);
            _properties.SetVector(RANGE_ID, new Vector4(RANGE, 0.85f * RANGE, 0f, 0f));
            var parameters = new RenderParams(_material)
            {
                worldBounds = new Bounds(position, new Vector3(2f * RANGE, 20000f, 2f * RANGE)),
                shadowCastingMode = ShadowCastingMode.Off,
                receiveShadows = false,
                matProps = _properties,
                layer = gameObject.layer
            };
            Graphics.RenderMeshPrimitives(parameters, _quad, 0, _count);
        }

        // Reads the index and makes the quad and buffers once the index and the material have loaded.
        private bool TryStart()
        {
            if (!_indexHandle.IsDone || !_materialHandle.IsDone) return false;
            if (_indexHandle.Status != AsyncOperationStatus.Succeeded || _materialHandle.Status != AsyncOperationStatus.Succeeded
                || !ReadIndex(_indexHandle.Result.bytes))
            {
                Debug.LogWarning("[FarObjects] No far objects: bake them with Window > Terrain Far > Bake Far Objects and build Addressables.");
                _failed = true;
                return false;
            }
            Addressables.Release(_indexHandle);
            _material = _materialHandle.Result;
            _quad = new Mesh { name = "Far Object Quad", hideFlags = HideFlags.DontSave };
            _quad.SetVertices(new[] { new Vector3(-1f, -1f, 0f), new Vector3(1f, -1f, 0f), new Vector3(-1f, 1f, 0f), new Vector3(1f, 1f, 0f) });
            _quad.SetIndices(new[] { 0, 2, 1, 1, 2, 3 }, MeshTopology.Triangles, 0, false);
            _quad.bounds = new Bounds(Vector3.zero, Vector3.one * 1e6f);
            _properties = new MaterialPropertyBlock();
            _started = true;
            return true;
        }

        // INDEX_MAGIC, VERSION, prototype count (ints); per prototype radius, centre x, y, z (floats, metres at scale 1);
        // tile count; per tile x, y, object count (ints).
        private bool ReadIndex(byte[] bytes)
        {
            if (bytes.Length < 16 || BitConverter.ToInt32(bytes, 0) != INDEX_MAGIC || BitConverter.ToInt32(bytes, 4) != VERSION) return false;
            var protos = BitConverter.ToInt32(bytes, 8);
            var offset = 12;
            if (protos <= 0 || bytes.Length < offset + protos * 16 + 4) return false;
            var table = new Vector4[protos];
            for (var i = 0; i < protos; i++, offset += 16)
                table[i] = new Vector4(BitConverter.ToSingle(bytes, offset), BitConverter.ToSingle(bytes, offset + 4),
                    BitConverter.ToSingle(bytes, offset + 8), BitConverter.ToSingle(bytes, offset + 12));
            var tiles = BitConverter.ToInt32(bytes, offset);
            offset += 4;
            for (var i = 0; i < tiles && offset + 12 <= bytes.Length; i++, offset += 12)
                _present.Add((BitConverter.ToInt32(bytes, offset), BitConverter.ToInt32(bytes, offset + 4)));
            _protos = new GraphicsBuffer(GraphicsBuffer.Target.Structured, protos, 16);
            _protos.SetData(table);
            return true;
        }

        // Starts loading the tiles within RANGE and drops the ones well past it.
        private void RequestTiles(Vector2 eye)
        {
            int x0 = Mathf.FloorToInt((eye.x - RANGE - WORLD_OFFSET) / TILE_METRES), x1 = Mathf.FloorToInt((eye.x + RANGE - WORLD_OFFSET) / TILE_METRES);
            int z0 = Mathf.FloorToInt((eye.y - RANGE - WORLD_OFFSET) / TILE_METRES), z1 = Mathf.FloorToInt((eye.y + RANGE - WORLD_OFFSET) / TILE_METRES);
            for (var tz = z0; tz <= z1; tz++)
                for (var tx = x0; tx <= x1; tx++)
                {
                    var key = (tx, tz);
                    if (!_present.Contains(key) || _tiles.ContainsKey(key) || _loads.ContainsKey(key)) continue;
                    if (TileDistance(eye, tx, tz) < RANGE) _loads[key] = Addressables.LoadAssetAsync<TextAsset>(string.Format(TILE_ADDRESS, tx, tz));
                }
            _scratch.Clear();
            foreach (var key in _tiles.Keys)
                if (TileDistance(eye, key.Item1, key.Item2) > RANGE + TILE_METRES) _scratch.Add(key);
            foreach (var key in _scratch)
            {
                _tiles.Remove(key);
                _dirty = true;
            }
        }

        private static float TileDistance(Vector2 eye, int tx, int tz)
        {
            float x = tx * TILE_METRES + WORLD_OFFSET, z = tz * TILE_METRES + WORLD_OFFSET;
            var dx = Mathf.Max(0f, Mathf.Max(x - eye.x, eye.x - (x + TILE_METRES)));
            var dz = Mathf.Max(0f, Mathf.Max(z - eye.y, eye.y - (z + TILE_METRES)));
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        // Header: TILE_MAGIC, VERSION, tx, ty, count (ints); then count records of ushort x, z (tile-local metres x
        // POSITION_STEPS), prototype, scale (x SCALE_STEPS).
        private void UpdateTiles()
        {
            _scratch.Clear();
            foreach (var (key, handle) in _loads)
            {
                if (!handle.IsDone) continue;
                _scratch.Add(key);
                Tile tile = null;
                if (handle.Status == AsyncOperationStatus.Succeeded)
                {
                    var bytes = handle.Result.bytes;
                    if (bytes.Length >= HEADER_BYTES && BitConverter.ToInt32(bytes, 0) == TILE_MAGIC && BitConverter.ToInt32(bytes, 4) == VERSION)
                    {
                        var count = BitConverter.ToInt32(bytes, 16);
                        if (count >= 0 && bytes.Length == HEADER_BYTES + count * RECORD_BYTES)
                        {
                            float ox = key.Item1 * TILE_METRES + WORLD_OFFSET, oz = key.Item2 * TILE_METRES + WORLD_OFFSET;
                            tile = new Tile { X = new float[count], Z = new float[count], Scale = new float[count], Proto = new ushort[count] };
                            for (int i = 0, at = HEADER_BYTES; i < count; i++, at += RECORD_BYTES)
                            {
                                tile.X[i] = ox + BitConverter.ToUInt16(bytes, at) / POSITION_STEPS;
                                tile.Z[i] = oz + BitConverter.ToUInt16(bytes, at + 2) / POSITION_STEPS;
                                tile.Proto[i] = BitConverter.ToUInt16(bytes, at + 4);
                                tile.Scale[i] = BitConverter.ToUInt16(bytes, at + 6) / SCALE_STEPS;
                            }
                        }
                    }
                }
                if (tile == null)
                {
                    Debug.LogWarning($"[FarObjects] Far object tile {key} did not load.");
                    _present.Remove(key);
                }
                else
                {
                    _tiles[key] = tile;
                    _dirty = true;
                }
                Addressables.Release(handle);
            }
            foreach (var key in _scratch) _loads.Remove(key);
        }

        // Which chunks have their scene's terrain (and so their real trees and rocks) loaded. The terrain ring's copies
        // have no trees or rocks, so they don't count. True when that changed.
        private bool LoadedChunksChanged()
        {
            _scratch.Clear();
            foreach (var terrain in Terrain.activeTerrains)
                if (terrain != null && !TerrainRing.IsVisual(terrain) && terrain.TryGetComponent<TerrainTileComponent>(out var tile))
                    _scratch.Add((tile.TileX, tile.TileZ));
            var changed = _scratch.Count != _loadedChunks.Count;
            if (!changed)
                foreach (var key in _scratch)
                    if (!_loadedChunks.Contains(key))
                    {
                        changed = true;
                        break;
                    }
            if (!changed) return false;
            _loadedChunks.Clear();
            foreach (var key in _scratch) _loadedChunks.Add(key);
            return true;
        }

        // On a worker thread: the objects to draw, nearest kept whole, farther ones thinned and grown.
        private static Instance[] Build(List<Tile> tiles, HashSet<(int, int)> loadedChunks, Vector2 eye)
        {
            var kept = new List<Instance>(1 << 14);
            foreach (var tile in tiles)
                for (var i = 0; i < tile.X.Length && kept.Count < MAX_INSTANCES; i++)
                {
                    float x = tile.X[i], z = tile.Z[i];
                    float dx = x - eye.x, dz = z - eye.y;
                    var d = Mathf.Sqrt(dx * dx + dz * dz);
                    if (d > RANGE) continue;
                    var chunk = (Mathf.FloorToInt((x - WORLD_OFFSET) / CHUNK_METRES), Mathf.FloorToInt((z - WORLD_OFFSET) / CHUNK_METRES));
                    if (loadedChunks.Contains(chunk)) continue;
                    var seed = Hash(x, z);
                    var growth = 1f;
                    if (d > THIN_FROM)
                    {
                        var keep = THIN_FROM / d * (THIN_FROM / d);
                        if ((seed & 0xFFFF) / 65536f > keep) continue;
                        growth = Mathf.Min(MOST_GROWTH, 1f / Mathf.Sqrt(keep));
                    }
                    kept.Add(new Instance { X = x, Z = z, Scale = tile.Scale[i] * growth, ProtoSeed = tile.Proto[i] | (seed >> 16 << 16) });
                }
            return kept.ToArray();
        }

        private void Upload(Instance[] built)
        {
            _count = built.Length;
            if (_count == 0) return;
            if (_instances == null || _instances.count < _count)
            {
                _instances?.Release();
                _instances = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.Min(MAX_INSTANCES, Mathf.NextPowerOfTwo(_count)), 16);
            }
            _instances.SetData(built, 0, 0, _count);
        }

        // A number from a place that stays the same from run to run (and between the CPU thinning and the shader's yaw).
        private static uint Hash(float x, float z)
        {
            var h = (uint)Mathf.RoundToInt(x * 16f) * 0x8DA6B343u ^ (uint)Mathf.RoundToInt(z * 16f) * 0xD8163841u;
            h ^= h >> 15;
            h *= 0x2C1B3C6Du;
            h ^= h >> 12;
            h *= 0x297A2D39u;
            return h ^ (h >> 15);
        }
    }
}
