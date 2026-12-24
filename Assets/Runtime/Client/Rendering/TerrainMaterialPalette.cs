using System;
using UnityEngine;

namespace Game.Client.Rendering
{
    [Serializable]
    public struct TerrainMaterialProperties
    {
        [SerializeField] private float _tileSize, _normalStrength, _metallic, _heightContrast, _tintVariation;
        [SerializeField] private float _edgeWidth, _scatter, _surfaceLevel, _grassDensity, _stoneDensity;
        [SerializeField] private int _stoneMaterial;

        public TerrainMaterialProperties(float tileSize, float normalStrength, float metallic, float heightContrast, float tintVariation,
                                         float edgeWidth, float scatter, float surfaceLevel, float grassDensity,
                                         float stoneDensity, int stoneMaterial)
        {
            _tileSize = tileSize;
            _normalStrength = normalStrength;
            _metallic = metallic;
            _heightContrast = heightContrast;
            _tintVariation = tintVariation;
            _edgeWidth = edgeWidth;
            _scatter = scatter;
            _surfaceLevel = surfaceLevel;
            _grassDensity = grassDensity;
            _stoneDensity = stoneDensity;
            _stoneMaterial = stoneMaterial;
        }

        public float TileSize => _tileSize;
        public float NormalStrength => _normalStrength;
        public float Metallic => _metallic;
        public float HeightContrast => _heightContrast;
        public float TintVariation => _tintVariation;
        /// <summary>Blend-score distance over which this material fades out next to a stronger one.</summary>
        public float EdgeWidth => _edgeWidth;
        /// <summary>Strength of the clumped noise added to this material's blend score; 0 for no scatter.</summary>
        public float Scatter => _scatter;
        /// <summary>Metres this material's surface sits above (+) or below (-) its neighbours.</summary>
        public float SurfaceLevel => _surfaceLevel;
        /// <summary>Share of grass blade cells kept where this material shows, 0..1.</summary>
        public float GrassDensity => _grassDensity;
        /// <summary>Share of stone cells kept where this material shows, 0..1.</summary>
        public float StoneDensity => _stoneDensity;
        /// <summary>Palette id of the material its stones are textured with; -1 = this material.</summary>
        public int StoneMaterial => _stoneMaterial;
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
