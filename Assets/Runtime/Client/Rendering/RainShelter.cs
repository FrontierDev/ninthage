using System;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;

namespace Game.Client.Rendering
{
    /// <summary>
    /// Where rain falling round the camera first hits something: roofs, rocks, the ground and anything else with a collider.
    /// A grid of downward raycasts runs as one batch job and is read a frame later, then published as _NARainShelter and
    /// _NARainShelterRect for the weather particles: rain and snow stop there and splashes land on it. R is the height,
    /// G 1 where the cast hit a terrain (so a splash there may fall into grass) and 0 on anything else.
    /// </summary>
    internal sealed class RainShelter : IDisposable
    {
        private const int CELLS = 24;
        private const float CELL_SIZE = 0.875f;   // 21 m across: a little more than the rain box
        private const float CAST_FROM_ABOVE = 30f, CAST_LENGTH = 45f;
        private const float NO_SHELTER = -100000f;

        private static readonly int TEXTURE_ID = Shader.PropertyToID("_NARainShelter");
        private static readonly int RECT_ID = Shader.PropertyToID("_NARainShelterRect");

        private readonly Texture2D _texture;
        private readonly Vector2[] _heights = new Vector2[CELLS * CELLS];
        private NativeArray<RaycastCommand> _commands;
        private NativeArray<RaycastHit> _hits;
        private JobHandle _job;
        private bool _scheduled;
        private Vector2 _jobCorner;

        public RainShelter()
        {
            _texture = new Texture2D(CELLS, CELLS, TextureFormat.RGFloat, false, true)
            {
                name = "Rain Shelter",
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.DontSave
            };
            _commands = new NativeArray<RaycastCommand>(CELLS * CELLS, Allocator.Persistent);
            _hits = new NativeArray<RaycastHit>(CELLS * CELLS, Allocator.Persistent);
        }

        /// <summary>Publishes last frame's casts and starts this frame's round the camera.</summary>
        public void Update(Vector3 camera)
        {
            if (_scheduled)
            {
                _job.Complete();
                _scheduled = false;
                for (var i = 0; i < _heights.Length; i++)
                {
                    var collider = _hits[i].collider;
                    _heights[i] = collider != null
                        ? new Vector2(_hits[i].point.y, collider is TerrainCollider ? 1f : 0f)
                        : new Vector2(NO_SHELTER, 0f);
                }
                _texture.SetPixelData(_heights, 0);
                _texture.Apply(false);
                Shader.SetGlobalTexture(TEXTURE_ID, _texture);
                Shader.SetGlobalVector(RECT_ID, new Vector4(_jobCorner.x, _jobCorner.y, CELL_SIZE, CELLS));
            }

            // The cells are fixed in the world, so they do not swim as the camera moves.
            var corner = new Vector2(Mathf.Floor(camera.x / CELL_SIZE), Mathf.Floor(camera.z / CELL_SIZE)) * CELL_SIZE -
                Vector2.one * (CELLS / 2 * CELL_SIZE);
            var parameters = new QueryParameters(Physics.DefaultRaycastLayers, false, QueryTriggerInteraction.Ignore, false);
            for (var z = 0; z < CELLS; z++)
            {
                for (var x = 0; x < CELLS; x++)
                {
                    var origin = new Vector3(corner.x + (x + 0.5f) * CELL_SIZE, camera.y + CAST_FROM_ABOVE,
                        corner.y + (z + 0.5f) * CELL_SIZE);
                    _commands[z * CELLS + x] = new RaycastCommand(origin, Vector3.down, parameters, CAST_LENGTH);
                }
            }
            _job = RaycastCommand.ScheduleBatch(_commands, _hits, 32, 1);
            _jobCorner = corner;
            _scheduled = true;
        }

        public void Dispose()
        {
            if (_scheduled)
                _job.Complete();
            _scheduled = false;
            if (_commands.IsCreated)
                _commands.Dispose();
            if (_hits.IsCreated)
                _hits.Dispose();
            Shader.SetGlobalVector(RECT_ID, Vector4.zero);
            UnityEngine.Object.Destroy(_texture);
        }
    }
}
