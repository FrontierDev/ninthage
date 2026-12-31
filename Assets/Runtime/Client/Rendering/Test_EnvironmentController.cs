using System;
using System.Collections.Generic;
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
        private const float FOG_FLOOR_SECONDS = 0.5f;
        // Time of day: the sun's light fades out just below the horizon and the night's key light takes over. The
        // atmosphere tables always keep the true sun, so twilight fades smoothly into night; the night sky's own glow,
        // the moons' glow and the aurora are drawn on top (NightSky.hlsl). There are no stars.
        private const float CLOCK_STEP_HOURS = 0.0025f;          // 9 game seconds: the sun moves in steps too small to see
        // Twilight: the night's key light fades in while the sun's fades out, over the same span of sun elevation, so the
        // two always overlap and the light never dips. The night key is full from NIGHT_KEY_FULL_BELOW down.
        private const float NIGHT_KEY_STARTS_BELOW = 6f;         // degrees of sun elevation
        private const float NIGHT_KEY_FULL_BELOW = -6f;
        // Dark weather dims the night far less than the day, so a stormy night stays playable: this share of the
        // weather's darkening is kept at full night.
        private const float NIGHT_WEATHER_DARKENING = 0.35f;
        private static readonly Color MOON_COLOR = new(0.66f, 0.74f, 1f);
        private const float MOON_DISK_RADIANCE = 1.6f;
        private const float METEOR_SLOT_SECONDS = 1.2f;          // each of the shader's 3 lanes may hold one shooting star a slot
        private const int METEOR_LANES = 3;
        // Night is never black: a blue floor of sky light (as games light their nights), the aurora's light only faintly
        // tinted, and the night grade's exposure on top (NightGrade).
        private static readonly Vector3 NIGHT_AMBIENT = new(0.018f, 0.026f, 0.045f);      // the night sky's light, linear
        private static readonly Vector3 AURORA_AMBIENT = new(0.006f, 0.011f, 0.01f);      // the aurora at its height, linear
        private static readonly Vector3 MOON_AMBIENT = new(0.012f, 0.014f, 0.018f);       // one crescent moon high up, linear
        // The aurora's light on the clouds, mist and fog (much more than it gives the ground), linear, at its height.
        private static readonly Vector3 AURORA_AIR_LIGHT = new(0.012f, 0.04f, 0.03f);
        // The broken moons reflect little light: the share of the night's moonlight that lights the clouds, fog and rain.
        private const float MOON_AIR_SCALE = 0.3f;
        private static readonly Vector3 NIGHT_GLOW = new(0.002f, 0.003f, 0.006f);         // the night sky's own glow
        private static readonly Color NIGHT_SKY_COLOR = new(0.7f, 0.86f, 1f);             // the night sky's soft key light
        private const float MOON_DAY_VISIBILITY = 0.12f;                                   // the moons' brightness by day
        private const int FOG_FLOOR_SAMPLES = 8;
        private static readonly float[] FOG_FLOOR_RADII = { 400f, 1200f };
        private const int COOKIE_SIZE = 256;
        private const float COOKIE_WORLD_SIZE = 8000f;
        private const float COOKIE_UPDATE_INTERVAL = 0.1f;
        private const float COOKIE_MEASUREMENT_INTERVAL = 0.5f;
        private const float FLASH_AMBIENT_DISTANCE = 2500f;
        // Lightning on the ground is light the cloud base scatters down, so it swells and fades more softly than the
        // bolt's own flicker: it rises over about 0.06 s and dies away over about 0.35 s.
        private const float FLASH_GROUND_RISE_SECONDS = 0.06f, FLASH_GROUND_FALL_SECONDS = 0.35f;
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
        private static readonly int NIGHT_SKY_ID = Shader.PropertyToID("_NANightSky");
        private static readonly int MOON_DIRECTION_ID = Shader.PropertyToID("_NAMoonDirection");
        private static readonly int SUN_DIRECTION_WS_ID = Shader.PropertyToID("_NASunDirectionWS");
        private static readonly int DAWN_MOON_ID = Shader.PropertyToID("_NADawnMoon");
        private static readonly int DUSK_MOON_ID = Shader.PropertyToID("_NADuskMoon");
        private static readonly int METEORS_ID = Shader.PropertyToID("_NAMeteors");
        private static readonly int MOON_FIELD_ID = Shader.PropertyToID("_NAMoonField");
        private static readonly int NIGHT_GLOW_ID = Shader.PropertyToID("_NANightGlow");
        private static readonly int SUN_SHAFTS_ID = Shader.PropertyToID("_NASunShafts");
        private static readonly int SUN_RAYS_ID = Shader.PropertyToID("_NASunRays");
        private static readonly int CLOUD_SKY_LIGHT_ID = Shader.PropertyToID("_NinthAgeCloudSkyLight");
        private static readonly int CLOUD_HORIZON_LIGHT_ID = Shader.PropertyToID("_NinthAgeCloudHorizonLight");
        private static readonly int CLOUD_GROUND_LIGHT_ID = Shader.PropertyToID("_NinthAgeCloudGroundLight");
        private static readonly int CLOUD_COVERAGE_ID = Shader.PropertyToID("_CloudCoverage");
        private static readonly int CLOUD_WATER_ID = Shader.PropertyToID("_CloudWaterContent");
        private static readonly int CLOUD_THICKNESS_ID = Shader.PropertyToID("_CloudThickness");
        private static readonly int CLOUD_SUN_LIGHT_ID = Shader.PropertyToID("_NinthAgeCloudSunLight");
        private static readonly int CLOUD_SUN_DIRECTION_ID = Shader.PropertyToID("_NinthAgeCloudSunDirection");
        private static readonly int ATMOSPHERIC_FOG_ID = Shader.PropertyToID("_NinthAgeAtmosphericFog");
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

        [Header("Time of day and season")]
        [Tooltip("On: the clock sets the sun, the dawn and dusk moons, the twilight, the aurora and shooting stars, and the " +
            "season's light, haze, mist, wind and temperature. The Sun Elevation and Azimuth sliders are then ignored.")]
        [SerializeField] private bool _driveTimeOfDay = true;
        [Tooltip("Solar time: 12 is when the sun is highest.")]
        [SerializeField, Range(0f, 24f)] private float _timeOfDay = 10f;
        [Tooltip("Real minutes one game day takes; 0 stops the clock.")]
        [SerializeField, Range(0f, 240f)] private float _dayLengthMinutes = 24f;
        [Tooltip("1 Erast (midsummer) .. 6 Midashan (midwinter) .. 11 Dathashan.")]
        [SerializeField, Range(1, WorldCalendar.MONTHS_PER_YEAR)] private int _month = 2;
        [Tooltip("Day of the month; past the month's end it counts as the last day.")]
        [SerializeField, Range(1, 38)] private int _dayOfMonth = 5;
        [Tooltip("Moves on a day at each midnight, so the seasons turn.")]
        [SerializeField] private bool _advanceSeasons = true;
        [Tooltip("Degrees from the equator: sets the paths of the sun and moons and the day's length. The whole world " +
            "shares the seasons.")]
        [SerializeField, Range(0f, 66f)] private float _latitude = 52f;
        [Tooltip("°C between a region's yearly mean and its midsummer or midwinter; snow, leaves and pollen follow it.")]
        [SerializeField, Range(0f, 20f)] private float _seasonalSwing = 8f;
        [Tooltip("The light of a moon high in a dark sky. The moons stay near the sun, so they light the evening and the " +
            "small hours before dawn, never the middle of the night.")]
        [SerializeField, Range(0f, 0.5f)] private float _moonIntensity = 0.12f;
        [Tooltip("Degrees of sky each moon's fragments spread along, following its orbit; its greatest fragment is about 4°.")]
        [SerializeField, Range(4f, 90f)] private float _moonArc = 30f;
        [Tooltip("Degrees across each moon's arc of fragments.")]
        [SerializeField, Range(1f, 20f)] private float _moonArcWidth = 4f;
        [Tooltip("Scales every night light: the moons, the aurora and the night sky.")]
        [SerializeField, Range(0f, 3f)] private float _nightBrightness = 1f;
        [Tooltip("The aurora at its height (around 02:30 in midsummer); winter's is about a third as strong.")]
        [SerializeField, Range(0f, 3f)] private float _auroraBrightness = 1f;
        [Tooltip("Shooting stars a minute across the whole sky, one to six hours after sunset.")]
        [SerializeField, Range(0f, 60f)] private float _meteorRate = 10f;

        [Header("Night picture")]
        [Tooltip("The soft key light from the night sky (the aurora and the glow) when no moon is up, from high overhead, so " +
            "the ground still reads in the middle of the night.")]
        [SerializeField, Range(0f, 0.3f)] private float _nightSkyLight = 0.06f;
        [Tooltip("Stops the post exposure rises by in full night, so the night reads instead of going black. 0 = no change.")]
        [SerializeField, Range(0f, 4f)] private float _nightExposure = 1.6f;
        [Tooltip("Saturation taken away in full night: the eye sees less colour in low light.")]
        [SerializeField, Range(0f, 60f)] private float _nightDesaturation = 25f;
        [Tooltip("White balance temperature taken away in full night, for a cool blue night.")]
        [SerializeField, Range(0f, 50f)] private float _nightCoolness = 15f;

        [Header("Ambient")]
        [SerializeField] private Color _ambientSkyColor = new Color32(136, 157, 187, 255);
        [SerializeField] private Color _ambientEquatorColor = new Color32(98, 109, 120, 255);
        [SerializeField] private Color _ambientGroundColor = new Color32(69, 68, 60, 255);

        [Header("Fog and reflections")]
        [SerializeField] private bool _fogEnabled = true;
        [SerializeField, Range(0f, 0.001f)] private float _atmosphericExtinction = 0.0002f;
        [SerializeField, Range(100f, 8000f)] private float _atmosphericScaleHeight = 800f;
        [SerializeField, Range(0f, 1f)] private float _reflectionIntensity = 0.7f;

        [Header("Sun shafts")]
        [Tooltip("Light scattered by the air in the sun's beams, broken by trees, buildings, terrain and clouds. 0 = off.")]
        [SerializeField, Range(0f, 4f)] private float _sunShaftStrength = 1f;
        [Tooltip("How hazy the air in the beams is on a clear day (per metre). Weather fog adds to it.")]
        [SerializeField, Range(0f, 0.004f)] private float _sunShaftHaze = 0.0006f;
        [Tooltip("How far from the camera beams are traced, in metres. Shadows from trees and buildings reach 50 m; terrain and clouds reach the whole distance.")]
        [SerializeField, Range(50f, 1000f)] private float _sunShaftReach = 250f;
        [Tooltip("Rays streaming from the sun on screen past trees, ridges and cloud edges in front of it. 0 = off.")]
        [SerializeField, Range(0f, 4f)] private float _sunRayStrength = 1f;
        [Tooltip("How far round the sun the sky gives off rays, in screen heights.")]
        [SerializeField, Range(0.05f, 0.5f)] private float _sunRayRadius = 0.18f;
        [Tooltip("How quickly the rays fade along their length (closer to 1 = longer rays).")]
        [SerializeField, Range(0.9f, 0.995f)] private float _sunRayDecay = 0.965f;

        [Header("Weather")]
        [Tooltip("Off: the clouds, wind and fog are the materials' own settings.")]
        [SerializeField] private bool _weatherEnabled = true;
        [SerializeField] private WeatherState _weather = WeatherState.Clear;
        [Tooltip("Seconds the weather takes to change; 0 changes it at once.")]
        [SerializeField, Range(0f, 120f)] private float _weatherChangeSeconds = 20f;
        [Tooltip("The compass direction the wind blows towards: 0 north (+Z), 90 east (+X).")]
        [SerializeField, Range(0f, 360f)] private float _windTowards = 60f;
        [Tooltip("Scales the weather's wind strength near the ground (grass, trees, water, blown particles).")]
        [SerializeField, Range(0f, 2f)] private float _windStrength = 1f;
        [Tooltip("Scales how much the gusts swell and drop.")]
        [SerializeField, Range(0f, 2f)] private float _gustiness = 1f;
        [Tooltip("Scales how fast the cloud decks move.")]
        [SerializeField, Range(0f, 3f)] private float _cloudSpeed = 1f;
        [Tooltip("Metres added to the height of every cloud deck.")]
        [SerializeField, Range(-500f, 2000f)] private float _cloudBaseOffset;
        [Tooltip("0: dark weather is as bright as clear. 1: as the weather has it. 2: twice as dark.")]
        [SerializeField, Range(0f, 2f)] private float _darkness = 1f;
        [Tooltip("How much a lightning strike lights the land, as seen on screen (it is kept the same by night, " +
            "when the exposure is raised). 0 = the land is not lit; the sky and clouds still flash.")]
        [SerializeField, Range(0f, 0.5f)] private float _lightningGroundLight = 0.08f;

        [Header("Weather particles")]
        [SerializeField, Range(0f, 4f)] private float _rainDensity = 1f;
        [SerializeField, Range(0f, 3f)] private float _rainOpacity = 1f;
        [SerializeField, Range(0.25f, 3f)] private float _rainStreakLength = 1f;
        [Tooltip("Auto: snow where the region under the camera is below -3 °C on average, rain elsewhere.")]
        [SerializeField] private WeatherPrecipitation _precipitation = WeatherPrecipitation.Auto;
        [Tooltip("What the wind blows about near the ground. Auto picks it from the biome under the camera.")]
        [SerializeField] private WeatherParticulates _particulates = WeatherParticulates.Auto;
        [SerializeField, Range(0f, 4f)] private float _particulateDensity = 1f;
        [SerializeField, Range(0.25f, 3f)] private float _particulateSize = 1f;
        [Tooltip("Read only: the camera the weather follows and what it is drawing, refreshed twice a second in Play.")]
        [SerializeField, TextArea(3, 6)] private string _weatherStatus;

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
        }

        private SettingsSnapshot _previous;
        private Scene _scene;
        private Scene _capturedScene;        // the active scene whose RenderSettings were captured at start
        private Scene _renderSettingsScene;  // the active scene the skybox and sun were last set on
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
        private AtmosphereLuts _atmosphere;
        private Vector3 _atmosphereSunDirection, _atmosphereScales;
        private Vector4 _atmosphereSun;
        private bool _atmosphereEnabled;
        private WeatherDriver _weatherDriver;
        private WeatherParticles _weatherParticles;
        private GroundHeightMap _groundHeights;
        private WeatherPreset _lastWeather;
        private float _lastCloudAbove = float.NaN;
        private float _lastAmbientLightScale = float.NaN, _lastAmbientFlash = float.NaN;
        private readonly List<Terrain> _terrains = new();
        private bool _followSceneView;
        private SkyState _sky;
        private NightGrade _nightGrade;
        private bool _moonIsLight;
        private SkyReflection _skyReflection;
        private Vector3 _keyDirection = Vector3.up;
        private float _keyMoonShare = 1f;
        // The clear-sky light on open level ground right now (key light on the ground plus the sky's ambient), and
        // what it will be at full night: the twilight exposure floor keeps dusk and dawn from looking darker than night.
        private float _groundLightNow = 1f;
        private float _groundLightNight = 1f;
        private float _gradeStops = float.NaN;
        private float _groundFlash;
        private float _fogFloor = float.NaN, _nextFogFloor, _nextWeatherStatus;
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
            var ownScene = gameObject.scene;
            if (!ownScene.IsValid() || !ownScene.isLoaded || _sun == null || !_sun.isActiveAndEnabled ||
                _sun.type != LightType.Directional || _sun.gameObject.scene != ownScene ||
                _skyMaterial == null || _skyMaterial.shader == null ||
                _skyMaterial.shader.name != "Ninth Age/Sky" || !HasRequiredProperties(_skyMaterial))
            {
                Debug.LogError("Environment controller requires an enabled directional light in its own scene and a Ninth Age/Sky material with all required properties.", this);
                enabled = false;
                return;
            }

            _scene = ownScene;
            _capturedScene = SceneManager.GetActiveScene();
            _renderSettingsScene = _capturedScene;
            _sourceMaterial = _skyMaterial;
            _capturedSun = _sun;
            try
            {
                CaptureSettings();
                _ownedMaterial = new Material(_sourceMaterial);
                _ownedMaterial.hideFlags = HideFlags.DontSave;
                RenderSettings.skybox = _ownedMaterial;
                RenderSettings.sun = _capturedSun;
                AdvanceClock(0f);
                UpdateWeather();
                ApplySettings();
                UpdateCloudCookie();
                ApplySceneAmbient();
                _nightGrade = new NightGrade(_scene);
                ApplyNightGrade();
                _skyReflection = new SkyReflection(_scene);
                _atmosphere = AtmosphereLuts.TryCreate();
                _weatherParticles = WeatherParticles.TryCreate();
                _groundHeights = new GroundHeightMap();
                RenderPipelineManager.beginCameraRendering += RenderAtmosphere;
            }
            catch (Exception exception)
            {
                Debug.LogError($"Test environment initialization failed: {exception}", this);
                RestoreSettings();
                _sourceMaterial = null;
                _capturedSun = null;
                _previous = default;
                _scene = default;
                _capturedScene = default;
                _renderSettingsScene = default;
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
                gameObject.scene != _scene || !_scene.isLoaded)
            {
                Debug.LogError("Environment controller references or its scene changed; disabling and restoring the captured settings.", this);
                enabled = false;
                return;
            }

            KeepRenderSettings();
            AdvanceClock(Time.deltaTime);
            UpdateWeather();
            ApplySettings();
            UpdateCloudCookie();
            ApplySceneAmbient();
            ApplyNightGrade();
            PublishSunShafts();
            // The sky's reflection follows the camera; the ambient light is set straight from the sky each frame
            // (ApplySceneAmbient), so neither waits for Unity to rebuild the environment.
            var viewer = ViewCamera();
            _skyReflection?.Update(viewer != null ? viewer.transform.position : transform.position);
        }

        // RenderSettings belong to the active scene. When another scene becomes active, or something replaces
        // the skybox or sun, set ours again and make the ambient light be written again.
        private void KeepRenderSettings()
        {
            var active = SceneManager.GetActiveScene();
            if (active == _renderSettingsScene && RenderSettings.skybox == _ownedMaterial && RenderSettings.sun == _capturedSun)
                return;

            _renderSettingsScene = active;
            RenderSettings.skybox = _ownedMaterial;
            RenderSettings.sun = _capturedSun;
            _lastSceneAmbientTransmission = float.NaN;
        }

        private void OnDisable()
        {
            RestoreSettings();
        }

        // Rebuilds the atmosphere tables just before the game camera renders, so the aerial perspective
        // table matches where the camera is this frame.
        private void RenderAtmosphere(ScriptableRenderContext context, Camera camera)
        {
            if (_atmosphere == null || camera == null || camera != ViewCamera())
                return;
            if (!_atmosphereEnabled)
            {
                AtmosphereLuts.Disable();
                return;
            }
            _atmosphere.Render(camera, _atmosphereSunDirection, _atmosphereSun, _atmosphereScales);
        }

        // Moves the weather on and lets it set the clouds, wind and fog before the lighting reads them.
        private void UpdateWeather()
        {
            if (_weatherEnabled != (_weatherDriver != null))
            {
                if (_weatherDriver != null)
                {
                    _weatherDriver.Restore();
                    _weatherDriver = null;
                }
                else
                {
                    var clouds = _cloudMaterial != null && _cloudMaterial.shader != null &&
                        _cloudMaterial.shader.name == "Ninth Age/Cloud" ? _cloudMaterial : null;
                    _weatherDriver = new WeatherDriver(clouds);
                }
            }
            if (_weatherDriver == null)
                return;
            var camera = ViewCamera();
            if (camera == null)
            {
                _weatherStatus = "No camera to follow: tag the game camera MainCamera, or open a Scene view.";
                return;
            }
            var position = camera.transform.position;
            var ground = GroundHeight(position);
            if (float.IsNaN(_fogFloor) || Time.unscaledTime >= _nextFogFloor)
            {
                _fogFloor = FogFloor(position, ground);
                _nextFogFloor = Time.unscaledTime + FOG_FLOOR_SECONDS;
            }
            var tuning = new WeatherTuning
            {
                // The day's heating stirs the wind up through the afternoon; winter is windier than summer.
                WindScale = _windStrength * (_driveTimeOfDay ? (0.75f + 0.35f * _sky.DayWarmth) * (1f - 0.1f * _sky.Summer) : 1f),
                Gustiness = _gustiness, CloudSpeedScale = _cloudSpeed,
                CloudBaseOffset = _cloudBaseOffset, Darkness = _darkness, RainDensity = _rainDensity,
                RainOpacity = _rainOpacity, RainStreak = _rainStreakLength, ParticulateDensity = _particulateDensity,
                ParticulateSize = _particulateSize
            };
            _weatherDriver.Update(_weather, _weatherChangeSeconds, _windTowards, tuning, position, _fogFloor, Time.deltaTime);
            if (_weatherParticles != null)
                _weatherParticles.Render(camera, _weatherDriver, _precipitation, _particulates, tuning, _scene, ground,
                    _driveTimeOfDay ? _sky.SeasonalCelsius : 0f, _driveTimeOfDay ? _sky.Autumn : 0f,
                    _driveTimeOfDay ? Mathf.Max(_sky.Spring, _sky.Summer) : 1f, Time.deltaTime);
            if (Time.unscaledTime >= _nextWeatherStatus)
            {
                _nextWeatherStatus = Time.unscaledTime + 0.5f;
                var source = camera.cameraType == CameraType.SceneView ? "Scene view camera" : $"game camera {camera.name}";
                var moons = (_sky.DawnMoonDirection.y > 0f ? "dawn moon up" : "") +
                    (_sky.DawnMoonDirection.y > 0f && _sky.DuskMoonDirection.y > 0f ? ", " : "") +
                    (_sky.DuskMoonDirection.y > 0f ? "dusk moon up" : "");
                var clock = _driveTimeOfDay
                    ? $"{WorldCalendar.Format(WorldCalendar.DayOfYear(_month, _dayOfMonth))}, " +
                      $"{Mathf.FloorToInt(_timeOfDay):00}:{Mathf.FloorToInt(_timeOfDay * 60f) % 60:00}; sun " +
                      $"{Mathf.Asin(Mathf.Clamp(_sky.SunDirection.y, -1f, 1f)) * Mathf.Rad2Deg:0}°; " +
                      $"{(moons.Length > 0 ? moons : "no moon")}{(_moonIsLight ? " (lighting the scene)" : "")}; " +
                      $"aurora {_sky.Aurora:P0}; season {_sky.SeasonalCelsius:+0;-0} °C.\n"
                    : "";
                _weatherStatus = clock + $"Following the {source} at {position.y:0} m (ground {ground:0} m, fog floor {_fogFloor:0} m).\n" +
                    $"Cloud above it {_weatherDriver.CloudAboveCamera:P0}; wind {_weatherDriver.Wind:0.00}.\n" +
                    (_weatherParticles != null ? _weatherParticles.Status : "No particles: the Weather Particles shader is missing.") +
                    "\n" + (_skyReflection != null ? _skyReflection.Status : "No sky reflection.");
            }
        }

        // The camera the weather follows. In the Editor that is the Scene view while it was the last of the two views
        // clicked in (or when there is no game camera), so flying round the Scene view moves the weather, light and rain too.
        private Camera ViewCamera()
        {
#if UNITY_EDITOR
            var sceneView = UnityEditor.SceneView.lastActiveSceneView;
            var focused = UnityEditor.EditorWindow.focusedWindow;
            if (focused != null && sceneView != null && focused == sceneView)
                _followSceneView = true;
            else if (focused != null && focused.GetType().Name == "GameView")
                _followSceneView = false;
            if (sceneView != null && sceneView.camera != null && (_followSceneView || Camera.main == null))
                return sceneView.camera;
#endif
            return Camera.main;
        }

        // The height of the terrain under a place, or a little below the place where there is none.
        private float GroundHeight(Vector3 position)
        {
            Terrain.GetActiveTerrains(_terrains);
            return TryGroundHeight(position, out var height) ? height : position.y - 2f;
        }

        // The terrain's height under a place, from the terrains GetActiveTerrains last listed.
        private bool TryGroundHeight(Vector3 position, out float height)
        {
            foreach (var terrain in _terrains)
            {
                var data = terrain.terrainData;
                var local = position - terrain.transform.position;
                if (data != null && local.x >= 0f && local.z >= 0f && local.x < data.size.x && local.z < data.size.z)
                {
                    height = terrain.transform.position.y + terrain.SampleHeight(position);
                    return true;
                }
            }
            height = 0f;
            return false;
        }

        // Where the weather's fog lies: the lowest ground in the country round the camera, so fog pools in the valleys and
        // stays there when the camera climbs, rather than rising with it.
        private float FogFloor(Vector3 position, float ground)
        {
            var floor = ground;
            foreach (var radius in FOG_FLOOR_RADII)
            {
                for (var i = 0; i < FOG_FLOOR_SAMPLES; i++)
                {
                    var angle = (i + 0.5f) * Mathf.PI * 2f / FOG_FLOOR_SAMPLES;
                    var sample = position + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * radius;
                    if (TryGroundHeight(sample, out var height))
                        floor = Mathf.Min(floor, height);
                }
            }
            return floor;
        }

        // How much lightning lights the ground near the camera, 0 between flashes. Soft: it follows the strike's flicker
        // with a gentle rise and a slower fade, and it is divided by the night grade's exposure, so a flash looks as
        // subtle on screen at night as by day instead of being multiplied by the night's raised exposure.
        private float FlashAmbient()
        {
            var camera = ViewCamera();
            var target = 0f;
            if (_weatherDriver != null && _weatherDriver.Flash > 0.001f && camera != null)
            {
                var offset = _weatherDriver.FlashPosition - camera.transform.position;
                var distance = new Vector2(offset.x, offset.z).magnitude / FLASH_AMBIENT_DISTANCE;
                var exposure = float.IsNaN(_gradeStops) ? 0f : Mathf.Max(_gradeStops, 0f);
                target = Mathf.Max(_lightningGroundLight, 0f) * _weatherDriver.Flash / (1f + distance * distance) /
                    Mathf.Pow(2f, exposure);
            }
            var seconds = target > _groundFlash ? FLASH_GROUND_RISE_SECONDS : FLASH_GROUND_FALL_SECONDS;
            _groundFlash = Application.isPlaying
                ? Mathf.Lerp(_groundFlash, target, 1f - Mathf.Exp(-Time.deltaTime / seconds))
                : target;
            if (_groundFlash < 1e-5f)
                _groundFlash = 0f;
            return _groundFlash;
        }

        // The air the sky, sunlight and cloud light are worked out with: the authored settings, changed by the weather.
        private float EffectiveMieStrength()
        {
            var haze = _weatherDriver != null ? _weatherDriver.Current.Haze : 1f;
            if (_driveTimeOfDay)
            {
                // Summer and the afternoon's heat thicken the haze; dawn mist thickens it more on calm mornings.
                haze *= (1f + 0.2f * _sky.Summer) * (1f + 0.15f * _sky.DayWarmth) * (1f + 1.5f * _sky.DawnMist * Calm());
            }
            return Mathf.Clamp(_mieStrength * haze, 0f, 4f);
        }

        private float EffectiveRayleighStrength()
        {
            var blue = _weatherDriver != null ? _weatherDriver.Current.Rayleigh : 1f;
            // Cold, dry winter air is a deeper blue.
            if (_driveTimeOfDay)
                blue *= 1f - 0.06f * _sky.Summer;
            return Mathf.Clamp(_rayleighStrength * blue, 0f, 3f);
        }

        // The glow round the sun grows as it nears the horizon: golden hour.
        private float EffectiveSunGlow()
        {
            var glow = Mathf.Clamp(_sunGlowIntensity, 0f, 2f);
            if (!_driveTimeOfDay)
                return glow;
            var low = 1f - Mathf.Clamp01(_sky.SunDirection.y * 4f);
            return Mathf.Clamp(glow * (1f + 0.8f * low * low), 0f, 2f);
        }

        // 1 in still air, 0 in a breeze: mist only gathers on calm mornings.
        private float Calm()
        {
            var wind = _weatherDriver != null ? _weatherDriver.Wind : 0f;
            return 1f - Mathf.Clamp01(wind * 2.5f);
        }

        // Moves the clock on and works out the sky for this moment.
        private void AdvanceClock(float deltaTime)
        {
            if (!_driveTimeOfDay)
                return;
            if (_dayLengthMinutes > 0f)
            {
                _timeOfDay += deltaTime * 24f / (_dayLengthMinutes * 60f);
                while (_timeOfDay >= 24f)
                {
                    _timeOfDay -= 24f;
                    if (_advanceSeasons)
                    {
                        var tomorrow = WorldCalendar.DayOfYear(_month, _dayOfMonth) % WorldCalendar.DAYS_PER_YEAR + 1;
                        WorldCalendar.MonthAndDay(tomorrow, out _month, out _dayOfMonth);
                    }
                }
            }
            var hours = Mathf.Floor(Mathf.Clamp(_timeOfDay, 0f, 24f) / CLOCK_STEP_HOURS) * CLOCK_STEP_HOURS;
            _sky = SkyClock.Evaluate(_latitude, WorldCalendar.DayOfYear(_month, _dayOfMonth), hours, _seasonalSwing);
        }

        // The moon that lights the scene once the sun is down: the higher of the two.
        private Vector3 KeyMoon()
        {
            return _sky.DawnMoonDirection.y >= _sky.DuskMoonDirection.y ? _sky.DawnMoonDirection : _sky.DuskMoonDirection;
        }

        // The night's key light once the sun is down: the higher moon while it is up, blending into the night sky's soft
        // light from high in the aurora's band as the moon sets, so the light turns smoothly and never goes out.
        // moonShare is the moon's part of it: only that is a real light in the sky, which clouds and fog are lit by.
        private void NightKey(out Vector3 direction, out Color color, out float intensity, out float moonShare)
        {
            var moon = KeyMoon();
            var moonElevation = Mathf.Asin(Mathf.Clamp(moon.y, -1f, 1f)) * Mathf.Rad2Deg;
            var moonPart = Mathf.Clamp(_moonIntensity, 0f, 0.5f) * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-2f, 6f, moonElevation));
            var skyPart = Mathf.Clamp(_nightSkyLight, 0f, 0.3f) * (0.6f + 0.4f * Mathf.Clamp01(_sky.Aurora * _auroraBrightness));
            var track = _sky.AuroraTrack;
            var skyDirection = new Vector3(Mathf.Cos(track), Mathf.Sin(track), 0.3f).normalized;
            var skyShare = skyPart / Mathf.Max(moonPart + skyPart, 1e-5f);
            moonShare = 1f - skyShare;
            direction = Vector3.Slerp(moon.y > 0f ? moon : skyDirection, skyDirection, skyShare).normalized;
            color = Color.Lerp(MOON_COLOR, NIGHT_SKY_COLOR, skyShare);
            intensity = (moonPart + skyPart) * Mathf.Max(_nightBrightness, 0f);
        }

        // The key light through the day and night: the sun, dimmed by the air and fading out from 1 deg above to 3 deg
        // below the horizon, plus the night's key light (NightKey), fading in from NIGHT_KEY_STARTS_BELOW to
        // NIGHT_KEY_FULL_BELOW. The two overlap, so twilight never goes dark. Returns the light's direction (weighted by
        // the two lights' brightness, so it turns smoothly from the sun to the night key), its linear colour times
        // intensity, and how much of it the clouds and fog take (only the sun and the moons, see MOON_AIR_SCALE).
        private Vector3 BlendKeyLight(float sunElevationDegrees, float scatteringBlend, float rayleighStrength,
            float mieStrength, out Vector3 light, out float airShare)
        {
            var sunFade = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-3f, 1f, sunElevationDegrees));
            var sunLight = AttenuatedKey(_sunColor, Mathf.Clamp(_sunIntensity, 0f, 5f) * sunFade, sunElevationDegrees,
                scatteringBlend, rayleighStrength, mieStrength);
            var nightFade = Mathf.SmoothStep(0f, 1f,
                Mathf.InverseLerp(NIGHT_KEY_STARTS_BELOW, NIGHT_KEY_FULL_BELOW, sunElevationDegrees));
            var nightLight = Vector3.zero;
            var nightDirection = Vector3.up;
            var moonShare = 0f;
            if (nightFade > 0f)
            {
                NightKey(out nightDirection, out var nightColor, out var nightIntensity, out moonShare);
                var nightElevation = Mathf.Asin(Mathf.Clamp(nightDirection.y, -1f, 1f)) * Mathf.Rad2Deg;
                nightLight = AttenuatedKey(nightColor, nightIntensity * nightFade, nightElevation, scatteringBlend,
                    rayleighStrength, mieStrength);
            }
            light = sunLight + nightLight;
            var sunWeight = sunLight.x + sunLight.y + sunLight.z;
            var nightWeight = nightLight.x + nightLight.y + nightLight.z;
            // The sun lights from no lower than 2 deg up, so a setting sun never lights the land from below.
            var sunDirection = _sky.SunDirection;
            if (sunDirection.y < 0.035f)
            {
                var flat = new Vector3(sunDirection.x, 0f, sunDirection.z);
                flat = flat.sqrMagnitude > 1e-8f ? flat.normalized : Vector3.forward;
                sunDirection = (flat + Vector3.up * 0.035f).normalized;
            }
            var total = sunWeight + nightWeight;
            airShare = total > 1e-6f ? (sunWeight + nightWeight * moonShare * MOON_AIR_SCALE) / total : 1f;
            if (total <= 1e-6f)
                return nightFade > 0.5f ? nightDirection : sunDirection;
            var direction = sunDirection * sunWeight + nightDirection * nightWeight;
            return direction.sqrMagnitude > 1e-8f ? direction.normalized : nightDirection;
        }

        // A light's linear colour times intensity once the air between has dimmed and reddened it.
        private static Vector3 AttenuatedKey(Color color, float intensity, float elevationDegrees, float scatteringBlend,
            float rayleighStrength, float mieStrength)
        {
            var tint = color.linear;
            var transmittance = scatteringBlend <= 0f || (rayleighStrength == 0f && mieStrength == 0f)
                ? Vector3.one
                : Vector3.Lerp(Vector3.one, CalculateSolarTransmittance(elevationDegrees, rayleighStrength, mieStrength),
                    scatteringBlend);
            return new Vector3(tint.r * transmittance.x, tint.g * transmittance.y, tint.b * transmittance.z) * intensity;
        }

        // Sun shafts and rays follow the key light only while it is the sun or a moon, never the night sky's fill light, which
        // comes from everywhere and casts no beams. Lightning flashes are too brief to trace.
        private void PublishSunShafts()
        {
            var strength = _fogEnabled ? _sunShaftStrength * Mathf.Clamp01(_keyMoonShare) : 0f;
            Shader.SetGlobalVector(SUN_SHAFTS_ID, strength > 0.001f
                ? new Vector4(strength, _sunShaftHaze, _sunShaftReach, 1f)
                : Vector4.zero);
            var rays = _fogEnabled ? _sunRayStrength * Mathf.Clamp01(_keyMoonShare) : 0f;
            Shader.SetGlobalVector(SUN_RAYS_ID, rays > 0.001f
                ? new Vector4(rays, _sunRayRadius, _sunRayDecay, 1f)
                : Vector4.zero);
        }

        // The light on open level ground under a clear sky, now and at full night tonight: the key light (already dimmed
        // by the air) times how high it stands, plus the sky's ambient (the authored sky colour as daylight leaves it,
        // and the night's own). Weather and clouds are left out on purpose: they change both alike, and the night grade
        // already adapts to them.
        private void MeasureGroundLight(float keyUp, Vector3 keyLight, float scatteringBlend,
            float rayleighStrength, float mieStrength)
        {
            var luminance = new Vector3(0.2126f, 0.7152f, 0.0722f);
            var dayAmbient = ToLinearRgb(_ambientSkyColor) *
                ((0.25f + 0.75f * Mathf.Sqrt(Mathf.Clamp01(_sky.SunDirection.y))) * _sky.SkyLight);
            var ambientNow = Vector3.Dot(dayAmbient + NightAmbient(), luminance);
            _groundLightNow = Vector3.Dot(keyLight, luminance) * Mathf.Max(keyUp, 0f) + ambientNow;

            NightKey(out var nightDirection, out var nightColor, out var nightIntensity, out _);
            var nightElevation = Mathf.Asin(Mathf.Clamp(nightDirection.y, -1f, 1f)) * Mathf.Rad2Deg;
            var nightKey = AttenuatedKey(nightColor, nightIntensity, nightElevation, scatteringBlend,
                rayleighStrength, mieStrength);
            var dark = Mathf.Max(1f - _sky.SkyLight, 1e-4f);
            _groundLightNight = Vector3.Dot(nightKey, luminance) * Mathf.Max(nightDirection.y, 0f) +
                Vector3.Dot(NightAmbient(), luminance) / dark;
        }

        // Raises the exposure and cools and calms the colour as night falls (the night grade volume).
        // Exposure: the larger of the night's (Night Exposure, plus adapting to dark weather, as night falls) and the
        // twilight floor. Around sunset the sun's light has gone before the night's exposure has risen, so the land
        // would dip darker than the night that follows; the floor raises the exposure just enough that clear-sky
        // ground is never darker than it will be at full night, the way the eye adapts. It is zero by day and equals
        // Night Exposure at full night, so day and night look as before. Eased over about a second.
        private void ApplyNightGrade()
        {
            if (_nightGrade == null)
                return;
            var night = _driveTimeOfDay ? 1f - _sky.SkyLight : 0f;
            // At night the eye adapts to dark weather too: the exposure makes up most of what the weather's darkening
            // takes away (a storm's 0.18 light scale is +2.5 stops; NIGHT_WEATHER_DARKENING of that is kept), so a
            // stormy night is darker than a clear one but never black. By day the weather's darkening stays whole.
            var weatherLight = _weatherDriver != null ? Mathf.Clamp(_weatherDriver.Current.LightScale, 0.02f, 1f) : 1f;
            var adapt = (1f - NIGHT_WEATHER_DARKENING) * -Mathf.Log(weatherLight, 2f);
            var stops = (_nightExposure + adapt) * night;
            if (_driveTimeOfDay && _groundLightNow > 1e-6f && _groundLightNight > 1e-6f)
            {
                var floor = Mathf.Log(_groundLightNight / _groundLightNow, 2f) + _nightExposure;
                stops = Mathf.Max(stops, Mathf.Clamp(floor, 0f, _nightExposure));
            }
            _gradeStops = float.IsNaN(_gradeStops) || !Application.isPlaying
                ? stops
                : Mathf.Lerp(_gradeStops, stops, 1f - Mathf.Exp(-3f * Time.deltaTime));
            _nightGrade.Apply(night, _gradeStops, _nightDesaturation, _nightCoolness);
        }

        // Tells the sky shader about the night: the two moons, the aurora, shooting stars and how much daylight is left.
        private void PublishNightSky()
        {
            if (!_driveTimeOfDay)
            {
                Shader.SetGlobalVector(NIGHT_GLOW_ID, Vector4.zero);
                return;
            }
            var night = Mathf.Max(_nightBrightness, 0f);
            var dark = 1f - _sky.SkyLight;
            Shader.SetGlobalVector(NIGHT_SKY_ID, new Vector4(_sky.Aurora * Mathf.Max(_auroraBrightness, 0f) * night,
                MOON_DISK_RADIANCE * Mathf.Lerp(MOON_DAY_VISIBILITY, night, dark), _sky.AuroraTrack, _sky.SkyLight));
            var keyMoon = KeyMoon();
            Shader.SetGlobalVector(MOON_DIRECTION_ID, new Vector4(keyMoon.x, keyMoon.y, keyMoon.z, 0f));
            Shader.SetGlobalVector(SUN_DIRECTION_WS_ID, new Vector4(_sky.SunDirection.x, _sky.SunDirection.y,
                _sky.SunDirection.z, 0f));
            Shader.SetGlobalVector(DAWN_MOON_ID, new Vector4(_sky.DawnMoonDirection.x, _sky.DawnMoonDirection.y,
                _sky.DawnMoonDirection.z, _sky.DawnMoonSpin));
            Shader.SetGlobalVector(DUSK_MOON_ID, new Vector4(_sky.DuskMoonDirection.x, _sky.DuskMoonDirection.y,
                _sky.DuskMoonDirection.z, _sky.DuskMoonSpin));
            var laneChance = Mathf.Clamp01(Mathf.Max(_meteorRate, 0f) * METEOR_SLOT_SECONDS / 60f / METEOR_LANES);
            Shader.SetGlobalVector(METEORS_ID, new Vector4(laneChance, _sky.Meteors * night, 0f, 0f));
            Shader.SetGlobalVector(MOON_FIELD_ID, new Vector4(0.5f * Mathf.Clamp(_moonArc, 4f, 90f),
                0.5f * Mathf.Clamp(_moonArcWidth, 1f, 20f), 0f, 0f));
            var glow = NIGHT_GLOW * (night * dark);
            Shader.SetGlobalVector(NIGHT_GLOW_ID, new Vector4(glow.x, glow.y, glow.z, 1f));
        }

        // The ambient light the night adds: airglow, the aurora, and each moon by its height.
        private Vector3 NightAmbient()
        {
            if (!_driveTimeOfDay)
                return Vector3.zero;
            var moonsUp = Mathf.Clamp01(_sky.DawnMoonDirection.y * 1.5f) + Mathf.Clamp01(_sky.DuskMoonDirection.y * 1.5f);
            return (NIGHT_AMBIENT + AURORA_AMBIENT * (_sky.Aurora * Mathf.Max(_auroraBrightness, 0f)) + MOON_AMBIENT * moonsUp) *
                (Mathf.Max(_nightBrightness, 0f) * (1f - _sky.SkyLight));
        }

        // The aurora's light on the air and clouds: it hangs over them, so they catch far more of it than the ground.
        private Vector3 AuroraAirLight()
        {
            if (!_driveTimeOfDay)
                return Vector3.zero;
            return AURORA_AIR_LIGHT * (_sky.Aurora * Mathf.Max(_auroraBrightness, 0f) * Mathf.Max(_nightBrightness, 0f) *
                (1f - _sky.SkyLight));
        }

        private float EffectiveMieAnisotropy()
        {
            var glow = _weatherDriver != null ? _weatherDriver.Current.SunGlow : 0f;
            return Mathf.Clamp(_mieAnisotropy + glow, 0f, 0.9f);
        }

        private float EffectiveAtmosphereExposure()
        {
            var exposure = _weatherDriver != null ? _weatherDriver.Current.Exposure : 1f;
            return Mathf.Clamp(_atmosphereExposure * exposure, 0f, 32f);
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
                AtmosphericFog = Shader.GetGlobalVector(ATMOSPHERIC_FOG_ID)
            };
        }

        private void ApplySettings()
        {
            var elevationDegrees = Mathf.Clamp(_sunElevation, 0f, 90f);
            var azimuthDegrees = Mathf.Repeat(_sunAzimuth, 360f);
            // With the clock running the light is the sun, or the night's key light (NightKey) once the sun is a few degrees down.
            var sunElevationDegrees = _driveTimeOfDay ? Mathf.Asin(Mathf.Clamp(_sky.SunDirection.y, -1f, 1f)) * Mathf.Rad2Deg
                : elevationDegrees;
            var sunGlow = EffectiveSunGlow();
            var scatteringBlend = Mathf.Clamp01(_scatteringBlend);
            var rayleighStrength = EffectiveRayleighStrength();
            var mieStrength = EffectiveMieStrength();
            // With the clock running, the key light is the sun and the night's key light together through twilight.
            var keyLight = Vector3.zero;
            var keyMoonShare = 1f;
            if (_driveTimeOfDay)
            {
                var key = BlendKeyLight(sunElevationDegrees, scatteringBlend, rayleighStrength, mieStrength,
                    out keyLight, out keyMoonShare);
                elevationDegrees = Mathf.Asin(Mathf.Clamp(key.y, -1f, 1f)) * Mathf.Rad2Deg;
                azimuthDegrees = Mathf.Repeat(Mathf.Atan2(key.x, key.z) * Mathf.Rad2Deg, 360f);
            }
            _moonIsLight = _driveTimeOfDay && keyMoonShare < 0.5f;
            if (_driveTimeOfDay)
                MeasureGroundLight(Mathf.Sin(elevationDegrees * Mathf.Deg2Rad), keyLight, scatteringBlend,
                    rayleighStrength, mieStrength);
            var mieAnisotropy = EffectiveMieAnisotropy();
            var atmosphereExposure = EffectiveAtmosphereExposure();
            var weatherOn = _weatherDriver != null;
            var weather = weatherOn ? _weatherDriver.Current : default;
            var sky = (_zenithColor, _horizonColor, _groundColor, _sunColor, _sunGlowColor,
                elevationDegrees, azimuthDegrees, Mathf.Clamp(_sunDiameter, 0.1f, 5f),
                Mathf.Clamp(_sunDiskIntensity, 0f, 32f), sunGlow,
                Mathf.Clamp(_atmosphereFalloff, 0.1f, 4f), Mathf.Clamp01(_horizonHaze),
                scatteringBlend, rayleighStrength, mieStrength, mieAnisotropy, atmosphereExposure);
            var validCloud = _cloudMaterial != null && _cloudMaterial.shader != null &&
                _cloudMaterial.shader.name == "Ninth Age/Cloud" &&
                _cloudMaterial.HasProperty(CLOUD_COVERAGE_ID) &&
                _cloudMaterial.HasProperty(CLOUD_WATER_ID) &&
                _cloudMaterial.HasProperty(CLOUD_THICKNESS_ID);
            var coverage = validCloud ? Mathf.Clamp01(_cloudMaterial.GetFloat(CLOUD_COVERAGE_ID)) : 0f;
            var water = validCloud ? Mathf.Clamp01(_cloudMaterial.GetFloat(CLOUD_WATER_ID)) : 0f;
            var thickness = validCloud ? Mathf.Clamp(_cloudMaterial.GetFloat(CLOUD_THICKNESS_ID), 1f, 8000f) : 1f;
            var fogExtinction = Mathf.Clamp(_atmosphericExtinction, 0f, 0.001f);
            var fogScaleHeight = Mathf.Clamp(_atmosphericScaleHeight, 100f, 8000f);
            if (_driveTimeOfDay)
            {
                // Dawn mist: the air near the ground thickens and lies lower on calm mornings, then burns off.
                var mist = _sky.DawnMist * Calm();
                fogExtinction = Mathf.Clamp(fogExtinction * (1f + 4f * mist), 0f, 0.002f);
                fogScaleHeight = Mathf.Max(100f, fogScaleHeight * (1f - 0.6f * mist));
            }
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
            var cloudAbove = weatherOn ? _weatherDriver.CloudAboveCamera : 1f;
            if (!skyChanged && _hasApplied && _lastLighting.Equals(lighting) && _lastWeather.Equals(weather) &&
                _lastCloudAbove == cloudAbove)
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
            var keyColor = _sunColor;
            if (_driveTimeOfDay)
            {
                // The blended key light (BlendKeyLight), already dimmed by the air.
                var peakLight = Mathf.Max(keyLight.x, Mathf.Max(keyLight.y, keyLight.z));
                _capturedSun.color = peakLight > 1e-6f
                    ? new Color(keyLight.x / peakLight, keyLight.y / peakLight, keyLight.z / peakLight, 1f).gamma
                    : MOON_COLOR;
                _capturedSun.intensity = peakLight;
            }
            else if (scatteringBlend <= 0f || (rayleighStrength == 0f && mieStrength == 0f))
            {
                _capturedSun.color = keyColor;
                _capturedSun.intensity = baseIntensity;
            }
            else
            {
                var transmittance = Vector3.Lerp(Vector3.one,
                    CalculateSolarTransmittance(elevationDegrees, rayleighStrength, mieStrength),
                    scatteringBlend);
                var peak = Mathf.Max(transmittance.x,
                    Mathf.Max(transmittance.y, transmittance.z));
                var tint = keyColor.linear;
                // Keep intensity attenuation separate from normalized spectral tint.
                var normalizer = Mathf.Max(peak, 1e-6f);
                var attenuatedTint = new Color(
                    tint.r * transmittance.x / normalizer,
                    tint.g * transmittance.y / normalizer,
                    tint.b * transmittance.z / normalizer, keyColor.a);
                _capturedSun.color = attenuatedTint.gamma;
                _capturedSun.intensity = baseIntensity * peak;
            }
            // At night only the moon is a real light in the sky; the night sky's soft key light is a fill for the ground,
            // so the clouds, fog and rain are not lit by it as if by a bright moon.
            _keyMoonShare = keyMoonShare;
            _keyDirection = towardSun;
            var clearSun = _capturedSun.color.linear * (_capturedSun.intensity * _keyMoonShare);
            // Dark weather dims the light the clouds are lit by, so storm clouds read dark from below.
            var cloudLight = weatherOn ? weather.CloudLight : 1f;
            Shader.SetGlobalVector(CLOUD_SUN_DIRECTION_ID,
                new Vector4(towardSun.x, towardSun.y, towardSun.z, 0f));
            Shader.SetGlobalVector(CLOUD_SUN_LIGHT_ID,
                new Vector4(clearSun.r * cloudLight, clearSun.g * cloudLight, clearSun.b * cloudLight, 1f));
            var transmission = CloudLayerSettings.Estimate(_cloudMaterial, towardSun.y, out _);
            // Only the cloud still above the camera dims its sun: on a peak above the clouds the sun is out.
            transmission = 1f - cloudAbove * (1f - transmission);
            _clearSunIntensity = _capturedSun.intensity;
            // Dark weather and fog dim the sunlight on the ground; the clouds above still get the clear sun.
            if (weatherOn)
                _clearSunIntensity *= weather.LightScale * _weatherDriver.FogSunTransmission(towardSun.y);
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
                _ownedMaterial.SetFloat(SUN_GLOW_INTENSITY_ID, sunGlow);
                _ownedMaterial.SetFloat(ATMOSPHERE_FALLOFF_ID, Mathf.Clamp(_atmosphereFalloff, 0.1f, 4f));
                _ownedMaterial.SetFloat(HORIZON_HAZE_ID, Mathf.Clamp01(_horizonHaze));
                _ownedMaterial.SetFloat(SCATTERING_BLEND_ID, scatteringBlend);
                _ownedMaterial.SetFloat(RAYLEIGH_STRENGTH_ID, rayleighStrength);
                _ownedMaterial.SetFloat(MIE_STRENGTH_ID, mieStrength);
                _ownedMaterial.SetFloat(MIE_ANISOTROPY_ID, mieAnisotropy);
                _ownedMaterial.SetFloat(ATMOSPHERE_EXPOSURE_ID, atmosphereExposure);
            }

            // The default reflection is the live sky once SkyReflection has its first render: setting it back to the
            // skybox here as well made the two take turns, and reflective leaves flashed.
            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientIntensity = 1f;
            RenderSettings.fog = false;
            if (_skyReflection == null || !_skyReflection.Live)
                RenderSettings.defaultReflectionMode = DefaultReflectionMode.Skybox;
            RenderSettings.reflectionIntensity = Mathf.Clamp01(_reflectionIntensity);
            _atmosphereScales = new Vector3(rayleighStrength, mieStrength, mieAnisotropy);
            _atmosphereEnabled = scatteringBlend > 0f;
            var sunTint = _sunColor.linear;
            // The sky tables always keep the true sun, also below the horizon, so twilight fades smoothly into night.
            _atmosphereSunDirection = _driveTimeOfDay ? _sky.SunDirection : towardSun;
            _atmosphereSun = new Vector4(sunTint.r, sunTint.g, sunTint.b, 0f) * atmosphereExposure;
            PublishCloudLighting(towardSun, _driveTimeOfDay ? _sky.SunDirection : towardSun,
                new Vector3(clearSun.r, clearSun.g, clearSun.b), cloudLight);
            PublishNightSky();
            Shader.SetGlobalVector(ATMOSPHERIC_FOG_ID,
                new Vector4(fogExtinction, fogScaleHeight, _fogEnabled ? 1f : 0f, 1f));
            _lastSky = sky;
            _lastLighting = lighting;
            _lastWeather = weather;
            _lastCloudAbove = cloudAbove;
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
                    // The cookie covers 8 km round the camera the weather follows (it used to be round the world's origin, so
                    // far from it the clouds cast no moving shadows). Snapped to whole texels so the shadows do not crawl.
                    var viewer = ViewCamera();
                    // The terrain's heights round the camera tell the cookie which cloud lies below the ground it lands on.
                    if (viewer != null && _weatherDriver != null)
                        _groundHeights?.Update(viewer.transform.position);
                    var offset3 = tr.InverseTransformPoint(viewer != null ? viewer.transform.position : Vector3.zero);
                    const float texel = COOKIE_WORLD_SIZE / COOKIE_SIZE;
                    var offset = new Vector2(Mathf.Round(offset3.x / texel) * texel, Mathf.Round(offset3.y / texel) * texel);
                    var center = tr.position + tr.right * offset.x + tr.up * offset.y;
                    var right = tr.right * COOKIE_WORLD_SIZE;
                    var up = tr.up * COOKIE_WORLD_SIZE;
                    var towardSun = -tr.forward;
                    _cloudCookieProperties.Clear();
                    // w: cloud below this height casts no shadow; with weather on, cloud under the camera's peak leaves it in sun.
                    var shadowFloor = _weatherDriver != null ? _weatherDriver.CameraHeight : 0f;
                    _cloudCookieProperties.SetVector(COOKIE_CENTER_ID, new Vector4(center.x, center.y, center.z, shadowFloor));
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
                            !_scene.isLoaded ||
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
            // The same atmosphere the sky tables are built from, so sunlight and sky agree.
            return AtmosphereLuts.SolarTransmittance(elevationDegrees,
                Mathf.Clamp(rayleighStrength, 0f, 3f), Mathf.Clamp(mieStrength, 0f, 4f));
        }

        private static Vector3 ToLinearRgb(Color color)
        {
            var c = color.linear;
            return new Vector3(c.r, c.g, c.b);
        }

        // The ambient probe for a three-colour sky, set straight away instead of waiting for Unity to rebuild the
        // environment (which steps the light once a second while the sun moves). The equator colour all round, plus
        // the sky's and the ground's difference as broad lights from straight up and straight down: the same gradient
        // a trilight sky gives.
        private static SphericalHarmonicsL2 TrilightProbe(Vector3 sky, Vector3 equator, Vector3 ground)
        {
            var probe = new SphericalHarmonicsL2();
            probe.AddAmbientLight(new Color(Mathf.Max(0f, equator.x), Mathf.Max(0f, equator.y), Mathf.Max(0f, equator.z)));
            var up = sky - equator;
            probe.AddDirectionalLight(Vector3.up, new Color(up.x, up.y, up.z), 1f);
            var down = ground - equator;
            probe.AddDirectionalLight(Vector3.down, new Color(down.x, down.y, down.z), 1f);
            return probe;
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
            var glowStrength = EffectiveSunGlow();
            var legacy = gradient + glowColor *
                (Mathf.Pow(Mathf.Clamp01(mu), 16f) * glowStrength);
            var blend = Mathf.Clamp01(_scatteringBlend);
            if (blend <= 0f)
                return legacy;

            var ray = new Vector3(0.0464f, 0.1085f, 0.2648f) * EffectiveRayleighStrength();
            var mieStrength = EffectiveMieStrength();
            var tau = ray + Vector3.one * (0.022f * mieStrength);
            var viewMass = CloudAirMass(y);
            var sunMass = CloudAirMass(towardSun.y);
            var phaseR = 0.05968310366f * (1f + mu * mu);
            var g = EffectiveMieAnisotropy();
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
            var atmosphere = scatter * EffectiveAtmosphereExposure() +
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

        // towardSun is the light's direction (the moon at night); sunDirection is the true sun, which lights the day sky.
        private void PublishCloudLighting(Vector3 towardSun, Vector3 sunDirection, Vector3 clearSun, float cloudLight)
        {
            var horizontal = new Vector3(sunDirection.x, 0f, sunDirection.z);
            horizontal = horizontal.sqrMagnitude > 1e-8f ?
                horizontal.normalized : Vector3.forward;
            var perpendicular = Vector3.Cross(Vector3.up, horizontal);
            // Rotate quadrature with solar azimuth to avoid cardinal-direction pumping.
            var axisA = (horizontal + perpendicular).normalized;
            var axisB = (horizontal - perpendicular).normalized;
            var upper = 0.4f * EvaluateDiffuseSky(Vector3.up, sunDirection) +
                0.6f * AverageCloudSkyRing(0.70710678f, sunDirection, axisA, axisB);
            var horizon = AverageCloudSkyRing(0.10f, sunDirection, axisA, axisB);
            // Twilight drains the day sky's light; the night adds its own starlight and moonlight.
            var dayScale = _driveTimeOfDay ? _sky.SkyLight : 1f;
            var night = NightAmbient();
            var aurora = AuroraAirLight();
            upper = upper * dayScale + night + aurora;
            horizon = horizon * dayScale + 0.8f * night + 0.6f * aurora;
            // Ground bounce proxy: authored ambient ground tint times diffuse sky light.
            var ground = Vector3.Scale(ToLinearRgb(_ambientGroundColor),
                0.6f * upper + 0.4f * horizon);
            Shader.SetGlobalVector(CLOUD_HORIZON_LIGHT_ID,
                new Vector4(horizon.x, horizon.y, horizon.z, 0f) * cloudLight);
            Shader.SetGlobalVector(CLOUD_GROUND_LIGHT_ID,
                new Vector4(ground.x, ground.y, ground.z, 0f) * cloudLight);
            Shader.SetGlobalVector(CLOUD_SKY_LIGHT_ID,
                new Vector4(upper.x * cloudLight, upper.y * cloudLight, upper.z * cloudLight, 1f));

            _sceneAmbientSunUp = Mathf.Clamp01(towardSun.y);
            _sceneAmbientSun = clearSun;
            var daylight = (0.25f + 0.75f * Mathf.Sqrt(Mathf.Clamp01(sunDirection.y))) * dayScale;
            _clearSceneSky = Vector3.Lerp(ToLinearRgb(_ambientSkyColor) * daylight + night,
                upper, 0.35f);
            _clearSceneEquator = Vector3.Lerp(ToLinearRgb(_ambientEquatorColor) * daylight + 0.8f * night,
                horizon, 0.35f);
            _clearSceneGround = Vector3.Lerp(ToLinearRgb(_ambientGroundColor) * daylight + 0.3f * night,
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
            var lightScale = _weatherDriver != null ? _weatherDriver.Current.LightScale : 1f;
            var flash = FlashAmbient();
            if (!float.IsNaN(_lastSceneAmbientTransmission) &&
                Mathf.Abs(transmission - _lastSceneAmbientTransmission) < 0.01f &&
                lightScale == _lastAmbientLightScale && flash == _lastAmbientFlash)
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
            // The weather darkens the sky light; lightning lights everything from above for a moment.
            var flashColor = WeatherDriver.FlashColor;
            var flashLight = new Vector3(flashColor.r, flashColor.g, flashColor.b) * flash;
            sky = sky * lightScale + flashLight;
            equator = equator * lightScale + 0.7f * flashLight;
            ground = ground * lightScale + 0.3f * flashLight;

            RenderSettings.ambientSkyColor = LinearAmbientColor(sky);
            RenderSettings.ambientEquatorColor = LinearAmbientColor(equator);
            RenderSettings.ambientGroundColor = LinearAmbientColor(ground);
            RenderSettings.ambientProbe = TrilightProbe(sky, equator, ground);
            if (_weatherDriver != null)
            {
                // The fog, rain and blown particles are lit by the same sky light, and by the sun the clouds let through.
                var sunThrough = _sceneAmbientSun * (transmission * lightScale *
                    Mathf.Sqrt(_weatherDriver.FogSunTransmission(_sceneAmbientSunUp)));
                WeatherDriver.PublishLight(0.5f * (sky + equator) + AuroraAirLight() * lightScale,
                    Mathf.Lerp(0.25f, 1f, transmission) * lightScale,
                    sunThrough, _keyDirection);
            }
            _lastSceneAmbientTransmission = transmission;
            _lastAmbientLightScale = lightScale;
            _lastAmbientFlash = flash;
        }

        private void RestoreSettings()
        {
            if (_ownedMaterial == null)
                return;

            ReleaseCloudCookie();
            _nightGrade?.Dispose();
            _nightGrade = null;
            _skyReflection?.Dispose();
            _skyReflection = null;
            _weatherDriver?.Restore();
            _weatherDriver = null;
            _weatherParticles?.Dispose();
            _weatherParticles = null;
            _groundHeights?.Dispose();
            _groundHeights = null;
            _lastWeather = default;
            _lastCloudAbove = float.NaN;
            Shader.SetGlobalVector(NIGHT_GLOW_ID, Vector4.zero);
            Shader.SetGlobalVector(SUN_SHAFTS_ID, Vector4.zero);
            Shader.SetGlobalVector(SUN_RAYS_ID, Vector4.zero);
            _gradeStops = float.NaN;
            _lastAmbientLightScale = _lastAmbientFlash = float.NaN;
            _groundFlash = 0f;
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
            var sameScene = _capturedScene.IsValid() && _capturedScene.isLoaded && SceneManager.GetActiveScene() == _capturedScene;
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
            RenderPipelineManager.beginCameraRendering -= RenderAtmosphere;
            _atmosphere?.Dispose();
            _atmosphere = null;
            Destroy(_ownedMaterial);
            _ownedMaterial = null;
            _sourceMaterial = null;
            _capturedSun = null;
            _previous = default;
            _scene = default;
            _capturedScene = default;
            _renderSettingsScene = default;
            _hasApplied = false;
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
