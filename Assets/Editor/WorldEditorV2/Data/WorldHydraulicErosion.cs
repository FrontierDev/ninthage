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

        internal static WorldHydraulicErosion Build(WorldTerrainRefinement input, AzgaarEnvironmentalFields environment,
            NativeHydraulicErosion.Settings settings, string parentKey, string generationID, string directory,
            out float[] previewElevation, out byte[] previewTypes)
        {
            var regional = new NativeHydraulicErosion(input, environment, settings); var grid = input.Grid;
            var total = ((grid.Width + 511L) / 512) * ((grid.Depth + 511L) / 512); long completed = 0;
            var sums = new NativeHydraulicErosion.CoreMetrics(); var watch = Stopwatch.StartNew();
            void Progress()
            {
                if (EditorUtility.DisplayCancelableProgressBar("World hydraulic erosion", $"Core {Math.Min(completed + 1, total):N0} / {total:N0}", completed / (float)total))
                    throw new OperationCanceledException("World hydraulic erosion canceled.");
            }
            void Produce(int x, int z, int w, int d, float[] heights, byte[] types)
            {
                for (var dz = 0; dz < d; dz += 512) for (var dx = 0; dx < w; dx += 512)
                {
                    Progress(); var cw = Math.Min(512, w - dx); var cd = Math.Min(512, d - dz); var n = cw * cd;
                    var baseline = new float[n]; var eroded = new float[n]; var classes = new byte[n];
                    regional.ReadRegion(x + dx, z + dz, cw, cd, baseline, eroded, classes, out var s);
                    sums.Land += s.Land; sums.Changed += s.Changed; sums.Movable += s.Movable; sums.MissingClimate += s.MissingClimate;
                    sums.AbsoluteChange += s.AbsoluteChange; sums.MaxLowering = Math.Max(sums.MaxLowering, s.MaxLowering); sums.MaxRaising = Math.Max(sums.MaxRaising, s.MaxRaising);
                    sums.BedRemoved += s.BedRemoved; sums.BedAdded += s.BedAdded; sums.Suspended += s.Suspended; sums.Exported += s.Exported; sums.Water += s.Water;
                    for (var j = 0; j < cd; j++)
                    { Array.Copy(eroded, j * cw, heights, (dz + j) * w + dx, cw); Array.Copy(classes, j * cw, types, (dz + j) * w + dx, cw); }
                    completed++;
                }
            }
            try
            {
                var result = ResampledHeightfields.BuildDerived(grid, directory, Produce, out previewElevation, out previewTypes);
                try
                {
                    Progress(); watch.Stop();
                    var residual = sums.BedAdded - sums.BedRemoved + sums.Suspended + sums.Exported;
                    var tolerance = Math.Max(.01d, 1e-4d * (sums.BedAdded + sums.BedRemoved + sums.Suspended + sums.Exported));
                    if (sums.Land != grid.LandSamples || !double.IsFinite(residual) || Math.Abs(residual) > tolerance)
                        throw new InvalidOperationException($"Hydraulic sediment balance failed: {residual:G9} m equivalent-depth sum.");
                    return new WorldHydraulicErosion(input, parentKey, generationID, settings, result, sums, watch.Elapsed.TotalSeconds);
                }
                catch { result.Dispose(); throw; }
            }
            finally { EditorUtility.ClearProgressBar(); }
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
