using System;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    internal static class EdenErosionProfile
    {
        internal enum Kind { MountainPeak, MountainSlope, BasinSlope }
        internal enum Kernel { Hydraulic, Wind, Terrace, Smooth, Sharpen }

        internal static Vector3 Weights(double height, double slope, WorldEdenErosion.Settings settings)
        {
            static double S(double a, double b, double x)
            {
                var t = Math.Clamp((x - a) / (b - a), 0d, 1d);
                return t * t * (3d - 2d * t);
            }
            var peak = S(settings.PeakHeight - 100d, settings.PeakHeight + 100d, height)
                * S(settings.PeakSlope - 5d, settings.PeakSlope + 5d, slope);
            var mountain = (1d - peak) * Math.Max(
                S(settings.MountainHeight - 100d, settings.MountainHeight + 100d, height),
                S(settings.MountainSlope - 5d, settings.MountainSlope + 5d, slope));
            return new Vector3((float)peak, (float)mountain, (float)Math.Max(0d, 1d - peak - mountain));
        }

        internal readonly struct Pass
        {
            internal readonly Kernel Operation;
            internal readonly int Resolution, Count, Width, Repetitions;
            internal readonly float A, B;

            internal Pass(Kernel operation, int resolution = 0, int count = 0,
                int width = 0, int repetitions = 1, float a = 0f, float b = 0f)
            {
                Operation = operation; Resolution = resolution; Count = count;
                Width = width; Repetitions = repetitions; A = a; B = b;
            }
        }

        internal static Pass[] Create(Kind kind)
        {
            var peak = kind == Kind.MountainPeak;
            if (!Enum.IsDefined(typeof(Kind), kind)) throw new ArgumentOutOfRangeException(nameof(kind));
            var terrace = new Pass(Kernel.Terrace, a: peak ? 50f : 15f,
                b: peak ? 20f : kind == Kind.MountainSlope ? 5f : 2f);
            var h0 = new Pass(Kernel.Hydraulic, resolution: 257, count: 100000);
            var h1 = new Pass(Kernel.Hydraulic, resolution: 513, count: 200000);
            var h2 = new Pass(Kernel.Hydraulic, resolution: 1025, count: 400000);
            var sharpen = new Pass(Kernel.Sharpen, repetitions: 10, a: 5f, b: .7f);
            return peak
                ? new[] { terrace, new Pass(Kernel.Smooth, width: 1),
                    new Pass(Kernel.Wind, resolution: 257, count: 60000, a: 1f, b: 2f),
                    new Pass(Kernel.Smooth, width: 4), new Pass(Kernel.Smooth, width: 2),
                    h0, h1, h2, new Pass(Kernel.Smooth, width: 5),
                    new Pass(Kernel.Smooth, width: 5), h0, h1, h2, sharpen,
                    new Pass(Kernel.Smooth, width: 2) }
                : new[] { terrace, new Pass(Kernel.Smooth, width: 1), h0, h1, h2,
                    sharpen, new Pass(Kernel.Smooth, width: kind == Kind.MountainSlope ? 8 : 4) };
        }
    }
}
