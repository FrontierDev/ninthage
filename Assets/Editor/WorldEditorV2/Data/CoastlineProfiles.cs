using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>Stores spatially variable coastal conditioning parameters, excluding global sea level.</summary>
    public readonly struct CoastalProfile
    {
        internal readonly Vector4 Values;

        /// <summary>Creates a coastal profile.</summary>
        public CoastalProfile(float freeboard, float landWidth, float depth, float shelfWidth)
            => Values = new Vector4(freeboard, landWidth, depth, shelfWidth);

        /// <summary>Gets a sandy-coast starting profile.</summary>
        public static CoastalProfile Sandy => new(0.5f, 250f, 30f, 1500f);
        /// <summary>Gets a rocky-coast starting profile.</summary>
        public static CoastalProfile Rocky => new(2f, 100f, 80f, 400f);
        /// <summary>Gets a high-coast starting profile (does not generate cliffs).</summary>
        public static CoastalProfile Cliff => new(5f, 64f, 100f, 200f);
        /// <summary>Gets a low-relief wetland starting profile.</summary>
        public static CoastalProfile Wetland => new(0.25f, 500f, 5f, 2000f);
        /// <summary>Gets a mountainous-inlet starting profile.</summary>
        public static CoastalProfile Inlet => new(1f, 64f, 150f, 300f);
        /// <summary>Gets the freeboard in metres.</summary>
        public float Freeboard => Values.x;
        /// <summary>Gets the inland blend width in metres.</summary>
        public float LandWidth => Values.y;
        /// <summary>Gets the maximum provisional local offshore depth.</summary>
        public float Depth => Values.z;
        /// <summary>Gets the offshore transition width in metres.</summary>
        public float ShelfWidth => Values.w;

        internal void Validate(float sea)
            => new CoastlineConditionedFields.Settings(sea, Freeboard, LandWidth, Depth, ShelfWidth).Validate();
    }

    /// <summary>Describes one profile assignment along a connected coastline.</summary>
    public readonly struct CoastalStretch
    {
        /// <summary>Gets the crossing index at the centre of the stretch.</summary>
        public int Anchor { get; }
        /// <summary>Gets the full-strength arclength in metres.</summary>
        public float Length { get; }
        /// <summary>Gets the feather length beyond each end in metres.</summary>
        public float Feather { get; }
        /// <summary>Gets the assigned profile.</summary>
        public CoastalProfile Profile { get; }

        /// <summary>Creates a stretch descriptor.</summary>
        public CoastalStretch(int anchor, float length, float feather, CoastalProfile profile)
        {
            Anchor = anchor; Length = length; Feather = feather; Profile = profile;
        }
    }

    /// <summary>Identifies connected ocean shorelines on one immutable aligned sample grid.</summary>
    public sealed class CoastlineProfiles
    {
        /// <summary>Maximum authored stretch count.</summary>
        public const int MAX_STRETCHES = 64;
        private const int MAX_CROSSINGS = 262144;

        private struct Crossing
        {
            public int A, B, N0, N1, Chain;
            public double Arc;
        }

        private readonly struct Chain
        {
            public readonly double Length;
            public readonly bool Closed;
            public Chain(double length, bool closed) { Length = length; Closed = closed; }
        }

        private readonly Crossing[] _nodes;
        private readonly Chain[] _chains;
        private readonly byte[] _classes;

        /// <summary>Gets the aligned source snapshot.</summary>
        public AlignedHeightfields Source { get; }
        /// <summary>Gets the number of ocean-connected samples.</summary>
        public int OceanSamples { get; }
        /// <summary>Gets the number of connected shoreline paths.</summary>
        public int ChainCount => _chains.Length;
        /// <summary>Gets the number of native-grid shoreline crossings.</summary>
        public int CrossingCount => _nodes.Length;

        private CoastlineProfiles(AlignedHeightfields source, byte[] classes, int ocean,
            Crossing[] nodes, Chain[] chains)
        {
            Source = source; _classes = classes; OceanSamples = ocean; _nodes = nodes; _chains = chains;
        }

        internal byte[] CopyClasses() => (byte[])_classes.Clone();

        private static bool IsOcean(byte[] types, int i) => types[i] == CoastlineConditionedFields.OCEAN;

        private static int AddCrossing(List<Crossing> nodes, byte[] types, int a, int b)
        {
            if (IsOcean(types, a) == IsOcean(types, b)) return -1;
            if (nodes.Count >= MAX_CROSSINGS)
                throw new InvalidDataException("Too many native shoreline crossings for interactive authoring.");
            var id = nodes.Count;
            nodes.Add(new Crossing { A = a, B = b, N0 = -1, N1 = -1, Chain = -1 });
            return id;
        }

        private static void AddNeighbour(List<Crossing> nodes, int id, int neighbour)
        {
            var n = nodes[id];
            if (n.N0 < 0) n.N0 = neighbour;
            else if (n.N1 < 0) n.N1 = neighbour;
            else throw new InvalidDataException("Invalid shoreline topology.");
            nodes[id] = n;
        }

        private static void Link(List<Crossing> nodes, int a, int b)
        {
            if (a < 0 || b < 0) throw new InvalidDataException("Invalid shoreline crossing pair.");
            AddNeighbour(nodes, a, b);
            AddNeighbour(nodes, b, a);
        }

        private static double X(AlignedHeightfields s, Crossing n)
            => ((n.A % s.Width) + (n.B % s.Width)) * 0.5d * s.SpacingX;
        private static double Z(AlignedHeightfields s, Crossing n)
            => ((n.A / s.Width) + (n.B / s.Width)) * 0.5d * s.SpacingZ;

        private static double Length(AlignedHeightfields s, Crossing a, Crossing b)
        {
            var dx = X(s, a) - X(s, b);
            var dz = Z(s, a) - Z(s, b);
            return Math.Sqrt(dx * dx + dz * dz);
        }

        private static void Trace(AlignedHeightfields source, Crossing[] nodes, List<Chain> chains, int start)
        {
            var chain = chains.Count;
            var previous = -1;
            var current = start;
            var arc = 0d;
            var closed = false;
            while (current >= 0)
            {
                var n = nodes[current];
                n.Chain = chain;
                n.Arc = arc;
                nodes[current] = n;
                var next = n.N0 != previous ? n.N0 : n.N1;
                if (next < 0) break;
                arc += Length(source, n, nodes[next]);
                if (next == start) { closed = true; break; }
                if (nodes[next].Chain >= 0) throw new InvalidDataException("Shoreline trace joined an existing chain.");
                previous = current;
                current = next;
            }
            chains.Add(new Chain(arc, closed));
        }

        /// <summary>Identifies ocean-connected shoreline paths for the given source.</summary>
        public static CoastlineProfiles Build(AlignedHeightfields source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            var w = source.Width;
            var h = source.Depth;
            var count = checked(w * h);
            if (count > 4194304 || w > 16384 || h > 16384)
                throw new InvalidDataException("Interactive coastline profiles support at most 4,194,304 native samples and 16,384 per axis.");
            try
            {
                var types = new byte[count];
                var ocean = CoastlineConditionedFields.ClassifyOcean(source, types);
                if (ocean == 0 || source.LandSamples == 0)
                    throw new InvalidDataException("An ocean-connected water body and land are required.");
                var nodes = new List<Crossing>();
                var horizontal = new int[(w - 1) * h];
                var vertical = new int[w * (h - 1)];
                for (var z = 0; z < h; z++)
                {
                    if ((z & 31) == 0) CoastlineConditionedFields.Progress("Finding shoreline crossings", 0.2f + 0.3f * z / h);
                    for (var x = 0; x < w - 1; x++)
                    {
                        var i = z * w + x;
                        horizontal[z * (w - 1) + x] = AddCrossing(nodes, types, i, i + 1);
                    }
                    if (z == h - 1) continue;
                    for (var x = 0; x < w; x++)
                    {
                        var i = z * w + x;
                        vertical[z * w + x] = AddCrossing(nodes, types, i, i + w);
                    }
                }
                for (var z = 0; z < h - 1; z++)
                {
                    if ((z & 31) == 0) CoastlineConditionedFields.Progress("Connecting shoreline paths", 0.5f + 0.4f * z / (h - 1));
                    for (var x = 0; x < w - 1; x++)
                    {
                        var bottom = horizontal[z * (w - 1) + x];
                        var top = horizontal[(z + 1) * (w - 1) + x];
                        var left = vertical[z * w + x];
                        var right = vertical[z * w + x + 1];
                        if (bottom >= 0 && top >= 0 && left >= 0 && right >= 0)
                        {
                            if (IsOcean(types, z * w + x))
                            {
                                Link(nodes, bottom, left);
                                Link(nodes, top, right);
                            }
                            else
                            {
                                Link(nodes, bottom, right);
                                Link(nodes, top, left);
                            }
                            continue;
                        }
                        var first = -1;
                        var second = -1;
                        if (bottom >= 0) first = bottom;
                        if (right >= 0) { if (first < 0) first = right; else second = right; }
                        if (top >= 0) { if (first < 0) first = top; else second = top; }
                        if (left >= 0) { if (first < 0) first = left; else second = left; }
                        if (first >= 0) Link(nodes, first, second);
                    }
                }
                var array = nodes.ToArray();
                var chains = new List<Chain>();
                for (var i = 0; i < array.Length; i++)
                    if (array[i].Chain < 0 && (array[i].N0 < 0 || array[i].N1 < 0))
                        Trace(source, array, chains, i);
                for (var i = 0; i < array.Length; i++)
                    if (array[i].Chain < 0) Trace(source, array, chains, i);
                if (array.Length == 0) throw new InvalidDataException("No ocean shoreline crossings found.");
                return new CoastlineProfiles(source, types, ocean, array, chains.ToArray());
            }
            finally { EditorUtility.ClearProgressBar(); }
        }

        /// <summary>Gets the nearest crossing to an absolute world position within the supplied radius.</summary>
        public int Pick(double x, double z, double radius)
        {
            x -= Source.MinX; z -= Source.MinZ;
            var best = radius * radius;
            var selected = -1;
            for (var i = 0; i < _nodes.Length; i++)
            {
                var dx = x - X(Source, _nodes[i]);
                var dz = z - Z(Source, _nodes[i]);
                var d = dx * dx + dz * dz;
                if (d < best) { best = d; selected = i; }
            }
            return selected;
        }

        /// <summary>Gets the length of the path containing an anchor.</summary>
        public double PathLength(int anchor) => _chains[_nodes[anchor].Chain].Length;

        /// <summary>Gets the absolute world coordinate of a crossing.</summary>
        public (double x, double z) Position(int anchor)
            => (Source.MinX + X(Source, _nodes[anchor]), Source.MinZ + Z(Source, _nodes[anchor]));

        internal void Validate(CoastalStretch[] stretches, float sea)
        {
            if (stretches == null || stretches.Length > MAX_STRETCHES)
                throw new ArgumentException("Invalid coastal stretch collection.");
            foreach (var s in stretches)
            {
                if ((uint)s.Anchor >= (uint)_nodes.Length || !float.IsFinite(s.Length)
                    || s.Length <= 0f || s.Length > 2000000f
                    || !float.IsFinite(s.Feather) || s.Feather < 64f || s.Feather > 8192f)
                    throw new ArgumentException("Invalid coastal stretch geometry.");
                s.Profile.Validate(sea);
            }
        }

        private float Weight(int id, CoastalStretch stretch)
        {
            var a = _nodes[stretch.Anchor];
            var n = _nodes[id];
            if (a.Chain != n.Chain) return 0f;
            var chain = _chains[a.Chain];
            var d = Math.Abs(a.Arc - n.Arc);
            if (chain.Closed) d = Math.Min(d, chain.Length - d);
            var t = Mathf.Clamp01((float)((d - stretch.Length * 0.5d) / stretch.Feather));
            return 1f - t * t * (3f - 2f * t);
        }

        private Vector4 Resolve(int id, CoastalProfile baseline, CoastalStretch[] stretches)
        {
            var value = baseline.Values;
            foreach (var stretch in stretches)
                value = Vector4.Lerp(value, stretch.Profile.Values, Weight(id, stretch));
            return value;
        }

        /// <summary>Creates an authoring overlay on the native sample grid (display only).</summary>
        public Color32[] CreateOverlay(CoastalStretch[] stretches, int selected)
        {
            var pixels = new Color32[_classes.Length];
            var normal = new Color32(215, 225, 225, 220);
            var authored = new Color32(50, 210, 230, 255);
            var active = new Color32(255, 202, 65, 255);
            for (var i = 0; i < _nodes.Length; i++)
            {
                var color = normal;
                for (var j = 0; j < stretches.Length; j++)
                    if (Weight(i, stretches[j]) > 0f) color = authored;
                if ((uint)selected < (uint)stretches.Length && Weight(i, stretches[selected]) > 0f)
                    color = active;
                // Selected coverage wins when several crossings share a sample.
                var n = _nodes[i];
                WriteOverlay(pixels, n.A, color, active, authored);
                WriteOverlay(pixels, n.B, color, active, authored);
            }
            return pixels;
        }

        private static void WriteOverlay(Color32[] pixels, int i, Color32 color, Color32 active, Color32 authored)
        {
            var old = pixels[i];
            if (old.r == active.r && old.g == active.g && old.a == active.a) return;
            if (old.r == authored.r && old.g == authored.g && old.a == authored.a && color.a < 255) return;
            pixels[i] = color;
        }

        internal Vector4[] Extend(CoastalProfile baseline, CoastalStretch[] stretches)
        {
            if (stretches.Length == 0) return null;
            var w = Source.Width;
            var h = Source.Depth;
            var count = _classes.Length;
            var seeds = new byte[count];
            var first = new Vector4[count];
            var second = new Vector4[count];
            for (var i = 0; i < _nodes.Length; i++)
            {
                var n = _nodes[i];
                var v = Resolve(i, baseline, stretches);
                first[n.A] += v; seeds[n.A]++;
                first[n.B] += v; seeds[n.B]++;
            }
            for (var i = 0; i < count; i++)
                if (seeds[i] > 0) first[i] /= seeds[i];

            // Exact nearest seeded sample with physical-axis squared distances.
            var work = new double[count];
            var horizontal = new int[count];
            var length = Math.Max(w, h);
            var input = new double[length];
            var output = new double[length];
            var sites = new int[length];
            var nearest = new int[length];
            var cuts = new double[length + 1];
            for (var z = 0; z < h; z++)
            {
                if ((z & 31) == 0) CoastlineConditionedFields.Progress("Extending coastal profiles: X pass", 0.2f * z / h);
                var row = z * w;
                for (var x = 0; x < w; x++) input[x] = seeds[row + x] > 0 ? 0d : double.PositiveInfinity;
                CoastlineConditionedFields.TransformLine(input, output, w, Source.SpacingX, sites, cuts, nearest);
                for (var x = 0; x < w; x++)
                {
                    work[row + x] = output[x];
                    horizontal[row + x] = nearest[x] < 0 ? -1 : row + nearest[x];
                }
            }
            for (var x = 0; x < w; x++)
            {
                if ((x & 31) == 0) CoastlineConditionedFields.Progress("Extending coastal profiles: Z pass", 0.2f + 0.2f * x / w);
                for (var z = 0; z < h; z++) input[z] = work[z * w + x];
                CoastlineConditionedFields.TransformLine(input, output, h, Source.SpacingZ, sites, cuts, nearest);
                for (var z = 0; z < h; z++)
                {
                    var i = z * w + x;
                    second[i] = first[horizontal[nearest[z] * w + x]];
                }
            }

            // Preserve all actual shoreline seed vectors. Smooth only the extension,
            // using previous-pass values and neighbours of the same water class.
            for (var pass = 0; pass < 8; pass++)
            {
                CoastlineConditionedFields.Progress("Blending competing shoreline influences", 0.4f + 0.6f * pass / 8f);
                for (var z = 0; z < h; z++)
                    for (var x = 0; x < w; x++)
                    {
                        var i = z * w + x;
                        var value = second[i];
                        if (seeds[i] > 0 || _classes[i] == CoastlineConditionedFields.INLAND_WATER)
                        {
                            first[i] = value;
                            continue;
                        }
                        var sum = value;
                        var n = 1;
                        if (x > 0 && _classes[i - 1] == _classes[i]) { sum += second[i - 1]; n++; }
                        if (x + 1 < w && _classes[i + 1] == _classes[i]) { sum += second[i + 1]; n++; }
                        if (z > 0 && _classes[i - w] == _classes[i]) { sum += second[i - w]; n++; }
                        if (z + 1 < h && _classes[i + w] == _classes[i]) { sum += second[i + w]; n++; }
                        first[i] = sum / n;
                    }
                (first, second) = (second, first);
            }
            return second;
        }
    }
}
