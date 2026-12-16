using System;
using System.Diagnostics;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    internal sealed class WorldTerrainRefinement : IDisposable
    {
        private const int CORE_SIZE = 512;
        internal ValleyTerraceProposal Input { get; }
        internal string ParentKey { get; }
        internal string GenerationID { get; }
        internal NativeTerrainRefinement.Settings Applied { get; }
        internal ResampledHeightfields Grid { get; }
        internal long ChangedLandSamples { get; }
        internal double MeanAbsoluteDisplacement { get; }
        internal float MaximumLowering { get; }
        internal float MaximumRaising { get; }
        internal double Seconds { get; }

        private WorldTerrainRefinement(ValleyTerraceProposal input, string parentKey, string generationID,
            NativeTerrainRefinement.Settings settings, ResampledHeightfields grid, long changed,
            double mean, float lowering, float raising, double seconds)
        {
            Input = input; ParentKey = parentKey; GenerationID = generationID; Applied = settings; Grid = grid;
            ChangedLandSamples = changed; MeanAbsoluteDisplacement = mean;
            MaximumLowering = lowering; MaximumRaising = raising; Seconds = seconds;
        }

        internal static WorldTerrainRefinement Build(ValleyTerraceProposal parent, NativeTerrainRefinement.Settings settings,
            string parentKey, string generationID, string directory, out float[] previewElevation, out byte[] previewTypes)
        {
            settings = new NativeTerrainRefinement.Settings(settings.Strength, settings.Radius, settings.MaximumDisplacement,
                settings.CliffStrength, settings.CliffPeriod, settings.CliffSlope);
            var native = new NativeTerraceSurface(parent); var regional = new NativeTerrainRefinement(native); var grid = native.Grid;
            if ((settings.SmoothActive(grid.Spacing) || settings.CliffActive(grid.Spacing))
                && !SystemInfo.supportsComputeShaders)
                throw new InvalidOperationException("World terrain refinement requires compute shader support.");
            var total = ((grid.Width + 511L) / CORE_SIZE) * ((grid.Depth + 511L) / CORE_SIZE);
            long completed = 0, changed = 0, land = 0; double sum = 0d, maxLower = 0d, maxRaise = 0d;
            var watch = Stopwatch.StartNew();
            void Progress()
            {
                if (EditorUtility.DisplayCancelableProgressBar("World terrain refinement", $"Core {Math.Min(completed + 1, total):N0} / {total:N0}", completed / (float)total))
                    throw new OperationCanceledException("World terrain refinement canceled.");
            }
            void Produce(int x, int z, int w, int d, float[] heights, byte[] types)
            {
                for (var dz = 0; dz < d; dz += CORE_SIZE)
                for (var dx = 0; dx < w; dx += CORE_SIZE)
                {
                    Progress();
                    var cw = Math.Min(CORE_SIZE, w - dx); var cd = Math.Min(CORE_SIZE, d - dz); var n = cw * cd;
                    var original = new float[n]; var baseline = new float[n]; var refined = new float[n]; var classes = new byte[n];
                    regional.ReadRegion(x + dx, z + dz, cw, cd, settings, original, baseline, refined, classes);
                    for (var p = 0; p < n; p++)
                    {
                        if (classes[p] != CoastlineConditionedFields.LAND) continue;
                        var delta = (double)refined[p] - baseline[p]; var magnitude = Math.Abs(delta);
                        land++; sum += magnitude; if (magnitude > .001d) changed++;
                        maxLower = Math.Max(maxLower, -delta); maxRaise = Math.Max(maxRaise, delta);
                    }
                    for (var j = 0; j < cd; j++)
                    {
                        var src = j * cw; var dst = (dz + j) * w + dx;
                        Array.Copy(refined, src, heights, dst, cw); Array.Copy(classes, src, types, dst, cw);
                    }
                    completed++;
                }
            }
            try
            {
                var result = ResampledHeightfields.BuildDerived(grid, directory, Produce, out previewElevation, out previewTypes);
                try
                {
                    Progress(); watch.Stop();
                    return new WorldTerrainRefinement(parent, parentKey, generationID, settings, result, changed,
                        land == 0 ? 0d : sum / land, (float)maxLower, (float)maxRaise, watch.Elapsed.TotalSeconds);
                }
                catch { result.Dispose(); throw; }
            }
            finally { EditorUtility.ClearProgressBar(); }
        }

        internal void WriteCheckpoint(BinaryWriter writer, float[] previewElevation, byte[] previewTypes)
        {
            writer.Write(Applied.Strength); writer.Write(Applied.Radius); writer.Write(Applied.MaximumDisplacement);
            writer.Write(Applied.CliffStrength); writer.Write(Applied.CliffPeriod); writer.Write(Applied.CliffSlope);
            writer.Write(ChangedLandSamples); writer.Write(MeanAbsoluteDisplacement);
            writer.Write(MaximumLowering); writer.Write(MaximumRaising); writer.Write(Seconds);
            Grid.WriteCheckpoint(writer, previewElevation, previewTypes);
        }

        internal static WorldTerrainRefinement ReadCheckpoint(ValleyTerraceProposal parent, string parentKey,
            string generationID, string directory, BinaryReader reader, out float[] previewElevation, out byte[] previewTypes)
        {
            NativeTerrainRefinement.Settings settings;
            try { settings = new NativeTerrainRefinement.Settings(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(),
                reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()); }
            catch (ArgumentOutOfRangeException e) { throw new InvalidDataException("Invalid refinement settings.", e); }
            var changed = reader.ReadInt64(); var mean = reader.ReadDouble(); var lower = reader.ReadSingle();
            var raise = reader.ReadSingle(); var seconds = reader.ReadDouble();
            var native = new NativeTerraceSurface(parent).Grid; ResampledHeightfields grid = null;
            try
            {
                grid = ResampledHeightfields.ReadCheckpoint(native.Input, native.Definition, directory, reader, out previewElevation, out previewTypes);
                var magnitude = Math.Max(Math.Max(Math.Abs((double)native.MinElevation), Math.Abs((double)native.MaxElevation)),
                    Math.Max(Math.Abs((double)grid.MinElevation), Math.Abs((double)grid.MaxElevation)));
                var v = (float)magnitude; var bits = BitConverter.SingleToInt32Bits(v);
                var next = BitConverter.Int32BitsToSingle(bits + 1);
                var tolerance = 2d * ((double)next - v);
                var smoothActive = settings.SmoothActive(grid.Spacing);
                var cliffActive = settings.CliffActive(grid.Spacing);
                var identity = !smoothActive && !cliffActive;
                if (grid.Width != native.Width || grid.Depth != native.Depth || grid.Spacing != native.Spacing || grid.Cubic != native.Cubic
                    || grid.PreviewWidth != native.PreviewWidth || grid.PreviewDepth != native.PreviewDepth
                    || grid.LandSamples != native.LandSamples || grid.OceanSamples != native.OceanSamples || grid.MixedSamples != native.MixedSamples
                    || !float.IsFinite(grid.MinElevation) || !float.IsFinite(grid.MaxElevation) || grid.MinElevation > grid.MaxElevation
                    || changed < 0 || changed > grid.LandSamples || !double.IsFinite(mean) || mean < 0d
                    || !float.IsFinite(lower) || lower < 0f || !float.IsFinite(raise) || raise < 0f
                    || lower > (smoothActive ? settings.MaximumDisplacement : 0f) + (cliffActive ? settings.CliffMaximumCut : 0f) + tolerance
                    || raise > (smoothActive ? settings.MaximumDisplacement : 0f) + tolerance
                    || !double.IsFinite(seconds) || seconds < 0d || identity && (changed != 0 || mean != 0d || lower != 0f || raise != 0f))
                    throw new InvalidDataException("Invalid world refinement checkpoint metadata.");
                return new WorldTerrainRefinement(parent, parentKey, generationID, settings, grid, changed, mean, lower, raise, seconds);
            }
            catch { grid?.Dispose(); throw; }
        }

        internal void ReadRegion(int x, int z, int width, int depth, float[] elevation, byte[] types)
            => Grid.ReadRegion(x, z, width, depth, elevation, types);

        public void Dispose() => Grid.Dispose();
    }
}
