using System;
using System.Diagnostics;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    internal sealed class RunoffFields
    {
        private const int BLOCK = ResampledHeightfields.BLOCK_SIZE;
        private static readonly int[] DX = { 1, 1, 0, -1, -1, -1, 0, 1 };
        private static readonly int[] DZ = { 0, 1, 1, 1, 0, -1, -1, -1 };
        private readonly string _directory;
        internal LocalConditionedFields Input { get; }
        internal string ConditioningKey { get; }
        internal string EnvironmentKey { get; }
        internal double InputWeightedUnits { get; private set; }
        internal double OceanWeightedUnits { get; private set; }
        internal double LakeWeightedUnits { get; private set; }
        internal double EdgeWeightedUnits { get; private set; }
        internal double MaxWeightedUnits { get; private set; }
        internal ulong MissingLandUnits { get; private set; }
        internal ulong OceanMissingUnits { get; private set; }
        internal ulong LakeMissingUnits { get; private set; }
        internal ulong EdgeMissingUnits { get; private set; }
        internal uint MaxMissingUnits { get; private set; }
        internal long MissingLandSamples { get; private set; }
        internal double Seconds { get; private set; }
        internal double WeightedSquareKilometres(double units)
            => units * Input.Grid.Spacing * (double)Input.Grid.Spacing / 4000000d;

        internal readonly struct Sample
        {
            internal readonly double WeightedUnits;
            internal readonly uint MissingUnits;
            internal Sample(double weightedUnits, uint missingUnits)
            { WeightedUnits = weightedUnits; MissingUnits = missingUnits; }
        }

        private RunoffFields(LocalConditionedFields input, string conditioningKey, string environmentKey, string directory)
        { Input = input; ConditioningKey = conditioningKey; EnvironmentKey = environmentKey; _directory = directory; }

        internal static long EstimatedWorkingBytes(ResampledHeightfields grid)
            => checked(18L * grid.SampleCount + 32L * grid.PreviewWidth * grid.PreviewDepth + 128L * 1024L * 1024L);

        internal static string AdmissionError(ResampledHeightfields grid)
        {
            if (grid == null) return "Apply local conditioning first.";
            if (grid.SampleCount > DrainageFields.MAX_SAMPLES) return "Runoff exceeds the 128 million sample limit.";
            var estimate = EstimatedWorkingBytes(grid);
            if (estimate > 4096L * 1024L * 1024L) return "Runoff working-set estimate exceeds 4 GiB.";
            var physical = (long)SystemInfo.systemMemorySize * 1024L * 1024L;
            return physical > 0 && estimate > physical / 2 ? "Runoff working-set estimate exceeds half of system memory." : null;
        }

        private static void Progress(string message, double fraction)
        {
            if (EditorUtility.DisplayCancelableProgressBar("Climate-weighted runoff", message, Mathf.Clamp01((float)fraction)))
                throw new OperationCanceledException("Runoff calculation canceled.");
        }

        private static string BlockPath(string directory, int bx, int bz) => Path.Combine(directory, $"r_{bx}_{bz}.bin");

        internal static RunoffFields Build(LocalConditionedFields input, AzgaarEnvironmentalFields environment,
            string conditioningKey, string environmentKey, string directory, out Color32[][] pixels)
        {
            var g = input.Grid;
            var admission = AdmissionError(g);
            if (admission != null) throw new InvalidOperationException(admission);
            var watch = Stopwatch.StartNew();
            var result = new RunoffFields(input, conditioningKey, environmentKey, directory);
            var w = g.Width; var d = g.Depth; var n = checked((int)g.SampleCount);
            var direction = new byte[n]; var indegree = new byte[n]; var queue = new int[checked((int)g.LandSamples)];
            var weighted = new double[n]; var missing = new uint[n];
            var totalBlocks = (long)g.BlocksX * g.BlocksZ;
            for (var bz = 0; bz < g.BlocksZ; bz++)
                for (var bx = 0; bx < g.BlocksX; bx++)
                {
                    Progress("Read conditioned directions", 0.15d * ((long)bz * g.BlocksX + bx) / totalBlocks);
                    var bw = Math.Min(BLOCK, w - bx * BLOCK); var bd = Math.Min(BLOCK, d - bz * BLOCK);
                    var data = input.After.ReadDirectionBlock(bx, bz);
                    for (var row = 0; row < bd; row++)
                        Array.Copy(data, row * bw, direction, (bz * BLOCK + row) * w + bx * BLOCK, bw);
                }
            long land = 0; ulong area = 0;
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Seed climate and dependencies", 0.15d + 0.25d * i / n);
                var dir = direction[i];
                if (dir == DrainageFields.OCEAN || dir == DrainageFields.LAKE) continue;
                if (dir > DrainageFields.EDGE_OUTLET) throw new InvalidDataException("Invalid conditioned drainage direction.");
                land++;
                var units = DrainageFields.LocalArea(i, w, d); area += units;
                var x = i % w; var z = i / w;
                var climate = environment.SampleAt(g.MinX + x * (double)g.Spacing, g.MinZ + z * (double)g.Spacing);
                if (climate.HasClimate) { weighted[i] = units * (double)climate.PrecipitationIndex; result.InputWeightedUnits += weighted[i]; }
                else { missing[i] = units; result.MissingLandUnits += units; result.MissingLandSamples++; }
                if (dir < 8)
                {
                    var receiver = DrainageFields.Receiver(i, dir, w);
                    var rx = x + DX[dir]; var rz = z + DZ[dir];
                    if ((uint)rx >= (uint)w || (uint)rz >= (uint)d
                        || direction[receiver] > DrainageFields.EDGE_OUTLET)
                        throw new InvalidDataException("Invalid conditioned drainage receiver.");
                    indegree[receiver]++;
                }
            }
            if (land != g.LandSamples || area != input.After.LandAreaUnits)
                throw new InvalidDataException("Conditioned drainage land area mismatch.");
            var head = 0; var tail = 0;
            for (var i = 0; i < n; i++) if (direction[i] <= DrainageFields.EDGE_OUTLET && indegree[i] == 0) queue[tail++] = i;
            while (head < tail)
            {
                if ((head & 65535) == 0) Progress("Accumulate precipitation", 0.40d + 0.30d * head / Math.Max(1, queue.Length));
                var i = queue[head++]; var dir = direction[i]; var value = weighted[i]; var absent = missing[i];
                result.MaxWeightedUnits = Math.Max(result.MaxWeightedUnits, value);
                result.MaxMissingUnits = Math.Max(result.MaxMissingUnits, absent);
                if (dir < 8)
                {
                    var receiver = DrainageFields.Receiver(i, dir, w);
                    weighted[receiver] += value; missing[receiver] = checked(missing[receiver] + absent);
                    if (--indegree[receiver] == 0) queue[tail++] = receiver;
                }
                else if (dir == DrainageFields.OCEAN_OUTLET) { result.OceanWeightedUnits += value; result.OceanMissingUnits += absent; }
                else if (dir == DrainageFields.LAKE_OUTLET) { result.LakeWeightedUnits += value; result.LakeMissingUnits += absent; }
                else { result.EdgeWeightedUnits += value; result.EdgeMissingUnits += absent; }
            }
            if (head != queue.Length) throw new InvalidDataException("Conditioned drainage graph contains a cycle or unresolved dependency.");
            result.ValidateMetrics();
            var pw = g.PreviewWidth; var pd = g.PreviewDepth;
            var maxW = new double[pw * pd]; var maxM = new uint[pw * pd];
            for (var z = 0; z < d; z++)
            {
                if ((z & 31) == 0) Progress("Pool runoff overview", 0.70d + 0.10d * z / d);
                var row = DrainageFields.MapIndex(z, d, pd) * pw;
                for (var x = 0; x < w; x++)
                {
                    var i = z * w + x; if (direction[i] > DrainageFields.EDGE_OUTLET) continue;
                    var p = row + DrainageFields.MapIndex(x, w, pw);
                    maxW[p] = Math.Max(maxW[p], weighted[i]); maxM[p] = Math.Max(maxM[p], missing[i]);
                }
            }
            pixels = new[] { new Color32[pw * pd], new Color32[pw * pd] };
            var scaleW = Math.Log(1d + result.WeightedSquareKilometres(result.MaxWeightedUnits));
            var scaleM = Math.Log(1d + input.After.AreaSquareMetres(result.MaxMissingUnits) / 1000000d);
            var dark = new Color32(32, 44, 37, 255);
            for (var z = 0; z < pd; z++)
            {
                if ((z & 31) == 0) Progress("Colour runoff overview", 0.80d + 0.05d * z / pd);
                for (var x = 0; x < pw; x++)
                {
                    var i = DrainageFields.MapIndex(z, pd, d) * w + DrainageFields.MapIndex(x, pw, w); var p = z * pw + x;
                    if (direction[i] > DrainageFields.EDGE_OUTLET)
                    { pixels[0][p] = pixels[1][p] = direction[i] == DrainageFields.OCEAN ? new Color32(38, 65, 92, 255) : new Color32(75, 120, 166, 255); continue; }
                    var vw = Math.Max(maxW[p], weighted[i]); var vm = Math.Max(maxM[p], missing[i]);
                    var tw = scaleW == 0d ? 0f : (float)(Math.Log(1d + result.WeightedSquareKilometres(vw)) / scaleW);
                    var tm = scaleM == 0d ? 0f : (float)(Math.Log(1d + input.After.AreaSquareMetres(vm) / 1000000d) / scaleM);
                    pixels[0][p] = Color32.Lerp(dark, new Color32(98, 231, 245, 255), tw);
                    pixels[1][p] = Color32.Lerp(dark, new Color32(255, 154, 62, 255), tm);
                }
            }
            var scratch = new byte[BLOCK * sizeof(double)];
            for (var bz = 0; bz < g.BlocksZ; bz++)
                for (var bx = 0; bx < g.BlocksX; bx++)
                {
                    Progress("Write runoff blocks", 0.85d + 0.13d * ((long)bz * g.BlocksX + bx) / totalBlocks);
                    var x = bx * BLOCK; var z = bz * BLOCK; var bw = Math.Min(BLOCK, w - x); var bd = Math.Min(BLOCK, d - z);
                    WorldPipelineCheckpoints.WriteFile(BlockPath(directory, bx, bz), writer =>
                    {
                        DrainageFields.WritePlane(writer, weighted, 8, w, x, z, bw, bd, scratch);
                        DrainageFields.WritePlane(writer, missing, 4, w, x, z, bw, bd, scratch);
                    });
                }
            result.Seconds = watch.Elapsed.TotalSeconds;
            return result;
        }

        private void ValidateMetrics()
        {
            var tolerance = 1e-8d * Math.Max(1d, InputWeightedUnits);
            if (!double.IsFinite(InputWeightedUnits) || InputWeightedUnits < 0d
                || !double.IsFinite(OceanWeightedUnits) || OceanWeightedUnits < 0d
                || !double.IsFinite(LakeWeightedUnits) || LakeWeightedUnits < 0d
                || !double.IsFinite(EdgeWeightedUnits) || EdgeWeightedUnits < 0d
                || !double.IsFinite(MaxWeightedUnits) || MaxWeightedUnits < 0d || MaxWeightedUnits > InputWeightedUnits + tolerance
                || Math.Abs(InputWeightedUnits - (OceanWeightedUnits + LakeWeightedUnits + EdgeWeightedUnits)) > tolerance
                || MissingLandUnits > Input.After.LandAreaUnits || OceanMissingUnits > MissingLandUnits
                || LakeMissingUnits > MissingLandUnits || EdgeMissingUnits > MissingLandUnits
                || OceanMissingUnits + LakeMissingUnits + EdgeMissingUnits != MissingLandUnits
                || MaxMissingUnits > MissingLandUnits || MissingLandSamples < 0 || MissingLandSamples > Input.Grid.LandSamples
                || !double.IsFinite(Seconds) || Seconds < 0d)
                throw new InvalidDataException("Invalid runoff metrics or conservation failure.");
        }

        private readonly struct SampleRequest
        {
            internal readonly int Block, Local, Output;
            internal SampleRequest(int block, int local, int output)
            { Block = block; Local = local; Output = output; }
        }

        internal Sample[] ReadSamples(int[] indices)
        {
            var g = Input.Grid;
            var requests = new SampleRequest[indices.Length];
            var samples = new Sample[indices.Length];
            for (var i = 0; i < indices.Length; i++)
            {
                var index = indices[i];
                if (index < 0 || index >= g.SampleCount) throw new ArgumentOutOfRangeException(nameof(indices));
                var x = index % g.Width; var z = index / g.Width;
                var bx = x / BLOCK; var bz = z / BLOCK;
                var bw = Math.Min(BLOCK, g.Width - bx * BLOCK);
                requests[i] = new SampleRequest(bz * g.BlocksX + bx, (z - bz * BLOCK) * bw + x - bx * BLOCK, i);
            }
            Array.Sort(requests, (a, b) =>
            {
                var c = a.Block.CompareTo(b.Block);
                return c != 0 ? c : a.Local.CompareTo(b.Local);
            });
            var start = 0;
            while (start < requests.Length)
            {
                if (EditorUtility.DisplayCancelableProgressBar("Valley climate", "Read runoff samples",
                    0.75f * start / requests.Length)) throw new OperationCanceledException("Valley climate canceled.");
                var block = requests[start].Block; var bx = block % g.BlocksX; var bz = block / g.BlocksX;
                var bw = Math.Min(BLOCK, g.Width - bx * BLOCK); var bd = Math.Min(BLOCK, g.Depth - bz * BLOCK);
                var n = bw * bd;
                using var reader = new BinaryReader(File.OpenRead(BlockPath(_directory, bx, bz)));
                if (reader.BaseStream.Length != 12L * n) throw new InvalidDataException("Invalid runoff block length.");
                while (start < requests.Length && requests[start].Block == block)
                {
                    var request = requests[start++];
                    reader.BaseStream.Position = 8L * request.Local; var weighted = reader.ReadDouble();
                    reader.BaseStream.Position = 8L * n + 4L * request.Local;
                    samples[request.Output] = new Sample(weighted, reader.ReadUInt32());
                }
            }
            return samples;
        }

        internal Sample ReadSample(int index)
        {
            var g = Input.Grid;
            if (index < 0 || index >= g.SampleCount) throw new ArgumentOutOfRangeException(nameof(index));
            var x = index % g.Width; var z = index / g.Width; var bx = x / BLOCK; var bz = z / BLOCK;
            var bw = Math.Min(BLOCK, g.Width - bx * BLOCK); var bd = Math.Min(BLOCK, g.Depth - bz * BLOCK);
            var n = bw * bd; var i = (z - bz * BLOCK) * bw + x - bx * BLOCK;
            using var reader = new BinaryReader(File.OpenRead(BlockPath(_directory, bx, bz)));
            if (reader.BaseStream.Length != 12L * n) throw new InvalidDataException("Invalid runoff block length.");
            reader.BaseStream.Position = 8L * i; var value = reader.ReadDouble();
            reader.BaseStream.Position = 8L * n + 4L * i;
            return new Sample(value, reader.ReadUInt32());
        }

        internal void WriteCheckpoint(BinaryWriter writer, Color32[][] pixels)
        {
            var g = Input.Grid;
            writer.Write(ConditioningKey); writer.Write(EnvironmentKey); writer.Write(g.Width); writer.Write(g.Depth); writer.Write(g.Spacing);
            writer.Write(InputWeightedUnits); writer.Write(OceanWeightedUnits); writer.Write(LakeWeightedUnits); writer.Write(EdgeWeightedUnits); writer.Write(MaxWeightedUnits);
            writer.Write(MissingLandUnits); writer.Write(OceanMissingUnits); writer.Write(LakeMissingUnits); writer.Write(EdgeMissingUnits);
            writer.Write(MaxMissingUnits); writer.Write(MissingLandSamples); writer.Write(Seconds); writer.Write(g.PreviewWidth); writer.Write(g.PreviewDepth);
            foreach (var plane in pixels) foreach (var c in plane) { writer.Write(c.r); writer.Write(c.g); writer.Write(c.b); writer.Write(c.a); }
        }

        internal static RunoffFields ReadCheckpoint(LocalConditionedFields input, string conditioningKey, string environmentKey,
            string directory, BinaryReader reader, out Color32[][] pixels)
        {
            if (string.IsNullOrEmpty(conditioningKey) || string.IsNullOrEmpty(environmentKey)
                || reader.ReadString() != conditioningKey || reader.ReadString() != environmentKey)
                throw new InvalidDataException("Runoff inputs changed; rebuild runoff.");
            var g = input.Grid;
            if (reader.ReadInt32() != g.Width || reader.ReadInt32() != g.Depth || reader.ReadInt32() != g.Spacing)
                throw new InvalidDataException("Runoff grid differs.");
            var result = new RunoffFields(input, conditioningKey, environmentKey, directory)
            {
                InputWeightedUnits = reader.ReadDouble(), OceanWeightedUnits = reader.ReadDouble(), LakeWeightedUnits = reader.ReadDouble(),
                EdgeWeightedUnits = reader.ReadDouble(), MaxWeightedUnits = reader.ReadDouble(), MissingLandUnits = reader.ReadUInt64(),
                OceanMissingUnits = reader.ReadUInt64(), LakeMissingUnits = reader.ReadUInt64(), EdgeMissingUnits = reader.ReadUInt64(),
                MaxMissingUnits = reader.ReadUInt32(), MissingLandSamples = reader.ReadInt64(), Seconds = reader.ReadDouble()
            };
            result.ValidateMetrics();
            if (reader.ReadInt32() != g.PreviewWidth || reader.ReadInt32() != g.PreviewDepth)
                throw new InvalidDataException("Invalid runoff preview dimensions.");
            pixels = new[] { new Color32[g.PreviewWidth * g.PreviewDepth], new Color32[g.PreviewWidth * g.PreviewDepth] };
            foreach (var plane in pixels) for (var i = 0; i < plane.Length; i++) plane[i] = new Color32(reader.ReadByte(), reader.ReadByte(), reader.ReadByte(), reader.ReadByte());
            if (Directory.GetFiles(directory, "r_*.bin").Length != g.BlocksX * g.BlocksZ)
                throw new InvalidDataException("Invalid runoff block count.");
            for (var bz = 0; bz < g.BlocksZ; bz++) for (var bx = 0; bx < g.BlocksX; bx++)
            {
                var bw = Math.Min(BLOCK, g.Width - bx * BLOCK); var bd = Math.Min(BLOCK, g.Depth - bz * BLOCK);
                var path = BlockPath(directory, bx, bz);
                if (!File.Exists(path) || new FileInfo(path).Length != 12L * bw * bd)
                    throw new InvalidDataException("Missing or invalid runoff block.");
            }
            return result;
        }
    }
}
