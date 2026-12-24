using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Client.Rendering
{
    /// <summary>
    /// Sets the terrain painting globals (arrays, tables, rules) while any painted tile is loaded and clears them when the
    /// last one unloads. Does nothing without a graphics device.
    /// </summary>
    public static class TerrainPaintGlobals
    {
        private static readonly int REGION_TABLE = Shader.PropertyToID("_NATerrainRegionTable");
        private static readonly int ROCK_TABLE = Shader.PropertyToID("_NATerrainRockTable");
        private static readonly int MATERIAL_PROPS = Shader.PropertyToID("_NATerrainMaterialProps");
        private static readonly int ALBEDO_HEIGHT = Shader.PropertyToID("_NATerrainAlbedoHeight");
        private static readonly int NORMAL_SURFACE = Shader.PropertyToID("_NATerrainNormalSurface");
        private static readonly int[] RULES =
        {
            Shader.PropertyToID("_NATerrainRules0"), Shader.PropertyToID("_NATerrainRules1"), Shader.PropertyToID("_NATerrainRules2"),
            Shader.PropertyToID("_NATerrainRules3"), Shader.PropertyToID("_NATerrainRules4")
        };

        private static int s_count;
        private static TerrainPaintTables s_tables;
        private static GraphicsBuffer s_regionBuffer, s_rockBuffer, s_propsBuffer;

#if UNITY_EDITOR
        static TerrainPaintGlobals()
        {
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload += () => { s_count = 0; Unbind(); };
        }
#endif

        public static void Acquire(TerrainPaintTables tables)
        {
            s_count++;
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) return;
            if (s_count == 1)
            {
                Bind(tables);
                return;
            }
            if (ReferenceEquals(tables, s_tables)) return;
            Debug.LogWarning("Terrain tiles reference different paint tables; the newest tables replace the loaded ones.");
            Unbind();
            Bind(tables);
        }

        public static void Release()
        {
            if (s_count <= 0) return;
            if (--s_count == 0) Unbind();
        }

        private static void Bind(TerrainPaintTables tables)
        {
            s_tables = tables;
            var palette = tables.Palette;
            var props = new Vector4[Mathf.Max(2, 2 * palette.MaterialCount)];
            for (var i = 0; i < palette.MaterialCount; i++)
            {
                var p = palette.GetProperties(i);
                props[2 * i] = new Vector4(1f / p.TileSize, p.NormalStrength, p.Metallic, p.HeightContrast);
                props[2 * i + 1] = new Vector4(p.TintVariation, p.EdgeWidth, p.Scatter, p.SurfaceLevel);
            }
            s_regionBuffer = CreateBuffer(tables.RegionTable);
            s_rockBuffer = CreateBuffer(tables.RockTable);
            s_propsBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, props.Length, 4 * sizeof(float));
            s_propsBuffer.SetData(props);
            Shader.SetGlobalBuffer(REGION_TABLE, s_regionBuffer);
            Shader.SetGlobalBuffer(ROCK_TABLE, s_rockBuffer);
            Shader.SetGlobalBuffer(MATERIAL_PROPS, s_propsBuffer);
            Shader.SetGlobalTexture(ALBEDO_HEIGHT, palette.AlbedoHeight);
            Shader.SetGlobalTexture(NORMAL_SURFACE, palette.NormalSurface);
            for (var i = 0; i < RULES.Length; i++) Shader.SetGlobalVector(RULES[i], tables.Rules[i]);
        }

        private static GraphicsBuffer CreateBuffer(uint[] data)
        {
            var buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.Max(1, data.Length), sizeof(uint));
            if (data.Length > 0) buffer.SetData(data);
            return buffer;
        }

        private static void Unbind()
        {
            s_tables = null;
            s_regionBuffer?.Dispose();
            s_rockBuffer?.Dispose();
            s_propsBuffer?.Dispose();
            s_regionBuffer = s_rockBuffer = s_propsBuffer = null;
        }
    }
}
