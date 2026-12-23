using UnityEngine;

namespace Game.Client.Rendering
{
    /// <summary>The global data every painted terrain tile shares: region and rock tables, paint rules and the material palette.</summary>
    public sealed class TerrainPaintTables : ScriptableObject
    {
        public const int RULE_VECTORS = 5;

        [SerializeField] private uint[] _regionTable;
        [SerializeField] private uint[] _rockTable;
        [SerializeField] private Vector4[] _rules;    // _NATerrainRules0..4
        [SerializeField] private TerrainMaterialPalette _palette;
        [SerializeField] private string _tablesKey;

        public uint[] RegionTable => _regionTable;
        public uint[] RockTable => _rockTable;
        public Vector4[] Rules => _rules;
        public TerrainMaterialPalette Palette => _palette;
        public string TablesKey => _tablesKey;

#if UNITY_EDITOR
        public void EditorAssign(uint[] regionTable, uint[] rockTable, Vector4[] rules, TerrainMaterialPalette palette, string tablesKey)
        {
            _regionTable = regionTable;
            _rockTable = rockTable;
            _rules = rules;
            _palette = palette;
            _tablesKey = tablesKey;
        }
#endif
    }
}
