using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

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
        private static readonly int CONTROL = Shader.PropertyToID("_NATileControl");
        private static readonly int WEIGHTS = Shader.PropertyToID("_NATileWeights");
        private static readonly int CONTROL_PARAMS = Shader.PropertyToID("_NATileControlParams");
        private static readonly int FORM = Shader.PropertyToID("_NATileForm");
        private static readonly int FORM_PARAMS = Shader.PropertyToID("_NATileFormParams");
        private static readonly int HEIGHT = Shader.PropertyToID("_NATileHeight");
        private static readonly int HEIGHT_PARAMS = Shader.PropertyToID("_NATileHeightParams");

        private static readonly int ROAD = Shader.PropertyToID("_NATileRoad");
        private static readonly int ROAD_WEAR = Shader.PropertyToID("_NATileRoadWear");
        private static readonly int ROAD_PARAMS = Shader.PropertyToID("_NATileRoadParams");
        private static readonly int ROAD_MATERIALS = Shader.PropertyToID("_NATileRoadMaterials");
        private static readonly int ROAD_STONES = Shader.PropertyToID("_NATileRoadStones");
        private static readonly int TURF = Shader.PropertyToID("_NATileTurf");
        private static readonly int TURF_SIDE = Shader.PropertyToID("_NATileTurfSide");
        private static readonly int ROAD_COBBLES = Shader.PropertyToID("_NARoadCobbles");

        [SerializeField] private Texture2D _fields;
        [SerializeField] private Texture2D _ids;
        [SerializeField] private Vector4 _origin;     // tile min X, tile min Z (absolute metres), field spacing, field side
        [SerializeField] private Vector4 _idOrigin;   // ID map min X, min Z, 16, 33
        [SerializeField] private TerrainPaintTables _tables;
        [SerializeField] private Texture2D _control;   // Auto-Paint control map (material ids), 257 x 257, or none
        [SerializeField] private Texture2D _weights;   // its weights
        [SerializeField] private Texture2D _cover;     // Auto-Paint cover map (grass, stones, stone material), or none
        [SerializeField] private Texture2D _form;      // export form map, 257 x 257, or none
        [SerializeField] private Renderer _cliffs;     // the exported cliff mesh, painted with the same block, or none
        [SerializeField] private Renderer[] _talus;    // the exported talus section renderers, painted with the same block

        [SerializeField] private Renderer[] _boulders; // the river boulders' section renderers, painted with the same block

        [SerializeField] private Texture2D _turf;      // where the turf of upland streams' banks lies over the ground, or none

        [SerializeField] private Texture2D _road;      // where the tile's roads are, or none
        [SerializeField] private Texture2D _roadWear;  // how worn they are
        [SerializeField] private Vector2 _roadMaterials = new Vector2(-1f, -1f);   // material ids of their dirt and gravel; -1 = the biome's own
        [SerializeField] private Texture2D _roadStones;    // where the slabs and kerbs of paved roads lie, or none
        [SerializeField] private Texture2D _roadCobbles;   // the picture cobbles are drawn from, or none
        [SerializeField] private Renderer[] _roadStoneRenderers;   // the slabs and kerbs themselves, painted with the same block

        private static readonly List<TerrainTilePaint> PAINTED = new();   // the tiles that are bound now
        private static bool s_stateLogged;

        private MaterialPropertyBlock _block;
        private bool _acquired;

        /// <summary>A tile's maps were bound, or bound again after a change, or went away.</summary>
        public static event Action<TerrainTilePaint> Changed;

        /// <summary>The Auto-Paint control map (material ids), or null when the tile is unpainted.</summary>
        public Texture2D Control => _control;
        /// <summary>The control map's weights, or null.</summary>
        public Texture2D Weights => _weights;
        /// <summary>The Auto-Paint cover map the grass and stone scatters read, or null.</summary>
        public Texture2D Cover => _cover;
        public TerrainPaintTables Tables => _tables;

        private void OnEnable()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) return;
            var terrain = GetComponent<Terrain>();
            if (terrain.materialTemplate == null || _fields == null || _ids == null || _tables == null)
            {
                Debug.LogWarning($"Terrain tile '{name}' is not painted: materialTemplate {(terrain.materialTemplate == null ? "missing" : "ok")}, "
                    + $"fields {(_fields == null ? "missing" : "ok")}, ids {(_ids == null ? "missing" : "ok")}, tables {(_tables == null ? "missing" : "ok")}.", this);
                return;
            }
            TerrainPaintGlobals.Acquire(_tables);
            _acquired = true;
            PAINTED.Add(this);
            BindBlock(terrain);
        }

        /// <summary>
        /// The painted tile a place lies on, whatever its height, or null. A tile of the same scene comes first: while the world's
        /// origin moves, tiles of other scenes can be somewhere else for a moment.
        /// </summary>
        public static TerrainTilePaint At(Vector3 position, Scene scene)
        {
            TerrainTilePaint other = null;
            foreach (var tile in PAINTED)
            {
                if (!tile.Covers(position)) continue;
                if (tile.gameObject.scene == scene) return tile;
                other = tile;
            }
            return other;
        }

        /// <summary>Whether a place lies on this tile, whatever its height.</summary>
        public bool Covers(Vector3 position)
        {
            var data = GetComponent<Terrain>().terrainData;
            if (data == null) return false;
            var from = position - transform.position;
            return from.x >= 0f && from.z >= 0f && from.x < data.size.x && from.z < data.size.z;
        }

        /// <summary>
        /// The header of the paint region at a place on this tile, whatever its height (see TerrainPaintTables.RegionHeader):
        /// its main ground cover and temperature. Reads the nearest texel of the tile's ID map.
        /// </summary>
        public uint RegionHeaderAt(Vector3 position)
        {
            var local = position - transform.position;
            var i = Mathf.Clamp(Mathf.RoundToInt((_origin.x + local.x - _idOrigin.x) / _idOrigin.z), 0, _ids.width - 1);
            var j = Mathf.Clamp(Mathf.RoundToInt((_origin.y + local.z - _idOrigin.y) / _idOrigin.z), 0, _ids.height - 1);
            return _tables.RegionHeader(Mathf.RoundToInt(_ids.GetPixel(i, j).r));
        }

        /// <summary>Lets something that stands on the tile read its maps.</summary>
        public void Paint(Renderer target)
        {
            if (_block != null) target.SetPropertyBlock(_block);
        }

        private void BindBlock(Terrain terrain)
        {
            _block ??= new MaterialPropertyBlock();
            _block.Clear();
            _block.SetTexture(FIELDS, _fields);
            _block.SetTexture(IDS, _ids);
            _block.SetVector(ORIGIN, _origin);
            _block.SetVector(ID_ORIGIN, _idOrigin);
            if (_control != null && _weights != null)
            {
                _block.SetTexture(CONTROL, _control);
                _block.SetTexture(WEIGHTS, _weights);
                _block.SetVector(CONTROL_PARAMS, new Vector4(_origin.x, _origin.y, 1f, 257f));
            }
            else _block.SetVector(CONTROL_PARAMS, Vector4.zero);
            if (_form != null)
            {
                _block.SetTexture(FORM, _form);
                _block.SetVector(FORM_PARAMS, new Vector4(_origin.x, _origin.y, 1f, 257f));
            }
            else _block.SetVector(FORM_PARAMS, Vector4.zero);
            if (_road != null && _roadWear != null)
            {
                _block.SetTexture(ROAD, _road);
                _block.SetTexture(ROAD_WEAR, _roadWear);
                _block.SetVector(ROAD_MATERIALS, _roadMaterials);
                // White is "no stone near".
                _block.SetTexture(ROAD_STONES, _roadStones != null ? _roadStones : Texture2D.whiteTexture);
                _block.SetTexture(ROAD_COBBLES, _roadCobbles != null ? _roadCobbles : Texture2D.grayTexture);
            }
            _block.SetVector(ROAD_PARAMS, RoadParams());
            // The cliff meshes find the ground at their foot from the terrain's heightmap.
            var data = terrain.terrainData;
            if (data != null && data.heightmapTexture != null)
            {
                _block.SetTexture(HEIGHT, data.heightmapTexture);
                _block.SetVector(HEIGHT_PARAMS, new Vector4(terrain.transform.position.y, data.size.y, 1f, 0f));
            }
            else _block.SetVector(HEIGHT_PARAMS, Vector4.zero);
            terrain.SetSplatMaterialPropertyBlock(_block);
            Debug.Log($"Terrain tile '{name}' painted: shader '{terrain.materialTemplate.shader.name}' (supported {terrain.materialTemplate.shader.isSupported}), "
                + $"control {(_control != null)}, form {(_form != null)}, origin {_origin}, drawInstanced {terrain.drawInstanced}, "
                + $"basemapDistance {terrain.basemapDistance}.", this);
            if (!s_stateLogged)
            {
                s_stateLogged = true;
                LogRenderingState(terrain);
            }
            if (_cliffs != null) _cliffs.SetPropertyBlock(_block);
            if (_talus != null)
                foreach (var talusRenderer in _talus)
                    if (talusRenderer != null) talusRenderer.SetPropertyBlock(_block);
            if (_boulders != null)
                foreach (var boulderRenderer in _boulders)
                    if (boulderRenderer != null) boulderRenderer.SetPropertyBlock(_block);
            if (_roadStoneRenderers != null)
                foreach (var stoneRenderer in _roadStoneRenderers)
                    if (stoneRenderer != null) stoneRenderer.SetPropertyBlock(_block);
            Changed?.Invoke(this);
        }

        /// <summary>Refills the property block and applies it again, after the control maps change.</summary>
        private void LogRenderingState(Terrain terrain)
        {
            var data = terrain.terrainData;
            var material = terrain.materialTemplate;
            var centre = transform.position + new Vector3(data.size.x * 0.5f, 0f, data.size.z * 0.5f);
            float low = float.MaxValue, high = float.MinValue;
            for (var i = 0; i <= 8; i++)
            {
                for (var j = 0; j <= 8; j++)
                {
                    var h = terrain.SampleHeight(transform.position + new Vector3(data.size.x * i / 8f, 0f, data.size.z * j / 8f));
                    low = Mathf.Min(low, h);
                    high = Mathf.Max(high, h);
                }
            }

            var heightmap = data.heightmapTexture;
            var albedo = Shader.GetGlobalTexture("_NATerrainAlbedoHeight");
            var normal = Shader.GetGlobalTexture("_NATerrainNormalSurface");
            Debug.Log(
                $"Terrain state: pipeline '{(GraphicsSettings.currentRenderPipeline != null ? GraphicsSettings.currentRenderPipeline.name : "none")}', "
                + $"quality '{QualitySettings.names[QualitySettings.GetQualityLevel()]}'; "
                + $"terrain enabled {terrain.enabled}, drawHeightmap {terrain.drawHeightmap}, materialType {terrain.materialType}, "
                + $"size {data.size}, heights {low:F1}..{high:F1} m (relative to the tile), position {transform.position}, "
                + $"heightmap {(heightmap != null ? $"{heightmap.width}x{heightmap.height} {heightmap.format}" : "none")}, "
                + $"holes {data.holesResolution}, active terrains {Terrain.activeTerrains.Length}; "
                + $"material '{material.name}' passes {material.passCount}, instancing {material.enableInstancing}, renderQueue {material.renderQueue}, "
                + $"keywords [{string.Join(" ", material.shaderKeywords)}]; "
                + $"arrays albedo {(albedo != null ? $"{albedo.dimension} {albedo.width}x{albedo.height}" : "none")}, "
                + $"normal {(normal != null ? $"{normal.dimension} {normal.width}x{normal.height}" : "none")}; "
                + $"maps fields {Describe(_fields)}, ids {Describe(_ids)}, control {Describe(_control)}, weights {Describe(_weights)}, form {Describe(_form)}; "
                + $"world offset {Shader.GetGlobalVector("_NAWorldOffset")}, centre {centre}.", this);
        }

        private static string Describe(Texture2D texture)
            => texture == null ? "none" : $"{texture.width}x{texture.height} {texture.format} readable {texture.isReadable}";

        public void Rebind()
        {
            if (_acquired) BindBlock(GetComponent<Terrain>());
        }

        /// <summary>Gives a grass or stone scatter the tile's road maps, so that it keeps off the roads.</summary>
        public void BindRoad(ComputeShader shader, int kernel)
        {
            var bound = _road != null && _roadWear != null;
            shader.SetTexture(kernel, ROAD, bound ? _road : Texture2D.blackTexture);
            shader.SetTexture(kernel, ROAD_WEAR, bound ? _roadWear : Texture2D.blackTexture);
            shader.SetTexture(kernel, ROAD_STONES, bound && _roadStones != null ? _roadStones : Texture2D.whiteTexture);
            shader.SetVector(ROAD_PARAMS, RoadParams());
        }

        /// <summary>Tells the grass scatter where the turf of streams' banks lies over the tile's ground.</summary>
        public void BindTurf(ComputeShader shader, int kernel)
        {
            shader.SetTexture(kernel, TURF, _turf != null ? _turf : Texture2D.blackTexture);
            shader.SetFloat(TURF_SIDE, _turf != null ? _turf.width : 0f);
        }

        /// <summary>Tells the ground flowers and mushrooms which region they are in and what the ground is made of. Only for tiles that have Control and Weights.</summary>
        public void BindPaint(ComputeShader shader, int kernel)
        {
            shader.SetTexture(kernel, IDS, _ids);
            shader.SetVector(ID_ORIGIN, _idOrigin);
            shader.SetTexture(kernel, CONTROL, _control);
            shader.SetTexture(kernel, WEIGHTS, _weights);
        }

        // Tile min X, min Z, metres between texels and texels along a side; zero without roads.
        private Vector4 RoadParams()
        {
            if (_road == null || _roadWear == null) return Vector4.zero;
            return new Vector4(_origin.x, _origin.y, 256f / (_road.width - 1), _road.width);
        }

        private void OnDisable()
        {
            if (!_acquired) return;
            _acquired = false;
            PAINTED.Remove(this);
            TerrainPaintGlobals.Release();
            Changed?.Invoke(this);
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

        public void EditorAssignControl(Texture2D control, Texture2D weights, Texture2D cover)
        {
            _control = control;
            _weights = weights;
            _cover = cover;
        }

        public void EditorAssignForm(Texture2D form)
        {
            _form = form;
        }

        /// <summary>The tile's road maps, or null for none, and the material ids of roads' dirt and gravel (-1 = the biome's own).</summary>
        public void EditorAssignRoad(Texture2D road, Texture2D wear, int dirt, int gravel)
        {
            _road = road;
            _roadWear = wear;
            _roadMaterials = new Vector2(dirt, gravel);
        }

        /// <summary>The map of the tile's slabs and kerbs, the picture of cobbles, and the slabs' and kerbs' renderers; null or empty for none.</summary>
        public void EditorAssignRoadStones(Texture2D stones, Texture2D cobbles, Renderer[] renderers)
        {
            _roadStones = stones;
            _roadCobbles = cobbles;
            _roadStoneRenderers = renderers;
        }

        public void EditorAssignCliffs(Renderer cliffs)
        {
            _cliffs = cliffs;
        }

        public void EditorAssignTalus(Renderer[] talus)
        {
            _talus = talus;
        }

        /// <summary>The renderers of the river boulders and stream banks, and the map of the banks' turf or null for none.</summary>
        public void EditorAssignBoulders(Renderer[] boulders, Texture2D turf)
        {
            _boulders = boulders;
            _turf = turf;
        }
#endif
    }
}
