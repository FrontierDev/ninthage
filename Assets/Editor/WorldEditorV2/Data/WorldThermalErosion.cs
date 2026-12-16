using System;
using System.Diagnostics;
using System.IO;
using UnityEditor;

namespace Game.Editor.WorldEditorV2.Data
{
    internal sealed class WorldThermalErosion : IDisposable
    {
        internal WorldHydraulicErosion Input { get; }
        internal string ParentKey { get; }
        internal string GenerationID { get; }
        internal NativeThermalErosion.Settings Applied { get; }
        internal ResampledHeightfields Grid { get; }
        internal long ChangedLandSamples { get; }
        internal long MovableLandSamples { get; }
        internal double MeanAbsoluteDisplacement { get; }
        internal float MaximumLowering { get; }
        internal float MaximumRaising { get; }
        internal double RemovedVolume { get; }
        internal double AddedVolume { get; }
        internal double Seconds { get; }
        internal double MaterialResidualVolume => AddedVolume - RemovedVolume;

        private WorldThermalErosion(WorldHydraulicErosion input, string parent, string id, NativeThermalErosion.Settings settings,
            ResampledHeightfields grid, NativeThermalErosion.CoreMetrics totals, double seconds, double? restoredMean = null)
        {
            Input = input; ParentKey = parent; GenerationID = id; Applied = settings; Grid = grid;
            ChangedLandSamples = totals.Changed; MovableLandSamples = totals.Movable;
            MeanAbsoluteDisplacement = restoredMean ?? (totals.Land == 0 ? 0d : totals.AbsoluteChange / totals.Land);
            MaximumLowering = (float)totals.MaxLowering; MaximumRaising = (float)totals.MaxRaising;
            var area = grid.Spacing * (double)grid.Spacing;
            RemovedVolume = totals.Removed * area; AddedVolume = totals.Added * area;
            Seconds = seconds;
        }

        internal sealed class BuildOperation : IDisposable
        {
            private enum Phase { Prepare, Advance, Crop, Write, Complete }
            private readonly WorldHydraulicErosion _input;
            private readonly NativeThermalErosion.Settings _settings;
            private readonly string _key, _id;
            private readonly Stopwatch _watch;
            private readonly HydraulicMemoryGuard _guard;
            private NativeThermalErosion _regional;
            private ResampledHeightfields.DerivedBlockWriter _writer;
            private float[] _baseline, _eroded;
            private byte[] _types;
            private int _dx, _dz, _cw, _cd;
            private NativeThermalErosion.CoreMetrics _sums;
            private Phase _phase;
            private bool _finished;
            internal long CompletedCores { get; private set; }
            internal long TotalCores { get; }
            internal string PhaseText => _phase.ToString();
            internal int CreatedBuffers => _regional?.CreatedBuffers ?? 0;
            internal long GpuBytes => _regional?.GpuBytes ?? 0;
            internal bool SynchronizationFailed => _regional?.SynchronizationFailed ?? false;

            internal BuildOperation(WorldHydraulicErosion input,
                NativeThermalErosion.Settings settings, string key, string id, string directory, HydraulicMemoryGuard guard)
            {
                _input = input; _settings = settings; _key = key; _id = id; _guard = guard;
                _watch = Stopwatch.StartNew();
                var grid = input.Grid;
                TotalCores = ((grid.Width + 511L) / 512) * ((grid.Depth + 511L) / 512);
                try
                {
                    _regional = new NativeThermalErosion(input, settings, guard);
                    _writer = new ResampledHeightfields.DerivedBlockWriter(grid, directory);
                    _baseline = new float[512 * 512]; _eroded = new float[512 * 512]; _types = new byte[512 * 512];
                }
                catch
                {
                    Dispose();
                    if (SynchronizationFailed) SessionState.SetBool("NinthAge.WorldEditorV2.HydraulicSafetyFault", true);
                    throw;
                }
            }

            internal bool Step()
            {
                _guard.Check("before " + _phase);
                switch (_phase)
                {
                    case Phase.Prepare:
                        _cw = Math.Min(512, _writer.Width - _dx);
                        _cd = Math.Min(512, _writer.Depth - _dz);
                        _regional.BeginRegion(_writer.X + _dx, _writer.Z + _dz, _cw, _cd);
                        _phase = Phase.Advance;
                        break;
                    case Phase.Advance:
                        if (_regional.AdvanceBatch()) _phase = Phase.Crop;
                        break;
                    case Phase.Crop:
                        var s = _regional.FinishRegion(_baseline, _eroded, _types);
                        Accumulate(s);
                        for (var j = 0; j < _cd; j++)
                        {
                            var dst = (_dz + j) * _writer.Width + _dx;
                            Array.Copy(_eroded, j * _cw, _writer.Heights, dst, _cw);
                            Array.Copy(_types, j * _cw, _writer.Types, dst, _cw);
                        }
                        CompletedCores++;
                        _dx += _cw;
                        if (_dx == _writer.Width) { _dx = 0; _dz += _cd; }
                        _phase = _dz == _writer.Depth ? Phase.Write : Phase.Prepare;
                        break;
                    case Phase.Write:
                        _writer.WriteCurrentBlock();
                        _dx = _dz = 0;
                        _phase = _writer.Complete ? Phase.Complete : Phase.Prepare;
                        break;
                }
                _guard.Check("after " + _phase);
                return _phase == Phase.Complete;
            }

            private void Accumulate(NativeThermalErosion.CoreMetrics s)
            {
                _sums.Land += s.Land; _sums.Changed += s.Changed; _sums.Movable += s.Movable;
                _sums.AbsoluteChange += s.AbsoluteChange;
                _sums.MaxLowering = Math.Max(_sums.MaxLowering, s.MaxLowering);
                _sums.MaxRaising = Math.Max(_sums.MaxRaising, s.MaxRaising);
                _sums.Removed += s.Removed; _sums.Added += s.Added;
            }

            internal WorldThermalErosion Finish(out float[] previewElevation, out byte[] previewTypes)
            {
                if (_phase != Phase.Complete || _finished) throw new InvalidOperationException();
                var residual = _sums.Added - _sums.Removed;
                var tolerance = Math.Max(.01d, 1e-4d * (_sums.Added + _sums.Removed));
                if (_sums.Land != _input.Grid.LandSamples || !double.IsFinite(residual)
                    || Math.Abs(residual) > tolerance)
                    throw new InvalidOperationException($"Thermal material balance failed: {residual:G9} m equivalent-depth sum.");
                _watch.Stop(); _finished = true;
                var result = _writer.Finish(out previewElevation, out previewTypes);
                try { return new WorldThermalErosion(_input, _key, _id, _settings, result, _sums, _watch.Elapsed.TotalSeconds); }
                catch { result.Dispose(); throw; }
            }

            public void Dispose()
            {
                try { _regional?.Dispose(); }
                finally { _writer?.Dispose(); _baseline = _eroded = null; _types = null; }
            }
        }

        internal void WriteCheckpoint(BinaryWriter writer, float[] previewElevation, byte[] previewTypes)
        {
            writer.Write(Applied.Iterations); writer.Write(Applied.Strength); writer.Write(Applied.TalusAngle);
            writer.Write(Applied.MaximumLowering); writer.Write(Applied.MaximumRaising);
            writer.Write(ChangedLandSamples); writer.Write(MovableLandSamples);
            writer.Write(MeanAbsoluteDisplacement); writer.Write(MaximumLowering); writer.Write(MaximumRaising);
            writer.Write(RemovedVolume); writer.Write(AddedVolume); writer.Write(Seconds);
            Grid.WriteCheckpoint(writer, previewElevation, previewTypes);
        }

        internal static WorldThermalErosion ReadCheckpoint(WorldHydraulicErosion input, string parentKey, string generationID,
            string directory, BinaryReader reader, out float[] previewElevation, out byte[] previewTypes)
        {
            NativeThermalErosion.Settings settings;
            try { settings = new NativeThermalErosion.Settings(reader.ReadInt32(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()); }
            catch (ArgumentOutOfRangeException e) { throw new InvalidDataException("Invalid thermal settings.", e); }
            var s = new NativeThermalErosion.CoreMetrics { Changed = reader.ReadInt64(), Movable = reader.ReadInt64() };
            var mean = reader.ReadDouble(); s.MaxLowering = reader.ReadSingle(); s.MaxRaising = reader.ReadSingle();
            var removed = reader.ReadDouble(); var added = reader.ReadDouble(); var seconds = reader.ReadDouble();
            var source = input.Grid; ResampledHeightfields grid = null;
            try
            {
                grid = ResampledHeightfields.ReadCheckpoint(source.Input, source.Definition, directory, reader, out previewElevation, out previewTypes);
                var magnitude = (float)Math.Max(Math.Max(Math.Abs((double)source.MinElevation), Math.Abs((double)source.MaxElevation)), Math.Max(Math.Abs((double)grid.MinElevation), Math.Abs((double)grid.MaxElevation)));
                var tolerance = 2d * ((double)BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(magnitude) + 1) - magnitude);
                var area = grid.Spacing * (double)grid.Spacing; var residual = added - removed;
                bool Valid(double v) => double.IsFinite(v) && v >= 0d;
                if (grid.Width != source.Width || grid.Depth != source.Depth || grid.Spacing != source.Spacing || grid.Cubic != source.Cubic
                    || grid.PreviewWidth != source.PreviewWidth || grid.PreviewDepth != source.PreviewDepth || grid.LandSamples != source.LandSamples
                    || grid.OceanSamples != source.OceanSamples || grid.MixedSamples != source.MixedSamples || !float.IsFinite(grid.MinElevation)
                    || !float.IsFinite(grid.MaxElevation) || grid.MinElevation > grid.MaxElevation || s.Changed < 0 || s.Movable < 0
                    || s.Changed > s.Movable || s.Movable > grid.LandSamples
                    || !Valid(mean) || !Valid(s.MaxLowering) || !Valid(s.MaxRaising) || s.MaxLowering > settings.MaximumLowering + tolerance
                    || s.MaxRaising > settings.MaximumRaising + tolerance || !Valid(removed) || !Valid(added) || !Valid(seconds)
                    || Math.Abs(residual) > Math.Max(.01d * area, 1e-4d * (removed + added))
                    || settings.IsIdentity && (s.Changed != 0 || s.Movable != 0 || mean != 0d || s.MaxLowering != 0d || s.MaxRaising != 0d || removed != 0d || added != 0d))
                    throw new InvalidDataException("Invalid thermal checkpoint metadata.");
                s.Land = grid.LandSamples;
                s.Removed = removed / area; s.Added = added / area;
                return new WorldThermalErosion(input, parentKey, generationID, settings, grid, s, seconds, mean);
            }
            catch { grid?.Dispose(); throw; }
        }

        internal void ReadRegion(int x, int z, int width, int depth, float[] elevation, byte[] types) => Grid.ReadRegion(x, z, width, depth, elevation, types);
        public void Dispose() => Grid.Dispose();
    }
}
