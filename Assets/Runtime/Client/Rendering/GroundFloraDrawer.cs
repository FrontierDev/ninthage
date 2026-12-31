using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Client.Rendering
{
    /// <summary>Draws the ground flowers and mushrooms of one terrain tile for its TerrainGrassRenderer: whole ones close by, simple ones farther off.</summary>
    internal sealed class GroundFloraDrawer : IDisposable
    {
        internal const float VIEW_DISTANCE = 45f;   // metres
        internal const float SPACING = 0.25f;       // metres between the places one can stand

        private const float NEAR_DISTANCE = 14f;
        private const float DENSITY = 0.8f;         // of the places in the middle of a patch
        private const int PLANT_STRIDE = 32;
        private const int INSTANCE_COUNT_OFFSET = 4;
        private const string KERNEL_NAME = "GenerateFlora";

        private static readonly int[] CAPACITIES = { 4096, 16384 };   // plants a tile can show at each level
        private static readonly int[] PLANTS_IDS = { Shader.PropertyToID("_FloraNear"), Shader.PropertyToID("_FloraFar") };
        private static readonly int PLANTS_ID = Shader.PropertyToID("_FloraPlants");
        private static readonly int VIEW_ID = Shader.PropertyToID("_FloraView");
        private static readonly int DRAW_ID = Shader.PropertyToID("_FloraDraw");
        private static readonly int ORIGIN_ID = Shader.PropertyToID("_TerrainOrigin");

        private readonly GraphicsBuffer[] _plants = new GraphicsBuffer[GroundFloraTable.LEVELS];
        private readonly MaterialPropertyBlock[] _properties = new MaterialPropertyBlock[GroundFloraTable.LEVELS];
        private GraphicsBuffer _indices;
        private GraphicsBuffer _arguments;

        /// <summary>The kernel that places them, or -1 when this shader has none.</summary>
        internal static int FindKernel(ComputeShader shader) => shader.HasKernel(KERNEL_NAME) ? shader.FindKernel(KERNEL_NAME) : -1;

        /// <summary>
        /// Places the plants and draws them. The kernel must have the tile's maps already, and the shader the camera, the wind and the
        /// window of places to look at.
        /// </summary>
        internal void Draw(ComputeShader shader, int kernel, Vector3Int groups, TerrainTilePaint paint, Camera camera, int layer, Vector3 origin, Bounds bounds)
        {
            var table = paint.Tables.GroundFlora;
            if (!table.Material.shader.isSupported) return;
            if (_arguments == null) Start();
            table.Bind(shader, kernel, paint.Tables);
            paint.BindPaint(shader, kernel);
            shader.SetVector(VIEW_ID, new Vector4(NEAR_DISTANCE, VIEW_DISTANCE, SPACING, DENSITY));
            for (var level = 0; level < GroundFloraTable.LEVELS; level++)
            {
                _plants[level].SetCounterValue(0);
                shader.SetBuffer(kernel, PLANTS_IDS[level], _plants[level]);
            }
            shader.Dispatch(kernel, groups.x, groups.y, 1);
            for (var level = 0; level < GroundFloraTable.LEVELS; level++)
            {
                GraphicsBuffer.CopyCount(_plants[level], _arguments, level * GraphicsBuffer.IndirectDrawIndexedArgs.size + INSTANCE_COUNT_OFFSET);
                table.Bind(_properties[level]);
                _properties[level].SetVector(ORIGIN_ID, origin);
                var renderParams = new RenderParams(table.Material)
                {
                    camera = camera,
                    layer = layer,
                    worldBounds = bounds,
                    matProps = _properties[level],
                    shadowCastingMode = ShadowCastingMode.Off,
                    receiveShadows = true,
                    lightProbeUsage = LightProbeUsage.Off,
                    reflectionProbeUsage = ReflectionProbeUsage.Off,
                    motionVectorMode = MotionVectorGenerationMode.ForceNoMotion
                };
                Graphics.RenderPrimitivesIndexedIndirect(renderParams, MeshTopology.Triangles, _indices, _arguments, 1, level);
            }
        }

        private void Start()
        {
            var commands = new GraphicsBuffer.IndirectDrawIndexedArgs[GroundFloraTable.LEVELS];
            var parts = new ushort[GroundFloraTable.LEVELS][];
            var count = 0;
            for (var level = 0; level < GroundFloraTable.LEVELS; level++)
            {
                parts[level] = GroundFloraTable.Indices(level);
                commands[level].startIndex = (uint)count;
                commands[level].indexCountPerInstance = (uint)parts[level].Length;
                count += parts[level].Length;
            }
            _indices = new GraphicsBuffer(GraphicsBuffer.Target.Index, count, sizeof(ushort));
            _arguments = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments, GroundFloraTable.LEVELS, GraphicsBuffer.IndirectDrawIndexedArgs.size);
            _arguments.SetData(commands);
            for (var level = 0; level < GroundFloraTable.LEVELS; level++)
            {
                _indices.SetData(parts[level], 0, (int)commands[level].startIndex, parts[level].Length);
                _plants[level] = new GraphicsBuffer(GraphicsBuffer.Target.Append, CAPACITIES[level], PLANT_STRIDE);
                _properties[level] = new MaterialPropertyBlock();
                _properties[level].SetBuffer(PLANTS_ID, _plants[level]);
                _properties[level].SetVector(DRAW_ID, new Vector4(level, 0f, 0f, 0f));
            }
        }

        public void Dispose()
        {
            for (var level = 0; level < GroundFloraTable.LEVELS; level++)
            {
                _plants[level]?.Dispose();
                _plants[level] = null;
                _properties[level] = null;
            }
            _indices?.Dispose();
            _arguments?.Dispose();
            _indices = _arguments = null;
        }
    }
}
