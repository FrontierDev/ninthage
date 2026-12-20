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

        internal const float MAX_REGOLITH_THICKNESS = 12f;
        internal const float COVER_TRANSITION = 2f;
        private const float MIN_TERRACE_LAYER_THICKNESS = 24f;
        private const double MIN_TERRACE_COMPETENCE_CONTRAST = .20d;

        /// <summary>Initial finite surface layer in metres and the two material response end members.</summary>
        internal readonly struct SurfaceSample
        {
            internal readonly Sample Bedrock;
            internal readonly float Thickness, Hydraulic, Wind, Smooth;

            internal SurfaceSample(Sample bedrock, float thickness, float hydraulic, float wind, float smooth)
            {
                Bedrock = bedrock;
                Thickness = thickness;
                Hydraulic = hydraulic;
                Wind = wind;
                Smooth = smooth;
            }
        }

        /// <summary>Effective regolith coverage after net elevation change in metres.</summary>
        internal static float CoverAt(float thickness, double displacement)
            => (float)Smooth(0d, COVER_TRANSITION, thickness + displacement);

        private static double Unit(double value) => Math.Clamp(value, 0d, 1d);
        private static double Smooth(double a, double b, double x)
        {
            var t = Unit((x - a) / (b - a));
            return t * t * (3d - 2d * t);
        }

        internal static double SlopeAt(TerrainMorphology morphology, int gx, int gz, int spacing)
        {
            var k = morphology.CellSize / (double)spacing;
            var x = Math.Clamp(gx / k - .5d, 0d, morphology.Width - 1d);
            var z = Math.Clamp(gz / k - .5d, 0d, morphology.Depth - 1d);
            var x0 = (int)x;
            var z0 = (int)z;
            var x1 = Math.Min(x0 + 1, morphology.Width - 1);
            var z1 = Math.Min(z0 + 1, morphology.Depth - 1);
            var fx = x - x0;
            var fz = z - z0;
            double sum = 0d, weights = 0d;

            void Add(int cx, int cz, double weight)
            {
                if (weight <= 0d) return;
                var cell = morphology.GetCell(cz * morphology.Width + cx);
                if (!cell.HasConnectedLand || !float.IsFinite(cell.SlopeDegrees)) return;
                sum += Math.Clamp((double)cell.SlopeDegrees, 0d, 90d) * weight;
                weights += weight;
            }

            Add(x0, z0, (1d - fx) * (1d - fz));
            Add(x1, z0, fx * (1d - fz));
            Add(x0, z1, (1d - fx) * fz);
            Add(x1, z1, fx * fz);
            return weights > 0d ? sum / weights : 45d;
        }

        internal static double NativeSlopeAt(float[] heights, int side, int x, int z, int spacing)
        {
            var x0 = Math.Max(0, x - 1);
            var x1 = Math.Min(side - 1, x + 1);
            var z0 = Math.Max(0, z - 1);
            var z1 = Math.Min(side - 1, z + 1);
            var dx = ((double)heights[z * side + x1] - heights[z * side + x0])
                / ((x1 - x0) * spacing);
            var dz = ((double)heights[z1 * side + x] - heights[z0 * side + x])
                / ((z1 - z0) * spacing);
            return Math.Atan(Math.Sqrt(dx * dx + dz * dz)) * 180d / Math.PI;
        }

        internal static Sample At(GeologyField geology, AzgaarEnvironmentalFields climate,
            NativeEdenErosion.Settings settings, double x, float height, double z)
            => SurfaceAt(geology, climate, settings, x, height, z, 0d).Bedrock;

        private static bool TryTerraceContactTarget(
            GeologyField geology, GeologyField.Sample sample,
            double height, out double target)
        {
            target = height;
            if (!sample.HasBedding || sample.Material.BeddingIntensity <= 0d)
                return false;

            var document = geology.Document;
            var formation = document.GetFormation(sample.FormationID);
            if (formation.LayerCount < 2) return false;

            var province = document.GetProvince(sample.ProvinceID);
            var cosDip = Math.Cos(province.Dip * Math.PI / 180d);
            var coordinate = sample.StratigraphicCoordinate;
            var period = formation.Period;
            var bestDistance = double.PositiveInfinity;
            var bestHeight = height;
            double boundary = 0d;

            for (var i = 0; i < formation.LayerCount; i++)
            {
                var upper = formation.GetLayer(i);
                var lower = formation.GetLayer(
                    (i + formation.LayerCount - 1) % formation.LayerCount);
                var competenceContrast = (double)document.GetRock(upper.RockID).Competence
                    - document.GetRock(lower.RockID).Competence;

                // Only a substantial resistant bed above weaker rock
                // can define a visible erosion bench.
                if (upper.Thickness >= MIN_TERRACE_LAYER_THICKNESS
                    && competenceContrast >= MIN_TERRACE_COMPETENCE_CONTRAST)
                {
                    var cycle = Math.Floor((coordinate - boundary) / period);
                    var below = boundary + cycle * period;
                    var above = below + period;
                    var nearestContact = coordinate - below <= above - coordinate
                        ? below : above;
                    var candidate = height + (nearestContact - coordinate) / cosDip;
                    var distance = Math.Abs(candidate - height);

                    // Equal-distance ties select the lower elevation.
                    if (distance < bestDistance
                        || distance == bestDistance && candidate < bestHeight)
                    {
                        bestDistance = distance;
                        bestHeight = candidate;
                    }
                }

                boundary += upper.Thickness;
            }

            if (double.IsPositiveInfinity(bestDistance)) return false;

            // Bedding determines how strongly the selected contact defines
            // a bench; existing terrace strength still governs actual erosion.
            target = height + (bestHeight - height) * sample.Material.BeddingIntensity;
            return true;
        }

        internal static SurfaceSample SurfaceAt(GeologyField geology, AzgaarEnvironmentalFields climate,
            NativeEdenErosion.Settings settings, double x, float height, double z, double slopeDegrees)
        {
            if (!geology.TrySampleAt(x, height, z, out var g))
                throw new InvalidOperationException("Saved geology does not cover movable EDEN terrain.");
            var c = climate.SampleAt(x, z);
            double hydraulicClimate = 1d, windClimate = 1d;
            double weatherClimate = 1d, sharpenClimate = 1d;
            if (c.HasClimate)
            {
                if (!float.IsFinite(c.PrecipitationIndex) || !float.IsFinite(c.TemperatureC))
                    throw new InvalidOperationException("Invalid saved climate sample.");

                var wet = climate.MaxPrecipitation > 0f
                    ? Unit(c.PrecipitationIndex / (double)climate.MaxPrecipitation) : 0d;
                var liquid = .1d + .9d * Smooth(-5d, 5d, c.TemperatureC);
                var warm = Smooth(-5d, 25d, c.TemperatureC);

                hydraulicClimate = (.25d + .75d * wet) * liquid;
                windClimate = .15d + .85d * (1d - wet);
                weatherClimate = .25d + .75d * wet * (1d / 3d + 2d / 3d * warm);
                sharpenClimate = .9d + .1d * warm - wet * (.1d + .4d * warm);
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
            var sharpen = Unit(settings.SharpenStrength * material.Competence * sharpenClimate);
            // Existing rock and climate controls determine terrace susceptibility.
            // Geological contacts, rather than fixed elevation bands, define
            // where an actual bench may be created.
            var cliffSusceptibility = Unit(.65d * material.Weathering
                + .25d * material.Fracture
                + .10d * (1d - material.Competence));
            var terrace = Unit(settings.TerraceStrength
                * Enhanced(cliffSusceptibility) * weatherClimate);
            var target = (double)height;
            if (settings.TerraceStrength == 0f
                || !TryTerraceContactTarget(geology, g, height, out target))
            {
                target = height;
                terrace = 0d;
            }
            if (!double.IsFinite(hydraulic) || !double.IsFinite(wind)
                || !double.IsFinite(smooth) || !double.IsFinite(sharpen)
                || !double.IsFinite(terrace) || !double.IsFinite(target))
                throw new InvalidOperationException("Invalid geological erosion response.");
            if (!double.IsFinite(slopeDegrees))
                throw new ArgumentOutOfRangeException(nameof(slopeDegrees));
            var thickness = MAX_REGOLITH_THICKNESS
                * (.35d + .65d * weatherClimate)
                * (.55d + .45d * Unit(material.Weathering))
                * (1d - Smooth(12d, 55d, slopeDegrees));
            var soilHydraulic = Unit(settings.HydraulicStrength * Enhanced(.85d * hydraulicClimate));
            var soilWind = Unit(settings.WindStrength * Enhanced(.75d * windClimate));
            var soilSmooth = Unit(settings.SmoothStrength * .85d * weatherClimate);

            if (!double.IsFinite(thickness) || !double.IsFinite(soilHydraulic)
                || !double.IsFinite(soilWind) || !double.IsFinite(soilSmooth))
                throw new InvalidOperationException("Invalid EDEN surface response.");

            var bedrock = new Sample((float)hydraulic, (float)wind, (float)terrace,
                (float)smooth, (float)sharpen, (float)target);
            return new SurfaceSample(bedrock, (float)thickness, (float)soilHydraulic,
                (float)soilWind, (float)soilSmooth);
        }
    }
}
