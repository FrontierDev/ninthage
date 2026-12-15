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

        internal enum ValleyForm : byte
        {
            None, MainFloor, Shelf, LowerSide, Coastal
        }

        private readonly int[] _formAxis, _bandBySlot;
        private readonly byte[] _form, _formEdges;

        internal long EnvelopeUnits { get; private set; }
        internal long UnclaimedFormUnits { get; private set; }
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
            => FormBand(a) == FormBand(b)
                && (FormAt(a) == ValleyForm.Shelf) == (FormAt(b) == ValleyForm.Shelf);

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

        internal long ResultBytes => 36L * _canonical.Length + 39L * _axis.Length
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
            return checked(208L * morphology.Width * morphology.Depth
                + 96L * network.SelectedSamples + 128L * network.SegmentCount
                + 56L * g.PreviewWidth * g.PreviewDepth + 128L * 1024L * 1024L);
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

        private bool LowEvidence(int i, int scale)
        {
            var v = Morphology.GetScale(i, scale);
            return v.Valid && v.RelativeHeight <= -Morphology.Applied.MinimumRelief * (1 << scale)
                && v.Position <= -Morphology.Applied.PositionStrength;
        }

        private ValleyForm EligibleForm(int i)
        {
            var b = Morphology.GetCell(i);
            if (!b.HasConnectedLand || b.LandUnits == 0) return ValleyForm.None;
            var c = Coast.GetCell(i);
            if (c.Kind == TerrainMorphology.Landform.ValleyLowland) return ValleyForm.MainFloor;
            if (c.Kind == TerrainMorphology.Landform.CoastalLowland)
                return c.CoastKind == 1 || c.CoastKind == 4 ? ValleyForm.Coastal : ValleyForm.None;

            if (!float.IsFinite(b.SlopeDegrees) || b.SlopeDegrees > Morphology.Applied.GentleDegrees)
                return ValleyForm.None;
            if (c.Kind == TerrainMorphology.Landform.Plain && (LowEvidence(i, 1) || LowEvidence(i, 2)))
                return ValleyForm.MainFloor;
            if (c.Kind == TerrainMorphology.Landform.ElevatedBench && LowEvidence(i, 2))
                return ValleyForm.Shelf;
            if (c.Kind == TerrainMorphology.Landform.ValleySide && (LowEvidence(i, 1) || LowEvidence(i, 2)))
                return ValleyForm.LowerSide;
            return ValleyForm.None;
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

        private void BuildValleyEnvelope()
        {
            BuildBandStations();
            var n = _form.Length;
            var cost = new double[n];
            Array.Fill(cost, double.PositiveInfinity);
            var heap = new EnvelopeHeap(cost, _formAxis);
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Admit valley landforms", 0.35d + 0.035d * i / n);
                var form = EligibleForm(i);
                _form[i] = (byte)form;
                if (_axis[i] == 0) continue;
                if (form == ValleyForm.None)
                {
                    UnclaimedAxisCells++;
                    continue;
                }
                ClaimedAxisCells++;
                cost[i] = 0d;
                _formAxis[i] = _axis[i];
                heap.PushOrDecrease(i);
            }

            var maxGrade = Math.Tan(Morphology.Applied.GentleDegrees * Math.PI / 180d);
            var popped = 0;
            while (heap.Count > 0)
            {
                if ((popped++ & 65535) == 0)
                    Progress("Trace connected valley envelopes", 0.385d + 0.08d * popped / n);
                var i = heap.Pop();
                var a = Morphology.GetCell(i);
                for (var dir = 0; dir < 4; dir++)
                {
                    var j = FormNeighbour(i, dir);
                    if (j < 0 || _form[j] == 0 || !Morphology.CanConnect(i, j, dir)) continue;
                    var b = Morphology.GetCell(j);
                    var dx = b.LandX - a.LandX;
                    var dz = b.LandZ - a.LandZ;
                    var length = Math.Sqrt(dx * dx + dz * dz);
                    var relief = Math.Abs((double)b.MeanHeight - a.MeanHeight);
                    if (length <= 0d || relief > maxGrade * length) continue;
                    var side = _form[j] == (byte)ValleyForm.LowerSide || _form[j] == (byte)ValleyForm.Shelf;
                    var next = cost[i] + length * (side ? 1.5d : 1d) + 4d * relief;
                    if (next > cost[j] || next == cost[j] && _formAxis[i] >= _formAxis[j]) continue;
                    cost[j] = next;
                    _formAxis[j] = _formAxis[i];
                    heap.PushOrDecrease(j);
                }
            }
            // cost/heap are operation scratch; not retained as a second result.
        }

        private void MarkValleyBoundaries(int[] queue)
        {
            var n = _form.Length;
            var bands = new byte[_canonical.Length];
            var tail = 0;
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Trace enclosing slopes and internal bands", 0.47d);
                if (_form[i] == 0) continue;
                var units = Morphology.GetCell(i).LandUnits;
                if (_formAxis[i] == 0)
                {
                    UnclaimedFormUnits += units;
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
                var band = FormBand(i) - 1;
                if (bands[band] == 0)
                {
                    bands[band] = 1;
                    BandCount++;
                }
                for (var dir = 0; dir < 4; dir++)
                {
                    var j = FormNeighbour(i, dir);
                    if (j < 0 || _formAxis[j] == 0 || !Morphology.CanConnect(i, j, dir))
                    {
                        _formEdges[i] |= OUTER_EDGE;
                        continue;
                    }
                    // Lower-side class is context; only actual longitudinal or shelf
                    // boundaries create internal terrace transitions.
                    if (!SameFormBand(i, j)) _formEdges[i] |= BAND_EDGE;
                }
                if ((_formEdges[i] & BAND_EDGE) == 0) continue;
                _formEdges[i] |= BAND_MARGIN;
                queue[tail++] = i;
            }
            // One inward cardinal layer on each bank of the actual band boundary.
            // Iterate only original boundary vertices, not newly marked neighbours.
            for (var p = 0; p < tail; p++)
            {
                if ((p & 65535) == 0) Progress("Reserve internal transition margins", 0.48d);
                var i = queue[p];
                for (var dir = 0; dir < 4; dir++)
                {
                    var j = FormNeighbour(i, dir);
                    if (j < 0 || _formAxis[j] == 0 || !SameFormBand(i, j)
                        || !Morphology.CanConnect(i, j, dir)) continue;
                    _formEdges[j] |= BAND_MARGIN;
                }
            }
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Measure internal transition margins", 0.49d);
                if (IsBandMargin(i)) MarginUnits += Morphology.GetCell(i).LandUnits;
            }
        }

        private sealed class EnvelopeHeap
        {
            private readonly double[] _cost;
            private readonly int[] _source, _heap, _position;
            internal int Count { get; private set; }

            internal EnvelopeHeap(double[] cost, int[] source)
            {
                _cost = cost;
                _source = source;
                _heap = new int[cost.Length];
                _position = new int[cost.Length];
            }

            private bool Less(int a, int b)
            {
                if (_cost[a] != _cost[b]) return _cost[a] < _cost[b];
                if (_source[a] != _source[b]) return _source[a] < _source[b];
                return a < b;
            }

            private void Put(int pos, int vertex)
            {
                _heap[pos] = vertex;
                _position[vertex] = pos + 1;
            }

            internal void PushOrDecrease(int vertex)
            {
                var pos = _position[vertex] - 1;
                if (pos < 0) pos = Count++;
                while (pos > 0)
                {
                    var parent = (pos - 1) / 2;
                    if (!Less(vertex, _heap[parent])) break;
                    Put(pos, _heap[parent]);
                    pos = parent;
                }
                Put(pos, vertex);
            }

            internal int Pop()
            {
                var result = _heap[0];
                var last = _heap[--Count];
                _position[result] = 0;
                if (Count == 0) return result;
                var pos = 0;
                while (2 * pos + 1 < Count)
                {
                    var child = 2 * pos + 1;
                    if (child + 1 < Count && Less(_heap[child + 1], _heap[child])) child++;
                    if (!Less(_heap[child], last)) break;
                    Put(pos, _heap[child]);
                    pos = child;
                }
                Put(pos, last);
                return result;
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
            BuildValleyEnvelope();
            MarkValleyBoundaries(queue);
            FitValleyBands(lower, gentle, queue);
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

        private Color32 FormColour(int i)
        {
            var kind = FormAt(i);
            if (kind == ValleyForm.None) return default;
            if ((_formEdges[i] & OUTER_EDGE) != 0) return FORM_OUTLINE;
            if ((_formEdges[i] & BAND_EDGE) != 0) return FORM_BAND;
            if (IsBandMargin(i)) return FORM_MARGIN;
            return kind switch
            {
                ValleyForm.MainFloor => FORM_FLOOR,
                ValleyForm.Shelf => FORM_SHELF,
                ValleyForm.LowerSide => FORM_SIDE,
                ValleyForm.Coastal => FORM_COAST,
                _ => default
            };
        }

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
            var pixels = new Color32[8][];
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
                if ((i & 65535) == 0) Progress("Register valley boundaries", 0.97d);
                if (_formAxis[i] == 0 || (_formEdges[i] & (OUTER_EDGE | BAND_EDGE)) == 0) continue;
                var b = Morphology.GetCell(i);
                var gx = Math.Clamp((int)Math.Round((b.LandX - g.MinX) / g.Spacing), 0, g.Width - 1);
                var gz = Math.Clamp((int)Math.Round((b.LandZ - g.MinZ) / g.Spacing), 0, g.Depth - 1);
                var x = DrainageFields.MapIndex(gx, g.Width, pw);
                var z = DrainageFields.MapIndex(gz, g.Depth, pd);
                var p = z * pw + x;
                if (!Morphology.IsPreviewLand(p) || _formAxis[Morphology.PreviewCell(x, z)] == 0) continue;
                var outer = (_formEdges[i] & OUTER_EDGE) != 0;
                if (outer || !pixels[7][p].Equals(FORM_OUTLINE))
                    pixels[7][p] = outer ? FORM_OUTLINE : FORM_BAND;
            }

            for (var slot = 0; slot < _canonical.Length; slot++)
            {
                if ((slot & 65535) == 0)
                    Progress("Render longitudinal profiles", 0.97d + 0.02d * slot / Math.Max(1, _canonical.Length));
                var index = _canonical[slot];
                var x = DrainageFields.MapIndex(index % g.Width, g.Width, pw);
                var z = DrainageFields.MapIndex(index / g.Width, g.Depth, pd);
                var p = z * pw + x;
                if (Morphology.IsPreviewLand(p)) pixels[7][p] = FORM_AXIS;
                var previous = _profilePreview[p] - 1;
                if (previous >= 0 && _canonical[previous] <= index) continue;
                _profilePreview[p] = slot + 1;
                pixels[0][p] = ElevationColour(_profileTarget[slot]);
            }
            return pixels;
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
