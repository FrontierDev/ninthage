using System;

namespace Game.Editor.WorldEditorV2.Data
{
    internal sealed class GeologyProvinceField
    {
        private readonly struct Metric
        {
            internal readonly double Sin, Cos, InverseElongation, AnchorU, AnchorV;
            internal Metric(GeologyDocument.Province p, double x, double z)
            {
                var a = p.StructuralAzimuth * Math.PI / 180d;
                Sin = Math.Sin(a); Cos = Math.Cos(a); InverseElongation = 1d / p.Elongation;
                AnchorU = (x * Sin + z * Cos) * InverseElongation;
                AnchorV = x * Cos - z * Sin;
            }
            internal double DistanceSquared(double x, double z)
            {
                var u = (x * Sin + z * Cos) * InverseElongation - AnchorU;
                var v = x * Cos - z * Sin - AnchorV;
                return u * u + v * v;
            }
        }
        private readonly Metric[] _metrics;
        internal GeologyDocument Document { get; }

        internal GeologyProvinceField(GeologyDocument document)
        {
            Document = document ?? throw new ArgumentNullException(nameof(document));
            _metrics = new Metric[document.ProvinceCount];
            for (var i = 0; i < _metrics.Length; i++)
            {
                var p = document.GetProvince(i);
                Transform(p.X, p.Z, out var x, out var z);
                _metrics[i] = new Metric(p, x, z);
            }
        }

        private static double Smooth(double t) => t * t * (3d - 2d * t);

        private double Noise(double value, int channel)
        {
            var i = (long)Math.Floor(value);
            var t = Smooth(value - i);
            var a = GeologyProvinceGenerator.Unit(
                GeologyProvinceGenerator.Hash(Document.Applied.Seed, i, channel)) * 2d - 1d;
            var b = GeologyProvinceGenerator.Unit(
                GeologyProvinceGenerator.Hash(Document.Applied.Seed, i + 1, channel)) * 2d - 1d;
            return a + (b - a) * t;
        }

        private void Transform(double worldX, double worldZ, out double x, out double z)
        {
            var s = Document.Applied;
            x = worldX - Document.MinX;
            z = worldZ - Document.MinZ;
            x += s.WarpAmplitude * Noise(z / s.WarpWavelength, 101);
            z += s.WarpAmplitude * Noise(x / s.WarpWavelength, 102);
            if (Document.BoundaryDetail == 0f || s.WarpAmplitude == 0f) return;
            // Secondary rotated shears add smaller-scale curvature without folding.
            const double invSqrt2 = .7071067811865475244d;
            var u = (x + z) * invSqrt2;
            var v = (z - x) * invSqrt2;
            var amplitude = s.WarpAmplitude * Document.BoundaryDetail;
            var wavelength = s.WarpWavelength * .5d;
            u += amplitude * Noise(v / wavelength, 103);
            v += amplitude * Noise(u / wavelength, 104);
            x = (u - v) * invSqrt2;
            z = (u + v) * invSqrt2;
        }

        internal bool TryGetWeights(double worldX, double worldZ, Span<double> weights,
            out int dominantID)
        {
            dominantID = -1;
            var count = Document.ProvinceCount;
            if (weights.Length < count)
                throw new ArgumentException("Insufficient province weight storage.", nameof(weights));
            if (!Document.Contains(worldX, worldZ))
            {
                weights.Slice(0, count).Clear();
                return false;
            }
            Transform(worldX, worldZ, out var x, out var z);
            var nearest = double.PositiveInfinity;
            for (var i = 0; i < count; i++)
            {
                var distance = _metrics[i].DistanceSquared(x, z);
                weights[i] = distance;
                if (distance < nearest)
                {
                    nearest = distance;
                    dominantID = i;
                }
            }
            nearest = Math.Sqrt(nearest);
            double sum = 0d;
            var transition = Document.Applied.TransitionWidth;
            for (var i = 0; i < count; i++)
            {
                var gap = Math.Sqrt(weights[i]) - nearest;
                var t = Math.Clamp(gap / transition, 0d, 1d);
                var weight = 1d - Smooth(t);
                weights[i] = weight;
                sum += weight;
            }
            for (var i = 0; i < count; i++)
                weights[i] /= sum;
            return true;
        }

        internal int DominantAt(double worldX, double worldZ)
        {
            Span<double> weights = stackalloc double[GeologyDocument.MAX_PROVINCES];
            return TryGetWeights(worldX, worldZ, weights, out var id) ? id : -1;
        }
    }
}
