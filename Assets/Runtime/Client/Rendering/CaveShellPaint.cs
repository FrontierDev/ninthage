using UnityEngine;

namespace Game.Client.Rendering
{
    /// <summary>
    /// Gives a piece of a cave's shell the paint maps of the terrain tile it lies under, so the cliff shader draws it in the local
    /// rock. The cave is a scene of its own, so it finds the tile itself, and again whenever a tile's maps are bound or go away.
    /// </summary>
    [ExecuteAlways]
    [RequireComponent(typeof(Renderer))]
    public sealed class CaveShellPaint : MonoBehaviour
    {
        private Renderer _renderer;

        private void OnEnable()
        {
            _renderer = GetComponent<Renderer>();
            TerrainTilePaint.Changed += OnTileChanged;
            Bind();
        }

        private void OnDisable()
        {
            TerrainTilePaint.Changed -= OnTileChanged;
        }

        private void OnTileChanged(TerrainTilePaint tile) => Bind();

        private void Bind()
        {
            if (_renderer == null) return;
            var tile = TerrainTilePaint.At(_renderer.bounds.center, gameObject.scene);
            if (tile != null) tile.Paint(_renderer);
            else _renderer.SetPropertyBlock(null);
        }
    }
}
