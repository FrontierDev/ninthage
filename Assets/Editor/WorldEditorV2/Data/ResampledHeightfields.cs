using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>Owns the immutable, session-local canonical resampled grid.</summary>
    public sealed class ResampledHeightfields : IDisposable
    {
        public const int BLOCK_SIZE = 1024;
        public const int MAX_READ_SAMPLES = 4194304;
        public const long MAX_SAMPLES = 8000000000L;
        private const byte LAND = CoastlineConditionedFields.LAND;
        private const byte OCEAN = CoastlineConditionedFields.OCEAN;
        private const byte LAKE = CoastlineConditionedFields.INLAND_WATER;
        private readonly string _directory;
        private bool _disposed, _retainedCheckpoint;

        public ReconstructedHeightfields Input { get; }
        public WorldAuthoringDefinition Definition { get; }
        public int Spacing { get; }
        public bool Cubic { get; }
        public int Width { get; }
        public int Depth { get; }
        public double MinX => Definition.MinX;
        public double MinZ => Definition.MinZ;
        public int BlocksX => (Width - 1) / BLOCK_SIZE + 1;
        public int BlocksZ => (Depth - 1) / BLOCK_SIZE + 1;
        public long SampleCount => (long)Width * Depth;
        public long PayloadBytes => SampleCount * 5L;
        public int PreviewWidth { get; }
        public int PreviewDepth { get; }
        public long LandSamples { get; }
        public long OceanSamples { get; }
        public long LakeSamples => SampleCount - LandSamples - OceanSamples;
        public long LowLandSamples { get; }
        public long MixedSamples { get; }
        public float MinElevation { get; }
        public float MaxElevation { get; }

        private ResampledHeightfields(ReconstructedHeightfields input, WorldAuthoringDefinition definition,
            int spacing, bool cubic, int width, int depth, string directory, int previewWidth, int previewDepth,
            long land, long ocean, long lowLand, long mixed, float min, float max)
        {
            Input = input;
            Definition = definition;
            Spacing = spacing;
            Cubic = cubic;
            Width = width;
            Depth = depth;
            _directory = directory;
            PreviewWidth = previewWidth;
            PreviewDepth = previewDepth;
            LandSamples = land;
            OceanSamples = ocean;
            LowLandSamples = lowLand;
            MixedSamples = mixed;
            MinElevation = min;
            MaxElevation = max;
        }

        internal void RetainCheckpoint() => _retainedCheckpoint = true;

        internal void WriteCheckpoint(BinaryWriter writer, float[] previewElevation, byte[] previewTypes)
        {
            writer.Write(Spacing); writer.Write(Cubic); writer.Write(Width); writer.Write(Depth); writer.Write(PreviewWidth); writer.Write(PreviewDepth); writer.Write(LandSamples); writer.Write(OceanSamples); writer.Write(LowLandSamples); writer.Write(MixedSamples); writer.Write(MinElevation); writer.Write(MaxElevation);
            WorldPipelineCheckpoints.WriteFloats(writer, previewElevation); writer.Write(previewTypes);
        }

        internal static ResampledHeightfields ReadCheckpoint(ReconstructedHeightfields input, WorldAuthoringDefinition definition,
            string directory, BinaryReader reader, out float[] heights, out byte[] types)
        {
            var spacing = reader.ReadInt32(); var cubic = reader.ReadBoolean();
            var width = reader.ReadInt32(); var depth = reader.ReadInt32();
            var pw = reader.ReadInt32(); var pd = reader.ReadInt32();
            GetDimensions(definition, spacing, out var w, out var d);
            if (width != w || depth != d || pw < 2 || pd < 2 || pw > 2048 || pd > 2048
                || pw > SystemInfo.maxTextureSize || pd > SystemInfo.maxTextureSize)
                throw new InvalidDataException("Invalid resampled checkpoint dimensions.");
            var result = new ResampledHeightfields(input, definition, spacing, cubic, width, depth, directory,
                pw, pd, reader.ReadInt64(), reader.ReadInt64(), reader.ReadInt64(), reader.ReadInt64(), reader.ReadSingle(), reader.ReadSingle()) { _retainedCheckpoint = true };
            for (var bz = 0; bz < result.BlocksZ; bz++)
                for (var bx = 0; bx < result.BlocksX; bx++)
                {
                    var bw = Math.Min(BLOCK_SIZE, width - bx * BLOCK_SIZE);
                    var bd = Math.Min(BLOCK_SIZE, depth - bz * BLOCK_SIZE);
                    if (new FileInfo(BlockPath(directory, bx, bz)).Length != (long)bw * bd * 5L)
                        throw new InvalidDataException("Resampled checkpoint block length mismatch.");
                }
            heights = WorldPipelineCheckpoints.ReadFloats(reader, checked(pw * pd)); types = WorldPipelineCheckpoints.ReadBytes(reader, heights.Length);
            return result;
        }

        public static void GetDimensions(WorldAuthoringDefinition definition, int spacing,
            out int width, out int depth)
        {
            if (definition == null) throw new ArgumentNullException(nameof(definition));
            if (spacing != 1 && spacing != 2 && spacing != 4 && spacing != 8 && spacing != 16)
                throw new ArgumentOutOfRangeException(nameof(spacing));
            if (definition.ChunkSize != 256 || definition.ChunkSize % spacing != 0)
                throw new InvalidDataException("Resampling requires the shared 256 m tile grid.");
            var chunks = definition.MaxChunkExclusive - definition.MinChunk;
            if (chunks.x <= 0 || chunks.y <= 0) throw new InvalidDataException("Invalid world extent.");
            width = checked(chunks.x * (256 / spacing) + 1);
            depth = checked(chunks.y * (256 / spacing) + 1);
            if ((long)width * depth > MAX_SAMPLES)
                throw new InvalidDataException("Resampling exceeds the eight-billion-sample session limit.");
        }

        private static void Progress(string message, float fraction)
        {
            if (EditorUtility.DisplayCancelableProgressBar("Resampling", message, fraction))
                throw new OperationCanceledException("Resampling canceled.");
        }

        private static string BlockPath(string directory, int bx, int bz)
            => Path.Combine(directory, $"b_{bx}_{bz}.bin");

        private static void DeleteDirectory(string directory)
        {
            try
            {
                if (Directory.Exists(directory)) Directory.Delete(directory, true);
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"Could not remove resampling cache {directory}: {exception.Message}");
            }
        }

        /// <summary>Releases only this result's unique cache directory.</summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (!_retainedCheckpoint) DeleteDirectory(_directory);
        }

        private static void ReadExactly(Stream stream, byte[] buffer, int count)
        {
            var offset = 0;
            while (offset < count)
            {
                var n = stream.Read(buffer, offset, count - offset);
                if (n == 0) throw new EndOfStreamException("Incomplete resampling block.");
                offset += n;
            }
        }

        internal void ReadRegionInto(int x, int z, int width, int depth,
            float[] elevation, byte[] types, byte[] scratch)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(ResampledHeightfields));
            if (x < 0 || z < 0 || width <= 0 || depth <= 0
                || (long)x + width > Width || (long)z + depth > Depth
                || (long)width * depth > MAX_READ_SAMPLES)
                throw new ArgumentOutOfRangeException(nameof(width));
            var count = width * depth;
            if (elevation == null || elevation.Length < count
                || types == null || types.Length < count
                || scratch == null || scratch.Length < BLOCK_SIZE * 4)
                throw new ArgumentException("Insufficient read workspace.");
            for (var bz = z / BLOCK_SIZE; bz <= (z + depth - 1) / BLOCK_SIZE; bz++)
            for (var bx = x / BLOCK_SIZE; bx <= (x + width - 1) / BLOCK_SIZE; bx++)
            {
                var sx = bx * BLOCK_SIZE; var sz = bz * BLOCK_SIZE;
                var bw = Math.Min(BLOCK_SIZE, Width - sx);
                var bd = Math.Min(BLOCK_SIZE, Depth - sz);
                var left = Math.Max(x, sx); var right = Math.Min(x + width, sx + bw);
                var bottom = Math.Max(z, sz); var top = Math.Min(z + depth, sz + bd);
                var run = right - left;
                using var stream = new FileStream(BlockPath(_directory, bx, bz),
                    FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.RandomAccess);
                if (stream.Length != (long)bw * bd * 5)
                    throw new InvalidDataException("Unexpected resampling block length.");
                for (var row = bottom; row < top; row++)
                {
                    var local = (row - sz) * bw + left - sx;
                    var dst = (row - z) * width + left - x;
                    stream.Position = local * 4L;
                    ReadExactly(stream, scratch, run * 4);
                    Buffer.BlockCopy(scratch, 0, elevation, dst * 4, run * 4);
                    stream.Position = (long)bw * bd * 4 + local;
                    ReadExactly(stream, scratch, run);
                    Buffer.BlockCopy(scratch, 0, types, dst, run);
                }
            }
        }

        /// <summary>Reads an exact global rectangle, including any explicitly requested halo.</summary>
        public void ReadRegion(int x, int z, int width, int depth, float[] elevation, byte[] types)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(ResampledHeightfields));
            if (x < 0 || z < 0 || width <= 0 || depth <= 0
                || (long)x + width > Width || (long)z + depth > Depth
                || (long)width * depth > MAX_READ_SAMPLES)
                throw new ArgumentOutOfRangeException(nameof(width), "Invalid or oversized resampling read.");
            var count = width * depth;
            if (elevation == null || types == null || elevation.Length != count || types.Length != count)
                throw new ArgumentException("Read buffers must match the requested rectangle.");
            var bytes = new byte[BLOCK_SIZE * sizeof(float)];
            byte[] bulk = null;
            for (var bz = z / BLOCK_SIZE; bz <= (z + depth - 1) / BLOCK_SIZE; bz++)
                for (var bx = x / BLOCK_SIZE; bx <= (x + width - 1) / BLOCK_SIZE; bx++)
                {
                    var sx = bx * BLOCK_SIZE;
                    var sz = bz * BLOCK_SIZE;
                    var bw = Math.Min(BLOCK_SIZE, Width - sx);
                    var bd = Math.Min(BLOCK_SIZE, Depth - sz);
                    var blockCount = bw * bd;
                    var left = Math.Max(x, sx);
                    var right = Math.Min(x + width, sx + bw);
                    var bottom = Math.Max(z, sz);
                    var top = Math.Min(z + depth, sz + bd);
                    var run = right - left;
                    using var stream = new FileStream(BlockPath(_directory, bx, bz), FileMode.Open,
                        FileAccess.Read, FileShare.Read, 65536, FileOptions.RandomAccess);
                    if (stream.Length != blockCount * 5L)
                        throw new InvalidDataException("Unexpected resampling block length.");

                    // Full-width runs occupy contiguous rows within each
                    // on-disk plane. Read each plane once instead of seeking
                    // back and forth for every row of the core block.
                    if (run == bw && top - bottom > 1)
                    {
                        var rows = top - bottom;
                        var samples = checked(rows * bw);
                        var heightBytes = checked(samples * sizeof(float));
                        if (bulk == null || bulk.Length < heightBytes)
                            bulk = new byte[heightBytes];
                        var local = (bottom - sz) * bw;
                        stream.Position = local * 4L;
                        ReadExactly(stream, bulk, heightBytes);
                        for (var row = 0; row < rows; row++)
                        {
                            var destination = (bottom + row - z) * width + left - x;
                            Buffer.BlockCopy(bulk, row * bw * 4, elevation, destination * 4, bw * 4);
                        }

                        stream.Position = blockCount * 4L + local;
                        ReadExactly(stream, bulk, samples);
                        for (var row = 0; row < rows; row++)
                        {
                            var destination = (bottom + row - z) * width + left - x;
                            Buffer.BlockCopy(bulk, row * bw, types, destination, bw);
                        }
                        continue;
                    }

                    for (var row = bottom; row < top; row++)
                    {
                        var local = (row - sz) * bw + left - sx;
                        var destination = (row - z) * width + left - x;
                        stream.Position = local * 4L;
                        ReadExactly(stream, bytes, run * 4);
                        Buffer.BlockCopy(bytes, 0, elevation, destination * 4, run * 4);
                        stream.Position = blockCount * 4L + local;
                        ReadExactly(stream, bytes, run);
                        Buffer.BlockCopy(bytes, 0, types, destination, run);
                    }
                }
        }

        private static void WriteBlock(string directory, int bx, int bz, float[] elevation,
            byte[] types, byte[] bytes, int count)
        {
            Buffer.BlockCopy(elevation, 0, bytes, 0, count * 4);
            using var stream = new FileStream(BlockPath(directory, bx, bz), FileMode.CreateNew,
                FileAccess.Write, FileShare.None, 65536, FileOptions.SequentialScan);
            stream.Write(bytes, 0, count * 4);
            stream.Write(types, 0, count);
            stream.Flush(true);
        }

        private static int[] PreviewIndices(int count, int resolution)
        {
            var indices = new int[resolution];
            for (var i = 0; i < resolution; i++)
                indices[i] = (int)Math.Floor((double)i * (count - 1) / (resolution - 1) + 0.5d);
            return indices;
        }

        private static int LowerBound(int[] indices, int value)
        {
            var lo = 0;
            var hi = indices.Length;
            while (lo < hi)
            {
                var mid = lo + (hi - lo) / 2;
                if (indices[mid] < value) lo = mid + 1;
                else hi = mid;
            }
            return lo;
        }

        private static void CopyPreviewBlock(float[] elevation, byte[] types, int sx, int sz,
            int bw, int bd, int[] px, int[] pz, float[] previewElevation, byte[] previewTypes)
        {
            var x0 = LowerBound(px, sx);
            var x1 = LowerBound(px, sx + bw);
            var z0 = LowerBound(pz, sz);
            var z1 = LowerBound(pz, sz + bd);
            for (var z = z0; z < z1; z++)
                for (var x = x0; x < x1; x++)
                {
                    var local = (pz[z] - sz) * bw + px[x] - sx;
                    var i = z * px.Length + x;
                    previewElevation[i] = elevation[local];
                    previewTypes[i] = types[local];
                }
        }

        // A derived grid uses the same canonical geometry and block format.
        // Its transaction, not this grid object, owns the generation folder.
        internal sealed class DerivedBlockWriter : IDisposable
        {
            private readonly ResampledHeightfields _source;
            private readonly string _directory;
            private int _bx, _bz;
            private int[] _px, _pz;
            private byte[] _bytes, _previewTypes;
            private float[] _previewElevation;
            private float _min = float.PositiveInfinity, _max = float.NegativeInfinity;
            private long _land, _ocean, _low;
            private bool _finished;
            internal float[] Heights { get; private set; }
            internal byte[] Types { get; private set; }
            internal int X => _bx * BLOCK_SIZE;
            internal int Z => _bz * BLOCK_SIZE;
            internal int Width => Math.Min(BLOCK_SIZE, _source.Width - X);
            internal int Depth => Math.Min(BLOCK_SIZE, _source.Depth - Z);
            internal bool Complete => _bz == _source.BlocksZ;

            internal DerivedBlockWriter(ResampledHeightfields source, string directory)
            {
                _source = source; _directory = directory;
                Heights = new float[BLOCK_SIZE * BLOCK_SIZE];
                Types = new byte[BLOCK_SIZE * BLOCK_SIZE];
                _bytes = new byte[BLOCK_SIZE * BLOCK_SIZE * 4];
                _px = PreviewIndices(source.Width, source.PreviewWidth);
                _pz = PreviewIndices(source.Depth, source.PreviewDepth);
                _previewElevation = new float[_px.Length * _pz.Length];
                _previewTypes = new byte[_previewElevation.Length];
            }

            internal void WriteCurrentBlock()
            {
                if (Complete || Heights == null) throw new InvalidOperationException();
                var count = Width * Depth;
                var sea = _source.Input.Input.Input.Applied.Sea;
                for (var i = 0; i < count; i++)
                {
                    var h = Heights[i];
                    _min = Math.Min(_min, h); _max = Math.Max(_max, h);
                    if (Types[i] == LAND) { _land++; if (h <= sea) _low++; }
                    else if (Types[i] == OCEAN) _ocean++;
                }
                WriteBlock(_directory, _bx, _bz, Heights, Types, _bytes, count);
                CopyPreviewBlock(Heights, Types, X, Z, Width, Depth,
                    _px, _pz, _previewElevation, _previewTypes);
                if (++_bx == _source.BlocksX) { _bx = 0; _bz++; }
            }

            internal ResampledHeightfields Finish(out float[] heights, out byte[] types)
            {
                if (!Complete || _finished || Heights == null) throw new InvalidOperationException();
                if (_land != _source.LandSamples || _ocean != _source.OceanSamples)
                    throw new InvalidDataException("Derived grid changed canonical water classes.");
                var result = new ResampledHeightfields(_source.Input, _source.Definition,
                    _source.Spacing, _source.Cubic, _source.Width, _source.Depth, _directory,
                    _source.PreviewWidth, _source.PreviewDepth, _land, _ocean, _low,
                    _source.MixedSamples, _min, _max) { _retainedCheckpoint = true };
                heights = _previewElevation; types = _previewTypes;
                _previewElevation = null; _previewTypes = null; _finished = true;
                return result;
            }

            public void Dispose()
            {
                Heights = null; Types = _bytes = _previewTypes = null;
                _previewElevation = null; _px = _pz = null;
            }
        }

        internal static ResampledHeightfields BuildDerived(ResampledHeightfields source, string directory,
            Action<int, int, int, int, float[], byte[]> produceBlock,
            out float[] previewElevation, out byte[] previewTypes)
        {
            var pw = source.PreviewWidth;
            var pd = source.PreviewDepth;
            var px = PreviewIndices(source.Width, pw);
            var pz = PreviewIndices(source.Depth, pd);
            previewElevation = new float[pw * pd];
            previewTypes = new byte[pw * pd];
            var sea = source.Input.Input.Input.Applied.Sea;
            var min = float.PositiveInfinity;
            var max = float.NegativeInfinity;
            long land = 0, ocean = 0, low = 0;
            float[] heights = null;
            byte[] types = null, bytes = null;
            for (var bz = 0; bz < source.BlocksZ; bz++)
                for (var bx = 0; bx < source.BlocksX; bx++)
                {
                    var x = bx * BLOCK_SIZE;
                    var z = bz * BLOCK_SIZE;
                    var w = Math.Min(BLOCK_SIZE, source.Width - x);
                    var d = Math.Min(BLOCK_SIZE, source.Depth - z);
                    var count = w * d;
                    if (heights == null || heights.Length != count)
                    {
                        heights = new float[count];
                        types = new byte[count];
                        bytes = new byte[count * sizeof(float)];
                    }
                    produceBlock(x, z, w, d, heights, types);
                    for (var i = 0; i < count; i++)
                    {
                        var h = heights[i];
                        min = Math.Min(min, h);
                        max = Math.Max(max, h);
                        if (types[i] == LAND)
                        {
                            land++;
                            if (h <= sea) low++;
                        }
                        else if (types[i] == OCEAN) ocean++;
                    }
                    WriteBlock(directory, bx, bz, heights, types, bytes, count);
                    CopyPreviewBlock(heights, types, x, z, w, d, px, pz, previewElevation, previewTypes);
                }
            if (land != source.LandSamples || ocean != source.OceanSamples)
                throw new InvalidDataException("Derived grid changed canonical water classes.");
            return new ResampledHeightfields(source.Input, source.Definition, source.Spacing, source.Cubic,
                source.Width, source.Depth, directory, pw, pd, land, ocean, low, source.MixedSamples, min, max)
            { _retainedCheckpoint = true };
        }


        /// <summary>Builds a complete unpublished disk result and bounded preview samples.</summary>
        internal static ResampledHeightfields Build(ReconstructedHeightfields input,
            WorldAuthoringDefinition definition, int spacing, bool cubic, GeologyField geology,
            out float[] previewElevation, out byte[] previewTypes, string checkpointDirectory = null)
        {
            if (input == null) throw new ArgumentNullException(nameof(input));
            if (!BitConverter.IsLittleEndian)
                throw new PlatformNotSupportedException("Resampling cache requires little-endian float32.");
            GetDimensions(definition, spacing, out var width, out var depth);
            var source = input.Source;
            if (source.Width != definition.SourceWidth || source.Depth != definition.SourceHeight
                || source.MinX != definition.MinX || source.MinZ != definition.MinZ
                || source.SpacingX != definition.Width / (source.Width - 1d)
                || source.SpacingZ != definition.Depth / (source.Depth - 1d))
                throw new ArgumentException("Resampling definition does not match the applied input.");

            var limit = Math.Min(2048, SystemInfo.maxTextureSize);
            if (limit < 2) throw new NotSupportedException("Resampling preview unavailable.");
            var factor = Math.Min(1d, (double)limit / Math.Max(width, depth));
            var pw = Math.Max(2, (int)Math.Round(width * factor));
            var pd = Math.Max(2, (int)Math.Round(depth * factor));
            var px = PreviewIndices(width, pw);
            var pz = PreviewIndices(depth, pd);
            previewElevation = new float[pw * pd];
            previewTypes = new byte[pw * pd];

            var root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "NinthAge.WorldEditorV2.Resampling"));
            var directory = checkpointDirectory ?? Path.Combine(root, Guid.NewGuid().ToString("N"));
            root = Path.GetFullPath(directory);
            var required = checked((long)width * depth * 5L);
            var drive = new DriveInfo(Path.GetPathRoot(root));
            if (drive.AvailableFreeSpace < required + 64L * 1024L * 1024L)
                throw new IOException($"Insufficient free disk space for resampling ({required:N0} payload bytes plus reserve).");

            var complete = false;
            try
            {
                Directory.CreateDirectory(directory);
                var sampler = new ResamplingSurface(input, cubic);
                var relief = new PreHydrologyRelief(input, geology);
                var bxCount = (width - 1) / BLOCK_SIZE + 1;
                var bzCount = (depth - 1) / BLOCK_SIZE + 1;
                var elevation = new float[BLOCK_SIZE * BLOCK_SIZE];
                var types = new byte[elevation.Length];
                var bytes = new byte[elevation.Length * 4];
                long land = 0, ocean = 0, lowLand = 0, mixed = 0, done = 0;
                var min = float.PositiveInfinity;
                var max = float.NegativeInfinity;
                var total = (long)width * depth;
                var sea = input.Input.Input.Applied.Sea;
                for (var bz = 0; bz < bzCount; bz++)
                    for (var bx = 0; bx < bxCount; bx++)
                    {
                        var sx = bx * BLOCK_SIZE;
                        var sz = bz * BLOCK_SIZE;
                        var bw = Math.Min(BLOCK_SIZE, width - sx);
                        var bd = Math.Min(BLOCK_SIZE, depth - sz);
                        for (var z = 0; z < bd; z++)
                        {
                            if ((z & 15) == 0)
                                Progress($"Resampling block {bx + 1},{bz + 1} of {bxCount},{bzCount}",
                                    0.15f + 0.83f * (float)((double)(done + (long)z * bw) / total));
                            var v = (double)(sz + z) * (source.Depth - 1) / (depth - 1);
                            for (var x = 0; x < bw; x++)
                            {
                                var u = (double)(sx + x) * (source.Width - 1) / (width - 1);
                                var i = z * bw + x;
                                sampler.Sample(u, v, out var height, out var type, out var isMixed);
                                if (type == LAND)
                                {
                                    var worldX = definition.MinX
                                        + (sx + x) * definition.Width / (width - 1d);
                                    var worldZ = definition.MinZ
                                        + (sz + z) * definition.Depth / (depth - 1d);
                                    height = relief.Apply(u, v, worldX, worldZ,
                                        sampler.LandDistance(u, v), height);
                                }
                                elevation[i] = height;
                                types[i] = type;
                                if (type == LAND)
                                {
                                    land++;
                                    if (height <= sea) lowLand++;
                                }
                                else if (type == OCEAN) ocean++;
                                if (isMixed) mixed++;
                                min = Math.Min(min, height);
                                max = Math.Max(max, height);
                            }
                        }
                        WriteBlock(directory, bx, bz, elevation, types, bytes, bw * bd);
                        CopyPreviewBlock(elevation, types, sx, sz, bw, bd, px, pz, previewElevation, previewTypes);
                        done += (long)bw * bd;
                    }
                Progress("Completing resampling", 1f);
                var result = new ResampledHeightfields(input, definition, spacing, cubic, width, depth,
                    directory, pw, pd, land, ocean, lowLand, mixed, min, max);
                complete = true;
                return result;
            }
            finally
            {
                EditorUtility.ClearProgressBar();
                if (!complete) DeleteDirectory(directory);
            }
        }

        // Target blocks never affect coordinates, interpolation stencil or ties.
        private sealed class ResamplingSurface
        {
            private readonly int _width, _depth;
            private readonly float[] _height, _signed;
            private readonly float[] _lakeLevel;
            private readonly byte[] _type, _interior;
            private readonly float _sea;
            private readonly bool _cubic;

            public ResamplingSurface(ReconstructedHeightfields input, bool cubic)
            {
                var source = input.Source;
                _width = source.Width;
                _depth = source.Depth;
                _sea = input.Input.Input.Applied.Sea;
                _cubic = cubic;
                var count = checked(_width * _depth);
                _height = new float[count];
                _lakeLevel = new float[count];
                var coast = input.Input.Input;
                _type = new byte[count];
                _signed = new float[count];
                _interior = new byte[count];
                for (var z = 0; z < _depth; z++)
                {
                    if ((z & 31) == 0) Progress("Reading native reconstruction", 0.02f * z / _depth);
                    for (var x = 0; x < _width; x++)
                    {
                        var i = z * _width + x;
                        _height[i] = input.GetElevation(x, z);
                        _type[i] = input.GetWaterClass(x, z);
                        if (_type[i] == LAKE)
                            _lakeLevel[i] = coast.GetLakeSurfaceLevel(x, z);
                    }
                }
                BuildSignedDistance(source);
                for (var z = 0; z < _depth; z++)
                {
                    if ((z & 31) == 0) Progress("Identifying land interior", 0.12f + 0.03f * z / _depth);
                    for (var x = 0; x < _width; x++)
                    {
                        var i = z * _width + x;
                        var interior = true;
                        for (var dz = -1; dz <= 1 && interior; dz++)
                            for (var dx = -1; dx <= 1; dx++)
                                if (_type[Index(x + dx, z + dz)] != LAND) { interior = false; break; }
                        _interior[i] = interior ? (byte)1 : (byte)0;
                    }
                }
            }

            private int Index(int x, int z)
                => Math.Clamp(z, 0, _depth - 1) * _width + Math.Clamp(x, 0, _width - 1);

            internal double LandDistance(double u, double v)
            {
                var x = Math.Min(_width - 2, (int)Math.Floor(u));
                var z = Math.Min(_depth - 2, (int)Math.Floor(v));
                var fx = Math.Clamp(u - x, 0d, 1d);
                var fz = Math.Clamp(v - z, 0d, 1d);
                return Bilinear(_signed[z * _width + x],
                    _signed[z * _width + x + 1],
                    _signed[(z + 1) * _width + x],
                    _signed[(z + 1) * _width + x + 1], fx, fz);
            }

            private void BuildSignedDistance(AlignedHeightfields source)
            {
                var length = Math.Max(_width, _depth);
                var work = new double[_height.Length];
                var a = new double[length];
                var b = new double[length];
                var sites = new int[length];
                var cuts = new double[length + 1];
                var half = 0.5d * Math.Min(source.SpacingX, source.SpacingZ);
                for (var pass = 0; pass < 2; pass++)
                {
                    var landSeeds = pass == 0;
                    var start = 0.02f + 0.05f * pass;
                    for (var z = 0; z < _depth; z++)
                    {
                        if ((z & 31) == 0) Progress("Land-water distance X", start + 0.025f * z / _depth);
                        var row = z * _width;
                        for (var x = 0; x < _width; x++)
                            a[x] = ((_type[row + x] == LAND) == landSeeds) ? 0d : double.PositiveInfinity;
                        CoastlineConditionedFields.TransformLine(a, b, _width, source.SpacingX, sites, cuts);
                        Array.Copy(b, 0, work, row, _width);
                    }
                    for (var x = 0; x < _width; x++)
                    {
                        if ((x & 31) == 0) Progress("Land-water distance Z", start + 0.025f + 0.025f * x / _width);
                        for (var z = 0; z < _depth; z++) a[z] = work[z * _width + x];
                        CoastlineConditionedFields.TransformLine(a, b, _depth, source.SpacingZ, sites, cuts);
                        for (var z = 0; z < _depth; z++)
                        {
                            var i = z * _width + x;
                            if ((_type[i] == LAND) == landSeeds) continue;
                            var distance = (float)Math.Max(half, Math.Sqrt(b[z]) - half);
                            if (!float.IsFinite(distance)) throw new InvalidDataException("Invalid land-water distance.");
                            _signed[i] = landSeeds ? -distance : distance;
                        }
                    }
                }
            }

            private static double Lerp(double a, double b, double t) => a + (b - a) * t;
            private static double Bilinear(double a, double b, double c, double d, double u, double v)
                => Lerp(Lerp(a, b, u), Lerp(c, d, u), v);

            private static double Tangent(double a, double b)
                => a == 0d || b == 0d || (a > 0d) != (b > 0d) ? 0d : 2d * a * b / (a + b);

            private static double Cubic(double a, double b, double c, double d, double t)
            {
                var m0 = Tangent(b - a, c - b);
                var m1 = Tangent(c - b, d - c);
                var t2 = t * t;
                var t3 = t2 * t;
                var value = (2d * t3 - 3d * t2 + 1d) * b
                    + (t3 - 2d * t2 + t) * m0 + (-2d * t3 + 3d * t2) * c
                    + (t3 - t2) * m1;
                return Math.Clamp(value, Math.Min(b, c), Math.Max(b, c));
            }

            private double CubicRow(int x, int z, double u)
                => Cubic(_height[Index(x - 1, z)], _height[Index(x, z)],
                    _height[Index(x + 1, z)], _height[Index(x + 2, z)], u);

            private static bool OceanLake(byte a, byte b)
                => (a == OCEAN && b == LAKE) || (a == LAKE && b == OCEAN);

            private float RefineOceanSurf(float height, double signedDistance)
            {
                var offshore = -signedDistance;
                if (offshore <= 0d || offshore >= 20d) return height;
                var depth = Math.Max(0d, (double)_sea - height);
                var target = .25d * offshore;
                if (depth <= target) return height;
                var slope = depth / Math.Max(1d, offshore);
                var gentle = Math.Clamp((.60d - slope) / .20d, 0d, 1d);
                gentle = gentle * gentle * (3d - 2d * gentle);
                var fade = offshore <= 10d ? 1d : Math.Clamp((20d - offshore) / 10d, 0d, 1d);
                fade = fade * fade * (3d - 2d * fade);
                var adjusted = depth - (depth - target) * gentle * fade;
                return (float)(_sea - adjusted);
            }

            private void Triangle(int a, int b, int c, double wa, double wb, double wc,
                out float height, out byte type, out double signedDistance)
            {
                var ta = _type[a];
                var tb = _type[b];
                var tc = _type[c];
                var da = _signed[a];
                var db = _signed[b];
                var dc = _signed[c];
                var distance = wa * da + wb * db + wc * dc;
                signedDistance = distance;
                var water = ta != LAND ? ta : tb != LAND ? tb : tc;
                type = distance >= 0d ? LAND : water;
                var linear = wa * _height[a] + wb * _height[b] + wc * _height[c];
                if (ta == tb && tb == tc)
                {
                    type = ta;
                    height = (float)linear;
                    return;
                }
                // Preserve ocean/lake corner behaviour; only mixed lake/land uses the lake datum.
                var lakeShore = water == LAKE && ta != OCEAN && tb != OCEAN && tc != OCEAN;
                if (water != OCEAN && !lakeShore)
                {
                    height = (float)linear;
                    return;
                }
                var datum = lakeShore
                    ? ta == LAKE ? _lakeLevel[a] : tb == LAKE ? _lakeLevel[b] : _lakeLevel[c]
                    : _sea;
                if (lakeShore && (ta == LAKE && _lakeLevel[a] != datum
                    || tb == LAKE && _lakeLevel[b] != datum
                    || tc == LAKE && _lakeLevel[c] != datum))
                {
                    // Do not join two separate diagonal-only lake components.
                    height = (float)linear;
                    return;
                }

                // Both sides meet at the common water datum on the shoreline.
                double weights = 0d, magnitude = 0d, offset = 0d;
                if (ta == type)
                {
                    weights += wa;
                    magnitude += wa * Math.Abs(da);
                    offset += wa * ((double)_height[a] - datum);
                }
                if (tb == type)
                {
                    weights += wb;
                    magnitude += wb * Math.Abs(db);
                    offset += wb * ((double)_height[b] - datum);
                }
                if (tc == type)
                {
                    weights += wc;
                    magnitude += wc * Math.Abs(dc);
                    offset += wc * ((double)_height[c] - datum);
                }
                var value = weights > 0d && magnitude > 0d
                    ? datum + offset / weights * Math.Clamp(Math.Abs(distance) / magnitude, 0d, 1d)
                    : datum;
                height = (float)(type == OCEAN || lakeShore && type == LAKE ? Math.Min(value, datum) : value);
            }

            public void Sample(double u, double v, out float height, out byte type, out bool mixed)
            {
                var x = Math.Min(_width - 2, (int)Math.Floor(u));
                var z = Math.Min(_depth - 2, (int)Math.Floor(v));
                var fx = u - x;
                var fz = v - z;
                var a = z * _width + x;
                var b = a + 1;
                var c = a + _width;
                var d = c + 1;
                var ta = _type[a];
                var tb = _type[b];
                var tc = _type[c];
                var td = _type[d];
                mixed = ta != tb || ta != tc || ta != td;
                if (!mixed)
                {
                    type = ta;
                    var linear = Bilinear(_height[a], _height[b], _height[c], _height[d], fx, fz);
                    if (!_cubic || type != LAND)
                    {
                        height = (float)linear;
                        if (type == OCEAN)
                        {
                            var signed = Bilinear(_signed[a], _signed[b], _signed[c], _signed[d], fx, fz);
                            height = RefineOceanSurf(height, signed);
                        }
                        return;
                    }
                    // Continuous weight shared by adjacent cells; zero on
                    // land edges adjoining mixed cells.
                    var weight = Bilinear(_interior[a], _interior[b], _interior[c], _interior[d], fx, fz);
                    if (weight <= 0d)
                    {
                        height = (float)linear;
                        return;
                    }
                    var value = Cubic(CubicRow(x, z - 1, fx), CubicRow(x, z, fx),
                        CubicRow(x, z + 1, fx), CubicRow(x, z + 2, fx), fz);
                    var min = Math.Min(Math.Min(_height[a], _height[b]), Math.Min(_height[c], _height[d]));
                    var max = Math.Max(Math.Max(_height[a], _height[b]), Math.Max(_height[c], _height[d]));
                    height = (float)Math.Clamp(Lerp(linear, value, weight), min, max);
                    return;
                }

                // Join the land diagonal in checkerboards, never an
                // ocean/lake diagonal. Native ocean/lake are not cardinal neighbours.
                var flip = OceanLake(ta, td)
                    || (tb == LAND && tc == LAND && ta != LAND && td != LAND);
                double shoreDistance;
                if (!flip)
                {
                    if (fz <= fx)
                        Triangle(a, b, d, 1d - fx, fx - fz, fz, out height, out type, out shoreDistance);
                    else
                        Triangle(a, c, d, 1d - fz, fz - fx, fx, out height, out type, out shoreDistance);
                }
                else
                {
                    if (fx + fz <= 1d)
                        Triangle(a, b, c, 1d - fx - fz, fx, fz, out height, out type, out shoreDistance);
                    else
                        Triangle(b, c, d, 1d - fz, 1d - fx, fx + fz - 1d, out height, out type, out shoreDistance);
                }
                if (type == OCEAN) height = RefineOceanSurf(height, shoreDistance);
            }
        }
    }
}
