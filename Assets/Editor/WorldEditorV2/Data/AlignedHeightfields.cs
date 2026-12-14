using Game.Editor.WorldEditorV2.Heightmaps;
using System;
using System.IO;
using UnityEditor;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>Holds immutable co-registered elevation and land classification fields.</summary>
    public sealed class AlignedHeightfields
    {
        private const int MAX_SAMPLES = 16777216;
        private readonly float[] _elevation;
        private readonly float[] _land;

        /// <summary>Gets the number of samples along X.</summary>
        public int Width { get; }
        /// <summary>Gets the number of samples along Z.</summary>
        public int Depth { get; }
        /// <summary>Gets the absolute X coordinate of sample zero.</summary>
        public double MinX { get; }
        /// <summary>Gets the absolute Z coordinate of sample zero.</summary>
        public double MinZ { get; }
        /// <summary>Gets the common X spacing in metres.</summary>
        public double SpacingX { get; }
        /// <summary>Gets the common Z spacing in metres.</summary>
        public double SpacingZ { get; }
        /// <summary>Gets the minimum observed elevation in metres.</summary>
        public float MinElevation { get; }
        /// <summary>Gets the maximum observed elevation in metres.</summary>
        public float MaxElevation { get; }
        /// <summary>Gets the number of aligned land samples.</summary>
        public int LandSamples { get; }
        /// <summary>Gets the land fraction of the aligned sample grid.</summary>
        public double LandFraction => (double)LandSamples / _land.Length;
        /// <summary>Gets whether native mask dimensions differed from the elevation grid.</summary>
        public bool MaskResampled { get; }

        private AlignedHeightfields(WorldAuthoringDefinition definition, float[] elevation, float[] land,
            float minElevation, float maxElevation, int landSamples, bool maskResampled)
        {
            Width = definition.SourceWidth; Depth = definition.SourceHeight;
            MinX = definition.MinX; MinZ = definition.MinZ;
            SpacingX = definition.Width / (Width - 1d);
            SpacingZ = definition.Depth / (Depth - 1d);
            _elevation = elevation; _land = land;
            MinElevation = minElevation; MaxElevation = maxElevation;
            LandSamples = landSamples; MaskResampled = maskResampled;
        }

        internal void WriteCheckpoint(BinaryWriter writer)
        {
            writer.Write(Width); writer.Write(Depth);
            writer.Write(MinElevation);
            writer.Write(MaxElevation);
            writer.Write(LandSamples);
            writer.Write(MaskResampled);
            WorldPipelineCheckpoints.WriteFloats(writer, _elevation);
            WorldPipelineCheckpoints.WriteFloats(writer, _land);
        }

        internal static AlignedHeightfields ReadCheckpoint(WorldAuthoringDefinition definition, BinaryReader reader)
        {
            var w = reader.ReadInt32(); var d = reader.ReadInt32();
            var count = checked(w * d);
            if (w != definition.SourceWidth || d != definition.SourceHeight || count > MAX_SAMPLES)
                throw new InvalidDataException("Alignment checkpoint dimensions differ.");
            var min = reader.ReadSingle(); var max = reader.ReadSingle();
            var landCount = reader.ReadInt32(); var resampled = reader.ReadBoolean();
            return new AlignedHeightfields(definition, WorldPipelineCheckpoints.ReadFloats(reader, count),
                WorldPipelineCheckpoints.ReadFloats(reader, count), min, max, landCount, resampled);
        }

        private int Index(int x, int z)
        {
            if ((uint)x >= (uint)Width || (uint)z >= (uint)Depth)
                throw new ArgumentOutOfRangeException(nameof(x), "Heightfield sample lies outside the grid.");
            return z * Width + x;
        }

        /// <summary>Gets elevation in metres at one lattice coordinate.</summary>
        public float GetElevation(int x, int z) => _elevation[Index(x, z)];

        /// <summary>Gets binary land classification at the same lattice coordinate.</summary>
        public float GetLand(int x, int z) => _land[Index(x, z)];

        /// <summary>Copies both complete fields to caller-owned buffers in canonical row order.</summary>
        public void CopyTo(float[] elevation, float[] land)
        {
            if (elevation == null || land == null || elevation.Length != _elevation.Length
                || land.Length != _land.Length || ReferenceEquals(elevation, land))
                throw new ArgumentException("Supply distinct buffers matching the complete field size.");
            Array.Copy(_elevation, elevation, _elevation.Length);
            Array.Copy(_land, land, _land.Length);
        }

        // Integer rational nearest-neighbour mapping, ties towards higher index.
        private static int NearestIndex(int index, int sourceCount, int targetCount)
            => (int)((2L * index * (sourceCount - 1L) + targetCount - 1L) / (2L * (targetCount - 1L)));

        /// <summary>Creates aligned native-resolution fields without modifying the original sources.</summary>
        public static AlignedHeightfields Build(HeightmapTileProvider source, ContinentMaskSource mask)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (mask == null) throw new ArgumentNullException(nameof(mask));
            var d = source.Definition;
            var width = d.SourceWidth;
            var depth = d.SourceHeight;
            var count = (long)width * depth;
            if (width < 2 || depth < 2 || count > MAX_SAMPLES)
                throw new InvalidDataException("Aligned grid must contain 4–16,777,216 samples.");
            var elevation = new float[(int)count];
            var land = new float[(int)count];
            var scratch = new float[Math.Min(1024, width)];
            var maskX = new int[width];
            for (var x = 0; x < width; x++) maskX[x] = NearestIndex(x, mask.Width, width);
            var min = float.PositiveInfinity;
            var max = float.NegativeInfinity;
            var landSamples = 0;
            var range = (double)d.MaxHeight - d.MinHeight;
            try
            {
                for (var z = 0; z < depth; z++)
                {
                    if (EditorUtility.DisplayCancelableProgressBar("Align heightfields", $"Row {z + 1} of {depth}", (float)z / depth))
                        throw new OperationCanceledException("Heightfield alignment canceled.");
                    var mz = NearestIndex(z, mask.Height, depth);
                    for (var start = 0; start < width; start += scratch.Length)
                    {
                        var n = Math.Min(scratch.Length, width - start);
                        source.ReadSourceRowSegment(z, start, scratch, n);
                        for (var i = 0; i < n; i++)
                        {
                            var v = scratch[i];
                            if (!float.IsFinite(v) || v < 0f || v > 1f)
                                throw new InvalidDataException($"Invalid source elevation at ({start + i}, {z}).");
                            var h = (float)(d.MinHeight + v * range);
                            var index = z * width + start + i;
                            var m = mask.GetSample(maskX[start + i], mz);
                            elevation[index] = h;
                            land[index] = m;
                            min = Math.Min(min, h);
                            max = Math.Max(max, h);
                            landSamples += m;
                        }
                    }
                }
                return new AlignedHeightfields(d, elevation, land, min, max, landSamples,
                    mask.Width != width || mask.Height != depth);
            }
            finally { EditorUtility.ClearProgressBar(); }
        }
    }
}
