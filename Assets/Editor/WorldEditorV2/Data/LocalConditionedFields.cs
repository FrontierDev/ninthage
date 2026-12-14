using System;
using System.Diagnostics;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>A separate conditioned canonical grid and its reassessed global drainage.</summary>
    internal sealed class LocalConditionedFields : IDisposable
    {
        private const long MIB = 1024L * 1024L;
        internal sealed class Changes
        {
            internal int FillProposals, NotchProposals;
            internal long SharedPathSamples, Raised, Lowered;
            internal double Deposited, Excavated, SumSquares, MaxRaise, MaxCut;
            internal long Modified => Raised + Lowered;
            internal void Add(double delta, double area)
            {
                SumSquares += delta * delta;
                if (delta > 0d)
                {
                    Raised++;
                    Deposited += delta * area;
                    MaxRaise = Math.Max(MaxRaise, delta);
                }
                else
                {
                    Lowered++;
                    Excavated -= delta * area;
                    MaxCut = Math.Max(MaxCut, -delta);
                }
            }
            internal void Write(BinaryWriter w)
            {
                w.Write(FillProposals); w.Write(NotchProposals); w.Write(SharedPathSamples);
                w.Write(Raised); w.Write(Lowered); w.Write(Deposited); w.Write(Excavated);
                w.Write(SumSquares); w.Write(MaxRaise); w.Write(MaxCut);
            }
            internal static Changes Read(BinaryReader r, DepressionTreatmentPlan plan)
            {
                var c = new Changes
                {
                    FillProposals = r.ReadInt32(), NotchProposals = r.ReadInt32(), SharedPathSamples = r.ReadInt64(),
                    Raised = r.ReadInt64(), Lowered = r.ReadInt64(), Deposited = r.ReadDouble(), Excavated = r.ReadDouble(),
                    SumSquares = r.ReadDouble(), MaxRaise = r.ReadDouble(), MaxCut = r.ReadDouble()
                };
                if (c.FillProposals < 0 || c.NotchProposals < 0 || (long)c.FillProposals + c.NotchProposals > plan.Count
                    || c.SharedPathSamples < 0 || c.SharedPathSamples > 4L * c.NotchProposals
                    || c.Raised < 0 || c.Lowered < 0 || c.Raised > plan.Input.Input.Input.LandSamples
                    || c.Lowered > plan.Input.Input.Input.LandSamples || c.Modified > plan.Input.Input.Input.LandSamples
                    || !Nonnegative(c.Deposited) || !Nonnegative(c.Excavated) || !Nonnegative(c.SumSquares)
                    || !Nonnegative(c.MaxRaise) || c.MaxRaise > plan.Applied.FillDepth
                    || !Nonnegative(c.MaxCut) || c.MaxCut > Math.Min(1d, plan.Applied.CutDepth))
                    throw new InvalidDataException("Invalid local conditioning change metrics.");
                return c;
            }
        }

        internal sealed class Comparison
        {
            internal ulong BeforeArea, AfterArea, NewRaisedArea;
            internal long NewRaisedSamples;
            internal int FullyResolved, PartlyResolved, StillRaised;
            internal void Write(BinaryWriter w)
            {
                w.Write(BeforeArea); w.Write(AfterArea); w.Write(NewRaisedArea); w.Write(NewRaisedSamples);
                w.Write(FullyResolved); w.Write(PartlyResolved); w.Write(StillRaised);
            }
            internal static Comparison Read(BinaryReader r, Changes changes,
                DrainageFields before, DrainageFields after)
            {
                var c = new Comparison
                {
                    BeforeArea = r.ReadUInt64(), AfterArea = r.ReadUInt64(), NewRaisedArea = r.ReadUInt64(),
                    NewRaisedSamples = r.ReadInt64(), FullyResolved = r.ReadInt32(),
                    PartlyResolved = r.ReadInt32(), StillRaised = r.ReadInt32()
                };
                if (c.BeforeArea > before.LandAreaUnits || c.AfterArea > after.LandAreaUnits
                    || c.NewRaisedArea > c.AfterArea || c.NewRaisedSamples < 0 || c.NewRaisedSamples > after.RaisedSamples
                    || c.FullyResolved < 0 || c.PartlyResolved < 0 || c.StillRaised < 0
                    || (long)c.FullyResolved + c.PartlyResolved + c.StillRaised != changes.FillProposals + changes.NotchProposals)
                    throw new InvalidDataException("Invalid local conditioning comparison.");
                return c;
            }
        }

        internal DepressionTreatmentPlan Input { get; }
        internal ResampledHeightfields Grid { get; }
        internal DrainageFields After { get; }
        internal DrainageFields Before => Input.Input.Input;
        internal Changes Modified { get; }
        internal Comparison Residual { get; }
        internal double Seconds { get; }
        internal double LandRms => Grid.LandSamples == 0 ? 0d : Math.Sqrt(Modified.SumSquares / Grid.LandSamples);
        internal double ChangedRms => Modified.Modified == 0 ? 0d : Math.Sqrt(Modified.SumSquares / Modified.Modified);

        private LocalConditionedFields(DepressionTreatmentPlan input, ResampledHeightfields grid, DrainageFields after,
            Changes changes, Comparison comparison, double seconds)
        {
            Input = input; Grid = grid; After = after; Modified = changes; Residual = comparison; Seconds = seconds;
        }

        private static bool Nonnegative(double v) => double.IsFinite(v) && v >= 0d;

        private static void Progress(string message, double fraction)
        {
            if (EditorUtility.DisplayCancelableProgressBar("Reassess local conditioning", message, Mathf.Clamp01((float)fraction)))
                throw new OperationCanceledException("Local conditioning canceled.");
        }

        private static void ValidatePair(DrainageFields before, DrainageFields after)
        {
            var a = before.Input;
            var b = after.Input;
            if (a.Width != b.Width || a.Depth != b.Depth || a.Spacing != b.Spacing
                || a.PreviewWidth != b.PreviewWidth || a.PreviewDepth != b.PreviewDepth || a.Cubic != b.Cubic
                || a.LandSamples != b.LandSamples || a.OceanSamples != b.OceanSamples || a.MixedSamples != b.MixedSamples
                || before.LandAreaUnits != after.LandAreaUnits || before.OceanOutlets != after.OceanOutlets
                || before.LakeOutlets != after.LakeOutlets || before.EdgeOutlets != after.EdgeOutlets)
                throw new InvalidDataException("Conditioning changed the grid, water classification or terminal-cell set.");
        }

        private static Comparison Compare(DepressionTreatmentPlan plan, DrainageFields after)
        {
            var before = plan.Input.Input;
            ValidatePair(before, after);
            var g = before.Input;
            var comparison = new Comparison();
            var residual = new int[plan.Count];
            int[] oldLabels = null, newLabels = null;
            var total = (long)g.BlocksX * g.BlocksZ;
            const int block = ResampledHeightfields.BLOCK_SIZE;
            for (var bz = 0; bz < g.BlocksZ; bz++)
                for (var bx = 0; bx < g.BlocksX; bx++)
                {
                    Progress("Compare original and conditioned depression membership", ((long)bz * g.BlocksX + bx) / (double)total);
                    var x = bx * block; var z = bz * block;
                    var w = Math.Min(block, g.Width - x); var d = Math.Min(block, g.Depth - z);
                    var count = w * d;
                    if (oldLabels == null || oldLabels.Length != count)
                    {
                        oldLabels = new int[count];
                        newLabels = new int[count];
                    }
                    before.ReadDepressionLabels(x, z, w, d, oldLabels);
                    after.ReadDepressionLabels(x, z, w, d, newLabels);
                    for (var j = 0; j < count; j++)
                    {
                        var old = oldLabels[j]; var next = newLabels[j];
                        if (old == 0 && next == 0) continue;
                        var gx = x + j % w; var gz = z + j / w;
                        var units = (ulong)((gx == 0 || gx == g.Width - 1 ? 1 : 2)
                            * (gz == 0 || gz == g.Depth - 1 ? 1 : 2));
                        if (old != 0) comparison.BeforeArea += units;
                        if (next != 0)
                        {
                            comparison.AfterArea += units;
                            if (old != 0) residual[old - 1]++;
                            else
                            {
                                comparison.NewRaisedSamples++;
                                comparison.NewRaisedArea += units;
                            }
                        }
                    }
                }

            // IDs are local to each analysis. Compare footprint membership,
            // not equality of numeric depression IDs across the two graphs.
            for (var id = 1; id <= plan.Count; id++)
            {
                var p = plan.Get(id);
                if (!(p.Kind == DepressionTreatmentPlan.Decision.Correct && p.Why == DepressionTreatmentPlan.Reason.LocalFill)
                    && !(p.Kind == DepressionTreatmentPlan.Decision.Breach && p.Why == DepressionTreatmentPlan.Reason.LocalNotch)) continue;
                var remaining = residual[id - 1];
                if (remaining == 0) comparison.FullyResolved++;
                else if (remaining < plan.Input.Get(id).Count) comparison.PartlyResolved++;
                else comparison.StillRaised++;
            }
            return comparison;
        }

        internal static LocalConditionedFields Build(DepressionTreatmentPlan input, TerrainFeatureDocument features,
            string directory, out float[] heights, out byte[] types, out float[] delta, out Color32[][] drainagePixels)
        {
            var watch = Stopwatch.StartNew();
            var g = input.Input.Input.Input;
            var admission = DrainageFields.AdmissionError(g);
            if (admission != null) throw new InvalidOperationException(admission);
            // Derived block files plus the existing drainage worker's
            // worst-case data, previews, state and catalog overhead.
            var disk = checked(g.SampleCount * (5L + 21L) + g.LandSamples * 28L
                + 40L * g.PreviewWidth * g.PreviewDepth + 128L * MIB);
            if (new DriveInfo(Path.GetPathRoot(Path.GetFullPath(directory))).AvailableFreeSpace < disk)
                throw new IOException("Insufficient disk space for local conditioning and reassessment.");
            var changes = new Changes();
            ResampledHeightfields grid = null;
            try
            {
                grid = input.BuildLocalGrid(features, directory, changes, out heights, out types, out delta);
                // Local map/region arrays are no longer retained by the
                // builder. The original global drainage worker is reused.
                var after = DrainageFields.Build(grid, directory, out drainagePixels);
                var comparison = Compare(input, after);
                return new LocalConditionedFields(input, grid, after, changes, comparison, watch.Elapsed.TotalSeconds);
            }
            catch
            {
                grid?.Dispose();
                throw;
            }
        }

        internal void WriteCheckpoint(BinaryWriter w, float[] heights, byte[] types, float[] delta)
        {
            w.Write(Input.Identity); w.Write(Input.FeatureKey); w.Write(Input.OverrideKey);
            Input.Applied.Write(w);
            Grid.WriteCheckpoint(w, heights, types);
            After.WriteCheckpoint(w);
            Modified.Write(w); Residual.Write(w); w.Write(Seconds);
            WorldPipelineCheckpoints.WriteFloats(w, delta);
        }

        internal static LocalConditionedFields ReadCheckpoint(DepressionTreatmentPlan input, string directory,
            BinaryReader r, out float[] heights, out byte[] types, out float[] delta)
        {
            if (r.ReadString() != input.Identity || r.ReadString() != input.FeatureKey
                || r.ReadString() != input.OverrideKey || !DepressionTreatmentPlan.Settings.Read(r).Equals(input.Applied))
                throw new InvalidDataException("Local conditioning belongs to a different applied treatment plan.");
            var g = input.Input.Input.Input;
            var grid = ResampledHeightfields.ReadCheckpoint(g.Input, g.Definition, directory, r, out heights, out types);
            try
            {
                var after = DrainageFields.ReadCheckpoint(grid, directory, r);
                ValidatePair(input.Input.Input, after);
                var changes = Changes.Read(r, input);
                var comparison = Comparison.Read(r, changes, input.Input.Input, after);
                var seconds = r.ReadDouble();
                if (!Nonnegative(seconds)) throw new InvalidDataException("Invalid conditioning duration.");
                delta = WorldPipelineCheckpoints.ReadFloats(r, heights.Length);
                foreach (var value in delta)
                    if (!float.IsFinite(value) || value > changes.MaxRaise || value < -changes.MaxCut)
                    {
                        // Preview float conversion can round a double delta
                        // by one float ulp, so compare to the float bounds.
                        if (!float.IsFinite(value) || value > (float)changes.MaxRaise || value < -(float)changes.MaxCut)
                            throw new InvalidDataException("Invalid conditioning delta preview.");
                    }
                return new LocalConditionedFields(input, grid, after, changes, comparison, seconds);
            }
            catch
            {
                grid.Dispose();
                throw;
            }
        }

        public void Dispose() => Grid.Dispose();
    }
}
