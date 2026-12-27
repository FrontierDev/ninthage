using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Client.Rendering
{
    /// <summary>
    /// The terrain's height over 8 km round a camera, as a small float texture for the cloud shadow cookie (globals
    /// _NAGroundHeight and _NAGroundHeightRect), so that cloud below a place casts no shadow on it: valleys under the deck are
    /// shaded and peaks above it are in sun. Filled a few rows a frame from Terrain.SampleHeight, again when the camera has
    /// moved a kilometre, and every so often for terrain tiles that load or unload.
    /// </summary>
    internal sealed class GroundHeightMap : IDisposable
    {
        private const int SIZE = 128;
        private const float WORLD_SIZE = 8000f;
        private const float REFILL_DISTANCE = 1000f;
        private const float REFILL_SECONDS = 15f;
        private const int ROWS_PER_FRAME = 8;
        private const float NO_GROUND = -10000f;

        private static readonly int TEXTURE_ID = Shader.PropertyToID("_NAGroundHeight");
        private static readonly int RECT_ID = Shader.PropertyToID("_NAGroundHeightRect");

        private readonly Texture2D _texture;
        private readonly float[] _heights = new float[SIZE * SIZE];
        private readonly List<Terrain> _terrains = new();
        private Vector2 _fillingCorner, _publishedCorner;
        private int _row = -1;   // the next row to fill, or -1 between fills
        private bool _valid;
        private float _nextRefill;

        public GroundHeightMap()
        {
            _texture = new Texture2D(SIZE, SIZE, TextureFormat.RFloat, false, true)
            {
                name = "Ground Height Map",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.DontSave
            };
        }

        /// <summary>Fills the next rows round the camera, and publishes the map once a fill is complete.</summary>
        public void Update(Vector3 camera)
        {
            if (_row < 0)
            {
                var centre = new Vector2(camera.x, camera.z);
                var publishedCentre = _publishedCorner + Vector2.one * (WORLD_SIZE * 0.5f);
                if (_valid && Vector2.Distance(centre, publishedCentre) < REFILL_DISTANCE && Time.unscaledTime < _nextRefill)
                    return;
                _fillingCorner = centre - Vector2.one * (WORLD_SIZE * 0.5f);
                _row = 0;
                Terrain.GetActiveTerrains(_terrains);
            }

            // Samples sit at texel centres, so the texture's own coordinates map straight onto the world.
            const float texel = WORLD_SIZE / SIZE;
            var end = Mathf.Min(SIZE, _row + ROWS_PER_FRAME);
            for (; _row < end; _row++)
            {
                var z = _fillingCorner.y + (_row + 0.5f) * texel;
                for (var x = 0; x < SIZE; x++)
                    _heights[_row * SIZE + x] = HeightAt(_fillingCorner.x + (x + 0.5f) * texel, z);
            }
            if (_row < SIZE)
                return;

            _texture.SetPixelData(_heights, 0);
            _texture.Apply(false);
            _publishedCorner = _fillingCorner;
            _valid = true;
            _row = -1;
            _nextRefill = Time.unscaledTime + REFILL_SECONDS;
            Shader.SetGlobalTexture(TEXTURE_ID, _texture);
            Shader.SetGlobalVector(RECT_ID, new Vector4(_publishedCorner.x, _publishedCorner.y, WORLD_SIZE, 1f));
        }

        public void Dispose()
        {
            Shader.SetGlobalVector(RECT_ID, Vector4.zero);
            UnityEngine.Object.Destroy(_texture);
        }

        private float HeightAt(float x, float z)
        {
            var position = new Vector3(x, 0f, z);
            foreach (var terrain in _terrains)
            {
                if (terrain == null)
                    continue;
                var data = terrain.terrainData;
                var local = position - terrain.transform.position;
                if (data != null && local.x >= 0f && local.z >= 0f && local.x < data.size.x && local.z < data.size.z)
                    return terrain.transform.position.y + terrain.SampleHeight(position);
            }
            return NO_GROUND;
        }
    }
}
