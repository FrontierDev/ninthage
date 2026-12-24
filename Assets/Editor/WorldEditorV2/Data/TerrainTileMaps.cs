using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// The per-tile Auto-Paint maps, 257 x 257 sub-assets of the tile's TerrainData: the control map (material ids and
    /// weights) and the cover map (grass density, stone density, stone material id) the grass and stone scatters read.
    /// </summary>
    internal static class TerrainTileMaps
    {
        internal const int SIDE = 257;
        internal const string CONTROL_NAME = "Control", WEIGHTS_NAME = "Weights", COVER_NAME = "Cover";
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

        // The cover map, or false on tiles painted before it existed (Auto-Paint adds it).
        internal static bool TryGetCover(TerrainData data, out Texture2D cover)
        {
            cover = null;
            foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(AssetDatabase.GetAssetPath(data)))
                if (asset is Texture2D texture && texture.name == COVER_NAME) cover = texture;
            return cover != null;
        }

        // Finds the sub-assets or adds them: the control map filled with material 255 at weight 0, the cover map empty.
        internal static void GetOrCreateControl(TerrainData data, out Texture2D control, out Texture2D weights, out Texture2D cover)
        {
            if (TryGetControl(data, out control, out weights) && TryGetCover(data, out cover)) return;
            ClearControl(data);

            var ids = new byte[SIDE * SIDE * 4];
            for (var i = 0; i < ids.Length; i += 4) ids[i] = ids[i + 1] = ids[i + 2] = NO_MATERIAL;
            control = NewMap(CONTROL_NAME, ids);
            weights = NewMap(WEIGHTS_NAME, new byte[SIDE * SIDE * 4]);
            var empty = new byte[SIDE * SIDE * 4];
            for (var i = 2; i < empty.Length; i += 4) empty[i] = NO_MATERIAL;   // no stone material
            cover = NewMap(COVER_NAME, empty);
            AssetDatabase.AddObjectToAsset(control, data);
            AssetDatabase.AddObjectToAsset(weights, data);
            AssetDatabase.AddObjectToAsset(cover, data);
            EditorUtility.SetDirty(data);
        }

        internal static void ClearControl(TerrainData data)
        {
            foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(AssetDatabase.GetAssetPath(data)))
                if (asset is Texture2D texture && (texture.name == CONTROL_NAME || texture.name == WEIGHTS_NAME || texture.name == COVER_NAME))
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
