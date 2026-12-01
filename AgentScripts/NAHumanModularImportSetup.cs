using System;
using System.Collections.Generic;
using System.Linq;
using Game.Client.Characters;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

public static class NAHumanModularImportSetup
{
    private const string Root = "Assets/Art/Models/HumanBases/Modular_v1";
    private const string TextureRoot = Root + "/Textures";
    private const string MaterialRoot = Root + "/Materials";
    private const string PrefabRoot = Root + "/Prefabs";
    private const string SkinShaderName = "Ninth Age/Humanoid Body";
    private const string EyeShaderName = "Universal Render Pipeline/Lit";

    private static readonly string[] ToneNames = { "Porcelain", "Fair", "Light", "Medium", "Tan", "Deep" };
    private static readonly Color[] ToneColors =
    {
        new Color(1.00f, 0.91f, 0.84f, 1f),
        new Color(0.96f, 0.79f, 0.68f, 1f),
        new Color(0.84f, 0.64f, 0.49f, 1f),
        new Color(0.67f, 0.45f, 0.32f, 1f),
        new Color(0.50f, 0.30f, 0.20f, 1f),
        new Color(0.32f, 0.18f, 0.13f, 1f)
    };

    public static object Run()
    {
        AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
        ConfigureTexture("NA_Human_Male_Skin_BaseColor_v1.png", TextureImporterType.Default, true);
        ConfigureTexture("NA_Human_Female_Skin_BaseColor_v1.png", TextureImporterType.Default, true);
        ConfigureTexture("NA_Human_Male_Skin_AnatomicalNormal_v1.png", TextureImporterType.NormalMap, false);
        ConfigureTexture("NA_Human_Female_Skin_AnatomicalNormal_v1.png", TextureImporterType.NormalMap, false);
        ConfigureTexture("NA_Human_Male_Skin_Roughness_v1.png", TextureImporterType.Default, false);
        ConfigureTexture("NA_Human_Female_Skin_Roughness_v1.png", TextureImporterType.Default, false);

        Shader skinShader = Shader.Find(SkinShaderName);
        if (skinShader == null || !skinShader.isSupported)
            throw new InvalidOperationException("The Ninth Age/Humanoid Body shader is missing or unsupported.");
        Shader eyeShader = Shader.Find(EyeShaderName);
        if (eyeShader == null || !eyeShader.isSupported)
            throw new InvalidOperationException("The URP Lit shader is missing or unsupported.");

        Material eyeMaterial = CreateEyeMaterial(eyeShader);
        var reports = new List<object>();
        foreach (string sex in new[] { "Male", "Female" })
        {
            Texture2D baseMap = LoadTexture("NA_Human_" + sex + "_Skin_BaseColor_v1.png");
            Texture2D normalMap = LoadTexture("NA_Human_" + sex + "_Skin_AnatomicalNormal_v1.png");
            if (baseMap == null || normalMap == null)
                throw new InvalidOperationException("Missing base-colour or anatomical-normal map for " + sex + ".");

            Material[] palette = CreateSkinPalette(sex, skinShader, baseMap, normalMap);
            string modelPath = Root + "/NA_Human_" + sex + "_Modular_Face_v1.fbx";
            ModelImporter importer = AssetImporter.GetAtPath(modelPath) as ModelImporter;
            if (importer == null)
                throw new InvalidOperationException("No ModelImporter exists for " + modelPath + ".");

            importer.importAnimation = true;
            importer.animationType = ModelImporterAnimationType.Human;
            importer.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
            importer.importBlendShapes = true;
            importer.importNormals = ModelImporterNormals.Import;
            importer.importTangents = ModelImporterTangents.Import;
            importer.optimizeGameObjects = false;
            importer.meshCompression = ModelImporterMeshCompression.Off;
            importer.maxBonesPerVertex = 4;
            importer.indexFormat = ModelImporterIndexFormat.Auto;
            importer.useFileScale = true;
            importer.globalScale = 1f;
            importer.importCameras = false;
            importer.importLights = false;
            importer.SaveAndReimport();

            importer = AssetImporter.GetAtPath(modelPath) as ModelImporter;
            if (importer == null)
                throw new InvalidOperationException("ModelImporter disappeared after reimport: " + modelPath + ".");
            var embeddedMaterials = AssetDatabase.LoadAllAssetsAtPath(modelPath).OfType<Material>().ToArray();
            string skinSourceName = "MAT_NA_Human_Modular_Face_" + sex + "_v1";
            Material embeddedSkin = embeddedMaterials.FirstOrDefault(m => m.name == skinSourceName);
            Material embeddedEyes = embeddedMaterials.FirstOrDefault(m => m.name == "MAT_NA_Human_Eyes_Option_A_v1");
            if (embeddedSkin == null || embeddedEyes == null)
                throw new InvalidOperationException("FBX source materials were not found for " + sex + ": " + string.Join(", ", embeddedMaterials.Select(m => m.name)));
            importer.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), embeddedSkin.name), palette[(int)HumanSkinTone.Light]);
            importer.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), embeddedEyes.name), eyeMaterial);
            importer.SaveAndReimport();

            GameObject model = AssetDatabase.LoadAssetAtPath<GameObject>(modelPath);
            Avatar avatar = AssetDatabase.LoadAllAssetsAtPath(modelPath).OfType<Avatar>().FirstOrDefault();
            if (model == null)
                throw new InvalidOperationException("Unity did not load the imported model root for " + sex + ".");
            if (avatar == null || !avatar.isValid || !avatar.isHuman)
                throw new InvalidOperationException("Unity did not create a valid Humanoid Avatar for " + sex + ".");

            string[] expectedKeys = ExpectedBodyKeys(sex);
            var rendererReports = InspectRenderers(sex, model, expectedKeys, palette, eyeMaterial);
            if (rendererReports.Count != 6)
                throw new InvalidOperationException(sex + " should import six modular skinned renderers; got " + rendererReports.Count + ".");

            string prefabPath = PrefabRoot + "/NA_Human_" + sex + "_Modular_v1.prefab";
            if (AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath) != null)
                throw new InvalidOperationException("Refusing to overwrite existing prefab: " + prefabPath);
            GameObject prefab = CreatePrefabWithoutTouchingOpenScene(sex, model, avatar, palette, prefabPath);

            Bounds bounds = CombinedBounds(model.GetComponentsInChildren<SkinnedMeshRenderer>(true));
            reports.Add(new
            {
                sex,
                animationType = importer.animationType.ToString(),
                avatarValid = avatar.isValid,
                avatarHuman = avatar.isHuman,
                rootScale = model.transform.localScale,
                boundsMin = bounds.min,
                boundsMax = bounds.max,
                heightMeters = bounds.size.y,
                triangles = rendererReports.Aggregate(0UL, (sum, r) => sum + r.Triangles),
                renderers = rendererReports.Select(r => (object)new { r.Name, r.Vertices, r.Triangles, r.Uv0, r.Tangents, r.BlendShapeCount, r.HasFaceKeys, r.Material }).ToArray(),
                prefabPath = AssetDatabase.GetAssetPath(prefab),
                skinPalette = palette.Select(AssetDatabase.GetAssetPath).ToArray()
            });
        }

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
        return new { models = reports.ToArray(), eyeMaterial = AssetDatabase.GetAssetPath(eyeMaterial) };
    }

    private static string[] ExpectedBodyKeys(string sex)
    {
        var keys = new List<string>
        {
            "Body_Weight_Lower", "Body_Weight_Higher", "Body_Muscle_Lower", "Body_Muscle_Higher",
            "Biceps_Girth_Lower", "Biceps_Girth_Higher", "Waist_Girth_Lower", "Waist_Girth_Higher",
            "Shoulder_Breadth_Lower", "Shoulder_Breadth_Higher", "Torso_Depth_Lower", "Torso_Depth_Higher",
            "Hip_Girth_Lower", "Hip_Girth_Higher", "Thigh_Girth_Lower", "Thigh_Girth_Higher",
            "Calf_Girth_Lower", "Calf_Girth_Higher", "Neck_Girth_Lower", "Neck_Girth_Higher"
        };
        if (sex == "Female")
        {
            keys.Add("Bust_Size_Lower");
            keys.Add("Bust_Size_Higher");
            keys.Add("Glute_Volume_Lower");
            keys.Add("Glute_Volume_Higher");
        }
        return keys.ToArray();
    }

    private static List<RendererReport> InspectRenderers(string sex, GameObject model, string[] expectedKeys, Material[] palette, Material eyeMaterial)
    {
        var reports = new List<RendererReport>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        SkinnedMeshRenderer[] renderers = model.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        foreach (SkinnedMeshRenderer renderer in renderers)
        {
            Mesh mesh = renderer.sharedMesh;
            if (mesh == null)
                throw new InvalidOperationException("Skinned renderer has no mesh: " + renderer.name + ".");
            if (renderer.bones == null || renderer.bones.Length == 0)
                throw new InvalidOperationException("Skinned renderer has no armature bones: " + renderer.name + ".");
            bool isEyes = renderer.name.IndexOf("_Eyes_Option_", StringComparison.Ordinal) >= 0;
            string part = PartName(renderer.name);
            if (part == null || !seen.Add(part))
                throw new InvalidOperationException("Unexpected or duplicate modular renderer: " + renderer.name + ".");
            if (!mesh.HasVertexAttribute(VertexAttribute.TexCoord0))
                throw new InvalidOperationException("UV0 is missing on " + renderer.name + ".");
            bool tangents = mesh.HasVertexAttribute(VertexAttribute.Tangent);
            if (!isEyes && !tangents)
                throw new InvalidOperationException("Tangent data is missing from the skin renderer " + renderer.name + ".");

            string[] blendShapes = Enumerable.Range(0, mesh.blendShapeCount).Select(mesh.GetBlendShapeName).ToArray();
            bool hasFaceKeys = blendShapes.Any(name => name.StartsWith("Face_", StringComparison.Ordinal));
            if (hasFaceKeys)
                throw new InvalidOperationException("Face shape sliders must not be present: " + renderer.name + ".");
            if (isEyes && blendShapes.Length != 0)
                throw new InvalidOperationException("Eye option must be discrete and have no blend shapes: " + renderer.name + ".");
            if (!isEyes)
            {
                foreach (string required in expectedKeys)
                    if (!blendShapes.Contains(required, StringComparer.Ordinal))
                        throw new InvalidOperationException("Missing body control " + required + " on " + renderer.name + ".");
            }

            Material[] materials = renderer.sharedMaterials;
            if (materials.Length == 0 || materials.Any(m => m == null))
                throw new InvalidOperationException("A material slot is missing on " + renderer.name + ".");
            if (isEyes)
            {
                if (materials.Any(m => m.shader == null || m.shader.name != eyeMaterial.shader.name))
                    throw new InvalidOperationException("Eye material remap failed on " + renderer.name + ".");
            }
            else if (materials.Any(m => m.shader == null || m.shader.name != SkinShaderName))
            {
                throw new InvalidOperationException("Skin material remap failed on " + renderer.name + ".");
            }

            ulong triangleCount = 0;
            for (int submesh = 0; submesh < mesh.subMeshCount; submesh++)
                triangleCount += mesh.GetIndexCount(submesh) / 3;
            reports.Add(new RendererReport
            {
                Name = renderer.name,
                Vertices = mesh.vertexCount,
                Triangles = triangleCount,
                Uv0 = mesh.HasVertexAttribute(VertexAttribute.TexCoord0),
                Tangents = tangents,
                BlendShapeCount = blendShapes.Length,
                HasFaceKeys = hasFaceKeys,
                Material = string.Join(";", materials.Select(m => m.name))
            });
        }

        string[] requiredParts = { "Body", "Head", "Eyes", "Nose", "Ears", "Mouth" };
        foreach (string requiredPart in requiredParts)
            if (!seen.Contains(requiredPart))
                throw new InvalidOperationException("The " + sex + " import is missing the " + requiredPart + " part.");
        return reports;
    }

    private static string PartName(string name)
    {
        if (name.IndexOf("_Body_Skin_", StringComparison.Ordinal) >= 0) return "Body";
        if (name.IndexOf("_Head_Base_", StringComparison.Ordinal) >= 0) return "Head";
        if (name.IndexOf("_Eyes_Option_", StringComparison.Ordinal) >= 0) return "Eyes";
        if (name.IndexOf("_Nose_Option_", StringComparison.Ordinal) >= 0) return "Nose";
        if (name.IndexOf("_Ears_Option_", StringComparison.Ordinal) >= 0) return "Ears";
        if (name.IndexOf("_Mouth_Option_", StringComparison.Ordinal) >= 0) return "Mouth";
        return null;
    }

    private static GameObject CreatePrefabWithoutTouchingOpenScene(string sex, GameObject model, Avatar avatar, Material[] palette, string prefabPath)
    {
        Scene originalScene = SceneManager.GetActiveScene();
        Scene workScene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
        GameObject instance = null;
        try
        {
            SceneManager.SetActiveScene(workScene);
            instance = PrefabUtility.InstantiatePrefab(model, workScene) as GameObject;
            if (instance == null)
                throw new InvalidOperationException("Could not instantiate the imported " + sex + " model in the temporary scene.");
            instance.name = "NA_Human_" + sex + "_Modular_v1";
            Animator animator = instance.GetComponent<Animator>();
            if (animator == null)
                animator = instance.AddComponent<Animator>();
            animator.avatar = avatar;
            animator.applyRootMotion = false;

            NAHumanBodyControls controls = instance.AddComponent<NAHumanBodyControls>();
            controls.SetSkinToneMaterials(palette);
            controls.SetSkinTone(HumanSkinTone.Light);
            controls.SelectFaceOption(HumanFaceFeature.Eyes, 0);
            controls.SelectFaceOption(HumanFaceFeature.Nose, 0);
            controls.SelectFaceOption(HumanFaceFeature.Ears, 0);
            controls.SelectFaceOption(HumanFaceFeature.Mouth, 0);
            controls.SetControl(HumanBodyControl.Weight, 0.25f);
            VerifyControlWeight(instance, "Body_Weight_Lower", 50f, "Body_Weight_Higher", 0f);
            controls.SetControl(HumanBodyControl.Weight, 0.5f);
            VerifyControlWeight(instance, "Body_Weight_Lower", 0f, "Body_Weight_Higher", 0f);
            controls.ApplyAll();

            bool success;
            GameObject prefab = PrefabUtility.SaveAsPrefabAsset(instance, prefabPath, out success);
            if (!success || prefab == null)
                throw new InvalidOperationException("Unity could not save the " + sex + " prefab at " + prefabPath + ".");
            return prefab;
        }
        finally
        {
            if (instance != null)
                UnityEngine.Object.DestroyImmediate(instance);
            EditorSceneManager.CloseScene(workScene, true);
            if (originalScene.IsValid())
                SceneManager.SetActiveScene(originalScene);
        }
    }

    private static void VerifyControlWeight(GameObject root, string lowerName, float expectedLower, string higherName, float expectedHigher)
    {
        foreach (SkinnedMeshRenderer renderer in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            Mesh mesh = renderer.sharedMesh;
            if (mesh == null) continue;
            int lower = mesh.GetBlendShapeIndex(lowerName);
            int higher = mesh.GetBlendShapeIndex(higherName);
            if (lower < 0 || higher < 0) continue;
            if (Mathf.Abs(renderer.GetBlendShapeWeight(lower) - expectedLower) > 0.01f
                || Mathf.Abs(renderer.GetBlendShapeWeight(higher) - expectedHigher) > 0.01f)
                throw new InvalidOperationException("Body control mapping failed on " + renderer.name + ".");
        }
    }

    private static Bounds CombinedBounds(SkinnedMeshRenderer[] renderers)
    {
        if (renderers.Length == 0)
            throw new InvalidOperationException("No skinned renderers are available for bounds validation.");
        Bounds bounds = renderers[0].bounds;
        for (int i = 1; i < renderers.Length; i++)
            bounds.Encapsulate(renderers[i].bounds);
        return bounds;
    }

    private static Material[] CreateSkinPalette(string sex, Shader shader, Texture2D baseMap, Texture2D normalMap)
    {
        var materials = new Material[ToneNames.Length];
        for (int i = 0; i < ToneNames.Length; i++)
        {
            string materialName = "MAT_NA_Human_" + sex + "_" + ToneNames[i] + "_v1";
            string path = MaterialRoot + "/" + materialName + ".mat";
            if (AssetDatabase.LoadAssetAtPath<Material>(path) != null)
                throw new InvalidOperationException("Refusing to overwrite existing material: " + path);
            Material material = new Material(shader) { name = materialName };
            material.SetColor("_BaseColor", ToneColors[i]);
            material.SetTexture("_BaseMap", baseMap);
            material.SetTexture("_BumpMap", normalMap);
            material.SetFloat("_BumpScale", 0.22f);
            material.SetFloat("_Smoothness", 0.30f);
            AssetDatabase.CreateAsset(material, path);
            EditorUtility.SetDirty(material);
            materials[i] = material;
        }
        return materials;
    }

    private static Material CreateEyeMaterial(Shader shader)
    {
        string path = MaterialRoot + "/MAT_NA_Human_Eyes_Option_A_v1.mat";
        Material existing = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (existing != null)
            return existing;
        Material material = new Material(shader) { name = "MAT_NA_Human_Eyes_Option_A_v1" };
        material.SetColor("_BaseColor", new Color(0.91f, 0.84f, 0.76f, 1f));
        if (material.HasProperty("_Smoothness")) material.SetFloat("_Smoothness", 0.28f);
        AssetDatabase.CreateAsset(material, path);
        EditorUtility.SetDirty(material);
        return material;
    }

    private static Texture2D LoadTexture(string filename)
    {
        return AssetDatabase.LoadAssetAtPath<Texture2D>(TextureRoot + "/" + filename);
    }

    private static void ConfigureTexture(string filename, TextureImporterType type, bool srgb)
    {
        string path = TextureRoot + "/" + filename;
        TextureImporter importer = AssetImporter.GetAtPath(path) as TextureImporter;
        if (importer == null)
            throw new InvalidOperationException("No TextureImporter exists for " + path + ".");
        importer.textureType = type;
        importer.sRGBTexture = srgb;
        importer.mipmapEnabled = true;
        importer.maxTextureSize = 2048;
        importer.SaveAndReimport();
    }

    private sealed class RendererReport
    {
        public string Name;
        public int Vertices;
        public ulong Triangles;
        public bool Uv0;
        public bool Tangents;
        public int BlendShapeCount;
        public bool HasFaceKeys;
        public string Material;
    }
}

