using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// Editor-only terrain material: the source maps exactly as a PBR texture source exports them, plus a few values.
    /// Nothing here is referenced by runtime code or scenes.
    /// </summary>
    [CreateAssetMenu(fileName = "TerrainMaterial_", menuName = "NinthAge/Terrain/Terrain Material")]
    public sealed class TerrainMaterial : ScriptableObject
    {
        internal enum NormalConvention : byte { OpenGL = 0, DirectX = 1 }
        internal enum SurfaceMapKind : byte { Roughness = 0, Smoothness = 1 }

        /// <summary>How this material meets its neighbours: a smooth blend, a crisp height-broken edge, or scattered patches.</summary>
        internal enum TransitionStyle : byte { Soft = 0, Sharp = 1, Scatter = 2 }

        [SerializeField] private Texture2D _albedo;          // required; RGB used, alpha ignored
        [SerializeField] private Texture2D _normal;          // optional
        [SerializeField] private NormalConvention _normalConvention = NormalConvention.OpenGL;
        [SerializeField] private Texture2D _surface;         // optional roughness or smoothness map, red channel
        [SerializeField] private SurfaceMapKind _surfaceKind = SurfaceMapKind.Roughness;
        [SerializeField] private Texture2D _occlusion;       // optional, red channel
        [SerializeField] private Texture2D _height;          // optional, red channel
        [SerializeField, Range(0.5f, 32f)] private float _tileSize = 4f;          // metres covered by one repeat
        [SerializeField, Range(0f, 2f)] private float _normalStrength = 1f;
        [SerializeField, Range(0f, 1f)] private float _smoothness = 0.3f;         // used when no surface map
        [SerializeField, Range(0f, 1f)] private float _metallic = 0f;
        [SerializeField, Range(0f, 1f)] private float _heightContrast = 0.5f;     // sharpness of height blending
        [SerializeField, Range(0f, 1f)] private float _tintVariation = 0.1f;      // strength of world-noise colour drift
        [SerializeField] private TransitionStyle _transition = TransitionStyle.Soft;   // how this material meets its neighbours
        [SerializeField, Range(-0.25f, 0.25f)] private float _surfaceLevel = 0f;   // metres above (+) or below (-) the ground surface
        [SerializeField, Range(0f, 1f)] private float _grassDensity = 0f;          // share of grass blade cells kept where this material shows
        [SerializeField, Range(0f, 1f)] private float _stoneDensity = 0f;          // share of stone cells kept where this material shows
        [SerializeField] private TerrainMaterial _stoneMaterial;                  // texture of those stones; none = this material

        internal Texture2D Albedo => _albedo;
        internal Texture2D Normal => _normal;
        internal NormalConvention NormalConventionKind => _normalConvention;
        internal Texture2D Surface => _surface;
        internal SurfaceMapKind SurfaceKind => _surfaceKind;
        internal Texture2D Occlusion => _occlusion;
        internal Texture2D Height => _height;
        internal float TileSize => _tileSize;
        internal float NormalStrength => _normalStrength;
        internal float Smoothness => _smoothness;
        internal float Metallic => _metallic;
        internal float HeightContrast => _heightContrast;
        internal float TintVariation => _tintVariation;
        internal TransitionStyle Transition => _transition;
        internal float SurfaceLevel => _surfaceLevel;
        internal float GrassDensity => _grassDensity;
        internal float StoneDensity => _stoneDensity;
        internal TerrainMaterial StoneMaterial => _stoneMaterial;

#if UNITY_EDITOR
        // Sets only the map fields; every value keeps its current value.
        internal void EditorAssignMaps(Texture2D albedo, Texture2D normal, NormalConvention convention,
                                       Texture2D surface, SurfaceMapKind surfaceKind, Texture2D occlusion, Texture2D height)
        {
            _albedo = albedo;
            _normal = normal;
            _normalConvention = convention;
            _surface = surface;
            _surfaceKind = surfaceKind;
            _occlusion = occlusion;
            _height = height;
        }
#endif

        // Protects values edited in YAML.
        private void OnValidate()
        {
            _tileSize = Mathf.Clamp(_tileSize, 0.5f, 32f);
            _normalStrength = Mathf.Clamp(_normalStrength, 0f, 2f);
            _smoothness = Mathf.Clamp01(_smoothness);
            _metallic = Mathf.Clamp01(_metallic);
            _heightContrast = Mathf.Clamp01(_heightContrast);
            _tintVariation = Mathf.Clamp01(_tintVariation);
            _surfaceLevel = Mathf.Clamp(_surfaceLevel, -0.25f, 0.25f);
            _grassDensity = Mathf.Clamp01(_grassDensity);
            _stoneDensity = Mathf.Clamp01(_stoneDensity);
        }
    }
}
