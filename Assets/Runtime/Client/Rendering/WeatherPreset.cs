using UnityEngine;

namespace Game.Client.Rendering
{
    /// <summary>
    /// Everything one kind of weather sets: the cloud decks, the wind, the fog, the rain and the light. The driver blends
    /// between two presets while the weather changes, so every value here must look right part-way to another.
    /// </summary>
    public struct WeatherPreset
    {
        public float LowCoverage;         // the low cloud deck, 0..1
        public float LowType;             // 0 towering cumulus .. 1 stratus
        public float LowWater;            // 0..1; more water = denser, darker cloud
        public float LowThickness;        // m
        public float LowBase;             // m above sea level
        public float MiddleCoverage;
        public float MiddleWater;
        public float HighCoverage;
        public float CoverageVariation;   // how patchy the decks are across the sky, 0 even .. 1 broken
        public float Wind;                // near-ground wind strength, 0 calm .. 1 gale (grass, trees and water read it)
        public float CloudWindSpeed;      // the low deck's speed, m/s; higher decks move faster
        public float FogExtinction;       // per metre at the fog base; visibility is about 3.9 / this
        public float FogHeight;           // m; the fog thins by e over this height above its base
        public float Haze;                // scales the clear air's haze (Mie)
        public float Rain;                // 0..1
        public float LightningPerMinute;
        public float SkyBrightness;       // the open sky's brightness, 1 = clear
        public float SkyGrey;             // how grey the open sky looks, 0..1
        public float LightScale;          // scales sunlight and sky light on the ground, for the darkest weather

        /// <summary>The preset of a kind of weather.</summary>
        public static WeatherPreset For(WeatherState state)
        {
            switch (state)
            {
                case WeatherState.ClearWindy:
                    return new WeatherPreset
                    {
                        LowCoverage = 0.28f, LowType = 0.35f, LowWater = 0.2f, LowThickness = 600f, LowBase = 1400f,
                        MiddleCoverage = 0f, MiddleWater = 0.12f, HighCoverage = 0.35f, CoverageVariation = 0.5f,
                        Wind = 0.75f, CloudWindSpeed = 18f, FogExtinction = 0f, FogHeight = 300f, Haze = 0.6f,
                        Rain = 0f, LightningPerMinute = 0f, SkyBrightness = 1f, SkyGrey = 0f, LightScale = 1f
                    };
                case WeatherState.Misty:
                    return new WeatherPreset
                    {
                        LowCoverage = 0.35f, LowType = 0.8f, LowWater = 0.35f, LowThickness = 400f, LowBase = 900f,
                        MiddleCoverage = 0.1f, MiddleWater = 0.12f, HighCoverage = 0.25f, CoverageVariation = 0.4f,
                        Wind = 0.12f, CloudWindSpeed = 3f, FogExtinction = 0.0015f, FogHeight = 120f, Haze = 2.5f,
                        Rain = 0f, LightningPerMinute = 0f, SkyBrightness = 0.85f, SkyGrey = 0.35f, LightScale = 0.95f
                    };
                case WeatherState.Foggy:
                    return new WeatherPreset
                    {
                        LowCoverage = 0.6f, LowType = 0.95f, LowWater = 0.4f, LowThickness = 500f, LowBase = 700f,
                        MiddleCoverage = 0.2f, MiddleWater = 0.15f, HighCoverage = 0.1f, CoverageVariation = 0.3f,
                        Wind = 0.05f, CloudWindSpeed = 2f, FogExtinction = 0.010f, FogHeight = 90f, Haze = 3f,
                        Rain = 0f, LightningPerMinute = 0f, SkyBrightness = 0.7f, SkyGrey = 0.7f, LightScale = 0.9f
                    };
                case WeatherState.Overcast:
                    return new WeatherPreset
                    {
                        LowCoverage = 0.85f, LowType = 0.9f, LowWater = 0.55f, LowThickness = 900f, LowBase = 900f,
                        MiddleCoverage = 0.6f, MiddleWater = 0.3f, HighCoverage = 0.3f, CoverageVariation = 0.15f,
                        Wind = 0.3f, CloudWindSpeed = 8f, FogExtinction = 0.0002f, FogHeight = 400f, Haze = 1.4f,
                        Rain = 0f, LightningPerMinute = 0f, SkyBrightness = 0.55f, SkyGrey = 0.8f, LightScale = 0.85f
                    };
                case WeatherState.OvercastWindy:
                    return new WeatherPreset
                    {
                        LowCoverage = 0.8f, LowType = 0.75f, LowWater = 0.5f, LowThickness = 1000f, LowBase = 1000f,
                        MiddleCoverage = 0.55f, MiddleWater = 0.3f, HighCoverage = 0.3f, CoverageVariation = 0.25f,
                        Wind = 0.8f, CloudWindSpeed = 20f, FogExtinction = 0.0002f, FogHeight = 400f, Haze = 1f,
                        Rain = 0f, LightningPerMinute = 0f, SkyBrightness = 0.55f, SkyGrey = 0.8f, LightScale = 0.85f
                    };
                case WeatherState.Rain:
                    return new WeatherPreset
                    {
                        LowCoverage = 0.95f, LowType = 0.85f, LowWater = 0.85f, LowThickness = 1800f, LowBase = 700f,
                        MiddleCoverage = 0.8f, MiddleWater = 0.5f, HighCoverage = 0.2f, CoverageVariation = 0.1f,
                        Wind = 0.4f, CloudWindSpeed = 10f, FogExtinction = 0.0008f, FogHeight = 500f, Haze = 1.8f,
                        Rain = 0.55f, LightningPerMinute = 0f, SkyBrightness = 0.4f, SkyGrey = 0.9f, LightScale = 0.7f
                    };
                case WeatherState.RainWindy:
                    return new WeatherPreset
                    {
                        LowCoverage = 0.92f, LowType = 0.75f, LowWater = 0.85f, LowThickness = 2000f, LowBase = 700f,
                        MiddleCoverage = 0.8f, MiddleWater = 0.5f, HighCoverage = 0.2f, CoverageVariation = 0.15f,
                        Wind = 0.85f, CloudWindSpeed = 22f, FogExtinction = 0.001f, FogHeight = 500f, Haze = 1.8f,
                        Rain = 0.75f, LightningPerMinute = 0f, SkyBrightness = 0.4f, SkyGrey = 0.9f, LightScale = 0.65f
                    };
                case WeatherState.Storm:
                    return new WeatherPreset
                    {
                        LowCoverage = 0.9f, LowType = 0.05f, LowWater = 1f, LowThickness = 7000f, LowBase = 600f,
                        MiddleCoverage = 0.7f, MiddleWater = 0.5f, HighCoverage = 0.4f, CoverageVariation = 0.25f,
                        Wind = 0.95f, CloudWindSpeed = 25f, FogExtinction = 0.0015f, FogHeight = 600f, Haze = 2f,
                        Rain = 1f, LightningPerMinute = 8f, SkyBrightness = 0.25f, SkyGrey = 0.9f, LightScale = 0.5f
                    };
                default:
                    return new WeatherPreset
                    {
                        LowCoverage = 0.18f, LowType = 0.25f, LowWater = 0.25f, LowThickness = 600f, LowBase = 1200f,
                        MiddleCoverage = 0f, MiddleWater = 0.12f, HighCoverage = 0.15f, CoverageVariation = 0.5f,
                        Wind = 0.22f, CloudWindSpeed = 6f, FogExtinction = 0f, FogHeight = 300f, Haze = 0.8f,
                        Rain = 0f, LightningPerMinute = 0f, SkyBrightness = 1f, SkyGrey = 0f, LightScale = 1f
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
                HighCoverage = Mathf.Lerp(from.HighCoverage, to.HighCoverage, t),
                CoverageVariation = Mathf.Lerp(from.CoverageVariation, to.CoverageVariation, t),
                Wind = Mathf.Lerp(from.Wind, to.Wind, t),
                CloudWindSpeed = Mathf.Lerp(from.CloudWindSpeed, to.CloudWindSpeed, t),
                FogExtinction = fog * fog,
                FogHeight = Mathf.Lerp(from.FogHeight, to.FogHeight, t),
                Haze = Mathf.Lerp(from.Haze, to.Haze, t),
                Rain = Mathf.Lerp(from.Rain, to.Rain, t),
                LightningPerMinute = Mathf.Lerp(from.LightningPerMinute, to.LightningPerMinute, t),
                SkyBrightness = Mathf.Lerp(from.SkyBrightness, to.SkyBrightness, t),
                SkyGrey = Mathf.Lerp(from.SkyGrey, to.SkyGrey, t),
                LightScale = Mathf.Lerp(from.LightScale, to.LightScale, t)
            };
        }
    }
}
