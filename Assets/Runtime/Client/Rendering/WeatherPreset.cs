using UnityEngine;

namespace Game.Client.Rendering
{
    /// <summary>
    /// Everything one kind of weather sets: the cloud decks, the wind, the fog, the air, the rain and the light. The driver
    /// blends between two presets while the weather changes, so every value here must look right part-way to another.
    /// </summary>
    public struct WeatherPreset
    {
        public float LowCoverage;         // the low cloud deck, 0..1
        public float LowType;             // 0 towering cumulus .. 1 stratus
        public float LowWater;            // 0..1; more water = denser, darker cloud
        public float LowThickness;        // m
        public float LowBase;             // m above sea level; the land rises to about 970 m, and its tops stand above the low deck
        public float MiddleCoverage;
        public float MiddleWater;
        public float MiddleBase;          // m; raised above the low deck when that is taller
        public float MiddleThickness;     // m
        public float MiddleType;          // 0 towering cumulus .. 1 stratus
        public float HighCoverage;
        public float CoverageVariation;   // how patchy the decks are across the sky, 0 even .. 1 broken
        public float Wind;                // near-ground wind strength, 0 calm .. 1 gale (grass, trees and water read it)
        public float CloudWindSpeed;      // the low deck's speed, m/s; higher decks move faster
        public float FogExtinction;       // per metre at the fog base; visibility is about 3.9 / this
        public float FogHeight;           // m; the fog thins by e over this height above its base
        public float Haze;                // scales the air's haze (Mie): distance fades and the sun gets a halo
        public float Rayleigh;            // scales the air's blue (Rayleigh): above 1 a deeper blue sky, below 1 paler
        public float SunGlow;             // added to the haze's forward scattering (Mie g): a tighter, brighter glow round the sun
        public float Exposure;            // scales the brightness of the sky and of the air's own light
        public float Rain;                // 0..1
        public float LightningPerMinute;
        public float SkyBrightness;       // the open sky's brightness, 1 = clear
        public float SkyGrey;             // how grey the open sky looks, 0..1
        public float LightScale;          // scales sunlight and sky light on the ground
        public float CloudLight;          // scales the sun and sky light the clouds themselves are lit by

        /// <summary>The preset of a kind of weather.</summary>
        public static WeatherPreset For(WeatherState state)
        {
            switch (state)
            {
                case WeatherState.ClearWindy:
                    return new WeatherPreset
                    {
                        LowCoverage = 0.28f, LowType = 0.35f, LowWater = 0.2f, LowThickness = 250f, LowBase = 650f,
                        MiddleCoverage = 0f, MiddleWater = 0.12f, MiddleBase = 2600f, MiddleThickness = 300f,
                        MiddleType = 0.7f, HighCoverage = 0.35f, CoverageVariation = 0.5f, Wind = 0.75f,
                        CloudWindSpeed = 18f, FogExtinction = 0f, FogHeight = 300f, Haze = 0.5f, Rayleigh = 1.15f,
                        SunGlow = -0.04f, Exposure = 1.05f, Rain = 0f, LightningPerMinute = 0f, SkyBrightness = 1.05f,
                        SkyGrey = 0f, LightScale = 1f, CloudLight = 1f
                    };
                case WeatherState.Misty:
                    return new WeatherPreset
                    {
                        LowCoverage = 0.4f, LowType = 0.85f, LowWater = 0.35f, LowThickness = 300f, LowBase = 550f,
                        MiddleCoverage = 0.1f, MiddleWater = 0.12f, MiddleBase = 2200f, MiddleThickness = 300f,
                        MiddleType = 0.8f, HighCoverage = 0.25f, CoverageVariation = 0.4f, Wind = 0.12f,
                        CloudWindSpeed = 3f, FogExtinction = 0.0015f, FogHeight = 120f, Haze = 3.5f, Rayleigh = 0.8f,
                        SunGlow = 0.09f, Exposure = 0.9f, Rain = 0f, LightningPerMinute = 0f, SkyBrightness = 0.8f,
                        SkyGrey = 0.4f, LightScale = 0.9f, CloudLight = 0.95f
                    };
                case WeatherState.Foggy:
                    return new WeatherPreset
                    {
                        LowCoverage = 0.65f, LowType = 0.95f, LowWater = 0.4f, LowThickness = 350f, LowBase = 550f,
                        MiddleCoverage = 0.2f, MiddleWater = 0.15f, MiddleBase = 2000f, MiddleThickness = 300f,
                        MiddleType = 0.9f, HighCoverage = 0.1f, CoverageVariation = 0.3f, Wind = 0.05f,
                        CloudWindSpeed = 2f, FogExtinction = 0.01f, FogHeight = 90f, Haze = 4f, Rayleigh = 0.6f,
                        SunGlow = 0.12f, Exposure = 0.75f, Rain = 0f, LightningPerMinute = 0f, SkyBrightness = 0.6f,
                        SkyGrey = 0.75f, LightScale = 0.75f, CloudLight = 0.85f
                    };
                case WeatherState.Overcast:
                    return new WeatherPreset
                    {
                        LowCoverage = 0.9f, LowType = 0.9f, LowWater = 0.85f, LowThickness = 325f, LowBase = 575f,
                        MiddleCoverage = 0.8f, MiddleWater = 0.6f, MiddleBase = 1800f, MiddleThickness = 1200f,
                        MiddleType = 0.9f, HighCoverage = 0.3f, CoverageVariation = 0.15f, Wind = 0.3f,
                        CloudWindSpeed = 8f, FogExtinction = 0.0003f, FogHeight = 400f, Haze = 1.8f, Rayleigh = 0.8f,
                        SunGlow = -0.06f, Exposure = 0.6f, Rain = 0f, LightningPerMinute = 0f, SkyBrightness = 0.45f,
                        SkyGrey = 0.8f, LightScale = 0.65f, CloudLight = 0.7f
                    };
                case WeatherState.OvercastWindy:
                    return new WeatherPreset
                    {
                        LowCoverage = 0.85f, LowType = 0.75f, LowWater = 0.8f, LowThickness = 325f, LowBase = 575f,
                        MiddleCoverage = 0.75f, MiddleWater = 0.6f, MiddleBase = 1800f, MiddleThickness = 1200f,
                        MiddleType = 0.8f, HighCoverage = 0.3f, CoverageVariation = 0.25f, Wind = 0.8f,
                        CloudWindSpeed = 20f, FogExtinction = 0.0003f, FogHeight = 400f, Haze = 1.3f, Rayleigh = 0.9f,
                        SunGlow = -0.06f, Exposure = 0.65f, Rain = 0f, LightningPerMinute = 0f, SkyBrightness = 0.45f,
                        SkyGrey = 0.8f, LightScale = 0.65f, CloudLight = 0.7f
                    };
                case WeatherState.Rain:
                    return new WeatherPreset
                    {
                        LowCoverage = 0.95f, LowType = 0.85f, LowWater = 1f, LowThickness = 350f, LowBase = 550f,
                        MiddleCoverage = 0.9f, MiddleWater = 0.75f, MiddleBase = 1800f, MiddleThickness = 1800f,
                        MiddleType = 0.85f, HighCoverage = 0.2f, CoverageVariation = 0.1f, Wind = 0.4f,
                        CloudWindSpeed = 10f, FogExtinction = 0.0012f, FogHeight = 500f, Haze = 2.5f, Rayleigh = 0.7f,
                        SunGlow = -0.01f, Exposure = 0.45f, Rain = 0.55f, LightningPerMinute = 0f, SkyBrightness = 0.3f,
                        SkyGrey = 0.9f, LightScale = 0.45f, CloudLight = 0.5f
                    };
                case WeatherState.RainWindy:
                    return new WeatherPreset
                    {
                        LowCoverage = 0.92f, LowType = 0.75f, LowWater = 1f, LowThickness = 350f, LowBase = 550f,
                        MiddleCoverage = 0.85f, MiddleWater = 0.75f, MiddleBase = 1800f, MiddleThickness = 1800f,
                        MiddleType = 0.75f, HighCoverage = 0.2f, CoverageVariation = 0.15f, Wind = 0.85f,
                        CloudWindSpeed = 22f, FogExtinction = 0.0015f, FogHeight = 500f, Haze = 2.5f, Rayleigh = 0.7f,
                        SunGlow = -0.01f, Exposure = 0.4f, Rain = 0.75f, LightningPerMinute = 0f, SkyBrightness = 0.28f,
                        SkyGrey = 0.9f, LightScale = 0.4f, CloudLight = 0.45f
                    };
                case WeatherState.Storm:
                    return new WeatherPreset
                    {
                        LowCoverage = 0.95f, LowType = 0.5f, LowWater = 1f, LowThickness = 350f, LowBase = 550f,
                        MiddleCoverage = 0.85f, MiddleWater = 0.9f, MiddleBase = 1300f, MiddleThickness = 5500f,
                        MiddleType = 0.1f, HighCoverage = 0.4f, CoverageVariation = 0.25f, Wind = 0.95f,
                        CloudWindSpeed = 25f, FogExtinction = 0.002f, FogHeight = 600f, Haze = 3.5f, Rayleigh = 0.6f,
                        SunGlow = 0.04f, Exposure = 0.25f, Rain = 1f, LightningPerMinute = 8f, SkyBrightness = 0.1f,
                        SkyGrey = 0.85f, LightScale = 0.18f, CloudLight = 0.3f
                    };
                default:
                    return new WeatherPreset
                    {
                        LowCoverage = 0.18f, LowType = 0.25f, LowWater = 0.25f, LowThickness = 300f, LowBase = 600f,
                        MiddleCoverage = 0f, MiddleWater = 0.12f, MiddleBase = 2500f, MiddleThickness = 300f,
                        MiddleType = 0.7f, HighCoverage = 0.15f, CoverageVariation = 0.5f, Wind = 0.22f,
                        CloudWindSpeed = 6f, FogExtinction = 0f, FogHeight = 300f, Haze = 0.8f, Rayleigh = 1f,
                        SunGlow = 0f, Exposure = 1f, Rain = 0f, LightningPerMinute = 0f, SkyBrightness = 1f, SkyGrey = 0f,
                        LightScale = 1f, CloudLight = 1f
                    };
            }
        }

        /// <summary>A preset part-way from one to another (t = 0 is from, 1 is to).</summary>
        public static WeatherPreset Lerp(in WeatherPreset from, in WeatherPreset to, float t)
        {
            // Fog blends through the square root of its extinction: a straight blend would leave clear weather
            // almost clear until the very end of a change to fog.
            var fog = Mathf.Lerp(Mathf.Sqrt(from.FogExtinction), Mathf.Sqrt(to.FogExtinction), t);
            return new WeatherPreset
            {
                LowCoverage = Mathf.Lerp(from.LowCoverage, to.LowCoverage, t),
                LowType = Mathf.Lerp(from.LowType, to.LowType, t),
                LowWater = Mathf.Lerp(from.LowWater, to.LowWater, t),
                LowThickness = Mathf.Lerp(from.LowThickness, to.LowThickness, t),
                LowBase = Mathf.Lerp(from.LowBase, to.LowBase, t),
                MiddleCoverage = Mathf.Lerp(from.MiddleCoverage, to.MiddleCoverage, t),
                MiddleWater = Mathf.Lerp(from.MiddleWater, to.MiddleWater, t),
                MiddleBase = Mathf.Lerp(from.MiddleBase, to.MiddleBase, t),
                MiddleThickness = Mathf.Lerp(from.MiddleThickness, to.MiddleThickness, t),
                MiddleType = Mathf.Lerp(from.MiddleType, to.MiddleType, t),
                HighCoverage = Mathf.Lerp(from.HighCoverage, to.HighCoverage, t),
                CoverageVariation = Mathf.Lerp(from.CoverageVariation, to.CoverageVariation, t),
                Wind = Mathf.Lerp(from.Wind, to.Wind, t),
                CloudWindSpeed = Mathf.Lerp(from.CloudWindSpeed, to.CloudWindSpeed, t),
                FogExtinction = fog * fog,
                FogHeight = Mathf.Lerp(from.FogHeight, to.FogHeight, t),
                Haze = Mathf.Lerp(from.Haze, to.Haze, t),
                Rayleigh = Mathf.Lerp(from.Rayleigh, to.Rayleigh, t),
                SunGlow = Mathf.Lerp(from.SunGlow, to.SunGlow, t),
                Exposure = Mathf.Lerp(from.Exposure, to.Exposure, t),
                Rain = Mathf.Lerp(from.Rain, to.Rain, t),
                LightningPerMinute = Mathf.Lerp(from.LightningPerMinute, to.LightningPerMinute, t),
                SkyBrightness = Mathf.Lerp(from.SkyBrightness, to.SkyBrightness, t),
                SkyGrey = Mathf.Lerp(from.SkyGrey, to.SkyGrey, t),
                LightScale = Mathf.Lerp(from.LightScale, to.LightScale, t),
                CloudLight = Mathf.Lerp(from.CloudLight, to.CloudLight, t)
            };
        }
    }
}
