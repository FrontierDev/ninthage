using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    internal sealed class CoastalMorphology
    {
        private const int WIDTH_INCREMENT_METRES = 32;
        internal readonly struct Settings
        {
            internal readonly int Sandy, Sheltered, Rocky, Inland;
            internal Settings(int sandy, int sheltered, int rocky, int inland)
            { Sandy = sandy; Sheltered = sheltered; Rocky = rocky; Inland = inland; }
            internal bool Valid => ValidWidth(Sandy) && ValidWidth(Sheltered)
                && ValidWidth(Rocky) && ValidWidth(Inland);
            private static bool ValidWidth(int width) => width >= WIDTH_INCREMENT_METRES && width <= 2048
                && width % WIDTH_INCREMENT_METRES == 0;
            internal int Width(byte kind) => kind switch
            { 1 => Sandy, 2 => Rocky, 4 => Sheltered, 6 => Inland, _ => 0 };
        }
        internal static readonly Settings DEFAULT_SETTINGS = new(256, 512, 64, 256);
        internal const byte INLAND_TARGET = 6;
        internal Settings Applied { get; private set; }
        private int[] _targetSeed;
        private ushort[] _targetSteps;
        internal int TargetSeedAt(int i) => _targetSeed[i] - 1;
        internal int TargetDistanceAt(int i) => _targetSteps[i] * Base.CellSize;
        internal byte TargetKindAt(int i)
        {
            var seed = TargetSeedAt(i);
            if (seed < 0) return 255;
            return !HasFrontage(_shoreEvidence, seed) ? INLAND_TARGET : _kind[seed];
        }
        internal bool GentleTargetAt(int i) => TargetKindAt(i) is 1 or 4 or INLAND_TARGET;
        internal float TargetDatumAt(int i)
        {
            var seed = TargetSeedAt(i);
            return seed < 0 ? float.NaN : TargetKindAt(i) == INLAND_TARGET
                ? Base.InlandShoreHeightAt(seed) : Coast.Applied.Sea;
        }
        private readonly long[] _targetAreaUnits = new long[7];
        internal long TargetAreaUnits(byte kind) => _targetAreaUnits[kind];

        internal readonly struct Cell
        {
            internal readonly TerrainMorphology.Landform Kind;
            internal readonly int CrossingIndex, RegionID, MouthIndex, MouthFrontage, MouthCrossingIndex;
            internal readonly byte CoastKind;
            internal readonly bool Frontage;
            internal readonly uint MouthAreaUnits;
            internal Cell(TerrainMorphology.Landform kind, int crossing, byte coastKind, bool frontage, int region,
                int mouth, uint area, int mouthFrontage, int mouthCrossing)
            { Kind = kind; CrossingIndex = crossing; CoastKind = coastKind; Frontage = frontage; RegionID = region;
                MouthIndex = mouth; MouthAreaUnits = area; MouthFrontage = mouthFrontage; MouthCrossingIndex = mouthCrossing; }
        }
        private readonly struct Crossing
        {
            internal readonly int Bin, ID;
            internal readonly double X, Z;
            internal readonly byte Kind;
            internal Crossing(int bin, int id, double x, double z, byte kind) { Bin = bin; ID = id; X = x; Z = z; Kind = kind; }
        }
        internal enum InlandShoreKind : byte { None, Gentle, Sheltered, SteepOrUnresolved }
        private const byte FRONTAGE_MASK = 0x01, INLAND_KIND_MASK = 0x06, MOUTH_TYPE_MASK = 0x78;
        private const int INLAND_KIND_SHIFT = 1, MOUTH_TYPE_SHIFT = 3;
        private readonly float[] _inlandDatum;
        private readonly byte[] _shoreEvidence;
        private static bool HasFrontage(byte[] data, int i) => (data[i] & FRONTAGE_MASK) != 0;
        private static InlandShoreKind InlandKindAt(byte[] data, int i) => (InlandShoreKind)((data[i] & INLAND_KIND_MASK) >> INLAND_KIND_SHIFT);
        private static byte MouthTypeAt(byte[] data, int i) => (byte)((data[i] & MOUTH_TYPE_MASK) >> MOUTH_TYPE_SHIFT);
        private static void SetFrontage(byte[] data, int i) => data[i] |= FRONTAGE_MASK;
        private static void SetInlandKind(byte[] data, int i, InlandShoreKind kind)
            => data[i] = (byte)((data[i] & ~INLAND_KIND_MASK) | ((byte)kind << INLAND_KIND_SHIFT));
        private static void SetMouthType(byte[] data, int i, byte type)
            => data[i] = (byte)((data[i] & ~MOUTH_TYPE_MASK) | (type << MOUTH_TYPE_SHIFT));
        internal float InlandDatumAt(int i) => _inlandDatum[i];
        internal InlandShoreKind InlandKindAt(int i) => InlandKindAt(_shoreEvidence, i);
        internal byte MouthTypeAt(int i) => MouthTypeAt(_shoreEvidence, i);
        internal int RawInlandOutlets { get; private set; }
        internal int InlandFrontageCells { get; private set; }
        internal int InlandMatchedMouthCells { get; private set; }
        internal long InlandLowlandUnits { get; private set; }

        private readonly byte[] _classes, _kind;
        private readonly int[] _labels, _crossing, _mouth, _mouthFrontage, _mouthCrossing;
        private readonly uint[] _mouthArea;
        private readonly TerrainMorphology.Region[] _regions;
        private readonly int[] _counts;
        private readonly long[] _classAreaUnits, _largestAreaUnits;
        internal long SandyAreaUnits { get; private set; }
        internal long ShelteredAreaUnits { get; private set; }
        internal long ClassAreaUnits(TerrainMorphology.Landform kind) => _classAreaUnits[(int)kind];
        internal long LargestAreaUnits(TerrainMorphology.Landform kind) => _largestAreaUnits[(int)kind];

        internal TerrainMorphology Base { get; }
        internal CoastlineConditionedFields Coast { get; }
        internal CoastlineProfiles Profiles { get; }
        internal int RegionCount => _regions.Length;
        internal int RawOceanOutlets { get; private set; }
        internal int MouthCells { get; private set; }
        internal int MatchedMouthCells { get; private set; }
        internal int UnmatchedFrontageCells { get; private set; }
        internal int SandyCells { get; private set; }
        internal int ShelteredCells { get; private set; }
        internal int FrontageCells { get; private set; }
        internal double Seconds { get; private set; }
        internal long ResultBytes => 37L * _classes.Length + 48L * _regions.Length;
        private CoastalMorphology(TerrainMorphology source, CoastlineConditionedFields coast, CoastlineProfiles profiles,
            byte[] classes, byte[] shoreEvidence, byte[] kind, int[] labels, int[] crossing,
            int[] mouth, uint[] mouthArea, int[] mouthFrontage, int[] mouthCrossing, TerrainMorphology.Region[] regions, int[] counts, long[] areaUnits, long[] largestAreaUnits, float[] inlandDatum)
        { Base = source; Coast = coast; Profiles = profiles; _classes = classes; _shoreEvidence = shoreEvidence; _kind = kind; _labels = labels;
            _crossing = crossing; _mouth = mouth; _mouthArea = mouthArea;
            _mouthFrontage = mouthFrontage; _mouthCrossing = mouthCrossing; _regions = regions; _counts = counts; _classAreaUnits = areaUnits; _largestAreaUnits = largestAreaUnits; _inlandDatum = inlandDatum; }
        internal void WriteCheckpoint(BinaryWriter writer, Color32[][] pixels)
        {
            writer.Write(Base.Width); writer.Write(Base.Depth);
            writer.Write(Applied.Sandy); writer.Write(Applied.Sheltered); writer.Write(Applied.Rocky); writer.Write(Applied.Inland);
            WorldPipelineCheckpoints.WritePlane(writer, _classes);
            WorldPipelineCheckpoints.WritePlane(writer, _shoreEvidence);
            WorldPipelineCheckpoints.WritePlane(writer, _kind);
            WorldPipelineCheckpoints.WritePlane(writer, _labels);
            WorldPipelineCheckpoints.WritePlane(writer, _crossing);
            WorldPipelineCheckpoints.WritePlane(writer, _mouth);
            WorldPipelineCheckpoints.WritePlane(writer, _mouthArea);
            WorldPipelineCheckpoints.WritePlane(writer, _mouthFrontage);
            WorldPipelineCheckpoints.WritePlane(writer, _mouthCrossing);
            WorldPipelineCheckpoints.WritePlane(writer, _inlandDatum);
            WorldPipelineCheckpoints.WritePlane(writer, _targetSeed);
            WorldPipelineCheckpoints.WritePlane(writer, _targetSteps);
            TerrainMorphology.WriteRegions(writer, _regions);
            WorldPipelineCheckpoints.WritePlane(writer, _counts);
            WorldPipelineCheckpoints.WritePlane(writer, _classAreaUnits);
            WorldPipelineCheckpoints.WritePlane(writer, _largestAreaUnits);
            writer.Write(RawInlandOutlets);
            writer.Write(InlandFrontageCells);
            writer.Write(InlandMatchedMouthCells);
            writer.Write(InlandLowlandUnits);
            writer.Write(SandyAreaUnits);
            writer.Write(ShelteredAreaUnits);
            writer.Write(RawOceanOutlets);
            writer.Write(MouthCells);
            writer.Write(MatchedMouthCells);
            writer.Write(UnmatchedFrontageCells);
            writer.Write(SandyCells);
            writer.Write(ShelteredCells);
            writer.Write(FrontageCells);
            writer.Write(Seconds);
            var g = Base.Input.Grid;
            WorldPipelineCheckpoints.WritePreviews(writer, pixels, g.PreviewWidth, g.PreviewDepth);
        }

        internal static CoastalMorphology ReadCheckpoint(TerrainMorphology source, CoastlineConditionedFields coast,
            CoastlineProfiles profiles, BinaryReader reader, out Color32[][] pixels)
        {
            if (reader.ReadInt32() != source.Width || reader.ReadInt32() != source.Depth)
                throw new InvalidDataException("Invalid coastal checkpoint dimensions.");
            var applied = new Settings(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32());
            if (!applied.Valid) throw new InvalidDataException("Invalid coastal checkpoint settings.");
            var n = checked(source.Width * source.Depth);
            var classes = WorldPipelineCheckpoints.ReadNewPlane<byte>(reader, n);
            var shoreEvidence = WorldPipelineCheckpoints.ReadNewPlane<byte>(reader, n);
            var kind = WorldPipelineCheckpoints.ReadNewPlane<byte>(reader, n);
            var labels = WorldPipelineCheckpoints.ReadNewPlane<int>(reader, n);
            var crossing = WorldPipelineCheckpoints.ReadNewPlane<int>(reader, n);
            var mouth = WorldPipelineCheckpoints.ReadNewPlane<int>(reader, n);
            var mouthArea = WorldPipelineCheckpoints.ReadNewPlane<uint>(reader, n);
            var mouthFrontage = WorldPipelineCheckpoints.ReadNewPlane<int>(reader, n);
            var mouthCrossing = WorldPipelineCheckpoints.ReadNewPlane<int>(reader, n);
            var inlandDatum = WorldPipelineCheckpoints.ReadNewPlane<float>(reader, n);
            var targetSeed = WorldPipelineCheckpoints.ReadNewPlane<int>(reader, n);
            var targetSteps = WorldPipelineCheckpoints.ReadNewPlane<ushort>(reader, n);
            var regions = TerrainMorphology.ReadRegions(reader, source.Width, source.Depth);
            var kinds = (int)TerrainMorphology.Landform.CoastalLowland + 1;
            var counts = WorldPipelineCheckpoints.ReadNewPlane<int>(reader, kinds);
            var area = WorldPipelineCheckpoints.ReadNewPlane<long>(reader, kinds);
            var largest = WorldPipelineCheckpoints.ReadNewPlane<long>(reader, kinds);
            var result = new CoastalMorphology(source, coast, profiles, classes, shoreEvidence, kind, labels, crossing,
                mouth, mouthArea, mouthFrontage, mouthCrossing, regions, counts, area, largest,
                inlandDatum)
            { Applied = applied, _targetSeed = targetSeed, _targetSteps = targetSteps };
            result.RawInlandOutlets = reader.ReadInt32();
            result.InlandFrontageCells = reader.ReadInt32();
            result.InlandMatchedMouthCells = reader.ReadInt32();
            result.InlandLowlandUnits = reader.ReadInt64();
            result.SandyAreaUnits = reader.ReadInt64();
            result.ShelteredAreaUnits = reader.ReadInt64();
            result.RawOceanOutlets = reader.ReadInt32();
            result.MouthCells = reader.ReadInt32();
            result.MatchedMouthCells = reader.ReadInt32();
            result.UnmatchedFrontageCells = reader.ReadInt32();
            result.SandyCells = reader.ReadInt32();
            result.ShelteredCells = reader.ReadInt32();
            result.FrontageCells = reader.ReadInt32();
            result.Seconds = reader.ReadDouble();
            for (var i = 0; i < n; i++)
                if (classes[i] >= kinds || labels[i] < 0 || labels[i] > regions.Length || (shoreEvidence[i] & 0x80) != 0
                    || (MouthTypeAt(shoreEvidence, i) != 0 && MouthTypeAt(shoreEvidence, i) != DrainageFields.OCEAN_OUTLET
                        && MouthTypeAt(shoreEvidence, i) != DrainageFields.LAKE_OUTLET)
                    || (mouth[i] == 0) != (MouthTypeAt(shoreEvidence, i) == 0)
                    || crossing[i] < 0 || crossing[i] > profiles.CrossingCount
                    || mouthCrossing[i] < 0 || mouthCrossing[i] > profiles.CrossingCount
                    || mouth[i] < 0 || mouth[i] > source.Input.Grid.SampleCount
                    || mouthFrontage[i] < 0 || mouthFrontage[i] > n)
                    throw new InvalidDataException("Invalid coastal checkpoint cell.");
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Validate coastal target belts", .90d);
                var seed = targetSeed[i] - 1;
                if (seed < -1 || seed >= n || (seed < 0) != (targetSteps[i] == 0))
                    throw new InvalidDataException("Invalid coastal target reference.");
                if (seed < 0)
                {
                    if (classes[i] == (byte)TerrainMorphology.Landform.CoastalLowland)
                        throw new InvalidDataException("Observed lowland has no coastal target.");
                    continue;
                }
                var type = result.TargetKindAt(i);
                var cell = source.GetCell(i); var origin = source.GetCell(seed);
                if (applied.Width(type) == 0 || targetSteps[i] > applied.Width(type) / source.CellSize
                    || !cell.HasConnectedLand || cell.LandUnits == 0 || !origin.HasConnectedLand || origin.LandUnits == 0
                    || targetSeed[seed] != seed + 1 || targetSteps[seed] != 1
                    || HasFrontage(shoreEvidence, i) && kind[i] != type
                    || !HasFrontage(shoreEvidence, i) && float.IsFinite(source.InlandShoreHeightAt(i)) && type != INLAND_TARGET
                    || (!HasFrontage(shoreEvidence, seed) && !float.IsFinite(source.InlandShoreHeightAt(seed))))
                    throw new InvalidDataException("Invalid coastal target belt.");
                if (classes[i] == (byte)TerrainMorphology.Landform.CoastalLowland
                    && (type == 2 || type == INLAND_TARGET && (HasFrontage(shoreEvidence, i) || crossing[i] != 0
                        || InlandKindAt(shoreEvidence, i) == InlandShoreKind.SteepOrUnresolved || InlandKindAt(shoreEvidence, i) == InlandShoreKind.None)
                        || type != INLAND_TARGET && (HasFrontage(shoreEvidence, i) && kind[i] != type || crossing[i] == 0 || kind[i] != type)))
                    throw new InvalidDataException("Observed lowland does not match its target belt.");
                result._targetAreaUnits[type] += cell.LandUnits;
            }
            var g = source.Input.Grid;
            pixels = WorldPipelineCheckpoints.ReadPreviews(reader, g.PreviewWidth, g.PreviewDepth, 2);
            return result;
        }

        internal Cell GetCell(int index)
        {
            if ((uint)index >= (uint)_classes.Length) throw new ArgumentOutOfRangeException(nameof(index));
            return new Cell((TerrainMorphology.Landform)_classes[index], _crossing[index] - 1, _kind[index], HasFrontage(_shoreEvidence, index),
                _labels[index], _mouth[index] - 1, _mouthArea[index], _mouthFrontage[index] - 1, _mouthCrossing[index] - 1);
        }
        internal int GetFrontageCrossing(int index)
        {
            if ((uint)index >= (uint)_classes.Length)
                throw new ArgumentOutOfRangeException(nameof(index));
            return HasFrontage(_shoreEvidence, index) ? _crossing[index] - 1 : -1;
        }
        internal TerrainMorphology.Region GetRegion(int id)
        { if (id < 1 || id > _regions.Length) throw new ArgumentOutOfRangeException(nameof(id)); return _regions[id - 1]; }
        internal int Count(TerrainMorphology.Landform kind) => _counts[(int)kind];
        internal static long EstimatedWorkingBytes(TerrainMorphology source)
            => EstimatedWorkingBytes(source, 262144);
        internal static long EstimatedWorkingBytes(TerrainMorphology source, int crossingCount)
        {
            var g = source.Input.Grid; var n = (long)source.Width * source.Depth;
            return checked(112L * n + 64L * TerrainMorphology.MAX_REGIONS + 64L * crossingCount + 16L * g.PreviewWidth * g.PreviewDepth + 128L * 1024 * 1024);
        }
        internal static string AdmissionError(TerrainMorphology source, CoastlineConditionedFields coast, CoastlineProfiles profiles)
        {
            if (source == null || coast == null || profiles == null || !ReferenceEquals(coast.Source, profiles.Source)
                || coast.Plan == null || coast.Plan.Kinds.Length != profiles.CrossingCount || coast.Plan.Values.Length != profiles.CrossingCount
                || !float.IsFinite(coast.Applied.Sea)) return "Applied morphology and matching coastline plan are required.";
            var g = source.Input.Grid; var a = profiles.Source;
            if (Math.Abs(g.MinX - a.MinX) > 1e-6 || Math.Abs(g.MinZ - a.MinZ) > 1e-6
                || Math.Abs(g.Definition.Width - (a.Width - 1d) * a.SpacingX) > 1e-6
                || Math.Abs(g.Definition.Depth - (a.Depth - 1d) * a.SpacingZ) > 1e-6)
                return "Coastline and morphology world geometry differ.";
            var n = (long)source.Width * source.Depth;
            if (n < 1 || n > TerrainMorphology.MAX_CELLS || profiles.CrossingCount > 262144) return "Coastal analysis exceeds its limits.";
            var bytes = checked(EstimatedWorkingBytes(source, profiles.CrossingCount) + source.ResultBytes + 24L * g.PreviewWidth * g.PreviewDepth);
            var physical = (long)SystemInfo.systemMemorySize * 1024L * 1024L;
            return bytes > 4096L * 1024L * 1024L || physical > 0 && bytes > physical / 2 ? "Coastal analysis exceeds the working memory limit." : null;
        }
        private static void Progress(string message, double fraction)
        { if (EditorUtility.DisplayCancelableProgressBar("Coastal morphology", message, Mathf.Clamp01((float)fraction))) throw new OperationCanceledException("Coastal morphology canceled."); }
        private static int LowerBound(Crossing[] values, int bin)
        { var lo = 0; var hi = values.Length; while (lo < hi) { var mid = (lo + hi) / 2; if (values[mid].Bin < bin) lo = mid + 1; else hi = mid; } return lo; }
        private static int Nearest(Crossing[] crossings, int binsX, int binsZ, double minX, double minZ, double x, double z,
            double radius, int directionMask)
        {
            var left = Math.Max(0, (int)Math.Floor((x - radius - minX) / 128d));
            var right = Math.Min(binsX - 1, (int)Math.Floor((x + radius - minX) / 128d));
            var bottom = Math.Max(0, (int)Math.Floor((z - radius - minZ) / 128d));
            var top = Math.Min(binsZ - 1, (int)Math.Floor((z + radius - minZ) / 128d));
            var best = radius * radius; var id = -1;
            for (var bz = bottom; bz <= top; bz++) for (var bx = left; bx <= right; bx++)
            {
                var bin = bz * binsX + bx;
                for (var p = LowerBound(crossings, bin); p < crossings.Length && crossings[p].Bin == bin; p++)
                {
                    var c = crossings[p]; var dx = c.X - x; var dz = c.Z - z; var distance = dx * dx + dz * dz;
                    if (directionMask != 0 && !((directionMask & 1) != 0 && dx > 0 || (directionMask & 2) != 0 && dz > 0
                        || (directionMask & 4) != 0 && dx < 0 || (directionMask & 8) != 0 && dz < 0)) continue;
                    if (distance > best || distance == best && id >= 0 && c.ID >= id) continue;
                    best = distance; id = c.ID;
                }
            }
            return id;
        }
        private static bool Eligible(TerrainMorphology source, int index, byte kind, float sea)
        {
            var cell = source.GetCell(index);
            if (cell.LandUnits == 0 || !cell.HasConnectedLand) return false;
            if (cell.Kind != TerrainMorphology.Landform.ValleyLowland && cell.Kind != TerrainMorphology.Landform.Plain
                || cell.SlopeDegrees > source.Applied.GentleDegrees || cell.MeanHeight > sea + (kind == 4 ? 24d : 12d)) return false;
            for (var s = 0; s < 2; s++)
            {
                var v = source.GetScale(index, s);
                if (v.Valid && v.RelativeHeight >= source.Applied.MinimumRelief * (1 << s)
                    && v.Position >= source.Applied.PositionStrength) return false;
            }
            return true;
        }
        internal static CoastalMorphology Build(TerrainMorphology source, CoastlineConditionedFields coast, CoastlineProfiles profiles, Settings settings, out Color32[][] pixels)
        {
            if (!settings.Valid) throw new ArgumentOutOfRangeException(nameof(settings));
            var error = AdmissionError(source, coast, profiles);
            if (error == "Coastline and morphology world geometry differ.") throw new ArgumentException(error);
            if (error != null) throw new InvalidOperationException(error);
            var watch = Stopwatch.StartNew(); var g = source.Input.Grid; var w = source.Width; var d = source.Depth; var n = checked(w * d);
            var binsX = (int)Math.Ceiling(g.Definition.Width / 128d); var binsZ = (int)Math.Ceiling(g.Definition.Depth / 128d);
            var radius = Math.Max(64d, Math.Sqrt(profiles.Source.SpacingX * profiles.Source.SpacingX + profiles.Source.SpacingZ * profiles.Source.SpacingZ) + 32d);
            var crossings = new Crossing[profiles.CrossingCount]; var byID = new Crossing[crossings.Length];
            for (var i = 0; i < crossings.Length; i++)
            {
                if ((i & 65535) == 0) Progress("Index applied coast", 0.04d * i / Math.Max(1, crossings.Length));
                profiles.GetAppliedCrossing(coast.Plan, i, out var x, out var z, out var kind, out _);
                var bx = Math.Clamp((int)Math.Floor((x - g.MinX) / 128d), 0, binsX - 1);
                var bz = Math.Clamp((int)Math.Floor((z - g.MinZ) / 128d), 0, binsZ - 1);
                crossings[i] = byID[i] = new Crossing(bz * binsX + bx, i, x, z, kind);
            }
            Array.Sort(crossings, (a, b) => { var c = a.Bin.CompareTo(b.Bin); return c != 0 ? c : a.ID.CompareTo(b.ID); });
            var classes = new byte[n]; var shoreEvidence = new byte[n]; var kinds = new byte[n]; Array.Fill(kinds, (byte)255);
            var crossing = new int[n]; var mouth = new int[n]; var mouthArea = new uint[n];
            var mouthFrontage = new int[n]; var mouthCrossing = new int[n]; var labels = new int[n];
            var queue = new Queue<int>(Math.Min(n, 4096));
            var inlandDatum = new float[n];
            Array.Fill(inlandDatum, float.NaN);
            var frontageCount = 0; var unmatchedFrontage = 0;
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Register coastal frontage", 0.04d + 0.21d * i / n);
                var cell = source.GetCell(i);
                classes[i] = (byte)cell.Kind;
                if (cell.LandUnits == 0 || !cell.HasConnectedLand) continue;

                var x = i % w;
                var z = i / w;
                var mask = (int)cell.OceanDirectionMask;
                bool Ocean(int p) => source.GetCell(p).HasOcean;
                if (x + 1 < w && Ocean(i + 1)) mask |= 1;
                if (z + 1 < d && Ocean(i + w)) mask |= 2;
                if (x > 0 && Ocean(i - 1)) mask |= 4;
                if (z > 0 && Ocean(i - w)) mask |= 8;
                if (mask == 0 && !cell.HasOcean) continue;

                SetFrontage(shoreEvidence, i);
                frontageCount++;
                if (mask == 0)
                {
                    unmatchedFrontage++;
                    continue;
                }
                var found = Nearest(crossings, binsX, binsZ, g.MinX, g.MinZ,
                    cell.LandX, cell.LandZ, radius, mask);
                if (found < 0)
                {
                    unmatchedFrontage++;
                    continue;
                }
                crossing[i] = found + 1;
                kinds[i] = byID[found].Kind;
            }
            var targetSeed = new int[n];
            var targetSteps = new ushort[n];
            var observedSeed = mouthFrontage;
            var seen = new ushort[n];
            var owner = mouthCrossing;
            var inlandFrontage = 0;
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Register inland frontage", .25d);
                var datum = source.InlandShoreHeightAt(i);
                if (!float.IsFinite(datum)) continue;
                inlandFrontage++;
                inlandDatum[i] = datum;
                var b = source.GetCell(i);
                SetInlandKind(shoreEvidence, i, !b.HasConnectedLand || !float.IsFinite(b.SlopeDegrees)
                    || b.Kind == TerrainMorphology.Landform.RidgeOrSummit || b.SlopeDegrees > 10f
                    ? InlandShoreKind.SteepOrUnresolved
                    : b.SlopeDegrees <= 4f ? InlandShoreKind.Sheltered : InlandShoreKind.Gentle);
            }
            byte ShoreKind(int i) => HasFrontage(shoreEvidence, i) ? kinds[i]
                : float.IsFinite(source.InlandShoreHeightAt(i)) ? INLAND_TARGET : (byte)255;
            bool IsShore(int i) => HasFrontage(shoreEvidence, i)
                || float.IsFinite(source.InlandShoreHeightAt(i));
            bool ObservedEligible(int i, int seed, byte kind)
            {
                if (kind == 2) return false;
                if (kind != INLAND_TARGET) return Eligible(source, i, kind, coast.Applied.Sea);
                var observed = InlandKindAt(shoreEvidence, seed);
                if (observed == InlandShoreKind.SteepOrUnresolved) return false;
                return Eligible(source, i, observed == InlandShoreKind.Sheltered ? (byte)4 : (byte)1,
                    inlandDatum[seed]);
            }
            void March(byte kind, bool observed)
            {
                Array.Clear(seen, 0, n);
                queue.Clear();
                var head = 0;
                var maxSteps = settings.Width(kind) / source.CellSize;
                bool AssignedTarget(int i) => targetSeed[i] != 0 && ShoreKind(targetSeed[i] - 1) == kind;
                for (var i = 0; i < n; i++)
                {
                    if ((i & 65535) == 0) Progress("Seed bounded coastal belts", .30d);
                    if (!IsShore(i) || ShoreKind(i) != kind || !source.GetCell(i).HasConnectedLand
                        || source.GetCell(i).LandUnits == 0
                        || observed && (!AssignedTarget(i) || !ObservedEligible(i, i, kind))) continue;
                    seen[i] = 1; owner[i] = i; queue.Enqueue(i);
                }
                while (queue.Count > 0)
                {
                    if ((head & 65535) == 0) Progress("Grow bounded coastal belts", .39d);
                    var i = queue.Dequeue();
                    head++;
                    var seed = owner[i]; var steps = seen[i];
                    if (observed)
                    {
                        observedSeed[i] = seed + 1;
                    }
                    else if (targetSeed[i] == 0 || steps < targetSteps[i]
                        || steps == targetSteps[i] && seed + 1 < targetSeed[i])
                    {
                        targetSeed[i] = seed + 1;
                        targetSteps[i] = steps;
                    }
                    if (steps >= maxSteps) continue;
                    var x = i % w; var z = i / w;
                    void Add(int j, int dir)
                    {
                        if (seen[j] != 0 || IsShore(j) && ShoreKind(j) != kind
                            || !source.CanConnect(i, j, dir) || !source.GetCell(j).HasConnectedLand
                            || source.GetCell(j).LandUnits == 0
                            || observed && kind == INLAND_TARGET && float.IsFinite(source.InlandShoreHeightAt(j))
                                && InlandKindAt(shoreEvidence, j) == InlandShoreKind.SteepOrUnresolved
                            || observed && (!AssignedTarget(j) || !ObservedEligible(j, seed, kind))) return;
                        seen[j] = (ushort)(steps + 1); owner[j] = seed; queue.Enqueue(j);
                    }
                    if (x + 1 < w) Add(i + 1, 0);
                    if (z + 1 < d) Add(i + w, 1);
                    if (x > 0) Add(i - 1, 2);
                    if (z > 0) Add(i - w, 3);
                }
            }
            foreach (var kind in new byte[] { 1, 2, 4, INLAND_TARGET }) March(kind, false);
            foreach (var kind in new byte[] { 1, 4, INLAND_TARGET }) March(kind, true);
            Array.Clear(mouthCrossing, 0, n);
            var sandy = 0; var sheltered = 0;
            long sandyUnits = 0, shelteredUnits = 0, inlandUnits = 0;
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Publish observed coastal lowlands", .48d);
                var seed = observedSeed[i] - 1;
                if (seed < 0) continue;
                // Keep observed promotion inside the desired belt of the same type.
                var target = targetSeed[i] - 1;
                var kind = ShoreKind(seed);
                if (target < 0 || ShoreKind(target) != kind) continue;
                classes[i] = (byte)TerrainMorphology.Landform.CoastalLowland;
                var units = source.GetCell(i).LandUnits;
                if (kind == INLAND_TARGET)
                {
                    inlandUnits += units;
                    if (!float.IsFinite(source.InlandShoreHeightAt(i)))
                    {
                        inlandDatum[i] = inlandDatum[seed];
                        SetInlandKind(shoreEvidence, i, InlandKindAt(shoreEvidence, seed));
                    }
                }
                else
                {
                    if (!HasFrontage(shoreEvidence, i)) { crossing[i] = crossing[seed]; kinds[i] = kind; }
                    if (kind == 1) { sandy++; sandyUnits += units; }
                    else { sheltered++; shelteredUnits += units; }
                }
            }
            Array.Clear(mouthFrontage, 0, n);
            var block = ResampledHeightfields.BLOCK_SIZE; var total = (long)g.BlocksX * g.BlocksZ; byte[] dirs = null; uint[] areas = null; var raw = 0; var rawInland = 0; var occupied = 0;
            for (var bz = 0; bz < g.BlocksZ; bz++) for (var bx = 0; bx < g.BlocksX; bx++)
            {
                Progress("Scan ordinary shoreline outlets", 0.50d + 0.18d * ((long)bz * g.BlocksX + bx) / total);
                var bw = Math.Min(block, g.Width - bx * block); var bd = Math.Min(block, g.Depth - bz * block); var size = bw * bd;
                if (dirs == null || dirs.Length != size) { dirs = new byte[size]; areas = new uint[size]; }
                source.Input.After.ReadValleyBlock(bx, bz, dirs, areas);
                for (var j = 0; j < size; j++)
                {
                    var type = dirs[j];
                    if (type != DrainageFields.OCEAN_OUTLET && type != DrainageFields.LAKE_OUTLET) continue;
                    if (type == DrainageFields.OCEAN_OUTLET) raw++; else rawInland++;
                    var gx = bx * block + j % bw; var gz = bz * block + j / bw; var canonical = gz * g.Width + gx;
                    var cx = Math.Min(w - 1, gx * g.Spacing / source.CellSize);
                    var cz = Math.Min(d - 1, gz * g.Spacing / source.CellSize);
                    var at = cz * w + cx;
                    if (mouth[at] == 0) occupied++;
                    else if (areas[j] < mouthArea[at] || areas[j] == mouthArea[at] && canonical >= mouth[at] - 1) continue;
                    mouth[at] = canonical + 1; mouthArea[at] = areas[j]; SetMouthType(shoreEvidence, at, type);
                }
            }
            var matched = 0;
            var inlandMatched = 0;
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Associate shoreline outlets", 0.68d + 0.10d * i / n);
                if (mouth[i] == 0) continue;
                var index = mouth[i] - 1; var wx = g.MinX + index % g.Width * (double)g.Spacing; var wz = g.MinZ + index / g.Width * (double)g.Spacing;
                if (MouthTypeAt(shoreEvidence, i) == DrainageFields.LAKE_OUTLET)
                {
                    var inlandChosen = -1;
                    var inlandBest = double.PositiveInfinity;
                    var inlandX = i % w;
                    var inlandZ = i / w;
                    void ConsiderInland(int j, int dir)
                    {
                        if (j != i && !source.CanConnect(i, j, dir)) return;
                        if (!float.IsFinite(source.InlandShoreHeightAt(j))) return;
                        var b = source.GetCell(j);
                        if (!b.HasConnectedLand) return;
                        var dx = b.LandX - wx;
                        var dz = b.LandZ - wz;
                        var distance = dx * dx + dz * dz;
                        if (distance < inlandBest || distance == inlandBest && j < inlandChosen)
                        {
                            inlandChosen = j;
                            inlandBest = distance;
                        }
                    }
                    ConsiderInland(i, -1);
                    if (inlandX + 1 < w) ConsiderInland(i + 1, 0);
                    if (inlandZ + 1 < d) ConsiderInland(i + w, 1);
                    if (inlandX > 0) ConsiderInland(i - 1, 2);
                    if (inlandZ > 0) ConsiderInland(i - w, 3);
                    if (inlandChosen >= 0)
                    {
                        mouthFrontage[i] = inlandChosen + 1;
                        inlandMatched++;
                        matched++;
                    }
                    continue;
                }
                var id = Nearest(crossings, binsX, binsZ, g.MinX, g.MinZ, wx, wz, radius, 0); if (id < 0) continue;
                mouthCrossing[i] = id + 1;
                var mouthCell = source.GetCell(i);
                if (mouthCell.LandUnits == 0 || !mouthCell.HasConnectedLand) continue;
                var x = i % w;
                var z = i / w;
                var best = double.PositiveInfinity;
                var chosen = -1;
                void Consider(int j, int direction)
                {
                    if (j != i && !source.CanConnect(i, j, direction)) return;
                    var match = HasFrontage(shoreEvidence, j) ? crossing[j] - 1 : -1;
                    if (match < 0 || byID[match].Kind != byID[id].Kind) return;
                    var dx = byID[match].X - wx;
                    var dz = byID[match].Z - wz;
                    if (dx * dx + dz * dz > radius * radius) return;
                    var cell = source.GetCell(j);
                    dx = cell.LandX - wx;
                    dz = cell.LandZ - wz;
                    var distance = dx * dx + dz * dz;
                    if (distance < best || distance == best && j < chosen)
                    {
                        best = distance;
                        chosen = j;
                    }
                }
                if (HasFrontage(shoreEvidence, i)) Consider(i, -1);
                if (chosen < 0)
                {
                    if (x + 1 < w) Consider(i + 1, 0);
                    if (z + 1 < d) Consider(i + w, 1);
                    if (x > 0) Consider(i - 1, 2);
                    if (z > 0) Consider(i - w, 3);
                }
                if (chosen >= 0)
                {
                    mouthFrontage[i] = chosen + 1;
                    matched++;
                }
            }
            var regions = source.LabelRegions(classes, w, d, labels, queue,
                0.78d, 0.92d, out var counts, out _, out var areaUnits, out var largestAreaUnits);
            var result = new CoastalMorphology(source, coast, profiles, classes, shoreEvidence, kinds,
                labels, crossing, mouth, mouthArea, mouthFrontage, mouthCrossing,
                regions, counts, areaUnits, largestAreaUnits, inlandDatum)
            {
                Applied = settings,
                _targetSeed = targetSeed,
                _targetSteps = targetSteps,
                RawOceanOutlets = raw,
                RawInlandOutlets = rawInland,
                InlandFrontageCells = inlandFrontage,
                InlandMatchedMouthCells = inlandMatched,
                InlandLowlandUnits = inlandUnits,
                MouthCells = occupied,
                MatchedMouthCells = matched,
                UnmatchedFrontageCells = unmatchedFrontage,
                FrontageCells = frontageCount,
                SandyCells = sandy,
                ShelteredCells = sheltered,
                SandyAreaUnits = sandyUnits,
                ShelteredAreaUnits = shelteredUnits
            };
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Measure coastal target areas", .92d);
                if (targetSeed[i] != 0) result._targetAreaUnits[result.TargetKindAt(i)] += source.GetCell(i).LandUnits;
            }
            pixels = result.MakePreviews(); result.Seconds = watch.Elapsed.TotalSeconds; return result;
        }
        private Color32[][] MakePreviews()
        {
            var g = Base.Input.Grid; var pw = g.PreviewWidth; var pd = g.PreviewDepth;
            var pixels = new[] { Base.RenderLandforms(_classes), new Color32[pw * pd] };
            var bestArea = new uint[pw * pd]; var bestIndex = new int[pw * pd]; Array.Fill(bestIndex, int.MaxValue);
            for (var z = 0; z < pd; z++)
            {
                if ((z & 31) == 0) Progress("Render coastal context", 0.92d + 0.04d * z / pd);
                for (var x = 0; x < pw; x++)
                {
                    var p = z * pw + x;
                    if (!Base.IsPreviewLand(p)) continue;
                    var i = Base.PreviewCell(x, z);
                    if (!HasFrontage(_shoreEvidence, i) && _crossing[i] == 0 && InlandKindAt(i) != InlandShoreKind.None)
                    {
                        var kind = InlandKindAt(i);
                        if (_classes[i] == (byte)TerrainMorphology.Landform.CoastalLowland)
                            pixels[1][p] = new Color32(104, 173, 206, 205);
                        else if (float.IsFinite(Base.InlandShoreHeightAt(i)))
                            pixels[1][p] = kind == InlandShoreKind.SteepOrUnresolved
                                ? new Color32(160, 122, 102, 205) : new Color32(134, 184, 214, 205);
                    }
                    else if (_classes[i] == (byte)TerrainMorphology.Landform.CoastalLowland)
                        pixels[1][p] = _kind[i] == 4 ? new Color32(45,177,195,205) : new Color32(92,184,169,205);
                    else if (HasFrontage(_shoreEvidence, i))
                    {
                        if (_crossing[i] == 0) pixels[1][p] = new Color32(150,150,150,190);
                        else { var colour = CoastlineProfiles.KindColour(_kind[i]); colour.a = 200; pixels[1][p] = colour; }
                    }
                    if (_targetSeed[i] != 0 && _classes[i] != (byte)TerrainMorphology.Landform.CoastalLowland
                        && !HasFrontage(_shoreEvidence, i) && !float.IsFinite(Base.InlandShoreHeightAt(i)))
                        pixels[1][p] = TargetKindAt(i) switch
                        {
                            1 => new Color32(235, 186, 98, 220),
                            4 => new Color32(53, 122, 151, 220),
                            2 => new Color32(145, 145, 155, 220),
                            INLAND_TARGET => new Color32(193, 145, 231, 220),
                            _ => default
                        };
                }
            }
            for (var i = 0; i < _mouth.Length; i++)
            {
                if ((i & 65535) == 0) Progress("Render potential outlets", 0.96d + 0.02d * i / _mouth.Length);
                if (_mouth[i] == 0 || Base.Input.After.AreaSquareMetres(_mouthArea[i]) < 1000000d) continue;
                var index = _mouth[i] - 1; var x = index % g.Width; var z = index / g.Width;
                var px = DrainageFields.MapIndex(x, g.Width, pw); var pz = DrainageFields.MapIndex(z, g.Depth, pd); var p = pz * pw + px;
                if (!Base.IsPreviewLand(p)) continue;
                if (_mouthArea[i] < bestArea[p] || _mouthArea[i] == bestArea[p] && index >= bestIndex[p]) continue;
                bestArea[p] = _mouthArea[i]; bestIndex[p] = index; pixels[1][p] = new Color32(255,255,255,255);
            }
            return pixels;
        }
    }
}
