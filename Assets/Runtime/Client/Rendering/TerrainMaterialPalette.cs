using System;
using UnityEngine;

namespace Game.Client.Rendering
{
    [Serializable]
    public struct TerrainMaterialProperties
    {
        [SerializeField] private float _tileSize, _normalStrength, _metallic, _heightContrast, _tintVariation;

        public TerrainMaterialProperties(float tileSize, float normalStrength, float metallic, float heightContrast, float tintVariation)
        {
            _tileSize = tileSize;
            _normalStrength = normalStrength;
            _metallic = metallic;
            _heightContrast = heightContrast;
            _tintVariation = tintVariation;
        }

        public float TileSize => _tileSize;
        public float NormalStrength => _normalStrength;
        public float Metallic => _metallic;
        public float HeightContrast => _heightContrast;
        public float TintVariation => _tintVariation;
    }

    /// <summary>
    /// Two texture arrays holding every packed terrain material, the material GUID of each slice and its values.
    /// Slice i of both arrays and entry i of the palette describe the same material.
    /// </summary>
    public sealed class TerrainMaterialPalette : ScriptableObject
    {
        public const int MAX_MATERIALS = 255;

        [SerializeField] private Texture2DArray _albedoHeight;
        [SerializeField] private Texture2DArray _normalSurface;
        [SerializeField] private string[] _materialGuids = Array.Empty<string>();
        [SerializeField] private TerrainMaterialProperties[] _properties = Array.Empty<TerrainMaterialProperties>();
        [SerializeField] private string _contentHash = "";

        public Texture2DArray AlbedoHeight => _albedoHeight;
        public Texture2DArray NormalSurface => _normalSurface;
        public int MaterialCount => _materialGuids.Length;
        public string ContentHash => _contentHash;
        public string GetMaterialGuid(int id) => _materialGuids[id];
        public TerrainMaterialProperties GetProperties(int id) => _properties[id];
        public int FindID(string materialGuid) => Array.IndexOf(_materialGuids, materialGuid);   // -1 when absent

#if UNITY_EDITOR
        public void EditorAssign(Texture2DArray albedoHeight, Texture2DArray normalSurface,
                                 string[] materialGuids, TerrainMaterialProperties[] properties, string contentHash)
        {
            _albedoHeight = albedoHeight;
            _normalSurface = normalSurface;
            _materialGuids = materialGuids;
            _properties = properties;
            _contentHash = contentHash;
        }
#endif
    }
}
