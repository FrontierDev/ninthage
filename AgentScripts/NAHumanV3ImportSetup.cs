using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

public static class NAHumanV3ImportSetup
{
    private const string Root = "Assets/Art/Models/HumanBases/Continuous_v3";
    private const string TextureRoot = Root + "/Textures";
    private const string MaterialRoot = Root + "/Materials";

    public static object Run()
    {
        AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
        if (AssetDatabase.IsValidFolder(MaterialRoot) == false)
            AssetDatabase.CreateFolder(Root, "Materials");

        ConfigureTexture("NA_Human_Male_Skin_BaseColor_Stylized_v3.png", TextureImporterType.Default, true);
        ConfigureTexture("NA_Human_Female_Skin_BaseColor_Stylized_v3.png", TextureImporterType.Default, true);
        ConfigureTexture("NA_Human_Male_Skin_Normal_v3.png", TextureImporterType.NormalMap, false);
        ConfigureTexture("NA_Human_Female_Skin_Normal_v3.png", TextureImporterType.NormalMap, false);
        ConfigureTexture("NA_Human_Male_Skin_Roughness_v3.png", TextureImporterType.Default, false);
        ConfigureTexture("NA_Human_Female_Skin_Roughness_v3.png", TextureImporterType.Default, false);

        Shader shader = Shader.Find("Ninth Age/Humanoid Body");
        if (shader == null || shader.isSupported == false)
            throw new InvalidOperationException("The existing Ninth Age/Humanoid Body shader is missing or unsupported.");

        var materials = new Dictionary<string, Material>();
        foreach (string sex in new[] { "Male", "Female" })
        {
            string baseName = "NA_Human_" + sex + "_Skin_BaseColor_Stylized_v3.png";
            string normalName = "NA_Human_" + sex + "_Skin_Normal_v3.png";
            string matName = "MAT_NA_Human_Skin_Review_" + sex + "_v3";
            string matPath = MaterialRoot + "/" + matName + ".mat";
            Texture2D baseMap = AssetDatabase.LoadAssetAtPath<Texture2D>(TextureRoot + "/" + baseName);
            Texture2D normalMap = AssetDatabase.LoadAssetAtPath<Texture2D>(TextureRoot + "/" + normalName);
            if (baseMap == null || normalMap == null)
                throw new InvalidOperationException("Missing imported skin texture for " + sex + ".");

            Material material = AssetDatabase.LoadAssetAtPath<Material>(matPath);
            if (material == null)
            {
                material = new Material(shader) { name = matName };
                AssetDatabase.CreateAsset(material, matPath);
            }
            else if (material.shader != shader)
            {
                material.shader = shader;
            }
            material.SetColor("_BaseColor", Color.white);
            material.SetTexture("_BaseMap", baseMap);
            material.SetTexture("_BumpMap", normalMap);
            material.SetFloat("_BumpScale", 0.22f);
            material.SetFloat("_Smoothness", 0.28f);
            EditorUtility.SetDirty(material);
            materials.Add(sex, material);
        }

        AssetDatabase.SaveAssets();
        var modelReports = new List<object>();
        foreach (string sex in new[] { "Male", "Female" })
        {
            string modelPath = Root + "/NA_Human_" + sex + "_Continuous_v3.fbx";
            ModelImporter importer = AssetImporter.GetAtPath(modelPath) as ModelImporter;
            if (importer == null)
                throw new InvalidOperationException("Unity did not create a ModelImporter for " + modelPath);
            importer.importAnimation = true;
            importer.animationType = ModelImporterAnimationType.Human;
            importer.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
            importer.importBlendShapes = true;
            importer.optimizeGameObjects = false;
            importer.meshCompression = ModelImporterMeshCompression.Off;
            importer.maxBonesPerVertex = 4;
            importer.importTangents = ModelImporterTangents.CalculateMikk;
            importer.useFileScale = true;
            importer.SaveAndReimport();

            Material embedded = AssetDatabase.LoadAllAssetsAtPath(modelPath)
                .OfType<Material>()
                .FirstOrDefault(m => m.name == "MAT_NA_Human_Skin_Review_" + sex + "_v3");
            if (embedded == null)
                throw new InvalidOperationException("Unity did not find the source skin material in " + modelPath);
            var identifier = new AssetImporter.SourceAssetIdentifier(typeof(Material), embedded.name);
            importer.AddRemap(identifier, materials[sex]);
            importer.SaveAndReimport();

            GameObject model = AssetDatabase.LoadAssetAtPath<GameObject>(modelPath);
            if (model == null)
                throw new InvalidOperationException("Unity did not load the imported model root: " + modelPath);
            Avatar avatar = AssetDatabase.LoadAllAssetsAtPath(modelPath).OfType<Avatar>().FirstOrDefault();
            var renderers = model.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            var rendererReports = new List<object>();
            foreach (SkinnedMeshRenderer renderer in renderers)
            {
                Mesh mesh = renderer.sharedMesh;
                if (mesh == null)
                    throw new InvalidOperationException("Skinned renderer has no mesh: " + renderer.name);
                ulong triangleCount = 0;
                for (int s = 0; s < mesh.subMeshCount; s++)
                    triangleCount += mesh.GetIndexCount(s) / 3;
                var blendNames = new string[mesh.blendShapeCount];
                for (int i = 0; i < blendNames.Length; i++)
                    blendNames[i] = mesh.GetBlendShapeName(i);
                rendererReports.Add(new
                {
                    renderer = renderer.name,
                    vertices = mesh.vertexCount,
                    triangles = triangleCount,
                    uv0 = mesh.HasVertexAttribute(VertexAttribute.TexCoord0),
                    bones = renderer.bones.Length,
                    blendShapes = blendNames,
                    materials = Array.ConvertAll(renderer.sharedMaterials, m => m == null ? "<null>" : m.name + " [" + (m.shader == null ? "no shader" : m.shader.name) + "]")
                });
            }
            if (avatar == null || avatar.isValid == false || avatar.isHuman == false)
                throw new InvalidOperationException("Unity did not build a valid Humanoid Avatar for " + sex + ".");
            modelReports.Add(new
            {
                sex,
                animationType = importer.animationType.ToString(),
                blendShapesEnabled = importer.importBlendShapes,
                avatarValid = avatar.isValid,
                avatarHuman = avatar.isHuman,
                renderers = rendererReports.ToArray()
            });
        }
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
        return new { models = modelReports.ToArray(), materialPaths = new[] { MaterialRoot + "/MAT_NA_Human_Skin_Review_Male_v3.mat", MaterialRoot + "/MAT_NA_Human_Skin_Review_Female_v3.mat" } };
    }

    private static void ConfigureTexture(string filename, TextureImporterType type, bool srgb)
    {
        string path = TextureRoot + "/" + filename;
        TextureImporter importer = AssetImporter.GetAtPath(path) as TextureImporter;
        if (importer == null)
            throw new InvalidOperationException("Unity did not create a TextureImporter for " + path);
        importer.textureType = type;
        importer.sRGBTexture = srgb;
        importer.mipmapEnabled = true;
        importer.SaveAndReimport();
    }
}

