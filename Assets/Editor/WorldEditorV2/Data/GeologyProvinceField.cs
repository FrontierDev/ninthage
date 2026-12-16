using System;

namespace Game.Editor.WorldEditorV2.Data
{
    internal sealed class GeologyProvinceField
    {
        private readonly double[] _anchorU, _anchorV;
        private readonly double _sin, _cos, _inverseElongation;
        internal GeologyDocument Document { get; }

        internal GeologyProvinceField(GeologyDocument document)
        {
            Document = document ?? throw new ArgumentNullException(nameof(document));
            var radians = document.Applied.Azimuth * Math.PI / 180d;
            _sin = Math.Sin(radians);
            _cos = Math.Cos(radians);
            _inverseElongation = 1d / document.Applied.Elongation;
            _anchorU = new double[document.ProvinceCount];
            _anchorV = new double[document.ProvinceCount];
            for (var i = 0; i < document.ProvinceCount; i++)
            {
                var p = document.GetProvince(i);
                Transform(p.X, p.Z, out _anchorU[i], out _anchorV[i]);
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

        private void Transform(double worldX, double worldZ, out double u, out double v)
        {
            var s = Document.Applied;
            var x = worldX - Document.MinX;
            var z = worldZ - Document.MinZ;
            x += s.WarpAmplitude * Noise(z / s.WarpWavelength, 101);
            z += s.WarpAmplitude * Noise(x / s.WarpWavelength, 102);
            u = (x * _sin + z * _cos) * _inverseElongation;
            v = x * _cos - z * _sin;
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
            Transform(worldX, worldZ, out var u, out var v);
            var nearest = double.PositiveInfinity;
            for (var i = 0; i < count; i++)
            {
                var du = u - _anchorU[i];
                var dv = v - _anchorV[i];
                var distance = du * du + dv * dv;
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
