using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    internal sealed class TerrainElevationTargets
    {
        internal const double DEFAULT_GRADE_PERCENT = 4d;
        internal const double DEFAULT_REVIEW_LIMIT = 10d;
        internal const double DEFAULT_CHANGE_LIMIT = 20d;
        internal const int DEFAULT_WIDTH_CELLS = 8;
        internal const int DEFAULT_SPAN_CELLS = 32;
        internal const double DEFAULT_TRANSITION_PERCENT = 25d;
        private const int TRANSITION_CELLS = 4;
        private const double BAND_RELIEF = 8d, AXIS_SMOOTH_RADIUS = 128d;
        private const int MAX_FIT_SIDE = 128;
        private const byte OUTER_EDGE = 1, BAND_EDGE = 2, BAND_MARGIN = 4;

        private const double SECTION_LIMIT = 2048d;
        private const double BEARING_RADIUS = 256d;
        private const double WALL_RUN = 64d;
        private const double WALL_GRADE = 0.21255656167d; // tan(12 degrees)
        private const int RAY_CAPACITY = 2 * 64 + 8;
        private const byte MEASURED_WALL = 8;

        private const double STATION_STEP = 96d, BANK_WINDOW = 384d;
        private const double SPINE_RADIUS = 128d, SPINE_SHIFT = 16d;
        private const double JOIN_DISTANCE = 256d;
        private const int MAX_EDGE_SWEEPS = 32;
        private const byte RAW_TRACE = 1, RAW_WALL = 2, RAW_OPEN = 4;

        private readonly int[] _drainAxis, _rawStation, _stationForSlot;
        private readonly float[] _relativeHeight;
        private readonly byte[] _rawFlags;
        private readonly double[] _stationX, _stationZ, _leftBank, _rightBank;

        internal int StationForSlot(int slot) => slot < 0 ? -1 : _stationForSlot[slot] - 1;
        internal int DrainageAxisSlot(int i) => _drainAxis[i] - 1;
        internal float RelativeHeight(int i) => _relativeHeight[i];
        internal int RawStation(int i) => _rawStation[i] - 1;
        internal double LeftBank(int station) => _leftBank[station];
        internal double RightBank(int station) => _rightBank[station];
        internal long AssociatedUnits { get; private set; }
        internal long UnassociatedUnits { get; private set; }
        internal long NegativeRelativeUnits { get; private set; }
        internal int ReconstructedStations { get; private set; }
        internal int ClippedStations { get; private set; }
        internal int UnresolvedJunctions { get; private set; }

        internal enum SideStop : byte
        {
            Invalid, Wall, Crest, Barrier, Water, Disconnected, Edge, Limit, AxisMismatch
        }

        internal readonly struct CrossSection
        {
            internal readonly double NormalX, NormalZ, LeftWidth, RightWidth, LeftObserved, RightObserved;
            internal readonly SideStop LeftStop, RightStop;

            internal CrossSection(double nx, double nz, double left, double right,
                double leftObserved, double rightObserved, SideStop leftStop, SideStop rightStop)
            {
                NormalX = nx;
                NormalZ = nz;
                LeftWidth = left;
                RightWidth = right;
                LeftObserved = leftObserved;
                RightObserved = rightObserved;
                LeftStop = leftStop;
                RightStop = rightStop;
            }

            internal bool Valid => NormalX != 0d || NormalZ != 0d;
        }

        private readonly struct RayCell
        {
            internal readonly int Index;
            internal readonly double Entry, Exit, Height;
            internal double Distance => (Entry + Exit) * 0.5d;
            internal RayCell(int index, double entry, double exit, double height)
            {
                Index = index;
                Entry = entry;
                Exit = exit;
                Height = height;
            }
        }

        private readonly struct RayResult
        {
            internal readonly int ObservedCount, AcceptedCount;
            internal readonly double Observed, Width, Floor;
            internal readonly SideStop Stop;

            internal RayResult(int observedCount, int acceptedCount, double observed,
                double width, double floor, SideStop stop)
            {
                ObservedCount = observedCount;
                AcceptedCount = acceptedCount;
                Observed = observed;
                Width = width;
                Floor = floor;
                Stop = stop;
            }
        }

        internal readonly struct CrossPoint
        {
            internal readonly double Distance, Height;
            internal CrossPoint(double distance, double height)
            {
                Distance = distance;
                Height = height;
            }
        }

        private readonly CrossSection[] _sections;
        internal CrossSection GetCrossSection(int slot) => _sections[slot];
        internal int SectionCount { get; private set; }
        internal int InvalidSections { get; private set; }
        internal int TwoWallSections { get; private set; }
        internal int OneWallSections { get; private set; }
        internal int NoWallSections { get; private set; }
        internal int LimitSides { get; private set; }
        internal int MismatchSides { get; private set; }
        internal int MatchedOceanReaches { get; private set; }
        internal int SkippedBridges { get; private set; }
        internal long AxisReferenceUnits { get; private set; }
        internal long DisconnectedSweepUnits { get; private set; }

        private static bool WallFound(SideStop stop) => stop == SideStop.Wall || stop == SideStop.Crest;

        internal enum ValleyForm : byte
        {
            None, MainFloor, Shelf, LowerSide, Coastal, AxisReference
        }

        private readonly int[] _formAxis, _bandBySlot;
        private readonly byte[] _form, _formEdges;

        internal long EnvelopeUnits { get; private set; }
        internal long EnvelopeFloorUnits { get; private set; }
        internal long EnvelopeShelfUnits { get; private set; }
        internal long EnvelopeSideUnits { get; private set; }
        internal long EnvelopeCoastalUnits { get; private set; }
        internal long MarginUnits { get; private set; }
        internal int ClaimedAxisCells { get; private set; }
        internal int UnclaimedAxisCells { get; private set; }
        internal int BandCount { get; private set; }
        internal int BandComponents { get; private set; }
        internal int DeferredSmall { get; private set; }
        internal int DeferredLarge { get; private set; }

        internal ValleyForm FormAt(int index) => _formAxis[index] != 0
            ? (ValleyForm)_form[index] : ValleyForm.None;
        internal int FormAxisSlot(int index) => _formAxis[index] - 1;
        internal int FormBand(int index) => _formAxis[index] == 0 ? 0
            : _bandBySlot[_formAxis[index] - 1];
        internal bool IsBandMargin(int index) => (_formEdges[index] & BAND_MARGIN) != 0;

        private bool SameFormBand(int a, int b)
            => FormBand(a) == FormBand(b);

        private bool FormFloor(int i)
        {
            var kind = FormAt(i);
            return kind != ValleyForm.None && kind != ValleyForm.LowerSide && !IsBandMargin(i);
        }

        internal enum Surface : byte
        {
            None, ValleyLowland, CoastalLowland, Plain, ElevatedBench
        }

        internal enum Anchor : byte
        {
            Junction, ExistingOcean, ExistingLake, ExistingEdge
        }

        internal enum Hold : byte
        {
            None, Shoreline, Terminal, Natural
        }

        internal readonly struct Settings : IEquatable<Settings>
        {
            internal readonly double GradePercent, ReviewLimit, ChangeLimit, TransitionPercent;
            internal readonly int WidthCells, SpanCells;
            internal double Grade => GradePercent / 100d;
            internal double TransitionGrade => TransitionPercent / 100d;

            internal Settings(double gradePercent, double reviewLimit, double changeLimit,
                double transitionPercent, int widthCells, int spanCells)
            {
                GradePercent = gradePercent;
                ReviewLimit = reviewLimit;
                ChangeLimit = changeLimit;
                TransitionPercent = transitionPercent;
                WidthCells = widthCells;
                SpanCells = spanCells;
            }

            public bool Equals(Settings other)
                => GradePercent.Equals(other.GradePercent) && ReviewLimit.Equals(other.ReviewLimit)
                    && ChangeLimit.Equals(other.ChangeLimit) && TransitionPercent.Equals(other.TransitionPercent)
                    && WidthCells == other.WidthCells && SpanCells == other.SpanCells;
            public override bool Equals(object obj) => obj is Settings other && Equals(other);
            public override int GetHashCode()
                => HashCode.Combine(GradePercent, ReviewLimit, ChangeLimit, TransitionPercent, WidthCells, SpanCells);
        }

        internal readonly struct Sample
        {
            internal readonly int CanonicalIndex, SegmentID, Offset;
            internal readonly double Distance, Existing, Target;

            internal Sample(int canonicalIndex, int segmentID, int offset,
                double distance, double existing, double target)
            {
                CanonicalIndex = canonicalIndex;
                SegmentID = segmentID;
                Offset = offset;
                Distance = distance;
                Existing = existing;
                Target = target;
            }
        }

        internal readonly struct Profile
        {
            internal readonly Anchor EndAnchor;
            internal readonly double EndHeight, EndExisting, MinHeight, MaxHeight, MaxChange;

            internal Profile(Anchor anchor, double endHeight, double endExisting,
                double min, double max, double change)
            {
                EndAnchor = anchor;
                EndHeight = endHeight;
                EndExisting = endExisting;
                MinHeight = min;
                MaxHeight = max;
                MaxChange = change;
            }
        }

        internal readonly struct Cell
        {
            internal readonly Surface Kind;
            internal readonly Hold Held;
            internal readonly float Existing, BeforeGrade, AfterGrade;
            internal readonly double Target;
            internal readonly int AxisSlot;
            internal readonly bool Review;

            internal Cell(Surface kind, Hold held, float existing, double target,
                int axisSlot, float beforeGrade, float afterGrade, bool review)
            {
                Kind = kind;
                Held = held;
                Existing = existing;
                Target = target;
                AxisSlot = axisSlot;
                BeforeGrade = beforeGrade;
                AfterGrade = afterGrade;
                Review = review;
            }
        }

        private readonly struct Request
        {
            internal readonly int Block, Index, Slot;

            internal Request(int block, int index, int slot)
            {
                Block = block;
                Index = index;
                Slot = slot;
            }
        }

        internal TerrainMorphology Morphology { get; }
        internal CoastalMorphology Coast { get; }
        internal ValleyNetwork Network { get; }
        internal Settings Applied { get; }
        internal double Seconds { get; private set; }
        internal long CandidateUnits { get; private set; }
        internal long ReviewUnits { get; private set; }
        internal int ReviewAxisSamples { get; private set; }
        internal double CutVolumeProxy { get; private set; }
        internal double FillVolumeProxy { get; private set; }
        internal double MinTarget { get; private set; }
        internal double MaxTarget { get; private set; }

        internal enum TerraceRole : byte { None, Natural, Floor, Transition, Rejected }
        internal enum Rejection : byte { None, HeightInterval, UsableGain, TooSmall, WorkspaceLimit }

        internal readonly struct Terrace
        {
            internal readonly int ID, BandAnchorSlot, MinX, MinZ, MaxX, MaxZ;
            internal readonly double Height, Cut, Fill;
            internal readonly long FloorUnits, TransitionUnits, GainUnits;

            internal Terrace(int id, int bandAnchorSlot, int minX, int minZ, int maxX, int maxZ,
                double height, double cut, double fill, long floorUnits, long transitionUnits, long gainUnits)
            {
                ID = id;
                BandAnchorSlot = bandAnchorSlot;
                MinX = minX;
                MinZ = minZ;
                MaxX = maxX;
                MaxZ = maxZ;
                Height = height;
                Cut = cut;
                Fill = fill;
                FloorUnits = floorUnits;
                TransitionUnits = transitionUnits;
                GainUnits = gainUnits;
            }
        }

        private readonly int[] _terraceID;
        private readonly byte[] _terraceRole, _rejection, _usable;
        private readonly List<Terrace> _terraces = new();

        internal int TerraceCount => _terraces.Count;
        internal int AttemptedBands { get; private set; }
        internal int RejectedBands { get; private set; }
        internal long NaturalUnits { get; private set; }
        internal long FloorUnits { get; private set; }
        internal long TransitionUnits { get; private set; }
        internal long UsableBeforeUnits { get; private set; }
        internal long UsableAfterUnits { get; private set; }
        internal int UsableBeforeComponents { get; private set; }
        internal int UsableAfterComponents { get; private set; }
        internal long LargestBeforeUnits { get; private set; }
        internal long LargestAfterUnits { get; private set; }

        internal TerraceRole RoleAt(int index) => (TerraceRole)_terraceRole[index];
        internal Rejection RejectionAt(int index) => (Rejection)_rejection[index];
        internal bool UsableAt(int index) => _usable[index] != 0;
        internal int TerraceIDAt(int index) => _terraceID[index];
        internal Terrace GetTerrace(int id) => _terraces[id - 1];

        private readonly int[] _canonical, _segment, _axis, _profilePreview;
        private readonly float[] _existing;
        private readonly double[] _distance, _profileTarget, _target;
        private readonly byte[] _surface;
        private readonly byte[] _hold;
        private readonly float[] _beforeGrade, _afterGrade, _newExcess;

        internal long HeldUnits { get; private set; }
        internal long ModifiedUnits { get; private set; }
        internal long GradeCompareUnits { get; private set; }
        internal long GentleBeforeUnits { get; private set; }
        internal long GentleAfterUnits { get; private set; }
        internal long NewExcessUnits { get; private set; }
        internal long BelowSeaBeforeUnits { get; private set; }
        internal long BelowSeaAfterUnits { get; private set; }
        internal int AxisEdges { get; private set; }
        internal int UphillBefore { get; private set; }
        internal int UphillAfter { get; private set; }
        internal int OverGradeBefore { get; private set; }
        internal int OverGradeAfter { get; private set; }
        internal int AxisBelowSeaBefore { get; private set; }
        internal int AxisBelowSeaAfter { get; private set; }
        internal double MinSurface { get; private set; } = double.NaN;
        internal double MinAxis { get; private set; } = double.NaN;
        internal double MaxAbsChange { get; private set; }
        private readonly Profile[] _profiles;
        private readonly long[] _areaBySurface = new long[5];

        internal long ResultBytes => 128L * _canonical.Length + 52L * _axis.Length
            + 48L * _profiles.Length + 4L * _profilePreview.Length
            + 96L * _terraces.Capacity + 40L;

        private TerrainElevationTargets(TerrainMorphology morphology, CoastalMorphology coast,
            ValleyNetwork network, Settings settings)
        {
            Morphology = morphology;
            Coast = coast;
            Network = network;
            Applied = settings;
            var count = network.SelectedSamples;
            _canonical = new int[count];
            _segment = new int[count];
            _existing = new float[count];
            _distance = new double[count];
            _profileTarget = new double[count];
            _profiles = new Profile[network.SegmentCount];
            var n = checked(morphology.Width * morphology.Depth);
            _axis = new int[n];
            _target = new double[n];
            _surface = new byte[n];
            _hold = new byte[n];
            _beforeGrade = new float[n];
            _afterGrade = new float[n];
            _newExcess = new float[n];
            _terraceID = new int[n];
            _terraceRole = new byte[n];
            _rejection = new byte[n];
            _usable = new byte[n];
            _formAxis = new int[n];
            _bandBySlot = new int[count];
            _sections = new CrossSection[count];
            _drainAxis = new int[n];
            _rawStation = new int[n];
            _relativeHeight = new float[n];
            _rawFlags = new byte[n];
            Array.Fill(_relativeHeight, float.NaN);
            _stationForSlot = new int[count];
            _stationX = new double[count];
            _stationZ = new double[count];
            _leftBank = new double[count];
            _rightBank = new double[count];
            _form = new byte[n];
            _formEdges = new byte[n];
            Array.Fill(_beforeGrade, float.NaN);
            Array.Fill(_afterGrade, float.NaN);
            Array.Fill(_newExcess, float.NaN);
            var g = morphology.Input.Grid;
            _profilePreview = new int[checked(g.PreviewWidth * g.PreviewDepth)];
            Array.Fill(_target, double.NaN);
            Array.Fill(_profileTarget, double.NaN);
        }

        internal long AreaUnits(Surface kind) => _areaBySurface[(int)kind];

        internal Cell GetCell(int index)
        {
            var b = Morphology.GetCell(index);
            var target = _target[index];
            return new Cell((Surface)_surface[index], (Hold)_hold[index], b.MeanHeight,
                target, _axis[index] - 1, _beforeGrade[index], _afterGrade[index],
                double.IsFinite(target) && Math.Abs(target - b.MeanHeight) > Applied.ReviewLimit);
        }

        internal Sample GetSample(int slot)
        {
            if ((uint)slot >= (uint)_canonical.Length) throw new ArgumentOutOfRangeException(nameof(slot));
            var id = _segment[slot];
            return new Sample(_canonical[slot], id, slot - Network.GetSegment(id).First,
                _distance[slot], _existing[slot], _profileTarget[slot]);
        }

        internal Profile GetProfile(int id)
        {
            if (id < 1 || id > _profiles.Length) throw new ArgumentOutOfRangeException(nameof(id));
            return _profiles[id - 1];
        }

        internal static long EstimatedWorkingBytes(TerrainMorphology morphology, ValleyNetwork network)
        {
            var g = morphology.Input.Grid;
            return checked(240L * morphology.Width * morphology.Depth
                + 208L * network.SelectedSamples + 128L * network.SegmentCount
                + 72L * g.PreviewWidth * g.PreviewDepth + 5L * g.SampleCount + 128L * 1024L * 1024L);
        }

        internal static string AdmissionError(TerrainMorphology morphology,
            CoastalMorphology coast, ValleyNetwork network)
        {
            if (morphology == null || coast == null || network == null
                || !ReferenceEquals(coast.Base, morphology)
                || !ReferenceEquals(network.Input, morphology.Input))
                return "Current valley, base morphology and coastal morphology results are required.";
            var g = morphology.Input.Grid;
            var bytes = checked(EstimatedWorkingBytes(morphology, network)
                + morphology.ResultBytes + coast.ResultBytes + network.ResultBytes
                + 36L * g.PreviewWidth * g.PreviewDepth);
            var physical = (long)SystemInfo.systemMemorySize * 1024L * 1024L;
            return bytes > 4096L * 1024L * 1024L || physical > 0 && bytes > physical / 2
                ? "Elevation target analysis exceeds the working memory limit." : null;
        }

        private static void Progress(string message, double fraction)
        {
            if (EditorUtility.DisplayCancelableProgressBar("Elevation targets", message,
                    Mathf.Clamp01((float)fraction)))
                throw new OperationCanceledException("Elevation target analysis canceled.");
        }

        private int AnalysisCell(int canonical)
        {
            var g = Morphology.Input.Grid;
            var k = TerrainMorphology.CELL_SIZE / g.Spacing;
            var x = Math.Min(Morphology.Width - 1, canonical % g.Width / k);
            var z = Math.Min(Morphology.Depth - 1, canonical / g.Width / k);
            return z * Morphology.Width + x;
        }

        private double EdgeLength(int a, int b)
        {
            var g = Morphology.Input.Grid;
            var dx = (a % g.Width - b % g.Width) * (double)g.Spacing;
            var dz = (a / g.Width - b / g.Width) * (double)g.Spacing;
            return Math.Sqrt(dx * dx + dz * dz);
        }

        private void ReadProfiles()
        {
            var g = Morphology.Input.Grid;
            var block = ResampledHeightfields.BLOCK_SIZE;
            var requests = new Request[_canonical.Length];
            for (var id = 1; id <= Network.SegmentCount; id++)
            {
                var s = Network.GetSegment(id);
                for (var j = 0; j < s.Count; j++)
                {
                    var slot = s.First + j;
                    if ((slot & 65535) == 0) Progress("Index valley samples", 0.04d * slot / Math.Max(1, requests.Length));
                    var index = Network.GetSampleIndex(id, j);
                    _canonical[slot] = index;
                    _segment[slot] = id;
                    var bx = index % g.Width / block;
                    var bz = index / g.Width / block;
                    requests[slot] = new Request(bz * g.BlocksX + bx, index, slot);
                }
            }

            Array.Sort(requests, (a, b) =>
            {
                var c = a.Block.CompareTo(b.Block);
                return c != 0 ? c : a.Index.CompareTo(b.Index);
            });
            float[] heights = null;
            byte[] types = null;
            var p = 0;
            while (p < requests.Length)
            {
                Progress("Read valley elevations", 0.04d + 0.16d * p / requests.Length);
                var id = requests[p].Block;
                var sx = id % g.BlocksX * block;
                var sz = id / g.BlocksX * block;
                var bw = Math.Min(block, g.Width - sx);
                var bd = Math.Min(block, g.Depth - sz);
                var n = checked(bw * bd);
                if (heights == null || heights.Length != n)
                {
                    heights = new float[n];
                    types = new byte[n];
                }
                g.ReadRegion(sx, sz, bw, bd, heights, types);
                do
                {
                    var r = requests[p++];
                    var local = (r.Index / g.Width - sz) * bw + r.Index % g.Width - sx;
                    if (types[local] != CoastlineConditionedFields.LAND || !float.IsFinite(heights[local]))
                        throw new InvalidDataException("Valley sample has no valid terrestrial height.");
                    _existing[r.Slot] = heights[local];
                }
                while (p < requests.Length && requests[p].Block == id);
            }
        }

        private static Surface CandidateSurface(TerrainMorphology.Landform kind) => kind switch
        {
            TerrainMorphology.Landform.ValleyLowland => Surface.ValleyLowland,
            TerrainMorphology.Landform.CoastalLowland => Surface.CoastalLowland,
            TerrainMorphology.Landform.Plain => Surface.Plain,
            TerrainMorphology.Landform.ElevatedBench => Surface.ElevatedBench,
            _ => Surface.None
        };

        private bool Editable(int i) => _surface[i] != 0 && _hold[i] == 0;

        private void MarkCandidates(double[] lower)
        {
            var sea = (double)Coast.Coast.Applied.Sea;
            var n = _target.Length;
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Mark candidate land", 0.24d + 0.05d * i / n);
                var b = Morphology.GetCell(i);
                var c = Coast.GetCell(i);
                var kind = CandidateSurface(c.Kind);
                if (!b.HasConnectedLand || kind == Surface.None) continue;

                _surface[i] = (byte)kind;
                _target[i] = b.MeanHeight;
                if (b.IsMixed || b.HasOcean || c.Frontage)
                    _hold[i] = (byte)Hold.Shoreline;
                // Feasible interval includes zero, including pre-existing below-sea land.
                lower[i] = Math.Max(-Applied.ChangeLimit, Math.Min(0d, sea - b.MeanHeight));
            }

            // All actual terminals (not the downstream-owned confluence samples) retain
            // the already conditioned native elevation, by holding their analysis cell.
            for (var id = 1; id <= Network.SegmentCount; id++)
            {
                if ((id & 1023) == 0) Progress("Hold terminal cells", 0.29d);
                var s = Network.GetSegment(id);
                if (s.DownstreamID != 0) continue;
                var i = AnalysisCell(_canonical[s.First + s.Count - 1]);
                if (_surface[i] != 0) _hold[i] = (byte)Hold.Terminal;
            }

            // Candidate means alone cannot prove the selected native axis samples
            // stay above sea. Intersect the lower bound with each actual axis sample.
            for (var slot = 0; slot < _canonical.Length; slot++)
            {
                if ((slot & 65535) == 0) Progress("Bound axis elevation changes", 0.30d);
                var i = AnalysisCell(_canonical[slot]);
                if (Editable(i))
                    lower[i] = Math.Max(lower[i], Math.Min(0d, sea - _existing[slot]));
            }
        }

        private void BuildBandStations()
        {
            var smooth = new float[_canonical.Length];
            var maximum = Applied.SpanCells * (double)TerrainMorphology.CELL_SIZE;
            var minimum = Math.Min(512d, maximum * 0.5d);
            for (var id = 1; id <= Network.SegmentCount; id++)
            {
                if ((id & 255) == 0) Progress("Register valley bands", 0.345d);
                var s = Network.GetSegment(id);
                var first = s.First;
                var end = first + s.Count - 1;
                _distance[first] = 0d;
                for (var p = first + 1; p <= end; p++)
                {
                    if ((p & 65535) == 0) Progress("Measure valley reaches", 0.345d);
                    _distance[p] = _distance[p - 1] + EdgeLength(_canonical[p - 1], _canonical[p]);
                }

                var lo = first;
                var hi = first;
                double sum = 0d;
                for (var p = first; p <= end; p++)
                {
                    if ((p & 65535) == 0) Progress("Read local valley relief", 0.345d);
                    while (hi <= end && _distance[hi] <= _distance[p] + AXIS_SMOOTH_RADIUS)
                        sum += _existing[hi++];
                    while (lo < hi && _distance[lo] < _distance[p] - AXIS_SMOOTH_RADIUS)
                        sum -= _existing[lo++];
                    smooth[p] = (float)(sum / (hi - lo));
                }

                var anchor = end;
                for (var p = end; p >= first; p--)
                {
                    if ((p & 65535) == 0) Progress("Partition along valley", 0.345d);
                    var length = _distance[anchor] - _distance[p];
                    if (length >= maximum
                        || length >= minimum && Math.Abs((double)smooth[p] - smooth[anchor]) >= BAND_RELIEF)
                        anchor = p;
                    _bandBySlot[p] = anchor + 1;
                }
            }
        }

        private void AxisPosition(int slot, out double x, out double z)
        {
            var g = Morphology.Input.Grid;
            var index = _canonical[slot];
            x = g.MinX + index % g.Width * (double)g.Spacing;
            z = g.MinZ + index / g.Width * (double)g.Spacing;
        }

        private bool SectionNormal(ValleyNetwork.Segment s, int slot, int lo, int hi,
            out double nx, out double nz)
        {
            AxisPosition(lo, out var ax, out var az);
            AxisPosition(hi, out var bx, out var bz);
            var dx = bx - ax;
            var dz = bz - az;
            if (dx == 0d && dz == 0d)
            {
                var next = slot + 1 < s.First + s.Count ? slot + 1
                    : s.DownstreamID > 0 ? Network.GetSegment(s.DownstreamID).First : -1;
                var previous = slot > s.First ? slot - 1 : -1;
                AxisPosition(slot, out ax, out az);
                if (next >= 0)
                {
                    AxisPosition(next, out bx, out bz);
                    dx = bx - ax;
                    dz = bz - az;
                }
                else if (previous >= 0)
                {
                    AxisPosition(previous, out bx, out bz);
                    dx = ax - bx;
                    dz = az - bz;
                }
            }
            var length = Math.Sqrt(dx * dx + dz * dz);
            if (length <= 0d)
            {
                nx = nz = 0d;
                return false;
            }
            // Left when looking downstream, in world X/Z coordinates.
            nx = -dz / length;
            nz = dx / length;
            return true;
        }

        private byte MouthKind(ValleyNetwork.Segment s)
        {
            if (s.DownstreamID != 0 || s.TerminalDirection != DrainageFields.OCEAN_OUTLET)
                return 0;
            var terminal = _canonical[s.First + s.Count - 1];
            var c = Coast.GetCell(AnalysisCell(terminal));
            if (c.MouthIndex != terminal || c.MouthCrossingIndex < 0 || c.MouthFrontage < 0)
                return 0;
            Coast.Profiles.GetAppliedCrossing(Coast.Coast.Plan, c.MouthCrossingIndex,
                out _, out _, out var kind, out _);
            return kind == 1 || kind == 4 ? kind : (byte)0;
        }

        private double MouthWindow(ValleyNetwork.Segment s, int slot, byte kind)
        {
            var length = kind == 4 ? 1024d : kind == 1 ? 512d : 0d;
            return length > 0d && _distance[s.First + s.Count - 1] - _distance[slot] <= length
                ? length : 0d;
        }

        private bool CoastalSupport(int i, double distance, byte mouthKind, double mouthWindow)
        {
            if (mouthWindow <= 0d || distance > mouthWindow) return false;
            var b = Morphology.GetCell(i);
            var c = Coast.GetCell(i);
            return c.Kind == TerrainMorphology.Landform.CoastalLowland && c.CoastKind == mouthKind
                && b.MeanHeight <= Coast.Coast.Applied.Sea + (mouthKind == 4 ? 24d : 12d);
        }

        private bool OpenLowEvidence(int i)
        {
            for (var scale = 1; scale <= 2; scale++)
            {
                var v = Morphology.GetScale(i, scale);
                if (v.Valid && v.RelativeHeight <= -0.5d * Morphology.Applied.MinimumRelief * (1 << scale)
                    && v.Position <= -0.5d * Morphology.Applied.PositionStrength)
                    return true;
            }
            return false;
        }

        private int FormNeighbour(int i, int direction)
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

        private RayResult TraceSide(double x, double z, double dx, double dz,
            byte mouthKind, double mouthWindow, RayCell[] ray)
        {
            var i = Morphology.CellAt(x, z);
            if (i < 0) return default;
            var center = Morphology.GetCell(i);
            if (!center.HasConnectedLand || !float.IsFinite(center.MeanHeight)) return default;
            var g = Morphology.Input.Grid;
            var w = Morphology.Width;
            var cx = i % w;
            var cz = i / w;
            var size = (double)TerrainMorphology.CELL_SIZE;
            var sx = Math.Sign(dx);
            var sz = Math.Sign(dz);
            var tx = sx == 0 ? double.PositiveInfinity
                : Math.Max(0d, (g.MinX + (cx + (sx > 0 ? 1 : 0)) * size - x) / dx);
            var tz = sz == 0 ? double.PositiveInfinity
                : Math.Max(0d, (g.MinZ + (cz + (sz > 0 ? 1 : 0)) * size - z) / dz);
            var stepX = sx == 0 ? double.PositiveInfinity : size / Math.Abs(dx);
            var stepZ = sz == 0 ? double.PositiveInfinity : size / Math.Abs(dz);

            var t = 0d;
            var count = 0;
            var confirmed = 0;
            var floor = (double)center.MeanHeight;
            var relief = Math.Max(12d, Morphology.Applied.MinimumRelief);
            var drop = Math.Max(16d, 2d * Morphology.Applied.MinimumRelief);
            var stop = SideStop.Limit;

            while (count < ray.Length)
            {
                var b = Morphology.GetCell(i);
                var h = (double)b.MeanHeight;
                var end = Math.Min(SECTION_LIMIT, Math.Min(tx, tz));
                if (t <= 64d) floor = Math.Min(floor, h);
                ray[count++] = new RayCell(i, t, end, h);
                var k = count - 1;
                if (k > 0)
                {
                    var hard = b.Kind == TerrainMorphology.Landform.RidgeOrSummit
                        || b.Kind == TerrainMorphology.Landform.SteepSlope;
                    if (hard)
                    {
                        if (h - floor >= relief)
                        {
                            stop = SideStop.Crest;
                            confirmed = k; // exclude the confirming ridge/steep cell
                        }
                        else stop = SideStop.Barrier;
                        break;
                    }
                    if (t > 32d && h < center.MeanHeight - drop)
                    {
                        stop = SideStop.AxisMismatch;
                        break;
                    }

                    // Closest earlier positive-length observation at least WALL_RUN away.
                    if (end > t)
                    {
                        var q = k - 1;
                        while (q >= 0 && (ray[q].Exit <= ray[q].Entry
                            || ray[k].Distance - ray[q].Distance < WALL_RUN)) q--;
                        if (q >= 0)
                        {
                            var distance = ray[k].Distance - ray[q].Distance;
                            var rise = h - ray[q].Height;
                            if (rise >= relief && rise >= WALL_GRADE * distance && h - floor >= relief)
                            {
                                var rising = 0;
                                var sustained = true;
                                var last = ray[q].Height;
                                for (var p = q + 1; p <= k; p++)
                                {
                                    if (ray[p].Exit <= ray[p].Entry) continue;
                                    var delta = ray[p].Height - last;
                                    if (delta < -2d) sustained = false;
                                    if (delta > 0.5d) rising++;
                                    last = ray[p].Height;
                                }
                                if (sustained && rising >= 2)
                                {
                                    stop = SideStop.Wall;
                                    // Include the onset and first shoulder, not the high confirming wall.
                                    confirmed = Math.Min(k, q + 2);
                                    break;
                                }
                            }
                        }
                    }
                }

                if (end >= SECTION_LIMIT) break;
                var crossX = tx <= tz;
                var direction = crossX ? (sx > 0 ? 0 : 2) : (sz > 0 ? 1 : 3);
                var j = FormNeighbour(i, direction);
                if (j < 0)
                {
                    stop = SideStop.Edge;
                    break;
                }
                var next = Morphology.GetCell(j);
                if (next.LandUnits == 0)
                {
                    stop = SideStop.Water;
                    break;
                }
                if (!next.HasConnectedLand || !float.IsFinite(next.MeanHeight)
                    || !Morphology.CanConnect(i, j, direction))
                {
                    stop = SideStop.Disconnected;
                    break;
                }
                t = end;
                i = j;
                if (crossX) tx += stepX;
                else tz += stepZ;
            }

            // If no enclosing rise was observed, do not silently treat the search bound
            // or a broad preclassified coastal plain as a wall. A limited continuous
            // evidence-supported lowland prefix is an OPEN boundary.
            var accepted = confirmed;
            if (accepted == 0 && count > 0)
            {
                accepted = 1;
                var limit = Math.Max(4d, Morphology.Applied.MinimumRelief);
                var gentle = Math.Tan(Morphology.Applied.GentleDegrees * Math.PI / 180d);
                for (var p = 1; p < count; p++)
                {
                    var b = Morphology.GetCell(ray[p].Index);
                    if (b.Kind == TerrainMorphology.Landform.RidgeOrSummit
                        || b.Kind == TerrainMorphology.Landform.SteepSlope
                        || ray[p].Height < center.MeanHeight - drop) break;
                    var length = ray[p].Distance - ray[p - 1].Distance;
                    if (length <= 0d) break;
                    var coast = CoastalSupport(ray[p].Index, ray[p].Exit, mouthKind, mouthWindow);
                    var low = Coast.GetCell(ray[p].Index).Kind != TerrainMorphology.Landform.CoastalLowland
                        && OpenLowEvidence(ray[p].Index);
                    if ((!coast && !low) || ray[p].Height > floor + limit
                        || Math.Abs(ray[p].Height - ray[p - 1].Height) > gentle * length) break;
                    accepted = p + 1;
                }
            }
            return new RayResult(count, accepted, count > 0 ? ray[count - 1].Exit : 0d,
                accepted > 0 ? ray[accepted - 1].Exit : 0d, floor, stop);
        }

        private ValleyForm ProfileForm(RayCell[] ray, RayResult result, int p,
            byte mouthKind, double mouthWindow)
        {
            var c = ray[p];
            if (CoastalSupport(c.Index, c.Exit, mouthKind, mouthWindow)) return ValleyForm.Coastal;
            var lo = p;
            var hi = p;
            while (lo > 0 && c.Distance - ray[lo].Distance < 32d) lo--;
            while (hi + 1 < result.AcceptedCount && ray[hi].Distance - c.Distance < 32d) hi++;
            var span = ray[hi].Distance - ray[lo].Distance;
            var min = c.Height;
            var max = c.Height;
            for (var k = lo; k <= hi; k++)
            {
                min = Math.Min(min, ray[k].Height);
                max = Math.Max(max, ray[k].Height);
            }
            var gentle = Math.Tan(Morphology.Applied.GentleDegrees * Math.PI / 180d);
            var grade = span > 0d ? (max - min) / span : double.PositiveInfinity;
            if (c.Height <= result.Floor + Math.Max(4d, Morphology.Applied.MinimumRelief)
                && grade <= gentle) return ValleyForm.MainFloor;
            if (c.Height > result.Floor + Math.Max(4d, Morphology.Applied.MinimumRelief)
                && span >= 48d && max - min <= 4d && grade <= gentle) return ValleyForm.Shelf;
            return ValleyForm.LowerSide;
        }

        private void BuildDrainageAssociation()
        {
            var g = Morphology.Input.Grid;
            var nativeCount = checked((int)g.SampleCount);
            var direction = new byte[nativeCount];
            var reference = new int[nativeCount];
            Array.Fill(reference, -1);
            var block = ResampledHeightfields.BLOCK_SIZE;
            var drainage = Morphology.Input.After;
            for (var bz = 0; bz < g.BlocksZ; bz++)
            for (var bx = 0; bx < g.BlocksX; bx++)
            {
                Progress("Read ordinary drainage receivers",
                    0.35d + 0.02d * (bz * (double)g.BlocksX + bx) / (g.BlocksX * (double)g.BlocksZ));
                var sx = bx * block;
                var sz = bz * block;
                var bw = Math.Min(block, g.Width - sx);
                var bd = Math.Min(block, g.Depth - sz);
                var plane = drainage.ReadDirectionBlock(bx, bz);
                for (var z = 0; z < bd; z++)
                    Array.Copy(plane, z * bw, direction, (sz + z) * g.Width + sx, bw);
            }

            for (var slot = 0; slot < _canonical.Length; slot++)
                reference[_canonical[slot]] = slot + 1;

            var work = 0;
            for (var i = 0; i < nativeCount; i++)
            {
                if ((i & 65535) == 0) Progress("Resolve drainage association", 0.37d + 0.035d * i / nativeCount);
                if (reference[i] != -1) continue;
                var j = i;
                while (reference[j] == -1)
                {
                    if ((work++ & 65535) == 0)
                        Progress("Resolve drainage association", 0.37d + 0.035d * i / nativeCount);
                    var d = direction[j];
                    if (d >= 8)
                    {
                        reference[j] = 0;
                        break;
                    }
                    reference[j] = -2;
                    j = DrainageFields.Receiver(j, d, g.Width);
                    if ((uint)j >= (uint)nativeCount)
                        throw new InvalidDataException("Drainage receiver outside accepted grid.");
                }
                var resolved = reference[j];
                if (resolved < 0)
                    throw new InvalidDataException("Cycle in accepted drainage graph.");
                j = i;
                while (reference[j] == -2)
                {
                    if ((work++ & 65535) == 0)
                        Progress("Resolve drainage association", 0.37d + 0.035d * i / nativeCount);
                    reference[j] = resolved;
                    j = DrainageFields.Receiver(j, direction[j], g.Width);
                }
            }

            var best = new double[_axis.Length];
            Array.Fill(best, double.PositiveInfinity);
            for (var i = 0; i < nativeCount; i++)
            {
                if ((i & 65535) == 0) Progress("Associate terrestrial centroids", 0.405d + 0.035d * i / nativeCount);
                if (direction[i] > DrainageFields.EDGE_OUTLET) continue;
                var cell = AnalysisCell(i);
                var b = Morphology.GetCell(cell);
                if (!b.HasConnectedLand) continue;
                var dx = g.MinX + i % g.Width * (double)g.Spacing - b.LandX;
                var dz = g.MinZ + i / g.Width * (double)g.Spacing - b.LandZ;
                var distance = dx * dx + dz * dz;
                if (distance >= best[cell]) continue;
                best[cell] = distance;
                _drainAxis[cell] = reference[i];
            }
            for (var i = 0; i < _axis.Length; i++)
            {
                if ((i & 65535) == 0) Progress("Measure signed drainage-relative elevation", 0.44d);
                var b = Morphology.GetCell(i);
                if (b.LandUnits == 0) continue;
                var slot = DrainageAxisSlot(i);
                if (slot < 0 || !b.HasConnectedLand || !float.IsFinite(b.MeanHeight))
                {
                    UnassociatedUnits += b.LandUnits;
                    continue;
                }
                var relative = b.MeanHeight - _existing[slot];
                _relativeHeight[i] = relative;
                AssociatedUnits += b.LandUnits;
                if (relative < 0f) NegativeRelativeUnits += b.LandUnits;
            }
        }

        private void StationPosition(int slot, out double x, out double z)
        {
            x = _stationX[slot];
            z = _stationZ[slot];
        }

        private void SmoothedStation(ValleyNetwork.Segment s, int slot, out double x, out double z)
        {
            AxisPosition(slot, out x, out z);
            var end = s.First + s.Count - 1;
            if (slot == s.First || slot == end) return;
            var lo = slot;
            var hi = slot;
            while (lo > s.First && _distance[slot] - _distance[lo - 1] <= SPINE_RADIUS) lo--;
            while (hi < end && _distance[hi + 1] - _distance[slot] <= SPINE_RADIUS) hi++;
            double sx = 0d, sz = 0d;
            for (var p = lo; p <= hi; p++)
            {
                AxisPosition(p, out var a, out var b);
                sx += a;
                sz += b;
            }
            var dx = sx / (hi - lo + 1) - x;
            var dz = sz / (hi - lo + 1) - z;
            var length = Math.Sqrt(dx * dx + dz * dz);
            if (length <= 0d) return;
            var factor = Math.Min(1d, SPINE_SHIFT / length);
            var px = x + dx * factor;
            var pz = z + dz * factor;
            if (Morphology.CellAt(px, pz) != AnalysisCell(_canonical[slot])) return;
            x = px;
            z = pz;
        }

        private void BuildStations(ValleyNetwork.Segment s, List<int> stations, double progress)
        {
            stations.Clear();
            var end = s.First + s.Count - 1;
            var previous = s.First;
            stations.Add(previous);
            for (var p = previous + 1; p < end; p++)
            {
                if ((p & 65535) == 0) Progress("Register sparse valley stations", progress);
                if (_distance[p] - _distance[previous] < STATION_STEP) continue;
                stations.Add(p);
                previous = p;
            }
            if (end != s.First) stations.Add(end);

            var next = 0;
            for (var p = s.First; p <= end; p++)
            {
                if ((p & 65535) == 0) Progress("Associate native samples to stations", progress);
                while (next + 1 < stations.Count &&
                    _distance[p] - _distance[stations[next]] >
                    _distance[stations[next + 1]] - _distance[p]) next++;
                _stationForSlot[p] = stations[next] + 1;
            }
        }

        private void StampRaw(int station, RayCell[] ray, RayResult result)
        {
            for (var p = 0; p < result.ObservedCount; p++)
            {
                var i = ray[p].Index;
                _rawFlags[i] |= RAW_TRACE;
                if (_rawStation[i] == 0 || station + 1 < _rawStation[i])
                    _rawStation[i] = station + 1;
            }
            if (result.AcceptedCount > 0)
            {
                var i = ray[result.AcceptedCount - 1].Index;
                _rawFlags[i] |= WallFound(result.Stop) ? RAW_WALL : RAW_OPEN;
                // An endpoint takes precedence for sample selection.
                _rawStation[i] = station + 1;
            }
        }

        private void ObserveReach(ValleyNetwork.Segment s, List<int> stations, byte kind, RayCell[] ray)
        {
            BuildStations(s, stations, 0.45d);
            var lo = s.First;
            var hi = s.First;
            var end = s.First + s.Count - 1;
            foreach (var slot in stations)
            {
                if ((SectionCount + InvalidSections & 63) == 0)
                    Progress("Observe sparse transverse profiles", 0.45d + 0.04d * slot / Math.Max(1, _canonical.Length));
                while (lo < slot && _distance[slot] - _distance[lo] > BEARING_RADIUS) lo++;
                while (hi < end && _distance[hi + 1] - _distance[slot] <= BEARING_RADIUS) hi++;
                var b = Morphology.GetCell(AnalysisCell(_canonical[slot]));
                if (!b.HasConnectedLand || !float.IsFinite(b.MeanHeight)
                    || !SectionNormal(s, slot, lo, hi, out var nx, out var nz))
                {
                    InvalidSections++;
                    continue;
                }

                SmoothedStation(s, slot, out var x, out var z);
                _stationX[slot] = x;
                _stationZ[slot] = z;
                var window = MouthWindow(s, slot, kind);
                var left = TraceSide(x, z, nx, nz, kind, window, ray);
                StampRaw(slot, ray, left);
                var right = TraceSide(x, z, -nx, -nz, kind, window, ray);
                StampRaw(slot, ray, right);
                _sections[slot] = new CrossSection(nx, nz, left.Width, right.Width,
                    left.Observed, right.Observed, left.Stop, right.Stop);
                SectionCount++;
                var walls = (WallFound(left.Stop) ? 1 : 0) + (WallFound(right.Stop) ? 1 : 0);
                if (walls == 2) TwoWallSections++;
                else if (walls == 1) OneWallSections++;
                else NoWallSections++;
                if (left.Stop == SideStop.Limit) LimitSides++;
                if (right.Stop == SideStop.Limit) LimitSides++;
                if (left.Stop == SideStop.AxisMismatch) MismatchSides++;
                if (right.Stop == SideStop.AxisMismatch) MismatchSides++;
            }
        }

        private bool AssociatedWith(int i, int slot)
        {
            var other = DrainageAxisSlot(i);
            if (other < 0) return false;
            var a = Network.GetSegment(_segment[slot]);
            var b = Network.GetSegment(_segment[other]);
            if (a.ID == b.ID) return true;
            if (a.DownstreamID == b.ID)
                return _distance[a.First + a.Count - 1] - _distance[slot] <= JOIN_DISTANCE
                    && _distance[other] <= JOIN_DISTANCE;
            if (b.DownstreamID == a.ID)
                return _distance[b.First + b.Count - 1] - _distance[other] <= JOIN_DISTANCE
                    && _distance[slot] <= JOIN_DISTANCE;
            return false;
        }

        private double BankMedian(List<int> stations, int at, bool left, List<double> values)
        {
            values.Clear();
            var centre = _distance[stations[at]];
            for (var p = at; p >= 0 && centre - _distance[stations[p]] <= BANK_WINDOW; p--)
                Add(stations[p]);
            for (var p = at + 1; p < stations.Count && _distance[stations[p]] - centre <= BANK_WINDOW; p++)
                Add(stations[p]);
            if (values.Count == 0) return 0d;
            values.Sort();
            return values[(values.Count - 1) / 2]; // deterministic lower weighted median

            void Add(int slot)
            {
                var s = _sections[slot];
                if (!s.Valid) return;
                var width = left ? s.LeftWidth : s.RightWidth;
                var stop = left ? s.LeftStop : s.RightStop;
                if (width <= 0d) return;
                var weight = WallFound(stop) ? 3 : 1;
                for (var k = 0; k < weight; k++) values.Add(width);
            }
        }

        private int SafePrefix(int slot, RayCell[] ray, RayResult result, double requested,
            byte kind, double window)
        {
            if (requested <= 0d || result.ObservedCount == 0) return 0;
            var confirmed = WallFound(result.Stop);
            var cap = confirmed ? result.AcceptedCount : result.ObservedCount;
            if (!confirmed && (result.Stop == SideStop.Barrier || result.Stop == SideStop.AxisMismatch))
                cap--;
            var gentle = Math.Tan(Morphology.Applied.GentleDegrees * Math.PI / 180d);
            var maxRelative = Math.Max(24d, 3d * Morphology.Applied.MinimumRelief);
            var minRelative = -Math.Max(16d, 2d * Morphology.Applied.MinimumRelief);
            var count = 0;
            for (var p = 0; p < cap; p++)
            {
                var c = ray[p];
                if (c.Entry >= requested) break;
                if (p > 0)
                {
                    var b = Morphology.GetCell(c.Index);
                    if (!AssociatedWith(c.Index, slot)
                        || b.Kind == TerrainMorphology.Landform.RidgeOrSummit
                        || b.Kind == TerrainMorphology.Landform.SteepSlope) break;
                    if (!confirmed)
                    {
                        var h = RelativeHeight(c.Index);
                        var coast = CoastalSupport(c.Index, c.Exit, kind, window);
                        if (Coast.GetCell(c.Index).Kind == TerrainMorphology.Landform.CoastalLowland && !coast)
                            break;
                        if (!coast && (!float.IsFinite(h) || h < minRelative || h > maxRelative)) break;
                        var length = c.Distance - ray[p - 1].Distance;
                        if (length <= 0d || Math.Abs(c.Height - ray[p - 1].Height) > gentle * length) break;
                    }
                }
                count = p + 1;
            }
            return count;
        }

        private double SafeWidth(int slot, RayCell[] ray, RayResult result, double requested,
            byte kind, double window)
        {
            var count = SafePrefix(slot, ray, result, requested, kind, window);
            return count == 0 ? 0d : Math.Min(requested, ray[count - 1].Exit);
        }

        private void ReconcileReach(ValleyNetwork.Segment s, List<int> stations,
            List<double> values, byte kind, RayCell[] ray)
        {
            for (var p = 0; p < stations.Count; p++)
            {
                var slot = stations[p];
                if ((p & 63) == 0) Progress("Reconcile independent valley banks",
                    0.49d + 0.04d * slot / Math.Max(1, _canonical.Length));
                var section = _sections[slot];
                if (!section.Valid) continue;
                var x = _stationX[slot];
                var z = _stationZ[slot];
                var window = MouthWindow(s, slot, kind);
                var l = BankMedian(stations, p, true, values);
                var r = BankMedian(stations, p, false, values);
                var left = TraceSide(x, z, section.NormalX, section.NormalZ, kind, window, ray);
                _leftBank[slot] = SafeWidth(slot, ray, left, l, kind, window);
                var right = TraceSide(x, z, -section.NormalX, -section.NormalZ, kind, window, ray);
                _rightBank[slot] = SafeWidth(slot, ray, right, r, kind, window);
                if (_leftBank[slot] + _rightBank[slot] > 0d) ReconstructedStations++;
                if (_leftBank[slot] + 0.01d < l || _rightBank[slot] + 0.01d < r)
                    ClippedStations++;
            }
        }

        private readonly struct BankFrame
        {
            internal readonly double X, Z, NX, NZ, Left, Right;
            internal BankFrame(double x, double z, double nx, double nz, double left, double right)
            { X = x; Z = z; NX = nx; NZ = nz; Left = left; Right = right; }
        }

        private static double Length(double x, double z) => Math.Sqrt(x * x + z * z);
        private static double Mix(double a, double b, double t) => a + (b - a) * t;

        private BankFrame StationFrame(int slot)
        {
            var s = _sections[slot];
            return new BankFrame(_stationX[slot], _stationZ[slot], s.NormalX, s.NormalZ,
                _leftBank[slot], _rightBank[slot]);
        }

        private BankFrame FrameAt(int slot, int a, int b)
        {
            var u = StationFrame(a);
            var v = StationFrame(b);
            var t = (_distance[slot] - _distance[a]) / (_distance[b] - _distance[a]);
            AxisPosition(slot, out var x, out var z);
            AxisPosition(a, out var ax, out var az);
            AxisPosition(b, out var bx, out var bz);
            var px = x + Mix(u.X - ax, v.X - bx, t);
            var pz = z + Mix(u.Z - az, v.Z - bz, t);
            if (Morphology.CellAt(px, pz) == AnalysisCell(_canonical[slot]))
            {
                x = px; z = pz;
            }
            var nx = Mix(u.NX, v.NX, t);
            var nz = Mix(u.NZ, v.NZ, t);
            var length = Length(nx, nz);
            return new BankFrame(x, z, nx / length, nz / length,
                Mix(u.Left, v.Left, t), Mix(u.Right, v.Right, t));
        }

        private void StampBank(int slot, double x, double z, double nx, double nz,
            double requested, byte kind, double window, RayCell[] ray, double[] score)
        {
            if (requested <= 0d) return;
            var observed = TraceSide(x, z, nx, nz, kind, window, ray);
            var count = SafePrefix(slot, ray, observed, requested, kind, window);
            if (count < 2) return;
            var width = Math.Min(requested, ray[count - 1].Exit);
            var clipped = new RayResult(observed.ObservedCount, count, observed.Observed,
                width, observed.Floor, observed.Stop);
            for (var p = 0; p < count; p++)
            {
                var i = ray[p].Index;
                var b = Morphology.GetCell(i);
                var dx = b.LandX - x;
                var dz = b.LandZ - z;
                var distance = dx * dx + dz * dz;
                if (distance < score[i] || distance == score[i] &&
                    (_formAxis[i] == 0 || slot + 1 < _formAxis[i]))
                {
                    score[i] = distance;
                    _formAxis[i] = slot + 1;
                    _form[i] = (byte)ProfileForm(ray, clipped, p, kind, window);
                }
                if (p == count - 1 && WallFound(observed.Stop)
                    && count == observed.AcceptedCount && width + 0.01d >= observed.Width)
                    _formEdges[i] |= MEASURED_WALL;
            }
        }

        private void StampFrame(int slot, BankFrame f, ValleyNetwork.Segment s, byte kind,
            RayCell[] ray, double[] score)
        {
            var window = _segment[slot] == s.ID ? MouthWindow(s, slot, kind) : 0d;
            StampBank(slot, f.X, f.Z, f.NX, f.NZ, f.Left, kind, window, ray, score);
            StampBank(slot, f.X, f.Z, -f.NX, -f.NZ, f.Right, kind, window, ray, score);
        }

        private bool SweepEdge(int a, int b, BankFrame u, BankFrame v, ValleyNetwork.Segment s,
            byte kind, RayCell[] ray, double[] score)
        {
            if (u.NX * v.NX + u.NZ * v.NZ < 0.25d) return false;
            var left = Length(v.X + v.NX * v.Left - u.X - u.NX * u.Left,
                v.Z + v.NZ * v.Left - u.Z - u.NZ * u.Left);
            var right = Length(v.X - v.NX * v.Right - u.X + u.NX * u.Right,
                v.Z - v.NZ * v.Right - u.Z + u.NZ * u.Right);
            var steps = Math.Max(1, (int)Math.Ceiling(Math.Max(Length(v.X - u.X, v.Z - u.Z),
                Math.Max(left, right)) / 16d));
            if (steps > MAX_EDGE_SWEEPS) return false;
            AxisPosition(a, out var ax, out var az);
            AxisPosition(b, out var bx, out var bz);
            for (var p = 1; p < steps; p++)
            {
                var t = p / (double)steps;
                var nx = Mix(u.NX, v.NX, t);
                var nz = Mix(u.NZ, v.NZ, t);
                var length = Length(nx, nz);
                var slot = t <= 0.5d ? a : b;
                var x = Mix(u.X, v.X, t);
                var z = Mix(u.Z, v.Z, t);
                var originalX = Mix(ax, bx, t);
                var originalZ = Mix(az, bz, t);
                if (Morphology.CellAt(x, z) != Morphology.CellAt(originalX, originalZ))
                {
                    x = originalX; z = originalZ;
                }
                StampFrame(slot, new BankFrame(x, z, nx / length, nz / length,
                    Mix(u.Left, v.Left, t), Mix(u.Right, v.Right, t)), s, kind, ray, score);
            }
            return true;
        }

        private void ReconstructReach(ValleyNetwork.Segment s, List<int> stations,
            byte kind, RayCell[] ray, double[] score)
        {
            for (var p = 0; p < stations.Count; p++)
            {
                if ((p & 63) == 0) Progress("Reconstruct valley stations", 0.53d);
                var slot = stations[p];
                if (_sections[slot].Valid) StampFrame(slot, StationFrame(slot), s, kind, ray, score);
            }

            for (var p = 1; p < stations.Count; p++)
            {
                var a = stations[p - 1];
                var b = stations[p];
                if (!_sections[a].Valid || !_sections[b].Valid
                    || _sections[a].NormalX * _sections[b].NormalX + _sections[a].NormalZ * _sections[b].NormalZ < 0.25d)
                {
                    SkippedBridges++;
                    continue;
                }
                var previous = StationFrame(a);
                for (var slot = a + 1; slot <= b; slot++)
                {
                    if ((slot & 255) == 0) Progress("Sweep reconciled valley banks",
                        0.53d + 0.15d * slot / Math.Max(1, _canonical.Length));
                    var frame = FrameAt(slot, a, b);
                    StampFrame(slot, frame, s, kind, ray, score);
                    if (!SweepEdge(slot - 1, slot, previous, frame, s, kind, ray, score))
                        SkippedBridges++;
                    previous = frame;
                }
            }
        }

        private void BuildValleyEnvelope(int[] queue)
        {
            BuildBandStations();
            BuildDrainageAssociation();
            var stations = new List<int>();
            var values = new List<double>();
            var ray = new RayCell[RAY_CAPACITY];
            var score = new double[_form.Length];
            Array.Fill(score, double.PositiveInfinity);

            // All station normals exist before junction handling. Reuse bounded station
            // and median lists; no per-ray or per-native-node allocation.
            for (var id = 1; id <= Network.SegmentCount; id++)
            {
                if ((id & 255) == 0) Progress("Observe valley reaches", 0.45d);
                var s = Network.GetSegment(id);
                var kind = MouthKind(s);
                if (kind != 0) MatchedOceanReaches++;
                ObserveReach(s, stations, kind, ray);
            }
            for (var id = 1; id <= Network.SegmentCount; id++)
            {
                if ((id & 255) == 0) Progress("Reconcile valley reaches", 0.49d);
                var s = Network.GetSegment(id);
                BuildStations(s, stations, 0.49d);
                ReconcileReach(s, stations, values, MouthKind(s), ray);
            }
            for (var id = 1; id <= Network.SegmentCount; id++)
            {
                if ((id & 255) == 0) Progress("Reconstruct valley reaches", 0.53d);
                var s = Network.GetSegment(id);
                BuildStations(s, stations, 0.53d);
                var kind = MouthKind(s);
                ReconstructReach(s, stations, kind, ray, score);
                if (s.DownstreamID == 0) continue;
                var a = s.First + s.Count - 1;
                var b = Network.GetSegment(s.DownstreamID).First;
                if (!_sections[a].Valid || !_sections[b].Valid
                    || !SweepEdge(a, b, StationFrame(a), StationFrame(b), s, kind, ray, score))
                    UnresolvedJunctions++;
            }
            RegisterEnvelopeConnectivity(queue);
        }

        private void RegisterEnvelopeConnectivity(int[] queue)
        {
            var n = _form.Length;
            // Reference cells are NOT counted as wall-supported valley floors.
            // Prune any swept island that has no real shared-land path to a measured axis.
            var seen = new byte[n];
            var tail = 0;
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Register actual valley references", 0.685d);
                if (_axis[i] == 0) continue;
                var b = Morphology.GetCell(i);
                if (!b.HasConnectedLand)
                {
                    UnclaimedAxisCells++;
                    continue;
                }
                if (_formAxis[i] == 0)
                {
                    _form[i] = (byte)ValleyForm.AxisReference;
                    UnclaimedAxisCells++;
                }
                else ClaimedAxisCells++;
                _formAxis[i] = _axis[i];
                seen[i] = 1;
                queue[tail++] = i;
            }
            for (var head = 0; head < tail; head++)
            {
                if ((head & 65535) == 0) Progress("Check measured envelope connectivity", 0.69d);
                var i = queue[head];
                for (var dir = 0; dir < 4; dir++)
                {
                    var j = FormNeighbour(i, dir);
                    if (j < 0 || seen[j] != 0 || _formAxis[j] == 0
                        || !Morphology.CanConnect(i, j, dir)) continue;
                    seen[j] = 1;
                    queue[tail++] = j;
                }
            }
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Discard disconnected sweep fragments", 0.695d);
                if (_formAxis[i] == 0 || seen[i] != 0) continue;
                DisconnectedSweepUnits += Morphology.GetCell(i).LandUnits;
                _formAxis[i] = 0;
                _form[i] = 0;
                _formEdges[i] = 0;
            }
        }

        private void MarkEnvelopeBoundaries()
        {
            for (var i = 0; i < _form.Length; i++)
            {
                if ((i & 65535) == 0) Progress("Measure reconstructed envelope", 0.70d);
                if (_formAxis[i] == 0) continue;
                var units = Morphology.GetCell(i).LandUnits;
                if (FormAt(i) == ValleyForm.AxisReference)
                {
                    AxisReferenceUnits += units;
                    continue;
                }
                EnvelopeUnits += units;
                switch (FormAt(i))
                {
                    case ValleyForm.MainFloor: EnvelopeFloorUnits += units; break;
                    case ValleyForm.Shelf: EnvelopeShelfUnits += units; break;
                    case ValleyForm.LowerSide: EnvelopeSideUnits += units; break;
                    case ValleyForm.Coastal: EnvelopeCoastalUnits += units; break;
                }
                for (var dir = 0; dir < 4; dir++)
                {
                    var j = FormNeighbour(i, dir);
                    if (j < 0 || _formAxis[j] == 0 || FormAt(j) == ValleyForm.AxisReference
                        || !Morphology.CanConnect(i, j, dir))
                    {
                        _formEdges[i] |= OUTER_EDGE;
                        break;
                    }
                }
            }
        }

        private readonly struct BandComponent
        {
            internal readonly int First, Count, Start, MinX, MinZ, MaxX, MaxZ, BandAnchorSlot;

            internal BandComponent(int first, int count, int start, int minX, int minZ,
                int maxX, int maxZ, int bandAnchorSlot)
            {
                First = first;
                Count = count;
                Start = start;
                MinX = minX;
                MinZ = minZ;
                MaxX = maxX;
                MaxZ = maxZ;
                BandAnchorSlot = bandAnchorSlot;
            }
        }

        private void MarkFailedBand(int[] members, BandComponent component, Rejection reason)
        {
            for (var p = component.First; p < component.First + component.Count; p++)
            {
                var i = members[p];
                _terraceRole[i] = (byte)TerraceRole.Rejected;
                _rejection[i] = (byte)reason;
            }
        }

        private void FitValleyBands(double[] lower, byte[] gentle, int[] members)
        {
            var n = _surface.Length;
            var w = Morphology.Width;
            var seen = new byte[n];
            var components = new List<BandComponent>();
            var tail = 0;
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Collect irregular valley band floors", 0.50d + 0.05d * i / n);
                if (seen[i] != 0 || !Editable(i) || !FormFloor(i)) continue;
                var first = tail;
                var minX = i % w;
                var maxX = minX;
                var minZ = i / w;
                var maxZ = minZ;
                seen[i] = 1;
                members[tail++] = i;
                for (var head = first; head < tail; head++)
                {
                    if ((head & 65535) == 0) Progress("Collect irregular valley band floors", 0.50d + 0.05d * i / n);
                    var j = members[head];
                    var x = j % w;
                    var z = j / w;
                    minX = Math.Min(minX, x);
                    maxX = Math.Max(maxX, x);
                    minZ = Math.Min(minZ, z);
                    maxZ = Math.Max(maxZ, z);
                    for (var dir = 0; dir < 4; dir++)
                    {
                        var k = FormNeighbour(j, dir);
                        if (k < 0 || seen[k] != 0 || !Editable(k) || !FormFloor(k)
                            || !SameFormBand(j, k) || !Morphology.CanConnect(j, k, dir)) continue;
                        seen[k] = 1;
                        members[tail++] = k;
                    }
                }

                BandComponents++;
                var component = new BandComponent(first, tail - first, i, minX, minZ, maxX, maxZ, FormBand(i) - 1);
                if (component.Count < Applied.WidthCells * Applied.WidthCells)
                {
                    DeferredSmall++;
                    MarkFailedBand(members, component, Rejection.TooSmall);
                }
                else if (maxX - minX + 1 > MAX_FIT_SIDE || maxZ - minZ + 1 > MAX_FIT_SIDE)
                {
                    DeferredLarge++;
                    MarkFailedBand(members, component, Rejection.WorkspaceLimit);
                }
                else components.Add(component);
            }

            components.Sort((a, b) =>
            {
                var c = b.Count.CompareTo(a.Count);
                return c != 0 ? c : a.Start.CompareTo(b.Start);
            });
            var planner = new TerracePlanner(this, lower, gentle);
            for (var p = 0; p < components.Count; p++)
            {
                if ((p & 15) == 0)
                    Progress("Fit connected valley bands", 0.55d + 0.23d * p / Math.Max(1, components.Count));
                var component = components[p];
                AttemptedBands++;
                var reason = planner.TryBand(members, component);
                if (reason == Rejection.None) continue;
                RejectedBands++;
                MarkFailedBand(members, component, reason);
            }
        }

        private static void MarkWide(byte[] gentle, byte[] wide, int[] difference,
            int[] row, int width, int depth, int m, bool reportProgress, double progress)
        {
            var stride = width + 1;
            Array.Clear(difference, 0, checked(stride * (depth + 1)));
            Array.Clear(row, 0, stride);
            for (var z = 0; z < depth; z++)
            {
                if (reportProgress && (z & 31) == 0) Progress("Find usable width", progress);
                var diagonal = 0;
                for (var x = 0; x < width; x++)
                {
                    var above = row[x + 1];
                    row[x + 1] = gentle[z * width + x] == 0 ? 0
                        : 1 + Math.Min(diagonal, Math.Min(row[x], above));
                    diagonal = above;
                    if (row[x + 1] < m) continue;
                    var x0 = x - m + 1;
                    var z0 = z - m + 1;
                    difference[z0 * stride + x0]++;
                    difference[z0 * stride + x + 1]--;
                    difference[(z + 1) * stride + x0]--;
                    difference[(z + 1) * stride + x + 1]++;
                }
            }
            for (var z = 0; z < depth; z++)
            {
                if (reportProgress && (z & 31) == 0) Progress("Resolve usable width", progress);
                var horizontal = 0;
                for (var x = 0; x < width; x++)
                {
                    var p = z * stride + x;
                    horizontal += difference[p];
                    difference[p] = horizontal + (z > 0 ? difference[p - stride] : 0);
                    wide[z * width + x] = difference[p] > 0 ? (byte)1 : (byte)0;
                }
            }
        }

        private void FillGentle(byte[] gentle, double progress)
        {
            for (var i = 0; i < _surface.Length; i++)
            {
                if ((i & 65535) == 0) Progress("Measure full-land gentle cells", progress);
                var b = Morphology.GetCell(i);
                var grade = _surface[i] != 0 && !b.IsMixed ? ReviewEdges(i).After : double.NaN;
                gentle[i] = double.IsFinite(grade) && grade <= Applied.Grade + 1e-9d ? (byte)1 : (byte)0;
            }
        }

        private void MeasureWide(byte[] wide, int[] queue, double progress,
            out long units, out int components, out long largest)
        {
            units = 0;
            components = 0;
            largest = 0;
            var w = Morphology.Width;
            var d = Morphology.Depth;
            var n = w * d;
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Measure usable regions", progress);
                if (wide[i] != 1) continue;
                var head = 0;
                var tail = 0;
                queue[tail++] = i;
                wide[i] = 2;
                long area = 0;
                while (head < tail)
                {
                    if ((head & 65535) == 0) Progress("Measure usable regions", progress);
                    var j = queue[head++];
                    area += Morphology.GetCell(j).LandUnits;
                    var x = j % w;
                    var z = j / w;
                    void Add(int k, int direction)
                    {
                        if (wide[k] != 1 || !Morphology.CanConnect(j, k, direction)) return;
                        wide[k] = 2;
                        queue[tail++] = k;
                    }
                    if (x + 1 < w) Add(j + 1, 0);
                    if (z + 1 < d) Add(j + w, 1);
                    if (x > 0) Add(j - 1, 2);
                    if (z > 0) Add(j - w, 3);
                }
                components++;
                units += area;
                largest = Math.Max(largest, area);
            }
            for (var i = 0; i < n; i++)
                if (wide[i] == 2) wide[i] = 1;
        }

        private void PlanTerraces()
        {
            var w = Morphology.Width;
            var d = Morphology.Depth;
            var n = checked(w * d);
            var lower = new double[n];
            MarkCandidates(lower);
            var gentle = new byte[n];
            var difference = new int[checked((w + 1) * (d + 1))];
            var row = new int[w + 1];
            var queue = new int[n];
            FillGentle(gentle, 0.31d);
            MarkWide(gentle, _usable, difference, row, w, d, Applied.WidthCells, true, 0.32d);
            MeasureWide(_usable, queue, 0.33d, out var before, out var beforeCount, out var beforeLargest);
            UsableBeforeUnits = before;
            UsableBeforeComponents = beforeCount;
            LargestBeforeUnits = beforeLargest;
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Preserve usable natural ground", 0.34d);
                if (_usable[i] == 0) continue;
                _terraceRole[i] = (byte)TerraceRole.Natural;
                if (_hold[i] == 0) _hold[i] = (byte)Hold.Natural;
                NaturalUnits += Morphology.GetCell(i).LandUnits;
            }
            BuildValleyEnvelope(queue);
            MarkEnvelopeBoundaries();
            // Numerical elevation fitting is suspended pending owner validation of valley form.
            FillGentle(gentle, 0.785d);
            MarkWide(gentle, _usable, difference, row, w, d, Applied.WidthCells, true, 0.79d);
            MeasureWide(_usable, queue, 0.795d, out var after, out var afterCount, out var afterLargest);
            UsableAfterUnits = after;
            UsableAfterComponents = afterCount;
            LargestAfterUnits = afterLargest;
        }

        private sealed class TerracePlanner
        {
            private readonly TerrainElevationTargets _owner;
            private readonly TerrainMorphology _morphology;
            private readonly int _worldWidth, _worldDepth, _m, _side;
            private readonly double[] _lower;
            private readonly byte[] _gentle;
            private readonly int[] _steps, _queue, _heap, _position, _difference, _row;
            private readonly double[] _distance, _plan, _breaks;
            private readonly byte[] _before, _after, _beforeWide, _afterWide;
            private int _x0, _z0, _width, _depth, _n, _heapCount;
            private double _height;
            private long _gain;

            internal TerracePlanner(TerrainElevationTargets owner, double[] lower, byte[] gentle)
            {
                _owner = owner;
                _morphology = owner.Morphology;
                _worldWidth = _morphology.Width;
                _worldDepth = _morphology.Depth;
                _m = owner.Applied.WidthCells;
                _lower = lower;
                _gentle = gentle;
                _side = MAX_FIT_SIDE + 2 * (TRANSITION_CELLS + 2 * _m + 2);
                var count = checked(_side * _side);
                _steps = new int[count];
                _queue = new int[count];
                _heap = new int[count];
                _position = new int[count];
                _distance = new double[count];
                _plan = new double[count];
                _breaks = new double[2 * count];
                _before = new byte[count];
                _after = new byte[count];
                _beforeWide = new byte[count];
                _afterWide = new byte[count];
                _difference = new int[(_side + 1) * (_side + 1)];
                _row = new int[_side + 1];
            }

            private bool Free(int i) => _owner.Editable(i) && _owner._terraceID[i] == 0;
            private int Global(int local)
                => (_z0 + local / _width) * _worldWidth + _x0 + local % _width;

            private int Local(int global)
            {
                var x = global % _worldWidth - _x0;
                var z = global / _worldWidth - _z0;
                return (uint)x < (uint)_width && (uint)z < (uint)_depth ? z * _width + x : -1;
            }

            private int Neighbour(int p, int direction)
            {
                var x = p % _width;
                var z = p / _width;
                return direction switch
                {
                    0 => x + 1 < _width ? p + 1 : -1,
                    1 => z + 1 < _depth ? p + _width : -1,
                    2 => x > 0 ? p - 1 : -1,
                    3 => z > 0 ? p - _width : -1,
                    _ => -1
                };
            }

            private double Original(int i) => _morphology.GetCell(i).MeanHeight;
            private double Current(int i) => _owner.HeightOrExisting(i, _morphology.GetCell(i).MeanHeight);

            private void Setup(BandComponent component)
            {
                var halo = TRANSITION_CELLS + 2 * _m + 2;
                _x0 = Math.Max(0, component.MinX - halo);
                _z0 = Math.Max(0, component.MinZ - halo);
                _width = Math.Min(_worldWidth, component.MaxX + 1 + halo) - _x0;
                _depth = Math.Min(_worldDepth, component.MaxZ + 1 + halo) - _z0;
                _n = checked(_width * _depth);
                Array.Fill(_steps, -1, 0, _n);
                Array.Fill(_distance, double.PositiveInfinity, 0, _n);
                Array.Clear(_position, 0, _n);
                _heapCount = 0;
                _gain = 0;
            }

            private void ReserveTransitions(int floorCount)
            {
                var tail = floorCount;
                for (var head = 0; head < tail; head++)
                {
                    var p = _queue[head];
                    if (_steps[p] >= TRANSITION_CELLS) continue;
                    var i = Global(p);
                    for (var dir = 0; dir < 4; dir++)
                    {
                        var q = Neighbour(p, dir);
                        if (q < 0 || _steps[q] >= 0) continue;
                        var j = Global(q);
                        if (!Free(j) || !_owner.IsBandMargin(j) || _owner.FormAt(j) == ValleyForm.None
                            || !_morphology.CanConnect(i, j, dir)) continue;
                        _steps[q] = _steps[p] + 1;
                        _queue[tail++] = q;
                    }
                }
            }

            private double FaceLimit(int i, int j, int direction)
            {
                if (!_morphology.CanConnect(i, j, direction)) return double.PositiveInfinity;
                var a = _morphology.GetCell(i);
                var b = _morphology.GetCell(j);
                var dx = b.LandX - a.LandX;
                var dz = b.LandZ - a.LandZ;
                var length = Math.Sqrt(dx * dx + dz * dz);
                if (length <= 0d) return double.PositiveInfinity;
                var natural = _owner.RoleAt(i) == TerraceRole.Natural || _owner.RoleAt(j) == TerraceRole.Natural;
                var grade = natural ? _owner.Applied.Grade : _owner.Applied.TransitionGrade;
                return Math.Max(Math.Abs((double)b.MeanHeight - a.MeanHeight), grade * length);
            }

            // Indexed heap; zero position means absent. Tie: lower local index.
            private bool Less(int a, int b)
                => _distance[a] < _distance[b] || _distance[a] == _distance[b] && a < b;

            private void Put(int pos, int vertex)
            {
                _heap[pos] = vertex;
                _position[vertex] = pos + 1;
            }

            private void PushOrDecrease(int vertex)
            {
                var pos = _position[vertex] - 1;
                if (pos < 0) pos = _heapCount++;
                while (pos > 0)
                {
                    var parent = (pos - 1) / 2;
                    if (!Less(vertex, _heap[parent])) break;
                    Put(pos, _heap[parent]);
                    pos = parent;
                }
                Put(pos, vertex);
            }

            private int Pop()
            {
                var result = _heap[0];
                var last = _heap[--_heapCount];
                _position[result] = 0;
                if (_heapCount == 0) return result;
                var pos = 0;
                while (2 * pos + 1 < _heapCount)
                {
                    var child = 2 * pos + 1;
                    if (child + 1 < _heapCount && Less(_heap[child + 1], _heap[child])) child++;
                    if (!Less(_heap[child], last)) break;
                    Put(pos, _heap[child]);
                    pos = child;
                }
                Put(pos, last);
                return result;
            }

            private bool FitHeight(int floorCount)
            {
                for (var p = 0; p < floorCount; p++)
                {
                    var j = _queue[p];
                    _distance[j] = 0d;
                    PushOrDecrease(j);
                }
                while (_heapCount > 0)
                {
                    var p = Pop();
                    if (_steps[p] < 0) continue; // fixed endpoint
                    var i = Global(p);
                    for (var dir = 0; dir < 4; dir++)
                    {
                        var q = Neighbour(p, dir);
                        if (q < 0) continue;
                        var next = _distance[p] + FaceLimit(i, Global(q), dir);
                        if (next >= _distance[q]) continue;
                        _distance[q] = next;
                        PushOrDecrease(q);
                    }
                }
                var low = double.NegativeInfinity;
                var high = double.PositiveInfinity;
                var count = 0;
                for (var p = 0; p < _n; p++)
                {
                    var distance = _distance[p];
                    if (!double.IsFinite(distance)) continue;
                    var i = Global(p);
                    var h = Current(i);
                    var l = h;
                    var u = h;
                    if (_steps[p] >= 0)
                    {
                        l = h + _lower[i];
                        u = h + _owner.Applied.ChangeLimit;
                        _breaks[count++] = h - distance;
                        _breaks[count++] = h + distance;
                    }
                    low = Math.Max(low, l - distance);
                    high = Math.Min(high, u + distance);
                }
                if (low > high) return false;
                Array.Sort(_breaks, 0, count);
                var median = _breaks[count / 2 - 1] + 0.5d * (_breaks[count / 2] - _breaks[count / 2 - 1]);
                _height = Math.Clamp(median, low, high);
                for (var p = 0; p < _n; p++)
                {
                    if (_steps[p] < 0) continue;
                    var h = Current(Global(p));
                    var distance = _distance[p];
                    _plan[p] = Math.Clamp(h, _height - distance, _height + distance);
                }
                return true;
            }

            private double Proposed(int i)
            {
                var p = Local(i);
                return p >= 0 && _steps[p] >= 0 ? _plan[p] : Current(i);
            }

            private bool Affected(int p)
            {
                if (_steps[p] >= 0) return true;
                for (var dir = 0; dir < 4; dir++)
                {
                    var q = Neighbour(p, dir);
                    if (q >= 0 && _steps[q] >= 0) return true;
                }
                return false;
            }

            private bool GentleAfter(int i)
            {
                if (_owner._surface[i] == 0) return false;
                var a = _morphology.GetCell(i);
                if (a.IsMixed) return false;
                var height = Proposed(i);
                var x = i % _worldWidth;
                var z = i / _worldWidth;
                var comparable = false;
                var gentle = true;
                void Consider(int j, int direction)
                {
                    if (!_morphology.CanConnect(i, j, direction)) return;
                    var b = _morphology.GetCell(j);
                    var dx = b.LandX - a.LandX;
                    var dz = b.LandZ - a.LandZ;
                    var length = Math.Sqrt(dx * dx + dz * dz);
                    if (length <= 0d) return;
                    comparable = true;
                    if (Math.Abs(Proposed(j) - height) / length > _owner.Applied.Grade + 1e-9d) gentle = false;
                }
                if (x + 1 < _worldWidth) Consider(i + 1, 0);
                if (z + 1 < _worldDepth) Consider(i + _worldWidth, 1);
                if (x > 0) Consider(i - 1, 2);
                if (z > 0) Consider(i - _worldWidth, 3);
                return comparable && gentle;
            }

            private bool ReviewGain()
            {
                for (var p = 0; p < _n; p++)
                {
                    var i = Global(p);
                    _before[p] = _gentle[i];
                    _after[p] = Affected(p) ? (GentleAfter(i) ? (byte)1 : (byte)0) : _before[p];
                }
                MarkWide(_before, _beforeWide, _difference, _row, _width, _depth, _m, false, 0d);
                MarkWide(_after, _afterWide, _difference, _row, _width, _depth, _m, false, 0d);
                long gain = 0;
                var newFloor = false;
                for (var p = 0; p < _n; p++)
                {
                    if (_beforeWide[p] != 0 && _afterWide[p] == 0) return false;
                    if (_beforeWide[p] != 0 || _afterWide[p] == 0) continue;
                    gain += _morphology.GetCell(Global(p)).LandUnits;
                    if (_steps[p] == 0) newFloor = true;
                }
                _gain = gain;
                return gain > 0 && newFloor;
            }

            private void Commit(BandComponent component)
            {
                var id = _owner._terraces.Count + 1;
                long floor = 0, transition = 0;
                double cut = 0d, fill = 0d;
                var minX = _worldWidth;
                var minZ = _worldDepth;
                var maxX = -1;
                var maxZ = -1;
                for (var p = 0; p < _n; p++)
                {
                    var i = Global(p);
                    _gentle[i] = _after[p];
                    if (_steps[p] < 0) continue;
                    var units = _morphology.GetCell(i).LandUnits;
                    var target = _plan[p];
                    var delta = target - Original(i);
                    if (_steps[p] > 0 && delta == 0d) continue;
                    var area = _morphology.AreaFromUnits(units) * 1000000d;
                    if (delta < 0d) cut -= delta * area;
                    else fill += delta * area;
                    _owner._target[i] = target;
                    _owner._terraceID[i] = id;
                    _owner._rejection[i] = 0;
                    if (_steps[p] == 0)
                    {
                        _owner._terraceRole[i] = (byte)TerraceRole.Floor;
                        floor += units;
                        var x = i % _worldWidth;
                        var z = i / _worldWidth;
                        minX = Math.Min(minX, x);
                        maxX = Math.Max(maxX, x);
                        minZ = Math.Min(minZ, z);
                        maxZ = Math.Max(maxZ, z);
                    }
                    else
                    {
                        _owner._terraceRole[i] = (byte)TerraceRole.Transition;
                        transition += units;
                    }
                }
                _owner.FloorUnits += floor;
                _owner.TransitionUnits += transition;
                _owner._terraces.Add(new Terrace(id, component.BandAnchorSlot, minX, minZ, maxX, maxZ,
                    _height, cut, fill, floor, transition, _gain));
            }

            internal Rejection TryBand(int[] members, BandComponent component)
            {
                Setup(component);
                for (var p = 0; p < component.Count; p++)
                {
                    var local = Local(members[component.First + p]);
                    _steps[local] = 0;
                    _queue[p] = local;
                }
                ReserveTransitions(component.Count);
                if (!FitHeight(component.Count)) return Rejection.HeightInterval;
                if (!ReviewGain()) return Rejection.UsableGain;
                Commit(component);
                return Rejection.None;
            }
        }

        private void ProjectAxes()
        {
            var g = Morphology.Input.Grid;
            for (var slot = 0; slot < _canonical.Length; slot++)
            {
                if ((slot & 65535) == 0)
                    Progress("Register valley samples", 0.20d + 0.04d * slot / Math.Max(1, _canonical.Length));
                var i = AnalysisCell(_canonical[slot]);
                var old = _axis[i] - 1;
                if (old >= 0)
                {
                    var b = Morphology.GetCell(i);
                    double DistanceSquared(int sample)
                    {
                        var index = _canonical[sample];
                        var dx = g.MinX + index % g.Width * (double)g.Spacing - b.LandX;
                        var dz = g.MinZ + index / g.Width * (double)g.Spacing - b.LandZ;
                        return dx * dx + dz * dz;
                    }
                    var a = DistanceSquared(slot);
                    var other = DistanceSquared(old);
                    if (a > other || a == other && _canonical[slot] >= _canonical[old]) continue;
                }
                _axis[i] = slot + 1;
            }
        }

        private struct EdgeReview
        {
            internal double Before, After, Excess, Jump, Allowance;
            internal int Neighbour;
        }

        private double HeightOrExisting(int i, float existing)
            => double.IsFinite(_target[i]) ? _target[i] : existing;

        private EdgeReview ReviewEdges(int i)
        {
            var result = new EdgeReview
            {
                Before = double.NaN, After = double.NaN, Excess = double.NaN,
                Jump = double.NaN, Allowance = double.NaN, Neighbour = -1
            };
            if (_surface[i] == 0) return result;
            var a = Morphology.GetCell(i);
            var w = Morphology.Width;
            var d = Morphology.Depth;
            var x = i % w;
            var z = i / w;

            void Consider(int j, int direction)
            {
                if (!Morphology.CanConnect(i, j, direction)) return;
                var b = Morphology.GetCell(j);
                var dx = b.LandX - a.LandX;
                var dz = b.LandZ - a.LandZ;
                var length = Math.Sqrt(dx * dx + dz * dz);
                if (length <= 0d) return;
                var original = Math.Abs((double)b.MeanHeight - a.MeanHeight);
                var proposed = Math.Abs(HeightOrExisting(j, b.MeanHeight) - _target[i]);
                var natural = RoleAt(i) == TerraceRole.Natural || RoleAt(j) == TerraceRole.Natural;
                var allowance = Math.Max(original, (natural ? Applied.Grade : Applied.TransitionGrade) * length);
                var excess = Math.Max(0d, proposed - allowance);
                var before = original / length;
                var after = proposed / length;
                result.Before = double.IsNaN(result.Before) ? before : Math.Max(result.Before, before);
                result.After = double.IsNaN(result.After) ? after : Math.Max(result.After, after);
                if (result.Neighbour >= 0
                    && (excess < result.Excess || excess == result.Excess && j >= result.Neighbour)) return;
                result.Neighbour = j;
                result.Excess = excess;
                result.Jump = proposed;
                result.Allowance = allowance;
            }

            if (x + 1 < w) Consider(i + 1, 0);
            if (z + 1 < d) Consider(i + w, 1);
            if (x > 0) Consider(i - 1, 2);
            if (z > 0) Consider(i - w, 3);
            return result;
        }

        internal double MaximumSeamExcess(int index, out int neighbour,
            out double heightJump, out double gradeAllowance)
        {
            var r = ReviewEdges(index);
            neighbour = r.Neighbour;
            heightJump = r.Jump;
            gradeAllowance = r.Allowance;
            return r.Excess;
        }

        private void MeasureSurfaces()
        {
            var sea = (double)Coast.Coast.Applied.Sea;
            var n = _target.Length;
            MinTarget = double.PositiveInfinity;
            MaxTarget = double.NegativeInfinity;
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Review proposed surfaces", 0.80d + 0.10d * i / n);
                if (_surface[i] == 0) continue;
                var b = Morphology.GetCell(i);
                var target = _target[i];
                var delta = target - b.MeanHeight;
                var units = b.LandUnits;
                _areaBySurface[_surface[i]] += units;
                CandidateUnits += units;
                if (_hold[i] != 0) HeldUnits += units;
                if (Math.Abs(delta) > 0.001d) ModifiedUnits += units;
                if (Math.Abs(delta) > Applied.ReviewLimit) ReviewUnits += units;
                MaxAbsChange = Math.Max(MaxAbsChange, Math.Abs(delta));
                if (b.MeanHeight < sea) BelowSeaBeforeUnits += units;
                if (target < sea) BelowSeaAfterUnits += units;
                MinTarget = Math.Min(MinTarget, target);
                MaxTarget = Math.Max(MaxTarget, target);
                var area = Morphology.AreaFromUnits(units) * 1000000d;
                if (delta > 0d) FillVolumeProxy += delta * area;
                else CutVolumeProxy -= delta * area;

                var r = ReviewEdges(i);
                _beforeGrade[i] = (float)r.Before;
                _afterGrade[i] = (float)r.After;
                _newExcess[i] = (float)r.Excess;
                if (double.IsFinite(r.Before) && double.IsFinite(r.After))
                {
                    GradeCompareUnits += units;
                    if (r.Before <= Applied.Grade + 1e-9d) GentleBeforeUnits += units;
                    if (r.After <= Applied.Grade + 1e-9d) GentleAfterUnits += units;
                    if (r.Excess > SEAM_TOLERANCE) NewExcessUnits += units;
                }
            }
            MinSurface = double.IsFinite(MinTarget) ? MinTarget : double.NaN;
        }

        private void MeasureProfiles()
        {
            var sea = (double)Coast.Coast.Applied.Sea;
            var minAxis = double.PositiveInfinity;
            // Transfer only the cell correction; never overwrite actual native relief
            // with an absolute cell target or the elevation of another axis sample.
            for (var slot = 0; slot < _canonical.Length; slot++)
            {
                if ((slot & 65535) == 0) Progress("Derive valley references", 0.90d);
                var i = AnalysisCell(_canonical[slot]);
                var delta = _surface[i] == 0 ? 0d : _target[i] - Morphology.GetCell(i).MeanHeight;
                var target = _existing[slot] + delta;
                _profileTarget[slot] = target;
                minAxis = Math.Min(minAxis, target);
                MinTarget = Math.Min(MinTarget, target);
                MaxTarget = Math.Max(MaxTarget, target);
                if (Math.Abs(delta) > Applied.ReviewLimit) ReviewAxisSamples++;
                if (_existing[slot] < sea) AxisBelowSeaBefore++;
                if (target < sea) AxisBelowSeaAfter++;
            }
            MinAxis = double.IsFinite(minAxis) ? minAxis : double.NaN;

            for (var id = 1; id <= Network.SegmentCount; id++)
            {
                var s = Network.GetSegment(id);
                var first = s.First;
                var end = first + s.Count - 1;
                var junction = s.DownstreamID == 0 ? -1 : Network.GetSegment(s.DownstreamID).First;
                var anchor = junction >= 0 ? Anchor.Junction
                    : s.TerminalDirection == DrainageFields.OCEAN_OUTLET ? Anchor.ExistingOcean
                    : s.TerminalDirection == DrainageFields.LAKE_OUTLET ? Anchor.ExistingLake
                    : Anchor.ExistingEdge;
                var endSlot = junction >= 0 ? junction : end;
                var endHeight = _profileTarget[endSlot];
                var endExisting = (double)_existing[endSlot];
                var min = Math.Min(endHeight, endExisting);
                var max = Math.Max(endHeight, endExisting);
                var change = 0d;
                _distance[first] = 0d;
                for (var slot = first; slot <= end; slot++)
                {
                    if ((slot & 65535) == 0) Progress("Review longitudinal profiles", 0.91d + 0.01d * slot / Math.Max(1, _canonical.Length));
                    if (slot > first)
                        _distance[slot] = _distance[slot - 1] + EdgeLength(_canonical[slot - 1], _canonical[slot]);
                    min = Math.Min(min, Math.Min(_existing[slot], _profileTarget[slot]));
                    max = Math.Max(max, Math.Max(_existing[slot], _profileTarget[slot]));
                    change = Math.Max(change, Math.Abs(_profileTarget[slot] - _existing[slot]));

                    var next = slot < end ? slot + 1 : junction;
                    if (next < 0) continue;
                    AxisEdges++;
                    var length = EdgeLength(_canonical[slot], _canonical[next]);
                    var before = (double)_existing[slot] - _existing[next];
                    var after = _profileTarget[slot] - _profileTarget[next];
                    if (before < -1e-8d) UphillBefore++;
                    if (after < -1e-8d) UphillAfter++;
                    if (Math.Abs(before) > Applied.Grade * length + 1e-8d) OverGradeBefore++;
                    if (Math.Abs(after) > Applied.Grade * length + 1e-8d) OverGradeAfter++;
                }
                _profiles[id - 1] = new Profile(anchor, endHeight, endExisting, min, max, change);
            }

            if (!double.IsFinite(MinTarget)) MinTarget = MaxTarget = 0d;
        }

        internal static readonly Color32 ELEVATION_LOW = new(111, 58, 25, 255);
        internal static readonly Color32 ELEVATION_MID = new(205, 137, 43, 255);
        internal static readonly Color32 ELEVATION_HIGH = new(250, 225, 160, 255);
        internal static readonly Color32 CHANGE_CUT = new(192, 65, 36, 255);
        internal static readonly Color32 CHANGE_ZERO = new(211, 209, 195, 220);
        internal static readonly Color32 CHANGE_FILL = new(112, 62, 165, 255);
        internal static readonly Color32 REVIEW_EXCEEDED = new(191, 36, 116, 255);
        internal static readonly Color32 REVIEW_WITHIN = new(101, 157, 90, 180);
        internal static readonly Color32 SEAM_NONE = new(181, 181, 169, 180);
        internal static readonly Color32 SEAM_SMALL = new(239, 177, 52, 255);
        internal static readonly Color32 SEAM_LARGE = new(131, 41, 143, 255);
        internal const double SEAM_TOLERANCE = 0.01d;
        internal const double SEAM_COLOUR_LIMIT = 0.5d;

        internal static readonly Color32 TERRACE_NATURAL = new(104, 151, 81, 255);
        internal static readonly Color32 TERRACE_FLOOR = new(65, 182, 151, 255);
        internal static readonly Color32 TERRACE_FLOOR_MARGIN = new(42, 127, 108, 255);
        internal static readonly Color32 TERRACE_TRANSITION = new(213, 163, 83, 255);
        internal static readonly Color32 TERRACE_REJECTED = new(175, 83, 88, 220);

        private Color32 TerraceColour(int index) => RoleAt(index) switch
        {
            TerraceRole.Natural => TERRACE_NATURAL,
            TerraceRole.Floor => UsableAt(index) ? TERRACE_FLOOR : TERRACE_FLOOR_MARGIN,
            TerraceRole.Transition => TERRACE_TRANSITION,
            TerraceRole.Rejected => TERRACE_REJECTED,
            _ => default
        };

        internal static readonly Color32 FORM_FLOOR = new(203, 208, 155, 190);
        internal static readonly Color32 FORM_SHELF = new(158, 187, 131, 215);
        internal static readonly Color32 FORM_SIDE = new(181, 159, 119, 170);
        internal static readonly Color32 FORM_COAST = new(146, 202, 175, 215);
        internal static readonly Color32 FORM_OUTLINE = new(193, 65, 50, 255);
        internal static readonly Color32 FORM_BAND = new(231, 153, 43, 255);
        internal static readonly Color32 FORM_MARGIN = new(228, 185, 112, 195);
        internal static readonly Color32 FORM_AXIS = new(35, 136, 218, 255);

        internal static readonly Color32 FORM_OPEN = new(137, 135, 125, 255);

        internal static readonly Color32 RAW_LINE = new(239, 205, 124, 220);
        internal static readonly Color32 REL_NEGATIVE = new(156, 81, 175, 255);
        internal static readonly Color32 REL_ZERO = new(50, 163, 173, 255);
        internal static readonly Color32 REL_32 = new(220, 199, 100, 255);
        internal static readonly Color32 REL_128 = new(157, 83, 55, 255);
        internal static readonly Color32 REL_UNASSOCIATED = new(122, 122, 122, 130);

        private Color32 RawColour(int i)
        {
            var flag = _rawFlags[i];
            if ((flag & RAW_WALL) != 0) return FORM_OUTLINE;
            if ((flag & RAW_OPEN) != 0) return FORM_OPEN;
            return (flag & RAW_TRACE) != 0 ? RAW_LINE : default;
        }

        private Color32 RelativeColour(int i)
        {
            var h = RelativeHeight(i);
            if (!float.IsFinite(h)) return REL_UNASSOCIATED;
            if (h < 0f) return Color32.Lerp(REL_ZERO, REL_NEGATIVE, Mathf.Clamp01(-h / 32f));
            if (h <= 32f) return Color32.Lerp(REL_ZERO, REL_32, h / 32f);
            return Color32.Lerp(REL_32, REL_128, Mathf.Clamp01((h - 32f) / 96f));
        }

        private static int RawPriority(Color32 c)
            => c.Equals(FORM_OUTLINE) ? 3 : c.Equals(FORM_OPEN) ? 2 : c.Equals(RAW_LINE) ? 1 : 0;

        private Color32 FormColour(int i)
        {
            var kind = FormAt(i);
            if (kind == ValleyForm.None || kind == ValleyForm.AxisReference) return default;
            if ((_formEdges[i] & OUTER_EDGE) != 0)
                return (_formEdges[i] & MEASURED_WALL) != 0 ? FORM_OUTLINE : FORM_OPEN;
            return kind switch
            {
                ValleyForm.MainFloor => FORM_FLOOR,
                ValleyForm.Shelf => FORM_SHELF,
                ValleyForm.LowerSide => FORM_SIDE,
                ValleyForm.Coastal => FORM_COAST,
                _ => default
            };
        }

        private static int BoundaryPriority(Color32 c)
            => c.Equals(FORM_OUTLINE) ? 3 : c.Equals(FORM_OPEN) ? 1 : 0;

        private Color32 ElevationColour(double elevation)
        {
            var t = MaxTarget > MinTarget
                ? (float)Math.Sqrt(Math.Clamp((elevation - MinTarget) / (MaxTarget - MinTarget), 0d, 1d))
                : 0.5f;
            return t <= 0.5f ? Color32.Lerp(ELEVATION_LOW, ELEVATION_MID, t * 2f)
                : Color32.Lerp(ELEVATION_MID, ELEVATION_HIGH, (t - 0.5f) * 2f);
        }

        private Color32 ChangeColour(double delta)
        {
            return Color32.Lerp(CHANGE_ZERO, delta < 0d ? CHANGE_CUT : CHANGE_FILL,
                Mathf.Clamp01((float)(Math.Abs(delta) / Math.Max(1d, MaxAbsChange))));
        }

        private static Color32 SeamColour(double excess)
        {
            if (!double.IsFinite(excess)) return default;
            if (excess <= SEAM_TOLERANCE) return SEAM_NONE;
            return Color32.Lerp(SEAM_SMALL, SEAM_LARGE,
                Mathf.Clamp01((float)(excess / SEAM_COLOUR_LIMIT)));
        }

        internal static readonly Color32 GRADE_GOAL = new(83, 163, 91, 255);
        internal static readonly Color32 GRADE_MODERATE = new(218, 180, 83, 255);
        internal static readonly Color32 GRADE_STEEP = new(151, 83, 52, 255);
        internal static readonly Color32 GRADE_UNKNOWN = new(145, 145, 145, 220);

        private Color32 GradeColour(float grade)
        {
            if (!float.IsFinite(grade)) return GRADE_UNKNOWN;
            if (grade <= Applied.Grade) return GRADE_GOAL;
            if (grade <= 0.10f)
                return Color32.Lerp(GRADE_GOAL, GRADE_MODERATE,
                    Mathf.Clamp01((float)((grade - Applied.Grade) / (0.10d - Applied.Grade))));
            return Color32.Lerp(GRADE_MODERATE, GRADE_STEEP,
                Mathf.Clamp01((grade - 0.10f) / 0.15f));
        }

        private Color32[][] MakePreviews()
        {
            var g = Morphology.Input.Grid;
            var pw = g.PreviewWidth;
            var pd = g.PreviewDepth;
            var pixels = new Color32[10][];
            for (var v = 0; v < pixels.Length; v++) pixels[v] = new Color32[checked(pw * pd)];
            for (var z = 0; z < pd; z++)
            {
                if ((z & 31) == 0) Progress("Render elevation proposals", 0.92d + 0.05d * z / pd);
                for (var x = 0; x < pw; x++)
                {
                    var p = z * pw + x;
                    if (!Morphology.IsPreviewLand(p)) continue;
                    var i = Morphology.PreviewCell(x, z);
                    pixels[7][p] = FormColour(i);
                    pixels[8][p] = RawColour(i);
                    pixels[9][p] = RelativeColour(i);
                    if (_surface[i] == 0) continue;
                    pixels[1][p] = ElevationColour(_target[i]);
                    var delta = _target[i] - Morphology.GetCell(i).MeanHeight;
                    pixels[2][p] = ChangeColour(delta);
                    pixels[3][p] = Math.Abs(delta) > Applied.ReviewLimit ? REVIEW_EXCEEDED : REVIEW_WITHIN;
                    pixels[4][p] = SeamColour(_newExcess[i]);
                    pixels[5][p] = GradeColour(_afterGrade[i]);
                    pixels[6][p] = TerraceColour(i);
                }
            }

            for (var i = 0; i < _form.Length; i++)
            {
                if ((i & 65535) == 0) Progress("Register valley evidence", 0.97d);
                var outline = _formAxis[i] != 0 && FormAt(i) != ValleyForm.AxisReference
                    && (_formEdges[i] & OUTER_EDGE) != 0;
                if (!outline && _rawFlags[i] == 0) continue;
                var b = Morphology.GetCell(i);
                var gx = Math.Clamp((int)Math.Round((b.LandX - g.MinX) / g.Spacing), 0, g.Width - 1);
                var gz = Math.Clamp((int)Math.Round((b.LandZ - g.MinZ) / g.Spacing), 0, g.Depth - 1);
                var x = DrainageFields.MapIndex(gx, g.Width, pw);
                var z = DrainageFields.MapIndex(gz, g.Depth, pd);
                var p = z * pw + x;
                if (!Morphology.IsPreviewLand(p)) continue;
                var mapped = Morphology.PreviewCell(x, z);
                if (outline && FormAt(mapped) != ValleyForm.None && FormAt(mapped) != ValleyForm.AxisReference)
                {
                    var colour = FormColour(i);
                    if (BoundaryPriority(colour) > BoundaryPriority(pixels[7][p]))
                        pixels[7][p] = colour;
                }
                var raw = RawColour(i);
                if (RawPriority(raw) > RawPriority(pixels[8][p])) pixels[8][p] = raw;
            }

            for (var slot = 0; slot < _canonical.Length; slot++)
            {
                if ((slot & 65535) == 0)
                    Progress("Render longitudinal profiles", 0.97d + 0.02d * slot / Math.Max(1, _canonical.Length));
                var index = _canonical[slot];
                var x = DrainageFields.MapIndex(index % g.Width, g.Width, pw);
                var z = DrainageFields.MapIndex(index / g.Width, g.Depth, pd);
                var p = z * pw + x;
                if (Morphology.IsPreviewLand(p))
                {
                    pixels[7][p] = FORM_AXIS;
                    pixels[8][p] = FORM_AXIS;
                    pixels[9][p] = FORM_AXIS;
                }
                var previous = _profilePreview[p] - 1;
                if (previous >= 0 && _canonical[previous] <= index) continue;
                _profilePreview[p] = slot + 1;
                pixels[0][p] = ElevationColour(_profileTarget[slot]);
            }
            return pixels;
        }

        internal CrossPoint[] GetCrossSectionPoints(int slot)
        {
            var section = _sections[slot];
            if (!section.Valid) return Array.Empty<CrossPoint>();
            var s = Network.GetSegment(_segment[slot]);
            var kind = MouthKind(s);
            var window = MouthWindow(s, slot, kind);
            StationPosition(slot, out var x, out var z);
            var ray = new RayCell[RAY_CAPACITY];
            var left = TraceSide(x, z, section.NormalX, section.NormalZ, kind, window, ray);
            var points = new List<CrossPoint>(2 * RAY_CAPACITY + 1);
            for (var p = left.ObservedCount - 1; p >= 0; p--)
                points.Add(new CrossPoint(-ray[p].Distance, ray[p].Height));
            var axis = Morphology.GetCell(AnalysisCell(_canonical[slot]));
            points.Add(new CrossPoint(0d, axis.MeanHeight));
            var right = TraceSide(x, z, -section.NormalX, -section.NormalZ, kind, window, ray);
            for (var p = 0; p < right.ObservedCount; p++)
                points.Add(new CrossPoint(ray[p].Distance, ray[p].Height));
            return points.ToArray();
        }

        internal int PickProfile(double x, double z)
        {
            if (Morphology.CellAt(x, z) < 0) return -1;
            var g = Morphology.Input.Grid;
            var pw = g.PreviewWidth;
            var pd = g.PreviewDepth;
            var px = Math.Clamp((int)Math.Floor((x - g.MinX) / g.Definition.Width * (pw - 1) + 0.5d), 0, pw - 1);
            var pz = Math.Clamp((int)Math.Floor((z - g.MinZ) / g.Definition.Depth * (pd - 1) + 0.5d), 0, pd - 1);
            var best = double.PositiveInfinity;
            var slot = -1;
            for (var zz = Math.Max(0, pz - 2); zz <= Math.Min(pd - 1, pz + 2); zz++)
            for (var xx = Math.Max(0, px - 2); xx <= Math.Min(pw - 1, px + 2); xx++)
            {
                var candidate = _profilePreview[zz * pw + xx] - 1;
                if (candidate < 0) continue;
                var dx = g.MinX + xx * g.Definition.Width / (pw - 1d) - x;
                var dz = g.MinZ + zz * g.Definition.Depth / (pd - 1d) - z;
                var distance = dx * dx + dz * dz;
                if (distance < best || distance == best && (slot < 0 || _canonical[candidate] < _canonical[slot]))
                {
                    best = distance;
                    slot = candidate;
                }
            }
            return slot;
        }

        internal static TerrainElevationTargets Build(TerrainMorphology morphology,
            CoastalMorphology coast, ValleyNetwork network, Settings settings, out Color32[][] pixels)
        {
            if (!double.IsFinite(settings.GradePercent) || settings.GradePercent < 0.5d
                || settings.GradePercent > 4d || !double.IsFinite(settings.ReviewLimit)
                || settings.ReviewLimit < 5d || settings.ReviewLimit > 100d
                || !double.IsFinite(settings.ChangeLimit) || settings.ChangeLimit < 5d
                || settings.ChangeLimit > 60d || !double.IsFinite(settings.TransitionPercent)
                || settings.TransitionPercent < 10d || settings.TransitionPercent > 45d
                || settings.WidthCells < 2 || settings.WidthCells > 8
                || settings.SpanCells < 8 || settings.SpanCells > 32)
                throw new ArgumentOutOfRangeException(nameof(settings));
            var error = AdmissionError(morphology, coast, network);
            if (error != null) throw new InvalidOperationException(error);
            var watch = Stopwatch.StartNew();
            var result = new TerrainElevationTargets(morphology, coast, network, settings);
            result.ReadProfiles();
            result.ProjectAxes();
            result.PlanTerraces();
            result.MeasureSurfaces();
            result.MeasureProfiles();
            pixels = result.MakePreviews();
            result.Seconds = watch.Elapsed.TotalSeconds;
            return result;
        }
    }
}
