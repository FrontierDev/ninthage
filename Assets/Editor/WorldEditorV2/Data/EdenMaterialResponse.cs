using System;

namespace Game.Editor.WorldEditorV2.Data
{
    internal static class EdenMaterialResponse
    {
        internal readonly struct Sample
        {
            internal readonly float Hydraulic, Wind, Creep, Smooth, Sharpen;
            internal Sample(float hydraulic, float wind, float creep, float smooth, float sharpen)
            {
                Hydraulic = hydraulic; Wind = wind; Creep = creep;
                Smooth = smooth; Sharpen = sharpen;
            }
        }

        private static double Unit(double value) => Math.Clamp(value, 0d, 1d);
        private static double Smooth(double a, double b, double x)
        {
            var t = Unit((x - a) / (b - a));
            return t * t * (3d - 2d * t);
        }

        internal static Sample At(GeologyField geology, AzgaarEnvironmentalFields climate,
            NativeEdenErosion.Settings settings, double x, float height, double z)
        {
            if (!geology.TrySampleAt(x, height, z, out var g))
                throw new InvalidOperationException("Saved geology does not cover movable EDEN terrain.");
            var c = climate.SampleAt(x, z);
            double hydraulicClimate = 1d, windClimate = 1d, weatherClimate = 1d, creepClimate = 1d;
            if (c.HasClimate)
            {
                if (!float.IsFinite(c.PrecipitationIndex) || !float.IsFinite(c.TemperatureC))
                    throw new InvalidOperationException("Invalid saved climate sample.");
                var wet = climate.MaxPrecipitation > 0f
                    ? Unit(c.PrecipitationIndex / (double)climate.MaxPrecipitation) : 0d;
                var liquid = .1d + .9d * Smooth(-5d, 5d, c.TemperatureC);
                var warm = .4d + .6d * Smooth(-5d, 25d, c.TemperatureC);
                hydraulicClimate = (.25d + .75d * wet) * liquid;
                windClimate = .2d + .8d * (1d - wet);
                weatherClimate = (.35d + .65d * wet) * warm;
                creepClimate = .3d + .7d * wet;
            }

            var material = g.Material;

            // Monotone gain preserves variation, zero, and upper bound.
            // Global controls remain linear multipliers, including exact zero.
            static double Enhanced(double v)
            {
                v = Math.Clamp(v, 0d, 1d);
                return v * (2d - v);
            }
            var hydraulic = Unit(settings.HydraulicStrength * Enhanced(material.Hydraulic
                * (.75d + .25d * material.Fracture) * hydraulicClimate));
            var wind = Unit(settings.WindStrength * Enhanced(material.Wind * windClimate));
            var smooth = Unit(settings.SmoothStrength * material.Weathering * weatherClimate);
            var sharpen = Unit(settings.SharpenStrength * material.Competence);
            var creep = Unit(settings.CreepStrength * Enhanced(material.Weathering
                * (1d - material.Competence) * creepClimate));
            if (!double.IsFinite(hydraulic) || !double.IsFinite(wind)
                || !double.IsFinite(smooth) || !double.IsFinite(sharpen) || !double.IsFinite(creep))
                throw new InvalidOperationException("Invalid geological erosion response.");
            return new Sample((float)hydraulic, (float)wind, (float)creep, (float)smooth, (float)sharpen);
        }
    }
}
