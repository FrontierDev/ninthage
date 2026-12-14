using System;
using System.Collections.Generic;
using System.IO;
using Stopwatch = System.Diagnostics.Stopwatch;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>Immutable, session-local sparse overlay over the canonical base grid.</summary>
    public sealed class FeatureConditionedHeightfields : IDisposable
    {
        private const byte LAND = CoastlineConditionedFields.LAND;
        private const double HEIGHT_TOLERANCE = 0.05d;
        private const double ANCHOR_TOLERANCE = 0.0001d;
        private const int MAX_SUMMITS = 256;
        private const long MAX_TOTAL_SAMPLES = 8388608L;
        private readonly string _directory;
        private readonly Patch[] _patches;
        private readonly double _checkpointSumSquares;
        private readonly SummitReport[] _reports;
        private bool _disposed, _retainedCheckpoint;

        private sealed class Group
        {
            internal RectInt Bounds;
            internal readonly List<TerrainFeatureDefinition> Summits = new();
        }

        private sealed class Patch
        {
            internal readonly RectInt Bounds;
            internal readonly string Path;

            internal Patch(RectInt bounds, string path)
            {
                Bounds = bounds;
                Path = path;
            }
        }

        private sealed class Metrics
        {
            internal long Allowed, Modified, Iterations, Payload;
            internal double SumSquares;
            internal bool UseGpu;
            internal double BuildSeconds, SolveSeconds, DiskSeconds;
            internal readonly GpuSummitSolver.Timings Gpu = new();
            internal readonly SummitConstraintSolver.Statistics Solver = new();
            internal float Min, Max, BaseSlope, ModifiedSlope, SlopeChange;
            internal float BaseCurvature, ModifiedCurvature, CurvatureChange;
        }

        public ResampledHeightfields Input { get; }
        public TerrainFeatureDocument Document { get; }
        public long Revision { get; }
        public int SummitCount => _reports.Length;
        public int PatchCount => _patches.Length;
        internal RectInt GetPatchBounds(int index) => _patches[index].Bounds;
        public long AllowedSamples { get; }
        public long ModifiedSamples { get; }
        public long Iterations { get; }
        public long ActiveSetPasses { get; }
        public long StrictPasses { get; }
        public long HierarchyBuilds { get; }
        public long PredictorChecks { get; }
        public long EarlyTransitions { get; }
        public long BoundAdditions { get; }
        public long BoundReleases { get; }
        public int MaxPassesPerGroup { get; }
        public int PeakActiveBounds { get; }
        public double WorstFinalResidualRatio { get; }
        public double WorstFinalProjectedGradient { get; }
        public bool UsedGpu { get; }
        public double BuildSeconds { get; }
        public double SolveSeconds { get; }
        public double DiskSeconds { get; }
        public double GpuUploadSeconds { get; }
        public double GpuBatchSeconds { get; }
        public double GpuCorrectionReadSeconds { get; }
        public long GpuRefinements { get; }
        public long GpuBatches { get; }
        public long GpuDispatches { get; }
        public long PayloadBytes { get; }
        public float MaxAbsCorrection { get; }
        public double RMSCorrection { get; }
        public double AllowedRMSCorrection { get; }
        public float MinElevation { get; }
        public float MaxElevation { get; }
        public float MaxBaseSlope { get; }
        public float MaxModifiedSlope { get; }
        public float MaxSlopeChange { get; }
        public float MaxAbsBaseCurvature { get; }
        public float MaxAbsModifiedCurvature { get; }
        public float MaxCurvatureChange { get; }

        private FeatureConditionedHeightfields(ResampledHeightfields input, TerrainFeatureDocument document,
            long revision, string directory, Patch[] patches, SummitReport[] reports, Metrics metrics,
            float maxCorrection)
        {
            Input = input;
            Document = document;
            Revision = revision;
            _directory = directory;
            _patches = patches;
            _reports = reports;
            AllowedSamples = metrics.Allowed;
            ModifiedSamples = metrics.Modified;
            Iterations = metrics.Iterations;
            ActiveSetPasses = metrics.Solver.ActiveSetPasses;
            StrictPasses = metrics.Solver.StrictPasses;
            HierarchyBuilds = metrics.Solver.HierarchyBuilds;
            PredictorChecks = metrics.Solver.PredictorChecks;
            EarlyTransitions = metrics.Solver.EarlyTransitions;
            BoundAdditions = metrics.Solver.BoundAdditions;
            BoundReleases = metrics.Solver.BoundReleases;
            MaxPassesPerGroup = metrics.Solver.MaxPassesPerGroup;
            PeakActiveBounds = metrics.Solver.PeakActiveBounds;
            WorstFinalResidualRatio = metrics.Solver.WorstFinalResidualRatio;
            WorstFinalProjectedGradient = metrics.Solver.WorstFinalProjectedGradient;
            UsedGpu = metrics.UseGpu;
            BuildSeconds = metrics.BuildSeconds;
            SolveSeconds = metrics.SolveSeconds;
            DiskSeconds = metrics.DiskSeconds;
            GpuUploadSeconds = metrics.Gpu.UploadSeconds;
            GpuBatchSeconds = metrics.Gpu.BatchSeconds;
            GpuCorrectionReadSeconds = metrics.Gpu.CorrectionReadSeconds;
            GpuRefinements = metrics.Gpu.Refinements;
            GpuBatches = metrics.Gpu.Batches;
            GpuDispatches = metrics.Gpu.Dispatches;
            PayloadBytes = metrics.Payload;
            MaxAbsCorrection = maxCorrection;
            _checkpointSumSquares = metrics.SumSquares;
            RMSCorrection = Math.Sqrt(metrics.SumSquares / input.SampleCount);
            AllowedRMSCorrection = metrics.Allowed == 0 ? 0d : Math.Sqrt(metrics.SumSquares / metrics.Allowed);
            MinElevation = metrics.Min;
            MaxElevation = metrics.Max;
            MaxBaseSlope = metrics.BaseSlope;
            MaxModifiedSlope = metrics.ModifiedSlope;
            MaxSlopeChange = metrics.SlopeChange;
            MaxAbsBaseCurvature = metrics.BaseCurvature;
            MaxAbsModifiedCurvature = metrics.ModifiedCurvature;
            MaxCurvatureChange = metrics.CurvatureChange;
        }

        internal void RetainCheckpoint() => _retainedCheckpoint = true;

        internal void WriteCheckpoint(BinaryWriter writer, double overviewSeconds)
        {
            writer.Write(Document.CheckpointFingerprint()); writer.Write(Revision); writer.Write(overviewSeconds);
            writer.Write(AllowedSamples); writer.Write(ModifiedSamples); writer.Write(Iterations); writer.Write(PayloadBytes); writer.Write(UsedGpu); writer.Write(BuildSeconds); writer.Write(SolveSeconds); writer.Write(DiskSeconds); writer.Write(GpuUploadSeconds); writer.Write(GpuBatchSeconds); writer.Write(GpuCorrectionReadSeconds); writer.Write(GpuRefinements); writer.Write(GpuBatches); writer.Write(GpuDispatches); writer.Write(MinElevation); writer.Write(MaxElevation); writer.Write(MaxBaseSlope); writer.Write(MaxModifiedSlope); writer.Write(MaxSlopeChange); writer.Write(MaxAbsBaseCurvature); writer.Write(MaxAbsModifiedCurvature); writer.Write(MaxCurvatureChange); writer.Write(MaxAbsCorrection); writer.Write(_checkpointSumSquares);
            writer.Write(ActiveSetPasses);
            writer.Write(StrictPasses);
            writer.Write(HierarchyBuilds);
            writer.Write(PredictorChecks);
            writer.Write(EarlyTransitions);
            writer.Write(BoundAdditions);
            writer.Write(BoundReleases);
            writer.Write(MaxPassesPerGroup);
            writer.Write(PeakActiveBounds);
            writer.Write(WorstFinalResidualRatio);
            writer.Write(WorstFinalProjectedGradient);

            writer.Write(_patches.Length);
            foreach (var p in _patches)
            { writer.Write(p.Bounds.x); writer.Write(p.Bounds.y); writer.Write(p.Bounds.width); writer.Write(p.Bounds.height); }
            writer.Write(_reports.Length);
            foreach (var p in _reports)
            {
                writer.Write(p.ID);
                writer.Write(p.Name);
                writer.Write(p.Target);
                writer.Write(p.Achieved);
                writer.Write(p.NeighbourhoodMaximum);
                writer.Write(p.PlateauSamples);
                writer.Write(p.ModifiedSamples);
                writer.Write(p.BaseElevation);
                writer.Write(p.InfluenceRadius);
                writer.Write(p.HalfCorrectionSamples);
                writer.Write(p.MaxCorrectionGradient);
                writer.Write(p.MaxAbsCorrectionLaplacian);
            }
        }

        internal static FeatureConditionedHeightfields ReadCheckpoint(ResampledHeightfields input,
            TerrainFeatureDocument document, string directory, BinaryReader reader, out double overviewSeconds)
        {
            var fingerprint = reader.ReadString(); var revision = reader.ReadInt64();
            if (document == null || document.Revision != revision || document.CheckpointFingerprint() != fingerprint)
                throw new InvalidDataException("Saved terrain feature definitions changed; reapply terrain features.");
            overviewSeconds = reader.ReadDouble();
            var metrics = new Metrics
            {
                Allowed = reader.ReadInt64(), Modified = reader.ReadInt64(), Iterations = reader.ReadInt64(),
                Payload = reader.ReadInt64(), UseGpu = reader.ReadBoolean(), BuildSeconds = reader.ReadDouble(),
                SolveSeconds = reader.ReadDouble(), DiskSeconds = reader.ReadDouble()
            };
            metrics.Gpu.UploadSeconds = reader.ReadDouble(); metrics.Gpu.BatchSeconds = reader.ReadDouble();
            metrics.Gpu.CorrectionReadSeconds = reader.ReadDouble(); metrics.Gpu.Refinements = reader.ReadInt64();
            metrics.Gpu.Batches = reader.ReadInt64(); metrics.Gpu.Dispatches = reader.ReadInt64();
            metrics.Min = reader.ReadSingle(); metrics.Max = reader.ReadSingle();
            metrics.BaseSlope = reader.ReadSingle(); metrics.ModifiedSlope = reader.ReadSingle(); metrics.SlopeChange = reader.ReadSingle();
            metrics.BaseCurvature = reader.ReadSingle(); metrics.ModifiedCurvature = reader.ReadSingle(); metrics.CurvatureChange = reader.ReadSingle();
            var maxCorrection = reader.ReadSingle(); metrics.SumSquares = reader.ReadDouble();
            metrics.Solver.ActiveSetPasses = reader.ReadInt64();
            metrics.Solver.StrictPasses = reader.ReadInt64();
            metrics.Solver.HierarchyBuilds = reader.ReadInt64();
            metrics.Solver.PredictorChecks = reader.ReadInt64();
            metrics.Solver.EarlyTransitions = reader.ReadInt64();
            metrics.Solver.BoundAdditions = reader.ReadInt64();
            metrics.Solver.BoundReleases = reader.ReadInt64();
            metrics.Solver.MaxPassesPerGroup = reader.ReadInt32();
            metrics.Solver.PeakActiveBounds = reader.ReadInt32();
            metrics.Solver.WorstFinalResidualRatio = reader.ReadDouble();
            metrics.Solver.WorstFinalProjectedGradient = reader.ReadDouble();

            var count = reader.ReadInt32();
            if (count < 0 || count > MAX_SUMMITS) throw new InvalidDataException("Invalid feature patch count.");
            var patches = new Patch[count]; long payload = 0;
            for (var i = 0; i < count; i++)
            {
                var x = reader.ReadInt32(); var z = reader.ReadInt32(); var w = reader.ReadInt32(); var d = reader.ReadInt32();
                var samples = (long)w * d;
                if (x < 0 || z < 0 || w <= 0 || d <= 0 || (long)x + w > input.Width || (long)z + d > input.Depth
                    || samples > SummitConstraintSolver.MAX_REGION_SAMPLES)
                    throw new InvalidDataException("Invalid feature patch rectangle.");
                var bounds = new RectInt(x, z, w, d);
                for (var j = 0; j < i; j++)
                    if (bounds.Overlaps(patches[j].Bounds)) throw new InvalidDataException("Overlapping feature patches.");
                var path = Path.Combine(directory, $"p_{i}.bin");
                if (new FileInfo(path).Length != samples * 5L) throw new InvalidDataException("Invalid feature patch length.");
                payload += samples * 5L; patches[i] = new Patch(bounds, path);
            }
            if (payload != metrics.Payload || payload > MAX_TOTAL_SAMPLES * 5L)
                throw new InvalidDataException("Feature checkpoint payload mismatch.");
            var reportCount = reader.ReadInt32();
            if (reportCount < 0 || reportCount > MAX_SUMMITS) throw new InvalidDataException("Invalid summit report count.");
            var reports = new SummitReport[reportCount];
            for (var i = 0; i < reportCount; i++)
                reports[i] = new SummitReport(reader.ReadString(), reader.ReadString(),
                    reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(),
                    reader.ReadInt32(), reader.ReadInt64(), reader.ReadSingle(),
                    reader.ReadSingle(), reader.ReadInt64(), reader.ReadDouble(), reader.ReadDouble());
            return new FeatureConditionedHeightfields(input, document, revision, directory, patches, reports, metrics, maxCorrection)
            { _retainedCheckpoint = true };
        }

        public SummitReport GetSummitReport(int index) => _reports[index];

        private static void Progress(string message, float fraction)
        {
            if (EditorUtility.DisplayCancelableProgressBar("Apply terrain features", message, fraction))
                throw new OperationCanceledException("Terrain feature application canceled.");
        }

        private static void DeleteDirectory(string path)
        {
            try { if (Directory.Exists(path)) Directory.Delete(path, true); }
            catch (Exception exception) { Debug.LogWarning($"Could not remove feature cache {path}: {exception.Message}"); }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (!_retainedCheckpoint) DeleteDirectory(_directory);
        }

        private static RectInt BoundsFor(ResampledHeightfields input, TerrainFeatureDefinition summit)
        {
            var p = summit.GetVertex(0);
            var radius = summit.Summit.InfluenceRadius;
            var s = input.Spacing;
            var x0 = Math.Max(0, (int)Math.Floor((p.X - radius - input.MinX) / s) - 4);
            var z0 = Math.Max(0, (int)Math.Floor((p.Z - radius - input.MinZ) / s) - 4);
            var x1 = Math.Min(input.Width - 1, (int)Math.Ceiling((p.X + radius - input.MinX) / s) + 4);
            var z1 = Math.Min(input.Depth - 1, (int)Math.Ceiling((p.Z + radius - input.MinZ) / s) + 4);
            return new RectInt(x0, z0, x1 - x0 + 1, z1 - z0 + 1);
        }

        private static bool Touch(RectInt a, RectInt b)
            => a.xMin <= b.xMax && b.xMin <= a.xMax && a.yMin <= b.yMax && b.yMin <= a.yMax;

        private static RectInt Union(RectInt a, RectInt b)
        {
            var x = Math.Min(a.xMin, b.xMin);
            var z = Math.Min(a.yMin, b.yMin);
            return new RectInt(x, z, Math.Max(a.xMax, b.xMax) - x, Math.Max(a.yMax, b.yMax) - z);
        }

        private static List<Group> MakeGroups(ResampledHeightfields input, TerrainFeatureDefinition[] summits)
        {
            var groups = new List<Group>();
            foreach (var summit in summits)
            {
                if (summit.Summit.SummitRadius < input.Spacing
                    || summit.Summit.InfluenceRadius <= 2 * input.Spacing)
                    throw new InvalidOperationException($"'{summit.Name}' has radii too small for {input.Spacing} m spacing.");
                var group = new Group { Bounds = BoundsFor(input, summit) };
                group.Summits.Add(summit);
                for (var i = 0; i < groups.Count;)
                {
                    if (!Touch(group.Bounds, groups[i].Bounds)) { i++; continue; }
                    group.Bounds = Union(group.Bounds, groups[i].Bounds);
                    group.Summits.AddRange(groups[i].Summits);
                    groups.RemoveAt(i);
                    i = 0;
                }
                groups.Add(group);
            }
            groups.Sort((a, b) =>
            {
                var z = a.Bounds.y.CompareTo(b.Bounds.y);
                return z != 0 ? z : a.Bounds.x.CompareTo(b.Bounds.x);
            });
            long total = 0L;
            foreach (var group in groups)
            {
                group.Summits.Sort((a, b) => StringComparer.Ordinal.Compare(a.ID, b.ID));
                var count = (long)group.Bounds.width * group.Bounds.height;
                if (count > SummitConstraintSolver.MAX_REGION_SAMPLES)
                    throw new InvalidOperationException($"Summit group near '{group.Summits[0].Name}' requires {count:N0} samples; maximum is {SummitConstraintSolver.MAX_REGION_SAMPLES:N0}.");
                total += count;
                if (total > MAX_TOTAL_SAMPLES)
                    throw new InvalidOperationException("Summit regions exceed the total working-sample limit.");
            }
            return groups;
        }

        private static void GetCell(ResampledHeightfields input, TerrainFeaturePosition p,
            out int x, out int z, out double fx, out double fz)
        {
            var u = Math.Clamp((p.X - input.MinX) / input.Spacing, 0d, input.Width - 1d);
            var v = Math.Clamp((p.Z - input.MinZ) / input.Spacing, 0d, input.Depth - 1d);
            x = Math.Min(input.Width - 2, (int)Math.Floor(u));
            z = Math.Min(input.Depth - 2, (int)Math.Floor(v));
            fx = u - x;
            fz = v - z;
        }

        internal static float Bilinear(float a, float b, float c, float d, double fx, double fz)
        {
            var lower = a + ((double)b - a) * fx;
            var upper = c + ((double)d - c) * fx;
            return (float)(lower + (upper - lower) * fz);
        }

        private static void VisitDisc(ResampledHeightfields input, RectInt bounds, TerrainFeaturePosition p,
            double radius, Action<int> visit)
        {
            var s = input.Spacing;
            var x0 = Math.Max(bounds.xMin, (int)Math.Floor((p.X - radius - input.MinX) / s));
            var z0 = Math.Max(bounds.yMin, (int)Math.Floor((p.Z - radius - input.MinZ) / s));
            var x1 = Math.Min(bounds.xMax - 1, (int)Math.Ceiling((p.X + radius - input.MinX) / s));
            var z1 = Math.Min(bounds.yMax - 1, (int)Math.Ceiling((p.Z + radius - input.MinZ) / s));
            var r2 = radius * radius;
            for (var z = z0; z <= z1; z++)
            {
                var dz = input.MinZ + (double)z * s - p.Z;
                for (var x = x0; x <= x1; x++)
                {
                    var dx = input.MinX + (double)x * s - p.X;
                    if (dx * dx + dz * dz <= r2)
                        visit((z - bounds.y) * bounds.width + x - bounds.x);
                }
            }
        }

        private static bool Protected(ResampledHeightfields input, RectInt bounds, float[] heights, byte[] types, int i)
        {
            var w = bounds.width;
            var lx = i % w;
            var lz = i / w;
            var gx = bounds.x + lx;
            var gz = bounds.y + lz;
            var coast = input.Input.Input.Input;
            if (types[i] != LAND || heights[i] <= coast.Applied.Sea
                || gx < 2 || gz < 2 || gx >= input.Width - 2 || gz >= input.Depth - 2
                || lx < 2 || lz < 2 || lx >= w - 2 || lz >= bounds.height - 2)
                return true;
            for (var dz = -2; dz <= 2; dz++)
                for (var dx = -2; dx <= 2; dx++)
                    if (types[i + dz * w + dx] != LAND) return true;
            var native = input.Input.Source;
            var x = input.MinX + (double)gx * input.Spacing;
            var z = input.MinZ + (double)gz * input.Spacing;
            var nx = (int)Math.Clamp(Math.Floor((x - native.MinX) / native.SpacingX + 0.5d), 0d, native.Width - 1d);
            var nz = (int)Math.Clamp(Math.Floor((z - native.MinZ) / native.SpacingZ + 0.5d), 0d, native.Depth - 1d);
            var margin = 0.5d * Math.Sqrt(native.SpacingX * native.SpacingX + native.SpacingZ * native.SpacingZ);
            return Math.Abs(coast.GetCoastalDistance(nx, nz)) <= Math.Max(2048d, coast.Applied.LandWidth) + margin;
        }

        /// <summary>Canonical physical derivatives; water neighbours substitute the centre.</summary>
        internal static void Derivatives(float[] height, byte[] types, int width, int depth, int x, int z,
            int spacing, out float dx, out float dz, out float curvature)
        {
            var i = z * width + x;
            var centre = height[i];
            var left = x > 0 ? i - 1 : i;
            var right = x + 1 < width ? i + 1 : i;
            var bottom = z > 0 ? i - width : i;
            var top = z + 1 < depth ? i + width : i;
            var hl = types[left] == LAND ? height[left] : centre;
            var hr = types[right] == LAND ? height[right] : centre;
            var hb = types[bottom] == LAND ? height[bottom] : centre;
            var ht = types[top] == LAND ? height[top] : centre;
            dx = (float)(((double)hr - hl) / ((x > 0 && x + 1 < width ? 2d : 1d) * spacing));
            dz = (float)(((double)ht - hb) / ((z > 0 && z + 1 < depth ? 2d : 1d) * spacing));
            curvature = (float)(((double)hl + hr + hb + ht - 4d * centre) / ((double)spacing * spacing));
        }

        private static void SolveGroup(ResampledHeightfields input, Group group, string path,
            Metrics metrics, List<SummitReport> reports, ref float maxCorrection, int number, int groupCount)
        {
            var b = group.Bounds;
            var w = b.width;
            var h = b.height;
            var n = checked(w * h);
            var s = input.Spacing;
            var baseHeight = new float[n];
            var types = new byte[n];
            var allowed = new byte[n];
            var preservation = new float[n];
            var influence = new float[n];
            var fixedCell = new byte[n];
            var fixedValue = new double[n];
            var upper = new double[n];
            Array.Fill(upper, double.PositiveInfinity);
            var diskWatch = Stopwatch.StartNew();
            input.ReadRegion(b.x, b.y, w, h, baseHeight, types);
            metrics.DiskSeconds += diskWatch.Elapsed.TotalSeconds;
            var prefix = $"Group {number + 1}/{groupCount}: '{group.Summits[0].Name}'";
            var fraction = (float)number / Math.Max(1, groupCount);
            foreach (var summit in group.Summits)
            {
                Progress(prefix + " — support", fraction);
                var settings = summit.Summit;
                VisitDisc(input, b, summit.GetVertex(0), settings.InfluenceRadius - 2d * s, i =>
                {
                    allowed[i] = 1;
                    preservation[i] = Math.Max(preservation[i], settings.TerrainPreservation);
                    influence[i] = Math.Max(influence[i], settings.InfluenceRadius);
                });
                VisitDisc(input, b, summit.GetVertex(0), settings.SummitRadius,
                    i => upper[i] = Math.Min(upper[i], (double)settings.TargetElevation - baseHeight[i]));
            }
            for (var i = 0; i < n; i++)
            {
                if (i % Math.Max(1, w * 32) == 0) Progress(prefix + " — protect coast and water", fraction);
                if (allowed[i] == 0 || Protected(input, b, baseHeight, types, i))
                {
                    allowed[i] = 0;
                    preservation[i] = influence[i] = 0f;
                    fixedCell[i] = 1;
                }
            }

            var owners = new Dictionary<int, string>();
            foreach (var summit in group.Summits)
            {
                var p = summit.GetVertex(0);
                var target = summit.Summit.TargetElevation;
                GetCell(input, p, out var gx, out var gz, out var fx, out var fz);
                var nearestX = gx + (fx >= 0.5d ? 1 : 0);
                var nearestZ = gz + (fz >= 0.5d ? 1 : 0);
                var nearest = (nearestZ - b.y) * w + nearestX - b.x;
                if (types[nearest] != LAND)
                    throw new InvalidOperationException($"'{summit.Name}' is on water in the current base.");
                var first = (gz - b.y) * w + gx - b.x;
                var hasEligible = false;
                for (var dz = 0; dz <= 1; dz++)
                    for (var dx = 0; dx <= 1; dx++)
                    {
                        var weight = (dx == 0 ? 1d - fx : fx) * (dz == 0 ? 1d - fz : fz);
                        if (weight <= 0d) continue;
                        var i = first + dz * w + dx;
                        var value = (double)target - baseHeight[i];
                        upper[i] = Math.Min(upper[i], value);
                        if (allowed[i] == 0)
                        {
                            if (Math.Abs(value) > ANCHOR_TOLERANCE)
                                throw new InvalidOperationException($"'{summit.Name}' conflicts with a protected anchor sample.");
                            continue;
                        }
                        hasEligible = true;
                        if (fixedCell[i] != 0 && Math.Abs(fixedValue[i] - value) > ANCHOR_TOLERANCE)
                            throw new InvalidOperationException($"'{summit.Name}' conflicts with '{owners[i]}' at a shared anchor.");
                        if (fixedCell[i] == 0)
                        {
                            fixedCell[i] = 1;
                            fixedValue[i] = value;
                            owners.Add(i, summit.Name);
                        }
                    }
                if (!hasEligible)
                    throw new InvalidOperationException($"'{summit.Name}' has no unprotected anchor sample.");
            }

            for (var i = 0; i < n; i++)
                if (fixedCell[i] != 0 && fixedValue[i] > upper[i] + ANCHOR_TOLERANCE)
                    throw new InvalidOperationException($"{prefix}: a fixed sample exceeds a summit neighbourhood bound.");

            var solveWatch = Stopwatch.StartNew();
            var op = new SummitConstraintSolver.Operator(w, h, s, baseHeight, preservation, influence, allowed);
            double[] displacement;
            int iterations;
            try
            {
                displacement = SummitConstraintSolver.Solve(op, fixedCell, fixedValue, upper,
                    message => Progress(prefix + " — " + message, fraction), out iterations,
                    metrics.UseGpu, metrics.Gpu, metrics.Solver);
            }
            catch (OperationCanceledException) { throw; }
            catch (InvalidOperationException exception)
            {
                throw new InvalidOperationException(prefix + ": " + exception.Message, exception);
            }
            metrics.SolveSeconds += solveWatch.Elapsed.TotalSeconds;
            metrics.Iterations += iterations;
            var output = (float[])baseHeight.Clone();
            for (var i = 0; i < n; i++)
            {
                if (allowed[i] == 0)
                {
                    if (displacement[i] != 0d) throw new InvalidOperationException("Protected displacement is nonzero.");
                    continue;
                }
                metrics.Allowed++;
                var value = (float)(baseHeight[i] + displacement[i]);
                if (!float.IsFinite(value) || (double)value - baseHeight[i] > upper[i] + HEIGHT_TOLERANCE)
                    throw new InvalidOperationException(prefix + ": Float32 output violates a constraint.");
                output[i] = value;
                var change = (double)value - baseHeight[i];
                if (change != 0d) metrics.Modified++;
                metrics.SumSquares += change * change;
                maxCorrection = Math.Max(maxCorrection, (float)Math.Abs(change));
                metrics.Min = Math.Min(metrics.Min, value);
                metrics.Max = Math.Max(metrics.Max, value);
            }
            foreach (var summit in group.Summits)
            {
                var p = summit.GetVertex(0);
                var target = summit.Summit.TargetElevation;
                GetCell(input, p, out var gx, out var gz, out var fx, out var fz);
                var i = (gz - b.y) * w + gx - b.x;
                var achieved = Bilinear(output[i], output[i + 1], output[i + w], output[i + w + 1], fx, fz);
                var maximum = float.NegativeInfinity;
                var plateau = 0;
                long changed = 0;
                VisitDisc(input, b, p, summit.Summit.SummitRadius, j =>
                {
                    maximum = Math.Max(maximum, output[j]);
                    if (Math.Abs((double)output[j] - target) <= HEIGHT_TOLERANCE) plateau++;
                });
                var baseElevation = Bilinear(baseHeight[i], baseHeight[i + 1],
                    baseHeight[i + w], baseHeight[i + w + 1], fx, fz);
                var anchorCorrection = (double)achieved - baseElevation;
                var hasFootprint = Math.Abs(anchorCorrection) > HEIGHT_TOLERANCE;
                var sign = anchorCorrection < 0d ? -1d : 1d;
                var threshold = 0.5d * Math.Abs(anchorCorrection);
                long halfCorrectionSamples = 0;
                var maxGradient = 0d;
                var maxLaplacian = 0d;
                VisitDisc(input, b, p, summit.Summit.InfluenceRadius, j =>
                {
                    if (output[j] != baseHeight[j]) changed++;
                    if (types[j] != LAND) return;
                    var correction = (double)output[j] - baseHeight[j];
                    if (hasFootprint && sign * correction >= threshold) halfCorrectionSamples++;

                    // Use the canonical land-substituted stencil with a full halo,
                    // exactly as the existing patch derivative diagnostics do.
                    var x = j % w;
                    var z = j / w;
                    if (x == 0 || z == 0 || x == w - 1 || z == h - 1) return;
                    Derivatives(baseHeight, types, w, h, x, z, s,
                        out var dx0, out var dz0, out var lap0);
                    Derivatives(output, types, w, h, x, z, s,
                        out var dx1, out var dz1, out var lap1);
                    var dx = (double)dx1 - dx0;
                    var dz = (double)dz1 - dz0;
                    maxGradient = Math.Max(maxGradient, Math.Sqrt(dx * dx + dz * dz));
                    maxLaplacian = Math.Max(maxLaplacian, Math.Abs((double)lap1 - lap0));
                });
                if (Math.Abs((double)achieved - target) > HEIGHT_TOLERANCE
                    || maximum > target + HEIGHT_TOLERANCE || !float.IsFinite(maximum))
                    throw new InvalidOperationException($"'{summit.Name}' failed the achieved-height/local-maximum check.");
                reports.Add(new SummitReport(summit.ID, summit.Name, target, achieved, maximum,
                    plateau, changed, baseElevation, summit.Summit.InfluenceRadius,
                    halfCorrectionSamples, maxGradient, maxLaplacian));
            }

            for (var z = 1; z < h - 1; z++)
            {
                if ((z & 31) == 0) Progress(prefix + " — diagnostics", fraction);
                for (var x = 1; x < w - 1; x++)
                {
                    if (types[z * w + x] != LAND) continue;
                    Derivatives(baseHeight, types, w, h, x, z, s, out var bx, out var bz, out var bc);
                    Derivatives(output, types, w, h, x, z, s, out var mx, out var mz, out var mc);
                    var bs = Mathf.Atan(Mathf.Sqrt(bx * bx + bz * bz)) * Mathf.Rad2Deg;
                    var ms = Mathf.Atan(Mathf.Sqrt(mx * mx + mz * mz)) * Mathf.Rad2Deg;
                    metrics.BaseSlope = Math.Max(metrics.BaseSlope, bs);
                    metrics.ModifiedSlope = Math.Max(metrics.ModifiedSlope, ms);
                    metrics.SlopeChange = Math.Max(metrics.SlopeChange, Math.Abs(ms - bs));
                    metrics.BaseCurvature = Math.Max(metrics.BaseCurvature, Math.Abs(bc));
                    metrics.ModifiedCurvature = Math.Max(metrics.ModifiedCurvature, Math.Abs(mc));
                    metrics.CurvatureChange = Math.Max(metrics.CurvatureChange, Math.Abs(mc - bc));
                }
            }

            Progress(prefix + " — write patch", fraction);
            var bytes = new byte[checked(n * sizeof(float))];
            Buffer.BlockCopy(output, 0, bytes, 0, bytes.Length);
            diskWatch.Restart();
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Write(allowed, 0, allowed.Length);
                stream.Flush(true);
            }
            metrics.DiskSeconds += diskWatch.Elapsed.TotalSeconds;
            metrics.Payload += (long)n * 5L;
        }

        public static FeatureConditionedHeightfields Build(ResampledHeightfields input,
            TerrainFeatureDocument document, long revision, TerrainFeatureDefinition[] summits, bool useGpu = false,
            string checkpointDirectory = null)
        {
            var buildWatch = Stopwatch.StartNew();
            if (input == null || document == null || summits == null || document.Revision != revision)
                throw new InvalidOperationException("Feature application inputs are no longer current.");
            if (summits.Length > MAX_SUMMITS)
                throw new InvalidOperationException($"This solver supports at most {MAX_SUMMITS} summits.");
            if (summits.Length > 0 && input.Spacing < 4)
                throw new InvalidOperationException("This solver requires 4 m or coarser spacing.");
            var saved = new Dictionary<string, TerrainFeatureDefinition>(StringComparer.Ordinal);
            for (var i = 0; i < document.Count; i++)
            {
                var feature = document.GetFeature(i);
                if (feature.Kind == TerrainFeatureKind.MountainSummit) saved.Add(feature.ID, feature);
            }
            if (saved.Count != summits.Length)
                throw new InvalidOperationException("Summit snapshot does not match the saved document.");
            foreach (var summit in summits)
                if (summit == null || !saved.TryGetValue(summit.ID, out var existing)
                    || !ReferenceEquals(summit, existing) || !saved.Remove(summit.ID))
                    throw new InvalidOperationException("Summit snapshot contains a stale or duplicate definition.");
            var ordered = (TerrainFeatureDefinition[])summits.Clone();
            Array.Sort(ordered, (a, b) => StringComparer.Ordinal.Compare(a.ID, b.ID));
            var groups = MakeGroups(input, ordered);
            long required = 64L * 1024L * 1024L;
            foreach (var group in groups) required += (long)group.Bounds.width * group.Bounds.height * 5L;
            var root = Path.Combine(Path.GetTempPath(), "NinthAge.WorldEditorV2.FeatureConditioning");
            var directory = checkpointDirectory ?? Path.Combine(root, Guid.NewGuid().ToString("N"));
            if (new DriveInfo(Path.GetPathRoot(Path.GetFullPath(directory))).AvailableFreeSpace < required)
                throw new IOException("Insufficient disk space for feature conditioning.");
            var patches = new List<Patch>();
            var reports = new List<SummitReport>();
            var metrics = new Metrics { Min = input.MinElevation, Max = input.MaxElevation, UseGpu = useGpu };
            var maxCorrection = 0f;
            try
            {
                Directory.CreateDirectory(directory);
                for (var i = 0; i < groups.Count; i++)
                {
                    var path = Path.Combine(directory, $"p_{i}.bin");
                    SolveGroup(input, groups[i], path, metrics, reports, ref maxCorrection, i, groups.Count);
                    patches.Add(new Patch(groups[i].Bounds, path));
                }
                reports.Sort((a, b) => StringComparer.Ordinal.Compare(a.ID, b.ID));
                metrics.BuildSeconds = buildWatch.Elapsed.TotalSeconds;
                return new FeatureConditionedHeightfields(input, document, revision, directory,
                    patches.ToArray(), reports.ToArray(), metrics, maxCorrection);
            }
            catch
            {
                DeleteDirectory(directory);
                throw;
            }
        }

        private static void ReadExactly(Stream stream, byte[] bytes, int count)
        {
            var offset = 0;
            while (offset < count)
            {
                var read = stream.Read(bytes, offset, count - offset);
                if (read == 0) throw new EndOfStreamException("Incomplete feature patch.");
                offset += read;
            }
        }

        /// <summary>Reads actual canonical output and optional base/support planes.</summary>
        public void ReadRegion(int x, int z, int width, int depth, float[] elevation,
            byte[] types, float[] baseElevation = null, byte[] allowed = null)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(FeatureConditionedHeightfields));
            Input.ReadRegion(x, z, width, depth, elevation, types);
            var count = checked(width * depth);
            if (baseElevation != null)
            {
                if (baseElevation.Length != count || ReferenceEquals(baseElevation, elevation))
                    throw new ArgumentException("Base elevation buffer must be separate and match region.");
                Array.Copy(elevation, baseElevation, count);
            }
            if (allowed != null)
            {
                if (allowed.Length != count || ReferenceEquals(allowed, types))
                    throw new ArgumentException("Support buffer must be separate and match region.");
                Array.Clear(allowed, 0, count);
            }
            foreach (var patch in _patches)
            {
                var b = patch.Bounds;
                var left = Math.Max(x, b.xMin);
                var right = Math.Min(x + width, b.xMax);
                var bottom = Math.Max(z, b.yMin);
                var top = Math.Min(z + depth, b.yMax);
                if (left >= right || bottom >= top) continue;
                var run = right - left;
                var raw = new byte[run * sizeof(float)];
                var rowHeight = new float[run];
                var rowSupport = new byte[run];
                var samples = (long)b.width * b.height;
                using var stream = new FileStream(patch.Path, FileMode.Open, FileAccess.Read, FileShare.Read,
                    65536, FileOptions.RandomAccess);
                if (stream.Length != samples * 5L) throw new InvalidDataException("Unexpected feature patch length.");
                for (var row = bottom; row < top; row++)
                {
                    var local = (long)(row - b.y) * b.width + left - b.x;
                    var destination = (row - z) * width + left - x;
                    stream.Position = local * 4L;
                    ReadExactly(stream, raw, raw.Length);
                    Buffer.BlockCopy(raw, 0, rowHeight, 0, raw.Length);
                    stream.Position = samples * 4L + local;
                    ReadExactly(stream, rowSupport, run);
                    for (var i = 0; i < run; i++)
                    {
                        if (rowSupport[i] == 0) continue;
                        if (rowSupport[i] != 1) throw new InvalidDataException("Invalid feature support flag.");
                        elevation[destination + i] = rowHeight[i];
                        if (allowed != null) allowed[destination + i] = 1;
                    }
                }
            }
        }
    }

    /// <summary>Measured constraint satisfaction on the applied Float32 grid.</summary>
    public readonly struct SummitReport
    {
        public string ID { get; }
        public string Name { get; }
        public float Target { get; }
        public float Achieved { get; }
        public float NeighbourhoodMaximum { get; }
        public int PlateauSamples { get; }
        public long ModifiedSamples { get; }
        public float BaseElevation { get; }
        public float InfluenceRadius { get; }
        public long HalfCorrectionSamples { get; }
        public double MaxCorrectionGradient { get; }
        public double MaxAbsCorrectionLaplacian { get; }
        public double AnchorCorrection => (double)Achieved - BaseElevation;
        public double NominalDeformationLength => SummitConstraintSolver.DeformationLength(InfluenceRadius);
        public bool HasHalfCorrectionFootprint => Math.Abs(AnchorCorrection) > 0.05d;
        public bool IsLocalMaximum => Math.Abs((double)Achieved - Target) <= 0.05d
            && NeighbourhoodMaximum <= Target + 0.05d;

        internal SummitReport(string id, string name, float target, float achieved,
            float maximum, int plateau, long modified, float baseElevation,
            float influenceRadius, long halfCorrectionSamples, double maxCorrectionGradient,
            double maxAbsCorrectionLaplacian)
        {
            ID = id;
            Name = name;
            Target = target;
            Achieved = achieved;
            NeighbourhoodMaximum = maximum;
            PlateauSamples = plateau;
            ModifiedSamples = modified;
            BaseElevation = baseElevation;
            InfluenceRadius = influenceRadius;
            HalfCorrectionSamples = halfCorrectionSamples;
            MaxCorrectionGradient = maxCorrectionGradient;
            MaxAbsCorrectionLaplacian = maxAbsCorrectionLaplacian;
        }
    }
}
