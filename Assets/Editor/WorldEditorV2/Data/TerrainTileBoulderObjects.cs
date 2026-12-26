using System;
using System.Collections.Generic;
using System.IO;
using Game.Client.Rendering;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// Puts a tile's river boulders (TerrainTileBoulders) into its scene as a Boulders child of the Terrain object, built like
    /// Talus: one collision mesh on the ground layer, and cross-fading draw sections with the talus material. Their meshes lie in
    /// an asset beside the tile's water. They belong to the water: applied, rebuilt and removed with it.
    /// </summary>
    internal static class TerrainTileBoulderObjects
    {
        internal const string OBJECT_NAME = "Boulders";
        private const float LOD1_METRES = 35f;      // full boulders to here, then simple ones without shadows
        private const float LOD2_METRES = 80f;      // to here, then only the large ones, simpler still
        private const float CULL_METRES = 200f;     // none drawn past here

        internal static string AssetPath(int x, int z) => $"{TerrainTileWaterApply.FOLDER}/BoulderTile_{x}_{z}.asset";

        /// <summary>
        /// Rebuilds the boulders of an open tile on its ground as it is now, or removes them when no river has any there. Returns the
        /// ones that stand in the water. Does not save the scene.
        /// </summary>
        internal static IReadOnlyList<TerrainTileWaterRocks.Rock> Apply(Terrain terrain, int x, int z, IReadOnlyList<WaterBody> bodies)
        {
            var terrainObject = terrain.gameObject;
            var originY = terrainObject.transform.position.y;
            var result = TerrainTileBoulders.Build(bodies, x, z, originY, (wx, wz) => terrain.SampleHeight(new Vector3(wx, 0f, wz)) + originY);
            var assetPath = AssetPath(x, z);
            var child = terrainObject.transform.Find(OBJECT_NAME);
            if (child != null) UnityEngine.Object.DestroyImmediate(child.gameObject);
            if (File.Exists(assetPath)) AssetDatabase.DeleteAsset(assetPath);
            var painted = terrainObject.TryGetComponent<TerrainTilePaint>(out var paint);
            if (result == null)
            {
                if (painted) Assign(paint, Array.Empty<Renderer>());
                return Array.Empty<TerrainTileWaterRocks.Rock>();
            }

            if (!AssetDatabase.IsValidFolder(TerrainTileWaterApply.FOLDER))
                AssetDatabase.CreateFolder(TerrainChunkExport.SCENE_FOLDER, TerrainTileWaterApply.FOLDER_NAME);
            var collision = Write(result.Collision, OBJECT_NAME);
            AssetDatabase.CreateAsset(collision, assetPath);
            child = new GameObject(OBJECT_NAME) { layer = terrainObject.layer }.transform;
            child.SetParent(terrainObject.transform, false);
            var material = painted
                ? AssetDatabase.LoadAssetAtPath<Material>(TerrainChunkExport.TALUS_MATERIAL_PATH)
                : GraphicsSettings.currentRenderPipeline.defaultMaterial;
            var renderers = new List<Renderer>();
            foreach (var section in result.Sections)
            {
                Mesh Level(TerrainTileBoulders.MeshData data, int level)
                {
                    if (data.Vertices.Count == 0) return null;
                    var mesh = Write(data, $"Boulders {section.X} {section.Z} LOD{level}");
                    AssetDatabase.AddObjectToAsset(mesh, assetPath);
                    return mesh;
                }
                TerrainChunkExport.AddRockSection(child, $"Section {section.X} {section.Z}", material, terrainObject.layer, renderers,
                    (Level(section.Lod0, 0), LOD1_METRES), (Level(section.Lod1, 1), LOD2_METRES), (Level(section.Lod2, 2), CULL_METRES));
            }
            AssetDatabase.SaveAssets();
            child.gameObject.AddComponent<MeshCollider>().sharedMesh = collision;
            if (painted) Assign(paint, renderers.ToArray());
            return result.Standing;
        }

        private static void Assign(TerrainTilePaint paint, Renderer[] renderers)
        {
            paint.EditorAssignBoulders(renderers);
            paint.Rebind();
            EditorUtility.SetDirty(paint);
        }

        private static Mesh Write(TerrainTileBoulders.MeshData data, string name)
        {
            var mesh = new Mesh { name = name };
            data.WriteTo(mesh);
            return mesh;
        }
    }
}
