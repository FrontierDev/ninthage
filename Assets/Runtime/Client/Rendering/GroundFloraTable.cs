using System;
using UnityEngine;

namespace Game.Client.Rendering
{
    /// <summary>
    /// Every kind of ground flower and mushroom, as numbers, and which biomes they grow in. The Tree Studio writes it. They are only
    /// seen: TerrainGrassRenderer draws them, and there is nothing to touch, gather or collide with.
    /// </summary>
    public sealed class GroundFloraTable : ScriptableObject
    {
        public const int KIND_STRIDE = 10;       // vectors a kind (FLORA_STRIDE)
        public const int BIOME_STRIDE = 16;      // numbers a biome: how many kinds, then which (FLORA_HOMES)
        public const int LEVELS = 2;

        private const int MATERIAL_WORDS = 8;    // 256 materials, one bit each
        private const int COVERS = 8, COVER_VARIANTS = 8, GRASS = 0;
        private const uint SOIL_COVERS = 1u << 1 | 1u << 2 | 1u << 3 | 1u << 5 | 1u << 6;   // dirt, forest floor, sand, mud, snow

        private static readonly int KINDS_ID = Shader.PropertyToID("_FloraKinds");
        private static readonly int HOMES_ID = Shader.PropertyToID("_FloraHomes");
        private static readonly int REGIONS_ID = Shader.PropertyToID("_FloraRegions");
        private static readonly int REGION_COUNT_ID = Shader.PropertyToID("_FloraRegionCount");

        // Round the head, from its middle to its rim, up the stem, and leaves, by level (FLORA_DETAIL).
        private static readonly int[,] DETAIL = { { 12, 3, 2, 2 }, { 5, 2, 1, 0 } };

        [SerializeField] private Vector4[] _kinds = Array.Empty<Vector4>();
        [SerializeField] private int[] _homes = Array.Empty<int>();
        [SerializeField] private byte[] _regionBiomes = Array.Empty<byte>();   // by paint region; 0 = none
        [SerializeField] private Material _material;

        private GraphicsBuffer _kindBuffer, _homeBuffer, _regionBuffer;

        public Material Material => _material;
        public bool IsEmpty => _kinds.Length == 0 || _regionBiomes.Length == 0 || _material == null;

        /// <summary>Gives the kinds, the biomes and what the tables say about the ground to a kernel.</summary>
        public void Bind(ComputeShader shader, int kernel, TerrainPaintTables tables)
        {
            Fill(tables);
            shader.SetBuffer(kernel, KINDS_ID, _kindBuffer);
            shader.SetBuffer(kernel, HOMES_ID, _homeBuffer);
            shader.SetBuffer(kernel, REGIONS_ID, _regionBuffer);
            shader.SetInt(REGION_COUNT_ID, _regionBiomes.Length);
        }

        /// <summary>Gives the kinds to a draw.</summary>
        public void Bind(MaterialPropertyBlock properties) => properties.SetBuffer(KINDS_ID, _kindBuffer);

        private void Fill(TerrainPaintTables tables)
        {
            if (_kindBuffer != null) return;
            _kindBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _kinds.Length, 16);
            _kindBuffer.SetData(_kinds);
            _homeBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _homes.Length, sizeof(int));
            _homeBuffer.SetData(_homes);
            var regions = new uint[MATERIAL_WORDS + _regionBiomes.Length];
            MarkSoil(tables.RegionTable, regions);
            for (var i = 0; i < _regionBiomes.Length; i++) regions[MATERIAL_WORDS + i] = _regionBiomes[i];
            _regionBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, regions.Length, sizeof(uint));
            _regionBuffer.SetData(regions);
        }

        // Sets the bit of every material that any region uses for open soil and none uses for grass.
        private static void MarkSoil(uint[] table, uint[] bits)
        {
            var grass = new uint[MATERIAL_WORDS];
            for (var region = 0; region + TerrainPaintTables.REGION_STRIDE <= table.Length; region += TerrainPaintTables.REGION_STRIDE)
                for (var cover = 0; cover < COVERS; cover++)
                {
                    if (cover != GRASS && (SOIL_COVERS >> cover & 1u) == 0u) continue;
                    var marked = cover == GRASS ? grass : bits;
                    for (var variant = 0; variant < COVER_VARIANTS; variant++)
                    {
                        var entry = table[region + 1 + cover * COVER_VARIANTS + variant];
                        var material = (int)(entry & 255u);
                        if (entry >> 8 != 0u) marked[material >> 5] |= 1u << (material & 31);
                    }
                }
            for (var word = 0; word < MATERIAL_WORDS; word++) bits[word] &= ~grass[word];
        }

        /// <summary>
        /// The triangles of one plant. A vertex is a number that says which part it belongs to (0 head, 1 stem, 2 leaf), its row and
        /// its column, and GroundFlora.hlsl puts it in its place.
        /// </summary>
        public static ushort[] Indices(int level)
        {
            int round = DETAIL[level, 0], rows = DETAIL[level, 1], joints = DETAIL[level, 2], leaves = DETAIL[level, 3];
            var indices = new ushort[3 * (round * (2 * rows - 1) + 2 * joints + 2 * leaves)];
            var next = 0;
            void Add(int part, int row, int column) => indices[next++] = (ushort)(part << 10 | row << 5 | column);
            for (var row = 0; row < rows; row++)
                for (var i = 0; i < round; i++)
                {
                    Add(0, row, i);
                    Add(0, row + 1, i);
                    Add(0, row + 1, i + 1);
                    if (row == 0) continue;   // the innermost row meets in one point
                    Add(0, row, i);
                    Add(0, row + 1, i + 1);
                    Add(0, row, i + 1);
                }
            for (var joint = 0; joint < joints; joint++)
            {
                Add(1, joint, 0);
                Add(1, joint + 1, 0);
                Add(1, joint, 1);
                Add(1, joint, 1);
                Add(1, joint + 1, 0);
                Add(1, joint + 1, 1);
            }
            for (var leaf = 0; leaf < 2 * leaves; leaf += 2)
            {
                Add(2, 0, leaf);
                Add(2, 1, leaf);
                Add(2, 2, leaf);
                Add(2, 0, leaf);
                Add(2, 2, leaf);
                Add(2, 1, leaf + 1);
            }
            return indices;
        }

        private void OnDisable() => Forget();

        private void Forget()
        {
            _kindBuffer?.Dispose();
            _homeBuffer?.Dispose();
            _regionBuffer?.Dispose();
            _kindBuffer = _homeBuffer = _regionBuffer = null;
        }

#if UNITY_EDITOR
        // An undo or an import may have changed the numbers.
        private void OnValidate() => Forget();

        public void EditorAssign(Vector4[] kinds, int[] homes, Material material)
        {
            _kinds = kinds;
            _homes = homes;
            _material = material;
            Forget();
        }

        public void EditorAssignRegions(byte[] regionBiomes)
        {
            _regionBiomes = regionBiomes;
            Forget();
        }
#endif
    }
}
