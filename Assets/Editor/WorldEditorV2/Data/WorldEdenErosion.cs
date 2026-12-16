using System;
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
            internal readonly float MountainHeight, PeakHeight, MountainSlope, PeakSlope;
            internal Settings(NativeEdenErosion.Settings solver, float mountainHeight, float peakHeight, float mountainSlope, float peakSlope)
            {
                Solver = new NativeEdenErosion.Settings(solver.Seed, solver.ParticlePercent, solver.MaximumLowering, solver.MaximumRaising);
                if (!float.IsFinite(mountainHeight) || mountainHeight < 0f || mountainHeight > 8000f
                    || !float.IsFinite(peakHeight) || peakHeight < mountainHeight + 50f || peakHeight > 10000f
                    || !float.IsFinite(mountainSlope) || mountainSlope < 0f || mountainSlope > 60f
                    || !float.IsFinite(peakSlope) || peakSlope < mountainSlope + 5f || peakSlope > 85f)
                    throw new ArgumentOutOfRangeException(nameof(mountainHeight));
                MountainHeight = mountainHeight; PeakHeight = peakHeight; MountainSlope = mountainSlope; PeakSlope = peakSlope;
            }
            internal static Settings Default => new(NativeEdenErosion.Settings.Default, 300f, 700f, 12f, 30f);
        }

        internal readonly struct WindowLayout
        {
            internal readonly int Width, Depth, Intervals, Side, Stride, CountX, CountZ;
            internal long Count => (long)CountX * CountZ;
            internal WindowLayout(ResampledHeightfields grid)
            {
                if (grid.Spacing <= 0 || TerrainMorphology.CELL_SIZE % grid.Spacing != 0)
                    throw new InvalidOperationException("Invalid EDEN native spacing.");
                var k = TerrainMorphology.CELL_SIZE / grid.Spacing;
                if ((grid.Width - 1) % k != 0 || (grid.Depth - 1) % k != 0)
                    throw new InvalidOperationException("EDEN grid is not aligned to 32 m cells.");
                var limit = Math.Min(Math.Min(512, 4096 / grid.Spacing), Math.Min(grid.Width - 1, grid.Depth - 1));
                Intervals = limit / (2 * k) * (2 * k);
                if (Intervals < 2 * k) throw new InvalidOperationException("World is too small for an EDEN window.");
                Width = grid.Width; Depth = grid.Depth; Side = Intervals + 1; Stride = Intervals / 2;
                CountX = AxisCount(Width, Intervals); CountZ = AxisCount(Depth, Intervals);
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
        internal long PeakWindows { get; }
        internal long MountainWindows { get; }
        internal long BasinWindows { get; }
        internal double MeanAbsoluteDisplacement { get; }
        internal float MaximumLowering { get; }
        internal float MaximumRaising { get; }
        internal double Seconds { get; }
        private WorldEdenErosion(WorldTerrainRefinement input, string parent, string id, Settings settings, ResampledHeightfields grid,
            long changed, long peak, long mountain, long basin, double mean, float lower, float raise, double seconds)
        {
            Input = input; ParentKey = parent; GenerationID = id; Applied = settings; Grid = grid;
            ChangedLandSamples = changed; PeakWindows = peak; MountainWindows = mountain; BasinWindows = basin;
            MeanAbsoluteDisplacement = mean; MaximumLowering = lower; MaximumRaising = raise; Seconds = seconds;
        }
        internal void ReadRegion(int x, int z, int width, int depth, float[] elevation, byte[] types) => Grid.ReadRegion(x, z, width, depth, elevation, types);
        public void Dispose() => Grid.Dispose();

        internal void WriteCheckpoint(BinaryWriter writer, float[] previewElevation, byte[] previewTypes)
        {
            writer.Write(Applied.Solver.Seed); writer.Write(Applied.Solver.ParticlePercent);
            writer.Write(Applied.Solver.MaximumLowering); writer.Write(Applied.Solver.MaximumRaising);
            writer.Write(Applied.MountainHeight); writer.Write(Applied.PeakHeight); writer.Write(Applied.MountainSlope); writer.Write(Applied.PeakSlope);
            writer.Write(ChangedLandSamples); writer.Write(PeakWindows); writer.Write(MountainWindows); writer.Write(BasinWindows);
            writer.Write(MeanAbsoluteDisplacement); writer.Write(MaximumLowering); writer.Write(MaximumRaising); writer.Write(Seconds);
            Grid.WriteCheckpoint(writer, previewElevation, previewTypes);
        }

        internal static WorldEdenErosion ReadCheckpoint(WorldTerrainRefinement input, string parentKey, string generationID,
            string directory, BinaryReader reader, out float[] previewElevation, out byte[] previewTypes)
        {
            Settings settings;
            try
            {
                var solver = new NativeEdenErosion.Settings(reader.ReadInt32(), reader.ReadInt32(), reader.ReadSingle(), reader.ReadSingle());
                settings = new Settings(solver, reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            }
            catch (ArgumentOutOfRangeException e) { throw new InvalidDataException("Invalid EDEN settings.", e); }
            var changed = reader.ReadInt64(); var peak = reader.ReadInt64(); var mountain = reader.ReadInt64(); var basin = reader.ReadInt64();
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
                    || peak < 0 || peak > count || mountain < 0 || mountain > count || basin < 0 || basin > count
                    || !Valid(mean) || !Valid(lower) || !Valid(raise) || !Valid(seconds)
                    || lower > settings.Solver.MaximumLowering + tolerance || raise > settings.Solver.MaximumRaising + tolerance
                    || mean > Math.Max(lower, raise) + tolerance || settings.Solver.MaximumLowering == 0f && settings.Solver.MaximumRaising == 0f
                        && (changed != 0 || peak != 0 || mountain != 0 || basin != 0 || mean != 0d || lower != 0f || raise != 0f))
                    throw new InvalidDataException("Invalid EDEN checkpoint metadata.");
                return new WorldEdenErosion(input, parentKey, generationID, settings, grid, changed, peak, mountain, basin, mean, lower, raise, seconds);
            }
            catch { grid?.Dispose(); throw; }
        }

        internal static void EstimateWorkspace(ResampledHeightfields grid, WindowLayout layout, out long total, out long gpu)
        {
            NativeEdenErosion.EstimateWorkspace(layout.Side, out var native, out gpu);
            long n = (long)layout.Side * layout.Side;
            total = checked(native + 37L * n + 5L * (layout.Side + 2) * (layout.Side + 2) + 4L * layout.Side + 4096L
                + 25L * 1024 * 1024 + 13L * grid.PreviewWidth * grid.PreviewDepth + 4L * (grid.PreviewWidth + (long)grid.PreviewDepth));
        }

        internal sealed class BuildOperation : IDisposable
        {
            private enum Phase { PrepareWindow, BeginProfile, AdvanceProfile, CollectProfile, WriteWindow, PrepareBlock, AccumulateWindow, WriteBlock, Complete }
            private readonly WorldTerrainRefinement _input;
            private readonly Settings _settings;
            private readonly string _parent, _id, _directory, _work;
            private readonly ErosionMemoryGuard _guard;
            private readonly WindowLayout _layout;
            private readonly Stopwatch _watch = Stopwatch.StartNew();
            private NativeEdenErosion _regional;
            private ResampledHeightfields.DerivedBlockWriter _writer;
            private float[] _baseline, _profile, _output, _halo, _row;
            private byte[] _classes, _haloTypes, _windowBytes, _io;
            private Vector3[] _weights;
            private double[] _delta, _blockDelta, _blockWeight;
            private readonly bool[] _supported = new bool[3];
            private readonly long[] _profileWindowCounts = new long[3];
            private Phase _phase;
            private int _kindIndex, _x, _z, _firstX, _lastX, _lastZ, _wx, _wz;
            private long _changed, _land;
            private double _absolute, _lower, _raise;
            private int _createdBuffers;
            private long _gpuBytes;
            private bool _syncFailed, _finished;
            internal long CompletedWindows { get; private set; }
            internal long TotalWindows => _layout.Count;
            internal string ProgressText => $"{_phase}: windows {CompletedWindows:N0}/{TotalWindows:N0}; "
                + (_phase == Phase.AdvanceProfile ? _regional.ProgressText
                    : _writer != null && !_writer.Complete ? $"block ({_writer.X:N0}, {_writer.Z:N0}); {_watch.Elapsed.TotalSeconds:F1}s"
                    : $"{_watch.Elapsed.TotalSeconds:F1}s");
            internal int CreatedBuffers => _regional?.CreatedBuffers ?? _createdBuffers;
            internal long GpuBytes => _regional?.GpuBytes ?? _gpuBytes;
            internal bool SynchronizationFailed => _syncFailed || (_regional?.SynchronizationFailed ?? false);

            internal BuildOperation(WorldTerrainRefinement input, Settings settings, string parentKey, string generationID,
                string directory, ErosionMemoryGuard guard)
            {
                _input = input; _settings = settings; _parent = parentKey; _id = generationID;
                _directory = directory; _work = Path.Combine(directory, "work"); _guard = guard;
                _layout = new WindowLayout(input.Grid);
                try
                {
                    var n = checked(_layout.Side * _layout.Side); var halo = (_layout.Side + 2) * (_layout.Side + 2);
                    _baseline = new float[n]; _profile = new float[n]; _output = new float[n]; _classes = new byte[n];
                    _weights = new Vector3[n]; _delta = new double[n]; _halo = new float[halo]; _haloTypes = new byte[halo];
                    _windowBytes = new byte[4 * n]; _io = new byte[4096]; _row = new float[_layout.Side];
                    _blockDelta = new double[1024 * 1024]; _blockWeight = new double[1024 * 1024];
                    _guard.Check("EDEN world CPU workspace");
                    _regional = new NativeEdenErosion(input, settings.Solver, _layout.Side, guard);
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
                    case Phase.BeginProfile:
                        if (_kindIndex == 3) _phase = Phase.WriteWindow;
                        else if (!_supported[_kindIndex]) _kindIndex++;
                        else { _regional.BeginProfile((EdenErosionProfile.Kind)_kindIndex); _phase = Phase.AdvanceProfile; }
                        break;
                    case Phase.AdvanceProfile: if (_regional.Step()) _phase = Phase.CollectProfile; break;
                    case Phase.CollectProfile:
                        _regional.CopyResult(_profile);
                        for (var p = 0; p < _profile.Length; p++) _delta[p] += (double)_weights[p][_kindIndex] * ((double)_profile[p] - _baseline[p]);
                        _profileWindowCounts[_kindIndex]++; _kindIndex++; _phase = Phase.BeginProfile; break;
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
                var grid = _input.Grid; var side = _layout.Side;
                _layout.GetOrigin(CompletedWindows, out _x, out _z);
                _regional.BeginRegion(_x, _z); _regional.CopyBaseline(_baseline, _classes);
                Array.Clear(_delta, 0, _delta.Length); Array.Clear(_weights, 0, _weights.Length); Array.Clear(_supported, 0, _supported.Length);
                if (!_regional.HasMovableSamples) { _phase = Phase.WriteWindow; return; }
                var hx = Math.Max(0, _x - 1); var hz = Math.Max(0, _z - 1);
                var hw = Math.Min(grid.Width, _x + side + 1) - hx; var hd = Math.Min(grid.Depth, _z + side + 1) - hz;
                grid.ReadRegionInto(hx, hz, hw, hd, _halo, _haloTypes, _io);
                var sea = grid.Input.Input.Input.Applied.Sea; var land = CoastlineConditionedFields.LAND;
                for (var j = 0; j < side; j++) for (var i = 0; i < side; i++)
                {
                    var p = j * side + i; if (_classes[p] != land || _regional.MobilityAt(p) == 0f) continue;
                    var gx = _x + i; var gz = _z + j; var left = Math.Max(0, gx - 1); var right = Math.Min(grid.Width - 1, gx + 1);
                    var down = Math.Max(0, gz - 1); var up = Math.Min(grid.Depth - 1, gz + 1); var h = _baseline[p];
                    var li = (gz - hz) * hw + left - hx; var ri = (gz - hz) * hw + right - hx;
                    var di = (down - hz) * hw + gx - hx; var ui = (up - hz) * hw + gx - hx;
                    var lh = _haloTypes[li] == land ? _halo[li] : h; var rh = _haloTypes[ri] == land ? _halo[ri] : h;
                    var dh = _haloTypes[di] == land ? _halo[di] : h; var uh = _haloTypes[ui] == land ? _halo[ui] : h;
                    var dx = ((double)rh - lh) / ((right - left) * (double)grid.Spacing);
                    var dz = ((double)uh - dh) / ((up - down) * (double)grid.Spacing);
                    var slope = Math.Atan(Math.Sqrt(dx * dx + dz * dz)) * 180d / Math.PI;
                    var w = _weights[p] = EdenErosionProfile.Weights((double)h - sea, slope, _settings);
                    if (w.x > 0f) _supported[0] = true; if (w.y > 0f) _supported[1] = true; if (w.z > 0f) _supported[2] = true;
                }
                _kindIndex = 0; _phase = Phase.BeginProfile;
            }

            private string WindowPath(long index) => Path.Combine(_work, $"w{index:D12}.bin");
            private void WriteWindow()
            {
                for (var p = 0; p < _output.Length; p++)
                {
                    var w = _weights[p]; var sum = (double)w.x + w.y + w.z;
                    var value = sum == 0d || _delta[p] == 0d ? _baseline[p] : (float)(_baseline[p] + _delta[p] / sum);
                    Validate(value, _baseline[p]); _output[p] = value;
                }
                Buffer.BlockCopy(_output, 0, _windowBytes, 0, _windowBytes.Length);
                using (var stream = new FileStream(WindowPath(CompletedWindows), FileMode.CreateNew, FileAccess.Write, FileShare.None))
                { stream.Write(_windowBytes, 0, _windowBytes.Length); stream.Flush(true); }
                CompletedWindows++; _phase = CompletedWindows == TotalWindows ? Phase.PrepareBlock : Phase.PrepareWindow;
            }

            private void Validate(float value, float baseline)
            {
                var magnitude = (float)Math.Max(Math.Abs((double)baseline), Math.Abs((double)value));
                var ulp = Math.Max(float.Epsilon, (double)BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(magnitude) + 1) - magnitude);
                var delta = (double)value - baseline;
                if (!float.IsFinite(value) || delta < -_settings.Solver.MaximumLowering - ulp || delta > _settings.Solver.MaximumRaising + ulp)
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
                var grid = _input.Grid; var x = WindowLayout.AxisStart(_wx, grid.Width, _layout.Intervals);
                var z = WindowLayout.AxisStart(_wz, grid.Depth, _layout.Intervals);
                var x0 = Math.Max(x, _writer.X); var x1 = Math.Min(x + _layout.Side, _writer.X + _writer.Width);
                var z0 = Math.Max(z, _writer.Z); var z1 = Math.Min(z + _layout.Side, _writer.Z + _writer.Depth);
                using (var stream = new FileStream(WindowPath((long)_wz * _layout.CountX + _wx), FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (stream.Length != (long)_layout.Side * _layout.Side * 4) throw new InvalidDataException("Invalid EDEN window length.");
                    var bytes = (x1 - x0) * 4;
                    for (var gz = z0; gz < z1; gz++)
                    {
                        stream.Position = ((long)(gz - z) * _layout.Side + x0 - x) * 4; var read = 0;
                        while (read < bytes) { var got = stream.Read(_io, read, bytes - read); if (got == 0) throw new EndOfStreamException("Incomplete EDEN window."); read += got; }
                        Buffer.BlockCopy(_io, 0, _row, 0, bytes);
                        for (var gx = x0; gx < x1; gx++)
                        {
                            var value = _row[gx - x0]; if (!float.IsFinite(value)) throw new InvalidDataException("Nonfinite EDEN window value.");
                            var p = (gz - _writer.Z) * _writer.Width + gx - _writer.X;
                            var w = WindowLayout.AxisWeight(gx, x, grid.Width, _layout.Intervals) * WindowLayout.AxisWeight(gz, z, grid.Depth, _layout.Intervals);
                            if (w > 0d) { _blockDelta[p] += w * ((double)value - _writer.Heights[p]); _blockWeight[p] += w; }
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
                    var baseline = _writer.Heights[p]; var value = _writer.Types[p] != land || _blockDelta[p] == 0d
                        ? baseline : (float)(baseline + _blockDelta[p] / w);
                    Validate(value, baseline); var delta = (double)value - baseline;
                    if (_writer.Types[p] == land)
                    {
                        _land++; _absolute += Math.Abs(delta); if (Math.Abs(delta) > .001d) _changed++;
                        _lower = Math.Max(_lower, -delta); _raise = Math.Max(_raise, delta);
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
                    return new WorldEdenErosion(_input, _parent, _id, _settings, grid, _changed, _profileWindowCounts[0],
                        _profileWindowCounts[1], _profileWindowCounts[2], _land == 0 ? 0d : _absolute / _land, (float)_lower, (float)_raise, _watch.Elapsed.TotalSeconds);
                }
                catch { grid.Dispose(); throw; }
            }
            public void Dispose()
            {
                try { _regional?.Dispose(); if (_regional != null) { _createdBuffers = _regional.CreatedBuffers; _gpuBytes = _regional.GpuBytes; _syncFailed |= _regional.SynchronizationFailed; } }
                finally
                {
                    _regional = null; _writer?.Dispose(); _writer = null;
                    _baseline = _profile = _output = _halo = _row = null; _classes = _haloTypes = _windowBytes = _io = null;
                    _weights = null; _delta = _blockDelta = _blockWeight = null;
                }
            }
        }
    }
}
