using System;
using System.Collections.Generic;
using Game.Client.Rendering;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>Slope, snow and ice settings for Auto-Paint, in degrees and metres.</summary>
    internal struct AutoPaintSettings
    {
        private const string KEY_PREFIX = "NinthAge.TerrainTile.";

        internal float SlopeThreshold, TalusThreshold, CliffThreshold, BlendWidth;
        internal float TalusCurvatureMetres, SlopeBreakupDegrees;
        internal float SnowElevation, SnowHeightBlend, SnowSlopeLimit, SnowSlopeBlend;
        internal float IceElevation, IceHeightBlend, IceSlopeLimit, IceSlopeBlend;

        internal static AutoPaintSettings Default => new()
        {
            SlopeThreshold = 15f, TalusThreshold = 25f, CliffThreshold = 40f, BlendWidth = 5f,
            TalusCurvatureMetres = 0.25f, SlopeBreakupDegrees = 10f,
            SnowElevation = 800f, SnowHeightBlend = 30f, SnowSlopeLimit = 35f, SnowSlopeBlend = 5f,
            IceElevation = 1200f, IceHeightBlend = 30f, IceSlopeLimit = 20f, IceSlopeBlend = 5f
        };

        internal static AutoPaintSettings Load()
        {
            var d = Default;
            return new AutoPaintSettings
            {
                SlopeThreshold = EditorPrefs.GetFloat(KEY_PREFIX + "SlopeThreshold", d.SlopeThreshold),
                TalusThreshold = EditorPrefs.GetFloat(KEY_PREFIX + "TalusThreshold", d.TalusThreshold),
                CliffThreshold = EditorPrefs.GetFloat(KEY_PREFIX + "CliffThreshold", d.CliffThreshold),
                BlendWidth = EditorPrefs.GetFloat(KEY_PREFIX + "BlendWidth", d.BlendWidth),
                TalusCurvatureMetres = EditorPrefs.GetFloat(KEY_PREFIX + "TalusCurvatureMetres", d.TalusCurvatureMetres),
                SlopeBreakupDegrees = EditorPrefs.GetFloat(KEY_PREFIX + "SlopeBreakupDegrees", d.SlopeBreakupDegrees),
                SnowElevation = EditorPrefs.GetFloat(KEY_PREFIX + "SnowElevation", d.SnowElevation),
                SnowHeightBlend = EditorPrefs.GetFloat(KEY_PREFIX + "SnowHeightBlend", d.SnowHeightBlend),
                SnowSlopeLimit = EditorPrefs.GetFloat(KEY_PREFIX + "SnowSlopeLimit", d.SnowSlopeLimit),
                SnowSlopeBlend = EditorPrefs.GetFloat(KEY_PREFIX + "SnowSlopeBlend", d.SnowSlopeBlend),
                IceElevation = EditorPrefs.GetFloat(KEY_PREFIX + "IceElevation", d.IceElevation),
                IceHeightBlend = EditorPrefs.GetFloat(KEY_PREFIX + "IceHeightBlend", d.IceHeightBlend),
                IceSlopeLimit = EditorPrefs.GetFloat(KEY_PREFIX + "IceSlopeLimit", d.IceSlopeLimit),
                IceSlopeBlend = EditorPrefs.GetFloat(KEY_PREFIX + "IceSlopeBlend", d.IceSlopeBlend)
            };
        }

        internal void Save()
        {
            EditorPrefs.SetFloat(KEY_PREFIX + "SlopeThreshold", SlopeThreshold);
            EditorPrefs.SetFloat(KEY_PREFIX + "TalusThreshold", TalusThreshold);
            EditorPrefs.SetFloat(KEY_PREFIX + "CliffThreshold", CliffThreshold);
            EditorPrefs.SetFloat(KEY_PREFIX + "BlendWidth", BlendWidth);
            EditorPrefs.SetFloat(KEY_PREFIX + "TalusCurvatureMetres", TalusCurvatureMetres);
            EditorPrefs.SetFloat(KEY_PREFIX + "SlopeBreakupDegrees", SlopeBreakupDegrees);
            EditorPrefs.SetFloat(KEY_PREFIX + "SnowElevation", SnowElevation);
            EditorPrefs.SetFloat(KEY_PREFIX + "SnowHeightBlend", SnowHeightBlend);
            EditorPrefs.SetFloat(KEY_PREFIX + "SnowSlopeLimit", SnowSlopeLimit);
            EditorPrefs.SetFloat(KEY_PREFIX + "SnowSlopeBlend", SnowSlopeBlend);
            EditorPrefs.SetFloat(KEY_PREFIX + "IceElevation", IceElevation);
            EditorPrefs.SetFloat(KEY_PREFIX + "IceHeightBlend", IceHeightBlend);
            EditorPrefs.SetFloat(KEY_PREFIX + "IceSlopeLimit", IceSlopeLimit);
            EditorPrefs.SetFloat(KEY_PREFIX + "IceSlopeBlend", IceSlopeBlend);
        }
    }

    /// <summary>Paints a terrain tile's control map (material ids and weights) from its 1 m heightmap.</summary>
    internal static class TerrainTileAutoPainter
    {
        internal const string NOT_EXPORTED = "Export this tile with a current rule bake first (Final heightfield).";
        private const int TILE_SIDE = TerrainTileMaps.SIDE;
        private const int HEIGHT_SIDE = TILE_SIDE + 2;
        private const int GROUPS = (TILE_SIDE + 7) / 8;
        private const string KERNEL = "AutoPaint";

        /// <summary>The Auto-Paint compute shader asset, or null when it is not in the project.</summary>
        internal static ComputeShader DefaultShader()
        {
            var guids = AssetDatabase.FindAssets("TerrainTileAutoPaint t:ComputeShader");
            return guids.Length == 0 ? null : AssetDatabase.LoadAssetAtPath<ComputeShader>(AssetDatabase.GUIDToAssetPath(guids[0]));
        }

        /// <summary>Whether the tile has a control map; without one it draws from the rules.</summary>
        internal static bool IsPainted(Terrain terrain) => TerrainTileMaps.TryGetControl(terrain.terrainData, out _, out _);

        internal static void PaintTile(Terrain terrain, AutoPaintSettings settings, ComputeShader shader)
        {
            var paint = terrain.GetComponent<TerrainTilePaint>();
            if (paint == null) throw new InvalidOperationException(NOT_EXPORTED);
            var serialized = new SerializedObject(paint);
            var tables = serialized.FindProperty("_tables").objectReferenceValue as TerrainPaintTables;
            var ids = serialized.FindProperty("_ids").objectReferenceValue as Texture2D;
            if (tables == null || ids == null) throw new InvalidOperationException(NOT_EXPORTED);
            var idOrigin = serialized.FindProperty("_idOrigin").vector4Value;
            var origin = serialized.FindProperty("_origin").vector4Value;

            var heights = BuildHeights(terrain);
            GraphicsBuffer heightBuffer = null, regionBuffer = null, rockBuffer = null;
            RenderTexture controlTarget = null, weightsTarget = null;
            Texture2D readback = null;
            try
            {
                heightBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, heights.Length, sizeof(float));
                heightBuffer.SetData(heights);
                regionBuffer = Upload(tables.RegionTable);
                rockBuffer = Upload(tables.RockTable);
                controlTarget = NewTarget();
                weightsTarget = NewTarget();

                var kernel = shader.FindKernel(KERNEL);
                shader.SetBuffer(kernel, "_Heights", heightBuffer);
                shader.SetBuffer(kernel, "_NATerrainRegionTable", regionBuffer);
                shader.SetBuffer(kernel, "_NATerrainRockTable", rockBuffer);
                shader.SetVector("_NATerrainRules4", tables.Rules[4]);
                shader.SetTexture(kernel, "_TileIDs", ids);
                shader.SetVector("_TileIDOrigin", idOrigin);
                shader.SetVector("_TileOrigin", new Vector4(origin.x, origin.y, 0f, 0f));
                SetSettings(shader, settings);
                shader.SetTexture(kernel, "_Control", controlTarget);
                shader.SetTexture(kernel, "_Weights", weightsTarget);
                shader.Dispatch(kernel, GROUPS, GROUPS, 1);

                var data = terrain.terrainData;
                TerrainTileMaps.GetOrCreateControl(data, out var control, out var weights);
                Undo.RegisterCompleteObjectUndo(new UnityEngine.Object[] { control, weights }, "Auto-Paint Terrain");
                readback = new Texture2D(TILE_SIDE, TILE_SIDE, TextureFormat.RGBA32, false, true);
                Copy(controlTarget, readback, control);
                Copy(weightsTarget, readback, weights);
                EditorUtility.SetDirty(control);
                EditorUtility.SetDirty(weights);
                EditorUtility.SetDirty(data);

                // Saving imports the asset, which can replace the sub-asset objects, so bind the ones it holds afterwards.
                AssetDatabase.SaveAssetIfDirty(data);
                TerrainTileMaps.TryGetControl(data, out control, out weights);
                Undo.RecordObject(paint, "Auto-Paint Terrain");
                paint.EditorAssignControl(control, weights);
                EditorUtility.SetDirty(paint);
                paint.Rebind();
            }
            finally
            {
                heightBuffer?.Release();
                regionBuffer?.Release();
                rockBuffer?.Release();
                if (controlTarget != null) { controlTarget.Release(); UnityEngine.Object.DestroyImmediate(controlTarget); }
                if (weightsTarget != null) { weightsTarget.Release(); UnityEngine.Object.DestroyImmediate(weightsTarget); }
                if (readback != null) UnityEngine.Object.DestroyImmediate(readback);
            }
        }

        /// <summary>Paints every terrain with one cancelable progress bar; returns how many were painted.</summary>
        internal static int PaintTiles(IReadOnlyList<Terrain> terrains, AutoPaintSettings settings, ComputeShader shader)
        {
            var painted = 0;
            try
            {
                foreach (var terrain in terrains)
                {
                    if (EditorUtility.DisplayCancelableProgressBar("Auto-Paint Terrain", terrain.name, (float)painted / terrains.Count)) break;
                    PaintTile(terrain, settings, shader);
                    painted++;
                }
            }
            finally { EditorUtility.ClearProgressBar(); }
            return painted;
        }

        /// <summary>Removes the control map, so the tile draws from the rules again.</summary>
        internal static void ClearPaint(Terrain terrain)
        {
            TerrainTileMaps.ClearControl(terrain.terrainData);
            AssetDatabase.SaveAssetIfDirty(terrain.terrainData);
            var paint = terrain.GetComponent<TerrainTilePaint>();
            if (paint == null) return;
            Undo.RecordObject(paint, "Clear Paint");
            paint.EditorAssignControl(null, null);
            EditorUtility.SetDirty(paint);
            paint.Rebind();
        }

        private static GraphicsBuffer Upload(uint[] table)
        {
            var buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.Max(1, table.Length), sizeof(uint));
            buffer.SetData(table);
            return buffer;
        }

        private static RenderTexture NewTarget()
        {
            var target = new RenderTexture(TILE_SIDE, TILE_SIDE, 0, GraphicsFormat.R8G8B8A8_UNorm) { enableRandomWrite = true };
            target.Create();
            return target;
        }

        private static void SetSettings(ComputeShader shader, AutoPaintSettings s)
        {
            shader.SetFloat("_SlopeThreshold", s.SlopeThreshold);
            shader.SetFloat("_TalusThreshold", s.TalusThreshold);
            shader.SetFloat("_CliffThreshold", s.CliffThreshold);
            shader.SetFloat("_BlendWidth", s.BlendWidth);
            shader.SetFloat("_TalusCurvatureMetres", s.TalusCurvatureMetres);
            shader.SetFloat("_SnowElevation", s.SnowElevation);
            shader.SetFloat("_SnowHeightBlend", s.SnowHeightBlend);
            shader.SetFloat("_SnowSlopeLimit", s.SnowSlopeLimit);
            shader.SetFloat("_SnowSlopeBlend", s.SnowSlopeBlend);
            shader.SetFloat("_IceElevation", s.IceElevation);
            shader.SetFloat("_IceHeightBlend", s.IceHeightBlend);
            shader.SetFloat("_IceSlopeLimit", s.IceSlopeLimit);
            shader.SetFloat("_IceSlopeBlend", s.IceSlopeBlend);
            shader.SetFloat("_SlopeBreakupDegrees", s.SlopeBreakupDegrees);
        }

        // Reads the render target back into the scratch texture, then into the control sub-asset.
        private static void Copy(RenderTexture source, Texture2D scratch, Texture2D destination)
        {
            var previous = RenderTexture.active;
            RenderTexture.active = source;
            try { scratch.ReadPixels(new Rect(0, 0, TILE_SIDE, TILE_SIDE), 0, 0); }
            finally { RenderTexture.active = previous; }
            destination.SetPixelData(scratch.GetRawTextureData<byte>(), 0);
            destination.Apply(false, false);
        }

        // 259 x 259 world-metre heights, row = Z, column = X: the tile's 257 samples plus one from each neighbour. The
        // heightmaps share their edge samples, so a margin sample of the left tile at i = -1 is that tile's sample 255.
        private static float[] BuildHeights(Terrain terrain)
        {
            var cache = new Dictionary<Terrain, float[,]>();
            float[,] Samples(Terrain t)
            {
                if (!cache.TryGetValue(t, out var h))
                {
                    var data = t.terrainData;
                    var raw = data.GetHeights(0, 0, TILE_SIDE, TILE_SIDE);
                    h = new float[TILE_SIDE, TILE_SIDE];
                    for (var z = 0; z < TILE_SIDE; z++)
                        for (var x = 0; x < TILE_SIDE; x++) h[z, x] = t.transform.position.y + raw[z, x] * data.size.y;
                    cache[t] = h;
                }
                return h;
            }

            Terrain Neighbour(int dx, int dz)
            {
                if (dx == 0 && dz == 0) return terrain;
                if (dz == 0) return dx < 0 ? terrain.leftNeighbor : terrain.rightNeighbor;
                if (dx == 0) return dz < 0 ? terrain.bottomNeighbor : terrain.topNeighbor;
                var sideways = dx < 0 ? terrain.leftNeighbor : terrain.rightNeighbor;
                var corner = sideways != null ? (dz < 0 ? sideways.bottomNeighbor : sideways.topNeighbor) : null;
                if (corner != null) return corner;
                var vertical = dz < 0 ? terrain.bottomNeighbor : terrain.topNeighbor;
                return vertical != null ? (dx < 0 ? vertical.leftNeighbor : vertical.rightNeighbor) : null;
            }

            const int LAST = TILE_SIDE - 1;
            var own = Samples(terrain);
            var heights = new float[HEIGHT_SIDE * HEIGHT_SIDE];
            for (var b = 0; b < HEIGHT_SIDE; b++)
                for (var a = 0; a < HEIGHT_SIDE; a++)
                {
                    int i = a - 1, j = b - 1;
                    int dx = i < 0 ? -1 : i > LAST ? 1 : 0, dz = j < 0 ? -1 : j > LAST ? 1 : 0;
                    var source = Neighbour(dx, dz);
                    heights[b * HEIGHT_SIDE + a] = source != null
                        ? Samples(source)[j - dz * LAST, i - dx * LAST]
                        : own[Mathf.Clamp(j, 0, LAST), Mathf.Clamp(i, 0, LAST)];
                }
            return heights;
        }
    }
}
