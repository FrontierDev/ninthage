using UnityEngine;

namespace Game.Client.Rendering
{
    /// <summary>
    /// Gives a piece of a cave's shell the paint maps of the terrain tile it lies under, so the cliff shader draws it in the local
    /// rock, and the cave's own cover volume (dirt, gravel, mud and wetness on its floors). The cave is a scene of its own, so it
    /// finds the tile itself, and again whenever a tile's maps are bound or go away.
    /// </summary>
    [ExecuteAlways]
    [RequireComponent(typeof(Renderer))]
    public sealed class CaveShellPaint : MonoBehaviour
    {
        private static readonly int COVER = Shader.PropertyToID("_NACaveCover");
        private static readonly int COVER_ORIGIN = Shader.PropertyToID("_NACaveCoverOrigin");
        private static readonly int COVER_SIZE = Shader.PropertyToID("_NACaveCoverSize");

        [SerializeField] private Texture3D _cover;
        [SerializeField] private Vector4 _coverOrigin;   // world position of the first texel's middle; w = texels per metre
        [SerializeField] private Vector4 _coverSize;     // 1 / texel count on each axis; w = 1 when there is a cover volume

        private Renderer _renderer;
        private MaterialPropertyBlock _block;

        /// <summary>Sets the cave's cover volume, written by the bake.</summary>
        public void SetCover(Texture3D cover, Vector4 origin, Vector4 size)
        {
            _cover = cover;
            _coverOrigin = origin;
            _coverSize = size;
            Bind();
        }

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
            if (_renderer == null) _renderer = GetComponent<Renderer>();
            if (_renderer == null) return;
            var tile = TerrainTilePaint.At(_renderer.bounds.center, gameObject.scene);
            if (tile != null) tile.Paint(_renderer);
            else _renderer.SetPropertyBlock(null);
            if (_cover == null) return;
            _block ??= new MaterialPropertyBlock();
            _renderer.GetPropertyBlock(_block);
            _block.SetTexture(COVER, _cover);
            _block.SetVector(COVER_ORIGIN, _coverOrigin);
            _block.SetVector(COVER_SIZE, _coverSize);
            _renderer.SetPropertyBlock(_block);
        }
    }
}
