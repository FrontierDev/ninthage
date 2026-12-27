using UnityEngine;

namespace Game.Client.Rendering
{
    /// <summary>
    /// Brings a kind of weather: blends the presets while the weather changes and sets the cloud decks, the wind, the fog,
    /// the rain, the wetness and the lightning from one state, so they always agree. It writes the cloud material's
    /// weather values while it runs and puts them back in <see cref="Restore"/>.
    /// </summary>
    public sealed class WeatherDriver
    {
        private const float MIDDLE_VEER_DEGREES = 20f, HIGH_VEER_DEGREES = 40f;   // the wind turns clockwise with height
        private const float MIDDLE_SPEED_SCALE = 1.6f, HIGH_SPEED_SCALE = 2.6f;
        private const float DECK_GAP = 150f;
        private const float SHADE_DEPTH = 100f;          // m of fully wet cloud that casts most of a deck's shade
        private const float HIGH_SHADE_WEIGHT = 0.15f;   // thin ice cloud barely dims the day
        private const float CLOUD_ABOVE_STEPS = 32f;
        private const float RAIN_FADE_HEIGHT = 120f;
        private const float RAIN_SHAFT_EXTINCTION = 0.0011f;   // per metre inside a shaft in full rain: about 3.5 km to see through
        private const float RAIN_SHAFT_SIZE = 1800f;
        private const float WETTING_SECONDS = 45f, DRYING_SECONDS = 240f;
        // How fast rivers run on dry and on soaked land, as a share of the speed they were built with. A stream carrying ten
        // times the water runs about twice as fast.
        private const float RIVER_DRY_SPEED = 0.7f, RIVER_WET_SPEED = 1.55f;
        private const float FOG_BASE_SECONDS = 15f;   // the fog floor eases to new valleys rather than jumping
        private const float FLASH_RADIUS = 2200f, FLASH_RADIANCE = 12f, FLASH_DECAY = 0.045f;
        private const float STRIKE_MIN_DISTANCE = 600f, STRIKE_MAX_DISTANCE = 7000f;
        private static readonly Color FLASH_COLOR = new(0.8f, 0.85f, 1f);
        private static readonly float[] PULSE_TIMES = { 0f, 0.11f, 0.24f };
        private static readonly float[] PULSE_STRENGTHS = { 1f, 0.55f, 0.85f };

        private static readonly int COVERAGE_ID = Shader.PropertyToID("_CloudCoverage");
        private static readonly int TYPE_ID = Shader.PropertyToID("_CloudType");
        private static readonly int WATER_ID = Shader.PropertyToID("_CloudWaterContent");
        private static readonly int THICKNESS_ID = Shader.PropertyToID("_CloudThickness");
        private static readonly int BASE_ID = Shader.PropertyToID("_CloudBaseAltitude");
        private static readonly int VARIATION_ID = Shader.PropertyToID("_CloudCoverageVariation");
        private static readonly int WIND_DIRECTION_ID = Shader.PropertyToID("_CloudWindDirection");
        private static readonly int WIND_SPEED_ID = Shader.PropertyToID("_CloudWindSpeed");
        private static readonly int MIDDLE_GEOMETRY_ID = Shader.PropertyToID("_CloudMiddleGeometry");
        private static readonly int MIDDLE_WEATHER_ID = Shader.PropertyToID("_CloudMiddleWeather");
        private static readonly int HIGH_GEOMETRY_ID = Shader.PropertyToID("_CloudHighGeometry");
        private static readonly int HIGH_WEATHER_ID = Shader.PropertyToID("_CloudHighWeather");
        private static readonly int[] FLOAT_IDS = { COVERAGE_ID, TYPE_ID, WATER_ID, THICKNESS_ID, BASE_ID, VARIATION_ID,
            WIND_DIRECTION_ID, WIND_SPEED_ID };
        private static readonly int[] VECTOR_IDS = { MIDDLE_GEOMETRY_ID, MIDDLE_WEATHER_ID, HIGH_GEOMETRY_ID, HIGH_WEATHER_ID };

        private static readonly int WIND_ID = Shader.PropertyToID("_NAWind");
        private static readonly int WEATHER_ID = Shader.PropertyToID("_NAWeather");
        private static readonly int RIVER_FLOW_ID = Shader.PropertyToID("_NARiverFlow");
        private static readonly int FOG_ID = Shader.PropertyToID("_NAWeatherFog");
        private static readonly int FOG_LIGHT_ID = Shader.PropertyToID("_NAWeatherFogLight");
        private static readonly int SUN_LIGHT_ID = Shader.PropertyToID("_NAWeatherSunLight");
        private static readonly int SUN_DIRECTION_ID = Shader.PropertyToID("_NAWeatherSunDirection");
        private static readonly int SKY_ID = Shader.PropertyToID("_NAWeatherSky");
        private static readonly int DECK_ID = Shader.PropertyToID("_NAWeatherDeck");
        private static readonly int RAIN_SHAFTS_ID = Shader.PropertyToID("_NAWeatherRainShafts");
        private static readonly int FLASH_ID = Shader.PropertyToID("_NAWeatherFlash");
        private static readonly int FLASH_POSITION_ID = Shader.PropertyToID("_NAWeatherFlashPosition");
        private static readonly int[] DECK_DRIFT_IDS =
        {
            Shader.PropertyToID("_NACloudWind0"), Shader.PropertyToID("_NACloudWind1"), Shader.PropertyToID("_NACloudWind2")
        };

        private readonly Material _cloudMaterial;   // a Ninth Age/Cloud material, or null for no clouds
        private readonly float[] _savedFloats = new float[FLOAT_IDS.Length];
        private readonly Vector4[] _savedVectors = new Vector4[VECTOR_IDS.Length];
        private readonly Vector2[] _deckDrift = new Vector2[3];
        private readonly Vector2[] _deckVelocity = new Vector2[3];
        private readonly System.Random _random = new();

        private WeatherState _state;
        private WeatherPreset _from, _to, _blend, _current;
        private float _progress = 1f;
        private bool _started;
        private float _deckTime;
        private float _fogBase;
        private float _riverClock;   // seconds the rivers have run, counted at the speed they had
        private float _baseOffset;
        private float _nextStrike, _strikeTime = float.NegativeInfinity, _strikeStrength;
        private Vector3 _strikePosition;

        /// <summary>The weather as it stands now, part-way through a change or not, with the tuning laid over it.</summary>
        public WeatherPreset Current => _current;
        /// <summary>True while the weather is changing from one kind to another.</summary>
        public bool Changing => _progress < 1f;
        /// <summary>The wind strength now, gusts included, 0..1.</summary>
        public float Wind { get; private set; }
        /// <summary>The unit direction the wind blows towards (x east, y north).</summary>
        public Vector2 WindTowards { get; private set; }
        /// <summary>How wet the ground is, 0..1: it wets while it rains and dries slowly after.</summary>
        public float Wetness { get; private set; }
        /// <summary>How fast rivers run now, as a share of the speed they were built with. It rises and falls with <see cref="Wetness"/>.</summary>
        public float RiverSpeed => Mathf.Lerp(RIVER_DRY_SPEED, RIVER_WET_SPEED, Wetness);
        /// <summary>The lightning's brightness now, 0 between flashes.</summary>
        public float Flash { get; private set; }

        /// <summary>How much of the cloud shade lies above the camera: 1 under the clouds, 0 above them all.</summary>
        public float CloudAboveCamera { get; private set; } = 1f;

        /// <summary>The camera's height when the weather last moved on; cloud below it casts no shadow on the cloud cookie.</summary>
        public float CameraHeight { get; private set; }

        /// <summary>The rain falling where the camera is: none once it climbs out of the raining cloud.</summary>
        public float RainHere { get; private set; }
        /// <summary>Where the last lightning struck.</summary>
        public Vector3 FlashPosition => _strikePosition;
        /// <summary>The lightning's colour at full brightness, as linear light.</summary>
        public static Color FlashColor => FLASH_COLOR;

        public WeatherDriver(Material cloudMaterial)
        {
            _cloudMaterial = cloudMaterial;
            _riverClock = Time.time;   // rivers go on from where they are, so they do not jump when weather takes over
            if (_cloudMaterial == null)
                return;
            for (var i = 0; i < FLOAT_IDS.Length; i++)
                _savedFloats[i] = _cloudMaterial.GetFloat(FLOAT_IDS[i]);
            for (var i = 0; i < VECTOR_IDS.Length; i++)
                _savedVectors[i] = _cloudMaterial.GetVector(VECTOR_IDS[i]);
            // Each deck goes on from where it has drifted to so far, so the clouds do not jump when weather takes over.
            var time = Time.time;
            _deckTime = time;
            _deckVelocity[0] = DeckVelocity(_savedFloats[6], _savedFloats[7]);
            _deckVelocity[1] = DeckVelocity(_savedVectors[1].z, _savedVectors[1].w);
            _deckVelocity[2] = DeckVelocity(_savedVectors[3].z, _savedVectors[3].w);
            for (var d = 0; d < 3; d++)
                _deckDrift[d] = _deckVelocity[d] * time;
        }

        /// <summary>
        /// Moves the weather on by one frame towards a kind of weather, taking a number of seconds to change (0 = at once).
        /// The wind blows towards a compass angle (0 = north, +Z; 90 = east, +X). The fog lies on the fog floor: the lowest ground round the camera.
        /// </summary>
        public void Update(WeatherState state, float changeSeconds, float windTowardsDegrees, in WeatherTuning tuning,
            Vector3 camera, float fogFloor, float deltaTime)
        {
            var target = WeatherPreset.For(state);
            if (!_started || changeSeconds <= 0f)
            {
                _from = _to = _blend = target;
                _progress = 1f;
                _fogBase = fogFloor;
            }
            else
            {
                if (state != _state)
                {
                    _from = _blend;
                    _to = target;
                    _progress = 0f;
                }
                if (_progress < 1f)
                {
                    _progress = Mathf.Min(1f, _progress + deltaTime / changeSeconds);
                    _blend = _progress >= 1f ? _to : WeatherPreset.Lerp(_from, _to, Mathf.SmoothStep(0f, 1f, _progress));
                }
                _fogBase = Mathf.Lerp(_fogBase, fogFloor, 1f - Mathf.Exp(-deltaTime / FOG_BASE_SECONDS));
            }
            _state = state;
            _started = true;
            _current = Tune(_blend, tuning);
            _baseOffset = tuning.CloudBaseOffset;

            UpdateWind(windTowardsDegrees, tuning.Gustiness);
            Wetness = Mathf.Clamp01(Wetness + deltaTime * (_current.Rain > 0.01f ? _current.Rain / WETTING_SECONDS : -1f / DRYING_SECONDS));
            _riverClock += deltaTime * RiverSpeed;
            CameraHeight = camera.y;
            CloudAboveCamera = CloudAbove(camera.y, tuning.CloudBaseOffset);
            RainHere = RainAt(camera.y);
            var underAll = _current;
            var overLowDeck = Overhead(underAll, CloudAbove(_current.LowBase + _current.LowThickness + 1f, tuning.CloudBaseOffset));
            _current = Overhead(_current, CloudAboveCamera);
            // Surfaces below and above the low deck get the sky light of their own height, not the camera's.
            var cameraLight = Mathf.Max(_current.LightScale, 0.01f);
            Shader.SetGlobalVector(DECK_ID, new Vector4(_current.LowBase, _current.LowBase + _current.LowThickness,
                underAll.LightScale / cameraLight, overLowDeck.LightScale / cameraLight));
            Shader.SetGlobalVector(RAIN_SHAFTS_ID, new Vector4(RAIN_SHAFT_EXTINCTION * _current.Rain, _current.LowBase,
                RAIN_SHAFT_SIZE, _current.Rain > 0.01f ? 1f : 0f));
            UpdateLightning(camera);
            if (_cloudMaterial != null)
                ApplyClouds(windTowardsDegrees, tuning.CloudBaseOffset);

            Shader.SetGlobalVector(WIND_ID, new Vector4(Wind, 1f, WindTowards.x, WindTowards.y));
            Shader.SetGlobalVector(WEATHER_ID, new Vector4(_current.Rain, Wetness, Flash, Wind));
            Shader.SetGlobalVector(RIVER_FLOW_ID, new Vector4(_riverClock, RiverSpeed, 0f, 1f));
            Shader.SetGlobalVector(FOG_ID, new Vector4(_current.FogExtinction, _current.FogHeight, _fogBase, 1f));
            Shader.SetGlobalVector(SKY_ID, new Vector4(_current.SkyBrightness, _current.SkyGrey, 0f, 0f));
            var flash = FLASH_COLOR * (FLASH_RADIANCE * Flash);
            Shader.SetGlobalVector(FLASH_ID, new Vector4(flash.r, flash.g, flash.b, FLASH_RADIUS));
            Shader.SetGlobalVector(FLASH_POSITION_ID, new Vector4(_strikePosition.x, _strikePosition.y, _strikePosition.z, 0f));
        }

        /// <summary>
        /// Sets the light the fog, rain and blown particles are lit by: the sky and cloud light (radiance), how bright the
        /// clear air's own haze is under the clouds, and the sunlight that gets through the clouds.
        /// </summary>
        public static void PublishLight(Vector3 fogLight, float aerialScale, Vector3 sunLight, Vector3 towardSun)
        {
            Shader.SetGlobalVector(FOG_LIGHT_ID, new Vector4(fogLight.x, fogLight.y, fogLight.z, aerialScale));
            Shader.SetGlobalVector(SUN_LIGHT_ID, new Vector4(sunLight.x, sunLight.y, sunLight.z, 0f));
            Shader.SetGlobalVector(SUN_DIRECTION_ID, new Vector4(towardSun.x, towardSun.y, towardSun.z, 0f));
        }

        /// <summary>How much of the sun's light gets through the weather's fog to the ground.</summary>
        public float FogSunTransmission(float sunUp)
        {
            return Mathf.Exp(-_current.FogExtinction * _current.FogHeight / Mathf.Max(sunUp, 0.05f));
        }

        /// <summary>Puts the cloud material's weather values back and hands the wind and the sky back to the materials.</summary>
        public void Restore()
        {
            if (_cloudMaterial != null)
            {
                for (var i = 0; i < FLOAT_IDS.Length; i++)
                    _cloudMaterial.SetFloat(FLOAT_IDS[i], _savedFloats[i]);
                for (var i = 0; i < VECTOR_IDS.Length; i++)
                    _cloudMaterial.SetVector(VECTOR_IDS[i], _savedVectors[i]);
            }
            Shader.SetGlobalVector(WIND_ID, Vector4.zero);
            Shader.SetGlobalVector(WEATHER_ID, Vector4.zero);
            Shader.SetGlobalVector(RIVER_FLOW_ID, Vector4.zero);
            Shader.SetGlobalVector(FOG_ID, Vector4.zero);
            Shader.SetGlobalVector(FLASH_ID, Vector4.zero);
            Shader.SetGlobalVector(DECK_ID, Vector4.zero);
            Shader.SetGlobalVector(RAIN_SHAFTS_ID, Vector4.zero);
            foreach (var id in DECK_DRIFT_IDS)
                Shader.SetGlobalVector(id, Vector4.zero);
        }

        // The tuning's sliders laid over a preset. Darkness pushes the light-related values further from clear, or back to it.
        private static WeatherPreset Tune(WeatherPreset preset, in WeatherTuning tuning)
        {
            preset.Wind = Mathf.Clamp01(preset.Wind * tuning.WindScale);
            preset.CloudWindSpeed = Mathf.Min(50f, preset.CloudWindSpeed * tuning.CloudSpeedScale);
            preset.LowBase += tuning.CloudBaseOffset;
            preset.LightScale = Darken(preset.LightScale, tuning.Darkness);
            preset.SkyBrightness = Darken(preset.SkyBrightness, tuning.Darkness);
            preset.CloudLight = Darken(preset.CloudLight, tuning.Darkness);
            preset.Exposure = Darken(preset.Exposure, tuning.Darkness);
            return preset;
        }

        private static float Darken(float value, float darkness) => Mathf.Max(0.02f, 1f - (1f - value) * darkness);

        private void UpdateWind(float windTowardsDegrees, float gustScale)
        {
            var angle = windTowardsDegrees * Mathf.Deg2Rad;
            WindTowards = new Vector2(Mathf.Sin(angle), Mathf.Cos(angle));
            // Gusts: slow swells and quicker buffets, stronger the harder it blows. The direction stays put, because grass
            // and trees scroll their gusts along it and would swim if it wandered.
            var time = Time.time;
            var noise = 1.4f * (Mathf.PerlinNoise(time * 0.23f, 0.37f) - 0.5f) + 0.6f * (Mathf.PerlinNoise(time * 0.9f, 4.1f) - 0.5f);
            var gustiness = (0.15f + 0.35f * _current.Wind) * gustScale;
            Wind = Mathf.Clamp01(_current.Wind * (1f + 2f * gustiness * noise));
        }

        private void UpdateLightning(Vector3 camera)
        {
            var time = Time.time;
            if (_current.LightningPerMinute < 0.01f)
            {
                _nextStrike = time + 5f;
            }
            else if (time >= _nextStrike)
            {
                // Strikes come at random, on average the preset's number a minute.
                var angle = (float)_random.NextDouble() * Mathf.PI * 2f;
                var distance = Mathf.Lerp(STRIKE_MIN_DISTANCE, STRIKE_MAX_DISTANCE, Mathf.Sqrt((float)_random.NextDouble()));
                _strikePosition = new Vector3(camera.x + Mathf.Cos(angle) * distance,
                    _current.LowBase + 0.3f * _current.LowThickness, camera.z + Mathf.Sin(angle) * distance);
                _strikeTime = time;
                _strikeStrength = Mathf.Lerp(0.6f, 1f, (float)_random.NextDouble());
                _nextStrike = time - Mathf.Log(1f - (float)_random.NextDouble() * 0.999f) * 60f / _current.LightningPerMinute;
            }
            var flash = 0f;
            for (var i = 0; i < PULSE_TIMES.Length; i++)
            {
                var since = time - _strikeTime - PULSE_TIMES[i];
                if (since >= 0f)
                    flash += PULSE_STRENGTHS[i] * Mathf.Exp(-since / FLASH_DECAY);
            }
            Flash = flash * _strikeStrength;
        }

        // The middle deck as the weather sets it, keeping the material's noise scale.
        private Vector4 MiddleGeometry(float baseOffset)
        {
            var lowTop = _current.LowBase + _current.LowThickness;
            return new Vector4(Mathf.Max(_current.MiddleBase + baseOffset, lowTop + DECK_GAP),
                Mathf.Max(1f, _current.MiddleThickness), _savedVectors[0].z, Mathf.Clamp01(_current.MiddleType));
        }

        // How much of the weather's shade a deck casts: thin or broken decks cast little.
        private static float DeckShade(float coverage, float water, float thickness, float weight)
        {
            return Mathf.Clamp01(coverage) * (1f - Mathf.Exp(-Mathf.Clamp01(water) * Mathf.Max(0f, thickness) / SHADE_DEPTH)) * weight;
        }

        // How much of a deck lies above a height, 0..1.
        private static float DeckAbove(float deckBase, float thickness, float height)
        {
            return Mathf.Clamp01((deckBase + thickness - height) / Mathf.Max(1f, thickness));
        }

        /// <summary>
        /// How much of the weather's cloud shade lies above the camera: 1 at or under the lowest deck, 0 above every deck.
        /// Rounded so the sky and its reflections are not rebuilt every frame on a slow climb.
        /// </summary>
        private float CloudAbove(float height, float baseOffset)
        {
            var middle = MiddleGeometry(baseOffset);
            var high = _savedVectors[2];
            var highBase = Mathf.Max(high.x + baseOffset, middle.x + middle.y + DECK_GAP);
            var low = DeckShade(_current.LowCoverage, _current.LowWater, _current.LowThickness, 1f);
            var mid = DeckShade(_current.MiddleCoverage, _current.MiddleWater, middle.y, 1f);
            var top = DeckShade(_current.HighCoverage, _savedVectors[3].y, high.y, HIGH_SHADE_WEIGHT);
            var full = 1f - (1f - low) * (1f - mid) * (1f - top);
            if (full < 0.001f)
                return 1f;
            var above = 1f - (1f - low * DeckAbove(_current.LowBase, _current.LowThickness, height)) *
                (1f - mid * DeckAbove(middle.x, middle.y, height)) * (1f - top * DeckAbove(highBase, high.y, height));
            return Mathf.Round(Mathf.Clamp01(above / full) * CLOUD_ABOVE_STEPS) / CLOUD_ABOVE_STEPS;
        }

        // Above the clouds the sun shines: the light, sky and air go back towards a clear day as the shade overhead thins.
        private static WeatherPreset Overhead(WeatherPreset preset, float cloudAbove)
        {
            if (cloudAbove >= 1f)
                return preset;
            var clear = WeatherPreset.For(WeatherState.Clear);
            preset.LightScale = Mathf.Lerp(clear.LightScale, preset.LightScale, cloudAbove);
            preset.SkyBrightness = Mathf.Lerp(clear.SkyBrightness, preset.SkyBrightness, cloudAbove);
            preset.SkyGrey = Mathf.Lerp(clear.SkyGrey, preset.SkyGrey, cloudAbove);
            preset.Exposure = Mathf.Lerp(clear.Exposure, preset.Exposure, cloudAbove);
            preset.CloudLight = Mathf.Lerp(clear.CloudLight, preset.CloudLight, cloudAbove);
            preset.Haze = Mathf.Lerp(clear.Haze, preset.Haze, cloudAbove);
            preset.Rayleigh = Mathf.Lerp(clear.Rayleigh, preset.Rayleigh, cloudAbove);
            preset.SunGlow = Mathf.Lerp(clear.SunGlow, preset.SunGlow, cloudAbove);
            return preset;
        }

        // Rain falls from the low deck, so it stops once the camera climbs out of it; a storm's wet upper deck rains on.
        private float RainAt(float height)
        {
            var underLow = Mathf.Clamp01((_current.LowBase + _current.LowThickness - height) / RAIN_FADE_HEIGHT);
            var middle = MiddleGeometry(_baseOffset);
            var underMiddle = Mathf.Clamp01((middle.x + middle.y - height) / RAIN_FADE_HEIGHT) *
                Mathf.Clamp01((_current.MiddleWater - 0.4f) / 0.4f);
            return _current.Rain * Mathf.Max(underLow, underMiddle);
        }

        private void ApplyClouds(float windTowardsDegrees, float baseOffset)
        {
            // The decks' angles count from +X towards +Z; the wind's from north towards east.
            var lowAngle = Mathf.Repeat(90f - windTowardsDegrees, 360f);
            var middleAngle = Mathf.Repeat(lowAngle - MIDDLE_VEER_DEGREES, 360f);
            var highAngle = Mathf.Repeat(lowAngle - HIGH_VEER_DEGREES, 360f);
            var lowSpeed = _current.CloudWindSpeed;
            var middleSpeed = Mathf.Min(50f, lowSpeed * MIDDLE_SPEED_SCALE);
            var highSpeed = Mathf.Min(50f, lowSpeed * HIGH_SPEED_SCALE);

            _cloudMaterial.SetFloat(COVERAGE_ID, _current.LowCoverage);
            _cloudMaterial.SetFloat(TYPE_ID, _current.LowType);
            _cloudMaterial.SetFloat(WATER_ID, _current.LowWater);
            _cloudMaterial.SetFloat(THICKNESS_ID, _current.LowThickness);
            _cloudMaterial.SetFloat(BASE_ID, _current.LowBase);
            _cloudMaterial.SetFloat(VARIATION_ID, _current.CoverageVariation);
            _cloudMaterial.SetFloat(WIND_DIRECTION_ID, lowAngle);
            _cloudMaterial.SetFloat(WIND_SPEED_ID, lowSpeed);

            // A deck is only drawn above the one below it, so the higher decks rise when the low deck grows tall.
            var middleGeometry = MiddleGeometry(baseOffset);
            var highGeometry = _savedVectors[2];
            highGeometry.x = Mathf.Max(highGeometry.x + baseOffset, middleGeometry.x + middleGeometry.y + DECK_GAP);
            _cloudMaterial.SetVector(MIDDLE_GEOMETRY_ID, middleGeometry);
            _cloudMaterial.SetVector(MIDDLE_WEATHER_ID, new Vector4(_current.MiddleCoverage, _current.MiddleWater, middleAngle, middleSpeed));
            _cloudMaterial.SetVector(HIGH_GEOMETRY_ID, highGeometry);
            _cloudMaterial.SetVector(HIGH_WEATHER_ID, new Vector4(_current.HighCoverage, _savedVectors[3].y, highAngle, highSpeed));

            // Carry each deck's drift forward at the speed it had, then let it go on at the new one.
            var time = Time.time;
            for (var d = 0; d < 3; d++)
                _deckDrift[d] += _deckVelocity[d] * (time - _deckTime);
            _deckVelocity[0] = DeckVelocity(lowAngle, lowSpeed);
            _deckVelocity[1] = DeckVelocity(middleAngle, middleSpeed);
            _deckVelocity[2] = DeckVelocity(highAngle, highSpeed);
            for (var d = 0; d < 3; d++)
                Shader.SetGlobalVector(DECK_DRIFT_IDS[d], new Vector4(_deckDrift[d].x, _deckDrift[d].y, time, 1f));
            _deckTime = time;
        }

        private static Vector2 DeckVelocity(float angleDegrees, float speed)
        {
            var angle = Mathf.Clamp(angleDegrees, 0f, 360f) * Mathf.Deg2Rad;
            return new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * Mathf.Clamp(speed, 0f, 50f);
        }
    }
}
