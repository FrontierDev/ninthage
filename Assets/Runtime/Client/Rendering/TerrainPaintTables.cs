using UnityEngine;

namespace Game.Client.Rendering
{
    /// <summary>The global data every painted terrain tile shares: region and rock tables, paint rules and the material palette.</summary>
    public sealed class TerrainPaintTables : ScriptableObject
    {
        public const int RULE_VECTORS = 5;
        public const int REGION_STRIDE = 65;   // uints per region: TerrainRuleBake.REGION_STRIDE, NA_RULE_REGION_STRIDE

        [SerializeField] private uint[] _regionTable;
        [SerializeField] private uint[] _rockTable;
        [SerializeField] private Vector4[] _rules;    // _NATerrainRules0..4
        [SerializeField] private TerrainMaterialPalette _palette;
        [SerializeField] private string _tablesKey;
        [SerializeField] private GroundFloraTable _groundFlora;   // or none

        public uint[] RegionTable => _regionTable;
        public uint[] RockTable => _rockTable;
        public Vector4[] Rules => _rules;
        public TerrainMaterialPalette Palette => _palette;
        public string TablesKey => _tablesKey;
        /// <summary>The ground flowers and mushrooms the Tree Studio saved, or null.</summary>
        public GroundFloraTable GroundFlora => _groundFlora;

        /// <summary>
        /// A paint region's header: bits 0-7 its main ground cover (Grass 0, Dirt 1, Forest floor 2, Sand 3, Gravel 4, Mud 5,
        /// Snow 6, Ice 7), bits 8-15 its temperature in degrees C + 128. 0 for no region, or one these tables do not have.
        /// </summary>
        public uint RegionHeader(int region)
        {
            var index = region * REGION_STRIDE;
            return region > 0 && index < _regionTable.Length ? _regionTable[index] : 0u;
        }

#if UNITY_EDITOR
        public void EditorAssign(uint[] regionTable, uint[] rockTable, Vector4[] rules, TerrainMaterialPalette palette, string tablesKey)
        {
            _regionTable = regionTable;
            _rockTable = rockTable;
            _rules = rules;
            _palette = palette;
            _tablesKey = tablesKey;
        }

        public void EditorAssignGroundFlora(GroundFloraTable groundFlora)
        {
            _groundFlora = groundFlora;
        }
#endif
    }
}
