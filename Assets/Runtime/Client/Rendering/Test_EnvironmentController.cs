using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace Game.Client.Rendering
{
    /// <summary>Temporarily controls a standalone test scene's outdoor environment in Play Mode.</summary>
    [DisallowMultipleComponent]
    public sealed class Test_EnvironmentController : MonoBehaviour
    {
        private const int COOKIE_SIZE = 256;
        private const float COOKIE_WORLD_SIZE = 8000f;
        private const float COOKIE_UPDATE_INTERVAL = 0.1f;
        private const float COOKIE_MEASUREMENT_INTERVAL = 0.5f;
        private static readonly int ZENITH_COLOR_ID = Shader.PropertyToID("_ZenithColor");
        private static readonly int HORIZON_COLOR_ID = Shader.PropertyToID("_HorizonColor");
        private static readonly int GROUND_COLOR_ID = Shader.PropertyToID("_GroundColor");
        private static readonly int SUN_COLOR_ID = Shader.PropertyToID("_SunColor");
        private static readonly int SUN_GLOW_COLOR_ID = Shader.PropertyToID("_SunGlowColor");
        private static readonly int SUN_DIRECTION_ID = Shader.PropertyToID("_SunDirection");
        private static readonly int SUN_DIAMETER_ID = Shader.PropertyToID("_SunDiameter");
        private static readonly int SUN_DISK_INTENSITY_ID = Shader.PropertyToID("_SunDiskIntensity");
        private static readonly int SUN_GLOW_INTENSITY_ID = Shader.PropertyToID("_SunGlowIntensity");
        private static readonly int ATMOSPHERE_FALLOFF_ID = Shader.PropertyToID("_AtmosphereFalloff");
        private static readonly int HORIZON_HAZE_ID = Shader.PropertyToID("_HorizonHaze");
        private static readonly int SCATTERING_BLEND_ID = Shader.PropertyToID("_ScatteringBlend");
        private static readonly int RAYLEIGH_STRENGTH_ID = Shader.PropertyToID("_RayleighStrength");
        private static readonly int MIE_STRENGTH_ID = Shader.PropertyToID("_MieStrength");
        private static readonly int MIE_ANISOTROPY_ID = Shader.PropertyToID("_MieAnisotropy");
        private static readonly int ATMOSPHERE_EXPOSURE_ID = Shader.PropertyToID("_AtmosphereExposure");
        private static readonly int CLOUD_SKY_LIGHT_ID = Shader.PropertyToID("_NinthAgeCloudSkyLight");
        private static readonly int CLOUD_HORIZON_LIGHT_ID = Shader.PropertyToID("_NinthAgeCloudHorizonLight");
        private static readonly int CLOUD_GROUND_LIGHT_ID = Shader.PropertyToID("_NinthAgeCloudGroundLight");
        private static readonly int CLOUD_COVERAGE_ID = Shader.PropertyToID("_CloudCoverage");
        private static readonly int CLOUD_WATER_ID = Shader.PropertyToID("_CloudWaterContent");
        private static readonly int CLOUD_THICKNESS_ID = Shader.PropertyToID("_CloudThickness");
        private static readonly int CLOUD_SUN_LIGHT_ID = Shader.PropertyToID("_NinthAgeCloudSunLight");
        private static readonly int CLOUD_SUN_DIRECTION_ID = Shader.PropertyToID("_NinthAgeCloudSunDirection");
        private static readonly int ATMOSPHERIC_FOG_ID = Shader.PropertyToID("_NinthAgeAtmosphericFog");
        private static readonly int LOCAL_FOG_DENSITY_ID = Shader.PropertyToID("_NinthAgeLocalFogDensity");
        private static readonly int LOCAL_FOG_OPTICS_ID = Shader.PropertyToID("_NinthAgeLocalFogOptics");
        private static readonly int LOCAL_FOG_NOISE_ID = Shader.PropertyToID("_NinthAgeLocalFogNoise");
        private static readonly int LOCAL_FOG_TERRAIN_ORIGIN_ID = Shader.PropertyToID("_NinthAgeLocalFogTerrainOrigin");
        private static readonly int LOCAL_FOG_TERRAIN_SIZE_ID = Shader.PropertyToID("_NinthAgeLocalFogTerrainSize");
        private static readonly int LOCAL_FOG_HEIGHTMAP_ID = Shader.PropertyToID("_NinthAgeLocalFogHeightmap");
        private static readonly int LOCAL_FOG_CLOUD_COOKIE_ID = Shader.PropertyToID("_NinthAgeLocalFogCloudCookie");
        private static readonly int LOCAL_FOG_CLOUD_COOKIE_STATE_ID = Shader.PropertyToID("_NinthAgeLocalFogCloudCookieState");
        private static readonly int COOKIE_CENTER_ID = Shader.PropertyToID("_NinthAgeCloudCookieCenter");
        private static readonly int COOKIE_RIGHT_ID = Shader.PropertyToID("_NinthAgeCloudCookieRight");
        private static readonly int COOKIE_UP_ID = Shader.PropertyToID("_NinthAgeCloudCookieUp");
        private static readonly int COOKIE_SUN_ID = Shader.PropertyToID("_NinthAgeCloudCookieSun");
        private static readonly int COOKIE_FRAME_ID = Shader.PropertyToID("_NinthAgeCloudCookieFrame");
        private static readonly int BLIT_SCALE_BIAS_ID = Shader.PropertyToID("_BlitScaleBias");
        private static readonly int TRANSMISSION_SOURCE_ID = Shader.PropertyToID("_NinthAgeCloudTransmissionSource");
        private static readonly int CLOUD_BASE_ID = Shader.PropertyToID("_CloudBaseAltitude");
        private static readonly int CLOUD_TYPE_ID = Shader.PropertyToID("_CloudType");
        private static readonly int CLOUD_SCALE_ID = Shader.PropertyToID("_CloudScale");
        private static readonly int CLOUD_TRANSITION_ID = Shader.PropertyToID("_CloudDensityTransitionWidth");
        private static readonly int CLOUD_WIND_DIRECTION_ID = Shader.PropertyToID("_CloudWindDirection");
        private static readonly int CLOUD_WIND_SPEED_ID = Shader.PropertyToID("_CloudWindSpeed");
        private static readonly int CLOUD_BASE_NOISE_ID = Shader.PropertyToID("_CloudBaseNoise");
        private static readonly int CLOUD_DETAIL_NOISE_ID = Shader.PropertyToID("_CloudDetailNoise");

        [Header("References")]
        [SerializeField] private Material _skyMaterial;
        [SerializeField] private Material _cloudMaterial;
        [SerializeField] private Light _sun;

        [Header("Sky")]
        [SerializeField] private Color _zenithColor = new Color32(82, 125, 175, 255);
        [SerializeField] private Color _horizonColor = new Color32(192, 204, 211, 255);
        [SerializeField] private Color _groundColor = new Color32(119, 126, 112, 255);
        [SerializeField] private Color _sunGlowColor = new Color32(255, 225, 174, 255);
        [SerializeField, Range(0.1f, 5f)] private float _sunDiameter = 0.53f;
        [SerializeField, Range(0f, 32f)] private float _sunDiskIntensity = 8f;
        [SerializeField, Range(0f, 2f)] private float _sunGlowIntensity = 0.35f;
        [SerializeField, Range(0.1f, 4f)] private float _atmosphereFalloff = 0.65f;
        [SerializeField, Range(0f, 1f)] private float _horizonHaze = 0.35f;

        [Header("Atmospheric scattering")]
        [SerializeField, Range(0f, 1f)] private float _scatteringBlend = 1f;
        [SerializeField, Range(0f, 3f)] private float _rayleighStrength = 1f;
        [SerializeField, Range(0f, 4f)] private float _mieStrength = 1f;
        [SerializeField, Range(0f, 0.9f)] private float _mieAnisotropy = 0.76f;
        [SerializeField, Range(0f, 32f)] private float _atmosphereExposure = 12f;

        [Header("Sun")]
        [SerializeField] private Color _sunColor = new Color32(255, 240, 214, 255);
        [SerializeField, Range(0f, 90f)] private float _sunElevation = 40f;
        [SerializeField, Range(0f, 360f)] private float _sunAzimuth = 135f;
        [SerializeField, Range(0f, 5f)] private float _sunIntensity = 1.5f;
        [SerializeField, Range(0f, 1f)] private float _shadowStrength = 0.9f;
        [SerializeField] private bool _movingCloudShadows;

        [Header("Ambient")]
        [SerializeField] private Color _ambientSkyColor = new Color32(136, 157, 187, 255);
        [SerializeField] private Color _ambientEquatorColor = new Color32(98, 109, 120, 255);
        [SerializeField] private Color _ambientGroundColor = new Color32(69, 68, 60, 255);

        [Header("Fog and reflections")]
        [SerializeField] private bool _fogEnabled = true;
        [SerializeField, Range(0f, 0.001f)] private float _atmosphericExtinction = 0.0002f;
        [SerializeField, Range(100f, 8000f)] private float _atmosphericScaleHeight = 800f;
        [SerializeField, Range(0f, 1f)] private float _reflectionIntensity = 0.7f;

        [Header("Local volumetric fog")]
        [SerializeField] private bool _localFogEnabled;
        [SerializeField] private Terrain _localFogTerrain;
        [SerializeField] private float _localFogBase = 0f;
        [SerializeField, Range(1f, 100f)] private float _localFogThickness = 20f;
        [SerializeField, Range(0.5f, 50f)] private float _localFogFalloff = 5f;
        [SerializeField, Range(0f, 0.2f)] private float _localFogExtinction = 0.025f;
        [SerializeField, Range(0f, 1f)] private float _localFogTerrainBlend = 1f;
        [SerializeField, Range(0f, 1f)] private float _localFogAlbedo = 0.95f;
        [SerializeField, Range(0f, 0.9f)] private float _localFogAnisotropy = 0.65f;
        [SerializeField, Range(1f, 100f)] private float _localFogNoiseScale = 15f;
        [SerializeField, Range(0f, 1f)] private float _localFogNoiseStrength = 0.5f;
        [SerializeField, Range(0f, 360f)] private float _localFogWindDirection = 130f;
        [SerializeField, Range(0f, 20f)] private float _localFogWindSpeed = 1f;
        [SerializeField, Range(10f, 500f)] private float _localFogDistance = 300f;
        [SerializeField, Range(1f, 50f)] private float _localFogTerrainEdgeFade = 10f;

        private struct SettingsSnapshot
        {
            public Material Skybox;
            public Light Sun;
            public AmbientMode AmbientMode;
            public Color AmbientSkyColor, AmbientEquatorColor, AmbientGroundColor;
            public float AmbientIntensity;
            public bool Fog;
            public FogMode FogMode;
            public Color FogColor;
            public float FogDensity;
            public DefaultReflectionMode ReflectionMode;
            public float ReflectionIntensity;
            public Quaternion SunRotation;
            public Color SunColor;
            public float SunIntensity;
            public bool UseColorTemperature;
            public LightShadows Shadows;
            public float ShadowStrength;
            public Vector4 CloudSkyLight, CloudHorizonLight, CloudGroundLight;
            public Vector4 CloudSunLight, CloudSunDirection;
            public Vector4 AtmosphericFog;
            public Vector4 LocalFogDensity, LocalFogOptics, LocalFogNoise;
            public Vector4 LocalFogTerrainOrigin, LocalFogTerrainSize;
            public Texture LocalFogHeightmap;
            public Texture LocalFogCloudCookie;
            public Vector4 LocalFogCloudCookieState;
        }

        private SettingsSnapshot _previous;
        private Scene _scene;
        private Material _sourceMaterial;
        private Material _ownedMaterial;
        private Light _capturedSun;
        private RenderTexture _cloudCookie;
        private CommandBuffer _cloudCookieCommands;
        private MaterialPropertyBlock _cloudCookieProperties;
        private UniversalAdditionalLightData _cookieLightData;
        private Vector2 _previousCookieSize, _previousCookieOffset;
        private float _clearSunIntensity, _cloudMeanTransmission = 1f, _nextCookieUpdate;
        private bool _cookieDirty, _cookieFailed;
        private string _lastCloudShadowMode;
        private bool _spatialCloudShadowsActive;
        private float? _measuredCloudTransmission;
        private Vector3 _clearSceneSky, _clearSceneEquator, _clearSceneGround;
        private Vector3 _sceneAmbientSun;
        private float _sceneAmbientSunUp;
        private float _lastSceneAmbientTransmission = float.NaN;
        private ulong _cloudMeasurementGeneration;
        private bool _cloudMeasurementPending, _cloudMeasurementErrorReported;
        private float _nextCloudMeasurement;
        private (Material, float, float, float, float, float, float, float,
            float, float, Texture, Texture, (Vector4, Vector4, Vector4, Vector4)) _lastCookieInputs;
        private bool _hasApplied;
        private bool _environmentUpdatePending;
        private float _nextEnvironmentUpdate;
        private (Color, Color, Color, Color, Color, float, float, float, float, float, float, float,
            float, float, float, float, float) _lastSky;
        private (float, float, Color, Color, Color, bool, float, float, float, float, float, float,
            (Vector4, Vector4, Vector4, Vector4), float, float, float, float, float) _lastLighting;

        private void OnEnable()
        {
            if (gameObject.scene.isLoaded)
                Initialize();
        }

        private void Start()
        {
            if (_ownedMaterial == null)
                Initialize();
        }

        private void Initialize()
        {
            var activeScene = SceneManager.GetActiveScene();
            if (!Application.isPlaying || !activeScene.IsValid() || !activeScene.isLoaded ||
                gameObject.scene != activeScene || _sun == null || !_sun.isActiveAndEnabled ||
                _sun.type != LightType.Directional || _sun.gameObject.scene != activeScene ||
                _skyMaterial == null || _skyMaterial.shader == null ||
                _skyMaterial.shader.name != "Ninth Age/Sky" || !HasRequiredProperties(_skyMaterial))
            {
                Debug.LogError("Test environment requires Play Mode, an active standalone scene, an enabled directional light in that scene, and a Ninth Age/Sky material with all required properties.", this);
                enabled = false;
                return;
            }

            _scene = activeScene;
            _sourceMaterial = _skyMaterial;
            _capturedSun = _sun;
            try
            {
                CaptureSettings();
                _ownedMaterial = new Material(_sourceMaterial);
                _ownedMaterial.hideFlags = HideFlags.DontSave;
                RenderSettings.skybox = _ownedMaterial;
                RenderSettings.sun = _capturedSun;
                ApplySettings();
                UpdateCloudCookie();
                ApplySceneAmbient();
                PublishLocalFog();
            }
            catch (Exception exception)
            {
                Debug.LogError($"Test environment initialization failed: {exception}", this);
                RestoreSettings();
                _sourceMaterial = null;
                _capturedSun = null;
                _previous = default;
                _scene = default;
                enabled = false;
            }
        }

        private void Update()
        {
            if (_ownedMaterial == null)
                return;

            if (_sourceMaterial == null || _skyMaterial != _sourceMaterial || _capturedSun == null ||
                _sun != _capturedSun || !_capturedSun.isActiveAndEnabled ||
                _capturedSun.type != LightType.Directional || _capturedSun.gameObject.scene != _scene ||
                gameObject.scene != _scene || !_scene.isLoaded || SceneManager.GetActiveScene() != _scene)
            {
                Debug.LogError("Test environment references or active scene changed; disabling and restoring the captured settings.", this);
                enabled = false;
                return;
            }

            ApplySettings();
            UpdateCloudCookie();
            ApplySceneAmbient();
            PublishLocalFog();
            if (_environmentUpdatePending && Time.unscaledTime >= _nextEnvironmentUpdate)
            {
                DynamicGI.UpdateEnvironment();
                _environmentUpdatePending = false;
                _nextEnvironmentUpdate = Time.unscaledTime + 1f;
            }
        }

        private void OnDisable()
        {
            RestoreSettings();
        }

        private void CaptureSettings()
        {
            _previous = new SettingsSnapshot
            {
                Skybox = RenderSettings.skybox,
                Sun = RenderSettings.sun,
                AmbientMode = RenderSettings.ambientMode,
                AmbientSkyColor = RenderSettings.ambientSkyColor,
                AmbientEquatorColor = RenderSettings.ambientEquatorColor,
                AmbientGroundColor = RenderSettings.ambientGroundColor,
                AmbientIntensity = RenderSettings.ambientIntensity,
                Fog = RenderSettings.fog,
                FogMode = RenderSettings.fogMode,
                FogColor = RenderSettings.fogColor,
                FogDensity = RenderSettings.fogDensity,
                ReflectionMode = RenderSettings.defaultReflectionMode,
                ReflectionIntensity = RenderSettings.reflectionIntensity,
                SunRotation = _capturedSun.transform.rotation,
                SunColor = _capturedSun.color,
                SunIntensity = _capturedSun.intensity,
                UseColorTemperature = _capturedSun.useColorTemperature,
                Shadows = _capturedSun.shadows,
                ShadowStrength = _capturedSun.shadowStrength,
                CloudSkyLight = Shader.GetGlobalVector(CLOUD_SKY_LIGHT_ID),
                CloudHorizonLight = Shader.GetGlobalVector(CLOUD_HORIZON_LIGHT_ID),
                CloudGroundLight = Shader.GetGlobalVector(CLOUD_GROUND_LIGHT_ID),
                CloudSunLight = Shader.GetGlobalVector(CLOUD_SUN_LIGHT_ID),
                CloudSunDirection = Shader.GetGlobalVector(CLOUD_SUN_DIRECTION_ID),
                AtmosphericFog = Shader.GetGlobalVector(ATMOSPHERIC_FOG_ID),
                LocalFogDensity = Shader.GetGlobalVector(LOCAL_FOG_DENSITY_ID),
                LocalFogOptics = Shader.GetGlobalVector(LOCAL_FOG_OPTICS_ID),
                LocalFogNoise = Shader.GetGlobalVector(LOCAL_FOG_NOISE_ID),
                LocalFogTerrainOrigin = Shader.GetGlobalVector(LOCAL_FOG_TERRAIN_ORIGIN_ID),
                LocalFogTerrainSize = Shader.GetGlobalVector(LOCAL_FOG_TERRAIN_SIZE_ID),
                LocalFogHeightmap = Shader.GetGlobalTexture(LOCAL_FOG_HEIGHTMAP_ID),
                LocalFogCloudCookie = Shader.GetGlobalTexture(LOCAL_FOG_CLOUD_COOKIE_ID),
                LocalFogCloudCookieState = Shader.GetGlobalVector(LOCAL_FOG_CLOUD_COOKIE_STATE_ID)
            };
        }

        private void ApplySettings()
        {
            var elevationDegrees = Mathf.Clamp(_sunElevation, 0f, 90f);
            var azimuthDegrees = Mathf.Repeat(_sunAzimuth, 360f);
            var scatteringBlend = Mathf.Clamp01(_scatteringBlend);
            var rayleighStrength = Mathf.Clamp(_rayleighStrength, 0f, 3f);
            var mieStrength = Mathf.Clamp(_mieStrength, 0f, 4f);
            var mieAnisotropy = Mathf.Clamp(_mieAnisotropy, 0f, 0.9f);
            var atmosphereExposure = Mathf.Clamp(_atmosphereExposure, 0f, 32f);
            var sky = (_zenithColor, _horizonColor, _groundColor, _sunColor, _sunGlowColor,
                elevationDegrees, azimuthDegrees, Mathf.Clamp(_sunDiameter, 0.1f, 5f),
                Mathf.Clamp(_sunDiskIntensity, 0f, 32f), Mathf.Clamp(_sunGlowIntensity, 0f, 2f),
                Mathf.Clamp(_atmosphereFalloff, 0.1f, 4f), Mathf.Clamp01(_horizonHaze),
                scatteringBlend, rayleighStrength, mieStrength, mieAnisotropy, atmosphereExposure);
            var validCloud = _cloudMaterial != null && _cloudMaterial.shader != null &&
                _cloudMaterial.shader.name == "Ninth Age/Cloud" &&
                _cloudMaterial.HasProperty(CLOUD_COVERAGE_ID) &&
                _cloudMaterial.HasProperty(CLOUD_WATER_ID) &&
                _cloudMaterial.HasProperty(CLOUD_THICKNESS_ID);
            var coverage = validCloud ? Mathf.Clamp01(_cloudMaterial.GetFloat(CLOUD_COVERAGE_ID)) : 0f;
            var water = validCloud ? Mathf.Clamp01(_cloudMaterial.GetFloat(CLOUD_WATER_ID)) : 0f;
            var thickness = validCloud ? Mathf.Clamp(_cloudMaterial.GetFloat(CLOUD_THICKNESS_ID), 1f, 2000f) : 1f;
            var fogExtinction = Mathf.Clamp(_atmosphericExtinction, 0f, 0.001f);
            var fogScaleHeight = Mathf.Clamp(_atmosphericScaleHeight, 100f, 8000f);
            var lighting = (Mathf.Clamp(_sunIntensity, 0f, 5f), Mathf.Clamp01(_shadowStrength),
                _ambientSkyColor, _ambientEquatorColor, _ambientGroundColor, _fogEnabled, fogExtinction,
                fogScaleHeight, Mathf.Clamp01(_reflectionIntensity),
                coverage, water, thickness, CloudLayerSettings.ReadUpper(_cloudMaterial),
                _cloudMaterial != null && _cloudMaterial.HasProperty(CLOUD_BASE_ID) ? _cloudMaterial.GetFloat(CLOUD_BASE_ID) : 0f,
                _cloudMaterial != null && _cloudMaterial.HasProperty(CLOUD_SCALE_ID) ? _cloudMaterial.GetFloat(CLOUD_SCALE_ID) : 0f,
                _cloudMaterial != null && _cloudMaterial.HasProperty(CLOUD_TYPE_ID) ? _cloudMaterial.GetFloat(CLOUD_TYPE_ID) : 0f,
                _cloudMaterial != null && _cloudMaterial.HasProperty(CLOUD_WIND_DIRECTION_ID) ? _cloudMaterial.GetFloat(CLOUD_WIND_DIRECTION_ID) : 0f,
                _cloudMaterial != null && _cloudMaterial.HasProperty(CLOUD_WIND_SPEED_ID) ? _cloudMaterial.GetFloat(CLOUD_WIND_SPEED_ID) : 0f);
            var skyChanged = !_hasApplied || !_lastSky.Equals(sky);
            if (!skyChanged && _hasApplied && _lastLighting.Equals(lighting))
                return;

            InvalidateCloudMeasurement();
            var elevation = elevationDegrees * Mathf.Deg2Rad;
            var azimuth = azimuthDegrees * Mathf.Deg2Rad;
            var towardSun = new Vector3(Mathf.Sin(azimuth) * Mathf.Cos(elevation),
                Mathf.Sin(elevation), Mathf.Cos(azimuth) * Mathf.Cos(elevation));
            var up = Mathf.Abs(Vector3.Dot(towardSun, Vector3.up)) > 0.999f ? Vector3.forward : Vector3.up;
            _capturedSun.transform.rotation = Quaternion.LookRotation(-towardSun, up);
            _capturedSun.useColorTemperature = false;
            var baseIntensity = Mathf.Clamp(_sunIntensity, 0f, 5f);
            if (scatteringBlend <= 0f || (rayleighStrength == 0f && mieStrength == 0f))
            {
                _capturedSun.color = _sunColor;
                _capturedSun.intensity = baseIntensity;
            }
            else
            {
                var transmittance = Vector3.Lerp(Vector3.one,
                    CalculateSolarTransmittance(elevationDegrees, rayleighStrength, mieStrength),
                    scatteringBlend);
                var peak = Mathf.Max(transmittance.x,
                    Mathf.Max(transmittance.y, transmittance.z));
                var tint = _sunColor.linear;
                // Keep intensity attenuation separate from normalized spectral tint.
                var normalizer = Mathf.Max(peak, 1e-6f);
                var attenuatedTint = new Color(
                    tint.r * transmittance.x / normalizer,
                    tint.g * transmittance.y / normalizer,
                    tint.b * transmittance.z / normalizer, _sunColor.a);
                _capturedSun.color = attenuatedTint.gamma;
                _capturedSun.intensity = baseIntensity * peak;
            }
            var clearSun = _capturedSun.color.linear * _capturedSun.intensity;
            Shader.SetGlobalVector(CLOUD_SUN_DIRECTION_ID,
                new Vector4(towardSun.x, towardSun.y, towardSun.z, 0f));
            Shader.SetGlobalVector(CLOUD_SUN_LIGHT_ID,
                new Vector4(clearSun.r, clearSun.g, clearSun.b, 1f));
            var transmission = CloudLayerSettings.Estimate(_cloudMaterial, towardSun.y, out _);
            _clearSunIntensity = _capturedSun.intensity;
            _cloudMeanTransmission = transmission;
            _capturedSun.intensity = _clearSunIntensity * _cloudMeanTransmission;
            _capturedSun.shadows = LightShadows.Soft;
            _capturedSun.shadowStrength = Mathf.Clamp01(_shadowStrength) * transmission;
            _cookieDirty = true;

            if (skyChanged)
            {
                _ownedMaterial.SetColor(ZENITH_COLOR_ID, _zenithColor);
                _ownedMaterial.SetColor(HORIZON_COLOR_ID, _horizonColor);
                _ownedMaterial.SetColor(GROUND_COLOR_ID, _groundColor);
                _ownedMaterial.SetColor(SUN_COLOR_ID, _sunColor);
                _ownedMaterial.SetColor(SUN_GLOW_COLOR_ID, _sunGlowColor);
                var direction = -_capturedSun.transform.forward;
                _ownedMaterial.SetVector(SUN_DIRECTION_ID, new Vector4(direction.x, direction.y, direction.z, 0f));
                _ownedMaterial.SetFloat(SUN_DIAMETER_ID, Mathf.Clamp(_sunDiameter, 0.1f, 5f));
                _ownedMaterial.SetFloat(SUN_DISK_INTENSITY_ID, Mathf.Clamp(_sunDiskIntensity, 0f, 32f));
                _ownedMaterial.SetFloat(SUN_GLOW_INTENSITY_ID, Mathf.Clamp(_sunGlowIntensity, 0f, 2f));
                _ownedMaterial.SetFloat(ATMOSPHERE_FALLOFF_ID, Mathf.Clamp(_atmosphereFalloff, 0.1f, 4f));
                _ownedMaterial.SetFloat(HORIZON_HAZE_ID, Mathf.Clamp01(_horizonHaze));
                _ownedMaterial.SetFloat(SCATTERING_BLEND_ID, scatteringBlend);
                _ownedMaterial.SetFloat(RAYLEIGH_STRENGTH_ID, rayleighStrength);
                _ownedMaterial.SetFloat(MIE_STRENGTH_ID, mieStrength);
                _ownedMaterial.SetFloat(MIE_ANISOTROPY_ID, mieAnisotropy);
                _ownedMaterial.SetFloat(ATMOSPHERE_EXPOSURE_ID, atmosphereExposure);
                _environmentUpdatePending = true;
            }

            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientIntensity = 1f;
            RenderSettings.fog = false;
            RenderSettings.defaultReflectionMode = DefaultReflectionMode.Skybox;
            RenderSettings.reflectionIntensity = Mathf.Clamp01(_reflectionIntensity);
            PublishCloudLighting(towardSun, new Vector3(clearSun.r, clearSun.g, clearSun.b));
            Shader.SetGlobalVector(ATMOSPHERIC_FOG_ID,
                new Vector4(fogExtinction, fogScaleHeight, _fogEnabled ? 1f : 0f, 1f));
            _lastSky = sky;
            _lastLighting = lighting;
            _hasApplied = true;
        }

        private void UpdateCloudCookie()
        {
            if (_cloudCookie != null && _capturedSun.cookie != null &&
                _capturedSun.cookie != _cloudCookie)
            {
                Debug.LogWarning("The test cloud cookie was replaced externally; preserving the replacement and its mapping.", this);
                ReleaseCloudCookie();
            }

            var validCloud = _cloudMaterial != null && _cloudMaterial.shader != null &&
                _cloudMaterial.shader.name == "Ninth Age/Cloud" &&
                _cloudMaterial.FindPass("CloudShadowCookie") == 4 &&
                _cloudMaterial.HasProperty(CLOUD_COVERAGE_ID);
            CloudLayerSettings.Estimate(_cloudMaterial, -_capturedSun.transform.forward.y, out var any);
            var hasLightData = _capturedSun.TryGetComponent<UniversalAdditionalLightData>(out var lightData);
            string reason = null;
            if (!_movingCloudShadows)
                reason = "Uniform: disabled";
            else if (!validCloud)
                reason = "Uniform: incompatible cloud material";
            else if (!any)
                reason = "Clear: zero coverage";
            else if (GraphicsSettings.currentRenderPipeline is not UniversalRenderPipelineAsset pipeline ||
                !pipeline.supportsLightCookies)
                reason = "Uniform: URP light cookies unavailable";
            else if (!hasLightData)
                reason = "Uniform: missing URP light data";
            else if (!SystemInfo.IsFormatSupported(GraphicsFormat.R8G8B8A8_UNorm, GraphicsFormatUsage.Render))
                reason = "Uniform: cookie format unsupported";
            else if (!((_capturedSun.transform.lossyScale - Vector3.one).sqrMagnitude < 1e-8f))
                reason = "Uniform: nonunit sun scale";
            else if (_capturedSun.cookie != null && _capturedSun.cookie != _cloudCookie)
                reason = "Uniform: external cookie preserved";
            else if (_cookieFailed)
                reason = "Uniform: cookie generation failed";
            if (reason != null)
            {
                ReleaseCloudCookie();
                if (!_movingCloudShadows)
                {
                    _cookieFailed = false;
                    _cloudMeasurementErrorReported = false;
                }
                ApplyCloudShadowMode(false, reason);
                return;
            }
            if (_cookieLightData != null && _cookieLightData != lightData)
            {
                ReleaseCloudCookie();
                ApplyCloudShadowMode(false, "Uniform: light data changed");
                return;
            }

            if (_cloudCookie == null)
                _cloudMeasurementErrorReported = false;
            var measurementInputsValid = HasCookieMeasurementInputs(_cloudMaterial);
            if (measurementInputsValid)
            {
                var inputs = ReadCookieInputs(_cloudMaterial);
                if (!_lastCookieInputs.Equals(inputs))
                {
                    _lastCookieInputs = inputs;
                    InvalidateCloudMeasurement();
                    _cookieDirty = true;
                }
            }
            else
            {
                if (_measuredCloudTransmission.HasValue || _cloudMeasurementPending)
                    InvalidateCloudMeasurement();
                if (!_cloudMeasurementErrorReported)
                    Debug.LogWarning("Cloud transmission measurement properties are unavailable; using estimated transmission.", this);
                _cloudMeasurementErrorReported = true;
            }
            if (-_capturedSun.transform.forward.y < 0.20f &&
                (_measuredCloudTransmission.HasValue || _cloudMeasurementPending))
                InvalidateCloudMeasurement();

            try
            {
                var regenerated = false;
                if (_cloudCookie == null)
                {
                    var desc = new RenderTextureDescriptor(COOKIE_SIZE, COOKIE_SIZE)
                    {
                        graphicsFormat = GraphicsFormat.R8G8B8A8_UNorm,
                        depthBufferBits = 0,
                        msaaSamples = 1,
                        useMipMap = false,
                        autoGenerateMips = false,
                        useDynamicScale = false
                    };
                    _cloudCookie = new RenderTexture(desc)
                    {
                        name = "Test Cloud Sun Cookie",
                        hideFlags = HideFlags.DontSave,
                        filterMode = FilterMode.Bilinear,
                        wrapMode = TextureWrapMode.Clamp
                    };
                    if (!_cloudCookie.Create())
                        throw new InvalidOperationException("Could not create the cloud cookie render texture.");
                    _cookieLightData = lightData;
                    _previousCookieSize = lightData.lightCookieSize;
                    _previousCookieOffset = lightData.lightCookieOffset;
                    _cloudCookieCommands = new CommandBuffer { name = "Test Cloud Shadow Cookie" };
                    _cloudCookieProperties = new MaterialPropertyBlock();
                    _cookieDirty = true;
                }

                if (_cookieDirty || Time.unscaledTime >= _nextCookieUpdate)
                {
                    var tr = _capturedSun.transform;
                    var offset3 = tr.InverseTransformPoint(Vector3.zero);
                    var offset = new Vector2(offset3.x, offset3.y);
                    var center = tr.position + tr.right * offset.x + tr.up * offset.y;
                    var right = tr.right * COOKIE_WORLD_SIZE;
                    var up = tr.up * COOKIE_WORLD_SIZE;
                    var towardSun = -tr.forward;
                    _cloudCookieProperties.Clear();
                    _cloudCookieProperties.SetVector(COOKIE_CENTER_ID, new Vector4(center.x, center.y, center.z, 0f));
                    _cloudCookieProperties.SetVector(COOKIE_RIGHT_ID, new Vector4(right.x, right.y, right.z, 0f));
                    _cloudCookieProperties.SetVector(COOKIE_UP_ID, new Vector4(up.x, up.y, up.z, 0f));
                    _cloudCookieProperties.SetVector(COOKIE_SUN_ID,
                        new Vector4(towardSun.x, towardSun.y, towardSun.z,
                            towardSun.y >= 0.20f ? EffectiveCloudTransmission() : _cloudMeanTransmission));
                    _cloudCookieProperties.SetVector(COOKIE_FRAME_ID, new Vector4(Time.time, COOKIE_SIZE, COOKIE_SIZE, 0f));
                    _cloudCookieProperties.SetVector(BLIT_SCALE_BIAS_ID, new Vector4(1f, 1f, 0f, 0f));
                    _cloudCookieCommands.Clear();
                    _cloudCookieCommands.SetRenderTarget(_cloudCookie);
                    _cloudCookieCommands.SetViewport(new Rect(0f, 0f, COOKIE_SIZE, COOKIE_SIZE));
                    _cloudCookieCommands.DrawProcedural(Matrix4x4.identity, _cloudMaterial, 4,
                        MeshTopology.Triangles, 3, 1, _cloudCookieProperties);
                    Graphics.ExecuteCommandBuffer(_cloudCookieCommands);

                    var oldSize = lightData.lightCookieSize;
                    var oldOffset = lightData.lightCookieOffset;
                    try
                    {
                        lightData.lightCookieSize = new Vector2(COOKIE_WORLD_SIZE, COOKIE_WORLD_SIZE);
                        lightData.lightCookieOffset = offset;
                        _capturedSun.cookie = _cloudCookie;
                    }
                    catch
                    {
                        if (_capturedSun.cookie == null || _capturedSun.cookie == _cloudCookie)
                        {
                            lightData.lightCookieSize = oldSize;
                            lightData.lightCookieOffset = oldOffset;
                        }
                        throw;
                    }
                    _cookieDirty = false;
                    _nextCookieUpdate = Time.unscaledTime + COOKIE_UPDATE_INTERVAL;
                    regenerated = true;
                }

                var spatial = _capturedSun.cookie == _cloudCookie && _cloudCookie.IsCreated();
                ApplyCloudShadowMode(spatial, spatial ?
                    "Spatial: owned cloud cookie active" : "Uniform: cookie unavailable");
                if (!spatial && (_measuredCloudTransmission.HasValue || _cloudMeasurementPending))
                    InvalidateCloudMeasurement();
                if (spatial && measurementInputsValid && -_capturedSun.transform.forward.y >= 0.20f)
                {
                    if (_cloudMaterial.FindPass("CloudTransmissionReduction") != 5 ||
                        !SystemInfo.supportsAsyncGPUReadback ||
                        !SystemInfo.IsFormatSupported(GraphicsFormat.R8G8B8A8_UNorm, GraphicsFormatUsage.ReadPixels))
                    {
                        if (_measuredCloudTransmission.HasValue || _cloudMeasurementPending)
                            InvalidateCloudMeasurement();
                        if (!_cloudMeasurementErrorReported)
                            Debug.LogWarning("Cloud transmission reduction or async readback is unavailable; using estimated transmission.", this);
                        _cloudMeasurementErrorReported = true;
                    }
                    else if (regenerated)
                    {
                        RequestCloudMeasurement();
                    }
                }
            }
            catch (Exception exception)
            {
                Debug.LogError($"Test cloud cookie creation or draw failed: {exception}", this);
                ReleaseCloudCookie();
                _cookieFailed = true;
                ApplyCloudShadowMode(false, "Uniform: cookie generation failed");
            }
        }

        private void ApplyCloudShadowMode(bool spatial, string reason)
        {
            _spatialCloudShadowsActive = spatial;
            _capturedSun.intensity = spatial ? _clearSunIntensity :
                _clearSunIntensity * _cloudMeanTransmission;
            _capturedSun.shadowStrength = Mathf.Clamp01(_shadowStrength) *
                (spatial ? 1f : _cloudMeanTransmission);
            if (_lastCloudShadowMode == reason)
                return;
            _lastCloudShadowMode = reason;
            Debug.Log($"Test cloud shadows: {reason}.", this);
        }

        private static bool HasCookieMeasurementInputs(Material material)
        {
            return material != null && material.shader != null &&
                material.shader.name == "Ninth Age/Cloud" &&
                material.FindPass("CloudShadowCookie") == 4 &&
                material.HasProperty(CLOUD_COVERAGE_ID) &&
                material.HasProperty(CLOUD_WATER_ID) &&
                material.HasProperty(CLOUD_THICKNESS_ID) &&
                material.HasProperty(CLOUD_BASE_ID) &&
                material.HasProperty(CLOUD_TYPE_ID) &&
                material.HasProperty(CLOUD_SCALE_ID) &&
                material.HasProperty(CLOUD_TRANSITION_ID) &&
                material.HasProperty(CLOUD_WIND_DIRECTION_ID) &&
                material.HasProperty(CLOUD_WIND_SPEED_ID) &&
                material.HasProperty(CLOUD_BASE_NOISE_ID) &&
                material.HasProperty(CLOUD_DETAIL_NOISE_ID);
        }

        private static (Material, float, float, float, float, float, float, float,
            float, float, Texture, Texture, (Vector4, Vector4, Vector4, Vector4)) ReadCookieInputs(Material material)
        {
            return (material, material.GetFloat(CLOUD_COVERAGE_ID), material.GetFloat(CLOUD_WATER_ID),
                material.GetFloat(CLOUD_THICKNESS_ID), material.GetFloat(CLOUD_BASE_ID),
                material.GetFloat(CLOUD_TYPE_ID), material.GetFloat(CLOUD_SCALE_ID),
                material.GetFloat(CLOUD_TRANSITION_ID), material.GetFloat(CLOUD_WIND_DIRECTION_ID),
                material.GetFloat(CLOUD_WIND_SPEED_ID), material.GetTexture(CLOUD_BASE_NOISE_ID),
                material.GetTexture(CLOUD_DETAIL_NOISE_ID), CloudLayerSettings.ReadUpper(material));
        }

        private void InvalidateCloudMeasurement()
        {
            ++_cloudMeasurementGeneration;
            _measuredCloudTransmission = null;
        }

        private void RequestCloudMeasurement()
        {
            if (_cloudMeasurementPending || Time.unscaledTime < _nextCloudMeasurement)
                return;
            _nextCloudMeasurement = Time.unscaledTime + COOKIE_MEASUREMENT_INTERVAL;
            var generation = _cloudMeasurementGeneration;
            var source = _cloudCookie;
            var inputs = _lastCookieInputs;
            var elevation = _sunElevation;
            var azimuth = _sunAzimuth;
            var direction = _capturedSun.transform.forward;
            var desc = new RenderTextureDescriptor(8, 8)
            {
                graphicsFormat = GraphicsFormat.R8G8B8A8_UNorm,
                depthBufferBits = 0,
                msaaSamples = 1,
                useMipMap = false,
                autoGenerateMips = false,
                useDynamicScale = false
            };
            RenderTexture target = null;
            try
            {
                target = RenderTexture.GetTemporary(desc);
                target.filterMode = FilterMode.Point;
                target.wrapMode = TextureWrapMode.Clamp;
                _cloudCookieProperties.Clear();
                _cloudCookieProperties.SetVector(BLIT_SCALE_BIAS_ID, new Vector4(1f, 1f, 0f, 0f));
                _cloudCookieProperties.SetTexture(TRANSMISSION_SOURCE_ID, source);
                _cloudCookieCommands.Clear();
                _cloudCookieCommands.SetRenderTarget(target);
                _cloudCookieCommands.SetViewport(new Rect(0f, 0f, 8f, 8f));
                _cloudCookieCommands.DrawProcedural(Matrix4x4.identity, _cloudMaterial, 5,
                    MeshTopology.Triangles, 3, 1, _cloudCookieProperties);
                Graphics.ExecuteCommandBuffer(_cloudCookieCommands);
                _cloudMeasurementPending = true;
                var readbackTarget = target;
                AsyncGPUReadback.Request(readbackTarget, 0, request =>
                {
                    try
                    {
                        if (this == null || !isActiveAndEnabled ||
                            generation != _cloudMeasurementGeneration ||
                            !_spatialCloudShadowsActive || !_movingCloudShadows || _cloudCookie != source ||
                            _capturedSun == null || _sun != _capturedSun || _capturedSun.cookie != source ||
                            !source.IsCreated() ||
                            !_scene.isLoaded || SceneManager.GetActiveScene() != _scene ||
                            -_capturedSun.transform.forward.y < 0.20f ||
                            !_sunElevation.Equals(elevation) || !_sunAzimuth.Equals(azimuth) ||
                            !_capturedSun.transform.forward.Equals(direction))
                            return;
                        if (!HasCookieMeasurementInputs(_cloudMaterial) ||
                            _cloudMaterial.FindPass("CloudTransmissionReduction") != 5 ||
                            !ReadCookieInputs(_cloudMaterial).Equals(inputs))
                        {
                            _measuredCloudTransmission = null;
                            return;
                        }
                        if (request.hasError)
                        {
                            _measuredCloudTransmission = null;
                            if (!_cloudMeasurementErrorReported)
                                Debug.LogWarning("Cloud transmission readback failed; using estimated transmission.", this);
                            _cloudMeasurementErrorReported = true;
                            return;
                        }
                        var pixels = request.GetData<Color32>();
                        if (pixels.Length != 64)
                        {
                            _measuredCloudTransmission = null;
                            if (!_cloudMeasurementErrorReported)
                                Debug.LogWarning("Cloud transmission readback had unexpected dimensions.", this);
                            _cloudMeasurementErrorReported = true;
                            return;
                        }
                        int sum = 0;
                        for (int i = 0; i < pixels.Length; i++)
                            sum += pixels[i].r;
                        _measuredCloudTransmission = sum / (64f * 255f);
                        _cloudMeasurementErrorReported = false;
                    }
                    finally
                    {
                        RenderTexture.ReleaseTemporary(readbackTarget);
                        _cloudMeasurementPending = false;
                    }
                });
                target = null;
            }
            catch (Exception exception)
            {
                if (target != null)
                    RenderTexture.ReleaseTemporary(target);
                _cloudMeasurementPending = false;
                _measuredCloudTransmission = null;
                if (!_cloudMeasurementErrorReported)
                    Debug.LogWarning($"Cloud transmission measurement unavailable: {exception.Message}", this);
                _cloudMeasurementErrorReported = true;
            }
        }

        private void ReleaseCloudCookie()
        {
            if (_cloudCookie != null || _lastCookieInputs.Item1 != null || _measuredCloudTransmission.HasValue)
                InvalidateCloudMeasurement();
            _lastCookieInputs = default;
            if (_cloudCookie != null && _capturedSun != null && _capturedSun.cookie == _cloudCookie)
            {
                _capturedSun.cookie = null;
                if (_cookieLightData != null)
                {
                    _cookieLightData.lightCookieSize = _previousCookieSize;
                    _cookieLightData.lightCookieOffset = _previousCookieOffset;
                }
            }
            if (_cloudCookie != null)
            {
                Shader.SetGlobalTexture(LOCAL_FOG_CLOUD_COOKIE_ID, Texture2D.whiteTexture);
                _cloudCookie.Release();
                Destroy(_cloudCookie);
            }
            _cloudCookieCommands?.Release();
            _cloudCookie = null;
            _cloudCookieCommands = null;
            _cloudCookieProperties = null;
            _cookieLightData = null;
            _cookieDirty = false;
            _nextCookieUpdate = 0f;
        }

        private static Vector3 CalculateSolarTransmittance(
            float elevationDegrees, float rayleighStrength, float mieStrength)
        {
            var elevation = Mathf.Clamp(elevationDegrees, 0f, 90f);
            var upCos = Mathf.Sin(elevation * Mathf.Deg2Rad);
            var airMass = 1f / (upCos +
                0.50572f * Mathf.Pow(elevation + 6.07995f, -1.6364f));
            var ray = new Vector3(0.0464f, 0.1085f, 0.2648f) *
                Mathf.Clamp(rayleighStrength, 0f, 3f);
            var mieExtinction = 0.022f * Mathf.Clamp(mieStrength, 0f, 4f);
            return new Vector3(
                Mathf.Exp(-(ray.x + mieExtinction) * airMass),
                Mathf.Exp(-(ray.y + mieExtinction) * airMass),
                Mathf.Exp(-(ray.z + mieExtinction) * airMass));
        }

        private static Vector3 ToLinearRgb(Color color)
        {
            var c = color.linear;
            return new Vector3(c.r, c.g, c.b);
        }

        private static Color LinearAmbientColor(Vector3 value)
        {
            var linear = new Color(Mathf.Max(0f, value.x),
                Mathf.Max(0f, value.y), Mathf.Max(0f, value.z), 1f);
            return linear.gamma;
        }

        private static float CloudAirMass(float upCos)
        {
            var u = Mathf.Clamp01(upCos);
            var elevation = Mathf.Asin(u) * Mathf.Rad2Deg;
            return 1f / (u + 0.50572f * Mathf.Pow(elevation + 6.07995f, -1.6364f));
        }

        private static float CloudIntegratedColumn(float viewMass, float sunMass, float tau)
        {
            var delta = tau * Mathf.Abs(viewMass - sunMass);
            var factor = delta < 0.001f ? 1f - 0.5f * delta :
                (1f - Mathf.Exp(-delta)) / delta;
            return viewMass * Mathf.Exp(-tau * Mathf.Min(viewMass, sunMass)) * factor;
        }

        private Vector3 EvaluateDiffuseSky(Vector3 direction, Vector3 towardSun)
        {
            // All sampled directions are in the upper hemisphere.
            var y = Mathf.Clamp01(direction.y);
            var falloff = Mathf.Clamp(_atmosphereFalloff, 0.1f, 4f);
            var horizon = ToLinearRgb(_horizonColor);
            var gradient = Vector3.Lerp(horizon, ToLinearRgb(_zenithColor),
                Mathf.Pow(y, falloff));
            gradient = Vector3.Lerp(gradient, horizon,
                Mathf.Exp(-y * 8f) * Mathf.Clamp01(_horizonHaze));
            var mu = Mathf.Clamp(Vector3.Dot(direction, towardSun), -1f, 1f);
            var glowColor = ToLinearRgb(_sunGlowColor);
            var glowStrength = Mathf.Clamp(_sunGlowIntensity, 0f, 2f);
            var legacy = gradient + glowColor *
                (Mathf.Pow(Mathf.Clamp01(mu), 16f) * glowStrength);
            var blend = Mathf.Clamp01(_scatteringBlend);
            if (blend <= 0f)
                return legacy;

            var ray = new Vector3(0.0464f, 0.1085f, 0.2648f) *
                Mathf.Clamp(_rayleighStrength, 0f, 3f);
            var mieStrength = Mathf.Clamp(_mieStrength, 0f, 4f);
            var tau = ray + Vector3.one * (0.022f * mieStrength);
            var viewMass = CloudAirMass(y);
            var sunMass = CloudAirMass(towardSun.y);
            var phaseR = 0.05968310366f * (1f + mu * mu);
            var g = Mathf.Clamp(_mieAnisotropy, 0f, 0.9f);
            var denom = Mathf.Max(1f + g * g - 2f * g * mu, 0.01f);
            var phaseM = 0.07957747155f * (1f - g * g) /
                (denom * Mathf.Sqrt(denom));
            var column = new Vector3(
                CloudIntegratedColumn(viewMass, sunMass, tau.x),
                CloudIntegratedColumn(viewMass, sunMass, tau.y),
                CloudIntegratedColumn(viewMass, sunMass, tau.z));
            var scatter = Vector3.Scale(ToLinearRgb(_sunColor),
                Vector3.Scale(column, ray * phaseR + glowColor *
                    (0.018f * mieStrength * phaseM * glowStrength / 0.35f)));
            var daylight = 0.25f + 0.75f * Mathf.Sqrt(Mathf.Clamp01(towardSun.y));
            var atmosphere = scatter * Mathf.Clamp(_atmosphereExposure, 0f, 32f) +
                gradient * (0.20f * daylight);
            return Vector3.Lerp(legacy, atmosphere, blend);
        }

        private Vector3 AverageCloudSkyRing(float y, Vector3 towardSun, Vector3 axisA, Vector3 axisB)
        {
            var horizontal = Mathf.Sqrt(Mathf.Max(0f, 1f - y * y));
            var up = Vector3.up * y;
            var a = axisA * horizontal;
            var b = axisB * horizontal;
            return 0.25f * (EvaluateDiffuseSky(up + a, towardSun) +
                EvaluateDiffuseSky(up - a, towardSun) +
                EvaluateDiffuseSky(up + b, towardSun) +
                EvaluateDiffuseSky(up - b, towardSun));
        }

        private void PublishCloudLighting(Vector3 towardSun, Vector3 clearSun)
        {
            var horizontal = new Vector3(towardSun.x, 0f, towardSun.z);
            horizontal = horizontal.sqrMagnitude > 1e-8f ?
                horizontal.normalized : Vector3.forward;
            var perpendicular = Vector3.Cross(Vector3.up, horizontal);
            // Rotate quadrature with solar azimuth to avoid cardinal-direction pumping.
            var axisA = (horizontal + perpendicular).normalized;
            var axisB = (horizontal - perpendicular).normalized;
            var upper = 0.4f * EvaluateDiffuseSky(Vector3.up, towardSun) +
                0.6f * AverageCloudSkyRing(0.70710678f, towardSun, axisA, axisB);
            var horizon = AverageCloudSkyRing(0.10f, towardSun, axisA, axisB);
            // Ground bounce proxy: authored ambient ground tint times diffuse sky light.
            var ground = Vector3.Scale(ToLinearRgb(_ambientGroundColor),
                0.6f * upper + 0.4f * horizon);
            Shader.SetGlobalVector(CLOUD_HORIZON_LIGHT_ID,
                new Vector4(horizon.x, horizon.y, horizon.z, 0f));
            Shader.SetGlobalVector(CLOUD_GROUND_LIGHT_ID,
                new Vector4(ground.x, ground.y, ground.z, 0f));
            Shader.SetGlobalVector(CLOUD_SKY_LIGHT_ID,
                new Vector4(upper.x, upper.y, upper.z, 1f));

            _sceneAmbientSunUp = Mathf.Clamp01(towardSun.y);
            _sceneAmbientSun = clearSun;
            var daylight = 0.25f + 0.75f * Mathf.Sqrt(_sceneAmbientSunUp);
            _clearSceneSky = Vector3.Lerp(ToLinearRgb(_ambientSkyColor) * daylight,
                upper, 0.35f);
            _clearSceneEquator = Vector3.Lerp(ToLinearRgb(_ambientEquatorColor) * daylight,
                horizon, 0.35f);
            _clearSceneGround = Vector3.Lerp(ToLinearRgb(_ambientGroundColor) * daylight,
                ground, 0.35f);
            _lastSceneAmbientTransmission = float.NaN;
        }

        private float EffectiveCloudTransmission()
        {
            return _spatialCloudShadowsActive && _measuredCloudTransmission.HasValue ?
                Mathf.Clamp01(_measuredCloudTransmission.Value) : _cloudMeanTransmission;
        }

        private void ApplySceneAmbient()
        {
            var transmission = EffectiveCloudTransmission();
            if (!float.IsNaN(_lastSceneAmbientTransmission) &&
                Mathf.Abs(transmission - _lastSceneAmbientTransmission) < 0.01f)
                return;

            var blocked = 1f - Mathf.Clamp01(transmission);
            // Cloud scattering replaces the directional distribution of part of the
            // clear sky with a broader field. This is a calibrated irradiance proxy.
            var broadSky = 0.5f * (_clearSceneSky + _clearSceneEquator);
            var sky = Vector3.Lerp(_clearSceneSky, broadSky, blocked);
            var equator = Vector3.Lerp(_clearSceneEquator, broadSky, blocked);
            var cloudDiffuse = _sceneAmbientSun * (0.5f * blocked * _sceneAmbientSunUp);
            sky += cloudDiffuse;
            equator += 0.75f * cloudDiffuse;
            var ground = _clearSceneGround +
                Vector3.Scale(ToLinearRgb(_ambientGroundColor), cloudDiffuse) * 0.5f;

            RenderSettings.ambientSkyColor = LinearAmbientColor(sky);
            RenderSettings.ambientEquatorColor = LinearAmbientColor(equator);
            RenderSettings.ambientGroundColor = LinearAmbientColor(ground);
            _lastSceneAmbientTransmission = transmission;
        }

        private void PublishLocalFog()
        {
            var terrain = _localFogTerrain;
            var data = terrain != null && terrain.isActiveAndEnabled &&
                terrain.gameObject.scene == _scene ? terrain.terrainData : null;
            var map = data != null ? data.heightmapTexture : null;
            var size = data != null ? data.size : Vector3.zero;
            var position = data != null ? terrain.transform.position : Vector3.zero;
            bool valid = map != null && map.IsCreated() &&
                float.IsFinite(size.x) && float.IsFinite(size.y) && float.IsFinite(size.z) &&
                float.IsFinite(position.x) && float.IsFinite(position.y) && float.IsFinite(position.z) &&
                size.x > 0f && size.y > 0f && size.z > 0f &&
                Quaternion.Angle(terrain.transform.rotation, Quaternion.identity) < 0.01f &&
                (terrain.transform.lossyScale - Vector3.one).sqrMagnitude < 1e-8f;
            var origin = valid ? position : Vector3.zero;
            bool finite = float.IsFinite(_localFogBase) && float.IsFinite(_localFogThickness) &&
                float.IsFinite(_localFogFalloff) && float.IsFinite(_localFogExtinction) &&
                float.IsFinite(_localFogTerrainBlend) && float.IsFinite(_localFogAlbedo) &&
                float.IsFinite(_localFogAnisotropy) && float.IsFinite(_localFogNoiseScale) &&
                float.IsFinite(_localFogNoiseStrength) && float.IsFinite(_localFogWindDirection) &&
                float.IsFinite(_localFogWindSpeed) && float.IsFinite(_localFogDistance) &&
                float.IsFinite(_localFogTerrainEdgeFade);
            var angle = finite ? Mathf.Clamp(_localFogWindDirection, 0f, 360f) * Mathf.Deg2Rad : 0f;
            var speed = finite ? Mathf.Clamp(_localFogWindSpeed, 0f, 20f) : 0f;
            Shader.SetGlobalVector(LOCAL_FOG_DENSITY_ID, finite ?
                new Vector4(_localFogBase, Mathf.Clamp(_localFogThickness, 1f, 100f),
                    Mathf.Clamp(_localFogFalloff, 0.5f, 50f),
                    _localFogEnabled ? Mathf.Clamp(_localFogExtinction, 0f, 0.2f) : 0f) :
                new Vector4(0f, 1f, 0.5f, 0f));
            Shader.SetGlobalVector(LOCAL_FOG_OPTICS_ID, finite ?
                new Vector4(Mathf.Clamp01(_localFogAlbedo), Mathf.Clamp(_localFogAnisotropy, 0f, 0.9f),
                    Mathf.Clamp01(_localFogTerrainBlend), Mathf.Clamp(_localFogDistance, 10f, 500f)) :
                new Vector4(0f, 0f, 0f, 10f));
            Shader.SetGlobalVector(LOCAL_FOG_NOISE_ID, finite ?
                new Vector4(Mathf.Clamp(_localFogNoiseScale, 1f, 100f),
                    Mathf.Clamp01(_localFogNoiseStrength), Mathf.Cos(angle) * speed, Mathf.Sin(angle) * speed) :
                new Vector4(1f, 0f, 0f, 0f));
            Shader.SetGlobalVector(LOCAL_FOG_TERRAIN_ORIGIN_ID,
                new Vector4(origin.x, origin.y, origin.z, valid ? 1f : 0f));
            Shader.SetGlobalVector(LOCAL_FOG_TERRAIN_SIZE_ID,
                new Vector4(valid ? size.x : 0f, valid ? size.y : 0f, valid ? size.z : 0f,
                    finite ? Mathf.Clamp(_localFogTerrainEdgeFade, 1f, 50f) : 1f));
            Shader.SetGlobalTexture(LOCAL_FOG_HEIGHTMAP_ID,
                valid ? (Texture)map : Texture2D.blackTexture);
            bool spatial = _spatialCloudShadowsActive;
            bool owned = spatial && _cloudCookie != null && _cloudCookie.IsCreated() &&
                _capturedSun != null && _capturedSun.cookie == _cloudCookie;
            Shader.SetGlobalTexture(LOCAL_FOG_CLOUD_COOKIE_ID,
                owned ? (Texture)_cloudCookie : Texture2D.whiteTexture);
            Shader.SetGlobalVector(LOCAL_FOG_CLOUD_COOKIE_STATE_ID,
                new Vector4(spatial ? 1f : 0f,
                    spatial ? EffectiveCloudTransmission() : 1f, 0f, 0f));
        }

        private void RestoreSettings()
        {
            if (_ownedMaterial == null)
                return;

            ReleaseCloudCookie();
            _lastCloudShadowMode = null;
            _spatialCloudShadowsActive = false;
            _cookieFailed = false;
            _cookieDirty = false;
            _nextCookieUpdate = 0f;
            _clearSunIntensity = 0f;
            _cloudMeanTransmission = 1f;
            _clearSceneSky = _clearSceneEquator = _clearSceneGround = Vector3.zero;
            _sceneAmbientSun = Vector3.zero;
            _sceneAmbientSunUp = 0f;
            _lastSceneAmbientTransmission = float.NaN;
            var sameScene = _scene.IsValid() && _scene.isLoaded && SceneManager.GetActiveScene() == _scene;
            if (sameScene)
            {
                RenderSettings.skybox = _previous.Skybox;
                RenderSettings.sun = _previous.Sun;
                RenderSettings.ambientMode = _previous.AmbientMode;
                RenderSettings.ambientSkyColor = _previous.AmbientSkyColor;
                RenderSettings.ambientEquatorColor = _previous.AmbientEquatorColor;
                RenderSettings.ambientGroundColor = _previous.AmbientGroundColor;
                RenderSettings.ambientIntensity = _previous.AmbientIntensity;
                RenderSettings.fog = _previous.Fog;
                RenderSettings.fogMode = _previous.FogMode;
                RenderSettings.fogColor = _previous.FogColor;
                RenderSettings.fogDensity = _previous.FogDensity;
                RenderSettings.defaultReflectionMode = _previous.ReflectionMode;
                RenderSettings.reflectionIntensity = _previous.ReflectionIntensity;
            }

            if (_capturedSun != null)
            {
                _capturedSun.transform.rotation = _previous.SunRotation;
                _capturedSun.color = _previous.SunColor;
                _capturedSun.intensity = _previous.SunIntensity;
                _capturedSun.useColorTemperature = _previous.UseColorTemperature;
                _capturedSun.shadows = _previous.Shadows;
                _capturedSun.shadowStrength = _previous.ShadowStrength;
            }

            Shader.SetGlobalVector(CLOUD_HORIZON_LIGHT_ID, _previous.CloudHorizonLight);
            Shader.SetGlobalVector(CLOUD_GROUND_LIGHT_ID, _previous.CloudGroundLight);
            Shader.SetGlobalVector(CLOUD_SKY_LIGHT_ID, _previous.CloudSkyLight);
            Shader.SetGlobalVector(CLOUD_SUN_DIRECTION_ID, _previous.CloudSunDirection);
            Shader.SetGlobalVector(CLOUD_SUN_LIGHT_ID, _previous.CloudSunLight);
            Shader.SetGlobalVector(ATMOSPHERIC_FOG_ID, _previous.AtmosphericFog);
            Shader.SetGlobalVector(LOCAL_FOG_DENSITY_ID, _previous.LocalFogDensity);
            Shader.SetGlobalVector(LOCAL_FOG_OPTICS_ID, _previous.LocalFogOptics);
            Shader.SetGlobalVector(LOCAL_FOG_NOISE_ID, _previous.LocalFogNoise);
            Shader.SetGlobalVector(LOCAL_FOG_TERRAIN_ORIGIN_ID, _previous.LocalFogTerrainOrigin);
            Shader.SetGlobalVector(LOCAL_FOG_TERRAIN_SIZE_ID, _previous.LocalFogTerrainSize);
            Shader.SetGlobalTexture(LOCAL_FOG_HEIGHTMAP_ID, _previous.LocalFogHeightmap);
            Shader.SetGlobalTexture(LOCAL_FOG_CLOUD_COOKIE_ID, _previous.LocalFogCloudCookie);
            Shader.SetGlobalVector(LOCAL_FOG_CLOUD_COOKIE_STATE_ID, _previous.LocalFogCloudCookieState);
            Destroy(_ownedMaterial);
            _ownedMaterial = null;
            _sourceMaterial = null;
            _capturedSun = null;
            _previous = default;
            _scene = default;
            _hasApplied = false;
            _environmentUpdatePending = false;
            _nextEnvironmentUpdate = 0f;
            if (sameScene)
                DynamicGI.UpdateEnvironment();
        }

        private bool HasRequiredProperties(Material material)
        {
            return material.HasProperty(ZENITH_COLOR_ID) && material.HasProperty(HORIZON_COLOR_ID) &&
                material.HasProperty(GROUND_COLOR_ID) && material.HasProperty(SUN_COLOR_ID) &&
                material.HasProperty(SUN_GLOW_COLOR_ID) && material.HasProperty(SUN_DIRECTION_ID) &&
                material.HasProperty(SUN_DIAMETER_ID) && material.HasProperty(SUN_DISK_INTENSITY_ID) &&
                material.HasProperty(SUN_GLOW_INTENSITY_ID) && material.HasProperty(ATMOSPHERE_FALLOFF_ID) &&
                material.HasProperty(HORIZON_HAZE_ID) && material.HasProperty(SCATTERING_BLEND_ID) &&
                material.HasProperty(RAYLEIGH_STRENGTH_ID) && material.HasProperty(MIE_STRENGTH_ID) &&
                material.HasProperty(MIE_ANISOTROPY_ID) && material.HasProperty(ATMOSPHERE_EXPOSURE_ID);
        }
    }
}
