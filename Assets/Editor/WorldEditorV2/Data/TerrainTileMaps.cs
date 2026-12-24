using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>The per-tile Auto-Paint control map: two 257 x 257 sub-assets of the tile's TerrainData.</summary>
    internal static class TerrainTileMaps
    {
        internal const int SIDE = 257;
        internal const string CONTROL_NAME = "Control", WEIGHTS_NAME = "Weights";
        private const byte NO_MATERIAL = 255;

        // Both sub-assets, or false when either is missing.
        internal static bool TryGetControl(TerrainData data, out Texture2D control, out Texture2D weights)
        {
            control = null;
            weights = null;
            foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(AssetDatabase.GetAssetPath(data)))
                if (asset is Texture2D texture)
                {
                    if (texture.name == CONTROL_NAME) control = texture;
                    else if (texture.name == WEIGHTS_NAME) weights = texture;
                }
            return control != null && weights != null;
        }

        // Finds the sub-assets or adds them, filled with material 255 at weight 0.
        internal static void GetOrCreateControl(TerrainData data, out Texture2D control, out Texture2D weights)
        {
            if (TryGetControl(data, out control, out weights)) return;
            ClearControl(data);

            var ids = new byte[SIDE * SIDE * 4];
            for (var i = 0; i < ids.Length; i += 4) ids[i] = ids[i + 1] = ids[i + 2] = NO_MATERIAL;
            control = NewMap(CONTROL_NAME, ids);
            weights = NewMap(WEIGHTS_NAME, new byte[SIDE * SIDE * 4]);
            AssetDatabase.AddObjectToAsset(control, data);
            AssetDatabase.AddObjectToAsset(weights, data);
            EditorUtility.SetDirty(data);
        }

        internal static void ClearControl(TerrainData data)
        {
            foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(AssetDatabase.GetAssetPath(data)))
                if (asset is Texture2D texture && (texture.name == CONTROL_NAME || texture.name == WEIGHTS_NAME))
                {
                    AssetDatabase.RemoveObjectFromAsset(texture);
                    Object.DestroyImmediate(texture, true);
                }
            EditorUtility.SetDirty(data);
        }

        private static Texture2D NewMap(string name, byte[] pixels)
        {
            var texture = new Texture2D(SIDE, SIDE, TextureFormat.RGBA32, false, true)
            {
                name = name, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp
            };
            texture.SetPixelData(pixels, 0);
            texture.Apply(false, false);
            return texture;
        }
    }
}
