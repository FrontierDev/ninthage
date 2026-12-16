using System;

namespace Game.Editor.WorldEditorV2.Data
{
    internal static class EdenMaterialResponse
    {
        internal readonly struct Sample
        {
            internal readonly float Hydraulic, Wind, Terrace, Smooth, Sharpen, TerraceTarget;
            internal Sample(float hydraulic, float wind, float terrace, float smooth,
                float sharpen, float terraceTarget)
            {
                Hydraulic = hydraulic; Wind = wind; Terrace = terrace;
                Smooth = smooth; Sharpen = sharpen; TerraceTarget = terraceTarget;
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
            double hydraulicClimate = 1d, windClimate = 1d, weatherClimate = 1d;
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
            }

            var material = g.Material;
            var hydraulic = Unit(settings.HydraulicStrength * material.Hydraulic
                * (.75d + .25d * material.Fracture) * hydraulicClimate);
            var wind = Unit(settings.WindStrength * material.Wind * windClimate);
            var smooth = Unit(settings.SmoothStrength * material.Weathering * weatherClimate);
            var sharpen = Unit(settings.SharpenStrength * material.Competence);
            double terrace = 0d;
            double target = height;
            if (g.HasBedding)
            {
                // GeologyField's s has vertical derivative cos(original province dip).
                // Local folded dip and effective thickness are NOT the derivative of
                // s with respect to Y. Use stored province dip and nominal coordinate.
                var p = geology.Document.GetProvince(g.ProvinceID);
                var cosDip = Math.Cos(p.Dip * Math.PI / 180d);
                var offset = g.LayerCoordinate <= .5d * g.NominalThickness
                    ? -g.LayerCoordinate : g.NominalThickness - g.LayerCoordinate;
                target = height + offset / cosDip;
                terrace = Unit(settings.TerraceStrength * material.BeddingIntensity
                    * (.5d + .5d * material.Competence));
            }
            if (!double.IsFinite(hydraulic) || !double.IsFinite(wind)
                || !double.IsFinite(smooth) || !double.IsFinite(sharpen)
                || !double.IsFinite(terrace) || !double.IsFinite(target))
                throw new InvalidOperationException("Invalid geological erosion response.");
            return new Sample((float)hydraulic, (float)wind, (float)terrace,
                (float)smooth, (float)sharpen, (float)target);
        }
    }
}
