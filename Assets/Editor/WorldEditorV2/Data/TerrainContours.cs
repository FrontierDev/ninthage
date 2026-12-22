using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    internal sealed class TerrainContours
    {
        internal const double MIN_CHANNEL_AREA = 0.1d;
        internal const int VIEW_COUNT = 6;
        internal const double DEFAULT_MICRO_AREA = 0.1d;
        internal static readonly Color32 FRINGE = new(116, 137, 148, 220);
        private const byte MINOR_FLOOR = 1, MAJOR_FLOOR = 2, FRINGE_FLAG = 4, BOTTOM_FLAG = 8;
        private const long MIB = 1024L * 1024L;

        internal static readonly Color32 RIDGE = new(167, 91, 196, 255);
        internal static readonly Color32 DIVIDE = new(151, 132, 174, 215);
        internal static readonly Color32 WALL = new(244, 154, 43, 255);
        internal static readonly Color32 FLOODPLAIN_BOUNDARY = new(58, 232, 179, 255);
        internal static readonly Color32 FLOODPLAIN_REGION = new(35, 177, 139, 150);
        internal static readonly Color32 FLOOR = new(36, 149, 235, 255);
        internal static readonly Color32 TRIBUTARY = new(94, 195, 220, 220);
        internal static readonly Color32 COINCIDENT = new(232, 92, 113, 255);

        internal const float DEFAULT_UPPER_POSITION = 0.75f;
        internal const float MIN_UPPER_POSITION = 0.50f;
        internal const float MAX_UPPER_POSITION = 0.95f;
        internal static readonly Color32 UPPER_WALL = new(216, 75, 43, 255);
        internal static readonly Color32 HILLSIDE_OVERLAP = new(255, 239, 177, 255);

        internal float UpperPosition { get; }
        internal long UpperWallFaces { get; private set; }
        internal long UpperBelowConnectedUnits { get; private set; }
        internal long UpperAboveConnectedUnits { get; private set; }
        internal long UpperNearRidgeFaces { get; private set; }
        internal long HillsideOverlapPixels { get; private set; }
        internal long UpperDivideOverlapPixels { get; private set; }
        internal byte UpperWallAt(int i) => (byte)(_wallUpperWall[i] >> 4);

        internal TerrainMorphology Morphology { get; }
        internal CoastalMorphology Coast { get; }
        internal ValleyNetwork Network { get; }
        internal double Seconds { get; private set; }

        private const int MAX_SHAPES = 500000, MAX_CONTACTS = 500000;
        private const double MAX_STRIP_AREA = 10000000d;
        private const double MAX_STRIP_WIDTH = 128d;
        private const double MIN_STRIP_ELONGATION = 6d;
        internal int ThinCandidates { get; private set; }
        internal int ThinMerged { get; private set; }
        internal ulong ThinMergedUnits { get; private set; }
        internal long SuppressedThinFaces { get; private set; }
        internal int OceanMicroCatchments { get; private set; }
        internal int InlandMicroCatchments { get; private set; }
        internal bool IsConsolidatedStrip(int i) => (_cellFlags[i] & FRINGE_FLAG) == 0
            && _rawLabels[i] != 0 && _rawLabels[i] != _labels[i];

        private sealed class Shape
        {
            internal long Perimeter, LandContacts;
            internal bool Thin;
            internal int Target;
            internal int BestContacts;
        }

        private sealed class Contact
        {
            internal int Count, Crest, ElevatedOrUnknown;
        }



        internal int UpperReferenceAt(int i) => _upper[i] - 1;
        internal float ValleyPositionAt(int i) => _position[i];
        internal bool IsConnectedBottom(int i) => (_cellFlags[i] & BOTTOM_FLAG) != 0;
        internal long RegionalPositionUnits { get; private set; }
        internal long UnresolvedPositionUnits { get; private set; }
        internal int UpperSeeds { get; private set; }
        private const float WALL_POSITION = 0.25f;
        internal const float FLOODPLAIN_POSITION = 0.05f;

        private readonly int[] _upper;
        private readonly float[] _position;

        private readonly int[] _rawLabels;
        internal double MicroArea { get; }
        internal int RawCatchments { get; private set; }
        internal int RetainedCatchments { get; private set; }
        internal int MicroCatchments { get; private set; }
        internal int FringeGroups { get; private set; }
        internal ulong NativeLandUnits { get; private set; }
        internal ulong NativeFringeUnits { get; private set; }
        internal ulong NativeRetainedUnits => NativeLandUnits - NativeFringeUnits;
        internal long NativeDivideFaces { get; private set; }
        internal long NativeFringeFaces { get; private set; }
        internal long NativeCrestFaces { get; private set; }
        internal long SuppressedMicroFaces { get; private set; }
        internal int RawCatchmentAt(int i) => _rawLabels[i];
        internal bool IsCoastalFringe(int i) => (_cellFlags[i] & FRINGE_FLAG) != 0;

        private readonly int[] _reference, _labels;
        private readonly float[] _relative;
        private readonly byte[] _cellFlags, _divideRidge, _wallUpperWall;
        internal long LandUnits { get; private set; }
        internal long ChannelReferenceUnits { get; private set; }
        internal long TerminalReferenceUnits { get; private set; }
        internal long UnresolvedUnits { get; private set; }
        internal long NegativeRelativeUnits { get; private set; }
        internal int NativeMinorNodes { get; private set; }
        internal int NativeMajorNodes { get; private set; }
        internal long DivideFaces { get; private set; }
        internal long RidgeFaces { get; private set; }
        internal long WallFaces { get; private set; }
        internal long CoincidentFaces { get; private set; }
        internal long WallNearRidgeFaces { get; private set; }
        internal long CombinedOverlapPixels { get; private set; }

        internal long ResultBytes => 27L * _labels.LongLength;
        internal int ReferenceAt(int i) => _reference[i] - 1;
        internal int WatershedAt(int i) => _labels[i];
        internal float RelativeAt(int i) => _relative[i];
        internal bool IsPrimaryFloor(int i) => (_cellFlags[i] & MAJOR_FLOOR) != 0;
        internal bool IsTributaryFloor(int i) => (_cellFlags[i] & MINOR_FLOOR) != 0;
        internal byte DivideAt(int i) => (byte)(_divideRidge[i] & 0x0F);
        internal byte RidgeAt(int i) => (byte)(_divideRidge[i] >> 4);
        internal byte WallAt(int i) => (byte)(_wallUpperWall[i] & 0x0F);

        private TerrainContours(TerrainMorphology morphology, CoastalMorphology coast, ValleyNetwork network, double microArea, float upperPosition)
        {
            Morphology = morphology;
            Coast = coast;
            Network = network;
            MicroArea = microArea;
            UpperPosition = upperPosition;
            var n = checked(morphology.Width * morphology.Depth);
            _reference = new int[n];
            _labels = new int[n];
            _rawLabels = new int[n];
            _relative = new float[n];
            Array.Fill(_relative, float.NaN);
            _cellFlags = new byte[n];
            _upper = new int[n];
            _position = new float[n];
            Array.Fill(_position, float.NaN);
            _divideRidge = new byte[n];
            _wallUpperWall = new byte[n];
        }

        internal void WriteCheckpoint(BinaryWriter writer, Color32[][] pixels)
        {
            writer.Write(MicroArea); writer.Write(UpperPosition);
            writer.Write(Morphology.Width); writer.Write(Morphology.Depth);
            WorldPipelineCheckpoints.WritePlane(writer, _reference);
            WorldPipelineCheckpoints.WritePlane(writer, _labels);
            WorldPipelineCheckpoints.WritePlane(writer, _rawLabels);
            WorldPipelineCheckpoints.WritePlane(writer, _relative);
            WorldPipelineCheckpoints.WritePlane(writer, _cellFlags);
            WorldPipelineCheckpoints.WritePlane(writer, _upper);
            WorldPipelineCheckpoints.WritePlane(writer, _position);
            WorldPipelineCheckpoints.WritePlane(writer, _divideRidge);
            WorldPipelineCheckpoints.WritePlane(writer, _wallUpperWall);
            writer.Write(UpperWallFaces);
            writer.Write(UpperBelowConnectedUnits);
            writer.Write(UpperAboveConnectedUnits);
            writer.Write(UpperNearRidgeFaces);
            writer.Write(HillsideOverlapPixels);
            writer.Write(UpperDivideOverlapPixels);
            writer.Write(Seconds);
            writer.Write(ThinCandidates);
            writer.Write(ThinMerged);
            writer.Write(ThinMergedUnits);
            writer.Write(SuppressedThinFaces);
            writer.Write(OceanMicroCatchments);
            writer.Write(InlandMicroCatchments);
            writer.Write(RegionalPositionUnits);
            writer.Write(UnresolvedPositionUnits);
            writer.Write(UpperSeeds);
            writer.Write(RawCatchments);
            writer.Write(RetainedCatchments);
            writer.Write(MicroCatchments);
            writer.Write(FringeGroups);
            writer.Write(NativeLandUnits);
            writer.Write(NativeFringeUnits);
            writer.Write(NativeDivideFaces);
            writer.Write(NativeFringeFaces);
            writer.Write(NativeCrestFaces);
            writer.Write(SuppressedMicroFaces);
            writer.Write(LandUnits);
            writer.Write(ChannelReferenceUnits);
            writer.Write(TerminalReferenceUnits);
            writer.Write(UnresolvedUnits);
            writer.Write(NegativeRelativeUnits);
            writer.Write(NativeMinorNodes);
            writer.Write(NativeMajorNodes);
            writer.Write(DivideFaces);
            writer.Write(RidgeFaces);
            writer.Write(WallFaces);
            writer.Write(CoincidentFaces);
            writer.Write(WallNearRidgeFaces);
            writer.Write(CombinedOverlapPixels);
            var g = Morphology.Input.Grid;
            WorldPipelineCheckpoints.WritePreviews(writer, pixels, g.PreviewWidth, g.PreviewDepth);
        }

        internal static TerrainContours ReadCheckpoint(TerrainMorphology morphology, CoastalMorphology coast,
            ValleyNetwork network, BinaryReader reader, out Color32[][] pixels)
        {
            var microArea = reader.ReadDouble(); var upper = reader.ReadSingle();
            if (!double.IsFinite(microArea) || microArea < 0d || microArea > 2d || !float.IsFinite(upper)
                || upper < MIN_UPPER_POSITION || upper > MAX_UPPER_POSITION
                || reader.ReadInt32() != morphology.Width || reader.ReadInt32() != morphology.Depth)
                throw new InvalidDataException("Invalid contour checkpoint settings or dimensions.");
            var result = new TerrainContours(morphology, coast, network, microArea, upper);
            WorldPipelineCheckpoints.ReadPlane(reader, result._reference);
            WorldPipelineCheckpoints.ReadPlane(reader, result._labels);
            WorldPipelineCheckpoints.ReadPlane(reader, result._rawLabels);
            WorldPipelineCheckpoints.ReadPlane(reader, result._relative);
            WorldPipelineCheckpoints.ReadPlane(reader, result._cellFlags);
            WorldPipelineCheckpoints.ReadPlane(reader, result._upper);
            WorldPipelineCheckpoints.ReadPlane(reader, result._position);
            WorldPipelineCheckpoints.ReadPlane(reader, result._divideRidge);
            WorldPipelineCheckpoints.ReadPlane(reader, result._wallUpperWall);
            result.UpperWallFaces = reader.ReadInt64();
            result.UpperBelowConnectedUnits = reader.ReadInt64();
            result.UpperAboveConnectedUnits = reader.ReadInt64();
            result.UpperNearRidgeFaces = reader.ReadInt64();
            result.HillsideOverlapPixels = reader.ReadInt64();
            result.UpperDivideOverlapPixels = reader.ReadInt64();
            result.Seconds = reader.ReadDouble();
            result.ThinCandidates = reader.ReadInt32();
            result.ThinMerged = reader.ReadInt32();
            result.ThinMergedUnits = reader.ReadUInt64();
            result.SuppressedThinFaces = reader.ReadInt64();
            result.OceanMicroCatchments = reader.ReadInt32();
            result.InlandMicroCatchments = reader.ReadInt32();
            result.RegionalPositionUnits = reader.ReadInt64();
            result.UnresolvedPositionUnits = reader.ReadInt64();
            result.UpperSeeds = reader.ReadInt32();
            result.RawCatchments = reader.ReadInt32();
            result.RetainedCatchments = reader.ReadInt32();
            result.MicroCatchments = reader.ReadInt32();
            result.FringeGroups = reader.ReadInt32();
            result.NativeLandUnits = reader.ReadUInt64();
            result.NativeFringeUnits = reader.ReadUInt64();
            result.NativeDivideFaces = reader.ReadInt64();
            result.NativeFringeFaces = reader.ReadInt64();
            result.NativeCrestFaces = reader.ReadInt64();
            result.SuppressedMicroFaces = reader.ReadInt64();
            result.LandUnits = reader.ReadInt64();
            result.ChannelReferenceUnits = reader.ReadInt64();
            result.TerminalReferenceUnits = reader.ReadInt64();
            result.UnresolvedUnits = reader.ReadInt64();
            result.NegativeRelativeUnits = reader.ReadInt64();
            result.NativeMinorNodes = reader.ReadInt32();
            result.NativeMajorNodes = reader.ReadInt32();
            result.DivideFaces = reader.ReadInt64();
            result.RidgeFaces = reader.ReadInt64();
            result.WallFaces = reader.ReadInt64();
            result.CoincidentFaces = reader.ReadInt64();
            result.WallNearRidgeFaces = reader.ReadInt64();
            result.CombinedOverlapPixels = reader.ReadInt64();
            var g = morphology.Input.Grid;
            for (var i = 0; i < result._labels.Length; i++)
            {
                if (result._reference[i] < 0 || result._reference[i] > g.SampleCount
                    || result._upper[i] < 0 || result._upper[i] > result._labels.Length
                    || result._labels[i] < 0 || result._rawLabels[i] < 0
                    || (result._cellFlags[i] & 0xF0) != 0
                    || float.IsInfinity(result._relative[i]) || float.IsInfinity(result._position[i]))
                    throw new InvalidDataException("Invalid contour checkpoint cell.");
            }
            pixels = WorldPipelineCheckpoints.ReadPreviews(reader, g.PreviewWidth, g.PreviewDepth, VIEW_COUNT);
            return result;
        }

        internal static long EstimatedWorkingBytes(TerrainMorphology morphology, ValleyNetwork network)
        {
            var g = morphology.Input.Grid;
            return checked(17L * g.SampleCount + 76L * morphology.Width * morphology.Depth
                + 80L * g.PreviewWidth * g.PreviewDepth + 288L * MIB);
        }

        internal static string AdmissionError(TerrainMorphology morphology,
            CoastalMorphology coast, ValleyNetwork network)
        {
            if (morphology == null || coast == null || network == null
                || !ReferenceEquals(coast.Base, morphology)
                || !ReferenceEquals(network.Input, morphology.Input))
                return "Build current valleys, morphology and coastal morphology first.";
            var g = morphology.Input.Grid;
            if (g.SampleCount > DrainageFields.MAX_SAMPLES)
                return "Terrain contours exceed the canonical sample limit.";
            var bytes = checked(EstimatedWorkingBytes(morphology, network)
                + morphology.ResultBytes + coast.ResultBytes + network.ResultBytes
                + 36L * g.PreviewWidth * g.PreviewDepth);
            var physical = (long)SystemInfo.systemMemorySize * MIB;
            return bytes > 4096L * MIB || physical > 0 && bytes > physical / 2
                ? "Contour analysis exceeds the working memory limit." : null;
        }

        private static void Progress(string message, double fraction)
        {
            if (EditorUtility.DisplayCancelableProgressBar("Terrain contours", message,
                    Mathf.Clamp01((float)fraction)))
                throw new OperationCanceledException("Terrain contour analysis canceled.");
        }

        private int AnalysisCell(int native)
        {
            var g = Morphology.Input.Grid;
            var k = Morphology.CellSize / g.Spacing;
            return Math.Min(Morphology.Depth - 1, native / g.Width / k) * Morphology.Width
                + Math.Min(Morphology.Width - 1, native % g.Width / k);
        }

        private int Neighbour(int i, int direction)
        {
            var w = Morphology.Width;
            var x = i % w;
            var z = i / w;
            return direction switch
            {
                0 => x + 1 < w ? i + 1 : -1,
                1 => z + 1 < Morphology.Depth ? i + w : -1,
                2 => x > 0 ? i - 1 : -1,
                3 => z > 0 ? i - w : -1,
                _ => -1
            };
        }

        private static void SetFace(byte[] faces, int i, int j, int dir, int shift)
        {
            faces[i] |= (byte)(1 << (dir + shift));
            faces[j] |= (byte)(1 << (((dir + 2) & 3) + shift));
        }

        private static double Distance(TerrainMorphology.Cell a, TerrainMorphology.Cell b)
        {
            var dx = b.LandX - a.LandX;
            var dz = b.LandZ - a.LandZ;
            return Math.Sqrt(dx * dx + dz * dz);
        }

        private byte[] ReadGraph(out uint[] area, out int[] catchment)
        {
            var g = Morphology.Input.Grid;
            var n = checked((int)g.SampleCount);
            var direction = new byte[n];
            area = new uint[n];
            catchment = new int[n];
            var block = ResampledHeightfields.BLOCK_SIZE;
            byte[] localDirection = null;
            uint[] localArea = null;
            int[] localCatchment = null;
            for (var bz = 0; bz < g.BlocksZ; bz++)
            for (var bx = 0; bx < g.BlocksX; bx++)
            {
                Progress("Read accepted catchments and drainage", 0.12d * (bz * (double)g.BlocksX + bx)
                    / (g.BlocksX * (double)g.BlocksZ));
                var sx = bx * block;
                var sz = bz * block;
                var bw = Math.Min(block, g.Width - sx);
                var bd = Math.Min(block, g.Depth - sz);
                var count = bw * bd;
                if (localDirection == null || localDirection.Length != count)
                {
                    localDirection = new byte[count];
                    localArea = new uint[count];
                    localCatchment = new int[count];
                }
                Morphology.Input.After.ReadContourBlock(bx, bz, localDirection, localArea, localCatchment);
                for (var z = 0; z < bd; z++)
                {
                    var dest = (sz + z) * g.Width + sx;
                    Array.Copy(localDirection, z * bw, direction, dest, bw);
                    Array.Copy(localArea, z * bw, area, dest, bw);
                    Array.Copy(localCatchment, z * bw, catchment, dest, bw);
                }
            }
            return direction;
        }

        internal uint ChannelThreshold()
        {
            var g = Morphology.Input.Grid;
            return (uint)Math.Ceiling(Math.Min(MIN_CHANNEL_AREA, Network.MinimumArea) * 1000000d
                / (g.Spacing * (double)g.Spacing / 4d));
        }

        internal static bool Channel(byte d, uint area, uint threshold)
            => d <= DrainageFields.EDGE_OUTLET && area >= threshold;

        private static int Root(int[] parent, int id)
        {
            var root = id;
            while (parent[root - 1] != root) root = parent[root - 1];
            while (id != root)
            {
                var next = parent[id - 1];
                parent[id - 1] = root;
                id = next;
            }
            return root;
        }

        private static int GroupID(int raw, int[] parent)
            => raw == 0 ? 0 : parent[raw - 1] == 0 ? raw : Math.Abs(parent[raw - 1]);

        private static bool IsMicro(int raw, int[] parent)
            => raw > 0 && parent[raw - 1] > 0;

        private void JoinMicro(int i, int j, int[] catchment, int[] parent, int dir, byte[] direction)
        {
            var a = catchment[i];
            var b = catchment[j];
            if (a == b || !IsMicro(a, parent) || !IsMicro(b, parent)) return;
            if (direction[a - 1] != direction[b - 1]) return;
            var ra = Root(parent, a);
            var rb = Root(parent, b);
            if (ra == rb) return;
            var ca = AnalysisCell(i);
            var cb = AnalysisCell(j);
            if (!Morphology.GetCell(ca).HasConnectedLand || !Morphology.GetCell(cb).HasConnectedLand
                || CrestEvidence(ca) || CrestEvidence(cb)) return;
            if (ca != cb && !Morphology.CanConnect(ca, cb, dir)) return;
            parent[Math.Max(ra, rb) - 1] = Math.Min(ra, rb);
        }

        private int[] BuildWatersheds(byte[] direction, uint[] area, int[] catchment)
        {
            var g = Morphology.Input.Grid;
            var n = direction.Length;
            var parent = new int[n];
            var drainage = Morphology.Input.After;
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Register original terminal catchments", 0.12d + 0.06d * i / n);
                var d = direction[i];
                if (d < DrainageFields.OCEAN_OUTLET || d > DrainageFields.EDGE_OUTLET) continue;
                if (catchment[i] != i + 1)
                    throw new InvalidDataException("Terminal catchment label does not match stored outlet.");
                RawCatchments++;
                NativeLandUnits += area[i];
                if ((d == DrainageFields.OCEAN_OUTLET || d == DrainageFields.LAKE_OUTLET)
                    && drainage.AreaSquareMetres(area[i]) < MicroArea * 1000000d)
                {
                    parent[i] = i + 1;
                    MicroCatchments++;
                    if (d == DrainageFields.OCEAN_OUTLET) OceanMicroCatchments++;
                    else InlandMicroCatchments++;
                    NativeFringeUnits += area[i];
                }
                else RetainedCatchments++;
            }
            if (NativeLandUnits != drainage.LandAreaUnits)
                throw new InvalidDataException("Terminal catchment areas do not account for all drainage land.");

            ulong registered = 0;
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Group adjacent coastal micro-catchments", 0.18d + 0.08d * i / n);
                if (direction[i] > DrainageFields.EDGE_OUTLET)
                {
                    if (catchment[i] != 0)
                        throw new InvalidDataException("Excluded vertex has a catchment.");
                    continue;
                }
                var raw = catchment[i];
                if (raw <= 0 || raw > n || direction[raw - 1] < DrainageFields.OCEAN_OUTLET
                    || direction[raw - 1] > DrainageFields.EDGE_OUTLET || catchment[raw - 1] != raw)
                    throw new InvalidDataException("Terrestrial vertex has no valid stored terminal.");
                registered += DrainageFields.LocalArea(i, g.Width, g.Depth);
                if (!IsMicro(raw, parent)) continue;
                if (i % g.Width + 1 < g.Width)
                    JoinMicro(i, i + 1, catchment, parent, 0, direction);
                if (i / g.Width + 1 < g.Depth)
                    JoinMicro(i, i + g.Width, catchment, parent, 1, direction);
            }
            if (registered != NativeLandUnits)
                throw new InvalidDataException("Native catchment assignment does not conserve land.");
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Finalize geographical fringe IDs", 0.26d + 0.02d * i / n);
                if (parent[i] == 0) continue;
                parent[i] = Root(parent, i + 1);
                if (parent[i] == i + 1) FringeGroups++;
            }
            ConsolidateThinCatchments(direction, area, catchment, parent);
            return parent;
        }

        private bool ElevatedEvidence(int i)
        {
            var b = Morphology.GetCell(i);
            if (!b.HasConnectedLand || !float.IsFinite(b.MeanHeight)) return true;
            if (CrestEvidence(i)) return true;
            for (var s = 0; s <= 1; s++)
            {
                var v = Morphology.GetScale(i, s);
                if (!v.Valid) continue;
                if (v.RelativeHeight >= Morphology.Applied.MinimumRelief
                    && v.Position >= Morphology.Applied.PositionStrength)
                    return true;
            }
            return false;
        }

        private void ConsolidateThinCatchments(byte[] direction, uint[] area,
            int[] raw, int[] parent)
        {
            if (MicroArea == 0d) return;
            var g = Morphology.Input.Grid;
            var drainage = Morphology.Input.After;
            var n = raw.Length;
            var shapes = new Dictionary<int, Shape>();
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Register narrow-catchment candidates", 0.28d);
                if (direction[i] != DrainageFields.OCEAN_OUTLET
                    && direction[i] != DrainageFields.LAKE_OUTLET) continue;
                if (IsMicro(i + 1, parent) || drainage.AreaSquareMetres(area[i]) > MAX_STRIP_AREA) continue;
                if (shapes.Count >= MAX_SHAPES)
                    throw new InvalidOperationException("Narrow-catchment inventory exceeds the bounded working set.");
                shapes.Add(i + 1, new Shape());
            }
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Measure native catchment shapes", 0.28d);
                var a = raw[i];
                if (!shapes.TryGetValue(a, out var s)) continue;
                var x = i % g.Width;
                var z = i / g.Width;
                Count(x + 1 < g.Width ? raw[i + 1] : 0);
                Count(z + 1 < g.Depth ? raw[i + g.Width] : 0);
                Count(x > 0 ? raw[i - 1] : 0);
                Count(z > 0 ? raw[i - g.Width] : 0);
                void Count(int b)
                {
                    if (a == b) return;
                    s.Perimeter++;
                    if (b != 0) s.LandContacts++;
                }
            }
            foreach (var kv in shapes)
            {
                var s = kv.Value;
                if (s.Perimeter == 0 || s.LandContacts == 0) continue;
                var a = drainage.AreaSquareMetres(area[kv.Key - 1]);
                var width = 2d * a / (s.Perimeter * g.Spacing);
                s.Thin = width > 0d && width < MAX_STRIP_WIDTH
                    && a / (width * width) >= MIN_STRIP_ELONGATION;
                if (s.Thin) ThinCandidates++;
            }
            // Key packs candidate in high 32 bits and potential recipient in low bits.
            var contacts = new Dictionary<long, Contact>();
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Measure terrain-supported consolidation interfaces", 0.28d);
                var a = raw[i];
                if (a == 0) continue;
                if (i % g.Width + 1 < g.Width) Face(i + 1, 0);
                if (i / g.Width + 1 < g.Depth) Face(i + g.Width, 1);
                void Face(int j, int dir)
                {
                    var b = raw[j];
                    if (b == 0 || a == b) return;
                    var ca = AnalysisCell(i);
                    var cb = AnalysisCell(j);
                    Consider(a, b, ca, cb, dir);
                    Consider(b, a, cb, ca, dir + 2);
                }
                void Consider(int from, int to, int ca, int cb, int dir)
                {
                    if (!shapes.TryGetValue(from, out var s) || !s.Thin
                        || IsMicro(to, parent)
                        || direction[from - 1] != direction[to - 1]
                        || area[to - 1] < 2UL * area[from - 1]
                        || shapes.TryGetValue(to, out var target) && target.Thin) return;
                    var key = ((long)from << 32) | (uint)to;
                    if (!contacts.TryGetValue(key, out var c))
                    {
                        if (contacts.Count >= MAX_CONTACTS)
                            throw new InvalidOperationException("Narrow-catchment interfaces exceed the bounded working set.");
                        contacts.Add(key, c = new Contact());
                    }
                    c.Count++;
                    if (CrestEvidence(ca) || CrestEvidence(cb)) c.Crest++;
                    if (ElevatedEvidence(ca) || ElevatedEvidence(cb)
                        || ca != cb && !Morphology.CanConnect(ca, cb, dir)) c.ElevatedOrUnknown++;
                }
            }
            foreach (var kv in contacts)
            {
                var from = (int)(kv.Key >> 32);
                var to = (int)(uint)kv.Key;
                var s = shapes[from];
                var c = kv.Value;
                if (c.Count * (double)g.Spacing < 64d || c.Count < 0.35d * s.LandContacts
                    || c.Crest != 0 || c.ElevatedOrUnknown > 0.10d * c.Count) continue;
                if (c.Count > s.BestContacts || c.Count == s.BestContacts && to < s.Target)
                {
                    s.Target = to;
                    s.BestContacts = c.Count;
                }
            }
            foreach (var kv in shapes)
            {
                var s = kv.Value;
                if (s.Target == 0) continue;
                // Negative parent is a one-hop geographical strip assignment, not a micro group.
                parent[kv.Key - 1] = -s.Target;
                ThinMerged++;
                ThinMergedUnits += area[kv.Key - 1];
            }
        }

        private int[] ResolveWallReferences(byte[] direction, uint[] area, uint threshold)
        {
            var g = Morphology.Input.Grid;
            var n = direction.Length;
            var reference = new int[n];
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Register wall reference sources", 0.28d + 0.03d * i / n);
                var d = direction[i];
                if (d > DrainageFields.EDGE_OUTLET) continue;
                reference[i] = Channel(d, area[i], threshold) || d >= 8 ? i + 1 : -1;
            }
            var work = 0;
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Resolve wall-relative drainage height", 0.31d + 0.10d * i / n);
                if (reference[i] != -1) continue;
                var j = i;
                while (reference[j] == -1)
                {
                    if ((work++ & 65535) == 0)
                        Progress("Resolve wall-relative drainage height", 0.31d + 0.10d * i / n);
                    reference[j] = -2;
                    j = DrainageFields.Receiver(j, direction[j], g.Width);
                    if ((uint)j >= (uint)n) throw new InvalidDataException("Receiver outside the grid.");
                }
                var resolved = reference[j];
                if (resolved <= 0) throw new InvalidDataException("Cyclic or non-land drainage path.");
                j = i;
                while (reference[j] == -2)
                {
                    if ((work++ & 65535) == 0)
                        Progress("Resolve wall-relative drainage height", 0.31d + 0.10d * i / n);
                    reference[j] = resolved;
                    j = DrainageFields.Receiver(j, direction[j], g.Width);
                }
            }
            return reference;
        }

        private void RegisterReferences(byte[] direction, uint[] area, int[] catchment,
            int[] parent, int[] reference, uint threshold, byte[] floorPixels)
        {
            var g = Morphology.Input.Grid;
            var best = new double[_labels.Length];
            Array.Fill(best, double.PositiveInfinity);
            for (var i = 0; i < direction.Length; i++)
            {
                if ((i & 65535) == 0) Progress("Register land references and channel lines", 0.41d + 0.11d * i / direction.Length);
                if (direction[i] > DrainageFields.EDGE_OUTLET) continue;
                var cell = AnalysisCell(i);
                var b = Morphology.GetCell(cell);
                var x = i % g.Width;
                var z = i / g.Width;
                if (Channel(direction[i], area[i], threshold))
                {
                    var major = Morphology.Input.After.AreaSquareMetres(area[i]) / 1000000d >= Network.MinimumArea;
                    var flag = major ? MAJOR_FLOOR : MINOR_FLOOR;
                    _cellFlags[cell] |= flag;
                    if (major) NativeMajorNodes++; else NativeMinorNodes++;
                    var px = DrainageFields.MapIndex(x, g.Width, g.PreviewWidth);
                    var pz = DrainageFields.MapIndex(z, g.Depth, g.PreviewDepth);
                    floorPixels[pz * g.PreviewWidth + px] |= flag;
                }
                if (b.LandUnits == 0 || !double.IsFinite(b.LandX) || !double.IsFinite(b.LandZ)) continue;
                var dx = g.MinX + x * (double)g.Spacing - b.LandX;
                var dz = g.MinZ + z * (double)g.Spacing - b.LandZ;
                var dist = dx * dx + dz * dz;
                if (dist >= best[cell]) continue;
                best[cell] = dist;
                _reference[cell] = reference[i];
                var raw = catchment[i];
                _rawLabels[cell] = raw;
                _labels[cell] = GroupID(raw, parent);
                _cellFlags[cell] = (byte)((_cellFlags[cell] & ~FRINGE_FLAG)
                    | (IsMicro(raw, parent) ? FRINGE_FLAG : 0));
            }

            for (var i = 0; i < _labels.Length; i++)
            {
                if ((i & 65535) == 0) Progress("Account for every terrestrial cell", 0.52d + 0.02d * i / _labels.Length);
                var b = Morphology.GetCell(i);
                if (b.LandUnits == 0) continue;
                LandUnits += b.LandUnits;
                var r = ReferenceAt(i);
                if (r < 0 || _labels[i] == 0 || !b.HasConnectedLand || !float.IsFinite(b.MeanHeight))
                {
                    UnresolvedUnits += b.LandUnits;
                    continue;
                }
                var referenceCell = Morphology.GetCell(AnalysisCell(r));
                if (!referenceCell.HasConnectedLand || !float.IsFinite(referenceCell.MeanHeight))
                {
                    UnresolvedUnits += b.LandUnits;
                    continue;
                }
                _relative[i] = b.MeanHeight - referenceCell.MeanHeight;
                if (_relative[i] < 0f) NegativeRelativeUnits += b.LandUnits;
                if (Channel(direction[r], area[r], threshold)) ChannelReferenceUnits += b.LandUnits;
                else TerminalReferenceUnits += b.LandUnits;
            }
        }

        private bool CrestEvidence(int i)
        {
            var b = Morphology.GetCell(i);
            return b.Kind == TerrainMorphology.Landform.RidgeOrSummit
                && b.CrestScale != byte.MaxValue;
        }

        private byte NativeBoundaryKind(int a, int b, int[] parent, int ca, int cb)
        {
            if (a == 0 || b == 0 || GroupID(a, parent) == GroupID(b, parent)) return 0;
            var crest = CrestEvidence(ca) || CrestEvidence(cb);
            if (crest) return 2;
            var ma = IsMicro(a, parent);
            var mb = IsMicro(b, parent);
            if (ma && mb) return 0;
            return ma || mb ? (byte)4 : (byte)1;
        }

        private void PaintNativeFace(byte[] target, int i, int dir, byte flag)
        {
            var g = Morphology.Input.Grid;
            var x = 2 * (i % g.Width);
            var z = 2 * (i / g.Width);
            var maxX = 2 * (g.Width - 1);
            var maxZ = 2 * (g.Depth - 1);
            int x0, x1, z0, z1;
            if (dir == 0)
            {
                x0 = x1 = x + 1;
                z0 = Math.Max(0, z - 1);
                z1 = Math.Min(maxZ, z + 1);
            }
            else
            {
                z0 = z1 = z + 1;
                x0 = Math.Max(0, x - 1);
                x1 = Math.Min(maxX, x + 1);
            }
            PaintLine(target, g.PreviewWidth, g.PreviewDepth,
                DrainageFields.MapIndex(x0, maxX + 1, g.PreviewWidth),
                DrainageFields.MapIndex(z0, maxZ + 1, g.PreviewDepth),
                DrainageFields.MapIndex(x1, maxX + 1, g.PreviewWidth),
                DrainageFields.MapIndex(z1, maxZ + 1, g.PreviewDepth), flag);
        }

        private byte[] TraceNativeDivides(int[] catchment, int[] parent)
        {
            var g = Morphology.Input.Grid;
            var n = catchment.Length;
            var pixels = new byte[checked(g.PreviewWidth * g.PreviewDepth)];
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Trace existing watershed interfaces", 0.54d + 0.08d * i / n);
                var a = catchment[i];
                if (a == 0) continue;
                if (i % g.Width + 1 < g.Width) Face(i + 1, 0);
                if (i / g.Width + 1 < g.Depth) Face(i + g.Width, 1);

                void Face(int j, int dir)
                {
                    var b = catchment[j];
                    if (b == 0 || a == b) return;
                    var flag = NativeBoundaryKind(a, b, parent, AnalysisCell(i), AnalysisCell(j));
                    if (flag == 0)
                    {
                        if (IsMicro(a, parent) && IsMicro(b, parent)) SuppressedMicroFaces++;
                        else if (GroupID(a, parent) == GroupID(b, parent)) SuppressedThinFaces++;
                        return;
                    }
                    NativeDivideFaces++;
                    if (flag == 2) NativeCrestFaces++;
                    if (IsMicro(a, parent) || IsMicro(b, parent)) NativeFringeFaces++;
                    PaintNativeFace(pixels, i, dir, flag);
                }
            }
            return pixels;
        }

        private void TraceDivides()
        {
            var n = _labels.Length;
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Register coarse divide inspection evidence", 0.62d + 0.03d * i / n);
                if (_labels[i] == 0) continue;
                for (var dir = 0; dir < 2; dir++)
                {
                    var j = Neighbour(i, dir);
                    if (j < 0 || _labels[j] == 0 || _labels[i] == _labels[j]
                        || !Morphology.CanConnect(i, j, dir)) continue;
                    var crest = CrestEvidence(i) || CrestEvidence(j);
                    if ((_cellFlags[i] & FRINGE_FLAG) != 0
                        && (_cellFlags[j] & FRINGE_FLAG) != 0 && !crest) continue;
                    SetFace(_divideRidge, i, j, dir, 0);
                    DivideFaces++;
                    if (!crest) continue;
                    SetFace(_divideRidge, i, j, dir, 4);
                    RidgeFaces++;
                }
            }
        }

        private bool NearRidge(int i)
        {
            var w = Morphology.Width;
            var x = i % w;
            var z = i / w;
            for (var dz = -2; dz <= 2; dz++)
            for (var dx = -2; dx <= 2; dx++)
            {
                if (dx * dx + dz * dz > 4) continue;
                var a = x + dx; var b = z + dz;
                if ((uint)a < (uint)w && (uint)b < (uint)Morphology.Depth && (_divideRidge[b * w + a] & 0xF0) != 0)
                    return true;
            }
            return false;
        }

        private bool UplandSeed(int i)
        {
            var b = Morphology.GetCell(i);
            if (_labels[i] == 0 || !b.HasConnectedLand || !float.IsFinite(b.MeanHeight)
                || !float.IsFinite(_relative[i])) return false;
            var relief = Math.Max(12d, 1.5d * Morphology.Applied.MinimumRelief);
            if (_relative[i] < relief) return false;
            if (CrestEvidence(i) && b.CrestScale == 0) return true;
            // Broad elevation evidence, not just a local steep cell or arbitrary divide.
            var v = Morphology.GetScale(i, 1); // 512 m
            var u = Morphology.GetScale(i, 2); // 2048 m
            var strength = Morphology.Applied.PositionStrength;
            var elevated = v.Valid && v.RelativeHeight >= Morphology.Applied.MinimumRelief
                && v.Position >= strength;
            var broad = u.Valid && u.RelativeHeight >= 2d * Morphology.Applied.MinimumRelief
                && u.Position >= strength;
            return elevated && broad && ((_divideRidge[i] & 0x0F) != 0
                || b.Kind == TerrainMorphology.Landform.RidgeOrSummit);
        }

        private bool SameRegionFace(int i, int j, int dir)
            => j >= 0 && _labels[i] != 0 && _labels[i] == _labels[j]
                && Morphology.CanConnect(i, j, dir);

        private bool FloorAnchor(int i)
            => (_cellFlags[i] & (MINOR_FLOOR | MAJOR_FLOOR)) != 0 && !CrestEvidence(i);

        private bool UplandAnchor(int i) => _upper[i] == i + 1 && !FloorAnchor(i);

        private void BuildRegionalPosition()
        {
            var n = _labels.Length;
            var queue = new Queue<int>(Math.Min(n, 4096));
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Register enclosing uplands", 0.65d);
                if (!UplandSeed(i)) continue;
                _upper[i] = i + 1;
                UpperSeeds++;
            }
            // Each cell's upper reference is the top of its own slope: follow the steepest
            // higher neighbour inside the region until a seed or a regional local top.
            var path = new List<int>();
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Associate terrain with enclosing uplands", 0.68d);
                if (_upper[i] != 0 || _labels[i] == 0) continue;
                var start = Morphology.GetCell(i);
                if (!start.HasConnectedLand || !float.IsFinite(start.MeanHeight)) continue;
                path.Clear();
                var c = i;
                while (_upper[c] == 0)
                {
                    path.Add(c);
                    var best = -1;
                    var bestHeight = (double)Morphology.GetCell(c).MeanHeight;
                    for (var dir = 0; dir < 4; dir++)
                    {
                        var j = Neighbour(c, dir);
                        if (!SameRegionFace(c, j, dir)) continue;
                        var h = (double)Morphology.GetCell(j).MeanHeight;
                        if (float.IsFinite((float)h) && h > bestHeight) { best = j; bestHeight = h; }
                    }
                    if (best < 0) { _upper[c] = c + 1; break; }
                    c = best;
                }
                var top = _upper[c];
                for (var p = 0; p < path.Count; p++) _upper[path[p]] = top;
            }
            var head = 0;
            var minimumRelief = Math.Max(12d, 1.5d * Morphology.Applied.MinimumRelief);
            var mismatch = Math.Max(8d, Morphology.Applied.MinimumRelief);
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Calculate regional valley position", 0.71d);
                var b = Morphology.GetCell(i);
                var r = UpperReferenceAt(i);
                if (r < 0 || !b.HasConnectedLand || !float.IsFinite(b.MeanHeight)
                    || !float.IsFinite(_relative[i]) || _relative[i] < -mismatch) continue;
                var lower = (double)b.MeanHeight - _relative[i];
                var upper = (double)Morphology.GetCell(r).MeanHeight;
                var range = upper - lower;
                if (!double.IsFinite(range) || range < minimumRelief) continue;
                var p = (float)Math.Clamp(_relative[i] / range, 0d, 1d);
                _position[i] = FloorAnchor(i) ? 0f : UplandAnchor(i) ? 1f : p;
            }
            var next = new float[n];
            for (var pass = 0; pass < 2; pass++)
            {
                for (var i = 0; i < n; i++)
                {
                    if ((i & 65535) == 0) Progress("Reconcile regional reference coordinate", 0.73d + pass * 0.02d);
                    var p = _position[i];
                    if (!float.IsFinite(p) || FloorAnchor(i) || UplandAnchor(i))
                    {
                        next[i] = p;
                        continue;
                    }
                    var sum = 4d * p;
                    var count = 4;
                    for (var dir = 0; dir < 4; dir++)
                    {
                        var j = Neighbour(i, dir);
                        if (!SameRegionFace(i, j, dir) || !float.IsFinite(_position[j])) continue;
                        sum += _position[j];
                        count++;
                    }
                    next[i] = (float)(sum / count);
                }
                Array.Copy(next, _position, n);
            }
            queue.Clear();
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Register connected lower terrain", 0.77d);
                var b = Morphology.GetCell(i);
                if (!float.IsFinite(_position[i]))
                {
                    UnresolvedPositionUnits += b.LandUnits;
                    continue;
                }
                RegionalPositionUnits += b.LandUnits;
                if (_position[i] > WALL_POSITION) continue;
                var r = ReferenceAt(i);
                if (!FloorAnchor(i) && (r < 0 || AnalysisCell(r) != i)) continue;
                _cellFlags[i] |= BOTTOM_FLAG;
                queue.Enqueue(i);
            }
            head = 0;
            while (queue.Count > 0)
            {
                if ((head & 65535) == 0) Progress("Connect lower terrain to real drainage references", 0.79d);
                var i = queue.Dequeue();
                head++;
                for (var dir = 0; dir < 4; dir++)
                {
                    var j = Neighbour(i, dir);
                    if (!SameRegionFace(i, j, dir) || (_cellFlags[j] & BOTTOM_FLAG) != 0
                        || !float.IsFinite(_position[j]) || _position[j] > WALL_POSITION) continue;
                    _cellFlags[j] |= BOTTOM_FLAG;
                    queue.Enqueue(j);
                }
            }
        }

        private void TraceWalls()
        {
            var n = _labels.Length;
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Extract regional lower hillside contours", 0.81d + 0.06d * i / n);
                if ((_cellFlags[i] & BOTTOM_FLAG) == 0) continue;
                var a = Morphology.GetCell(i);
                for (var dir = 0; dir < 4; dir++)
                {
                    var j = Neighbour(i, dir);
                    if (!SameRegionFace(i, j, dir) || (_cellFlags[j] & BOTTOM_FLAG) != 0
                        || !float.IsFinite(_position[j]) || _position[j] <= WALL_POSITION) continue;
                    var b = Morphology.GetCell(j);
                    if (!float.IsFinite(b.MeanHeight) || b.MeanHeight + 0.001f < a.MeanHeight) continue;
                    SetFace(_wallUpperWall, i, j, dir, 0);
                    WallFaces++;
                    if ((_divideRidge[i] & (1 << dir)) != 0) CoincidentFaces++;
                    if (NearRidge(i) || NearRidge(j)) WallNearRidgeFaces++;
                }
            }
        }

        private void TraceUpperWalls()
        {
            const byte below = 1;
            const byte above = 2;
            var n = _labels.Length;
            var connected = new byte[n];
            var queue = new Queue<int>(Math.Min(n, 4096));

            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Register valley-connected upper hillside references", 0.87d);
                if ((_cellFlags[i] & BOTTOM_FLAG) == 0 || !float.IsFinite(_position[i])
                    || _position[i] > UpperPosition) continue;
                connected[i] = below;
                queue.Enqueue(i);
            }
            var head = 0;
            while (queue.Count > 0)
            {
                if ((head & 65535) == 0) Progress("Connect terrain below upper hillside", 0.874d);
                var i = queue.Dequeue();
                head++;
                UpperBelowConnectedUnits += Morphology.GetCell(i).LandUnits;
                for (var dir = 0; dir < 4; dir++)
                {
                    var j = Neighbour(i, dir);
                    if (!SameRegionFace(i, j, dir) || connected[j] != 0
                        || !float.IsFinite(_position[j]) || _position[j] > UpperPosition) continue;
                    connected[j] = below;
                    queue.Enqueue(j);
                }
            }

            queue.Clear();
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Register valid upland anchors", 0.878d);
                if (!UplandAnchor(i) || !float.IsFinite(_position[i])
                    || _position[i] <= UpperPosition) continue;
                connected[i] = above;
                queue.Enqueue(i);
            }
            head = 0;
            while (queue.Count > 0)
            {
                if ((head & 65535) == 0) Progress("Connect enclosing upland terrain", 0.882d);
                var i = queue.Dequeue();
                head++;
                UpperAboveConnectedUnits += Morphology.GetCell(i).LandUnits;
                for (var dir = 0; dir < 4; dir++)
                {
                    var j = Neighbour(i, dir);
                    if (!SameRegionFace(i, j, dir) || connected[j] != 0
                        || !float.IsFinite(_position[j]) || _position[j] <= UpperPosition) continue;
                    connected[j] = above;
                    queue.Enqueue(j);
                }
            }

            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Extract upper hillside contours", 0.886d + 0.004d * i / n);
                if (connected[i] != below) continue;
                var a = Morphology.GetCell(i);
                for (var dir = 0; dir < 4; dir++)
                {
                    var j = Neighbour(i, dir);
                    if (!SameRegionFace(i, j, dir) || connected[j] != above) continue;
                    var b = Morphology.GetCell(j);
                    if (!float.IsFinite(a.MeanHeight) || !float.IsFinite(b.MeanHeight)
                        || b.MeanHeight + 0.001f < a.MeanHeight) continue;
                    SetFace(_wallUpperWall, i, j, dir, 4);
                    UpperWallFaces++;
                    if (NearRidge(i) || NearRidge(j)) UpperNearRidgeFaces++;
                }
            }
        }

        private static void PaintLine(byte[] target, int width, int height,
            int x0, int z0, int x1, int z1, byte flag)
        {
            var dx = Math.Abs(x1 - x0);
            var dz = -Math.Abs(z1 - z0);
            var sx = x0 < x1 ? 1 : -1;
            var sz = z0 < z1 ? 1 : -1;
            var error = dx + dz;
            while (true)
            {
                if ((uint)x0 < (uint)width && (uint)z0 < (uint)height)
                    target[z0 * width + x0] |= flag;
                if (x0 == x1 && z0 == z1) break;
                var twice = 2 * error;
                if (twice >= dz) { error += dz; x0 += sx; }
                if (twice <= dx) { error += dx; z0 += sz; }
            }
        }

        private void RegisterFloorEdges(byte[] direction, uint[] area, uint threshold, byte[] pixels)
        {
            var g = Morphology.Input.Grid;
            for (var i = 0; i < direction.Length; i++)
            {
                if ((i & 65535) == 0) Progress("Register actual channel edges", 0.89d);
                if (!Channel(direction[i], area[i], threshold) || direction[i] >= 8) continue;
                var j = DrainageFields.Receiver(i, direction[i], g.Width);
                var major = Morphology.Input.After.AreaSquareMetres(area[i]) / 1000000d >= Network.MinimumArea;
                PaintLine(pixels, g.PreviewWidth, g.PreviewDepth,
                    DrainageFields.MapIndex(i % g.Width, g.Width, g.PreviewWidth),
                    DrainageFields.MapIndex(i / g.Width, g.Depth, g.PreviewDepth),
                    DrainageFields.MapIndex(j % g.Width, g.Width, g.PreviewWidth),
                    DrainageFields.MapIndex(j / g.Width, g.Depth, g.PreviewDepth),
                    major ? MAJOR_FLOOR : MINOR_FLOOR);
            }
        }

        private void PaintFace(byte[] target, int i, int dir, byte flag)
        {
            var g = Morphology.Input.Grid;
            var k = Morphology.CellSize / g.Spacing;
            var x = i % Morphology.Width * k;
            var z = i / Morphology.Width * k;
            int x0, z0, x1, z1;
            if (dir == 0)
            {
                x0 = x1 = x + k; z0 = z; z1 = z + k;
            }
            else
            {
                x0 = x; x1 = x + k; z0 = z1 = z + k;
            }
            PaintLine(target, g.PreviewWidth, g.PreviewDepth,
                DrainageFields.MapIndex(x0, g.Width, g.PreviewWidth),
                DrainageFields.MapIndex(z0, g.Depth, g.PreviewDepth),
                DrainageFields.MapIndex(x1, g.Width, g.PreviewWidth),
                DrainageFields.MapIndex(z1, g.Depth, g.PreviewDepth), flag);
        }

        private static Color32 WatershedColour(int id, bool fringe)
        {
            var h = unchecked((uint)id * 2654435761u);
            h ^= h >> 16;
            if (fringe)
                return new Color32((byte)(92 + (h & 31)),
                    (byte)(120 + ((h >> 8) & 31)), (byte)(134 + ((h >> 16) & 31)), 255);
            return new Color32((byte)(80 + (h & 127)),
                (byte)(80 + ((h >> 8) & 127)), (byte)(80 + ((h >> 16) & 127)), 255);
        }

        /// <summary>Returns the drainage-connected P<=0.05 morphology-cell mask.</summary>
        internal byte[] BuildFloodplainMask()
        {
            var n = _labels.Length;
            var connected = new byte[n];
            var queue = new Queue<int>(Math.Min(n, 4096));

            bool Eligible(int i)
                => (_cellFlags[i] & BOTTOM_FLAG) != 0 && float.IsFinite(_position[i])
                    && _position[i] <= FLOODPLAIN_POSITION;

            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0)
                    Progress("Register floodplain drainage references", .2d * i / n);
                if (!Eligible(i)) continue;
                var r = ReferenceAt(i);
                if (!FloorAnchor(i) && (r < 0 || AnalysisCell(r) != i)) continue;
                connected[i] = 1;
                queue.Enqueue(i);
            }

            var head = 0;
            while (queue.Count > 0)
            {
                if ((head & 65535) == 0)
                    Progress("Connect floodplain terrain", .2d + .3d * head / n);
                var i = queue.Dequeue();
                head++;
                for (var dir = 0; dir < 4; dir++)
                {
                    var j = Neighbour(i, dir);
                    if (!SameRegionFace(i, j, dir) || connected[j] != 0 || !Eligible(j))
                        continue;
                    connected[j] = 1;
                    queue.Enqueue(j);
                }
            }

            return connected;
        }

        /// <summary>Builds transient floodplain outline and region previews from the current regional position.</summary>
        internal Color32[][] MakeFloodplainPreviews()
        {
            var connected = BuildFloodplainMask();
            var n = connected.Length;

            var g = Morphology.Input.Grid;
            var pw = g.PreviewWidth;
            var pd = g.PreviewDepth;
            var count = checked(pw * pd);
            var outline = new byte[count];
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0)
                    Progress("Trace floodplain threshold crossings", .5d + .3d * i / n);
                if (connected[i] == 0) continue;
                var a = Morphology.GetCell(i);
                if (!float.IsFinite(a.MeanHeight)) continue;
                for (var dir = 0; dir < 4; dir++)
                {
                    var j = Neighbour(i, dir);
                    if (!SameRegionFace(i, j, dir) || connected[j] != 0
                        || !float.IsFinite(_position[j])
                        || _position[j] <= FLOODPLAIN_POSITION) continue;
                    var b = Morphology.GetCell(j);
                    if (!float.IsFinite(b.MeanHeight) || b.MeanHeight + .001f < a.MeanHeight)
                        continue;
                    // PaintFace expects the canonical east or north face.
                    if (dir < 2) PaintFace(outline, i, dir, 1);
                    else PaintFace(outline, j, dir - 2, 1);
                }
            }

            var result = new[] { new Color32[count], new Color32[count] };
            for (var p = 0; p < count; p++)
            {
                if ((p & 65535) == 0)
                    Progress("Compose floodplain maps", .8d + .19d * p / count);
                if (!Morphology.IsPreviewLand(p)) continue;
                var native = DrainageFields.MapIndex(p / pw, pd, g.Depth) * g.Width
                    + DrainageFields.MapIndex(p % pw, pw, g.Width);
                if (connected[AnalysisCell(native)] != 0)
                    result[1][p] = FLOODPLAIN_REGION;
                if (outline[p] != 0)
                {
                    result[0][p] = FLOODPLAIN_BOUNDARY;
                    result[1][p] = FLOODPLAIN_BOUNDARY;
                }
            }
            return result;
        }

        private Color32[][] MakePreviews(byte[] floorPixels, byte[] divides, int[] catchment, int[] parent)
        {
            var g = Morphology.Input.Grid;
            var pw = g.PreviewWidth;
            var pd = g.PreviewDepth;
            var count = checked(pw * pd);
            var walls = new byte[count];
            for (var i = 0; i < _labels.Length; i++)
            {
                if ((i & 65535) == 0) Progress("Register valley wall contours", 0.90d + 0.03d * i / _labels.Length);
                for (var dir = 0; dir < 2; dir++)
                {
                    var bit = 1 << dir;
                    if ((_wallUpperWall[i] & bit) != 0) PaintFace(walls, i, dir, 1);
                    if ((_wallUpperWall[i] & (bit << 4)) != 0) PaintFace(walls, i, dir, 2);
                }
            }
            var result = new Color32[VIEW_COUNT][];
            for (var view = 0; view < VIEW_COUNT; view++) result[view] = new Color32[count];
            for (var p = 0; p < count; p++)
            {
                if ((p & 65535) == 0) Progress("Compose contour and region review", 0.93d + 0.06d * p / count);
                if (!Morphology.IsPreviewLand(p)) continue;
                var native = DrainageFields.MapIndex(p / pw, pd, g.Depth) * g.Width
                    + DrainageFields.MapIndex(p % pw, pw, g.Width);
                var raw = catchment[native];
                if (raw != 0) result[4][p] = WatershedColour(GroupID(raw, parent), IsMicro(raw, parent));
                var divide = divides[p] != 0;
                var lower = (walls[p] & 1) != 0;
                var upper = (walls[p] & 2) != 0;
                var floor = floorPixels[p] != 0;
                if (divide)
                    result[1][p] = (divides[p] & 2) != 0 ? RIDGE
                        : (divides[p] & 1) != 0 ? DIVIDE : FRINGE;
                if (lower) result[2][p] = WALL;
                if (floor) result[3][p] = (floorPixels[p] & MAJOR_FLOOR) != 0 ? FLOOR : TRIBUTARY;
                if (upper) result[5][p] = UPPER_WALL;

                if (divide && lower) CombinedOverlapPixels++;
                if (divide && upper) UpperDivideOverlapPixels++;
                if (lower && upper) HillsideOverlapPixels++;

                if (divide && (lower || upper)) result[0][p] = COINCIDENT;
                else if (floor) result[0][p] = result[3][p];
                else if (lower && upper) result[0][p] = HILLSIDE_OVERLAP;
                else if (upper) result[0][p] = UPPER_WALL;
                else if (lower) result[0][p] = WALL;
                else if (divide) result[0][p] = result[1][p];
            }
            return result;
        }

        internal static TerrainContours Build(TerrainMorphology morphology, CoastalMorphology coast,
            ValleyNetwork network, double microArea, float upperPosition, out Color32[][] pixels)
        {
            var admission = AdmissionError(morphology, coast, network);
            if (admission != null) throw new InvalidOperationException(admission);
            if (!double.IsFinite(microArea) || microArea < 0d || microArea > 2d)
                throw new ArgumentOutOfRangeException(nameof(microArea));
            if (!float.IsFinite(upperPosition) || upperPosition < MIN_UPPER_POSITION
                || upperPosition > MAX_UPPER_POSITION)
                throw new ArgumentOutOfRangeException(nameof(upperPosition));
            var watch = Stopwatch.StartNew();
            var t = new TerrainContours(morphology, coast, network, microArea, upperPosition);
            var g = morphology.Input.Grid;
            var floorPixels = new byte[checked(g.PreviewWidth * g.PreviewDepth)];
            var direction = t.ReadGraph(out var area, out var catchment);
            var parent = t.BuildWatersheds(direction, area, catchment);
            var threshold = t.ChannelThreshold();
            var reference = t.ResolveWallReferences(direction, area, threshold);
            t.RegisterReferences(direction, area, catchment, parent, reference, threshold, floorPixels);
            var divides = t.TraceNativeDivides(catchment, parent);
            t.TraceDivides();
            t.BuildRegionalPosition();
            t.TraceWalls();
            t.TraceUpperWalls();
            t.RegisterFloorEdges(direction, area, threshold, floorPixels);
            pixels = t.MakePreviews(floorPixels, divides, catchment, parent);
            t.Seconds = watch.Elapsed.TotalSeconds;
            return t;
        }
    }
}
