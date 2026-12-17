using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    internal sealed class TerrainMorphology : IDisposable
    {
        internal const int CELL_SIZE = 32, MAX_CELLS = 12000000, MAX_REGIONS = 500000;
        private const byte CONNECTED_LAND = 0x10, HAS_OCEAN = 0x01;
        private const int SMOOTHING_METRES = 64;
        private static readonly int[] RADII_METRES = { 128, 512, 2048, 8192 };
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
            internal readonly float Height, MeanHeight, NativeRelief, SlopeDegrees, LandFraction;
            internal readonly int RegionID;
            internal readonly ushort LandUnits;
            internal readonly bool HasOcean, IsMixed, HasConnectedLand;
            internal readonly double LandX, LandZ;
            internal readonly byte CrestScale, CrestBearing, OceanDirectionMask;

            internal Cell(Landform kind, float height, float mean, float relief,
                float slope, int region, bool ocean, byte crestScale, byte crestBearing,
                ushort landUnits, float landFraction, bool mixed, bool connected,
                double landX, double landZ, byte oceanDirection)
            {
                Kind = kind;
                Height = height;
                MeanHeight = mean;
                NativeRelief = relief;
                SlopeDegrees = slope;
                RegionID = region;
                HasOcean = ocean;
                CrestScale = crestScale;
                CrestBearing = crestBearing;
                LandUnits = landUnits;
                LandFraction = landFraction;
                IsMixed = mixed;
                HasConnectedLand = connected;
                LandX = landX;
                LandZ = landZ;
                OceanDirectionMask = oceanDirection;
            }
        }

        internal readonly struct ScaleSample
        {
            internal readonly float RelativeHeight, StandardDeviation, Position, Support;
            internal bool Valid => Support >= 0.25f
                && float.IsFinite(RelativeHeight) && float.IsFinite(StandardDeviation)
                && float.IsFinite(Position);
            internal ScaleSample(float relative, float deviation, float position, float support)
            { RelativeHeight = relative; StandardDeviation = deviation; Position = position; Support = support; }
        }
        internal readonly struct Region
        {
            internal readonly int ID, Cells, MinX, MinZ, MaxX, MaxZ;
            internal readonly Landform Kind;
            internal readonly float MinHeight, MaxHeight;
            internal readonly long LandAreaUnits;
            internal Region(int id, Landform kind, int cells, int minX, int minZ, int maxX, int maxZ, float min, float max, long landAreaUnits)
            { ID = id; Kind = kind; Cells = cells; MinX = minX; MinZ = minZ; MaxX = maxX; MaxZ = maxZ; MinHeight = min; MaxHeight = max; LandAreaUnits = landAreaUnits; }
        }
        private readonly int _nativePerCell, _fullLandUnits;
        private readonly ushort[] _landUnits;
        private readonly float[] _inlandShoreHeight;
        internal float InlandShoreHeightAt(int i) => _inlandShoreHeight[i];
        private readonly byte[] _landConnectivity, _oceanEvidence, _previewLand;
        private const byte CREST_HIGH_MASK = 0x20;
        private const byte CREST_LOW_MASK = 0xE0;
        private const byte CREST_MISSING = 8;
        private readonly short[] _centroidMomentX, _centroidMomentZ;
        private long[] _classAreaUnits, _largestAreaUnits;

        internal int FullCells { get; private set; }
        internal int PartialCells { get; private set; }
        internal int DisconnectedCells { get; private set; }
        internal long DisconnectedAreaUnits { get; private set; }
        internal long TotalLandUnits { get; private set; }
        private readonly byte[] _classes;
        private WorldDerivedPlaneStore.Plane<float> _heightPlane, _meanPlane, _reliefPlane, _slopePlane;
        private WorldDerivedPlaneStore _planeStore;
        private WorldPipelineCheckpoints.DerivedScratch _planeScratch;
        private WorldDerivedPlaneStore.Plane<float>[] _relativePlanes, _deviationPlanes;
        private WorldDerivedPlaneStore.Plane<ushort>[] _supportPlanes;
        private readonly int[] _labels;
        private int[] _counts, _largest;
        private static readonly int[] CREST_DX = { 1, 0, 1, -1 };
        private static readonly int[] CREST_DZ = { 0, 1, 1, 1 };

        private struct Moment
        {
            internal double W, H, HH, X, Z, XX, ZZ, XZ, XH, ZH;

            internal void Add(double w, double h, double x, double z)
            {
                W += w;
                H += w * h;
                HH += w * h * h;
                X += w * x;
                Z += w * z;
                XX += w * x * x;
                ZZ += w * z * z;
                XZ += w * x * z;
                XH += w * x * h;
                ZH += w * z * h;
            }

            internal void Accumulate(Moment other, int sign)
            {
                W += sign * other.W;
                H += sign * other.H;
                HH += sign * other.HH;
                X += sign * other.X;
                Z += sign * other.Z;
                XX += sign * other.XX;
                ZZ += sign * other.ZZ;
                XZ += sign * other.XZ;
                XH += sign * other.XH;
                ZH += sign * other.ZH;
            }
        }
        private Region[] _regions;
        internal static int AnalysisCellSize(ResampledHeightfields grid)
            => CELL_SIZE;
        internal LocalConditionedFields Input { get; }
        internal Settings Applied { get; }
        internal int Width { get; }
        internal int Depth { get; }
        internal int CellSize { get; }
        internal int RegionCount => _regions.Length;
        internal double Seconds { get; private set; }
        internal long ResultBytes => 73L * _classes.Length + _previewLand.LongLength + 48L * _regions.Length;
        private TerrainMorphology(LocalConditionedFields input, Settings settings, int width, int depth)
        {
            Input = input; Applied = settings; Width = width; Depth = depth;
            CellSize = AnalysisCellSize(input.Grid);
            var n = checked(width * depth); _classes = new byte[n];
            _labels = new int[n];
            var k = CellSize / input.Grid.Spacing;
            _nativePerCell = k;
            _fullLandUnits = 4 * k * k;
            _landUnits = new ushort[n];
            _landConnectivity = new byte[n];
            Array.Fill(_landConnectivity, CREST_HIGH_MASK);
            _oceanEvidence = new byte[n];
            _inlandShoreHeight = new float[n];
            Array.Fill(_inlandShoreHeight, float.NaN);
            _centroidMomentX = new short[n];
            _centroidMomentZ = new short[n];
            _previewLand = new byte[checked(input.Grid.PreviewWidth * input.Grid.PreviewDepth)];
        }

        private byte CrestAt(int i)
        {
            var code = (byte)((_oceanEvidence[i] >> 5)
                | ((_landConnectivity[i] & CREST_HIGH_MASK) >> 2));
            return code == CREST_MISSING ? byte.MaxValue : code;
        }

        private void SetCrest(int i, byte crest)
        {
            _oceanEvidence[i] = (byte)((_oceanEvidence[i] & ~CREST_LOW_MASK)
                | (crest << 5));
            _landConnectivity[i] = (byte)(_landConnectivity[i] & ~CREST_HIGH_MASK);
        }

        private static void CreateTerrainPlanes(WorldDerivedPlaneStore store, int n,
            out WorldDerivedPlaneStore.Plane<float> height, out WorldDerivedPlaneStore.Plane<float> mean,
            out WorldDerivedPlaneStore.Plane<float> relief, out WorldDerivedPlaneStore.Plane<float> slope)
        {
            height = store.CreatePlane<float>("height", n);
            mean = store.CreatePlane<float>("mean", n);
            relief = store.CreatePlane<float>("relief", n);
            slope = store.CreatePlane<float>("slope", n);
        }

        private static void CreateScalePlanes(WorldDerivedPlaneStore store, int n,
            out WorldDerivedPlaneStore.Plane<float>[] relative,
            out WorldDerivedPlaneStore.Plane<float>[] deviation,
            out WorldDerivedPlaneStore.Plane<ushort>[] support)
        {
            relative = new WorldDerivedPlaneStore.Plane<float>[4];
            deviation = new WorldDerivedPlaneStore.Plane<float>[4];
            support = new WorldDerivedPlaneStore.Plane<ushort>[4];
            for (var s = 0; s < 4; s++)
            {
                relative[s] = store.CreatePlane<float>($"relative-{s}", n);
                deviation[s] = store.CreatePlane<float>($"deviation-{s}", n);
                support[s] = store.CreatePlane<ushort>($"support-{s}", n);
            }
        }

        public void Dispose()
        {
            var store = _planeStore; var scratch = _planeScratch;
            _planeStore = null; _planeScratch = null;
            try { store?.Dispose(); }
            finally { scratch?.Dispose(); }
        }

        internal static void WriteRegions(BinaryWriter writer, Region[] regions)
        {
            writer.Write(regions.Length);
            foreach (var r in regions)
            {
                writer.Write(r.ID); writer.Write((byte)r.Kind); writer.Write(r.Cells);
                writer.Write(r.MinX); writer.Write(r.MinZ); writer.Write(r.MaxX); writer.Write(r.MaxZ);
                writer.Write(r.MinHeight); writer.Write(r.MaxHeight); writer.Write(r.LandAreaUnits);
            }
        }

        internal static Region[] ReadRegions(BinaryReader reader, int width, int depth)
        {
            var count = reader.ReadInt32();
            if (count < 0 || count > MAX_REGIONS || count > (long)width * depth)
                throw new InvalidDataException("Invalid morphology region count.");
            var regions = new Region[count];
            for (var i = 0; i < count; i++)
            {
                var id = reader.ReadInt32(); var kind = reader.ReadByte(); var cells = reader.ReadInt32();
                var minX = reader.ReadInt32(); var minZ = reader.ReadInt32();
                var maxX = reader.ReadInt32(); var maxZ = reader.ReadInt32();
                var min = reader.ReadSingle(); var max = reader.ReadSingle(); var units = reader.ReadInt64();
                if (id != i + 1 || kind > (byte)Landform.CoastalLowland || cells <= 0
                    || minX < 0 || minZ < 0 || maxX < minX || maxZ < minZ || maxX >= width || maxZ >= depth || units < 0)
                    throw new InvalidDataException("Invalid morphology region.");
                regions[i] = new Region(id, (Landform)kind, cells, minX, minZ, maxX, maxZ, min, max, units);
            }
            return regions;
        }

        internal void WriteCheckpoint(BinaryWriter writer, Color32[][] pixels)
        {
            writer.Write(Applied.GentleDegrees); writer.Write(Applied.SteepDegrees);
            writer.Write(Applied.PositionStrength); writer.Write(Applied.MinimumRelief);
            writer.Write(Width); writer.Write(Depth);
            WorldPipelineCheckpoints.WritePlane(writer, _landUnits);
            WorldPipelineCheckpoints.WritePlane(writer, _inlandShoreHeight);
            WorldPipelineCheckpoints.WritePlane(writer, _landConnectivity);
            WorldPipelineCheckpoints.WritePlane(writer, _oceanEvidence);
            WorldPipelineCheckpoints.WritePlane(writer, _previewLand);
            WorldPipelineCheckpoints.WritePlane(writer, _centroidMomentX);
            WorldPipelineCheckpoints.WritePlane(writer, _centroidMomentZ);
            WorldPipelineCheckpoints.WritePlane(writer, _classes);
            WorldPipelineCheckpoints.WritePlane(writer, _heightPlane);
            WorldPipelineCheckpoints.WritePlane(writer, _meanPlane);
            WorldPipelineCheckpoints.WritePlane(writer, _reliefPlane);
            WorldPipelineCheckpoints.WritePlane(writer, _slopePlane);
            WorldPipelineCheckpoints.WritePlane(writer, _labels);
            for (var scale = 0; scale < 4; scale++)
            {
                WorldPipelineCheckpoints.WritePlane(writer, _relativePlanes[scale]);
                WorldPipelineCheckpoints.WritePlane(writer, _deviationPlanes[scale]);
                WorldPipelineCheckpoints.WritePlane(writer, _supportPlanes[scale]);
            }
            WorldPipelineCheckpoints.WritePlane(writer, _counts);
            WorldPipelineCheckpoints.WritePlane(writer, _largest);
            WorldPipelineCheckpoints.WritePlane(writer, _classAreaUnits);
            WorldPipelineCheckpoints.WritePlane(writer, _largestAreaUnits);
            WriteRegions(writer, _regions);
            writer.Write(FullCells); writer.Write(PartialCells); writer.Write(DisconnectedCells);
            writer.Write(DisconnectedAreaUnits); writer.Write(TotalLandUnits); writer.Write(Seconds);
            var g = Input.Grid;
            WorldPipelineCheckpoints.WritePreviews(writer, pixels, g.PreviewWidth, g.PreviewDepth);
        }

        internal static TerrainMorphology ReadCheckpoint(LocalConditionedFields input, BinaryReader reader,
            WorldPipelineCheckpoints.DerivedScratch scratch, out Color32[][] pixels)
        {
            var settings = new Settings(reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble());
            var g = input.Grid; var k = AnalysisCellSize(g) / g.Spacing;
            var width = reader.ReadInt32(); var depth = reader.ReadInt32();
            if (!double.IsFinite(settings.GentleDegrees) || settings.GentleDegrees < 3 || settings.GentleDegrees > 15
                || !double.IsFinite(settings.SteepDegrees) || settings.SteepDegrees < 16 || settings.SteepDegrees > 45
                || !double.IsFinite(settings.PositionStrength) || settings.PositionStrength < .3 || settings.PositionStrength > 1.2
                || !double.IsFinite(settings.MinimumRelief) || settings.MinimumRelief < 2 || settings.MinimumRelief > 32
                || width != (g.Width - 1) / k || depth != (g.Depth - 1) / k)
                throw new InvalidDataException("Invalid morphology checkpoint settings or dimensions.");
            if (scratch == null) throw new ArgumentNullException(nameof(scratch));
            var result = new TerrainMorphology(input, settings, width, depth);
            WorldPipelineCheckpoints.ReadPlane(reader, result._landUnits);
            WorldPipelineCheckpoints.ReadPlane(reader, result._inlandShoreHeight);
            WorldPipelineCheckpoints.ReadPlane(reader, result._landConnectivity);
            WorldPipelineCheckpoints.ReadPlane(reader, result._oceanEvidence);
            WorldPipelineCheckpoints.ReadPlane(reader, result._previewLand);
            WorldPipelineCheckpoints.ReadPlane(reader, result._centroidMomentX);
            WorldPipelineCheckpoints.ReadPlane(reader, result._centroidMomentZ);
            WorldPipelineCheckpoints.ReadPlane(reader, result._classes);
            var store = new WorldDerivedPlaneStore(scratch.DirectoryPath);
            try
            {
                CreateTerrainPlanes(store, checked(width * depth), out result._heightPlane, out result._meanPlane,
                    out result._reliefPlane, out result._slopePlane);
                WorldPipelineCheckpoints.ReadPlane(reader, result._heightPlane);
                WorldPipelineCheckpoints.ReadPlane(reader, result._meanPlane);
                WorldPipelineCheckpoints.ReadPlane(reader, result._reliefPlane);
                WorldPipelineCheckpoints.ReadPlane(reader, result._slopePlane);
                WorldPipelineCheckpoints.ReadPlane(reader, result._labels);
                CreateScalePlanes(store, checked(width * depth), out var relative, out var deviation, out var support);
                for (var scale = 0; scale < 4; scale++)
                {
                    WorldPipelineCheckpoints.ReadPlane(reader, relative[scale]);
                    WorldPipelineCheckpoints.ReadPlane(reader, deviation[scale]);
                    WorldPipelineCheckpoints.ReadPlane(reader, support[scale]);
                }
                var kinds = (int)Landform.CoastalLowland + 1;
                result._counts = WorldPipelineCheckpoints.ReadNewPlane<int>(reader, kinds);
                result._largest = WorldPipelineCheckpoints.ReadNewPlane<int>(reader, kinds);
                result._classAreaUnits = WorldPipelineCheckpoints.ReadNewPlane<long>(reader, kinds);
                result._largestAreaUnits = WorldPipelineCheckpoints.ReadNewPlane<long>(reader, kinds);
                result._regions = ReadRegions(reader, width, depth);
                result.FullCells = reader.ReadInt32(); result.PartialCells = reader.ReadInt32();
                result.DisconnectedCells = reader.ReadInt32(); result.DisconnectedAreaUnits = reader.ReadInt64();
                result.TotalLandUnits = reader.ReadInt64(); result.Seconds = reader.ReadDouble();
                for (var i = 0; i < result._classes.Length; i++)
                    if (result._classes[i] >= kinds || result._labels[i] < 0 || result._labels[i] > result._regions.Length
                        || result._landUnits[i] > result._fullLandUnits
                        || (result._landConnectivity[i] & 0xC0) != 0
                        || (result._landConnectivity[i] & CONNECTED_LAND) == 0
                            && (result._landConnectivity[i] & 0x0F) != 0
                        || (result._oceanEvidence[i] & HAS_OCEAN) == 0
                            && (result._oceanEvidence[i] & 0x1E) != 0
                        || result.CrestAt(i) != byte.MaxValue && result.CrestAt(i) >= 8)
                        throw new InvalidDataException("Invalid morphology checkpoint cell.");
                pixels = WorldPipelineCheckpoints.ReadPreviews(reader, g.PreviewWidth, g.PreviewDepth, 6);
                store.Flush();
                result._relativePlanes = relative; result._deviationPlanes = deviation; result._supportPlanes = support;
                result._planeStore = store; result._planeScratch = scratch;
                return result;
            }
            catch { store.Dispose(); throw; }
        }

        internal int Count(Landform kind) => _counts[(int)kind];
        internal int Largest(Landform kind) => _largest[(int)kind];
        internal double AreaKm2(int cells) => cells * (CellSize * (double)CellSize / 1000000d);
        internal Cell GetCell(int index)
        {
            if ((uint)index >= (uint)_classes.Length)
                throw new ArgumentOutOfRangeException(nameof(index));
            var units = _landUnits[index];
            var g = Input.Grid;
            var ocean = _oceanEvidence[index];
            var crest = CrestAt(index);
            return new Cell((Landform)_classes[index], _heightPlane.At(index), _meanPlane.At(index),
                _reliefPlane.At(index), _slopePlane.At(index), _labels[index], (ocean & HAS_OCEAN) != 0,
                crest == byte.MaxValue ? byte.MaxValue : (byte)(crest >> 2),
                crest == byte.MaxValue ? byte.MaxValue : (byte)(crest & 3), units,
                (float)(units / (double)_fullLandUnits), units > 0 && units < _fullLandUnits,
                (_landConnectivity[index] & CONNECTED_LAND) != 0,
                units == 0 ? double.NaN : g.MinX + FitX(index) * CellSize,
                units == 0 ? double.NaN : g.MinZ + FitZ(index) * CellSize,
                (byte)((ocean & 0x1E) >> 1));
        }

        internal double AreaFromUnits(long units)
            => units * (Input.Grid.Spacing * (double)Input.Grid.Spacing / 4d) / 1000000d;
        internal long ClassAreaUnits(Landform kind) => _classAreaUnits[(int)kind];
        internal long LargestAreaUnits(Landform kind) => _largestAreaUnits[(int)kind];
        private const ushort INVALID_SUPPORT = ushort.MaxValue;
        private const ushort MAX_SUPPORT = ushort.MaxValue - 1;
        private const ushort MIN_VALID_SUPPORT = 16384;

        private static ushort EncodeSupport(float support)
        {
            if (!float.IsFinite(support)) return INVALID_SUPPORT;
            var scaled = (int)Math.Round(
                (double)Math.Clamp(support, 0f, 1f) * MAX_SUPPORT,
                MidpointRounding.AwayFromZero);
            if (support >= 0.25f)
                scaled = Math.Max(scaled, MIN_VALID_SUPPORT);
            else
                scaled = Math.Min(scaled, MIN_VALID_SUPPORT - 1);
            return (ushort)scaled;
        }

        private static float DecodeSupport(ushort support)
            => support == INVALID_SUPPORT ? float.NaN : support / (float)MAX_SUPPORT;

        private float RelativeAt(int index, int scale) => _relativePlanes[scale].At(index);
        private float DeviationAt(int index, int scale) => _deviationPlanes[scale].At(index);
        private ushort SupportAt(int index, int scale) => _supportPlanes[scale].At(index);

        private float PositionAt(int index, int scale)
        {
            var relative = RelativeAt(index, scale);
            var deviation = DeviationAt(index, scale);
            return (float)((double)relative / Math.Max(1d, (double)deviation));
        }

        internal ScaleSample GetScale(int index, int scale)
        {
            if ((uint)index >= (uint)(Width * Depth))
                throw new ArgumentOutOfRangeException(nameof(index));
            if ((uint)scale >= 4)
                throw new ArgumentOutOfRangeException(nameof(scale));
            return new ScaleSample(RelativeAt(index, scale),
                DeviationAt(index, scale), PositionAt(index, scale),
                DecodeSupport(SupportAt(index, scale)));
        }
        internal Region GetRegion(int id)
        {
            if (id < 1 || id > _regions.Length) throw new ArgumentOutOfRangeException(nameof(id));
            return _regions[id - 1];
        }
        internal int CellAt(double x, double z)
        {
            var g = Input.Grid; x -= g.MinX; z -= g.MinZ;
            if (!double.IsFinite(x) || !double.IsFinite(z)
                || x < 0 || z < 0
                || x > Width * (double)CellSize
                || z > Depth * (double)CellSize)
                return -1;
            return Math.Min(Depth - 1, (int)(z / CellSize)) * Width
                + Math.Min(Width - 1, (int)(x / CellSize));
        }
        internal static long EstimatedWorkingBytes(ResampledHeightfields grid)
        {
            var k = AnalysisCellSize(grid) / grid.Spacing;
            var width = (grid.Width - 1) / k;
            var n = (long)width * ((grid.Depth - 1) / k);
            // Previous estimate includes 80 bytes per cell for Moment[n].
            // The new Moment[width] requires 80 bytes per column.
            return checked(121L * n + 102L * width + 384L + 64L * MAX_REGIONS
                + 32L * grid.PreviewWidth * grid.PreviewDepth
                + 128L * 1024L * 1024L + WorldDerivedPlaneStore.MAX_CACHE_BYTES);
        }
        internal static string AdmissionError(ResampledHeightfields grid)
        {
            if (grid == null || grid.Width < 2 || grid.Depth < 2
                || grid.Spacing <= 0)
                return "A valid 32 m compatible conditioned grid is required.";
            var cellSize = AnalysisCellSize(grid);
            if (cellSize % grid.Spacing != 0)
                return "A valid 32 m compatible conditioned grid is required.";
            var k = cellSize / grid.Spacing;
            if ((grid.Width - 1) % k != 0 || (grid.Depth - 1) % k != 0)
                return "Grid dimensions do not align to 32 m.";
            var n = (long)((grid.Width - 1) / k) * ((grid.Depth - 1) / k);
            if (n < 1 || n > MAX_CELLS)
                return "Morphology exceeds the analysis cell limit.";
            var bytes = EstimatedWorkingBytes(grid);
            var physical = (long)SystemInfo.systemMemorySize * 1024L * 1024L;
            return bytes > 4096L * 1024L * 1024L
                || physical > 0 && bytes > physical / 2
                ? "Morphology exceeds the working memory limit." : null;
        }
        private static void Progress(string text, double fraction)
        {
            if (EditorUtility.DisplayCancelableProgressBar("Terrain morphology", text, Mathf.Clamp01((float)fraction)))
                throw new OperationCanceledException("Terrain morphology canceled.");
        }
        private bool Land(int i) => _landUnits[i] != 0;
        private double FitWeight(int i)
            => (_landConnectivity[i] & CONNECTED_LAND) != 0
                ? _landUnits[i] / (double)_fullLandUnits : 0d;
        private float CentroidOffsetAt(int i, short[] moments)
        {
            var units = _landUnits[i];
            if (units == 0 || units == _fullLandUnits) return 0f;
            var sum = (double)moments[i] + units * (double)(_nativePerCell / 2);
            return (float)(sum / (units * (double)_nativePerCell) - 0.5d);
        }

        private double FitX(int i) => i % Width + 0.5d + CentroidOffsetAt(i, _centroidMomentX);
        private double FitZ(int i) => i / Width + 0.5d + CentroidOffsetAt(i, _centroidMomentZ);

        private static bool TryPlane(Moment m, double x, double z,
            out double fitted, out double dx, out double dz, out double deviation)
        {
            fitted = dx = dz = deviation = double.NaN;
            if (m.W <= 0d) return false;
            var inv = 1d / m.W;
            var mx = m.X * inv;
            var mz = m.Z * inv;
            var mh = m.H * inv;
            var xx = Math.Max(0d, m.XX * inv - mx * mx);
            var zz = Math.Max(0d, m.ZZ * inv - mz * mz);
            var xz = m.XZ * inv - mx * mz;
            var xh = m.XH * inv - mx * mh;
            var zh = m.ZH * inv - mz * mh;
            var det = xx * zz - xz * xz;
            var trace = xx + zz;
            if (trace <= 0d || det <= 1e-10d * trace * trace) return false;
            var sx = (zz * xh - xz * zh) / det;
            var sz = (xx * zh - xz * xh) / det;
            var value = mh + sx * (x - mx) + sz * (z - mz);
            var sd = Math.Sqrt(Math.Max(0d, m.HH * inv - mh * mh));
            if (!double.IsFinite(value) || !double.IsFinite(sx)
                || !double.IsFinite(sz) || !double.IsFinite(sd)) return false;
            fitted = value;
            dx = sx;
            dz = sz;
            deviation = sd;
            return true;
        }

        private void Window(int radius, WorldDerivedPlaneStore.Plane<float> smooth,
            int scale, double start, double end)
        {
            double reference = 0d;
            var n = checked(Width * Depth);
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Find terrain reference", start);
                if (FitWeight(i) <= 0d) continue;
                reference = scale == -1 ? _meanPlane.At(i) : smooth.At(i);
                break;
            }

            var vertical = new Moment[Width];
            var smoothRow = scale == -1 ? new float[Width] : null;
            var currentInputRow = new float[Width];
            var addInputRow = new float[Width];
            var relativeRow = scale >= 0 ? new float[Width] : null;
            var deviationRow = scale >= 0 ? new float[Width] : null;
            var supportRow = scale >= 0 ? new ushort[Width] : null;
            var slopeRow = scale == 0 ? new float[Width] : null;

            void AddRow(int z, int sign)
            {
                var row = z * Width;
                if (scale == -1) _meanPlane.ReadInto(row, addInputRow, 0, Width);
                else smooth.ReadInto(row, addInputRow, 0, Width);
                for (var x = 0; x < Width; x++)
                {
                    var i = row + x;
                    var weight = FitWeight(i);
                    if (weight <= 0d) continue;
                    vertical[x].Add(sign * weight, addInputRow[x] - reference,
                        FitX(i), FitZ(i));
                }
            }

            for (var z = 0; z <= Math.Min(radius, Depth - 1); z++)
                AddRow(z, 1);

            for (var z = 0; z < Depth; z++)
            {
                if ((z & 15) == 0)
                    Progress("Fit terrain moments",
                        start + (end - start) * z / (double)Depth);

                var sum = new Moment();
                for (var x = 0; x <= Math.Min(radius, Width - 1); x++)
                    sum.Accumulate(vertical[x], 1);

                if (scale == -1) _meanPlane.ReadInto(z * Width, currentInputRow, 0, Width);
                else smooth.ReadInto(z * Width, currentInputRow, 0, Width);
                for (var x = 0; x < Width; x++)
                {
                    var i = z * Width + x;
                    if (FitWeight(i) <= 0d)
                    {
                        if (scale == -1) smoothRow[x] = float.NaN;
                        else
                        {
                            relativeRow[x] = deviationRow[x] = float.NaN;
                            supportRow[x] = INVALID_SUPPORT;
                            if (scale == 0) slopeRow[x] = float.NaN;
                        }
                    }
                    else
                    {
                        var fit = TryPlane(sum, FitX(i), FitZ(i),
                            out var fitted, out var dx, out var dz, out var deviation);
                        if (scale == -1)
                        {
                            smoothRow[x] = fit ? (float)(reference + fitted) : currentInputRow[x];
                        }
                        else
                        {
                            var cells = (Math.Min(Width - 1, x + radius)
                                - Math.Max(0, x - radius) + 1)
                                * (double)(Math.Min(Depth - 1, z + radius)
                                - Math.Max(0, z - radius) + 1);
                            var support = Math.Clamp(sum.W / cells, 0d, 1d);
                            supportRow[x] = EncodeSupport((float)support);
                            if (!fit || support < 0.25d)
                            {
                                relativeRow[x] = deviationRow[x] = float.NaN;
                                if (scale == 0) slopeRow[x] = float.NaN;
                            }
                            else
                            {
                                var relative = currentInputRow[x] - (reference + fitted);
                                relativeRow[x] = (float)relative;
                                deviationRow[x] = (float)deviation;
                                if (scale == 0)
                                    slopeRow[x] =
                                        (float)(Math.Atan(Math.Sqrt(dx * dx + dz * dz)
                                            / CellSize) * 180d / Math.PI);
                            }
                        }
                    }

                    if (x - radius >= 0)
                        sum.Accumulate(vertical[x - radius], -1);
                    if (x + radius + 1 < Width)
                        sum.Accumulate(vertical[x + radius + 1], 1);
                }

                if (scale == -1)
                    smooth.WriteFrom(z * Width, smoothRow, 0, Width);
                else
                {
                    var startIndex = z * Width;
                    _relativePlanes[scale].WriteFrom(startIndex, relativeRow, 0, Width);
                    _deviationPlanes[scale].WriteFrom(startIndex, deviationRow, 0, Width);
                    _supportPlanes[scale].WriteFrom(startIndex, supportRow, 0, Width);
                    if (scale == 0) _slopePlane.WriteFrom(startIndex, slopeRow, 0, Width);
                }

                if (z - radius >= 0)
                    AddRow(z - radius, -1);
                if (z + radius + 1 < Depth)
                    AddRow(z + radius + 1, 1);
            }
        }

        private bool ScaleValid(int index, int scale)
        {
            var support = SupportAt(index, scale);
            return support != INVALID_SUPPORT && support >= MIN_VALID_SUPPORT
                && float.IsFinite(RelativeAt(index, scale))
                && float.IsFinite(DeviationAt(index, scale));
        }

        private bool Evidence(int index, int scale, bool high)
        {
            if (!ScaleValid(index, scale)) return false;
            var limit = Applied.MinimumRelief * (1 << scale);
            var position = PositionAt(index, scale);
            return high
                ? RelativeAt(index, scale) >= limit
                    && position >= Applied.PositionStrength
                : RelativeAt(index, scale) <= -limit
                    && position <= -Applied.PositionStrength;
        }

        private bool ProfileLand(int x, int z)
            => (uint)x < (uint)Width && (uint)z < (uint)Depth
                && _landUnits[z * Width + x] == _fullLandUnits;

        private bool TryCrest(WorldDerivedPlaneStore.Plane<float> smooth, int index, int scale, out byte bearing)
        {
            bearing = byte.MaxValue;
            var x = index % Width;
            var z = index / Width;
            if (!ProfileLand(x, z)) return false;
            var height = (double)smooth.At(index);
            var outerLimit = Applied.MinimumRelief * (scale == 0 ? 0.5d : 1d);
            var innerLimit = outerLimit * 0.5d;

            for (byte b = 0; b < CREST_DX.Length; b++)
            {
                var dx = CREST_DX[b];
                var dz = CREST_DZ[b];
                var diagonal = dx != 0 && dz != 0;
                var outer = (diagonal ? (scale == 0 ? 96 : 352)
                    : (scale == 0 ? 128 : 512)) / CellSize;
                var inner = (diagonal ? (scale == 0 ? 32 : 192)
                    : (scale == 0 ? 64 : 256)) / CellSize;
                var valid = true;
                for (var sign = -1; sign <= 1 && valid; sign += 2)
                {
                    var sx = dx * sign;
                    var sz = dz * sign;
                    for (var step = 1; step <= outer; step++)
                    {
                        var xx = x + sx * step;
                        var zz = z + sz * step;
                        if (!ProfileLand(xx, zz) || diagonal
                            && (!ProfileLand(xx - sx, zz) || !ProfileLand(xx, zz - sz)))
                        {
                            valid = false;
                            break;
                        }
                    }
                    if (!valid) break;
                    var innerDrop = height - smooth.At((z + sz * inner) * Width + x + sx * inner);
                    var outerDrop = height - smooth.At((z + sz * outer) * Width + x + sx * outer);
                    valid = innerDrop >= innerLimit && outerDrop >= outerLimit
                        && outerDrop >= innerDrop - 1d;
                }
                if (!valid) continue;
                bearing = b;
                return true;
            }
            return false;
        }

        private void ReadCell(int at, int origin, int stride, int k,
            float[] heights, byte[] types, int[] queue, byte[] visited,
            out float height, out float mean, out float relief)
        {
            var landUnits = 0;
            var landNodes = 0;
            var oceanUnits = 0;
            var first = -1;
            double sumH = 0d, sumX = 0d, sumZ = 0d, oceanX = 0d, oceanZ = 0d;
            var min = float.PositiveInfinity;
            var max = float.NegativeInfinity;
            ulong east = 0UL, north = 0UL, west = 0UL, south = 0UL;
            var side = k + 1;
            double inlandSum = 0d;
            var inlandContacts = 0;

            for (var j = 0; j <= k; j++)
            {
                for (var i = 0; i <= k; i++)
                {
                    var p = origin + j * stride + i;
                    var weight = (i == 0 || i == k ? 1 : 2) * (j == 0 || j == k ? 1 : 2);
                    var h = heights[p];
                    if (!float.IsFinite(h))
                        throw new InvalidDataException("Nonfinite conditioned terrain height.");

                    if (types[p] == CoastlineConditionedFields.OCEAN)
                    {
                        oceanUnits += weight;
                        oceanX += weight * (double)i;
                        oceanZ += weight * (double)j;
                    }
                    if (types[p] != CoastlineConditionedFields.LAND) continue;
                    if (i > 0 && types[p - 1] == CoastlineConditionedFields.INLAND_WATER)
                    { inlandSum += h; inlandContacts++; }
                    if (i < k && types[p + 1] == CoastlineConditionedFields.INLAND_WATER)
                    { inlandSum += h; inlandContacts++; }
                    if (j > 0 && types[p - stride] == CoastlineConditionedFields.INLAND_WATER)
                    { inlandSum += h; inlandContacts++; }
                    if (j < k && types[p + stride] == CoastlineConditionedFields.INLAND_WATER)
                    { inlandSum += h; inlandContacts++; }

                    if (first < 0) first = j * side + i;
                    landNodes++;
                    landUnits += weight;
                    sumH += weight * (double)h;
                    sumX += weight * (double)i;
                    sumZ += weight * (double)j;
                    min = Math.Min(min, h);
                    max = Math.Max(max, h);
                    if (i == k) east |= 1UL << j;
                    if (j == k) north |= 1UL << i;
                    if (i == 0) west |= 1UL << j;
                    if (j == 0) south |= 1UL << i;
                }
            }

            _landUnits[at] = (ushort)landUnits;
            _oceanEvidence[at] = oceanUnits > 0 ? HAS_OCEAN : (byte)0;
            _inlandShoreHeight[at] = inlandContacts > 0
                ? (float)(inlandSum / inlandContacts) : float.NaN;
            TotalLandUnits += landUnits;
            var centre = k == 1
                ? (float)(((double)heights[origin] + heights[origin + 1]
                    + heights[origin + stride] + heights[origin + stride + 1]) * 0.25d)
                : heights[origin + (k / 2) * stride + k / 2];
            if (landUnits == 0)
            {
                height = centre;
                mean = relief = float.NaN;
                _classes[at] = (byte)Landform.Water;
                return;
            }

            var full = landUnits == _fullLandUnits;
            mean = (float)(sumH / landUnits);
            height = full ? centre : mean;
            relief = (float)((double)max - min);
            _classes[at] = (byte)Landform.Uncertain;
            if (!full)
            {
                _centroidMomentX[at] = checked((short)(sumX - landUnits * (double)(k / 2)));
                _centroidMomentZ[at] = checked((short)(sumZ - landUnits * (double)(k / 2)));
            }
            if (oceanUnits > 0)
            {
                var dx = oceanX / oceanUnits - sumX / landUnits;
                var dz = oceanZ / oceanUnits - sumZ / landUnits;
                var direction = (byte)((dx > 0d ? 1 : dx < 0d ? 4 : 0)
                    | (dz > 0d ? 2 : dz < 0d ? 8 : 0));
                _oceanEvidence[at] = (byte)(HAS_OCEAN | (direction << 1));
            }

            if (full) FullCells++;
            else PartialCells++;
            if (!full && !ConnectedFootprint(origin, stride, side, first,
                    landNodes, types, queue, visited))
            {
                DisconnectedCells++;
                DisconnectedAreaUnits += landUnits;
                return;
            }

            byte faces = 0;
            if ((east & (east >> 1)) != 0UL) faces |= 1;
            if ((north & (north >> 1)) != 0UL) faces |= 2;
            if ((west & (west >> 1)) != 0UL) faces |= 4;
            if ((south & (south >> 1)) != 0UL) faces |= 8;
            _landConnectivity[at] = (byte)(CONNECTED_LAND | faces
                | (_landConnectivity[at] & CREST_HIGH_MASK));
        }

        private static bool ConnectedFootprint(int origin, int stride, int side, int first,
            int landNodes, byte[] types, int[] queue, byte[] visited)
        {
            Array.Clear(visited, 0, visited.Length);
            var head = 0;
            var tail = 0;
            visited[first] = 1;
            queue[tail++] = first;
            while (head < tail)
            {
                var i = queue[head++];
                var x = i % side;
                var z = i / side;
                void Add(int j)
                {
                    if (visited[j] != 0
                        || types[origin + j / side * stride + j % side] != CoastlineConditionedFields.LAND)
                        return;
                    visited[j] = 1;
                    queue[tail++] = j;
                }
                if (x + 1 < side) Add(i + 1);
                if (z + 1 < side) Add(i + side);
                if (x > 0) Add(i - 1);
                if (z > 0) Add(i - side);
            }
            return tail == landNodes;
        }

        internal bool CanConnect(int i, int j, int direction)
        {
            if ((_landConnectivity[i] & CONNECTED_LAND) == 0
                || (_landConnectivity[j] & CONNECTED_LAND) == 0) return false;
            var opposite = direction switch
            {
                0 => 2,
                1 => 3,
                2 => 0,
                3 => 1,
                _ => throw new ArgumentOutOfRangeException(nameof(direction))
            };
            return (_landConnectivity[i] & (1 << direction)) != 0
                && (_landConnectivity[j] & (1 << opposite)) != 0;
        }

        private static int LowerBound(int[] indices, int value)
        {
            var lo = 0;
            var hi = indices.Length;
            while (lo < hi)
            {
                var mid = lo + (hi - lo) / 2;
                if (indices[mid] < value) lo = mid + 1;
                else hi = mid;
            }
            return lo;
        }

        private void CapturePreviewLand(byte[] types, int stride, int sx, int sz,
            int intervalsX, int intervalsZ, int[] px, int[] pz)
        {
            var g = Input.Grid;
            var endX = sx + intervalsX;
            var endZ = sz + intervalsZ;
            var x0 = LowerBound(px, sx);
            var z0 = LowerBound(pz, sz);
            var x1 = LowerBound(px, endX == g.Width - 1 ? g.Width : endX);
            var z1 = LowerBound(pz, endZ == g.Depth - 1 ? g.Depth : endZ);
            for (var z = z0; z < z1; z++)
            {
                for (var x = x0; x < x1; x++)
                {
                    var local = (pz[z] - sz) * stride + px[x] - sx;
                    _previewLand[z * px.Length + x] =
                        types[local] == CoastlineConditionedFields.LAND ? (byte)1 : (byte)0;
                }
            }
        }

        internal Region[] LabelRegions(byte[] classes, int width, int depth,
            int[] labels, Queue<int> queue, double progressStart, double progressEnd,
            out int[] counts, out int[] largest, out long[] areaUnits, out long[] largestAreaUnits)
        {
            var kinds = (int)Landform.CoastalLowland + 1;
            counts = new int[kinds];
            largest = new int[kinds];
            areaUnits = new long[kinds];
            largestAreaUnits = new long[kinds];
            var regions = new List<Region>();
            var n = classes.Length;
            queue.Clear();

            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0)
                    Progress("Label landform regions",
                        progressStart + (progressEnd - progressStart) * i / n);
                var kind = classes[i];
                counts[kind]++;
                areaUnits[kind] += _landUnits[i];
                if (!Land(i) || labels[i] != 0) continue;
                if (regions.Count >= MAX_REGIONS)
                    throw new InvalidDataException("Landform region limit exceeded.");

                var id = regions.Count + 1;
                var head = 0;
                var cells = 1;
                queue.Enqueue(i);
                labels[i] = id;
                var minX = width;
                var minZ = depth;
                var maxX = 0;
                var maxZ = 0;
                var min = float.PositiveInfinity;
                var max = float.NegativeInfinity;
                long units = 0;

                while (queue.Count > 0)
                {
                    if ((head & 65535) == 0)
                        Progress("Label landform regions",
                            progressStart + (progressEnd - progressStart) * i / n);
                    var j = queue.Dequeue();
                    head++;
                    var x = j % width;
                    var z = j / width;
                    units += _landUnits[j];
                    minX = Math.Min(minX, x);
                    maxX = Math.Max(maxX, x);
                    minZ = Math.Min(minZ, z);
                    maxZ = Math.Max(maxZ, z);
                    min = Math.Min(min, _heightPlane.At(j));
                    max = Math.Max(max, _heightPlane.At(j));

                    void Add(int index, int direction)
                    {
                        if (labels[index] != 0 || classes[index] != kind
                            || !CanConnect(j, index, direction)) return;
                        labels[index] = id;
                        queue.Enqueue(index);
                        cells++;
                    }
                    if (x + 1 < width) Add(j + 1, 0);
                    if (z + 1 < depth) Add(j + width, 1);
                    if (x > 0) Add(j - 1, 2);
                    if (z > 0) Add(j - width, 3);
                }

                largest[kind] = Math.Max(largest[kind], cells);
                largestAreaUnits[kind] = Math.Max(largestAreaUnits[kind], units);
                regions.Add(new Region(id, (Landform)kind, cells,
                    minX, minZ, maxX, maxZ, min, max, units));
            }
            return regions.ToArray();
        }
        internal static TerrainMorphology Build(LocalConditionedFields input, Settings settings,
            WorldPipelineCheckpoints.DerivedScratch scratch, out Color32[][] pixels)
        {
            if (!double.IsFinite(settings.GentleDegrees) || settings.GentleDegrees < 3 || settings.GentleDegrees > 15
                || !double.IsFinite(settings.SteepDegrees) || settings.SteepDegrees < 16 || settings.SteepDegrees > 45
                || !double.IsFinite(settings.PositionStrength) || settings.PositionStrength < 0.3 || settings.PositionStrength > 1.2
                || !double.IsFinite(settings.MinimumRelief) || settings.MinimumRelief < 2 || settings.MinimumRelief > 32)
                throw new ArgumentOutOfRangeException(nameof(settings));
            var g = input.Grid; var error = AdmissionError(g); if (error != null) throw new InvalidOperationException(error);
            if (scratch == null) throw new ArgumentNullException(nameof(scratch));
            var watch = Stopwatch.StartNew(); var k = AnalysisCellSize(g) / g.Spacing;
            var data = new TerrainMorphology(input, settings, (g.Width - 1) / k, (g.Depth - 1) / k);
            var w = data.Width; var d = data.Depth; var n = w * d; var tilesX = (w + 31) / 32; var tilesZ = (d + 31) / 32;
            var store = new WorldDerivedPlaneStore(scratch.DirectoryPath);
            try
            {
                CreateTerrainPlanes(store, n, out data._heightPlane, out data._meanPlane, out data._reliefPlane, out data._slopePlane);
                CreateScalePlanes(store, n, out data._relativePlanes, out data._deviationPlanes, out data._supportPlanes);
                var smooth = store.CreatePlane<float>("smooth", n);
                data._planeStore = store;
                float[] heights = null; byte[] types = null;
                var nativeQueue = new int[(k + 1) * (k + 1)];
                var nativeVisited = new byte[nativeQueue.Length];
                var heightRow = new float[32]; var meanRow = new float[32]; var reliefRow = new float[32];
                var px = new int[g.PreviewWidth];
                var pz = new int[g.PreviewDepth];
                for (var i = 0; i < px.Length; i++)
                    px[i] = DrainageFields.MapIndex(i, px.Length, g.Width);
                for (var i = 0; i < pz.Length; i++)
                    pz[i] = DrainageFields.MapIndex(i, pz.Length, g.Depth);

                for (var tz = 0; tz < tilesZ; tz++) for (var tx = 0; tx < tilesX; tx++)
                {
                    Progress("Read conditioned terrain", 0.20d * ((long)tz * tilesX + tx) / ((long)tilesX * tilesZ));
                    var x = tx * 32; var z = tz * 32; var tw = Math.Min(32, w - x); var td = Math.Min(32, d - z);
                    var rw = tw * k + 1; var rh = td * k + 1; var count = rw * rh;
                    if (heights == null || heights.Length != count) { heights = new float[count]; types = new byte[count]; }
                    g.ReadRegion(x * k, z * k, rw, rh, heights, types);
                    for (var row = 0; row < td; row++)
                    {
                        for (var col = 0; col < tw; col++)
                        {
                            var at = (z + row) * w + x + col;
                            var origin = row * k * rw + col * k;
                            data.ReadCell(at, origin, rw, k, heights, types, nativeQueue, nativeVisited,
                                out heightRow[col], out meanRow[col], out reliefRow[col]);
                        }
                        var startIndex = (z + row) * w + x;
                        data._heightPlane.WriteFrom(startIndex, heightRow, 0, tw);
                        data._meanPlane.WriteFrom(startIndex, meanRow, 0, tw);
                        data._reliefPlane.WriteFrom(startIndex, reliefRow, 0, tw);
                    }
                    data.CapturePreviewLand(types, rw, x * k, z * k, tw * k, td * k, px, pz);
                }
                data.Window(SMOOTHING_METRES / data.CellSize, smooth, -1, 0.20d, 0.32d);
                for (var s = 0; s < 4; s++)
                    data.Window(RADII_METRES[s] / data.CellSize,
                        smooth, s, 0.32d + 0.10d * s, 0.42d + 0.10d * s);

                for (var i = 0; i < n; i++)
                {
                    if ((i & 65535) == 0)
                        Progress("Classify landforms and verify crests", 0.72d + 0.08d * i / n);
                    if (!data.Land(i)) continue;
                    var nearLow = data.Evidence(i, 0, false) || data.Evidence(i, 1, false);
                    var nearHigh = data.Evidence(i, 0, true) || data.Evidence(i, 1, true);
                    var broadLow = data.Evidence(i, 2, false) || data.Evidence(i, 3, false);
                    var broadHigh = data.Evidence(i, 2, true) || data.Evidence(i, 3, true);
                    var slope = data._slopePlane.At(i);
                    var gentle = slope <= settings.GentleDegrees;
                    Landform kind;

                    if (!float.IsFinite(slope) || !(data.ScaleValid(i, 0) || data.ScaleValid(i, 1))
                        || !(data.ScaleValid(i, 2) || data.ScaleValid(i, 3)))
                    {
                        kind = Landform.Uncertain;
                    }
                    else
                    {
                        for (byte s = 0; s < 2; s++)
                        {
                            if (!data.Evidence(i, s, true)
                                || !data.TryCrest(smooth, i, s, out var bearing)) continue;
                            data.SetCrest(i, (byte)((s << 2) | bearing));
                            break;
                        }

                        if (data.CrestAt(i) != byte.MaxValue)
                            kind = Landform.RidgeOrSummit;
                        else if (slope >= settings.SteepDegrees)
                            kind = Landform.SteepSlope;
                        else if (gentle)
                            kind = nearHigh || !nearLow && broadHigh && !broadLow ? Landform.ElevatedBench
                                : nearLow || broadLow ? Landform.ValleyLowland : Landform.Plain;
                        else if (nearLow || broadLow)
                            kind = Landform.ValleySide;
                        else
                            kind = Landform.RollingSlope;
                    }
                    data._classes[i] = (byte)kind;
                }

                data._regions = data.LabelRegions(data._classes, w, d,
                    data._labels, new Queue<int>(Math.Min(n, 4096)), 0.80d, 0.94d,
                    out var counts, out var largest, out var areaUnits, out var largestAreaUnits);
                data._counts = counts;
                data._largest = largest;
                data._classAreaUnits = areaUnits;
                data._largestAreaUnits = largestAreaUnits;
                pixels = data.MakePreviews();
                data.Seconds = watch.Elapsed.TotalSeconds;
                store.Flush();
                data._planeScratch = scratch;
                store = null;
                return data;
            }
            finally { store?.Dispose(); }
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
        internal bool IsPreviewLand(int p) => _previewLand[p] != 0;

        internal int PreviewCell(int x, int z)
        {
            var g = Input.Grid;
            var k = CellSize / g.Spacing;
            var gx = DrainageFields.MapIndex(x, g.PreviewWidth, g.Width);
            var gz = DrainageFields.MapIndex(z, g.PreviewDepth, g.Depth);
            return Math.Min(Depth - 1, gz / k) * Width + Math.Min(Width - 1, gx / k);
        }

        internal Color32[] RenderLandforms(byte[] classes)
        {
            var g = Input.Grid;
            var pw = g.PreviewWidth;
            var pd = g.PreviewDepth;
            var pixels = new Color32[pw * pd];
            for (var z = 0; z < pd; z++)
            {
                if ((z & 31) == 0) Progress("Render landforms", 0.94d + 0.01d * z / pd);
                for (var x = 0; x < pw; x++)
                {
                    var p = z * pw + x;
                    if (IsPreviewLand(p))
                        pixels[p] = LandformColour(classes[PreviewCell(x, z)]);
                }
            }
            return pixels;
        }
        private Color32[][] MakePreviews()
        {
            var grid = Input.Grid; var pw = grid.PreviewWidth; var pd = grid.PreviewDepth;
            var pixels = new Color32[6][]; pixels[0] = RenderLandforms(_classes);
            for (var i = 1; i < pixels.Length; i++) pixels[i] = new Color32[pw * pd];
            var green = new Color32(82,178,132,200); var yellow = new Color32(231,203,111,200);
            var orange = new Color32(205,113,72,200); var purple = new Color32(132,94,160,210);
            var blue = new Color32(62,135,205,205); var neutral = new Color32(201,202,183,120); var violet = new Color32(151,83,166,205); var grey = new Color32(150,150,150,190);
            for (var z = 0; z < pd; z++)
            {
                if ((z & 31) == 0) Progress("Render morphology", 0.95d + 0.03d * z / pd);
                for (var x = 0; x < pw; x++)
                {
                    var p = z * pw + x;
                    if (!IsPreviewLand(p)) continue;
                    var i = PreviewCell(x, z);
                    var slope = _slopePlane.At(i);
                    pixels[1][p] = !float.IsFinite(slope) ? grey : slope >= 45f ? purple : slope <= Applied.GentleDegrees ? Color32.Lerp(green, yellow, (float)(slope / Applied.GentleDegrees))
                        : slope <= Applied.SteepDegrees ? Color32.Lerp(yellow, orange, (float)((slope - Applied.GentleDegrees) / (Applied.SteepDegrees - Applied.GentleDegrees)))
                        : Color32.Lerp(orange, purple, (float)((slope - Applied.SteepDegrees) / (45d - Applied.SteepDegrees)));
                    for (var s = 0; s < 4; s++)
                    {
                        var v = PositionAt(i, s); pixels[s + 2][p] = !float.IsFinite(v) ? grey
                            : v <= 0f ? Color32.Lerp(blue, neutral, (v + 2f) / 2f) : Color32.Lerp(neutral, violet, v / 2f);
                    }
                }
            }
            return pixels;
        }
    }
}
