using System;
using System.Diagnostics;
using System.IO;
using UnityEditor;

namespace Game.Editor.WorldEditorV2.Data
{
    internal sealed class WorldHydraulicErosion : IDisposable
    {
        internal WorldTerrainRefinement Input { get; }
        internal string ParentKey { get; }
        internal string GenerationID { get; }
        internal NativeHydraulicErosion.Settings Applied { get; }
        internal ResampledHeightfields Grid { get; }
        internal long ChangedLandSamples { get; }
        internal long MovableLandSamples { get; }
        internal long MissingClimateSamples { get; }
        internal double MeanAbsoluteDisplacement { get; }
        internal float MaximumLowering { get; }
        internal float MaximumRaising { get; }
        internal double BedRemovedVolume { get; }
        internal double BedAddedVolume { get; }
        internal double SuspendedVolume { get; }
        internal double ExportedVolume { get; }
        internal double RemainingWaterVolume { get; }
        internal double Seconds { get; }
        internal double SedimentResidualVolume => BedAddedVolume - BedRemovedVolume + SuspendedVolume + ExportedVolume;

        private WorldHydraulicErosion(WorldTerrainRefinement input, string parent, string id, NativeHydraulicErosion.Settings settings,
            ResampledHeightfields grid, NativeHydraulicErosion.CoreMetrics totals, double seconds, double? restoredMean = null)
        {
            Input = input; ParentKey = parent; GenerationID = id; Applied = settings; Grid = grid;
            ChangedLandSamples = totals.Changed; MovableLandSamples = totals.Movable; MissingClimateSamples = totals.MissingClimate;
            MeanAbsoluteDisplacement = restoredMean ?? (totals.Land == 0 ? 0d : totals.AbsoluteChange / totals.Land);
            MaximumLowering = (float)totals.MaxLowering; MaximumRaising = (float)totals.MaxRaising;
            var area = grid.Spacing * (double)grid.Spacing;
            BedRemovedVolume = totals.BedRemoved * area; BedAddedVolume = totals.BedAdded * area;
            SuspendedVolume = totals.Suspended * area; ExportedVolume = totals.Exported * area; RemainingWaterVolume = totals.Water * area;
            Seconds = seconds;
        }

        internal sealed class BuildOperation : IDisposable
        {
            private enum Phase { Prepare, Advance, Crop, Write, Complete }
            private readonly WorldTerrainRefinement _input;
            private readonly NativeHydraulicErosion.Settings _settings;
            private readonly string _key, _id;
            private readonly Stopwatch _watch;
            private readonly HydraulicMemoryGuard _guard;
            private NativeHydraulicErosion _regional;
            private ResampledHeightfields.DerivedBlockWriter _writer;
            private float[] _baseline, _eroded;
            private byte[] _types;
            private int _dx, _dz, _cw, _cd;
            private NativeHydraulicErosion.CoreMetrics _sums;
            private Phase _phase;
            private bool _finished;
            internal long CompletedCores { get; private set; }
            internal long TotalCores { get; }
            internal string PhaseText => _phase.ToString();
            internal int CreatedBuffers => _regional?.CreatedBuffers ?? 0;
            internal long GpuBytes => _regional?.GpuBytes ?? 0;
            internal bool SynchronizationFailed => _regional?.SynchronizationFailed ?? false;

            internal BuildOperation(WorldTerrainRefinement input, AzgaarEnvironmentalFields environment,
                NativeHydraulicErosion.Settings settings, string key, string id, string directory, HydraulicMemoryGuard guard)
            {
                _input = input; _settings = settings; _key = key; _id = id; _guard = guard;
                _watch = Stopwatch.StartNew();
                var grid = input.Grid;
                TotalCores = ((grid.Width + 511L) / 512) * ((grid.Depth + 511L) / 512);
                try
                {
                    _regional = new NativeHydraulicErosion(input, environment, settings, guard);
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

            private void Accumulate(NativeHydraulicErosion.CoreMetrics s)
            {
                _sums.Land += s.Land; _sums.Changed += s.Changed; _sums.Movable += s.Movable; _sums.MissingClimate += s.MissingClimate;
                _sums.AbsoluteChange += s.AbsoluteChange; _sums.MaxLowering = Math.Max(_sums.MaxLowering, s.MaxLowering); _sums.MaxRaising = Math.Max(_sums.MaxRaising, s.MaxRaising);
                _sums.BedRemoved += s.BedRemoved; _sums.BedAdded += s.BedAdded; _sums.Suspended += s.Suspended; _sums.Exported += s.Exported; _sums.Water += s.Water;
            }

            internal WorldHydraulicErosion Finish(out float[] previewElevation, out byte[] previewTypes)
            {
                if (_phase != Phase.Complete || _finished) throw new InvalidOperationException();
                var residual = _sums.BedAdded - _sums.BedRemoved + _sums.Suspended + _sums.Exported;
                var tolerance = Math.Max(.01d, 1e-4d * (_sums.BedAdded + _sums.BedRemoved + _sums.Suspended + _sums.Exported));
                if (_sums.Land != _input.Grid.LandSamples || !double.IsFinite(residual) || Math.Abs(residual) > tolerance)
                    throw new InvalidOperationException($"Hydraulic sediment balance failed: {residual:G9} m equivalent-depth sum.");
                _watch.Stop(); _finished = true;
                var result = _writer.Finish(out previewElevation, out previewTypes);
                try { return new WorldHydraulicErosion(_input, _key, _id, _settings, result, _sums, _watch.Elapsed.TotalSeconds); }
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
            writer.Write(Applied.Iterations); writer.Write(Applied.Strength); writer.Write(Applied.RainDepth); writer.Write(Applied.PrecipitationInfluence);
            writer.Write(Applied.MaximumLowering); writer.Write(Applied.MaximumRaising);
            writer.Write(ChangedLandSamples); writer.Write(MovableLandSamples); writer.Write(MissingClimateSamples);
            writer.Write(MeanAbsoluteDisplacement); writer.Write(MaximumLowering); writer.Write(MaximumRaising);
            writer.Write(BedRemovedVolume); writer.Write(BedAddedVolume); writer.Write(SuspendedVolume); writer.Write(ExportedVolume); writer.Write(RemainingWaterVolume); writer.Write(Seconds);
            Grid.WriteCheckpoint(writer, previewElevation, previewTypes);
        }

        internal static WorldHydraulicErosion ReadCheckpoint(WorldTerrainRefinement input, string parentKey, string generationID,
            string directory, BinaryReader reader, out float[] previewElevation, out byte[] previewTypes)
        {
            NativeHydraulicErosion.Settings settings;
            try { settings = new NativeHydraulicErosion.Settings(reader.ReadInt32(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()); }
            catch (ArgumentOutOfRangeException e) { throw new InvalidDataException("Invalid hydraulic settings.", e); }
            var s = new NativeHydraulicErosion.CoreMetrics { Changed = reader.ReadInt64(), Movable = reader.ReadInt64(), MissingClimate = reader.ReadInt64() };
            var mean = reader.ReadDouble(); s.MaxLowering = reader.ReadSingle(); s.MaxRaising = reader.ReadSingle();
            var removed = reader.ReadDouble(); var added = reader.ReadDouble(); var suspended = reader.ReadDouble(); var exported = reader.ReadDouble(); var water = reader.ReadDouble(); var seconds = reader.ReadDouble();
            var source = input.Grid; ResampledHeightfields grid = null;
            try
            {
                grid = ResampledHeightfields.ReadCheckpoint(source.Input, source.Definition, directory, reader, out previewElevation, out previewTypes);
                var magnitude = (float)Math.Max(Math.Max(Math.Abs((double)source.MinElevation), Math.Abs((double)source.MaxElevation)), Math.Max(Math.Abs((double)grid.MinElevation), Math.Abs((double)grid.MaxElevation)));
                var tolerance = 2d * ((double)BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(magnitude) + 1) - magnitude);
                var area = grid.Spacing * (double)grid.Spacing; var residual = added - removed + suspended + exported;
                bool Valid(double v) => double.IsFinite(v) && v >= 0d;
                if (grid.Width != source.Width || grid.Depth != source.Depth || grid.Spacing != source.Spacing || grid.Cubic != source.Cubic
                    || grid.PreviewWidth != source.PreviewWidth || grid.PreviewDepth != source.PreviewDepth || grid.LandSamples != source.LandSamples
                    || grid.OceanSamples != source.OceanSamples || grid.MixedSamples != source.MixedSamples || !float.IsFinite(grid.MinElevation)
                    || !float.IsFinite(grid.MaxElevation) || grid.MinElevation > grid.MaxElevation || s.Changed < 0 || s.Movable < 0 || s.MissingClimate < 0
                    || s.Changed > s.Movable || s.Movable > grid.LandSamples || s.MissingClimate > grid.LandSamples
                    || !Valid(mean) || !Valid(s.MaxLowering) || !Valid(s.MaxRaising) || s.MaxLowering > settings.MaximumLowering + tolerance
                    || s.MaxRaising > settings.MaximumRaising + tolerance || !Valid(removed) || !Valid(added) || !Valid(suspended) || !Valid(exported) || !Valid(water) || !Valid(seconds)
                    || Math.Abs(residual) > Math.Max(.01d * area, 1e-4d * (removed + added + suspended + exported))
                    || settings.IsIdentity && (s.Changed != 0 || s.Movable != 0 || s.MissingClimate != 0 || mean != 0d || s.MaxLowering != 0d || s.MaxRaising != 0d || removed != 0d || added != 0d || suspended != 0d || exported != 0d || water != 0d))
                    throw new InvalidDataException("Invalid hydraulic checkpoint metadata.");
                s.Land = grid.LandSamples;
                s.BedRemoved = removed / area; s.BedAdded = added / area; s.Suspended = suspended / area; s.Exported = exported / area; s.Water = water / area;
                return new WorldHydraulicErosion(input, parentKey, generationID, settings, grid, s, seconds, mean);
            }
            catch { grid?.Dispose(); throw; }
        }

        internal void ReadRegion(int x, int z, int width, int depth, float[] elevation, byte[] types) => Grid.ReadRegion(x, z, width, depth, elevation, types);
        public void Dispose() => Grid.Dispose();
    }
}
