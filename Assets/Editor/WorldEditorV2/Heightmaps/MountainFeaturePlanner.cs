using Game.Editor.WorldEditorV2.Data;
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Heightmaps
{
    /// <summary>Plans discrete mountains from the committed coarse processed terrain.</summary>
    public static class MountainFeaturePlanner
    {
        /// <summary>Gets the typical mountain diameter in metres.</summary>
        public const float DEFAULT_DIAMETER = 1000f;
        /// <summary>Gets the minimum summit separation in metres.</summary>
        public const float DEFAULT_SEPARATION = 2000f;
        /// <summary>Gets the typical requested elevation addition in metres.</summary>
        public const float DEFAULT_PROMINENCE = 250f;
        /// <summary>Gets the default deterministic shape seed.</summary>
        public const int DEFAULT_SEED = 12345;
        private const int SPACING = 128;
        private const int MAX_ANALYSIS_SAMPLES = 2000000;

        private readonly struct Candidate
        {
            public readonly int X, Z;
            public readonly double Score;
            public readonly float Relief, AxisX, AxisZ;

            public Candidate(int x, int z, double score, float relief, float axisX, float axisZ)
            {
                X = x; Z = z; Score = score; Relief = relief; AxisX = axisX; AxisZ = axisZ;
            }
        }

        /// <summary>Validates physical mountain size, separation and requested elevation addition.</summary>
        public static void ValidateParameters(float diameter, float separation, float prominence)
        {
            if (!float.IsFinite(diameter) || diameter < 400f || diameter > 1600f)
                throw new ArgumentOutOfRangeException(nameof(diameter), "Mountain diameter must be finite and between 400 and 1600 metres.");
            if (!float.IsFinite(separation) || separation < 1000f || separation > 4000f || separation < 1.25f * diameter)
                throw new ArgumentOutOfRangeException(nameof(separation), "Summit separation must be 1000 to 4000 metres and at least 1.25 times the diameter.");
            if (!float.IsFinite(prominence) || prominence < 0f || prominence > 500f)
                throw new ArgumentOutOfRangeException(nameof(prominence), "Mountain prominence must be finite and between 0 and 500 metres.");
        }

        /// <summary>Plans deterministic, separated mountain features and returns the absolute elevation threshold.</summary>
        /// <exception cref="OperationCanceledException">Thrown when the user cancels planning.</exception>
        public static MountainFeature[] Plan(HeightmapTileProvider source, float diameter, float separation,
            float prominence, int seed, out float minimumElevation)
        {
            ValidateParameters(diameter, separation, prominence);
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (!source.IsProcessed || source.Processing == null)
                throw new InvalidOperationException("Mountain planning requires a committed processed heightmap.");
            var world = source.Definition;
            if (world.ChunkSize != 256 || world.Width % SPACING != 0d || world.Depth % SPACING != 0d)
                throw new InvalidDataException("Mountain planning requires 256 metre chunks and world dimensions divisible by 128 metres.");
            var width = world.Width / SPACING + 1d; var depth = world.Depth / SPACING + 1d;
            if (width * depth > MAX_ANALYSIS_SAMPLES)
                throw new InvalidOperationException($"Mountain analysis exceeds {MAX_ANALYSIS_SAMPLES} samples; a coarser planning strategy is required.");
            var nx = checked((int)width); var nz = checked((int)depth);
            var count = checked(nx * nz);
            var sea = source.Processing.SeaLevel;
            minimumElevation = sea + 150f;
            if (prominence == 0f) return Array.Empty<MountainFeature>();

            try
            {
                var raw = new float[count]; var smooth = new float[count];
                var maxRaw = float.NegativeInfinity;
                var heightRange = world.MaxHeight - world.MinHeight;
                for (var z = 0; z < nz; z++)
                {
                    CheckCanceled("Sampling processed terrain", 0.25f * z / nz);
                    for (var x = 0; x < nx; x++)
                    {
                        var sample = source.Sample(world.MinX + (double)SPACING * x, world.MinZ + (double)SPACING * z);
                        if (!float.IsFinite(sample) || sample < 0f || sample > 1f)
                            throw new InvalidDataException($"Invalid processed height sample at analysis cell ({x}, {z}).");
                        var height = world.MinHeight + sample * heightRange;
                        raw[z * nx + x] = height;
                        maxRaw = Math.Max(maxRaw, height);
                    }
                }
                minimumElevation = (float)(sea + Math.Max(150d, 0.65d * ((double)maxRaw - sea)));
                for (var z = 0; z < nz; z++)
                {
                    CheckCanceled("Smoothing analysis grid", 0.25f + 0.2f * z / nz);
                    for (var x = 0; x < nx; x++)
                    {
                        double sum = 0d;
                        for (var dz = -1; dz <= 1; dz++)
                            for (var dx = -1; dx <= 1; dx++)
                                sum += Read(raw, nx, nz, x + dx, z + dz) * (dx == 0 ? 2d : 1d) * (dz == 0 ? 2d : 1d);
                        smooth[z * nx + x] = (float)(sum / 16d);
                    }
                }

                var candidates = new List<Candidate>();
                var margin = 0.6d * diameter;
                for (var z = 0; z < nz; z++)
                {
                    CheckCanceled("Finding mountain candidates", 0.45f + 0.25f * z / nz);
                    for (var x = 0; x < nx; x++)
                    {
                        var wx = (double)x * SPACING; var wz = (double)z * SPACING;
                        var h = smooth[z * nx + x];
                        if (wx < margin || wz < margin || wx > world.Width - margin || wz > world.Depth - margin
                            || raw[z * nx + x] < minimumElevation || h < minimumElevation
                            || Read(raw, nx, nz, x - 2, z) < sea + 80f || Read(raw, nx, nz, x + 2, z) < sea + 80f
                            || Read(raw, nx, nz, x, z - 2) < sea + 80f || Read(raw, nx, nz, x, z + 2) < sea + 80f) continue;
                        var low = float.PositiveInfinity; var high = float.NegativeInfinity; double ring = 0d;
                        for (var dz = -4; dz <= 4; dz++)
                            for (var dx = -4; dx <= 4; dx++)
                            {
                                var value = Read(smooth, nx, nz, x + dx, z + dz);
                                low = Math.Min(low, value); high = Math.Max(high, value);
                                if (Math.Abs(dx) == 4 || Math.Abs(dz) == 4) ring += value;
                            }
                        var relief = high - low;
                        if (relief < 40f) continue;
                        var summit = true; var strictlyHigher = false;
                        for (var dz = -1; dz <= 1; dz++)
                            for (var dx = -1; dx <= 1; dx++)
                            {
                                if (dx == 0 && dz == 0) continue;
                                var neighbour = Read(smooth, nx, nz, x + dx, z + dz);
                                if (h < neighbour) summit = false;
                                if (h > neighbour) strictlyHigher = true;
                            }
                        var ridge = false; var bestAxis = 0; var bestSum = double.NegativeInfinity;
                        for (var axis = 0; axis < 4; axis++)
                        {
                            var dx = axis == 1 ? 0 : 2;
                            var dz = axis == 0 ? 0 : axis == 3 ? -2 : 2;
                            var a = Read(smooth, nx, nz, x - dx, z - dz);
                            var b = Read(smooth, nx, nz, x + dx, z + dz);
                            if (a <= h - 8f && b <= h - 8f) ridge = true;
                            var pair = (double)a + b;
                            if (pair > bestSum) { bestSum = pair; bestAxis = axis; }
                        }
                        if (!(summit && strictlyHigher) && !ridge) continue;
                        const float DIAGONAL = 0.7071067811865476f;
                        var axisX = bestAxis == 1 ? 0f : bestAxis == 0 ? 1f : DIAGONAL;
                        var axisZ = bestAxis == 0 ? 0f : bestAxis == 1 ? 1f : bestAxis == 2 ? DIAGONAL : -DIAGONAL;
                        var score = h + 2d * Math.Max(0d, h - ring / 32d) + 0.25d * relief;
                        candidates.Add(new Candidate(x, z, score, relief, axisX, axisZ));
                    }
                }

                var ranked = SortCandidates(candidates);
                var accepted = new List<MountainFeature>();
                var buckets = new Dictionary<Vector2Int, List<MountainFeature>>();
                var separationSquared = (double)separation * separation;
                for (var i = 0; i < ranked.Length; i++)
                {
                    if ((i & 255) == 0) CheckCanceled("Selecting separated mountains", 0.85f + 0.15f * i / Math.Max(1, ranked.Length));
                    var c = ranked[i];
                    var x = (double)c.X * SPACING; var z = (double)c.Z * SPACING;
                    var bx = (int)Math.Floor(x / separation); var bz = (int)Math.Floor(z / separation);
                    var blocked = false;
                    for (var dz = -1; dz <= 1 && !blocked; dz++)
                        for (var dx = -1; dx <= 1 && !blocked; dx++)
                            if (buckets.TryGetValue(new Vector2Int(bx + dx, bz + dz), out var list))
                                foreach (var mountain in list)
                                {
                                    var rx = x - mountain.X; var rz = z - mountain.Z;
                                    if (rx * rx + rz * rz < separationSquared) { blocked = true; break; }
                                }
                    if (blocked) continue;
                    var major = 0.5f * diameter * Mathf.Lerp(0.8f, 1.2f, UnitHash(c.X, c.Z, seed, 11u));
                    var minor = major * Mathf.Lerp(0.72f, 0.95f, UnitHash(c.X, c.Z, seed, 23u));
                    var request = prominence * Mathf.Lerp(0.85f, 1.15f, UnitHash(c.X, c.Z, seed, 37u));
                    var headroom = Math.Max(0f, world.MaxHeight - raw[c.Z * nx + c.X]);
                    var uplift = Math.Min(headroom, request);
                    var incision = Math.Min(120f, Math.Min(0.6f * request, Math.Max(0f, request - uplift)));
                    if (uplift == 0f && incision == 0f) continue;
                    var feature = new MountainFeature(accepted.Count, (float)x, (float)z, major, minor, c.AxisX, c.AxisZ,
                        uplift, incision, 2f * Mathf.PI * UnitHash(c.X, c.Z, seed, 41u));
                    accepted.Add(feature);
                    var key = new Vector2Int(bx, bz);
                    if (!buckets.TryGetValue(key, out var bucket)) { bucket = new List<MountainFeature>(); buckets.Add(key, bucket); }
                    bucket.Add(feature);
                }
                return accepted.ToArray();
            }
            finally { EditorUtility.ClearProgressBar(); }
        }

        private static float Read(float[] values, int width, int depth, int x, int z)
            => values[Math.Clamp(z, 0, depth - 1) * width + Math.Clamp(x, 0, width - 1)];

        private static Candidate[] SortCandidates(List<Candidate> candidates)
        {
            var input = candidates.ToArray();
            var output = new Candidate[input.Length];
            for (var size = 1; size < input.Length; size *= 2)
            {
                for (var start = 0; start < input.Length; start += size * 2)
                {
                    var middle = Math.Min(start + size, input.Length);
                    var end = Math.Min(start + size * 2, input.Length);
                    var left = start; var right = middle;
                    for (var dest = start; dest < end; dest++)
                    {
                        if ((dest & 4095) == 0) CheckCanceled("Ranking mountain candidates", 0.75f);
                        output[dest] = right >= end || (left < middle && Compare(input[left], input[right]) <= 0)
                            ? input[left++] : input[right++];
                    }
                }
                (input, output) = (output, input);
            }
            return input;
        }

        private static int Compare(Candidate a, Candidate b)
        {
            var score = b.Score.CompareTo(a.Score);
            if (score != 0) return score;
            var z = a.Z.CompareTo(b.Z);
            return z != 0 ? z : a.X.CompareTo(b.X);
        }

        private static void CheckCanceled(string message, float progress)
        {
            if (EditorUtility.DisplayCancelableProgressBar("Planning mountains", message, progress))
                throw new OperationCanceledException("Mountain planning canceled.");
        }

        private static float UnitHash(int x, int z, int seed, uint salt)
        {
            unchecked
            {
                var h = (uint)x * 0x9E3779B9u ^ (uint)z * 0x85EBCA6Bu ^ (uint)seed ^ salt;
                h ^= h >> 16; h *= 0x7FEB352Du; h ^= h >> 15; h *= 0x846CA68Bu; h ^= h >> 16;
                return (h & 0x00FFFFFFu) / 16777215f;
            }
        }
    }
}
