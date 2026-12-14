using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    internal sealed class TerrainMorphology
    {
        internal const int CELL_SIZE = 32, MAX_CELLS = 12000000, MAX_REGIONS = 500000;
        private static readonly int[] RADII = { 4, 16, 64, 256 };
        internal enum Landform : byte { Water, MixedCoast, ValleyLowland, Plain, ElevatedBench, ValleySide, RollingSlope, SteepSlope, RidgeOrSummit, Uncertain, CoastalLowland }
        internal readonly struct Settings : IEquatable<Settings>
        {
            internal readonly double GentleDegrees, SteepDegrees, PositionStrength, MinimumRelief;
            internal Settings(double gentleDegrees, double steepDegrees, double positionStrength, double minimumRelief)
            { GentleDegrees = gentleDegrees; SteepDegrees = steepDegrees; PositionStrength = positionStrength; MinimumRelief = minimumRelief; }
            public bool Equals(Settings other) => GentleDegrees.Equals(other.GentleDegrees) && SteepDegrees.Equals(other.SteepDegrees)
                && PositionStrength.Equals(other.PositionStrength) && MinimumRelief.Equals(other.MinimumRelief);
            public override bool Equals(object obj) => obj is Settings other && Equals(other);
            public override int GetHashCode() => HashCode.Combine(GentleDegrees, SteepDegrees, PositionStrength, MinimumRelief);
        }
        internal readonly struct Cell
        {
            internal readonly Landform Kind;
            internal readonly float Height, MeanHeight, NativeRelief, SlopeDegrees;
            internal readonly int RegionID;
            internal readonly bool HasOcean;
            internal Cell(Landform kind, float height, float mean, float relief, float slope, int region, bool ocean)
            { Kind = kind; Height = height; MeanHeight = mean; NativeRelief = relief; SlopeDegrees = slope; RegionID = region; HasOcean = ocean; }
        }
        internal readonly struct ScaleSample
        {
            internal readonly float RelativeHeight, StandardDeviation, Position, Support;
            internal bool Valid => Support >= 0.25f;
            internal ScaleSample(float relative, float deviation, float position, float support)
            { RelativeHeight = relative; StandardDeviation = deviation; Position = position; Support = support; }
        }
        internal readonly struct Region
        {
            internal readonly int ID, Cells, MinX, MinZ, MaxX, MaxZ;
            internal readonly Landform Kind;
            internal readonly float MinHeight, MaxHeight;
            internal Region(int id, Landform kind, int cells, int minX, int minZ, int maxX, int maxZ, float min, float max)
            { ID = id; Kind = kind; Cells = cells; MinX = minX; MinZ = minZ; MaxX = maxX; MaxZ = maxZ; MinHeight = min; MaxHeight = max; }
        }
        private readonly byte[] _classes, _ocean;
        private readonly float[] _height, _mean, _relief, _slope;
        private readonly float[][] _relative, _deviation, _position, _support;
        private readonly int[] _labels, _counts, _largest;
        private Region[] _regions;
        internal LocalConditionedFields Input { get; }
        internal Settings Applied { get; }
        internal int Width { get; }
        internal int Depth { get; }
        internal int RegionCount => _regions.Length;
        internal double Seconds { get; private set; }
        internal long ResultBytes => 86L * _classes.Length + 40L * _regions.Length;
        private TerrainMorphology(LocalConditionedFields input, Settings settings, int width, int depth)
        {
            Input = input; Applied = settings; Width = width; Depth = depth;
            var n = checked(width * depth); _classes = new byte[n]; _ocean = new byte[n];
            _height = new float[n]; _mean = new float[n]; _relief = new float[n]; _slope = new float[n]; _labels = new int[n];
            _relative = new float[4][]; _deviation = new float[4][]; _position = new float[4][]; _support = new float[4][];
            for (var s = 0; s < 4; s++) { _relative[s] = new float[n]; _deviation[s] = new float[n]; _position[s] = new float[n]; _support[s] = new float[n]; }
        }
        private TerrainMorphology(LocalConditionedFields input, Settings settings, int width, int depth, byte[] classes, byte[] ocean,
            float[] height, float[] mean, float[] relief, float[] slope, float[][] relative, float[][] deviation, float[][] position,
            float[][] support, int[] labels, Region[] regions, int[] counts, int[] largest, double seconds)
        { Input = input; Applied = settings; Width = width; Depth = depth; _classes = classes; _ocean = ocean; _height = height; _mean = mean;
            _relief = relief; _slope = slope; _relative = relative; _deviation = deviation; _position = position; _support = support;
            _labels = labels; _regions = regions; _counts = counts; _largest = largest; Seconds = seconds; }
        internal int Count(Landform kind) => _counts[(int)kind];
        internal int Largest(Landform kind) => _largest[(int)kind];
        internal double AreaKm2(int cells) => cells * (CELL_SIZE * (double)CELL_SIZE / 1000000d);
        internal Cell GetCell(int index)
        {
            if ((uint)index >= (uint)_classes.Length) throw new ArgumentOutOfRangeException(nameof(index));
            return new Cell((Landform)_classes[index], _height[index], _mean[index], _relief[index], _slope[index], _labels[index], _ocean[index] != 0);
        }
        internal ScaleSample GetScale(int index, int scale)
        {
            if ((uint)index >= (uint)_classes.Length) throw new ArgumentOutOfRangeException(nameof(index));
            if ((uint)scale >= 4) throw new ArgumentOutOfRangeException(nameof(scale));
            return new ScaleSample(_relative[scale][index], _deviation[scale][index], _position[scale][index], _support[scale][index]);
        }
        internal Region GetRegion(int id)
        {
            if (id < 1 || id > _regions.Length) throw new ArgumentOutOfRangeException(nameof(id));
            return _regions[id - 1];
        }
        internal int CellAt(double x, double z)
        {
            var g = Input.Grid; x -= g.MinX; z -= g.MinZ;
            if (!double.IsFinite(x) || !double.IsFinite(z) || x < 0 || z < 0 || x > Width * (double)CELL_SIZE || z > Depth * (double)CELL_SIZE) return -1;
            return Math.Min(Depth - 1, (int)(z / CELL_SIZE)) * Width + Math.Min(Width - 1, (int)(x / CELL_SIZE));
        }
        internal static long EstimatedWorkingBytes(ResampledHeightfields grid)
        {
            var k = CELL_SIZE / grid.Spacing; var n = (long)((grid.Width - 1) / k) * ((grid.Depth - 1) / k);
            return checked(160L * n + 64L * MAX_REGIONS + 24L * grid.PreviewWidth * grid.PreviewDepth + 128L * 1024L * 1024L);
        }
        internal static string AdmissionError(ResampledHeightfields grid)
        {
            if (grid == null || grid.Width < 2 || grid.Depth < 2 || grid.Spacing <= 0 || CELL_SIZE % grid.Spacing != 0) return "A valid 32 m compatible conditioned grid is required.";
            var k = CELL_SIZE / grid.Spacing;
            if ((grid.Width - 1) % k != 0 || (grid.Depth - 1) % k != 0) return "Grid dimensions do not align to 32 m.";
            var n = (long)((grid.Width - 1) / k) * ((grid.Depth - 1) / k);
            if (n < 1 || n > MAX_CELLS) return "Morphology exceeds the analysis cell limit.";
            var bytes = EstimatedWorkingBytes(grid); var physical = (long)SystemInfo.systemMemorySize * 1024L * 1024L;
            return bytes > 4096L * 1024L * 1024L || physical > 0 && bytes > physical / 2 ? "Morphology exceeds the working memory limit." : null;
        }
        private static void Progress(string text, double fraction)
        {
            if (EditorUtility.DisplayCancelableProgressBar("Terrain morphology", text, Mathf.Clamp01((float)fraction)))
                throw new OperationCanceledException("Terrain morphology canceled.");
        }
        private bool Land(int i) => _classes[i] >= (byte)Landform.ValleyLowland;
        private void Window(float[] input, int radius, double[] sumH, double[] squareH, int[] countH,
            float[] smooth, int scale, double start, double end)
        {
            var n = Width * Depth; double reference = 0d;
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Find terrain reference", start);
                if (Land(i)) { reference = input[i]; break; }
            }
            for (var z = 0; z < Depth; z++)
            {
                if ((z & 15) == 0) Progress("Horizontal terrain statistics", start + (end - start) * 0.45d * z / Depth);
                double sum = 0d, sq = 0d; var count = 0; var row = z * Width;
                void Add(int x, int sign) { var i = row + x; if (!Land(i)) return; var v = input[i] - reference; sum += sign * v; sq += sign * v * v; count += sign; }
                for (var x = 0; x <= Math.Min(radius, Width - 1); x++) Add(x, 1);
                for (var x = 0; x < Width; x++)
                {
                    var i = row + x; sumH[i] = sum; squareH[i] = sq; countH[i] = count;
                    if (x - radius >= 0) Add(x - radius, -1);
                    if (x + radius + 1 < Width) Add(x + radius + 1, 1);
                }
            }
            for (var x = 0; x < Width; x++)
            {
                if ((x & 15) == 0) Progress("Vertical terrain statistics", start + (end - start) * (0.45d + 0.55d * x / Width));
                double sum = 0d, sq = 0d; var count = 0;
                void Add(int z, int sign) { var i = z * Width + x; sum += sign * sumH[i]; sq += sign * squareH[i]; count += sign * countH[i]; }
                for (var z = 0; z <= Math.Min(radius, Depth - 1); z++) Add(z, 1);
                for (var z = 0; z < Depth; z++)
                {
                    var i = z * Width + x;
                    if (!Land(i))
                    {
                        if (smooth != null) smooth[i] = float.NaN;
                        else { _relative[scale][i] = _deviation[scale][i] = _position[scale][i] = float.NaN; _support[scale][i] = float.NaN; }
                    }
                    else if (smooth != null) smooth[i] = (float)(reference + sum / count);
                    else
                    {
                        var cells = (Math.Min(Width - 1, x + radius) - Math.Max(0, x - radius) + 1)
                            * (double)(Math.Min(Depth - 1, z + radius) - Math.Max(0, z - radius) + 1);
                        var support = count / cells; _support[scale][i] = (float)support;
                        if (support < 0.25d || count == 0) _relative[scale][i] = _deviation[scale][i] = _position[scale][i] = float.NaN;
                        else
                        {
                            var mean = reference + sum / count; var variance = Math.Max(0d, sq / count - (sum / count) * (sum / count));
                            var relative = input[i] - mean; var deviation = Math.Sqrt(variance);
                            _relative[scale][i] = (float)relative; _deviation[scale][i] = (float)deviation;
                            _position[scale][i] = (float)(relative / Math.Max(1d, deviation));
                        }
                    }
                    if (z - radius >= 0) Add(z - radius, -1);
                    if (z + radius + 1 < Depth) Add(z + radius + 1, 1);
                }
            }
        }
        private double Gradient(float[] smooth, int x, int z, int dx, int dz)
        {
            var negative = 0; var positive = 0;
            for (var step = 1; step <= 4; step++)
            { var xx = x - dx * step; var zz = z - dz * step; if ((uint)xx >= (uint)Width || (uint)zz >= (uint)Depth || !Land(zz * Width + xx)) break; negative = step; }
            for (var step = 1; step <= 4; step++)
            { var xx = x + dx * step; var zz = z + dz * step; if ((uint)xx >= (uint)Width || (uint)zz >= (uint)Depth || !Land(zz * Width + xx)) break; positive = step; }
            if (negative + positive == 0) return double.NaN;
            return (smooth[(z + dz * positive) * Width + x + dx * positive] - (double)smooth[(z - dz * negative) * Width + x - dx * negative])
                / ((negative + positive) * (double)CELL_SIZE);
        }
        private bool Evidence(int index, int scale, bool high)
        {
            var limit = Applied.MinimumRelief * (1 << scale);
            return _support[scale][index] >= 0.25f && (high
                ? _relative[scale][index] >= limit && _position[scale][index] >= Applied.PositionStrength
                : _relative[scale][index] <= -limit && _position[scale][index] <= -Applied.PositionStrength);
        }
        internal static Region[] LabelRegions(byte[] classes, float[] centreHeights, int width, int depth, int[] labels, int[] queue,
            double progressStart, double progressEnd, out int[] counts, out int[] largest)
        {
            var maxKind = 0;
            foreach (Landform kind in Enum.GetValues(typeof(Landform))) maxKind = Math.Max(maxKind, (int)kind);
            counts = new int[maxKind + 1]; largest = new int[counts.Length]; var regions = new List<Region>(); var n = classes.Length;
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Label landform regions", progressStart + (progressEnd - progressStart) * i / n);
                var kind = classes[i]; counts[kind]++;
                if (kind <= (byte)Landform.MixedCoast || labels[i] != 0) continue;
                if (regions.Count >= MAX_REGIONS) throw new InvalidDataException("Landform region limit exceeded.");
                var id = regions.Count + 1; var head = 0; var tail = 0; queue[tail++] = i; labels[i] = id;
                var minX = width; var minZ = depth; var maxX = 0; var maxZ = 0; var min = float.PositiveInfinity; var max = float.NegativeInfinity;
                while (head < tail)
                {
                    if ((head & 65535) == 0) Progress("Label landform regions", progressStart + (progressEnd - progressStart) * i / n);
                    var j = queue[head++]; var x = j % width; var z = j / width;
                    minX = Math.Min(minX, x); maxX = Math.Max(maxX, x); minZ = Math.Min(minZ, z); maxZ = Math.Max(maxZ, z);
                    min = Math.Min(min, centreHeights[j]); max = Math.Max(max, centreHeights[j]);
                    void Add(int index) { if (labels[index] == 0 && classes[index] == kind) { labels[index] = id; queue[tail++] = index; } }
                    if (x > 0) Add(j - 1); if (x + 1 < width) Add(j + 1); if (z > 0) Add(j - width); if (z + 1 < depth) Add(j + width);
                }
                largest[kind] = Math.Max(largest[kind], tail);
                regions.Add(new Region(id, (Landform)kind, tail, minX, minZ, maxX, maxZ, min, max));
            }
            return regions.ToArray();
        }
        internal static TerrainMorphology Build(LocalConditionedFields input, Settings settings, out Color32[][] pixels)
        {
            if (!double.IsFinite(settings.GentleDegrees) || settings.GentleDegrees < 3 || settings.GentleDegrees > 15
                || !double.IsFinite(settings.SteepDegrees) || settings.SteepDegrees < 16 || settings.SteepDegrees > 45
                || !double.IsFinite(settings.PositionStrength) || settings.PositionStrength < 0.3 || settings.PositionStrength > 1.2
                || !double.IsFinite(settings.MinimumRelief) || settings.MinimumRelief < 2 || settings.MinimumRelief > 32)
                throw new ArgumentOutOfRangeException(nameof(settings));
            var g = input.Grid; var error = AdmissionError(g); if (error != null) throw new InvalidOperationException(error);
            var watch = Stopwatch.StartNew(); var k = CELL_SIZE / g.Spacing;
            var data = new TerrainMorphology(input, settings, (g.Width - 1) / k, (g.Depth - 1) / k);
            var w = data.Width; var d = data.Depth; var n = w * d; var tilesX = (w + 31) / 32; var tilesZ = (d + 31) / 32;
            float[] heights = null; byte[] types = null;
            for (var tz = 0; tz < tilesZ; tz++) for (var tx = 0; tx < tilesX; tx++)
            {
                Progress("Read conditioned terrain", 0.20d * ((long)tz * tilesX + tx) / ((long)tilesX * tilesZ));
                var x = tx * 32; var z = tz * 32; var tw = Math.Min(32, w - x); var td = Math.Min(32, d - z);
                var rw = tw * k + 1; var rh = td * k + 1; var count = rw * rh;
                if (heights == null || heights.Length != count) { heights = new float[count]; types = new byte[count]; }
                g.ReadRegion(x * k, z * k, rw, rh, heights, types);
                for (var row = 0; row < td; row++) for (var col = 0; col < tw; col++)
                {
                    double sum = 0d; var land = 0; var ocean = false; var min = float.PositiveInfinity; var max = float.NegativeInfinity;
                    for (var j = 0; j <= k; j++) for (var i = 0; i <= k; i++)
                    {
                        var p = (row * k + j) * rw + col * k + i; var h = heights[p];
                        if (!float.IsFinite(h)) throw new InvalidDataException("Nonfinite conditioned terrain height.");
                        if (types[p] == CoastlineConditionedFields.OCEAN) ocean = true;
                        if (types[p] != CoastlineConditionedFields.LAND) continue;
                        land++; sum += h; min = Math.Min(min, h); max = Math.Max(max, h);
                    }
                    var at = (z + row) * w + x + col; var full = land == (k + 1) * (k + 1);
                    data._height[at] = heights[(row * k + k / 2) * rw + col * k + k / 2];
                    data._mean[at] = land > 0 ? (float)(sum / land) : float.NaN;
                    data._relief[at] = full ? (float)((double)max - min) : float.NaN;
                    data._ocean[at] = ocean ? (byte)1 : (byte)0;
                    data._classes[at] = (byte)(full ? Landform.Uncertain : land == 0 ? Landform.Water : Landform.MixedCoast);
                }
            }
            var sumH = new double[n]; var squareH = new double[n]; var countH = new int[n]; var smooth = new float[n];
            data.Window(data._mean, 2, sumH, squareH, countH, smooth, -1, 0.20d, 0.26d);
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Compute broad slope", 0.26d + 0.06d * i / n);
                if (!data.Land(i)) { data._slope[i] = float.NaN; continue; }
                var dx = data.Gradient(smooth, i % w, i / w, 1, 0); var dz = data.Gradient(smooth, i % w, i / w, 0, 1);
                data._slope[i] = (float)(Math.Atan(Math.Sqrt(dx * dx + dz * dz)) * 180d / Math.PI);
            }
            for (var s = 0; s < 4; s++) data.Window(smooth, RADII[s], sumH, squareH, countH, null, s, 0.32d + 0.10d * s, 0.42d + 0.10d * s);
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Classify landforms", 0.72d + 0.08d * i / n);
                if (!data.Land(i)) continue;
                var nearLow = data.Evidence(i, 0, false) || data.Evidence(i, 1, false);
                var nearHigh = data.Evidence(i, 0, true) || data.Evidence(i, 1, true);
                var broadLow = data.Evidence(i, 2, false) || data.Evidence(i, 3, false);
                var broadHigh = data.Evidence(i, 2, true) || data.Evidence(i, 3, true);
                var fineCrest = data.Evidence(i, 0, true); var slope = data._slope[i]; var gentle = slope <= settings.GentleDegrees;
                Landform kind;
                if (!float.IsFinite(slope) || !(data._support[0][i] >= 0.25f || data._support[1][i] >= 0.25f)
                    || !(data._support[2][i] >= 0.25f || data._support[3][i] >= 0.25f)) kind = Landform.Uncertain;
                else if (fineCrest || nearHigh && !gentle) kind = Landform.RidgeOrSummit;
                else if (slope >= settings.SteepDegrees) kind = Landform.SteepSlope;
                else if (gentle) kind = nearHigh || !nearLow && broadHigh && !broadLow ? Landform.ElevatedBench
                    : nearLow || broadLow ? Landform.ValleyLowland : Landform.Plain;
                else if (nearLow || broadLow) kind = Landform.ValleySide;
                else kind = Landform.RollingSlope;
                data._classes[i] = (byte)kind;
            }
            var regions = LabelRegions(data._classes, data._height, w, d, data._labels, new int[n], 0.80d, 0.94d, out var counts, out var largest);
            var result = new TerrainMorphology(input, settings, w, d, data._classes, data._ocean, data._height, data._mean,
                data._relief, data._slope, data._relative, data._deviation, data._position, data._support, data._labels, regions, counts, largest, 0d);
            pixels = result.MakePreviews(); result.Seconds = watch.Elapsed.TotalSeconds; return result;
        }
        private static Color32 LandformColour(byte kind) => (Landform)kind switch
        {
            Landform.ValleyLowland => new Color32(82,178,132,205), Landform.Plain => new Color32(174,204,120,190),
            Landform.ElevatedBench => new Color32(140,180,211,205), Landform.ValleySide => new Color32(222,178,102,190),
            Landform.RollingSlope => new Color32(179,150,108,180), Landform.SteepSlope => new Color32(176,101,68,205),
            Landform.RidgeOrSummit => new Color32(132,94,160,210), Landform.Uncertain => new Color32(150,150,150,190),
            Landform.CoastalLowland => new Color32(48,187,190,205),
            _ => new Color32(0,0,0,0)
        };
        internal static Color32[] RenderLandforms(ResampledHeightfields grid, int width, int depth, byte[] classes)
        {
            var pw = grid.PreviewWidth; var pd = grid.PreviewDepth; var pixels = new Color32[pw * pd];
            for (var z = 0; z < pd; z++)
            {
                if ((z & 31) == 0) Progress("Render landforms", 0.94d + 0.01d * z / pd);
                var cz = Math.Min(depth - 1, (int)(z * (double)depth / (pd - 1)));
                for (var x = 0; x < pw; x++) pixels[z * pw + x] = LandformColour(classes[cz * width + Math.Min(width - 1, (int)(x * (double)width / (pw - 1)))]);
            }
            return pixels;
        }
        private Color32[][] MakePreviews()
        {
            var grid = Input.Grid; var pw = grid.PreviewWidth; var pd = grid.PreviewDepth;
            var pixels = new Color32[6][]; pixels[0] = RenderLandforms(grid, Width, Depth, _classes);
            for (var i = 1; i < pixels.Length; i++) pixels[i] = new Color32[pw * pd];
            var green = new Color32(82,178,132,200); var yellow = new Color32(231,203,111,200);
            var orange = new Color32(205,113,72,200); var purple = new Color32(132,94,160,210);
            var blue = new Color32(62,135,205,205); var neutral = new Color32(201,202,183,120); var violet = new Color32(151,83,166,205); var grey = new Color32(150,150,150,190);
            for (var z = 0; z < pd; z++)
            {
                if ((z & 31) == 0) Progress("Render morphology", 0.95d + 0.03d * z / pd);
                var cz = Math.Min(Depth - 1, (int)(z * (double)Depth / (pd - 1)));
                for (var x = 0; x < pw; x++)
                {
                    var i = cz * Width + Math.Min(Width - 1, (int)(x * (double)Width / (pw - 1))); var p = z * pw + x;
                    if (!Land(i)) continue; var slope = _slope[i];
                    pixels[1][p] = !float.IsFinite(slope) ? grey : slope >= 45f ? purple : slope <= Applied.GentleDegrees ? Color32.Lerp(green, yellow, (float)(slope / Applied.GentleDegrees))
                        : slope <= Applied.SteepDegrees ? Color32.Lerp(yellow, orange, (float)((slope - Applied.GentleDegrees) / (Applied.SteepDegrees - Applied.GentleDegrees)))
                        : Color32.Lerp(orange, purple, (float)((slope - Applied.SteepDegrees) / (45d - Applied.SteepDegrees)));
                    for (var s = 0; s < 4; s++)
                    {
                        var v = _position[s][i]; pixels[s + 2][p] = !float.IsFinite(v) ? grey
                            : v <= 0f ? Color32.Lerp(blue, neutral, (v + 2f) / 2f) : Color32.Lerp(neutral, violet, v / 2f);
                    }
                }
            }
            return pixels;
        }
    }
}
