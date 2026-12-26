using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// The starting values of the four kinds of road, for horse-and-cart traffic. They are estimates from how such roads were built,
    /// not measurements; every one can be changed on a road afterwards.
    /// </summary>
    internal static class RoadPresets
    {
        private struct Preset
        {
            internal RoadSurface Surface;
            internal float Width, MaxGrade, PreferredGrade, MinRadius, Gauge, Disrepair;
            // How much of each kind of wear one unit of Disrepair brings: SurfaceLoss, Ruts, Potholes, EdgeErosion, Washouts,
            // Overgrowth, CamberLoss, Slumping, Braiding. A product over 1 is held at 1.
            internal float[] Weights;
        }

        private static readonly Preset[] PRESETS =
        {
            // Dirt path: trodden earth, almost no building. It is narrow, climbs steeply and wanders.
            new Preset { Surface = RoadSurface.Dirt, Width = 1.6f, MaxGrade = 0.16f, PreferredGrade = 0.08f, MinRadius = 4f, Gauge = 0f, Disrepair = 0.4f,
                Weights = new[] { 0f, 1f, 0.6f, 1.2f, 1.2f, 1.5f, 0f, 0.8f, 1.5f } },
            // Ancient road: wide, once paved in slabs. The slabs are broken and gone in places and the banks have slumped.
            new Preset { Surface = RoadSurface.Flagstone, Width = 4.8f, MaxGrade = 0.10f, PreferredGrade = 0.05f, MinRadius = 7f, Gauge = 1.4f, Disrepair = 0.85f,
                Weights = new[] { 1f, 0.6f, 0.8f, 1f, 0.8f, 1.1f, 1f, 1f, 0.5f } },
            // Rural road: earth and gravel with two wheel tracks, patched here and there.
            new Preset { Surface = RoadSurface.Gravel, Width = 3.8f, MaxGrade = 0.10f, PreferredGrade = 0.06f, MinRadius = 6f, Gauge = 1.4f, Disrepair = 0.5f,
                Weights = new[] { 0.8f, 1.4f, 1.2f, 1f, 0.8f, 0.8f, 1f, 0.6f, 0.3f } },
            // Maintained road: crowned and cobbled or well gravelled, with clean ditches. It is laid out for a gentle climb.
            new Preset { Surface = RoadSurface.Cobble, Width = 5.5f, MaxGrade = 0.07f, PreferredGrade = 0.04f, MinRadius = 8f, Gauge = 1.4f, Disrepair = 0.1f,
                Weights = new[] { 1.5f, 1f, 1.5f, 1f, 0.5f, 1f, 1f, 0.5f, 0f } }
        };

        /// <summary>Sets every build and wear value of the road to the preset of <paramref name="kind"/>. Nodes, name and seed are kept.</summary>
        internal static void Apply(Road road, RoadKind kind)
        {
            var preset = PRESETS[(int)kind];
            road.Kind = kind;
            road.Surface = preset.Surface;
            road.Width = preset.Width;
            road.MaxGrade = preset.MaxGrade;
            road.PreferredGrade = preset.PreferredGrade;
            road.MinRadius = preset.MinRadius;
            road.Gauge = preset.Gauge;
            road.Disrepair = preset.Disrepair;
            road.Wear = Wear(kind, preset.Disrepair);
        }

        /// <summary>The kind's whole set of wear values for one master value (0..1, clamped).</summary>
        internal static RoadWear Wear(RoadKind kind, float disrepair)
        {
            var w = PRESETS[(int)kind].Weights;
            var master = Mathf.Clamp01(disrepair);
            float Of(int i) => Mathf.Clamp01(w[i] * master);
            return new RoadWear
            {
                SurfaceLoss = Of(0), Ruts = Of(1), Potholes = Of(2), EdgeErosion = Of(3), Washouts = Of(4),
                Overgrowth = Of(5), CamberLoss = Of(6), Slumping = Of(7), Braiding = Of(8)
            };
        }
    }
}
