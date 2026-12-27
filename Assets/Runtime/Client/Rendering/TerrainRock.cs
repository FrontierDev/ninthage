using UnityEngine;

namespace Game.Client.Rendering
{
    /// <summary>
    /// Lets a boulder or rock formation from the Tree Studio wear the rock and the ground of the place where it stands: it gives the
    /// renderers the maps of the terrain tile under its middle. A rock that lies over two tiles uses that one for all of it.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    public sealed class TerrainRock : MonoBehaviour
    {
        [SerializeField] private Renderer[] _renderers;   // of every distance level

        private TerrainTilePaint _tile;

        private void OnEnable()
        {
            TerrainTilePaint.Changed += OnTileChanged;
            FindTile();
        }

        private void OnDisable()
        {
            TerrainTilePaint.Changed -= OnTileChanged;
        }

        // Tiles come and go, and get new maps, while the rock stands.
        private void OnTileChanged(TerrainTilePaint tile)
        {
            if (tile == _tile || tile.Covers(transform.position)) FindTile();
        }

        /// <summary>Looks for the tile under the rock again. Call it after moving a rock while the game runs.</summary>
        public void FindTile()
        {
            _tile = TerrainTilePaint.At(transform.position, gameObject.scene);
            if (_renderers == null) return;
            foreach (var level in _renderers)
            {
                if (level == null) continue;
                if (_tile != null) _tile.Paint(level);
                else level.SetPropertyBlock(null);
            }
        }

#if UNITY_EDITOR
        // Follows a rock that is dragged about in the Scene view.
        private void Update()
        {
            if (Application.isPlaying || !transform.hasChanged) return;
            transform.hasChanged = false;
            FindTile();
        }

        public void EditorAssign(Renderer[] renderers)
        {
            _renderers = renderers;
            FindTile();
        }
#endif
    }
}
