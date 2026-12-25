using System;
using System.Collections.Generic;
using Game.Client.Rendering;
using Game.Shared.Components;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace Game.Editor.WorldEditorV2.Data
{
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

        internal static void PaintTile(Terrain terrain, ComputeShader shader)
        {
            var paint = terrain.GetComponent<TerrainTilePaint>();
            if (paint == null) throw new InvalidOperationException(NOT_EXPORTED);
            var serialized = new SerializedObject(paint);
            var tables = serialized.FindProperty("_tables").objectReferenceValue as TerrainPaintTables;
            var ids = serialized.FindProperty("_ids").objectReferenceValue as Texture2D;
            var fields = serialized.FindProperty("_fields").objectReferenceValue as Texture2D;
            if (tables == null || ids == null || fields == null) throw new InvalidOperationException(NOT_EXPORTED);
            var idOrigin = serialized.FindProperty("_idOrigin").vector4Value;
            var form = serialized.FindProperty("_form").objectReferenceValue as Texture2D;   // none on tiles exported before #1080
            var origin = serialized.FindProperty("_origin").vector4Value;

            var heights = BuildHeights(terrain);
            GraphicsBuffer heightBuffer = null, regionBuffer = null, rockBuffer = null;
            RenderTexture controlTarget = null, weightsTarget = null, coverTarget = null;
            Texture2D readback = null;
            try
            {
                heightBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, heights.Length, sizeof(float));
                heightBuffer.SetData(heights);
                regionBuffer = Upload(tables.RegionTable);
                rockBuffer = Upload(tables.RockTable);
                controlTarget = NewTarget();
                weightsTarget = NewTarget();
                coverTarget = NewTarget();

                var kernel = shader.FindKernel(KERNEL);
                shader.SetBuffer(kernel, "_Heights", heightBuffer);
                shader.SetBuffer(kernel, "_NATerrainRegionTable", regionBuffer);
                shader.SetBuffer(kernel, "_NATerrainRockTable", rockBuffer);
                for (var rule = 0; rule < TerrainPaintTables.RULE_VECTORS; rule++) shader.SetVector("_NATerrainRules" + rule, tables.Rules[rule]);
                shader.SetTexture(kernel, "_TileIDs", ids);
                shader.SetVector("_TileIDOrigin", idOrigin);
                shader.SetVector("_TileOrigin", new Vector4(origin.x, origin.y, 0f, 0f));
                shader.SetTexture(kernel, "_TileFields", fields);
                shader.SetVector("_TileFieldOrigin", origin);
                shader.SetTexture(kernel, "_TileForm", form != null ? form : Texture2D.grayTexture);
                shader.SetVector("_TileFormParams", new Vector4(form != null ? 1f : 0f, 0f, 0f, 0f));
                var shore = TerrainTileShore.Map(terrain.terrainData);   // none on a tile away from water
                shader.SetTexture(kernel, "_TileShore", shore != null ? shore : Texture2D.blackTexture);
                shader.SetVector("_TileShoreParams", new Vector4(shore != null ? 1f : 0f, 0f, 0f, 0f));
                shader.SetTexture(kernel, "_Control", controlTarget);
                shader.SetTexture(kernel, "_Weights", weightsTarget);
                shader.SetTexture(kernel, "_Cover", coverTarget);
                shader.Dispatch(kernel, GROUPS, GROUPS, 1);

                var data = terrain.terrainData;
                TerrainTileMaps.GetOrCreateControl(data, out var control, out var weights, out var cover);
                Undo.RegisterCompleteObjectUndo(new UnityEngine.Object[] { control, weights, cover }, "Auto-Paint Terrain");
                readback = new Texture2D(TILE_SIDE, TILE_SIDE, TextureFormat.RGBA32, false, true);
                Copy(controlTarget, readback, control);
                Copy(weightsTarget, readback, weights);
                Copy(coverTarget, readback, cover);
                EditorUtility.SetDirty(control);
                EditorUtility.SetDirty(weights);
                EditorUtility.SetDirty(cover);
                EditorUtility.SetDirty(data);

                // Saving imports the asset, which can replace the sub-asset objects, so bind the ones it holds afterwards.
                AssetDatabase.SaveAssetIfDirty(data);
                TerrainTileMaps.TryGetControl(data, out control, out weights);
                TerrainTileMaps.TryGetCover(data, out cover);
                Undo.RecordObject(paint, "Auto-Paint Terrain");
                paint.EditorAssignControl(control, weights, cover);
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
                if (coverTarget != null) { coverTarget.Release(); UnityEngine.Object.DestroyImmediate(coverTarget); }
                if (readback != null) UnityEngine.Object.DestroyImmediate(readback);
            }
        }

        /// <summary>
        /// Auto-paints only the samples where mask is true (257 x 257, row = Z); every other sample of the control, weights and
        /// cover maps keeps the value it had. A tile with no paint yet gets the empty maps (material 255) outside the mask.
        /// </summary>
        internal static void PaintTileWithin(Terrain terrain, ComputeShader shader, bool[] mask)
        {
            var data = terrain.terrainData;
            TerrainTileMaps.GetOrCreateControl(data, out var control, out var weights, out var cover);
            AssetDatabase.SaveAssetIfDirty(data);
            TerrainTileMaps.TryGetControl(data, out control, out weights);
            TerrainTileMaps.TryGetCover(data, out cover);
            var oldControl = control.GetRawTextureData<byte>().ToArray();
            var oldWeights = weights.GetRawTextureData<byte>().ToArray();
            var oldCover = cover.GetRawTextureData<byte>().ToArray();

            PaintTile(terrain, shader);

            // Saving imports the asset, which can replace the sub-asset objects, so take the ones it holds now.
            TerrainTileMaps.TryGetControl(data, out control, out weights);
            TerrainTileMaps.TryGetCover(data, out cover);
            Restore(control, oldControl, mask);
            Restore(weights, oldWeights, mask);
            Restore(cover, oldCover, mask);
            EditorUtility.SetDirty(control);
            EditorUtility.SetDirty(weights);
            EditorUtility.SetDirty(cover);
            EditorUtility.SetDirty(data);
            AssetDatabase.SaveAssetIfDirty(data);
        }

        // Puts back the old pixels wherever the mask is false.
        private static void Restore(Texture2D texture, byte[] old, bool[] mask)
        {
            var raw = texture.GetRawTextureData<byte>();
            for (var i = 0; i < mask.Length; i++)
            {
                if (mask[i]) continue;
                var p = i * 4;
                raw[p] = old[p];
                raw[p + 1] = old[p + 1];
                raw[p + 2] = old[p + 2];
                raw[p + 3] = old[p + 3];
            }
            texture.Apply(false, false);
        }

        /// <summary>Paints every terrain with one cancelable progress bar; returns how many were painted.</summary>
        internal static int PaintTiles(IReadOnlyList<Terrain> terrains, ComputeShader shader)
        {
            var painted = 0;
            try
            {
                foreach (var terrain in terrains)
                {
                    if (EditorUtility.DisplayCancelableProgressBar("Auto-Paint Terrain", terrain.name, (float)painted / terrains.Count)) break;
                    PaintTile(terrain, shader);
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
            paint.EditorAssignControl(null, null, null);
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
            var cache = new Dictionary<TerrainData, float[,]>();
            float[,] Samples(TerrainData data, float baseY)
            {
                if (!cache.TryGetValue(data, out var h))
                {
                    var raw = data.GetHeights(0, 0, TILE_SIDE, TILE_SIDE);
                    h = new float[TILE_SIDE, TILE_SIDE];
                    for (var z = 0; z < TILE_SIDE; z++)
                        for (var x = 0; x < TILE_SIDE; x++) h[z, x] = baseY + raw[z, x] * data.size.y;
                    cache[data] = h;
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

            // A neighbour whose scene is not open is read from its exported data, which stands at the same base height.
            var component = terrain.GetComponent<TerrainTileComponent>();
            TerrainData NeighbourData(int dx, int dz)
            {
                var neighbour = Neighbour(dx, dz);
                if (neighbour != null) return neighbour.terrainData;
                if (component == null) return null;
                var data = AssetDatabase.LoadAssetAtPath<TerrainData>(TerrainChunkExport.DataPath(component.TileX + dx, component.TileZ + dz));
                return data != null && data.heightmapResolution == TILE_SIDE && Mathf.Approximately(data.size.y, terrain.terrainData.size.y) ? data : null;
            }

            const int LAST = TILE_SIDE - 1;
            var around = new TerrainData[9];
            for (var dz = -1; dz <= 1; dz++)
                for (var dx = -1; dx <= 1; dx++) around[(dz + 1) * 3 + dx + 1] = NeighbourData(dx, dz);
            var own = Samples(terrain.terrainData, terrain.transform.position.y);
            var heights = new float[HEIGHT_SIDE * HEIGHT_SIDE];
            for (var b = 0; b < HEIGHT_SIDE; b++)
                for (var a = 0; a < HEIGHT_SIDE; a++)
                {
                    int i = a - 1, j = b - 1;
                    int dx = i < 0 ? -1 : i > LAST ? 1 : 0, dz = j < 0 ? -1 : j > LAST ? 1 : 0;
                    var source = around[(dz + 1) * 3 + dx + 1];
                    heights[b * HEIGHT_SIDE + a] = source != null
                        ? Samples(source, terrain.transform.position.y)[j - dz * LAST, i - dx * LAST]
                        : own[Mathf.Clamp(j, 0, LAST), Mathf.Clamp(i, 0, LAST)];
                }
            return heights;
        }
    }
}
