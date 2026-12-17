using System;
using System.IO;
using System.Diagnostics;

namespace Game.Editor.WorldEditorV2.Data
{
    internal sealed class RegionalEdenErosion
    {
        internal WorldTerrainRefinement Input { get; }
        internal WorldEdenErosion.Settings Applied { get; }
        internal string ParentKey { get; }
        internal int Cell { get; }
        internal int Extent { get; }
        internal int X { get; }
        internal int Z { get; }
        internal int Side { get; }
        internal long WindowCount { get; }
        internal double Seconds { get; }

        private readonly float[] _baseline, _result;
        private readonly byte[] _types;

        private RegionalEdenErosion(WorldTerrainRefinement input, WorldEdenErosion.Settings settings,
            string parent, int cell, int extent, int x, int z, int side, long windows,
            double seconds, float[] baseline, float[] result, byte[] types)
        {
            Input = input; Applied = settings; ParentKey = parent;
            Cell = cell; Extent = extent; X = x; Z = z; Side = side;
            WindowCount = windows; Seconds = seconds;
            _baseline = baseline; _result = result; _types = types;
        }

        // Copy only the exact crop. No live solver or native GPU objects retained.
        internal void CopyTo(float[] baseline, float[] result, byte[] types)
        {
            var n = checked(Side * Side);
            if (baseline == null || result == null || types == null
                || baseline.Length != n || result.Length != n || types.Length != n)
                throw new ArgumentException("Regional EDEN crop buffer differs.");
            Array.Copy(_baseline, baseline, n);
            Array.Copy(_result, result, n);
            Array.Copy(_types, types, n);
        }

        internal readonly struct Selection
        {
            internal readonly int Cell, Extent, X, Z, Side;
            internal readonly WorldEdenErosion.WindowLayout Layout;
            internal readonly int FirstX, LastX, FirstZ, LastZ;
            internal long Count => (long)(LastX - FirstX + 1) * (LastZ - FirstZ + 1);

            internal Selection(WorldTerrainRefinement input, int cell, int extent)
            {
                Layout = new WorldEdenErosion.WindowLayout(input.Grid);
                NativeEdenErosion.Region(input, cell, extent, out var x, out var z, out var side);
                Cell = cell; Extent = extent; X = x; Z = z; Side = side;
                FirstX = FindWindow(x, Layout.Width, Layout.Intervals, Layout.CountX, false);
                LastX = FindWindow(x + side - 1, Layout.Width, Layout.Intervals, Layout.CountX, true);
                FirstZ = FindWindow(z, Layout.Depth, Layout.Intervals, Layout.CountZ, false);
                LastZ = FindWindow(z + side - 1, Layout.Depth, Layout.Intervals, Layout.CountZ, true);
                if (FirstX > LastX || FirstZ > LastZ)
                    throw new InvalidOperationException("Regional EDEN crop has no contributing windows.");
            }

            // Same inclusive intersection search as WorldEdenErosion.BuildOperation.
            private static int FindWindow(int value, int dimension, int intervals, int count, bool end)
            {
                var low = 0; var high = count;
                while (low < high)
                {
                    var mid = low + (high - low) / 2;
                    var start = WorldEdenErosion.WindowLayout.AxisStart(mid, dimension, intervals);
                    if (end ? start <= value : (long)start + intervals < value) low = mid + 1;
                    else high = mid;
                }
                return end ? low - 1 : low;
            }

            internal void GetOrigin(long index, out int x, out int z)
            {
                if (index < 0 || index >= Count) throw new ArgumentOutOfRangeException(nameof(index));
                var columns = LastX - FirstX + 1;
                var ix = FirstX + (int)(index % columns);
                var iz = FirstZ + (int)(index / columns);
                Layout.GetOrigin((long)iz * Layout.CountX + ix, out x, out z);
            }
        }

        internal static void EstimateWorkspace(Selection selection, out long total, out long gpu)
        {
            NativeEdenErosion.EstimateWorkspace(selection.Layout.Side, out var native, out gpu,
                surfaceAware: true);
            long window = (long)selection.Layout.Side * selection.Layout.Side;
            long crop = (long)selection.Side * selection.Side;
            // two window float arrays; crop input/output/classes + two double accumulators;
            // scratch row; conservative preview mesh/managed/native transient allowance.
            total = checked(native + 8L * window + 25L * crop + 4L * window + 8L * crop
                + 4L * ResampledHeightfields.BLOCK_SIZE + 160L * crop + 4L * ErosionMemoryGuard.MIB);
        }

        internal sealed class BuildOperation : IDisposable
        {
            private enum Phase { Prepare, Advance, Accumulate, Finalize, Complete }
            private readonly WorldTerrainRefinement _input;
            private readonly WorldEdenErosion.Settings _settings;
            private readonly string _parent;
            private readonly Selection _selection;
            private readonly ErosionMemoryGuard _guard;
            private readonly Stopwatch _watch = Stopwatch.StartNew();
            private NativeEdenErosion _regional;
            private float[] _windowBase, _windowResult, _baseline, _result;
            private float[] _summitWindow;
            private byte[] _types;
            private double[] _delta, _weight;
            private double[] _summitDelta;
            private Phase _phase;
            private int _x, _z, _createdBuffers;
            private long _gpuBytes;
            private bool _syncFailed, _disposed, _finished;
            internal long CompletedWindows { get; private set; }
            internal long TotalWindows => _selection.Count;
            internal int CreatedBuffers => _regional?.CreatedBuffers ?? _createdBuffers;
            internal long GpuBytes => _regional?.GpuBytes ?? _gpuBytes;
            internal bool SynchronizationFailed => _syncFailed || (_regional?.SynchronizationFailed ?? false);
            internal string ProgressText => $"Regional EDEN: {CompletedWindows:N0}/{TotalWindows:N0} windows; "
                + (_phase == Phase.Advance ? _regional.ProgressText : _phase.ToString());

            internal BuildOperation(WorldTerrainRefinement input, WorldEdenErosion.Settings settings,
                string parent, Selection selection, ErosionMemoryGuard guard,
                GeologyDocument geology, AzgaarEnvironmentalFields climate)
            {
                _input = input; _settings = settings; _parent = parent;
                _selection = selection; _guard = guard;
                try
                {
                    var n = checked(selection.Side * selection.Side);
                    var w = checked(selection.Layout.Side * selection.Layout.Side);
                    _baseline = new float[n]; _result = new float[n]; _types = new byte[n];
                    _delta = new double[n]; _weight = new double[n];
                    _summitDelta = new double[n];
                    _windowBase = new float[w]; _windowResult = new float[w];
                    _summitWindow = new float[w];
                    var scratch = new byte[ResampledHeightfields.BLOCK_SIZE * sizeof(float)];
                    _guard.Check("EDEN regional crop workspace");
                    input.Grid.ReadRegionInto(selection.X, selection.Z, selection.Side,
                        selection.Side, _baseline, _types, scratch);
                    _regional = new NativeEdenErosion(input, settings.Solver, selection.Layout.Side,
                        guard, geology, climate, surfaceAware: true);
                }
                catch
                {
                    Dispose();
                    if (SynchronizationFailed)
                        UnityEditor.SessionState.SetBool(ErosionMemoryGuard.SAFETY_FAULT, true);
                    throw;
                }
            }

            internal bool Step()
            {
                if (_disposed) throw new ObjectDisposedException(nameof(BuildOperation));
                _guard.Check("before regional EDEN " + _phase);
                switch (_phase)
                {
                    case Phase.Prepare:
                        _selection.GetOrigin(CompletedWindows, out _x, out _z);
                        _regional.BeginRegion(_x, _z);
                        _regional.CopyBaseline(_windowBase);
                        _regional.CopySummitDelta(_summitWindow);
                        if (_regional.HasMovableSamples)
                        {
                            _regional.BeginSequence();
                            _phase = Phase.Advance;
                        }
                        else
                        {
                            Array.Copy(_windowBase, _windowResult, _windowBase.Length);
                            _phase = Phase.Accumulate;
                        }
                        break;
                    case Phase.Advance:
                        if (_regional.Step())
                        {
                            _regional.CopyResult(_windowResult);
                            _phase = Phase.Accumulate;
                        }
                        break;
                    case Phase.Accumulate:
                        Accumulate();
                        CompletedWindows++;
                        _phase = CompletedWindows == TotalWindows ? Phase.Finalize : Phase.Prepare;
                        break;
                    case Phase.Finalize:
                        FinalizeCrop();
                        _phase = Phase.Complete;
                        break;
                }
                _guard.Check("after regional EDEN " + _phase);
                return _phase == Phase.Complete;
            }

            private void Validate(float value, float baseline)
            {
                // Same check as WorldEdenErosion.BuildOperation.Validate.
                var magnitude = (float)Math.Max(Math.Abs((double)baseline), Math.Abs((double)value));
                var ulp = Math.Max(float.Epsilon,
                    (double)BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(magnitude) + 1) - magnitude);
                var change = (double)value - baseline;
                if (!float.IsFinite(value)
                    || change < -NativeEdenErosion.MAX_CLIFF_RESHAPE_METRES - _settings.Solver.MaximumLowering - ulp
                    || change > NativeEdenErosion.MAX_CLIFF_RESHAPE_METRES + _settings.Solver.MaximumRaising + ulp)
                    throw new InvalidDataException("Regional EDEN exceeds displacement bounds.");
            }

            private void Accumulate()
            {
                var l = _selection.Layout; var c = _selection;
                for (var p = 0; p < _windowResult.Length; p++)
                    Validate(_windowResult[p], _windowBase[p]);
                var x0 = Math.Max(_x, c.X); var x1 = Math.Min(_x + l.Side, c.X + c.Side);
                var z0 = Math.Max(_z, c.Z); var z1 = Math.Min(_z + l.Side, c.Z + c.Side);
                for (var gz = z0; gz < z1; gz++)
                for (var gx = x0; gx < x1; gx++)
                {
                    var p = (gz - c.Z) * c.Side + gx - c.X;
                    var v = _windowResult[(gz - _z) * l.Side + gx - _x];
                    var w = WorldEdenErosion.WindowLayout.AxisWeight(gx, _x, l.Width, l.Intervals)
                        * WorldEdenErosion.WindowLayout.AxisWeight(gz, _z, l.Depth, l.Intervals);
                    if (w > 0d)
                    {
                        _delta[p] += w * ((double)v - _baseline[p]);
                        _weight[p] += w;
                        _summitDelta[p] += w * _summitWindow[(gz - _z) * l.Side + gx - _x];
                    }
                }
            }

            private void FinalizeCrop()
            {
                double positive = 0d, negative = 0d;
                for (var p = 0; p < _result.Length; p++)
                {
                    var w = _weight[p];
                    if (!double.IsFinite(w) || w <= 0d)
                        throw new InvalidDataException("Uncovered regional EDEN sample.");
                    if (_types[p] != CoastlineConditionedFields.LAND) continue;
                    var summit = _summitDelta[p] / w;
                    if (summit > 0d) positive += summit;
                    else negative -= summit;
                }
                var transfer = Math.Min(positive, negative);
                var positiveScale = positive > 0d ? transfer / positive : 1d;
                var negativeScale = negative > 0d ? transfer / negative : 1d;
                for (var p = 0; p < _result.Length; p++)
                {
                    var b = _baseline[p];
                    var summit = _summitDelta[p] / _weight[p];
                    var scale = summit >= 0d ? positiveScale : negativeScale;
                    var h = _types[p] != CoastlineConditionedFields.LAND
                        ? b : (float)(b + _delta[p] / _weight[p]
                            + (scale - 1d) * summit);
                    Validate(h, b);
                    _result[p] = h;
                }
                ReleaseWorkspace();
                if (SynchronizationFailed)
                    throw new InvalidOperationException("Regional EDEN GPU release failed.");
            }

            internal RegionalEdenErosion Finish()
            {
                if (_disposed || _phase != Phase.Complete || _finished)
                    throw new InvalidOperationException("Regional EDEN result is not available.");
                _watch.Stop();
                var result = new RegionalEdenErosion(_input, _settings, _parent,
                    _selection.Cell, _selection.Extent, _selection.X, _selection.Z, _selection.Side,
                    TotalWindows, _watch.Elapsed.TotalSeconds, _baseline, _result, _types);
                _baseline = _result = null; _types = null; _finished = true;
                return result;
            }

            private void ReleaseWorkspace()
            {
                if (_regional == null) return;
                _regional.Dispose();
                _createdBuffers = _regional.CreatedBuffers; _gpuBytes = _regional.GpuBytes;
                _syncFailed |= _regional.SynchronizationFailed; _regional = null;
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                try { ReleaseWorkspace(); }
                finally
                {
                    _windowBase = _windowResult = _baseline = _result = null;
                    _types = null; _delta = _weight = null;
                    _summitWindow = null; _summitDelta = null;
                }
            }
        }
    }
}
