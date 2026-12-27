using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace Game.Client.Rendering
{
    /// <summary>
    /// Draws the rain or snow and the wind-blown particles round the camera with Hidden/Ninth Age/Weather Particles: one
    /// procedural draw each, sized by how hard it rains and blows. Rain turns to snow, and the blown particles are chosen,
    /// from the paint region under the camera (its main ground cover and temperature).
    /// </summary>
    public sealed class WeatherParticles : IDisposable
    {
        private const string SHADER_NAME = "Hidden/Ninth Age/Weather Particles";
        private const float BIOME_CHECK_SECONDS = 0.5f;
        private const float GALE_SPEED = 14f;   // m/s near the ground at wind strength 1
        private const int MAX_RAIN = 40000, MAX_SNOW = 20000;
        // Today's temperature: the region's yearly mean plus the season's swing.
        private const float SNOW_BELOW_CELSIUS = 0.5f, BLOWN_SNOW_BELOW_CELSIUS = -2f, POLLEN_ABOVE_CELSIUS = 8f;
        private const float LEAF_FALL_FROM = 0.6f, POLLEN_SEASON_FROM = 0.3f;

        // The shader's kinds.
        private const int KIND_RAIN = 0, KIND_SNOW = 1, KIND_SAND = 2, KIND_DUST = 3, KIND_ASH = 4, KIND_LEAVES = 5, KIND_POLLEN = 6,
            KIND_SPLASH = 7;
        private const int MAX_SPLASHES = 3000;

        // TerrainTextureDocument.GroundCover, the low byte of a paint region's header.
        private const uint COVER_GRASS = 0, COVER_DIRT = 1, COVER_FOREST_FLOOR = 2, COVER_SAND = 3, COVER_GRAVEL = 4,
            COVER_SNOW = 6, COVER_ICE = 7;

        private static readonly int KIND_ID = Shader.PropertyToID("_NAParticleKind");
        private static readonly int BOX_ID = Shader.PropertyToID("_NAParticleBox");
        private static readonly int ANCHOR_ID = Shader.PropertyToID("_NAParticleAnchor");
        private static readonly int DRIFT_ID = Shader.PropertyToID("_NAParticleDrift");
        private static readonly int VELOCITY_ID = Shader.PropertyToID("_NAParticleVelocity");
        private static readonly int SIZE_ID = Shader.PropertyToID("_NAParticleSize");
        private static readonly int COLOR_ID = Shader.PropertyToID("_NAParticleColor");
        private static readonly int FLUTTER_ID = Shader.PropertyToID("_NAParticleFlutter");
        private static readonly int STENCIL_COMP_ID = Shader.PropertyToID("_NAStencilComp");
        private static readonly int GRASS_COVER_ID = Shader.PropertyToID("_NAGrassCover");
        private static readonly int GRASS_COVER_RECT_ID = Shader.PropertyToID("_NAGrassCoverRect");

        // How one kind of particle looks and moves.
        private readonly struct Look
        {
            public readonly int Kind;
            public readonly Vector4 Box;         // half width m, height m, bottom below the anchor m, thinning with height
            public readonly float WindShare;     // how much of the wind's speed it moves at
            public readonly float Rise;          // m/s up (+) or down (-)
            public readonly float Streak;        // seconds of motion each streak shows; 0 for flakes, leaves and motes
            public readonly Vector4 Size;        // min radius m, max radius m, opacity, share drawn as soft puffs
            public readonly Color Color;         // a = share of glowing embers
            public readonly Vector4 Flutter;     // wander m, wander rate, spin rate, 0
            public readonly int MaxCount;
            public readonly Vector2 WindRange;   // wind strengths over which it starts and reaches its full count
            public readonly bool Dry;            // laid by wet ground

            public Look(int kind, Vector4 box, float windShare, float rise, float streak, Vector4 size, Color color, Vector4 flutter,
                int maxCount, Vector2 windRange, bool dry)
            {
                Kind = kind; Box = box; WindShare = windShare; Rise = rise; Streak = streak; Size = size; Color = color;
                Flutter = flutter; MaxCount = maxCount; WindRange = windRange; Dry = dry;
            }
        }

        // Rain only shows within a few metres (farther drops are thinner than a pixel), so all of it is packed close: about
        // 7 drops in each cubic metre round the camera at full rain. Farther rain is the weather's fog.
        private static readonly Look RAIN = new(KIND_RAIN, new Vector4(10f, 14f, 5f, 0f), 0.7f, -9f, 0.06f,
            new Vector4(0.0012f, 0.0022f, 0.6f, 0f), Color.white, Vector4.zero, MAX_RAIN, Vector2.zero, false);
        // Rings where drops land on whatever the rain shelter map found, within 8 m.
        private static readonly Look SPLASH = new(KIND_SPLASH, new Vector4(8f, 30f, 15f, 0f), 0f, 0f, 0f,
            new Vector4(0.03f, 0.12f, 0.5f, 0f), Color.white, Vector4.zero, MAX_SPLASHES, Vector2.zero, false);
        private static readonly Look SNOWFALL = new(KIND_SNOW, new Vector4(12f, 14f, 5f, 0f), 0.5f, -1.1f, 0f,
            new Vector4(0.003f, 0.006f, 0.9f, 0f), new Color(0.95f, 0.97f, 1f, 0f), new Vector4(0.35f, 1.3f, 0f, 0f),
            MAX_SNOW, Vector2.zero, false);
        private static readonly Look SAND = new(KIND_SAND, new Vector4(16f, 3.5f, 0.3f, 2.2f), 0.85f, 0f, 0.03f,
            new Vector4(0.0012f, 0.003f, 0.55f, 0.12f), new Color(0.78f, 0.64f, 0.44f, 0f), new Vector4(0.15f, 2.5f, 0f, 0f),
            14000, new Vector2(0.35f, 0.9f), true);
        private static readonly Look DUST = new(KIND_DUST, new Vector4(20f, 7f, 0.5f, 1.2f), 0.65f, 0.2f, 0.02f,
            new Vector4(0.0015f, 0.005f, 0.35f, 0.45f), new Color(0.62f, 0.56f, 0.47f, 0f), new Vector4(0.4f, 1.2f, 0f, 0f),
            8000, new Vector2(0.4f, 0.95f), true);
        private static readonly Look ASH = new(KIND_ASH, new Vector4(18f, 16f, 4f, 0f), 0.45f, -0.6f, 0f,
            new Vector4(0.003f, 0.008f, 0.85f, 0.08f), new Color(0.22f, 0.21f, 0.2f, 0.03f), new Vector4(0.5f, 1f, 0f, 0f),
            9000, new Vector2(-0.5f, 0.5f), false);
        // Spindrift is drawn like blown sand, in white.
        private static readonly Look SPINDRIFT = new(KIND_SAND, new Vector4(16f, 2.5f, 0.2f, 2.5f), 0.9f, 0f, 0.025f,
            new Vector4(0.0012f, 0.0028f, 0.6f, 0.15f), new Color(0.95f, 0.97f, 1f, 0f), new Vector4(0.2f, 2f, 0f, 0f),
            12000, new Vector2(0.45f, 0.95f), false);
        private static readonly Look LEAVES = new(KIND_LEAVES, new Vector4(20f, 12f, 1f, 0.6f), 0.5f, -0.8f, 0f,
            new Vector4(0.025f, 0.04f, 1f, 0f), new Color(0.42f, 0.38f, 0.16f, 0f), new Vector4(0.6f, 1.4f, 4f, 0f),
            500, new Vector2(0.2f, 0.8f), false);
        private static readonly Look POLLEN = new(KIND_POLLEN, new Vector4(14f, 5f, 0.5f, 0.8f), 0.25f, 0.05f, 0f,
            new Vector4(0.0006f, 0.0012f, 0.8f, 0f), new Color(1f, 0.95f, 0.7f, 0f), new Vector4(0.6f, 0.8f, 0f, 0f),
            1500, new Vector2(0.05f, 0.4f), true);

        private readonly Material _fallingMaterial;
        private readonly Material _blownMaterial;
        private readonly Material _splashMaterial;
        private readonly RainShelter _shelter = new();
        private Vector3 _splashDrift;
        private Vector3 _fallingDrift, _blownDrift;
        private float _nextBiomeCheck;
        private uint _regionHeader;

        /// <summary>What was drawn last frame, for the controller's Weather Status readout.</summary>
        public string Status { get; private set; } = "";

        private WeatherParticles(Shader shader)
        {
            _fallingMaterial = new Material(shader) { name = "Weather Rain", hideFlags = HideFlags.DontSave };
            _blownMaterial = new Material(shader) { name = "Weather Blown", hideFlags = HideFlags.DontSave };
            _splashMaterial = new Material(shader) { name = "Weather Splashes", hideFlags = HideFlags.DontSave };
            // Splashes are drawn after the water and not where it covers the screen (stencil bit 64): the water draws its
            // own rain rings, and splashes on the bed under it would show through.
            _splashMaterial.SetFloat(STENCIL_COMP_ID, (float)CompareFunction.NotEqual);
            _splashMaterial.renderQueue = (int)RenderQueue.Transparent + 50;
            _splashMaterial.SetVector(GRASS_COVER_RECT_ID, Vector4.zero);
        }

        /// <summary>The particle drawer, or null when the shader is missing (it has to be in the build's Always Included Shaders).</summary>
        public static WeatherParticles TryCreate()
        {
            var shader = Shader.Find(SHADER_NAME);
            if (shader == null)
            {
                Debug.LogWarning($"Weather particles need the shader {SHADER_NAME}; none will be drawn.");
                return null;
            }
            return new WeatherParticles(shader);
        }

        /// <summary>
        /// Draws this frame's rain or snow and blown particles round a camera, into that camera only: the one the weather
        /// follows, which in the Editor may be the Scene view's. seasonalCelsius is added to the region's yearly mean
        /// temperature; autumn and bloom (0..1) say how far into the leaf fall and the flowering season the year is.
        /// </summary>
        public void Render(Camera camera, WeatherDriver weather, WeatherPrecipitation precipitation, WeatherParticulates choice,
            in WeatherTuning tuning, Scene scene, float groundHeight, float seasonalCelsius, float autumn, float bloom,
            float deltaTime)
        {
            var position = camera.transform.position;
            if (Time.unscaledTime >= _nextBiomeCheck)
            {
                var tile = TerrainTilePaint.At(position, scene);
                _regionHeader = tile != null ? tile.RegionHeaderAt(position) : 0u;
                // Splashes are hidden where grass grows: the tile's grass cover map.
                if (tile != null && tile.Cover != null)
                {
                    var corner = tile.transform.position;
                    _splashMaterial.SetTexture(GRASS_COVER_ID, tile.Cover);
                    _splashMaterial.SetVector(GRASS_COVER_RECT_ID, new Vector4(corner.x, corner.z, 0f, 1f));
                }
                else
                {
                    _splashMaterial.SetVector(GRASS_COVER_RECT_ID, Vector4.zero);
                }
                _nextBiomeCheck = Time.unscaledTime + BIOME_CHECK_SECONDS;
            }
            var known = _regionHeader != 0u;
            var cover = _regionHeader & 0xFFu;
            var celsius = (int)((_regionHeader >> 8) & 0xFFu) - 128 + Mathf.RoundToInt(seasonalCelsius);
            var wind = new Vector3(weather.WindTowards.x, 0f, weather.WindTowards.y) * (weather.Wind * GALE_SPEED);

            var snow = precipitation == WeatherPrecipitation.Snow ||
                (precipitation == WeatherPrecipitation.Auto && known && celsius < SNOW_BELOW_CELSIUS);
            // None once the camera has climbed out of the raining cloud.
            var rain = weather.RainHere;
            var drops = 0;
            var splashes = 0;
            if (rain > 0.001f)
            {
                // Where the rain stops round the camera: under roofs and canopies none falls, and splashes land on top.
                _shelter.Update(position);
                var falling = snow ? SNOWFALL : RAIN;
                drops = Mathf.RoundToInt(rain * tuning.RainDensity * falling.MaxCount);
                if (drops > 0)
                    Draw(_fallingMaterial, falling, camera, position.y, wind, drops, tuning.RainOpacity, tuning.RainStreak, 1f,
                        ref _fallingDrift, deltaTime);
                splashes = snow ? 0 : Mathf.RoundToInt(rain * tuning.RainDensity * MAX_SPLASHES);
                if (splashes > 0)
                    Draw(_splashMaterial, SPLASH, camera, position.y, Vector3.zero, splashes, tuning.RainOpacity, 1f, 1f,
                        ref _splashDrift, deltaTime);
            }

            var kind = choice == WeatherParticulates.Auto ? AutoParticulates(known, cover, celsius, autumn, bloom) : choice;
            var count = 0;
            if (TryGetLook(kind, out var blown))
            {
                var amount = Mathf.InverseLerp(blown.WindRange.x, blown.WindRange.y, weather.Wind);
                amount = amount * amount * (3f - 2f * amount);
                if (blown.Dry)
                    amount *= 1f - weather.Wetness;
                count = Mathf.RoundToInt(amount * tuning.ParticulateDensity * blown.MaxCount);
                if (count > 0)
                    Draw(_blownMaterial, blown, camera, groundHeight, wind, count, 1f, 1f, tuning.ParticulateSize,
                        ref _blownDrift, deltaTime);
            }

            var region = known ? $"region {celsius} °C today, cover {cover}" : "no painted tile under the camera";
            Status = $"{(snow ? "Snow" : "Rain")} {drops} of {Mathf.RoundToInt(tuning.RainDensity * (snow ? MAX_SNOW : MAX_RAIN))} " +
                $"(rain here {rain:0.00}), {splashes} splashes; blown {kind} {count}; {region}.";
        }

        public void Dispose()
        {
            UnityEngine.Object.Destroy(_fallingMaterial);
            UnityEngine.Object.Destroy(_blownMaterial);
            UnityEngine.Object.Destroy(_splashMaterial);
            _shelter.Dispose();
        }

        private static WeatherParticulates AutoParticulates(bool known, uint cover, int celsius, float autumn, float bloom)
        {
            if (!known)
                return WeatherParticulates.None;
            switch (cover)
            {
                case COVER_SAND:
                    return WeatherParticulates.Sand;
                case COVER_SNOW:
                case COVER_ICE:
                    return WeatherParticulates.Snow;
                case COVER_DIRT:
                case COVER_GRAVEL:
                    return celsius < BLOWN_SNOW_BELOW_CELSIUS ? WeatherParticulates.Snow : WeatherParticulates.Dust;
                case COVER_FOREST_FLOOR:
                    // Leaves fall in autumn; the rest of the year the woods only shed pollen while in flower.
                    return celsius < BLOWN_SNOW_BELOW_CELSIUS ? WeatherParticulates.Snow
                        : autumn > LEAF_FALL_FROM ? WeatherParticulates.Leaves
                        : bloom > POLLEN_SEASON_FROM && celsius > POLLEN_ABOVE_CELSIUS ? WeatherParticulates.Pollen
                        : WeatherParticulates.None;
                case COVER_GRASS:
                    return celsius < BLOWN_SNOW_BELOW_CELSIUS ? WeatherParticulates.Snow
                        : bloom > POLLEN_SEASON_FROM && celsius > POLLEN_ABOVE_CELSIUS ? WeatherParticulates.Pollen
                        : WeatherParticulates.None;
                default:
                    return WeatherParticulates.None;   // mud: nothing dry to blow
            }
        }

        private static bool TryGetLook(WeatherParticulates kind, out Look look)
        {
            switch (kind)
            {
                case WeatherParticulates.Sand: look = SAND; return true;
                case WeatherParticulates.Dust: look = DUST; return true;
                case WeatherParticulates.Ash: look = ASH; return true;
                case WeatherParticulates.Snow: look = SPINDRIFT; return true;
                case WeatherParticulates.Leaves: look = LEAVES; return true;
                case WeatherParticulates.Pollen: look = POLLEN; return true;
                default: look = default; return false;
            }
        }

        private static void Draw(Material material, in Look look, Camera camera, float anchorHeight, Vector3 wind, int count,
            float opacityScale, float streakScale, float sizeScale, ref Vector3 drift, float deltaTime)
        {
            var velocity = wind * look.WindShare + new Vector3(0f, look.Rise, 0f);
            // The drift wraps at the box's size, so it never grows large enough to lose precision.
            var size = new Vector3(2f * look.Box.x, look.Box.y, 2f * look.Box.x);
            drift += velocity * deltaTime;
            drift = new Vector3(Mathf.Repeat(drift.x, size.x), Mathf.Repeat(drift.y, size.y), Mathf.Repeat(drift.z, size.z));

            var position = camera.transform.position;
            material.SetFloat(KIND_ID, look.Kind);
            material.SetVector(BOX_ID, look.Box);
            material.SetVector(ANCHOR_ID, new Vector4(position.x, anchorHeight, position.z, 0f));
            material.SetVector(DRIFT_ID, drift);
            material.SetVector(VELOCITY_ID, new Vector4(velocity.x, velocity.y, velocity.z, look.Streak * streakScale));
            material.SetVector(SIZE_ID, new Vector4(look.Size.x * sizeScale, look.Size.y * sizeScale,
                Mathf.Min(1f, look.Size.z * opacityScale), look.Size.w));
            material.SetColor(COLOR_ID, look.Color);
            material.SetVector(FLUTTER_ID, look.Flutter);
            var parameters = new RenderParams(material)
            {
                camera = camera,
                worldBounds = new Bounds(new Vector3(position.x, anchorHeight, position.z), size * 2f),
                shadowCastingMode = ShadowCastingMode.Off,
                receiveShadows = false
            };
            Graphics.RenderPrimitives(parameters, MeshTopology.Triangles, count * 6);
        }
    }
}
