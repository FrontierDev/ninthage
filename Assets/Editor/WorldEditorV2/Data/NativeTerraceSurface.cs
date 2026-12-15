using System;

namespace Game.Editor.WorldEditorV2.Data
{
    internal sealed class NativeTerraceSurface
    {
        internal ValleyTerraceProposal Input { get; }
        internal ResampledHeightfields Grid => Input.Input.Input.Morphology.Input.Grid;
        private TerrainMorphology Morphology => Input.Input.Input.Morphology;

        internal NativeTerraceSurface(ValleyTerraceProposal input)
        {
            Input = input ?? throw new ArgumentNullException(nameof(input));
        }

        private readonly struct Control
        {
            internal readonly double Cut, Datum;
            internal Control(double cut, double datum) { Cut = cut; Datum = datum; }
        }

        private Control ControlAt(int hx, int hz)
        {
            var m = Morphology;
            var x0 = Math.Max(0, (hx - 1) / 2); var x1 = Math.Min(m.Width - 1, hx / 2);
            var z0 = Math.Max(0, (hz - 1) / 2); var z1 = Math.Min(m.Depth - 1, hz / 2);
            var cut = double.PositiveInfinity; var datum = double.NegativeInfinity;
            for (var z = z0; z <= z1; z++)
                for (var x = x0; x <= x1; x++)
                {
                    var i = z * m.Width + x;
                    cut = Math.Min(cut, Input.CutAt(i));
                    datum = Math.Max(datum, Input.DatumAt(i));
                }
            return new Control(cut, datum);
        }

        private static double Lerp(double a, double b, double t) => a + (b - a) * t;
        private static double Bilinear(double a, double b, double c, double d, double tx, double tz)
            => Lerp(Lerp(a, b, tx), Lerp(c, d, tx), tz);

        internal void ReadRegion(int x, int z, int width, int depth, float[] original, float[] proposed, byte[] types)
        {
            if (proposed == null || proposed.Length != (long)width * depth || ReferenceEquals(original, proposed))
                throw new ArgumentException("Distinct proposed buffer must match region.", nameof(proposed));
            Grid.ReadRegion(x, z, width, depth, original, types);
            var m = Morphology; var half = TerrainMorphology.CELL_SIZE / (2 * Grid.Spacing);
            var hx0 = Math.Min(2 * m.Width - 1, x / half); var hz0 = Math.Min(2 * m.Depth - 1, z / half);
            var hx1 = Math.Min(2 * m.Width - 1, (x + width - 1) / half) + 1;
            var hz1 = Math.Min(2 * m.Depth - 1, (z + depth - 1) / half) + 1;
            var cw = hx1 - hx0 + 1; var cd = hz1 - hz0 + 1;
            var controls = new Control[checked(cw * cd)];
            for (var j = 0; j < cd; j++)
                for (var i = 0; i < cw; i++) controls[j * cw + i] = ControlAt(hx0 + i, hz0 + j);
            for (var j = 0; j < depth; j++)
                for (var i = 0; i < width; i++)
                {
                    var p = j * width + i; var h = original[p]; proposed[p] = h;
                    if (types[p] != CoastlineConditionedFields.LAND) continue;
                    var gx = x + i; var gz = z + j;
                    var hx = Math.Min(2 * m.Width - 1, gx / half); var hz = Math.Min(2 * m.Depth - 1, gz / half);
                    var tx = (gx - hx * half) / (double)half; var tz = (gz - hz * half) / (double)half;
                    var a = (hz - hz0) * cw + hx - hx0; var b = a + 1; var c = a + cw; var d = c + 1;
                    var cut = Bilinear(controls[a].Cut, controls[b].Cut, controls[c].Cut, controls[d].Cut, tx, tz);
                    if (cut <= 0d) continue;
                    var datum = Bilinear(controls[a].Datum, controls[b].Datum, controls[c].Datum, controls[d].Datum, tx, tz);
                    var lowering = Math.Min(cut, Math.Max(0d, h - datum));
                    proposed[p] = (float)(h - lowering);
                }
        }
    }
}
