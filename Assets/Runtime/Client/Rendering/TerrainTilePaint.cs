using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Client.Rendering
{
    /// <summary>Binds one terrain tile's baked paint maps and holds the shared paint globals while it is enabled.</summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Terrain))]
    public sealed class TerrainTilePaint : MonoBehaviour
    {
        private static readonly int FIELDS = Shader.PropertyToID("_NATileFields");
        private static readonly int IDS = Shader.PropertyToID("_NATileIDs");
        private static readonly int ORIGIN = Shader.PropertyToID("_NATileOrigin");
        private static readonly int ID_ORIGIN = Shader.PropertyToID("_NATileIDOrigin");

        [SerializeField] private Texture2D _fields;
        [SerializeField] private Texture2D _ids;
        [SerializeField] private Vector4 _origin;     // tile min X, tile min Z (absolute metres), field spacing, field side
        [SerializeField] private Vector4 _idOrigin;   // ID map min X, min Z, 16, 33
        [SerializeField] private TerrainPaintTables _tables;

        private MaterialPropertyBlock _block;
        private bool _acquired;

        private void OnEnable()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) return;
            var terrain = GetComponent<Terrain>();
            if (terrain.materialTemplate == null || _fields == null || _ids == null || _tables == null) return;
            TerrainPaintGlobals.Acquire(_tables);
            _acquired = true;
            BindBlock(terrain);
        }

        private void BindBlock(Terrain terrain)
        {
            _block ??= new MaterialPropertyBlock();
            _block.SetTexture(FIELDS, _fields);
            _block.SetTexture(IDS, _ids);
            _block.SetVector(ORIGIN, _origin);
            _block.SetVector(ID_ORIGIN, _idOrigin);
            terrain.SetSplatMaterialPropertyBlock(_block);
        }

        private void OnDisable()
        {
            if (!_acquired) return;
            _acquired = false;
            TerrainPaintGlobals.Release();
        }

#if UNITY_EDITOR
        // Reassigning the maps in the Inspector updates the Scene view.
        private void OnValidate()
        {
            if (_acquired && isActiveAndEnabled) BindBlock(GetComponent<Terrain>());
        }

        public void EditorAssign(Texture2D fields, Texture2D ids, Vector4 origin, Vector4 idOrigin, TerrainPaintTables tables)
        {
            _fields = fields;
            _ids = ids;
            _origin = origin;
            _idOrigin = idOrigin;
            _tables = tables;
        }
#endif
    }
}
