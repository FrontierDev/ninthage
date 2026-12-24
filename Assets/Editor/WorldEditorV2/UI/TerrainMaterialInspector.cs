using System;
using System.Collections.Generic;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    [CustomEditor(typeof(TerrainMaterial))]
    [CanEditMultipleObjects]
    internal sealed class TerrainMaterialInspector : UnityEditor.Editor
    {
        private const float THUMBNAIL = 64f;
        private const int PACK_SIZE = 1024;

        private SerializedProperty _albedo, _normal, _normalConvention, _surface, _surfaceKind, _occlusion, _height;
        private SerializedProperty _tileSize, _normalStrength, _smoothness, _metallic, _heightContrast, _tintVariation, _transition, _surfaceLevel;
        private SerializedProperty _grassDensity, _stoneDensity, _stoneMaterial;

        private void OnEnable()
        {
            _albedo = serializedObject.FindProperty("_albedo");
            _normal = serializedObject.FindProperty("_normal");
            _normalConvention = serializedObject.FindProperty("_normalConvention");
            _surface = serializedObject.FindProperty("_surface");
            _surfaceKind = serializedObject.FindProperty("_surfaceKind");
            _occlusion = serializedObject.FindProperty("_occlusion");
            _height = serializedObject.FindProperty("_height");
            _tileSize = serializedObject.FindProperty("_tileSize");
            _normalStrength = serializedObject.FindProperty("_normalStrength");
            _smoothness = serializedObject.FindProperty("_smoothness");
            _metallic = serializedObject.FindProperty("_metallic");
            _heightContrast = serializedObject.FindProperty("_heightContrast");
            _tintVariation = serializedObject.FindProperty("_tintVariation");
            _transition = serializedObject.FindProperty("_transition");
            _surfaceLevel = serializedObject.FindProperty("_surfaceLevel");
            _grassDensity = serializedObject.FindProperty("_grassDensity");
            _stoneDensity = serializedObject.FindProperty("_stoneDensity");
            _stoneMaterial = serializedObject.FindProperty("_stoneMaterial");
        }

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            EditorGUILayout.LabelField("Maps", EditorStyles.boldLabel);
            DrawMapRow("Albedo", _albedo, null, null);
            DrawMapRow("Normal", _normal, _normalConvention, "Normal convention");
            DrawMapRow("Roughness / smoothness", _surface, _surfaceKind, "Map holds");
            DrawMapRow("Ambient occlusion", _occlusion, null, null);
            DrawMapRow("Height", _height, null, null);

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Values", EditorStyles.boldLabel);
            EditorGUILayout.PropertyField(_tileSize, new GUIContent("Tile size (m)"));
            EditorGUILayout.PropertyField(_normalStrength, new GUIContent("Normal strength"));
            if (_surface.objectReferenceValue == null)
                EditorGUILayout.PropertyField(_smoothness, new GUIContent("Smoothness"));
            EditorGUILayout.PropertyField(_metallic, new GUIContent("Metallic"));
            EditorGUILayout.PropertyField(_heightContrast, new GUIContent("Height blend contrast"));
            EditorGUILayout.PropertyField(_tintVariation, new GUIContent("Tint variation"));
            EditorGUILayout.PropertyField(_transition, new GUIContent("Transition",
                "How this material meets its neighbours. Soft: smooth blend (grass, dirt). Sharp: crisp edge broken up by the height maps (rock). Scatter: clumped patches (scree, gravel)."));
            EditorGUILayout.PropertyField(_surfaceLevel, new GUIContent("Surface level (m)",
                "Where this material's surface sits relative to its neighbours, in metres. Negative sinks it (dirt, mud), positive raises it (scree, rock). Higher materials overlap lower ones at their edges and, within about 30 m, stand out in relief. Rebuild the material arrays after changing it."));
            EditorGUILayout.PropertyField(_grassDensity, new GUIContent("Grass density",
                "How much grass grows where this material is painted: 0 none (rock, scree, sand), 1 full (meadow grass). Blends with its neighbours, so grass thins out across dirt edges. Rebuild the material arrays after changing it."));
            EditorGUILayout.PropertyField(_stoneDensity, new GUIContent("Stone density",
                "How many small stones lie where this material is painted: 1 on scree, about 0.3 on dirt, a few in grass, 0 on sand and snow. Rebuild the material arrays after changing it."));
            EditorGUILayout.PropertyField(_stoneMaterial, new GUIContent("Stone material",
                "The terrain material the stones are textured with, usually the rock face material. It must be assigned in a texture slot so it is packed. Empty uses this material."));
            serializedObject.ApplyModifiedProperties();

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Checks", EditorStyles.boldLabel);
            var messages = Checks((TerrainMaterial)target);
            EditorGUILayout.HelpBox(messages.Count == 0 ? "Ready to pack." : string.Join("\n", messages),
                messages.Count == 0 ? MessageType.Info : MessageType.Warning);
        }

        private static void DrawMapRow(string label, SerializedProperty map, SerializedProperty choice, string choiceLabel)
        {
            EditorGUILayout.BeginHorizontal();
            var texture = map.objectReferenceValue as Texture2D;
            var rect = GUILayoutUtility.GetRect(THUMBNAIL, THUMBNAIL, GUILayout.Width(THUMBNAIL), GUILayout.Height(THUMBNAIL));
            if (texture != null)
            {
                var preview = AssetPreview.GetAssetPreview(texture);
                EditorGUI.DrawPreviewTexture(rect, preview != null ? preview : texture);
            }
            else EditorGUI.DrawRect(rect, new Color(.3f, .3f, .3f));
            EditorGUILayout.BeginVertical();
            EditorGUILayout.LabelField(label, EditorStyles.miniBoldLabel);
            EditorGUILayout.PropertyField(map, GUIContent.none);
            if (choice != null) EditorGUILayout.PropertyField(choice, new GUIContent(choiceLabel));
            EditorGUILayout.EndVertical();
            EditorGUILayout.EndHorizontal();
        }

        private static List<string> Checks(TerrainMaterial material)
        {
            var messages = new List<string>();
            if (material.Albedo == null)
                messages.Add("Without an albedo map this material is skipped when the arrays are built.");
            CheckSize(messages, "Albedo", material.Albedo);
            CheckSize(messages, "Normal", material.Normal);
            CheckSize(messages, "Roughness / smoothness", material.Surface);
            CheckSize(messages, "Ambient occlusion", material.Occlusion);
            CheckSize(messages, "Height", material.Height);
            if (Importer(material.Normal) is { } normal && normal.textureType != TextureImporterType.NormalMap)
                messages.Add("Import the normal map as Normal map so it is decoded correctly.");
            if (Importer(material.Albedo) is { } albedo && !albedo.sRGBTexture)
                messages.Add("The albedo map should be imported as sRGB colour.");
            if (material.Height == null)
                messages.Add("Without a height map, height blending treats this material as flat.");
            return messages;
        }

        private static void CheckSize(List<string> messages, string map, Texture2D texture)
        {
            if (texture == null) return;
            if (texture.width != texture.height)
                messages.Add($"{map} is not square and will be stretched to a square.");
            var size = Math.Min(texture.width, texture.height);
            if (size < PACK_SIZE)
                messages.Add($"{map} is {size} px and will be upscaled to {PACK_SIZE}.");
        }

        private static TextureImporter Importer(Texture2D texture)
            => texture == null ? null : AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(texture)) as TextureImporter;
    }
}
