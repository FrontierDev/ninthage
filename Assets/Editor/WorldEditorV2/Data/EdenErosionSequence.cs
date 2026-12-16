using System;

namespace Game.Editor.WorldEditorV2.Data
{
    internal static class EdenErosionSequence
    {
        internal enum Kernel { Hydraulic, Wind, StrataCarving, Creep, Smooth, Sharpen }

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

        private static readonly Pass[] PASSES =
        {
            new(Kernel.StrataCarving),
            new(Kernel.Wind, resolution: 257, count: 60000, a: 1f, b: 2f),
            new(Kernel.Hydraulic, resolution: 257, count: 100000),
            new(Kernel.Hydraulic, resolution: 513, count: 200000),
            new(Kernel.Hydraulic, resolution: 1025, count: 400000),
            new(Kernel.StrataCarving),
            new(Kernel.Creep, repetitions: 4),
            new(Kernel.Smooth, width: 1),
            new(Kernel.Sharpen, a: .5f, b: .7f)
        };

        internal static ReadOnlySpan<Pass> Passes => PASSES;
        internal static Pass[] Create() => (Pass[])PASSES.Clone();

        internal static void Workload(int particlePercent, out long particles, out long dispatches)
        {
            particles = dispatches = 0L;
            foreach (var pass in Passes)
            {
                if (pass.Count > 0)
                {
                    var count = Math.Max(1L, (pass.Count * (long)particlePercent + 99L) / 100L);
                    particles += count;
                    var batches = (count + NativeEdenErosion.BATCH - 1) / NativeEdenErosion.BATCH;
                    dispatches += 1L + 2L * batches;
                }
                else dispatches += pass.Repetitions;
            }
        }
    }
}
