using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// The exported ground as it is without water, terrain edits included, read from the tiles' assets: no scene has to be open.
    /// Rivers find their way over it. Read tiles are kept until <see cref="Forget"/>.
    /// </summary>
    internal sealed class WaterGround
    {
        private const int R = TerrainChunkExport.HEIGHTMAP_RESOLUTION;
        private const int CHUNK = TerrainChunkExport.CHUNK_METRES;
        private const int KEPT_TILES = 512;       // 135 MB
        private const float LOOK_STEP = 2f;       // metres between the places a ray is tested at
        private const float LOOK_FAR = 6000f;

        private const float AREA_REACH = 16f;     // metres around a place in which the World Editor's river is looked for

        private readonly Dictionary<(int, int), float[,]> _tiles = new();
        private readonly Dictionary<(int, int), byte[]> _areas = new();
        private readonly float _baseY, _range;
        private readonly bool _withoutRoads;

        /// <summary>World Y of the sea, or NaN when no export has recorded it yet.</summary>
        internal float Sea { get; }

        /// <summary>World Y of the highest ground the export can hold.</summary>
        internal float Top => _baseY + _range;

        private WaterGround(float baseY, float range, float sea, bool withoutRoads)
        {
            _withoutRoads = withoutRoads;
            _baseY = baseY;
            _range = range;
            Sea = sea;
        }

        /// <summary>
        /// The ground of the current export, or null when nothing is exported. Rivers take it with the roads on it; with
        /// <paramref name="withoutRoads"/> it is as it was before those too, which is what roads themselves are laid over.
        /// </summary>
        internal static WaterGround Open(bool withoutRoads = false)
            => TerrainChunkExport.TryReadHeightRange(out var baseY, out var range) ? new WaterGround(baseY, range, TerrainChunkExport.ReadSeaLevel(), withoutRoads) : null;

        /// <summary>Reads every tile again when it is next needed.</summary>
        internal void Forget()
        {
            _tiles.Clear();
            _areas.Clear();
        }

        /// <summary>Reads the tile under a terrain again when it is next needed.</summary>
        internal void Forget(Terrain terrain)
        {
            var corner = terrain.transform.position;
            var tile = (Mathf.RoundToInt(corner.x / CHUNK + 0.5f), Mathf.RoundToInt(corner.z / CHUNK + 0.5f));
            _tiles.Remove(tile);
            _areas.Remove(tile);
        }

        /// <summary>The ground's world Y at a world X and Z; false where no tile is exported.</summary>
        internal bool Height(float x, float z, out float height)
        {
            height = 0f;
            float left = x / CHUNK + 0.5f, near = z / CHUNK + 0.5f;
            int tx = Mathf.FloorToInt(left), tz = Mathf.FloorToInt(near);
            var tile = Tile(tx, tz);
            if (tile == null) return false;
            float u = (left - tx) * CHUNK, v = (near - tz) * CHUNK;
            int j = Mathf.Min((int)u, R - 2), k = Mathf.Min((int)v, R - 2);
            u -= j;
            v -= k;
            height = _baseY + _range * Mathf.Lerp(Mathf.Lerp(tile[k, j], tile[k, j + 1], u), Mathf.Lerp(tile[k + 1, j], tile[k + 1, j + 1], u), v);
            return true;
        }

        /// <summary>
        /// The square kilometres of land that drain through a place or one close by, as the World Editor worked out for painting
        /// (TerrainRuleBake); NaN where the export has no such map. It counts no further than 100.
        /// </summary>
        internal float Drainage(Vector2 place)
        {
            var most = -1;
            const int STEPS = 4;
            for (var dz = -STEPS; dz <= STEPS; dz++)
                for (var dx = -STEPS; dx <= STEPS; dx++)
                {
                    float left = (place.x + dx * AREA_REACH / STEPS) / CHUNK + 0.5f, near = (place.y + dz * AREA_REACH / STEPS) / CHUNK + 0.5f;
                    int tx = Mathf.FloorToInt(left), tz = Mathf.FloorToInt(near);
                    if (Tile(tx, tz) == null || !_areas.TryGetValue((tx, tz), out var areas)) continue;
                    var side = Mathf.RoundToInt(Mathf.Sqrt(areas.Length));
                    most = Mathf.Max(most, areas[Mathf.RoundToInt((near - tz) * (side - 1)) * side + Mathf.RoundToInt((left - tx) * (side - 1))]);
                }
            return most < 0 ? float.NaN : Mathf.Pow(10f, most * 8f / 255f - 6f);   // the map holds the logarithm of square metres, over 8
        }

        /// <summary>Where a ray first goes below the exported ground; false when it doesn't.</summary>
        internal bool Look(Ray ray, out Vector3 hit)
        {
            var over = false;
            for (var far = 0f; far < LOOK_FAR; far += LOOK_STEP)
            {
                hit = ray.GetPoint(far);
                if (!Height(hit.x, hit.z, out var ground)) { over = false; continue; }
                if (hit.y > ground) { over = true; continue; }
                if (!over) continue;   // it came up from under the ground, or in at the side of a tile
                float a = far - LOOK_STEP, b = far;
                for (var i = 0; i < 12; i++)
                {
                    var middle = 0.5f * (a + b);
                    var at = ray.GetPoint(middle);
                    if (Height(at.x, at.z, out ground) && at.y <= ground) b = middle; else a = middle;
                }
                hit = ray.GetPoint(b);
                return true;
            }
            hit = default;
            return false;
        }

        private float[,] Tile(int x, int z)
        {
            if (_tiles.TryGetValue((x, z), out var heights)) return heights;
            if (_tiles.Count >= KEPT_TILES) Forget();
            var path = TerrainChunkExport.DataPath(x, z);
            var held = AssetDatabase.IsMainAssetAtPathLoaded(path);
            var data = AssetDatabase.LoadAssetAtPath<TerrainData>(path);
            if (data != null && data.heightmapResolution == R && Mathf.Approximately(data.size.y, _range)) heights = _withoutRoads ? TerrainTileRoad.Ground(data) : TerrainTileShore.Before(data);
            if (data != null)
                foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(path))
                {
                    if (heights != null && asset is Texture2D { name: TerrainChunkExport.FIELDS_NAME, isReadable: true, format: TextureFormat.RGBA32 } fields && fields.width == fields.height)
                    {
                        var texels = fields.GetPixelData<byte>(0);
                        var areas = _areas[(x, z)] = new byte[fields.width * fields.width];
                        for (var i = 0; i < areas.Length; i++) areas[i] = texels[4 * i];
                    }
                    // A route may cross hundreds of tiles: don't leave the ones nobody else uses in memory.
                    if (!held && asset != null && !EditorUtility.IsDirty(asset)) Resources.UnloadAsset(asset);
                }
            return _tiles[(x, z)] = heights;
        }
    }
}
