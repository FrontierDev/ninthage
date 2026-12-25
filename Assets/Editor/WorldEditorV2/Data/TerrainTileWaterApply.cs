using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>Builds each affected tile's water (TerrainTileWater) and parents it to the tile's Terrain object as a Water child.</summary>
    internal static class TerrainTileWaterApply
    {
        internal const string OBJECT_NAME = "Water";
        internal const string FOLDER_NAME = "Water";
        internal const string FOLDER = TerrainChunkExport.SCENE_FOLDER + "/" + FOLDER_NAME;
        internal const string BASE_MATERIAL_PATH = "Assets/Materials/mat_terrain_water.mat";

        private static readonly Regex AssetName = new(@"^WaterTile_(-?\d+)_(-?\d+)\.asset$", RegexOptions.Compiled);

        internal static string AssetPath(int x, int z) => $"{FOLDER}/WaterTile_{x}_{z}.asset";

        /// <summary>Every tile to rebuild: those any body's bounds touch, plus tiles that already have a water asset (so they can be cleaned).</summary>
        internal static List<Vector2Int> Tiles(WaterDocument document)
        {
            var tiles = new HashSet<Vector2Int>();
            foreach (var body in document.Bodies)
            {
                body.ChunkRange(out var x0, out var z0, out var x1, out var z1);
                for (var z = z0; z <= z1; z++)
                    for (var x = x0; x <= x1; x++) tiles.Add(new Vector2Int(x, z));
            }
            if (Directory.Exists(FOLDER))
                foreach (var file in Directory.GetFiles(FOLDER, "WaterTile_*.asset"))
                {
                    var match = AssetName.Match(Path.GetFileName(file));
                    if (match.Success) tiles.Add(new Vector2Int(int.Parse(match.Groups[1].Value), int.Parse(match.Groups[2].Value)));
                }
            var list = new List<Vector2Int>(tiles);
            list.Sort((a, b) => a.y != b.y ? a.y.CompareTo(b.y) : a.x.CompareTo(b.x));
            return list;
        }

        /// <summary>
        /// Rebuilds tile (<paramref name="x"/>, <paramref name="z"/>) from <paramref name="bodies"/> (valid outlines only) and saves its scene.
        /// Returns null when done, or a sentence saying why the tile was skipped. Throws <see cref="InvalidOperationException"/> when the base material is missing.
        /// </summary>
        internal static string Apply(int x, int z, IReadOnlyList<WaterBody> bodies)
        {
            var baseMaterial = AssetDatabase.LoadAssetAtPath<Material>(BASE_MATERIAL_PATH);
            if (baseMaterial == null) throw new InvalidOperationException($"{BASE_MATERIAL_PATH} is missing.");

            var scenePath = TerrainChunkExport.ScenePath(x, z);
            if (!File.Exists(scenePath)) return $"World_{x}_{z}: no exported scene, skipped.";
            var open = SceneManager.GetSceneByPath(scenePath);
            var wasOpen = open.IsValid() && open.isLoaded;
            if (wasOpen && open.isDirty) return $"World_{x}_{z}: open with unsaved changes, skipped. Save or close it and apply again.";
            var scene = wasOpen ? open : EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive);
            try
            {
                GameObject terrainObject = null;
                foreach (var root in scene.GetRootGameObjects())
                    if (root.name == TerrainChunkExport.TERRAIN_OBJECT_NAME && root.GetComponent<Terrain>() != null) { terrainObject = root; break; }
                if (terrainObject == null) return $"World_{x}_{z}: no Terrain object, skipped.";

                var terrain = terrainObject.GetComponent<Terrain>();
                var originY = terrainObject.transform.position.y;
                var result = TerrainTileWater.Build(bodies, x, z, originY, (wx, wz) => terrain.SampleHeight(new Vector3(wx, 0f, wz)) + originY);
                var assetPath = AssetPath(x, z);
                var child = terrainObject.transform.Find(OBJECT_NAME);

                if (result == null)
                {
                    if (child == null && !File.Exists(assetPath)) return null;
                    if (child != null) UnityEngine.Object.DestroyImmediate(child.gameObject);
                    EditorSceneManager.MarkSceneDirty(scene);
                    EditorSceneManager.SaveScene(scene);
                    AssetDatabase.DeleteAsset(assetPath);
                    return null;
                }

                if (!AssetDatabase.IsValidFolder(FOLDER)) AssetDatabase.CreateFolder(TerrainChunkExport.SCENE_FOLDER, FOLDER_NAME);
                AssetDatabase.DeleteAsset(assetPath);
                var mesh = new Mesh { name = OBJECT_NAME, indexFormat = result.Vertices.Length > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
                mesh.SetVertices(result.Vertices);
                mesh.SetUVs(0, result.Uvs);
                mesh.SetTriangles(result.Triangles, 0);
                mesh.RecalculateNormals();
                mesh.RecalculateBounds();
                var depth = new Texture2D(TerrainTileWater.DEPTH_SIDE, TerrainTileWater.DEPTH_SIDE, TextureFormat.R8, false, true)
                {
                    name = "WaterDepth", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear
                };
                depth.SetPixelData(result.Depth, 0);
                depth.Apply(false, false);
                // A variant holding only this tile's depth map, so edits to the base material show on every lake at once.
                var material = new Material(baseMaterial) { name = OBJECT_NAME, parent = baseMaterial };
                material.RevertAllPropertyOverrides();
                material.SetTexture("_DepthMap", depth);
                AssetDatabase.CreateAsset(mesh, assetPath);
                AssetDatabase.AddObjectToAsset(depth, assetPath);
                AssetDatabase.AddObjectToAsset(material, assetPath);
                AssetDatabase.SaveAssets();

                if (child == null)
                {
                    child = new GameObject(OBJECT_NAME).transform;
                    child.SetParent(terrainObject.transform, false);
                }
                child.gameObject.layer = terrainObject.layer;
                child.localPosition = Vector3.zero;
                child.localRotation = Quaternion.identity;
                child.localScale = Vector3.one;
                if (!child.TryGetComponent<MeshFilter>(out var filter)) filter = child.gameObject.AddComponent<MeshFilter>();
                filter.sharedMesh = mesh;
                if (!child.TryGetComponent<MeshRenderer>(out var renderer)) renderer = child.gameObject.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = material;
                renderer.shadowCastingMode = ShadowCastingMode.Off;
                renderer.receiveShadows = true;
                renderer.lightProbeUsage = LightProbeUsage.Off;
                EditorSceneManager.MarkSceneDirty(scene);
                EditorSceneManager.SaveScene(scene);
                return null;
            }
            finally
            {
                if (!wasOpen) EditorSceneManager.CloseScene(scene, true);
            }
        }
    }
}
