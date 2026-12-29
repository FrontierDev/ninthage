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
    /// an asset beside the tile's water. The upright banks of its upland streams (TerrainTileStreamBanks) are sections of the same child, which
    /// collide on their own. All belong to the water: applied, rebuilt and removed with it.
    /// </summary>
    internal static class TerrainTileBoulderObjects
    {
        internal const string OBJECT_NAME = "Boulders";
        private const float LOD1_METRES = 35f;      // full boulders to here, then simple ones without shadows
        private const float LOD2_METRES = 80f;      // to here, then only the large ones, simpler still
        private const float CULL_METRES = 200f;     // none drawn past here

        private const string BANK_MATERIAL_PATH = "Assets/Materials/mat_road_stone.mat";     // of road cuts: its shader draws the peat too

        internal static string AssetPath(int x, int z) => $"{TerrainTileWaterApply.FOLDER}/BoulderTile_{x}_{z}.asset";

        /// <summary>
        /// Rebuilds the boulders of an open tile on its ground as it is now, or removes them when no river has any there. Returns the
        /// ones that stand in the water. <paramref name="ground"/> gives the world Y of the ground on this tile and the ones around it. Does not save the scene.
        /// </summary>
        internal static IReadOnlyList<TerrainTileWaterRocks.Rock> Apply(Terrain terrain, int x, int z, IReadOnlyList<WaterBody> bodies, Func<float, float, float> ground)
        {
            var terrainObject = terrain.gameObject;
            var originY = terrainObject.transform.position.y;
            // Whoever made a ford has cleared the boulders out of it.
            var roads = TerrainTileRoadApply.On(x, z);
            var fords = RoadCrossings.Fords(roads, bodies);
            var result = TerrainTileBoulders.Build(bodies, x, z, originY, (wx, wz) => terrain.SampleHeight(new Vector3(wx, 0f, wz)) + originY, place => RoadCrossings.InFord(roads, fords, place));
            var banks = TerrainTileStreamBanks.Build(bodies, x, z, originY, ground, out var turf);
            if (turf != null && result != null) TerrainTileStreamBanks.Clear(turf, result.Collision, x, z, originY, ground);
            var assetPath = AssetPath(x, z);
            var child = terrainObject.transform.Find(OBJECT_NAME);
            if (child != null) UnityEngine.Object.DestroyImmediate(child.gameObject);
            if (File.Exists(assetPath)) AssetDatabase.DeleteAsset(assetPath);
            var painted = terrainObject.TryGetComponent<TerrainTilePaint>(out var paint);
            if (result == null && banks == null && turf == null)
            {
                if (painted) Assign(paint, Array.Empty<Renderer>(), null);
                return Array.Empty<TerrainTileWaterRocks.Rock>();
            }

            if (!AssetDatabase.IsValidFolder(TerrainTileWaterApply.FOLDER))
                AssetDatabase.CreateFolder(TerrainChunkExport.SCENE_FOLDER, TerrainTileWaterApply.FOLDER_NAME);
            var collision = Write(result != null ? result.Collision : new TerrainTileBoulders.MeshData(), OBJECT_NAME);
            AssetDatabase.CreateAsset(collision, assetPath);
            child = new GameObject(OBJECT_NAME) { layer = terrainObject.layer }.transform;
            child.SetParent(terrainObject.transform, false);
            var material = painted
                ? AssetDatabase.LoadAssetAtPath<Material>(TerrainChunkExport.TALUS_MATERIAL_PATH)
                : GraphicsSettings.currentRenderPipeline.defaultMaterial;
            var renderers = new List<Renderer>();
            foreach (var section in result != null ? result.Sections : new List<TerrainTileBoulders.Section>())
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
            if (banks != null)
            {
                var stone = painted ? AssetDatabase.LoadAssetAtPath<Material>(BANK_MATERIAL_PATH) : null;
                if (stone == null) stone = material;
                for (var i = 0; i < banks.Length; i++)
                {
                    if (banks[i] == null) continue;
                    var name = $"Banks {i % TerrainTileStreamBanks.SECTIONS} {i / TerrainTileStreamBanks.SECTIONS}";
                    Mesh near = Write(banks[i].Near, name + " LOD0"), far = Write(banks[i].Far, name + " LOD1");
                    AssetDatabase.AddObjectToAsset(near, assetPath);
                    AssetDatabase.AddObjectToAsset(far, assetPath);
                    var first = renderers.Count;
                    TerrainChunkExport.AddRockSection(child, name, stone, terrainObject.layer, renderers, (near, TerrainTileStreamBanks.LOD1_METRES), (far, TerrainTileStreamBanks.CULL_METRES));
                    renderers[first].gameObject.AddComponent<MeshCollider>().sharedMesh = near;
                }
            }
            var turfMap = Turf();
            AssetDatabase.SaveAssets();
            if (result != null) child.gameObject.AddComponent<MeshCollider>().sharedMesh = collision;
            if (painted) Assign(paint, renderers.ToArray(), turfMap);
            return result != null ? result.Standing : Array.Empty<TerrainTileWaterRocks.Rock>();

            // Where the banks' turf lies over the ground, for the grass on it.
            Texture2D Turf()
            {
                if (turf == null) return null;
                var map = new Texture2D(TerrainTileStreamBanks.TURF_SIDE, TerrainTileStreamBanks.TURF_SIDE, TextureFormat.RG16, false, true)
                {
                    name = "Turf", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Point
                };
                map.SetPixelData(turf.Texels, 0);
                map.Apply(false, true);
                AssetDatabase.AddObjectToAsset(map, assetPath);
                return map;
            }
        }

        private static void Assign(TerrainTilePaint paint, Renderer[] renderers, Texture2D turf)
        {
            paint.EditorAssignBoulders(renderers, turf);
            paint.Rebind();
            EditorUtility.SetDirty(paint);
        }

        private static Mesh Write(RoadStones.Part part, string name)
        {
            var mesh = new Mesh { name = name, indexFormat = part.Vertices.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            mesh.SetVertices(part.Vertices);
            mesh.SetNormals(part.Normals);
            mesh.SetUVs(0, part.Centres);
            mesh.SetUVs(1, part.States);
            mesh.SetTriangles(part.Triangles, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Mesh Write(TerrainTileBoulders.MeshData data, string name)
        {
            var mesh = new Mesh { name = name };
            data.WriteTo(mesh);
            return mesh;
        }
    }
}
