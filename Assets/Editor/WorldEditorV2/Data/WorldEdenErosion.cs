using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    internal sealed class WorldEdenErosion : IDisposable
    {
        internal readonly struct Settings
        {
            internal readonly NativeEdenErosion.Settings Solver;
            internal Settings(NativeEdenErosion.Settings solver)
            {
                Solver = new NativeEdenErosion.Settings(solver.Seed, solver.ParticlePercent, solver.MaximumLowering, solver.MaximumRaising,
                    solver.HydraulicStrength, solver.WindStrength, solver.TerraceStrength, solver.SmoothStrength, solver.SharpenStrength, solver.MarineStrength);
            }
            internal static Settings Default => new(NativeEdenErosion.Settings.Default);
        }

        internal readonly struct WindowLayout
        {
            internal readonly int Width, Depth, Intervals, Side, Stride, CountX, CountZ;
            internal long Count => (long)CountX * CountZ;
            internal WindowLayout(ResampledHeightfields grid)
            {
                if (grid.Spacing <= 0)
                    throw new InvalidOperationException("Invalid EDEN native spacing.");
                var cellSize = TerrainMorphology.AnalysisCellSize(grid);
                if (cellSize <= 0 || cellSize % grid.Spacing != 0)
                    throw new InvalidOperationException("Invalid EDEN native spacing.");
                var k = cellSize / grid.Spacing;
                if ((grid.Width - 1) % k != 0 || (grid.Depth - 1) % k != 0)
                    throw new InvalidOperationException("EDEN grid is not aligned to morphology cells.");
                var limit = Math.Min(Math.Min(512, 4096 / grid.Spacing),
                    Math.Min(grid.Width - 1, grid.Depth - 1));
                Intervals = limit / (2 * k) * (2 * k);
                if (Intervals < 2 * k)
                    throw new InvalidOperationException("World is too small for an EDEN window.");
                Width = grid.Width;
                Depth = grid.Depth;
                Side = Intervals + 1;
                Stride = Intervals / 2;
                CountX = AxisCount(Width, Intervals);
                CountZ = AxisCount(Depth, Intervals);
            }
            internal static int AxisCount(int dimension, int intervals)
                => checked((int)(((dimension - 1L - intervals) + intervals / 2 - 1) / (intervals / 2) + 1));
            internal static int AxisStart(int index, int dimension, int intervals)
                => (int)Math.Min((long)index * (intervals / 2), dimension - 1L - intervals);
            internal void GetOrigin(long index, out int x, out int z)
            {
                x = AxisStart((int)(index % CountX), Width, Intervals);
                z = AxisStart((int)(index / CountX), Depth, Intervals);
            }
            internal static double AxisWeight(int p, int start, int dimension, int intervals)
            {
                static double S(double t) { t = Math.Clamp(t, 0d, 1d); return t * t * (3d - 2d * t); }
                var local = p - start;
                if (local < 0 || local > intervals) return 0d;
                var half = intervals * .5d;
                return (start == 0 ? 1d : S(local / half))
                    * (start + intervals == dimension - 1 ? 1d : S((intervals - local) / half));
            }
        }

        internal WorldTerrainRefinement Input { get; }
        internal string ParentKey { get; }
        internal string GenerationID { get; }
        internal Settings Applied { get; }
        internal ResampledHeightfields Grid { get; }
        internal long ChangedLandSamples { get; }
        internal long ChangedOceanSamples { get; }
        internal long ProcessedWindows { get; }
        internal double MeanAbsoluteDisplacement { get; }
        internal float MaximumLowering { get; }
        internal float MaximumRaising { get; }
        internal double Seconds { get; }
        private WorldEdenErosion(WorldTerrainRefinement input, string parent, string id, Settings settings, ResampledHeightfields grid,
            long changed, long processed, double mean, float lower, float raise, double seconds, long changedOcean)
        {
            Input = input; ParentKey = parent; GenerationID = id; Applied = settings; Grid = grid;
            ChangedLandSamples = changed; ProcessedWindows = processed;
            ChangedOceanSamples = changedOcean;
            MeanAbsoluteDisplacement = mean; MaximumLowering = lower; MaximumRaising = raise; Seconds = seconds;
        }
        internal void ReadRegion(int x, int z, int width, int depth, float[] elevation, byte[] types) => Grid.ReadRegion(x, z, width, depth, elevation, types);
        public void Dispose() => Grid.Dispose();

        internal void WriteCheckpoint(BinaryWriter writer, float[] previewElevation, byte[] previewTypes)
        {
            writer.Write(Applied.Solver.Seed); writer.Write(Applied.Solver.ParticlePercent);
            writer.Write(Applied.Solver.MaximumLowering); writer.Write(Applied.Solver.MaximumRaising);
            writer.Write(Applied.Solver.HydraulicStrength); writer.Write(Applied.Solver.WindStrength); writer.Write(Applied.Solver.TerraceStrength);
            writer.Write(Applied.Solver.SmoothStrength); writer.Write(Applied.Solver.SharpenStrength);
            writer.Write(Applied.Solver.MarineStrength);
            writer.Write(ChangedLandSamples); writer.Write(ChangedOceanSamples); writer.Write(ProcessedWindows);
            writer.Write(MeanAbsoluteDisplacement); writer.Write(MaximumLowering); writer.Write(MaximumRaising); writer.Write(Seconds);
            Grid.WriteCheckpoint(writer, previewElevation, previewTypes);
        }

        internal static WorldEdenErosion ReadCheckpoint(WorldTerrainRefinement input, string parentKey, string generationID,
            string directory, BinaryReader reader, out float[] previewElevation, out byte[] previewTypes)
        {
            Settings settings;
            try
            {
                var solver = new NativeEdenErosion.Settings(reader.ReadInt32(), reader.ReadInt32(), reader.ReadSingle(), reader.ReadSingle(),
                    reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                settings = new Settings(solver);
            }
            catch (ArgumentOutOfRangeException e) { throw new InvalidDataException("Invalid EDEN settings.", e); }
            var changed = reader.ReadInt64(); var changedOcean = reader.ReadInt64(); var processed = reader.ReadInt64();
            var mean = reader.ReadDouble(); var lower = reader.ReadSingle(); var raise = reader.ReadSingle(); var seconds = reader.ReadDouble();
            var source = input.Grid; ResampledHeightfields grid = null;
            try
            {
                grid = ResampledHeightfields.ReadCheckpoint(source.Input, source.Definition, directory, reader, out previewElevation, out previewTypes);
                var magnitude = (float)Math.Max(Math.Max(Math.Abs((double)source.MinElevation), Math.Abs((double)source.MaxElevation)),
                    Math.Max(Math.Abs((double)grid.MinElevation), Math.Abs((double)grid.MaxElevation)));
                var tolerance = 2d * ((double)BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(magnitude) + 1) - magnitude);
                var count = new WindowLayout(source).Count;
                bool Valid(double v) => double.IsFinite(v) && v >= 0d;
                if (grid.Width != source.Width || grid.Depth != source.Depth || grid.Spacing != source.Spacing || grid.Cubic != source.Cubic
                    || grid.PreviewWidth != source.PreviewWidth || grid.PreviewDepth != source.PreviewDepth || grid.LandSamples != source.LandSamples
                    || grid.OceanSamples != source.OceanSamples || grid.MixedSamples != source.MixedSamples || !float.IsFinite(grid.MinElevation)
                    || !float.IsFinite(grid.MaxElevation) || grid.MinElevation > grid.MaxElevation || changed < 0 || changed > grid.LandSamples
                    || changedOcean < 0 || changedOcean > grid.OceanSamples || processed < 0 || processed > count
                    || !Valid(mean) || !Valid(lower) || !Valid(raise) || !Valid(seconds)
                    || lower > NativeEdenErosion.MAX_CLIFF_RESHAPE_METRES
                        + settings.Solver.MaximumLowering + tolerance
                    || raise > NativeEdenErosion.MAX_CLIFF_RESHAPE_METRES
                        + settings.Solver.MaximumRaising + tolerance
                    || mean > Math.Max(lower, raise) + tolerance)
                    throw new InvalidDataException("Invalid EDEN checkpoint metadata.");
                return new WorldEdenErosion(input, parentKey, generationID, settings, grid, changed, processed, mean, lower, raise, seconds, changedOcean);
            }
            catch { grid?.Dispose(); throw; }
        }

        internal static void EstimateWorkspace(ResampledHeightfields grid, WindowLayout layout, out long total, out long gpu)
        {
            NativeEdenErosion.EstimateWorkspace(layout.Side, out var native, out gpu, surfaceAware: true);
            long n = (long)layout.Side * layout.Side;
            total = checked(native + 12L * n + 4L * layout.Side + 4096L
                + 8L * n + 20L * layout.Side + 4L * n + 4L * layout.Side
                + 25L * 1024 * 1024 + 13L * grid.PreviewWidth * grid.PreviewDepth
                + 4L * (grid.PreviewWidth + (long)grid.PreviewDepth));
        }

        internal sealed class BuildOperation : IDisposable
        {
            private enum Phase { PrepareWindow, AdvanceSequence, CollectSequence, WriteWindow, PrepareBlock, AccumulateWindow, WriteBlock, Complete }
            private readonly WorldTerrainRefinement _input;
            private readonly Settings _settings;
            private readonly string _parent, _id, _directory, _work;
            private readonly ErosionMemoryGuard _guard;
            private readonly WindowLayout _layout;
            private readonly Stopwatch _watch = Stopwatch.StartNew();
            private NativeEdenErosion _regional;
            private ResampledHeightfields.DerivedBlockWriter _writer;
            private float[] _baseline, _output, _row;
            private byte[] _windowBytes, _io;
            private double[] _blockDelta, _blockWeight;
            private Phase _phase;
            private int _x, _z, _firstX, _lastX, _lastZ, _wx, _wz;
            private long _changed, _land, _processedWindows;
            private long _changedOcean;
            private double _absolute, _lower, _raise;
            private int _createdBuffers;
            private long _gpuBytes;
            private bool _syncFailed, _finished;
            internal long CompletedWindows { get; private set; }
            internal long TotalWindows => _layout.Count;
            internal string ProgressText => $"{_phase}: windows {CompletedWindows:N0}/{TotalWindows:N0}; "
                + (_phase == Phase.AdvanceSequence ? _regional.ProgressText
                    : _writer != null && !_writer.Complete ? $"block ({_writer.X:N0}, {_writer.Z:N0}); {_watch.Elapsed.TotalSeconds:F1}s"
                    : $"{_watch.Elapsed.TotalSeconds:F1}s");
            internal int CreatedBuffers => _regional?.CreatedBuffers ?? _createdBuffers;
            internal long GpuBytes => _regional?.GpuBytes ?? _gpuBytes;
            internal bool SynchronizationFailed => _syncFailed || (_regional?.SynchronizationFailed ?? false);

            internal BuildOperation(WorldTerrainRefinement input, Settings settings, string parentKey, string generationID,
                string directory, ErosionMemoryGuard guard, GeologyDocument geology, AzgaarEnvironmentalFields climate,
                EdenSummitContext context)
            {
                _input = input; _settings = settings; _parent = parentKey; _id = generationID;
                _directory = directory; _work = Path.Combine(directory, "work"); _guard = guard;
                _layout = new WindowLayout(input.Grid);
                try
                {
                    var n = checked(_layout.Side * _layout.Side);
                    _baseline = new float[n]; _output = new float[n];
                    _windowBytes = new byte[4 * n]; _io = new byte[4096]; _row = new float[_layout.Side];
                    _blockDelta = new double[1024 * 1024]; _blockWeight = new double[1024 * 1024];
                    _guard.Check("EDEN world CPU workspace");
                    _regional = new NativeEdenErosion(input, settings.Solver, _layout.Side, guard, geology, climate, context,
                        surfaceAware: true);
                    Directory.CreateDirectory(_work);
                }
                catch
                {
                    Dispose();
                    if (SynchronizationFailed) UnityEditor.SessionState.SetBool(ErosionMemoryGuard.SAFETY_FAULT, true);
                    throw;
                }
            }

            internal bool Step()
            {
                _guard.Check("before EDEN " + _phase);
                switch (_phase)
                {
                    case Phase.PrepareWindow: PrepareWindow(); break;
                    case Phase.AdvanceSequence: if (_regional.Step()) _phase = Phase.CollectSequence; break;
                    case Phase.CollectSequence:
                        _regional.CopyResult(_output); _processedWindows++; _phase = Phase.WriteWindow; break;
                    case Phase.WriteWindow: WriteWindow(); break;
                    case Phase.PrepareBlock: PrepareBlock(); break;
                    case Phase.AccumulateWindow: AccumulateWindow(); break;
                    case Phase.WriteBlock: WriteBlock(); break;
                }
                _guard.Check("after EDEN " + _phase);
                return _phase == Phase.Complete;
            }

            private void PrepareWindow()
            {
                _layout.GetOrigin(CompletedWindows, out _x, out _z);
                _regional.BeginRegion(_x, _z);
                _regional.CopyBaseline(_baseline);
                if (!_regional.HasMovableSamples)
                {
                    Array.Copy(_baseline, _output, _baseline.Length);
                    _phase = Phase.WriteWindow;
                    return;
                }
                _regional.BeginSequence();
                _phase = Phase.AdvanceSequence;
            }

            private string WindowPath(long index) => Path.Combine(_work, $"w{index:D12}.bin");
            private void WriteWindow()
            {
                var n = _output.Length;
                for (var p = 0; p < n; p++)
                {
                    Validate(_output[p], _baseline[p]);
                }
                Buffer.BlockCopy(_output, 0, _windowBytes, 0, n * sizeof(float));
                using (var stream = new FileStream(WindowPath(CompletedWindows),
                    FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(_windowBytes, 0, _windowBytes.Length);
                    stream.Flush(true);
                }
                CompletedWindows++;
                _phase = CompletedWindows == TotalWindows
                    ? Phase.PrepareBlock : Phase.PrepareWindow;
            }

            private void Validate(float value, float baseline)
            {
                var magnitude = (float)Math.Max(Math.Abs((double)baseline), Math.Abs((double)value));
                var ulp = Math.Max(float.Epsilon, (double)BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(magnitude) + 1) - magnitude);
                var delta = (double)value - baseline;
                if (!float.IsFinite(value)
                    || delta < -NativeEdenErosion.MAX_CLIFF_RESHAPE_METRES - _settings.Solver.MaximumLowering - ulp
                    || delta > NativeEdenErosion.MAX_CLIFF_RESHAPE_METRES + _settings.Solver.MaximumRaising + ulp)
                    throw new InvalidDataException("EDEN output exceeds displacement bounds.");
            }

            private static int LowerWindow(int value, int dimension, int intervals, int count, bool end)
            {
                var low = 0; var high = count;
                while (low < high)
                {
                    var mid = low + (high - low) / 2; var start = WindowLayout.AxisStart(mid, dimension, intervals);
                    if (end ? start <= value : (long)start + intervals < value) low = mid + 1; else high = mid;
                }
                return end ? low - 1 : low;
            }

            private void PrepareBlock()
            {
                var grid = _input.Grid;
                if (_writer == null)
                {
                    _regional.Dispose(); _createdBuffers = _regional.CreatedBuffers; _gpuBytes = _regional.GpuBytes;
                    _syncFailed = _regional.SynchronizationFailed; _regional = null;
                    if (_syncFailed) throw new InvalidOperationException("EDEN workspace release failed.");
                    _guard.Check("before EDEN block writer"); _writer = new ResampledHeightfields.DerivedBlockWriter(grid, _directory);
                }
                var n = _writer.Width * _writer.Depth;
                grid.ReadRegionInto(_writer.X, _writer.Z, _writer.Width, _writer.Depth, _writer.Heights, _writer.Types, _io);
                Array.Clear(_blockDelta, 0, n); Array.Clear(_blockWeight, 0, n);
                _firstX = LowerWindow(_writer.X, grid.Width, _layout.Intervals, _layout.CountX, false);
                _lastX = LowerWindow(_writer.X + _writer.Width - 1, grid.Width, _layout.Intervals, _layout.CountX, true);
                _wz = LowerWindow(_writer.Z, grid.Depth, _layout.Intervals, _layout.CountZ, false);
                _lastZ = LowerWindow(_writer.Z + _writer.Depth - 1, grid.Depth, _layout.Intervals, _layout.CountZ, true);
                _wx = _firstX; _phase = Phase.AccumulateWindow;
            }

            private void AccumulateWindow()
            {
                var grid = _input.Grid;
                var x = WindowLayout.AxisStart(_wx, grid.Width, _layout.Intervals);
                var z = WindowLayout.AxisStart(_wz, grid.Depth, _layout.Intervals);
                var x0 = Math.Max(x, _writer.X);
                var x1 = Math.Min(x + _layout.Side, _writer.X + _writer.Width);
                var z0 = Math.Max(z, _writer.Z);
                var z1 = Math.Min(z + _layout.Side, _writer.Z + _writer.Depth);
                var planeSamples = (long)_layout.Side * _layout.Side;
                using (var stream = new FileStream(WindowPath((long)_wz * _layout.CountX + _wx),
                    FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (stream.Length != 4L * planeSamples)
                        throw new InvalidDataException("Invalid EDEN window length.");
                    var bytes = (x1 - x0) * sizeof(float);
                    void ReadRow(long offset, float[] destination)
                    {
                        stream.Position = offset;
                        var read = 0;
                        while (read < bytes)
                        {
                            var got = stream.Read(_io, read, bytes - read);
                            if (got == 0) throw new EndOfStreamException("Incomplete EDEN window.");
                            read += got;
                        }
                        Buffer.BlockCopy(_io, 0, destination, 0, bytes);
                    }
                    for (var gz = z0; gz < z1; gz++)
                    {
                        var offset = ((long)(gz - z) * _layout.Side + x0 - x)
                            * sizeof(float);
                        ReadRow(offset, _row);
                        for (var gx = x0; gx < x1; gx++)
                        {
                            var q = gx - x0;
                            var corrected = (double)_row[q];
                            if (!double.IsFinite(corrected))
                                throw new InvalidDataException("Nonfinite EDEN window value.");
                            var p = (gz - _writer.Z) * _writer.Width + gx - _writer.X;
                            var w = WindowLayout.AxisWeight(gx, x, grid.Width, _layout.Intervals)
                                * WindowLayout.AxisWeight(gz, z, grid.Depth, _layout.Intervals);
                            if (w <= 0d) continue;
                            _blockDelta[p] += w * (corrected - _writer.Heights[p]);
                            _blockWeight[p] += w;
                        }
                    }
                }
                if (++_wx > _lastX) { _wx = _firstX; _wz++; }
                if (_wz > _lastZ) _phase = Phase.WriteBlock;
            }

            private void WriteBlock()
            {
                var n = _writer.Width * _writer.Depth; var land = CoastlineConditionedFields.LAND;
                for (var p = 0; p < n; p++)
                {
                    var w = _blockWeight[p]; if (!double.IsFinite(w) || w <= 0d) throw new InvalidDataException("Uncovered EDEN sample.");
                    var baseline = _writer.Heights[p]; var type = _writer.Types[p];
                    var value = type == CoastlineConditionedFields.INLAND_WATER || _blockDelta[p] == 0d
                        ? baseline : (float)(baseline + _blockDelta[p] / w);
                    Validate(value, baseline); var delta = (double)value - baseline;
                    if (type == land)
                    {
                        _land++; _absolute += Math.Abs(delta); if (Math.Abs(delta) > .001d) _changed++;
                        _lower = Math.Max(_lower, -delta); _raise = Math.Max(_raise, delta);
                    }
                    else if (type == CoastlineConditionedFields.OCEAN && value != baseline)
                    {
                        if (Math.Abs(delta) > .001d) _changedOcean++;
                        var magnitude = Math.Max(Math.Abs(value), Math.Abs(baseline));
                        var ulp = Math.Max(float.Epsilon, (double)BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(magnitude) + 1) - magnitude);
                        if (Math.Abs(delta) > NativeEdenErosion.MAX_MARINE_DISPLACEMENT_METRES + ulp
                            || value > _input.Grid.Input.Input.Input.Applied.Sea - .05f + ulp)
                            throw new InvalidDataException("Stitched marine erosion exceeds ocean bounds.");
                    }
                    _writer.Heights[p] = value;
                }
                _writer.WriteCurrentBlock(); _phase = _writer.Complete ? Phase.Complete : Phase.PrepareBlock;
            }

            internal WorldEdenErosion Finish(out float[] previewElevation, out byte[] previewTypes)
            {
                if (_phase != Phase.Complete || _finished) throw new InvalidOperationException();
                _guard.Check("before EDEN scratch cleanup"); Directory.Delete(_work, true); _guard.Check("after EDEN scratch cleanup");
                var grid = _writer.Finish(out previewElevation, out previewTypes);
                try
                {
                    _watch.Stop(); _finished = true;
                    return new WorldEdenErosion(_input, _parent, _id, _settings, grid, _changed, _processedWindows,
                        _land == 0 ? 0d : _absolute / _land, (float)_lower, (float)_raise, _watch.Elapsed.TotalSeconds, _changedOcean);
                }
                catch { grid.Dispose(); throw; }
            }
            public void Dispose()
            {
                try { _regional?.Dispose(); if (_regional != null) { _createdBuffers = _regional.CreatedBuffers; _gpuBytes = _regional.GpuBytes; _syncFailed |= _regional.SynchronizationFailed; } }
                finally
                {
                    _regional = null; _writer?.Dispose(); _writer = null;
                    _baseline = _output = _row = null; _windowBytes = _io = null;
                    _blockDelta = _blockWeight = null;
                }
            }
        }
    }
}
