using System;
using System.Diagnostics;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    internal sealed class ValleyNetwork
    {
        internal const int MAX_SELECTED_SAMPLES = 2000000, MAX_SEGMENTS = 100000;
        internal const double DEFAULT_MINIMUM_AREA = 1d;
        internal enum Rank : byte { Secondary = 1, Major = 2, Principal = 3 }
        internal readonly struct ClimateSample
        {
            internal readonly double WeightedUnits;
            internal readonly uint MissingUnits;
            internal ClimateSample(double weightedUnits, uint missingUnits)
            { WeightedUnits = weightedUnits; MissingUnits = missingUnits; }
            internal double KnownAreaMean(uint areaUnits)
                => areaUnits > MissingUnits ? WeightedUnits / (areaUnits - MissingUnits) : double.NaN;
        }

        internal sealed class ClimateAttributes
        {
            private readonly ClimateSample[] _samples;
            internal ValleyNetwork Network { get; }
            internal RunoffFields Runoff { get; }
            internal float MaximumPrecipitation { get; }
            internal ClimateAttributes(ValleyNetwork network, RunoffFields runoff, float maximumPrecipitation, ClimateSample[] samples)
            { Network = network; Runoff = runoff; MaximumPrecipitation = maximumPrecipitation; _samples = samples; }
            internal ClimateSample GetSegment(int id) => _samples[id - 1];
        }
        internal readonly struct Segment
        {
            internal readonly int ID, First, Count, DownstreamID;
            internal readonly Rank Kind;
            internal readonly uint MaxAreaUnits;
            internal readonly double LengthMetres;
            internal readonly byte TerminalDirection;
            internal Segment(int id, int first, int count, int downstreamID, Rank kind, uint maxAreaUnits, double lengthMetres, byte terminalDirection)
            { ID = id; First = first; Count = count; DownstreamID = downstreamID; Kind = kind; MaxAreaUnits = maxAreaUnits; LengthMetres = lengthMetres; TerminalDirection = terminalDirection; }
        }
        private readonly int[] _indices, _previewIndices, _previewSegments;
        private readonly Segment[] _segments;
        private readonly int[] _ranks, _outlets;
        internal LocalConditionedFields Input { get; }
        internal double MinimumArea { get; }
        internal int SelectedSamples => _indices.Length;
        internal int SegmentCount => _segments.Length;
        internal long ResultBytes => 4L * _indices.Length + 8L * _previewIndices.Length + 3L * sizeof(int) * 2 + 40L * _segments.Length;
        internal int OutletCount { get; }
        internal double TotalLengthMetres { get; }
        internal double Seconds { get; }
        internal int RankCount(int rank) => _ranks[rank - 1];
        internal int TerminalCount(int kind) => _outlets[kind - 8];
        private ValleyNetwork(LocalConditionedFields input, double minimum, int[] indices, Segment[] segments,
            int[] previewIndices, int[] previewSegments, int[] ranks, int[] outlets, int outletCount, double length, double seconds)
        { Input = input; MinimumArea = minimum; _indices = indices; _segments = segments; _previewIndices = previewIndices;
            _previewSegments = previewSegments; _ranks = ranks; _outlets = outlets; OutletCount = outletCount; TotalLengthMetres = length; Seconds = seconds; }

        internal void WriteCheckpoint(BinaryWriter writer, Color32[] pixels)
        {
            writer.Write(MinimumArea); writer.Write(OutletCount); writer.Write(TotalLengthMetres); writer.Write(Seconds);
            WorldPipelineCheckpoints.WritePlane(writer, _indices);
            writer.Write(_segments.Length);
            foreach (var segment in _segments)
            {
                writer.Write(segment.ID); writer.Write(segment.First); writer.Write(segment.Count); writer.Write(segment.DownstreamID);
                writer.Write((byte)segment.Kind); writer.Write(segment.MaxAreaUnits); writer.Write(segment.LengthMetres);
                writer.Write(segment.TerminalDirection);
            }
            WorldPipelineCheckpoints.WritePlane(writer, _previewIndices);
            WorldPipelineCheckpoints.WritePlane(writer, _previewSegments);
            WorldPipelineCheckpoints.WritePlane(writer, _ranks);
            WorldPipelineCheckpoints.WritePlane(writer, _outlets);
            var g = Input.Grid;
            WorldPipelineCheckpoints.WritePreviews(writer, new[] { pixels }, g.PreviewWidth, g.PreviewDepth);
        }

        internal static ValleyNetwork ReadCheckpoint(LocalConditionedFields input, BinaryReader reader, out Color32[] pixels)
        {
            var minimum = reader.ReadDouble(); var outletCount = reader.ReadInt32();
            var length = reader.ReadDouble(); var seconds = reader.ReadDouble();
            if (!double.IsFinite(minimum) || minimum < .1d || minimum > 100d || outletCount < 0
                || !double.IsFinite(length) || length < 0d || !double.IsFinite(seconds) || seconds < 0d)
                throw new InvalidDataException("Invalid valley checkpoint metrics.");
            var position = reader.BaseStream.Position;
            var count = reader.ReadInt32();
            if (count < 0 || count > MAX_SELECTED_SAMPLES || count > input.Grid.SampleCount)
                throw new InvalidDataException("Invalid valley sample count.");
            reader.BaseStream.Position = position;
            var indices = WorldPipelineCheckpoints.ReadNewPlane<int>(reader, count);
            foreach (var index in indices)
                if (index < 0 || index >= input.Grid.SampleCount) throw new InvalidDataException("Invalid valley sample index.");
            var segmentCount = reader.ReadInt32();
            if (segmentCount < 0 || segmentCount > MAX_SEGMENTS || segmentCount > count)
                throw new InvalidDataException("Invalid valley segment count.");
            var segments = new Segment[segmentCount];
            var first = 0;
            for (var i = 0; i < segmentCount; i++)
            {
                var id = reader.ReadInt32(); var start = reader.ReadInt32(); var size = reader.ReadInt32();
                var downstream = reader.ReadInt32(); var kind = reader.ReadByte(); var maxArea = reader.ReadUInt32();
                var metres = reader.ReadDouble(); var terminal = reader.ReadByte();
                if (id != i + 1 || start != first || size <= 0 || size > count - start
                    || downstream < 0 || downstream > segmentCount || downstream == id
                    || kind < (byte)Rank.Secondary || kind > (byte)Rank.Principal
                    || !double.IsFinite(metres) || metres < 0d || terminal != 255 && (terminal < 8 || terminal > 10))
                    throw new InvalidDataException("Invalid valley segment.");
                segments[i] = new Segment(id, start, size, downstream, (Rank)kind, maxArea, metres, terminal);
                first += size;
            }
            if (first != count || outletCount > segmentCount) throw new InvalidDataException("Invalid valley coverage.");
            var g = input.Grid;
            var previewCount = checked(g.PreviewWidth * g.PreviewDepth);
            var previewIndices = WorldPipelineCheckpoints.ReadNewPlane<int>(reader, previewCount);
            var previewSegments = WorldPipelineCheckpoints.ReadNewPlane<int>(reader, previewCount);
            var ranks = WorldPipelineCheckpoints.ReadNewPlane<int>(reader, 3);
            var outlets = WorldPipelineCheckpoints.ReadNewPlane<int>(reader, 3);
            for (var i = 0; i < previewCount; i++)
                if (previewIndices[i] < -1 || previewIndices[i] >= g.SampleCount
                    || previewSegments[i] < 0 || previewSegments[i] > segmentCount
                    || (previewIndices[i] < 0) != (previewSegments[i] == 0))
                    throw new InvalidDataException("Invalid valley preview reference.");
            pixels = WorldPipelineCheckpoints.ReadPreviews(reader, g.PreviewWidth, g.PreviewDepth, 1)[0];
            return new ValleyNetwork(input, minimum, indices, segments, previewIndices, previewSegments,
                ranks, outlets, outletCount, length, seconds);
        }
        internal Segment GetSegment(int id)
        {
            if (id < 1 || id > _segments.Length) throw new ArgumentOutOfRangeException(nameof(id));
            return _segments[id - 1];
        }
        internal int GetSampleIndex(int id, int offset)
        {
            var s = GetSegment(id);
            if ((uint)offset >= (uint)s.Count) throw new ArgumentOutOfRangeException(nameof(offset));
            return _indices[s.First + offset];
        }
        internal static long EstimatedWorkingBytes(ResampledHeightfields grid)
            => checked(10L * grid.SampleCount + 8L * MAX_SELECTED_SAMPLES + 160L * MAX_SEGMENTS
                + 16L * grid.PreviewWidth * grid.PreviewDepth + 128L * 1024L * 1024L);
        internal static string AdmissionError(ResampledHeightfields grid)
        {
            if (grid == null || grid.Width < 2 || grid.Depth < 2) return "Apply a valid conditioned grid first.";
            if (grid.SampleCount > DrainageFields.MAX_SAMPLES) return "Valley analysis exceeds the canonical sample limit.";
            var estimate = EstimatedWorkingBytes(grid);
            if (estimate > 4096L * 1024L * 1024L) return "Valley working-set estimate exceeds 4 GiB.";
            var memory = (long)SystemInfo.systemMemorySize * 1024L * 1024L;
            return memory > 0 && estimate > memory / 2 ? "Valley working-set estimate exceeds half of system memory." : null;
        }
        private static void Progress(string message, double fraction)
        {
            if (EditorUtility.DisplayCancelableProgressBar("Valley identification", message, Mathf.Clamp01((float)fraction)))
                throw new OperationCanceledException("Valley identification canceled.");
        }
        internal static Color32 Colour(Rank rank) => rank == Rank.Principal ? new Color32(216, 52, 54, 255)
            : rank == Rank.Major ? new Color32(242, 126, 60, 255) : new Color32(246, 195, 92, 255);
        internal static ValleyNetwork Build(LocalConditionedFields input, double minimumArea, out Color32[] pixels)
        {
            if (!double.IsFinite(minimumArea) || minimumArea < 0.1d || minimumArea > 100d) throw new ArgumentOutOfRangeException(nameof(minimumArea));
            var grid = input.Grid; var error = AdmissionError(grid);
            if (error != null) throw new InvalidOperationException(error);
            var watch = Stopwatch.StartNew(); var w = grid.Width; var d = grid.Depth; var n = checked((int)grid.SampleCount);
            var direction = new byte[n]; var area = new uint[n]; var indegree = new byte[n]; var membership = new int[n];
            byte[] blockDir = null; uint[] blockArea = null; var block = ResampledHeightfields.BLOCK_SIZE;
            var total = (long)grid.BlocksX * grid.BlocksZ;
            for (var bz = 0; bz < grid.BlocksZ; bz++) for (var bx = 0; bx < grid.BlocksX; bx++)
            {
                Progress("Read conditioned drainage", 0.20d * ((long)bz * grid.BlocksX + bx) / total);
                var bw = Math.Min(block, w - bx * block); var bd = Math.Min(block, d - bz * block); var count = bw * bd;
                if (blockDir == null || blockDir.Length != count) { blockDir = new byte[count]; blockArea = new uint[count]; }
                input.After.ReadValleyBlock(bx, bz, blockDir, blockArea);
                for (var row = 0; row < bd; row++)
                { var dest = (bz * block + row) * w + bx * block; Array.Copy(blockDir, row * bw, direction, dest, bw); Array.Copy(blockArea, row * bw, area, dest, bw); }
            }
            var selected = 0;
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Select candidate valleys", 0.20d + 0.12d * i / n);
                if (direction[i] <= DrainageFields.EDGE_OUTLET && input.After.AreaSquareMetres(area[i]) / 1000000d >= minimumArea)
                { membership[i] = -1; if (++selected > MAX_SELECTED_SAMPLES) throw new InvalidDataException("Too many selected valley samples; increase the minimum area."); }
            }
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Connect candidate valleys", 0.32d + 0.10d * i / n);
                if (membership[i] != -1 || direction[i] >= 8) continue;
                var receiver = DrainageFields.Receiver(i, direction[i], w);
                if (membership[receiver] != -1) throw new InvalidDataException("Selected valley path loses its downstream receiver.");
                indegree[receiver]++;
            }
            var starts = 0;
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Count valley reaches", 0.42d + 0.03d * i / n);
                if (membership[i] == -1 && indegree[i] != 1 && ++starts > MAX_SEGMENTS)
                    throw new InvalidDataException("Too many valley reaches; increase the minimum area.");
            }
            var canonical = new int[selected]; var segments = new Segment[starts]; var nextStarts = new int[starts]; Array.Fill(nextStarts, -1);
            var written = 0; var segmentCount = 0;
            for (var start = 0; start < n; start++)
            {
                if ((start & 65535) == 0) Progress("Trace candidate valley reaches", 0.45d + 0.30d * start / n);
                if (membership[start] != -1 || indegree[start] == 1) continue;
                var id = ++segmentCount; var first = written; var i = start; var maxArea = 0u; var length = 0d; var terminal = (byte)255; var nextStart = -1;
                while (true)
                {
                    if (membership[i] != -1) throw new InvalidDataException("Valley sample assigned twice.");
                    membership[i] = id; canonical[written++] = i; maxArea = Math.Max(maxArea, area[i]); var dir = direction[i];
                    if (dir >= 8) { terminal = dir; break; }
                    var receiver = DrainageFields.Receiver(i, dir, w);
                    length += grid.Spacing * ((dir & 1) == 0 ? 1d : Math.Sqrt(2d));
                    if (indegree[receiver] != 1) { nextStart = receiver; break; }
                    i = receiver;
                    if ((written & 65535) == 0) Progress("Trace candidate valley reaches", 0.45d + 0.30d * start / n);
                }
                var km2 = input.After.AreaSquareMetres(maxArea) / 1000000d;
                var rank = km2 >= 16d * minimumArea ? Rank.Principal : km2 >= 4d * minimumArea ? Rank.Major : Rank.Secondary;
                nextStarts[id - 1] = nextStart; segments[id - 1] = new Segment(id, first, written - first, 0, rank, maxArea, length, terminal);
            }
            if (written != selected || segmentCount != starts) throw new InvalidDataException("Valley segmentation did not cover the selected graph.");
            var ranks = new int[3]; var outlets = new int[3]; var outletCount = 0; var lengthTotal = 0d;
            for (var i = 0; i < segments.Length; i++)
            {
                if ((i & 65535) == 0) Progress("Link valley reaches", 0.75d + 0.03d * i / Math.Max(1, segments.Length));
                var s = segments[i]; var next = nextStarts[i] < 0 ? 0 : membership[nextStarts[i]];
                if (nextStarts[i] >= 0 && (next <= 0 || next == s.ID)) throw new InvalidDataException("Invalid downstream valley link.");
                segments[i] = new Segment(s.ID, s.First, s.Count, next, s.Kind, s.MaxAreaUnits, s.LengthMetres, s.TerminalDirection);
                ranks[(int)s.Kind - 1]++; lengthTotal += s.LengthMetres;
                if (s.TerminalDirection != 255) { outlets[s.TerminalDirection - 8]++; outletCount++; }
            }
            var pw = grid.PreviewWidth; var pd = grid.PreviewDepth; pixels = new Color32[pw * pd];
            var picks = new int[pixels.Length]; var pickIDs = new int[pixels.Length]; Array.Fill(picks, -1);
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Build valley overview", 0.78d + 0.20d * i / n);
                var id = membership[i]; if (id <= 0) continue;
                var p = DrainageFields.MapIndex(i / w, d, pd) * pw + DrainageFields.MapIndex(i % w, w, pw);
                var old = pickIDs[p]; var rank = segments[id - 1].Kind;
                if (old != 0 && ((byte)rank < (byte)segments[old - 1].Kind || rank == segments[old - 1].Kind && (id > old || id == old && i >= picks[p]))) continue;
                pickIDs[p] = id; picks[p] = i; pixels[p] = Colour(rank);
            }
            return new ValleyNetwork(input, minimumArea, canonical, segments, picks, pickIDs, ranks, outlets, outletCount, lengthTotal, watch.Elapsed.TotalSeconds);
        }
        internal ClimateAttributes BuildClimate(RunoffFields runoff, float maximumPrecipitation, out Color32[] pixels)
        {
            if (!ReferenceEquals(runoff.Input, Input))
                throw new InvalidOperationException("Runoff belongs to different conditioned terrain.");
            var indices = new int[SegmentCount];
            for (var i = 0; i < indices.Length; i++)
            {
                var segment = _segments[i];
                indices[i] = _indices[segment.First + segment.Count - 1];
            }
            var source = runoff.ReadSamples(indices);
            var samples = new ClimateSample[source.Length];
            for (var i = 0; i < source.Length; i++)
            {
                var s = source[i];
                if (s.MissingUnits > _segments[i].MaxAreaUnits || !double.IsFinite(s.WeightedUnits) || s.WeightedUnits < 0d)
                    throw new InvalidDataException("Valley climate sample is inconsistent with contributing area.");
                samples[i] = new ClimateSample(s.WeightedUnits, s.MissingUnits);
            }
            var result = new ClimateAttributes(this, runoff, maximumPrecipitation, samples);
            pixels = new Color32[_previewSegments.Length];
            for (var p = 0; p < pixels.Length; p++)
            {
                if ((p & 65535) == 0) Progress("Colour valley climate", 0.75d + 0.23d * p / Math.Max(1, pixels.Length));
                var id = _previewSegments[p];
                if (id == 0) continue;
                var sample = result.GetSegment(id);
                if (sample.MissingUnits != 0) { pixels[p] = new Color32(170, 170, 170, 255); continue; }
                var mean = sample.KnownAreaMean(_segments[id - 1].MaxAreaUnits);
                var t = maximumPrecipitation > 0f ? Mathf.Clamp01((float)(mean / maximumPrecipitation)) : 0f;
                pixels[p] = Color32.Lerp(new Color32(220, 147, 70, 255), new Color32(68, 173, 235, 255), t);
            }
            return result;
        }

        internal int PickPreview(double worldX, double worldZ, double metresPerPoint, out int canonicalIndex)
        {
            canonicalIndex = -1; var g = Input.Grid; var width = g.Definition.Width; var depth = g.Definition.Depth;
            var u = (worldX - g.MinX) / width; var v = (worldZ - g.MinZ) / depth;
            if (!double.IsFinite(u) || !double.IsFinite(v) || u < 0d || u > 1d || v < 0d || v > 1d) return 0;
            var pw = g.PreviewWidth; var pd = g.PreviewDepth; var sx = width / (pw - 1d); var sz = depth / (pd - 1d);
            var cx = (int)Math.Round(u * (pw - 1)); var cz = (int)Math.Round(v * (pd - 1));
            var radius = Math.Max(6d * metresPerPoint, 0.5d * Math.Sqrt(sx * sx + sz * sz));
            var rx = Math.Clamp((int)Math.Ceiling(radius / sx), 1, 8); var rz = Math.Clamp((int)Math.Ceiling(radius / sz), 1, 8);
            var best = radius * radius; var id = 0;
            for (var z = Math.Max(0, cz - rz); z <= Math.Min(pd - 1, cz + rz); z++)
                for (var x = Math.Max(0, cx - rx); x <= Math.Min(pw - 1, cx + rx); x++)
                {
                    var p = z * pw + x; var candidate = _previewSegments[p]; if (candidate == 0) continue;
                    var dx = g.MinX + x * sx - worldX; var dz = g.MinZ + z * sz - worldZ; var distance = dx * dx + dz * dz;
                    if (distance > best || distance == best && id != 0 && (candidate > id || candidate == id && _previewIndices[p] >= canonicalIndex)) continue;
                    best = distance; id = candidate; canonicalIndex = _previewIndices[p];
                }
            return id;
        }
    }
}
