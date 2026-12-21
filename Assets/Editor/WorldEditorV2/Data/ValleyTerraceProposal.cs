using System;
using System.Diagnostics;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    internal sealed class ValleyTerraceProposal
    {
        internal const int VIEW_COUNT = 5;
        internal const float DEFAULT_CUT = 60f, DEFAULT_TRANSITION = 60f;
        internal const int DEFAULT_WIDTH = 256;
        private const int WIDTH_INCREMENT_METRES = 32;
        private const double GENTLE_ADJUSTMENT = 5d;
        private const double FLOOR_GRADE_PERCENT = .5d;
        private const double FLOOR_STEP_METRES = 8d;
        private const int MAX_TRIAL_RELAXATIONS = 8192;
        private const int MAX_PRUNE_PASSES = 16;
        private const double CURVE_LATERAL = 64d, CURVE_STEP = 48d, CURVE_TARGET = 32d;
        private const double CURVE_MIN_DEFICIT = 16d, CURVE_TRACE = 128d, CURVE_REACH = 256d;
        private const double CURVE_MAX_EXTRA_CUT = 16d;
        private const int CURVE_MAX_PROBES = 262144;
        internal enum CurveState : byte { Skipped, NoEvidence, Applied, NoImprovement, WorkLimit }
        internal CurveState CurvatureState { get; private set; }
        internal int CurvatureProbes { get; private set; }
        internal int CurvatureAccepted { get; private set; }
        internal double CurvatureBefore { get; private set; }
        internal double CurvatureAfter { get; private set; }
        internal enum FitReason : byte
        {
            NotCandidate, Protected, MissingEvidence, DatumOrCap,
            InfeasibleGrade, WorkLimit, Narrow, Accepted, AlreadyGentle
        }
        private const byte FLOOR_MASK = 0x03, REASON_MASK = 0x3C;
        private const byte COASTAL_REACH_MASK = 0x40;
        private const int REASON_SHIFT = 2;
        private readonly byte[] _floorReason;
        internal FitReason ReasonAt(int i)
            => (FitReason)((_floorReason[i] & REASON_MASK) >> REASON_SHIFT);
        internal bool PlannedAt(int i) => FloorAt(i) != 0;
        private byte FloorAt(int i) => (byte)(_floorReason[i] & FLOOR_MASK);
        private void SetFloor(int i, byte floor)
            => _floorReason[i] = (byte)((_floorReason[i] & ~FLOOR_MASK) | floor);
        private void SetReason(int i, FitReason reason)
            => _floorReason[i] = (byte)((_floorReason[i] & ~REASON_MASK)
                | ((byte)reason << REASON_SHIFT));
        internal long CandidateUnits { get; private set; }
        internal long CandidateModifiedUnits { get; private set; }
        internal long CandidateGainedUnits { get; private set; }
        internal long WorkLimitUnits { get; private set; }
        private const int REASON_COUNT = (int)FitReason.AlreadyGentle + 1;
        internal long[] ReasonUnits { get; } = new long[REASON_COUNT];
        internal long[] CandidateReasonUnits { get; } = new long[REASON_COUNT];
        internal long PlannedUnits { get; private set; }
        internal long SupportingUnits { get; private set; }
        internal bool FitUnresolved { get; private set; }
        private const double EPSILON = 0.000001d;
        internal static readonly Color32 FLOOR = new(44, 180, 112, 255);
        internal static readonly Color32 EXISTING = new(41, 103, 70, 255);
        internal static readonly Color32 TRANSITION = new(151, 105, 63, 255);
        internal static readonly Color32 HELD = new(104, 79, 133, 255);
        internal static readonly Color32 LOW_GRADE = new(52, 152, 86, 255);
        internal static readonly Color32 MID_GRADE = new(229, 174, 54, 255);
        internal static readonly Color32 HIGH_GRADE = new(150, 73, 51, 255);

        internal enum Form : byte { Water, Held, Unchanged, ExistingFloor, NewFloor, Transition, Limited }
        private const byte WIDTH_MASK = 0x07, FORM_MASK = 0x38;
        private const int FORM_SHIFT = 3;
        private readonly double[] _cut;
        private readonly byte[] _formWidth;
        internal ValleyExpansionPotential Input { get; }
        internal float MaximumCut { get; }
        internal float TransitionPercent { get; }
        internal int MinimumWidth { get; }
        internal long EligibleUnits { get; private set; }
        internal long ModifiedUnits { get; private set; }
        internal long BeforeGentleUnits { get; private set; }
        internal long AfterGentleUnits { get; private set; }
        internal long BeforeWidthUnits { get; private set; }
        internal long AfterWidthUnits { get; private set; }
        internal long GainedWidthUnits { get; private set; }
        internal long LostWidthUnits { get; private set; }
        internal long LargestBeforeUnits { get; private set; }
        internal long LargestAfterUnits { get; private set; }
        internal int BeforeRegions { get; private set; }
        internal int AfterRegions { get; private set; }
        internal double CutVolume { get; private set; }
        internal double LargestCut { get; private set; }
        internal double MinHeight { get; private set; } = double.PositiveInfinity;
        internal double MaxHeight { get; private set; } = double.NegativeInfinity;
        internal double Seconds { get; private set; }
        internal long ResultBytes => 10L * _cut.LongLength;
        internal double CutAt(int i) => _cut[i];
        internal double NativeCutCapAt(int i)
        {
            if (_cut[i] <= 0d) return 0d;
            var grade = GradeAt(i, false);
            return double.IsFinite(grade) && grade <= Input.GradePercent / 100d + EPSILON
                ? Math.Min(MaximumCut, GENTLE_ADJUSTMENT) : MaximumCut;
        }
        internal double HeightAt(int i) => Input.Input.Morphology.GetCell(i).MeanHeight - _cut[i];
        internal Form FormAt(int i)
            => (Form)((_formWidth[i] & FORM_MASK) >> FORM_SHIFT);
        internal bool WidthBeforeAt(int i) => (WidthBitsAt(i) & 1) != 0;
        internal bool WidthAfterAt(int i) => (WidthBitsAt(i) & 2) != 0;
        private byte WidthBitsAt(int i) => (byte)(_formWidth[i] & WIDTH_MASK);
        private void SetWidthBits(int i, byte bits)
            => _formWidth[i] = (byte)((_formWidth[i] & ~WIDTH_MASK) | bits);
        private void SetForm(int i, Form form)
            => _formWidth[i] = (byte)((_formWidth[i] & ~FORM_MASK) | ((byte)form << FORM_SHIFT));

        private ValleyTerraceProposal(ValleyExpansionPotential input,
            float maximumCut, float transitionPercent, int minimumWidth, bool buildCoastalReach = true)
        {
            Input = input;
            MaximumCut = maximumCut;
            TransitionPercent = transitionPercent;
            MinimumWidth = minimumWidth;
            var m = input.Input.Morphology;
            var n = checked(m.Width * m.Depth);
            _cut = new double[n];
            _floorReason = new byte[n];
            _formWidth = new byte[n];
            if (buildCoastalReach) BuildCoastalReach();
        }

        internal long CoastalTargetUnits { get; private set; }
        internal long CoastalReachUnits { get; private set; }
        internal long CoastalProtectedUnits { get; private set; }
        internal long CoastalBeforeGentleUnits { get; private set; }
        internal long CoastalAfterGentleUnits { get; private set; }
        internal long CoastalNewGentleUnits { get; private set; }
        internal long CoastalModifiedUnits { get; private set; }
        internal long CoastalPlannedUnits { get; private set; }
        internal long[] CoastalReasonUnits { get; } = new long[REASON_COUNT];

        private void MeasureCoastal()
        {
            var m = Input.Input.Morphology;
            var goal = Input.GradePercent / 100d + EPSILON;
            for (var i = 0; i < _cut.Length; i++)
            {
                if ((i & 65535) == 0) Progress("Measure coastal shelf evidence", .90d);
                if (!Input.Input.Coast.GentleTargetAt(i)) continue;
                var b = m.GetCell(i); var units = b.LandUnits;
                CoastalTargetUnits += units;
                if (CoastalReachAt(i)) CoastalReachUnits += units;
                if (Input.ProtectionAt(i) != ValleyExpansionPotential.Protection.None) CoastalProtectedUnits += units;
                if (_cut[i] > .001d) CoastalModifiedUnits += units;
                if (CoastalPlannedAt(i)) CoastalPlannedUnits += units;
                CoastalReasonUnits[(int)ReasonAt(i)] += units;
                if (b.IsMixed || !b.HasConnectedLand || units == 0) continue;
                var before = GradeAt(i, false); var after = GradeAt(i, true);
                var wasGentle = double.IsFinite(before) && before <= goal;
                var isGentle = double.IsFinite(after) && after <= goal;
                if (wasGentle) CoastalBeforeGentleUnits += units;
                if (isGentle) CoastalAfterGentleUnits += units;
                if (isGentle && !wasGentle) CoastalNewGentleUnits += units;
            }
        }

        internal void WriteCheckpoint(BinaryWriter writer, Color32[][] pixels)
        {
            writer.Write(MaximumCut); writer.Write(TransitionPercent); writer.Write(MinimumWidth);
            var m = Input.Input.Morphology;
            writer.Write(m.Width); writer.Write(m.Depth);
            WorldPipelineCheckpoints.WritePlane(writer, _cut);
            WorldPipelineCheckpoints.WritePlane(writer, _formWidth);
            WorldPipelineCheckpoints.WritePlane(writer, _floorReason);
            WorldPipelineCheckpoints.WritePlane(writer, ReasonUnits);
            WorldPipelineCheckpoints.WritePlane(writer, CandidateReasonUnits);
            writer.Write(PlannedUnits); writer.Write(SupportingUnits);
            writer.Write(FitUnresolved);
            writer.Write(CandidateUnits);
            writer.Write(CandidateModifiedUnits);
            writer.Write(CandidateGainedUnits);
            writer.Write(WorkLimitUnits);
            writer.Write(EligibleUnits);
            writer.Write(ModifiedUnits);
            writer.Write(BeforeGentleUnits);
            writer.Write(AfterGentleUnits);
            writer.Write(BeforeWidthUnits);
            writer.Write(AfterWidthUnits);
            writer.Write(GainedWidthUnits);
            writer.Write(LostWidthUnits);
            writer.Write(LargestBeforeUnits);
            writer.Write(LargestAfterUnits);
            writer.Write(BeforeRegions);
            writer.Write(AfterRegions);
            writer.Write(CutVolume);
            writer.Write(LargestCut);
            writer.Write(MinHeight);
            writer.Write(MaxHeight);
            writer.Write(Seconds);
            writer.Write((byte)CurvatureState); writer.Write(CurvatureProbes); writer.Write(CurvatureAccepted);
            writer.Write(CurvatureBefore); writer.Write(CurvatureAfter);
            var g = m.Input.Grid;
            WorldPipelineCheckpoints.WritePreviews(writer, pixels, g.PreviewWidth, g.PreviewDepth);
        }

        internal static ValleyTerraceProposal ReadCheckpoint(ValleyExpansionPotential input, BinaryReader reader, out Color32[][] pixels)
        {
            var cap = reader.ReadSingle(); var transition = reader.ReadSingle(); var width = reader.ReadInt32();
            var m = input.Input.Morphology;
            if (!float.IsFinite(cap) || cap < 0f || cap > 2000f || !float.IsFinite(transition)
                || transition < input.GradePercent || transition > 100f
                || width < WIDTH_INCREMENT_METRES || width > 1024
                || width % WIDTH_INCREMENT_METRES != 0
                || reader.ReadInt32() != m.Width || reader.ReadInt32() != m.Depth)
                throw new InvalidDataException("Invalid terrace checkpoint settings or dimensions.");
            var result = new ValleyTerraceProposal(input, cap, transition, width, false);
            WorldPipelineCheckpoints.ReadPlane(reader, result._cut);
            WorldPipelineCheckpoints.ReadPlane(reader, result._formWidth);
            WorldPipelineCheckpoints.ReadPlane(reader, result._floorReason);
            for (var i = 0; i < result._floorReason.Length; i++)
            {
                var packed = result._floorReason[i];
                if ((packed & 0x80) != 0)
                    throw new InvalidDataException("Invalid terrace checkpoint cell.");
                result._floorReason[i] = (byte)((packed & ~COASTAL_REACH_MASK)
                    | ((packed & COASTAL_REACH_MASK) << 1));
            }
            result.BuildCoastalReach();
            for (var i = 0; i < result._floorReason.Length; i++)
            {
                var packed = result._floorReason[i];
                if (((packed & COASTAL_REACH_MASK) != 0) != ((packed & 0x80) != 0))
                    throw new InvalidDataException("Invalid terrace checkpoint cell.");
                result._floorReason[i] = (byte)(packed & 0x7F);
            }
            WorldPipelineCheckpoints.ReadPlane(reader, result.ReasonUnits);
            WorldPipelineCheckpoints.ReadPlane(reader, result.CandidateReasonUnits);
            result.PlannedUnits = reader.ReadInt64(); result.SupportingUnits = reader.ReadInt64();
            result.FitUnresolved = reader.ReadBoolean();
            result.CandidateUnits = reader.ReadInt64();
            result.CandidateModifiedUnits = reader.ReadInt64();
            result.CandidateGainedUnits = reader.ReadInt64();
            result.WorkLimitUnits = reader.ReadInt64();
            result.EligibleUnits = reader.ReadInt64();
            result.ModifiedUnits = reader.ReadInt64();
            result.BeforeGentleUnits = reader.ReadInt64();
            result.AfterGentleUnits = reader.ReadInt64();
            result.BeforeWidthUnits = reader.ReadInt64();
            result.AfterWidthUnits = reader.ReadInt64();
            result.GainedWidthUnits = reader.ReadInt64();
            result.LostWidthUnits = reader.ReadInt64();
            result.LargestBeforeUnits = reader.ReadInt64();
            result.LargestAfterUnits = reader.ReadInt64();
            result.BeforeRegions = reader.ReadInt32();
            result.AfterRegions = reader.ReadInt32();
            result.CutVolume = reader.ReadDouble();
            result.LargestCut = reader.ReadDouble();
            result.MinHeight = reader.ReadDouble();
            result.MaxHeight = reader.ReadDouble();
            result.Seconds = reader.ReadDouble();
            result.CurvatureState = (CurveState)reader.ReadByte();
            result.CurvatureProbes = reader.ReadInt32(); result.CurvatureAccepted = reader.ReadInt32();
            result.CurvatureBefore = reader.ReadDouble(); result.CurvatureAfter = reader.ReadDouble();
            if ((byte)result.CurvatureState > (byte)CurveState.WorkLimit || result.CurvatureProbes < 0
                || result.CurvatureProbes > CURVE_MAX_PROBES || result.CurvatureAccepted < 0
                || result.CurvatureAccepted > result.CurvatureProbes
                || !double.IsFinite(result.CurvatureBefore) || !double.IsFinite(result.CurvatureAfter)
                || result.CurvatureBefore < 0d || result.CurvatureAfter < 0d
                || result.CurvatureAfter > result.CurvatureBefore
                || (result.CurvatureState == CurveState.Applied
                    ? result.CurvatureAccepted == 0 || result.CurvatureAfter >= result.CurvatureBefore
                    : result.CurvatureAccepted != 0 || result.CurvatureAfter != result.CurvatureBefore)
                || result.CurvatureProbes == 0 && (result.CurvatureBefore != 0d || result.CurvatureAfter != 0d))
                throw new InvalidDataException("Invalid terrace curvature diagnostics.");
            var gentle = new byte[result._cut.Length];
            var reasons = new long[REASON_COUNT]; var candidateReasons = new long[REASON_COUNT];
            long candidates = 0, modified = 0, candidateModified = 0, candidateGained = 0;
            long beforeWidth = 0, afterWidth = 0, gained = 0, lost = 0, planned = 0, supporting = 0;
            for (var i = 0; i < result._cut.Length; i++)
            {
                if ((i & 65535) == 0) Progress("Validate restored terrace cells", .90d);
                var cut = result._cut[i];
                if (!double.IsFinite(cut) || cut < 0d || cut > cap + EPSILON
                    || (result._formWidth[i] & 0xC0) != 0
                    || ((result._formWidth[i] & FORM_MASK) >> FORM_SHIFT) > (byte)Form.Limited
                    || result.WidthBitsAt(i) > 3
                    || (result._floorReason[i] & 0x80) != 0
                    || ((result._floorReason[i] & REASON_MASK) >> REASON_SHIFT) > (byte)FitReason.AlreadyGentle
                    || result.FloorAt(i) > COAST_FLOOR
                    || result.FormAt(i) == Form.Held && cut != 0d
                    || result.WidthBeforeAt(i) && !result.WidthAfterAt(i)
                    || result.FloorAt(i) == VALLEY_FLOOR && !result.WidthAfterAt(i)
                    || result.PlannedAt(i) && result.ReasonAt(i) != FitReason.Accepted
                    || result.CoastalPlannedAt(i) && !result.CoastalReachAt(i))
                    throw new InvalidDataException("Invalid terrace checkpoint cell.");
                var originalGrade = result.GradeAt(i, false);
                if (double.IsFinite(originalGrade) && originalGrade <= input.GradePercent / 100d + EPSILON)
                {
                    gentle[i] = 1;
                    var proposedGrade = result.GradeAt(i, true);
                    if (!double.IsFinite(proposedGrade) || proposedGrade > input.GradePercent / 100d + EPSILON
                        || cut > GENTLE_ADJUSTMENT + EPSILON)
                        throw new InvalidDataException("Original gentle terrain was not preserved in terrace checkpoint.");
                }
                if (result.CoastalPlannedAt(i))
                {
                    var grade = result.GradeAt(i, true);
                    if (!double.IsFinite(grade) || grade > input.GradePercent / 100d + EPSILON)
                        throw new InvalidDataException("Invalid coastal shelf grade.");
                }
                if (result.WidthAfterAt(i))
                {
                    var grade = result.GradeAt(i, true);
                    if (!double.IsFinite(grade) || grade > input.GradePercent / 100d + EPSILON)
                        throw new InvalidDataException("Invalid terrace checkpoint grade.");
                }
                if (input.ProtectionAt(i) != ValleyExpansionPotential.Protection.None && cut != 0d)
                    throw new InvalidDataException("Protected terrain changed in terrace checkpoint.");
                var units = m.GetCell(i).LandUnits;
                reasons[(int)result.ReasonAt(i)] += units;
                if (result.WidthBeforeAt(i)) beforeWidth += units;
                if (result.WidthAfterAt(i)) afterWidth += units;
                if (result.WidthAfterAt(i) && !result.WidthBeforeAt(i)) gained += units;
                if (result.WidthBeforeAt(i) && !result.WidthAfterAt(i)) lost += units;
                if (cut > .001d) modified += units;
                if (result.PlannedAt(i)) planned += units;
                else if (cut > .001d) supporting += units;
                var kind = input.ClassAt(i);
                if (kind == ValleyExpansionPotential.Classification.Candidate || kind == ValleyExpansionPotential.Classification.Priority)
                {
                    candidates += units; candidateReasons[(int)result.ReasonAt(i)] += units;
                    if (cut > .001d) candidateModified += units;
                    if (result.WidthAfterAt(i) && !result.WidthBeforeAt(i)) candidateGained += units;
                }
                if (cut > 0d)
                {
                    var cell = m.GetCell(i);
                    if (!result.CanEdit(i, cell)
                        || cell.MeanHeight - cut < result.LowerBoundAt(i, cell.MeanHeight, gentle[i] != 0) - EPSILON)
                        throw new InvalidDataException("Invalid terrace checkpoint terrain cut.");
                }
            }
            for (var i = 0; i < reasons.Length; i++)
                if (reasons[i] != result.ReasonUnits[i] || candidateReasons[i] != result.CandidateReasonUnits[i])
                    throw new InvalidDataException("Invalid terrace checkpoint reason accounting.");
            if (candidates != result.CandidateUnits || modified != result.ModifiedUnits
                || candidateModified != result.CandidateModifiedUnits || candidateGained != result.CandidateGainedUnits
                || beforeWidth != result.BeforeWidthUnits || afterWidth != result.AfterWidthUnits
                || gained != result.GainedWidthUnits || lost != result.LostWidthUnits || lost != 0
                || planned != result.PlannedUnits || supporting != result.SupportingUnits
                || result.WorkLimitUnits != reasons[(int)FitReason.WorkLimit])
                throw new InvalidDataException("Invalid terrace checkpoint area accounting.");
            for (var i = 0; i < result._cut.Length; i++)
            {
                if ((i & 65535) == 0) Progress("Validate restored terrace faces", .95d);
                var a = m.GetCell(i);
                if (!a.HasConnectedLand || !float.IsFinite(a.MeanHeight)) continue;
                for (var dir = 0; dir < 2; dir++)
                {
                    var j = result.Neighbour(i, dir);
                    if (!result.Face(i, j, dir)) continue;
                    var b = m.GetCell(j);
                    if (!float.IsFinite(b.MeanHeight)) continue;
                    var difference = (double)b.MeanHeight - a.MeanHeight;
                    var limit = result.Limit(i, j, difference, Distance(a, b), gentle);
                    if (Math.Abs(difference + result._cut[i] - result._cut[j]) > limit + EPSILON)
                        throw new InvalidDataException("Invalid terrace checkpoint connected-face constraint.");
                }
            }
            var g = m.Input.Grid;
            result.MeasureCoastal();
            pixels = WorldPipelineCheckpoints.ReadPreviews(reader, g.PreviewWidth, g.PreviewDepth, VIEW_COUNT);
            return result;
        }

        internal static long EstimatedWorkingBytes(ValleyExpansionPotential input)
        {
            var m = input.Input.Morphology;
            var g = m.Input.Grid;
            // Conservative geometric-fit bound, including retained proposal,
            // queues, heaps, width work, coarse previews and allocation margin.
            return checked(236L * m.Width * m.Depth + g.SampleCount
                + 64L * g.PreviewWidth * g.PreviewDepth + 64L * 1024L * 1024L + 128L * 1024L * 1024L);
        }

        private static void Progress(string message, double fraction)
        {
            if (EditorUtility.DisplayCancelableProgressBar("Terraced surface proposal",
                    message, Mathf.Clamp01((float)fraction)))
                throw new OperationCanceledException("Terrace proposal canceled.");
        }

        private int Neighbour(int i, int direction)
        {
            var m = Input.Input.Morphology;
            var w = m.Width;
            return direction switch
            {
                0 => i % w + 1 < w ? i + 1 : -1,
                1 => i / w + 1 < m.Depth ? i + w : -1,
                2 => i % w > 0 ? i - 1 : -1,
                _ => i / w > 0 ? i - w : -1
            };
        }

        private bool Face(int i, int j, int dir)
            => j >= 0 && Input.Input.Morphology.CanConnect(i, j, dir);

        private static double Distance(TerrainMorphology.Cell a, TerrainMorphology.Cell b)
        {
            var dx = a.LandX - b.LandX;
            var dz = a.LandZ - b.LandZ;
            return Math.Sqrt(dx * dx + dz * dz);
        }

        private double Limit(int i, int j, double d, double distance, byte[] gentle)
        {
            if (!double.IsFinite(distance) || distance <= 0d) return Math.Abs(d);
            var goal = Input.GradePercent / 100d * distance;
            var floorI = FloorAt(i);
            var floorJ = FloorAt(j);
            if (floorI == VALLEY_FLOOR && floorJ == VALLEY_FLOOR)
                return FLOOR_GRADE_PERCENT / 100d * distance;
            if (floorI == COAST_FLOOR || floorJ == COAST_FLOOR) return goal;
            if ((gentle[i] | gentle[j]) != 0) return Math.Max(Math.Abs(d), goal);
            return Math.Max(Math.Abs(d), TransitionPercent / 100d * distance);
        }

        private void CloseEnvelope(double[] keys, float[] original, byte[] gentle,
            string message, double progress)
        {
            var m = Input.Input.Morphology;
            var heap = new CutHeap(keys, new int[keys.Length], progress);
            var n = keys.Length;
            while (heap.Count > 0)
            {
                if ((heap.Count & 65535) == 0) Progress(message, progress);
                var i = heap.Pop();
                if (!double.IsFinite(keys[i])) break;
                var a = m.GetCell(i);
                for (var dir = 0; dir < 4; dir++)
                {
                    var j = Neighbour(i, dir);
                    if (!Face(i, j, dir) || !double.IsFinite(original[j])) continue;
                    var b = m.GetCell(j);
                    heap.Decrease(j, keys[i] + Limit(i,j,(double)original[j]-original[i],Distance(a,b),gentle));
                }
            }
        }

        private FitReason TryFloor(int k, float[] original, double[] envelope, byte[] gentle,
            int[] stamp, byte[] queued, int generation, System.Collections.Generic.Queue<int> queue,
            System.Collections.Generic.List<int> changed, System.Collections.Generic.List<double> saved,
            ref long totalWork, long workLimit)
        {
            var m = Input.Input.Morphology;
            var work = 0;
            var failure = FitReason.Accepted;
            SetFloor(k, CoastalReachAt(k) ? COAST_FLOOR : VALLEY_FLOOR);
            var stepFloor = original[k] - FLOOR_STEP_METRES;
            if (stepFloor > envelope[k])
            {
                if (stamp[k] != generation) { stamp[k] = generation; changed.Add(k); saved.Add(envelope[k]); }
                envelope[k] = stepFloor;
            }
            void Enqueue(int i)
            {
                if (queued[i] != 0) return;
                queued[i] = 1; queue.Enqueue(i);
            }
            Enqueue(k);
            for (var dir = 0; dir < 4; dir++)
            {
                var j = Neighbour(k, dir);
                if (Face(k,j,dir) && double.IsFinite(original[j])) Enqueue(j);
            }
            while (queue.Count != 0 && failure == FitReason.Accepted)
            {
                var i = queue.Dequeue(); queued[i] = 0;
                var a = m.GetCell(i);
                for (var dir = 0; dir < 4; dir++)
                {
                    var j = Neighbour(i,dir);
                    if (!Face(i,j,dir) || !double.IsFinite(original[j])) continue;
                    if (++work > MAX_TRIAL_RELAXATIONS || ++totalWork > workLimit)
                    { failure = FitReason.WorkLimit; break; }
                    if ((totalWork & 4095) == 0) Progress("Fit connected gentle surfaces", .40d);
                    var b = m.GetCell(j);
                    var next = envelope[i] - Limit(i,j,(double)original[j]-original[i],Distance(a,b),gentle);
                    if (next <= envelope[j] + 1e-10d) continue;
                    if (next > original[j] + 1e-9d)
                    { failure = FitReason.InfeasibleGrade; break; }
                    if (stamp[j] != generation)
                    {
                        stamp[j] = generation; changed.Add(j); saved.Add(envelope[j]);
                    }
                    envelope[j] = next; Enqueue(j);
                }
            }
            if (failure != FitReason.Accepted)
            {
                for (var p = 0; p < changed.Count; p++) envelope[changed[p]] = saved[p];
                SetFloor(k, 0);
            }
            while (queue.Count != 0) queued[queue.Dequeue()] = 0;
            changed.Clear(); saved.Clear();
            return failure;
        }

        private bool AtAuthoringDivide(int i)
        {
            var t = Input.Input;
            for (var dir = 0; dir < 4; dir++)
            {
                var j = Neighbour(i, dir);
                if (Face(i, j, dir) && t.WatershedAt(i) != t.WatershedAt(j))
                    return true;
            }
            return false;
        }

        private const byte VALLEY_FLOOR = 1, COAST_FLOOR = 2;
        internal bool CoastalReachAt(int i) => (_floorReason[i] & COASTAL_REACH_MASK) != 0;
        private void SetCoastalReach(int i) => _floorReason[i] |= COASTAL_REACH_MASK;
        internal bool CoastalPlannedAt(int i) => FloorAt(i) == COAST_FLOOR;
        private bool IsShore(int i)
        {
            var t = Input.Input;
            return t.Coast.GetCell(i).Frontage
                || float.IsFinite(t.Morphology.InlandShoreHeightAt(i));
        }
        private bool CoastFace(int i, int j, int dir)
        {
            var t = Input.Input;
            if (!Face(i, j, dir) || !t.Coast.GentleTargetAt(i)
                || t.Coast.TargetKindAt(i) != t.Coast.TargetKindAt(j)
                || (t.RidgeAt(i) & (1 << dir)) != 0
                || (t.RidgeAt(j) & (1 << ((dir + 2) % 4))) != 0
                || t.WatershedAt(i) == 0 || t.WatershedAt(j) == 0) return false;
            return t.WatershedAt(i) == t.WatershedAt(j)
                || t.IsCoastalFringe(i) || t.IsCoastalFringe(j);
        }
        private bool CoastalDivide(int i)
        {
            var t = Input.Input;
            for (var dir = 0; dir < 4; dir++)
            {
                var j = Neighbour(i, dir);
                if (!Face(i, j, dir) || t.WatershedAt(i) == t.WatershedAt(j)) continue;
                if (!CoastFace(i, j, dir)) return true;
            }
            return false;
        }
        private void BuildCoastalReach()
        {
            var t = Input.Input; var m = t.Morphology;
            var n = _cut.Length;
            var queue = new System.Collections.Generic.Queue<int>(Math.Min(n, 4096));
            bool Admitted(int i)
            {
                var b = m.GetCell(i);
                return t.Coast.GentleTargetAt(i) && b.LandUnits != 0
                    && b.HasConnectedLand && float.IsFinite(b.MeanHeight)
                    && float.IsFinite(t.Coast.TargetDatumAt(i))
                    && Input.ProtectionAt(i) == ValleyExpansionPotential.Protection.None
                    && t.WatershedAt(i) != 0;
            }
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Register coastal shelf origins", .01d);
                if (!IsShore(i) || !Admitted(i)) continue;
                SetCoastalReach(i); queue.Enqueue(i);
            }
            var head = 0;
            while (queue.Count > 0)
            {
                if ((head & 65535) == 0) Progress("Connect coastal shelf domains", .03d);
                var i = queue.Dequeue();
                head++;
                for (var dir = 0; dir < 4; dir++)
                {
                    var j = Neighbour(i, dir);
                    if (!CoastFace(i, j, dir) || CoastalReachAt(j)
                        || !Admitted(j) || m.GetCell(j).IsMixed || CoastalDivide(j)) continue;
                    SetCoastalReach(j); queue.Enqueue(j);
                }
            }
        }

        private bool CanEdit(int i, TerrainMorphology.Cell b)
        {
            if (!b.HasConnectedLand || b.IsMixed || !float.IsFinite(b.MeanHeight)
                || Input.ProtectionAt(i) != ValleyExpansionPotential.Protection.None
                || Input.Input.WatershedAt(i) == 0) return false;
            if (CoastalReachAt(i)) return !CoastalDivide(i);
            var kind = Input.ClassAt(i);
            return !IsShore(i) && !AtAuthoringDivide(i)
                && (kind == ValleyExpansionPotential.Classification.Interior
                    || kind == ValleyExpansionPotential.Classification.Candidate
                    || kind == ValleyExpansionPotential.Classification.Priority
                    || kind == ValleyExpansionPotential.Classification.Gentle);
        }
        internal double DatumAt(int i)
        {
            var c = Input.Input.Coast;
            var datum = (double)c.Coast.Applied.Sea;
            var inland = c.InlandDatumAt(i);
            if (float.IsFinite(inland)) datum = Math.Max(datum, inland);
            if (CoastalReachAt(i) && c.TargetKindAt(i) == CoastalMorphology.INLAND_TARGET)
                datum = Math.Max(datum, c.TargetDatumAt(i));
            return datum;
        }
        private double LowerBoundAt(int i, double original, bool gentle)
        {
            var cap = gentle ? Math.Min(MaximumCut, GENTLE_ADJUSTMENT) : MaximumCut;
            return Math.Max(original - cap, Math.Min(original, DatumAt(i)));
        }

        private bool RegionFace(int i, int j, int dir)
        {
            var t = Input.Input;
            return Face(i, j, dir) && t.WatershedAt(i) != 0
                && t.WatershedAt(i) == t.WatershedAt(j) && (t.RidgeAt(i) & (1 << dir)) == 0;
        }

        private readonly struct CurveProbe
        {
            internal readonly int Index;
            internal readonly double UpX, UpZ, BeforeDeficit, Score;
            internal CurveProbe(int index, double upX, double upZ, double deficit, double score)
            { Index = index; UpX = upX; UpZ = upZ; BeforeDeficit = deficit; Score = score; }
        }

        private byte[] ReadCurveDirections()
        {
            var m = Input.Input.Morphology; var g = m.Input.Grid;
            var result = new byte[checked((int)g.SampleCount)];
            var block = ResampledHeightfields.BLOCK_SIZE;
            for (var bz = 0; bz < g.BlocksZ; bz++)
            for (var bx = 0; bx < g.BlocksX; bx++)
            {
                Progress("Read existing drainage directions for terrace faces", .82d);
                var sx = bx * block; var sz = bz * block;
                var bw = Math.Min(block, g.Width - sx); var bd = Math.Min(block, g.Depth - sz);
                var data = m.Input.After.ReadDirectionBlock(bx, bz);
                for (var z = 0; z < bd; z++)
                    Array.Copy(data, z * bw, result, (sz + z) * g.Width + sx, bw);
            }
            return result;
        }

        private int CurveAnalysisCell(int native)
        {
            var m = Input.Input.Morphology; var g = m.Input.Grid;
            var k = m.CellSize / g.Spacing;
            return Math.Min(m.Depth - 1, native / g.Width / k) * m.Width
                + Math.Min(m.Width - 1, native % g.Width / k);
        }

        private bool CurveReference(int r, byte[] direction, int watershed)
        {
            if (r < 0 || r >= direction.Length || direction[r] >= 8) return false;
            var t = Input.Input; var cell = CurveAnalysisCell(r);
            return t.WatershedAt(cell) == watershed && watershed != 0
                && (t.IsPrimaryFloor(cell) || t.IsTributaryFloor(cell));
        }

        private bool CurveStep(int current, byte[] direction, int watershed, out int next, out double distance)
        {
            var g = Input.Input.Morphology.Input.Grid;
            next = -1; distance = 0d;
            if (direction[current] >= 8) return false;
            var receiver = DrainageFields.Receiver(current, direction[current], g.Width);
            if (receiver < 0 || receiver >= direction.Length) return false;
            var dx = receiver % g.Width - current % g.Width;
            var dz = receiver / g.Width - current / g.Width;
            if (Math.Abs(dx) > 1 || Math.Abs(dz) > 1 || Input.Input.WatershedAt(CurveAnalysisCell(receiver)) != watershed)
                return false;
            next = receiver; distance = g.Spacing * Math.Sqrt(dx * dx + dz * dz);
            return true;
        }

        private bool TryCurveUpstream(int i, byte[] direction, out double ux, out double uz)
        {
            ux = uz = 0d;
            var t = Input.Input; var m = t.Morphology; var g = m.Input.Grid; var b = m.GetCell(i);
            var watershed = t.WatershedAt(i); var r = t.ReferenceAt(i);
            if (CoastalReachAt(i) || t.Coast.GentleTargetAt(i) || t.IsCoastalFringe(i)
                || !float.IsFinite(t.ValleyPositionAt(i)) || t.RawCatchmentAt(i) == 0
                || b.IsMixed || !b.HasConnectedLand || !CurveReference(r, direction, watershed)) return false;
            var current = r; var length = 0d;
            var limit = (int)Math.Ceiling(CURVE_TRACE / g.Spacing) + 1;
            for (var step = 0; length < CURVE_TRACE && step < limit; step++)
            {
                if (!CurveStep(current, direction, watershed, out var next, out var distance)) return false;
                current = next; length += distance;
            }
            if (length < CURVE_TRACE) return false;
            var dx = (r % g.Width - current % g.Width) * (double)g.Spacing;
            var dz = (r / g.Width - current / g.Width) * (double)g.Spacing;
            var displacement = Math.Sqrt(dx * dx + dz * dz);
            if (displacement < .75d * length) return false;
            var start = m.GetCell(CurveAnalysisCell(r)); var end = m.GetCell(CurveAnalysisCell(current));
            if (!float.IsFinite(start.MeanHeight) || !float.IsFinite(end.MeanHeight)
                || start.MeanHeight - end.MeanHeight < .5d) return false;
            ux = dx / displacement; uz = dz / displacement;
            dx = b.LandX - (g.MinX + r % g.Width * (double)g.Spacing);
            dz = b.LandZ - (g.MinZ + r / g.Width * (double)g.Spacing);
            return dx * dx + dz * dz <= 192d * 192d && Math.Abs(dx * uz - dz * ux) <= 96d;
        }

        private bool CurveSameReach(int a, int b, byte[] direction)
        {
            if (a < 0 || b < 0 || a >= direction.Length || b >= direction.Length
                || direction[a] >= 8 || direction[b] >= 8) return false;
            var t = Input.Input; var region = t.WatershedAt(CurveAnalysisCell(a));
            if (region == 0 || t.WatershedAt(CurveAnalysisCell(b)) != region) return false;
            if (a == b) return true;
            var spacing = t.Morphology.Input.Grid.Spacing;
            var limit = (int)Math.Ceiling(CURVE_REACH / spacing) + 1;
            bool Reaches(int start, int target)
            {
                var current = start; var length = 0d;
                for (var step = 0; step < limit; step++)
                {
                    if (!CurveStep(current, direction, region, out var next, out var distance)) return false;
                    length += distance;
                    if (length > CURVE_REACH) return false;
                    if (next == target) return true;
                    current = next;
                }
                return false;
            }
            return Reaches(a, b) || Reaches(b, a);
        }

        private bool CurveCell(int i, int region)
        {
            var t = Input.Input; var b = t.Morphology.GetCell(i);
            return region != 0 && t.WatershedAt(i) == region && b.HasConnectedLand && !b.IsMixed
                && b.LandUnits != 0 && float.IsFinite(b.MeanHeight) && !t.IsCoastalFringe(i)
                && !CoastalReachAt(i) && !t.Coast.GentleTargetAt(i);
        }

        private bool CurveRectangle(int a, int b, int region)
        {
            var w = Input.Input.Morphology.Width;
            var minX = Math.Min(a % w, b % w); var maxX = Math.Max(a % w, b % w);
            var minZ = Math.Min(a / w, b / w); var maxZ = Math.Max(a / w, b / w);
            for (var z = minZ; z <= maxZ; z++)
            for (var x = minX; x <= maxX; x++)
            {
                var i = z * w + x;
                if (!CurveCell(i, region)) return false;
                if (x < maxX && (!RegionFace(i, i + 1, 0) || !RegionFace(i + 1, i, 2))) return false;
                if (z < maxZ && (!RegionFace(i, i + w, 1) || !RegionFace(i + w, i, 3))) return false;
            }
            return true;
        }

        private static bool CurveLane(ReadOnlySpan<int> samples, byte[] mask, out double s, out int inside, out int outside)
        {
            s = 0d; inside = outside = -1;
            if (mask[samples[0]] == 0 || mask[samples[4]] != 0) return false;
            var last = 0;
            while (last + 1 < 5 && mask[samples[last + 1]] != 0) last++;
            for (var p = last + 1; p < 5; p++) if (mask[samples[p]] != 0) return false;
            inside = samples[last]; outside = samples[last + 1];
            s = (last - 2 + .5d) * CURVE_STEP;
            return true;
        }

        private bool TryCurveDeficit(int i, double ux, double uz, byte[] mask, Span<int> frontier, out double deficit)
        {
            deficit = 0d;
            var t = Input.Input; var m = t.Morphology; var g = m.Input.Grid;
            var anchor = m.GetCell(i); var region = t.WatershedAt(i);
            Span<int> samples = stackalloc int[15];
            for (var lane = 0; lane < 3; lane++)
            for (var p = 0; p < 5; p++)
            {
                var x = (int)Math.Floor((anchor.LandX - (lane - 1) * CURVE_LATERAL * uz
                    + (p - 2) * CURVE_STEP * ux - g.MinX) / m.CellSize);
                var z = (int)Math.Floor((anchor.LandZ + (lane - 1) * CURVE_LATERAL * ux
                    + (p - 2) * CURVE_STEP * uz - g.MinZ) / m.CellSize);
                if (x < 0 || z < 0 || x >= m.Width || z >= m.Depth) return false;
                var index = z * m.Width + x; var offset = lane * 5 + p;
                if (!CurveCell(index, region)) return false;
                for (var k = 0; k < offset; k++) if (samples[k] == index) return false;
                samples[offset] = index;
            }
            if (samples[7] != i) return false;
            for (var lane = 0; lane < 3; lane++)
            for (var p = 0; p < 5; p++)
            {
                var k = lane * 5 + p;
                if (p < 4 && !CurveRectangle(samples[k], samples[k + 1], region)) return false;
                if (lane < 2 && !CurveRectangle(samples[k], samples[k + 5], region)) return false;
            }
            Span<double> s = stackalloc double[3];
            for (var lane = 0; lane < 3; lane++)
                if (!CurveLane(samples.Slice(lane * 5, 5), mask, out s[lane], out frontier[lane * 2], out frontier[lane * 2 + 1])) return false;
            deficit = Math.Max(0d, CURVE_TARGET - (s[1] - (s[0] + s[2]) * .5d));
            return true;
        }

        private void ShapeUpstreamFaces(float[] original, double[] lower, byte[] gentle, byte[] candidate,
            Action<double[]> refit, Action measureAfter)
        {
            var t = Input.Input; var m = t.Morphology; var n = _cut.Length;
            var mask = new byte[n];
            for (var i = 0; i < n; i++) if ((WidthBitsAt(i) & 6) == 6) mask[i] = 1;
            var direction = ReadCurveDirections();
            var probes = new System.Collections.Generic.List<CurveProbe>();
            Span<int> frontier = stackalloc int[6];
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Measure upstream terrace fronts", .82d);
                if (candidate[i] == 0 || FloorAt(i) != 0 || mask[i] != 0 || CoastalReachAt(i)) continue;
                var hasNeighbour = false;
                for (var dir = 0; dir < 4; dir++)
                {
                    var j = Neighbour(i, dir);
                    if (RegionFace(i, j, dir) && mask[j] != 0) { hasNeighbour = true; break; }
                }
                if (!hasNeighbour) continue;
                var neighbour = -1; var bestDot = double.NegativeInfinity;
                if (!TryCurveUpstream(i, direction, out var ux, out var uz)) continue;
                var cell = m.GetCell(i);
                for (var dir = 0; dir < 4; dir++)
                {
                    var j = Neighbour(i, dir);
                    if (!RegionFace(i, j, dir) || !RegionFace(j, i, (dir + 2) % 4) || mask[j] == 0) continue;
                    var b = m.GetCell(j);
                    var dot = (cell.LandX - b.LandX) * ux + (cell.LandZ - b.LandZ) * uz;
                    if (dot > 0d && (dot > bestDot || dot == bestDot && j < neighbour))
                    { neighbour = j; bestDot = dot; }
                }
                if (neighbour < 0 || HeightAt(i) - HeightAt(neighbour)
                    <= Input.GradePercent / 100d * Distance(cell, m.GetCell(neighbour)) + EPSILON) continue;
                if (!TryCurveDeficit(i, ux, uz, mask, frontier, out var deficit)
                    || frontier[3] != i || deficit < CURVE_MIN_DEFICIT) continue;
                var reference = t.ReferenceAt(i); var region = t.WatershedAt(i); var valid = true;
                for (var p = 0; p < 6 && valid; p++)
                {
                    var a = t.ReferenceAt(frontier[p]);
                    if (!CurveReference(a, direction, region) || !CurveSameReach(reference, a, direction)) { valid = false; break; }
                    for (var q = 0; q < p; q++)
                        if (!CurveSameReach(a, t.ReferenceAt(frontier[q]), direction)) { valid = false; break; }
                }
                if (!valid) continue;
                if (probes.Count == CURVE_MAX_PROBES) { CurvatureState = CurveState.WorkLimit; return; }
                var score = Input.ScoreAt(i);
                probes.Add(new CurveProbe(i, ux, uz, deficit, float.IsFinite(score) ? Math.Clamp(score, 0f, 1f) : .5d));
            }
            direction = null;
            if (probes.Count == 0) { CurvatureState = CurveState.NoEvidence; return; }
            probes.Sort((a, b) =>
            {
                var order = b.BeforeDeficit.CompareTo(a.BeforeDeficit);
                if (order == 0) order = b.Score.CompareTo(a.Score);
                return order == 0 ? a.Index.CompareTo(b.Index) : order;
            });
            CurvatureProbes = probes.Count;
            double beforeSum = 0d;
            foreach (var probe in probes) beforeSum += probe.BeforeDeficit;
            CurvatureBefore = CurvatureAfter = beforeSum / probes.Count;

            var baselineCut = (double[])_cut.Clone();
            var baselineFloorReason = (byte[])_floorReason.Clone();
            var baselineFormWidth = (byte[])_formWidth.Clone();
            void Rollback(CurveState state)
            {
                Array.Copy(baselineCut, _cut, n); Array.Copy(baselineFloorReason, _floorReason, n);
                Array.Copy(baselineFormWidth, _formWidth, n);
                measureAfter(); CurvatureState = state; CurvatureAccepted = 0; CurvatureAfter = CurvatureBefore;
            }
            var curveLower = new double[n]; var envelope = new double[n];
            for (var i = 0; i < n; i++)
            {
                if (!double.IsFinite(original[i])) { curveLower[i] = envelope[i] = double.PositiveInfinity; continue; }
                var baseline = original[i] - baselineCut[i];
                var fixedCoast = CoastalReachAt(i) || t.Coast.GentleTargetAt(i) || IsShore(i);
                curveLower[i] = Math.Max(lower[i], fixedCoast ? baseline : baseline - CURVE_MAX_EXTRA_CUT);
                envelope[i] = -curveLower[i];
            }
            CloseEnvelope(envelope, original, gentle, "Resolve terrace curvature bounds", .83d);
            for (var i = 0; i < n; i++)
                if (double.IsFinite(envelope[i]))
                {
                    envelope[i] = -envelope[i];
                    if (envelope[i] > original[i] - baselineCut[i] + EPSILON)
                        throw new InvalidOperationException("Baseline terrace curvature bounds are infeasible.");
                }
            var stamp = new int[n]; var queued = new byte[n];
            var queue = new System.Collections.Generic.Queue<int>(Math.Min(n, MAX_TRIAL_RELAXATIONS));
            var changed = new System.Collections.Generic.List<int>(Math.Min(n, MAX_TRIAL_RELAXATIONS));
            var saved = new System.Collections.Generic.List<double>(Math.Min(n, MAX_TRIAL_RELAXATIONS));
            var admitted = new System.Collections.Generic.List<CurveProbe>();
            long work = 0; var workLimit = 8L * n; var generation = 0;
            var scanned = 0;
            foreach (var probe in probes)
            {
                if ((scanned++ & 1023) == 0) Progress("Fit upstream terrace fronts", .84d);
                if (!TryCurveDeficit(probe.Index, probe.UpX, probe.UpZ, mask, frontier, out var deficit)
                    || frontier[3] != probe.Index || deficit < CURVE_MIN_DEFICIT) continue;
                var result = TryFloor(probe.Index, original, envelope, gentle, stamp, queued, ++generation,
                    queue, changed, saved, ref work, workLimit);
                if (work >= workLimit) { Rollback(CurveState.WorkLimit); return; }
                if (result != FitReason.Accepted) continue;
                SetReason(probe.Index, FitReason.Accepted);
                mask[probe.Index] = 1; admitted.Add(probe);
            }
            if (admitted.Count == 0) { Rollback(CurveState.NoImprovement); return; }
            bool RefitAndMeasure()
            {
                refit(curveLower);
                for (var i = 0; i < n; i++)
                    if (double.IsFinite(original[i]) && HeightAt(i) > original[i] - baselineCut[i] + EPSILON)
                        return false;
                measureAfter();
                for (var i = 0; i < n; i++) mask[i] = (WidthBitsAt(i) & 6) == 6 ? (byte)1 : (byte)0;
                return true;
            }
            if (!RefitAndMeasure()) { Rollback(CurveState.NoImprovement); return; }
            for (var pass = 0; pass <= 2; pass++)
            {
                var kept = 0;
                for (var p = 0; p < admitted.Count; p++)
                {
                    if ((p & 1023) == 0) Progress("Validate upstream terrace fronts", .86d);
                    var probe = admitted[p];
                    if (FloorAt(probe.Index) == VALLEY_FLOOR && mask[probe.Index] != 0
                        && TryCurveDeficit(probe.Index, probe.UpX, probe.UpZ, mask, frontier, out var deficit)
                        && deficit <= probe.BeforeDeficit - 1d)
                    { admitted[kept++] = probe; continue; }
                    if (pass == 2) { Rollback(CurveState.NoImprovement); return; }
                    _floorReason[probe.Index] = baselineFloorReason[probe.Index];
                }
                if (kept == admitted.Count) break;
                admitted.RemoveRange(kept, admitted.Count - kept);
                if (!RefitAndMeasure()) { Rollback(CurveState.NoImprovement); return; }
            }
            if (admitted.Count == 0) { Rollback(CurveState.NoImprovement); return; }
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Verify upstream terrace fit", .87d);
                var b = m.GetCell(i); var baseline = original[i] - baselineCut[i];
                var coast = CoastalReachAt(i) || t.Coast.GentleTargetAt(i) || IsShore(i);
                if ((baselineFormWidth[i] & 6 & ~WidthBitsAt(i)) != 0 || (baselineFloorReason[i] & FLOOR_MASK) != 0
                    && FloorAt(i) != (baselineFloorReason[i] & FLOOR_MASK)
                    || gentle[i] != 0 && (!double.IsFinite(GradeAt(i, true)) || GradeAt(i, true) > Input.GradePercent / 100d + EPSILON)
                    || double.IsFinite(original[i]) && (HeightAt(i) < curveLower[i] - EPSILON || HeightAt(i) > baseline + EPSILON
                        || coast && Math.Abs(HeightAt(i) - baseline) > EPSILON)
                    || FormAt(i) == Form.Held && _cut[i] != baselineCut[i]
                    || _cut[i] > 0d && (!CanEdit(i, b) || HeightAt(i) < LowerBoundAt(i, original[i], gentle[i] != 0) - EPSILON))
                { Rollback(CurveState.NoImprovement); return; }
            }
            double afterSum = 0d;
            scanned = 0;
            foreach (var probe in probes)
            {
                if ((scanned++ & 1023) == 0) Progress("Compare upstream terrace fronts", .88d);
                afterSum += TryCurveDeficit(probe.Index, probe.UpX, probe.UpZ, mask, frontier, out var deficit)
                    ? deficit : probe.BeforeDeficit + CURVE_TARGET;
            }
            if (afterSum >= beforeSum - EPSILON) { Rollback(CurveState.NoImprovement); return; }
            CurvatureState = CurveState.Applied; CurvatureAccepted = admitted.Count;
            CurvatureAfter = afterSum / probes.Count;
        }

        private void FitSurface()
        {
            var t = Input.Input; var m = t.Morphology; var n = _cut.Length;
            var original = new float[n]; var lower = new double[n]; var envelope = new double[n];
            var gentle = new byte[n]; var candidate = new byte[n];
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Register surface constraints", .05d);
                var b = m.GetCell(i); original[i] = float.PositiveInfinity; lower[i] = double.PositiveInfinity;
                if (b.LandUnits == 0) continue;
                SetForm(i, Form.Held);
                var kind = Input.ClassAt(i);
                if (kind == ValleyExpansionPotential.Classification.Candidate || kind == ValleyExpansionPotential.Classification.Priority)
                    CandidateUnits += b.LandUnits;
                if (!b.HasConnectedLand || !float.IsFinite(b.MeanHeight))
                { SetReason(i, FitReason.MissingEvidence); continue; }
                original[i] = b.MeanHeight; lower[i] = b.MeanHeight;
                var grade = GradeAt(i, false);
                if (double.IsFinite(grade) && grade <= Input.GradePercent / 100d + EPSILON) gentle[i] = 1;
                if (b.IsMixed) { SetReason(i, FitReason.MissingEvidence); continue; }
                if (!CanEdit(i, b))
                {
                    if (Input.ProtectionAt(i) != ValleyExpansionPotential.Protection.None
                        || IsShore(i) || AtAuthoringDivide(i))
                        SetReason(i, FitReason.Protected);
                    else if (t.WatershedAt(i) == 0 || t.Coast.GentleTargetAt(i))
                        SetReason(i, FitReason.MissingEvidence);
                    continue;
                }
                SetForm(i, Form.Unchanged);
                EligibleUnits += b.LandUnits;
                lower[i] = LowerBoundAt(i, original[i], gentle[i] != 0);
                if (gentle[i] != 0) { SetReason(i, FitReason.AlreadyGentle); continue; }
                if (lower[i] >= original[i]) { SetReason(i, FitReason.DatumOrCap); continue; }
                var faces = 0; var invalid = false;
                for (var dir = 0; dir < 4; dir++)
                {
                    var j = Neighbour(i, dir); if (!Face(i, j, dir)) continue;
                    var neighbour = m.GetCell(j); if (!float.IsFinite(neighbour.MeanHeight)) continue;
                    var distance = Distance(b, neighbour); faces++;
                    if (!double.IsFinite(distance) || distance <= 0d) invalid = true;
                }
                if (faces == 0 || invalid)
                {
                    lower[i] = original[i]; SetForm(i, Form.Held);
                    EligibleUnits -= b.LandUnits;
                    SetReason(i, FitReason.MissingEvidence);
                    continue;
                }
                candidate[i] = 1;
            }
            for (var i = 0; i < n; i++) envelope[i] = double.IsFinite(lower[i]) ? -lower[i] : double.PositiveInfinity;
            CloseEnvelope(envelope, original, gentle, "Resolve lower surface constraints", .20d);
            for (var i = 0; i < n; i++) if (double.IsFinite(envelope[i]))
            {
                envelope[i] = -envelope[i];
                if (envelope[i] > original[i] + EPSILON) throw new InvalidOperationException("Original surface bounds are infeasible.");
            }
            var connector = new byte[n];
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Register surface connectors", .27d);
                if (candidate[i] != 0 && !CoastalReachAt(i)) { connector[i] = 1; continue; }
                if (gentle[i] == 0 || t.WatershedAt(i) == 0) continue;
                var kind = Input.ClassAt(i);
                if (kind == ValleyExpansionPotential.Classification.Other || kind == ValleyExpansionPotential.Classification.Unresolved) continue;
                if (FormAt(i) == Form.Unchanged) { connector[i] = 1; continue; }
                if (Input.ProtectionAt(i) != ValleyExpansionPotential.Protection.Drainage) continue;
                var cell = m.GetCell(i);
                if (!cell.IsMixed && !t.Coast.GetCell(i).Frontage && !float.IsFinite(m.InlandShoreHeightAt(i))
                    && !AtAuthoringDivide(i)) connector[i] = 1;
            }
            var distanceOrder = new int[n]; Array.Fill(distanceOrder, -1);
            var queue = new System.Collections.Generic.Queue<int>(Math.Min(n, MAX_TRIAL_RELAXATIONS));
            bool Connector(int i) => connector[i] != 0;
            void Seed(int i) { if (distanceOrder[i] < 0) { distanceOrder[i] = 0; queue.Enqueue(i); } }
            void Flood()
            {
                var processed = 0;
                while (queue.Count != 0)
                {
                    if ((processed++ & 65535) == 0) Progress("Order surface domains", .30d);
                    var i = queue.Dequeue();
                    for (var dir = 0; dir < 4; dir++)
                    {
                        var j = Neighbour(i, dir);
                        if (!RegionFace(i, j, dir) || distanceOrder[j] >= 0 || !Connector(j)) continue;
                        distanceOrder[j] = distanceOrder[i] + 1; queue.Enqueue(j);
                    }
                }
            }
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Register surface ordering seeds", .28d);
                if (Connector(i) && t.WatershedAt(i) != 0 && (gentle[i] != 0 || t.WallAt(i) != 0
                    || m.GetCell(i).Kind == TerrainMorphology.Landform.ElevatedBench)) Seed(i);
            }
            Flood();
            var visited = new byte[n];
            for (var seed = 0; seed < n; seed++)
            {
                if ((seed & 65535) == 0) Progress("Order disconnected surface domains", .30d);
                if (!Connector(seed) || distanceOrder[seed] >= 0 || visited[seed] != 0 || t.WatershedAt(seed) == 0) continue;
                queue.Clear();
                queue.Enqueue(seed);
                visited[seed] = 1;
                var best = seed;
                var head = 0;
                while (queue.Count > 0)
                {
                    if ((head & 65535) == 0) Progress("Identify surface domains", .30d);
                    var i = queue.Dequeue();
                    head++;
                    var pi = t.ValleyPositionAt(i); var pb = t.ValleyPositionAt(best);
                    if (float.IsFinite(pi) && (!float.IsFinite(pb) || pi < pb || pi == pb && i < best)) best = i;
                    for (var dir = 0; dir < 4; dir++)
                    {
                        var j = Neighbour(i, dir);
                        if (!RegionFace(i, j, dir) || visited[j] != 0 || distanceOrder[j] >= 0 || !Connector(j)) continue;
                        visited[j] = 1;
                        queue.Enqueue(j);
                    }
                }
                Seed(best); Flood();
            }
            var keys = new double[n];
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Rank surface candidates", .34d);
                var score = Input.ScoreAt(i);
                if (candidate[i] == 0) keys[i] = double.PositiveInfinity;
                else if (CoastalReachAt(i))
                    keys[i] = -1d - (2048d - t.Coast.TargetDistanceAt(i)) / 32d;
                else
                    keys[i] = distanceOrder[i] >= 0
                        ? distanceOrder[i] + (1d - (float.IsFinite(score)
                            ? Math.Clamp(score, 0f, 1f) : .5d)) * .5d
                        : double.PositiveInfinity;
            }
            var order = new CutHeap(keys, distanceOrder, .35d); var stamp = new int[n];
            Array.Clear(visited, 0, n);
            var queued = visited;
            var changed = new System.Collections.Generic.List<int>(Math.Min(n, MAX_TRIAL_RELAXATIONS));
            var saved = new System.Collections.Generic.List<double>(Math.Min(n, MAX_TRIAL_RELAXATIONS));
            long work = 0; var workLimit = 64L * n; var generation = 0;
            while (order.Count > 0)
            {
                if ((order.Count & 65535) == 0) Progress("Evaluate surface candidates", .40d);
                var i = order.Pop(); if (!double.IsFinite(keys[i])) break;
                if (work >= workLimit) { SetReason(i, FitReason.WorkLimit); continue; }
                SetReason(i, TryFloor(i, original, envelope, gentle, stamp, queued, ++generation,
                    queue, changed, saved, ref work, workLimit));
            }
            ApplySurface(original, lower, gentle, candidate);
        }

        private void ApplySurface(float[] original, double[] lower, byte[] gentle, byte[] candidate)
        {
            var m = Input.Input.Morphology; var n = _cut.Length;
            var upper = new double[n];
            void Refit(double[] bounds = null)
            {
                bounds ??= lower;
                for (var i = 0; i < n; i++) upper[i] = original[i];
                CloseEnvelope(upper, original, gentle, "Fit highest feasible surface", .58d);
                for (var i = 0; i < n; i++)
                {
                    if (!double.IsFinite(original[i])) { _cut[i] = 0d; continue; }
                    if (upper[i] < bounds[i] - EPSILON || upper[i] > original[i] + EPSILON)
                        throw new InvalidOperationException("Surface fit exceeded terrain bounds.");
                    _cut[i] = Math.Max(0d, original[i] - Math.Max(bounds[i], Math.Min(original[i], upper[i])));
                }
            }
            void MeasureAfter()
            {
                for (var i = 0; i < n; i++) SetWidthBits(i, (byte)(WidthBitsAt(i) & 1));
                AfterGentleUnits = AfterWidthUnits = LargestAfterUnits = 0; AfterRegions = 0;
                MeasureWidth(true, 2);
                MeasureWidth(true, 4, true);
            }
            bool Prune(bool wholeComponent)
            {
                var removed = false;
                var unsupported = new bool[n];
                var any = false;
                for (var i = 0; i < n; i++)
                {
                    if ((i & 65535) == 0) Progress("Identify narrow surface requests", .67d);
                    if (FloorAt(i) == VALLEY_FLOOR && (!WidthAfterAt(i) || (WidthBitsAt(i) & 4) == 0))
                    { unsupported[i] = true; any = true; }
                }
                if (!any) return false;
                if (!wholeComponent)
                {
                    for (var i = 0; i < n; i++)
                    {
                        if ((i & 65535) == 0) Progress("Remove narrow surface requests", .67d);
                        if (!unsupported[i]) continue;
                        SetFloor(i, 0); SetReason(i, FitReason.Narrow); removed = true;
                    }
                    return removed;
                }
                var seen = new bool[n];
                var component = new System.Collections.Generic.List<int>();
                var stack = new System.Collections.Generic.Stack<int>();
                for (var seed = 0; seed < n; seed++)
                {
                    if ((seed & 65535) == 0) Progress("Remove narrow surface requests", .67d);
                    if (seen[seed] || FloorAt(seed) != VALLEY_FLOOR) continue;
                    component.Clear();
                    seen[seed] = true; stack.Push(seed);
                    var narrow = false;
                    while (stack.Count > 0)
                    {
                        var i = stack.Pop();
                        component.Add(i);
                        narrow |= unsupported[i];
                        for (var dir = 0; dir < 4; dir++)
                        {
                            var j = Neighbour(i, dir);
                            if (!Face(i, j, dir) || seen[j] || FloorAt(j) != VALLEY_FLOOR) continue;
                            seen[j] = true; stack.Push(j);
                        }
                    }
                    if (!narrow) continue;
                    foreach (var i in component)
                    { SetFloor(i, 0); SetReason(i, FitReason.Narrow); removed = true; }
                }
                return removed;
            }
            MeasureWidth(false, 1); Refit(); MeasureAfter();
            for (var pass = 0; pass < MAX_PRUNE_PASSES; pass++)
            {
                if (!Prune(pass >= 2)) break;
                Refit(); MeasureAfter();
            }
            if (Prune(true))
            {
                FitUnresolved = true;
                for (var i = 0; i < n; i++) if (FloorAt(i) == VALLEY_FLOOR)
                { SetFloor(i, 0); SetReason(i, FitReason.Narrow); }
                Refit(); MeasureAfter();
            }
            if (!FitUnresolved && MaximumCut > 0f && AfterWidthUnits > 0)
                ShapeUpstreamFaces(original, lower, gentle, candidate, Refit, MeasureAfter);
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Verify final surface", .89d);
                var b = m.GetCell(i); if (b.LandUnits == 0) continue;
                var h = HeightAt(i);
                if (double.IsFinite(h)) { MinHeight = Math.Min(MinHeight, h); MaxHeight = Math.Max(MaxHeight, h); }
                if (_cut[i] > .001d) ModifiedUnits += b.LandUnits;
                CutVolume += _cut[i] * m.AreaFromUnits(b.LandUnits) * 1000000d;
                LargestCut = Math.Max(LargestCut, _cut[i]);
                if (WidthAfterAt(i) && !WidthBeforeAt(i)) GainedWidthUnits += b.LandUnits;
                if (WidthBeforeAt(i) && !WidthAfterAt(i)) LostWidthUnits += b.LandUnits;
                if (gentle[i] != 0 && GradeAt(i, true) > Input.GradePercent / 100d + EPSILON)
                    throw new InvalidOperationException("Original gentle grade was not preserved.");
                if (FormAt(i) == Form.Held && _cut[i] != 0d) throw new InvalidOperationException("Held terrain changed.");
                if (_cut[i] > 0d && (!CanEdit(i, b)
                    || b.MeanHeight - _cut[i] < LowerBoundAt(i, b.MeanHeight, gentle[i] != 0) - EPSILON))
                    throw new InvalidOperationException("Surface cut exceeds terrain edit bounds.");
                if (FloorAt(i) != 0)
                {
                    if (FloorAt(i) == VALLEY_FLOOR && (!WidthAfterAt(i) || (WidthBitsAt(i) & 4) == 0))
                        throw new InvalidOperationException("Planned valley floor lacks width support.");
                    if (FloorAt(i) == COAST_FLOOR
                        && (!CoastalReachAt(i) || !double.IsFinite(GradeAt(i, true))
                            || GradeAt(i, true) > Input.GradePercent / 100d + EPSILON))
                        throw new InvalidOperationException("Planned coastal shelf lacks gentle grade.");
                    PlannedUnits += b.LandUnits;
                }
                else if (_cut[i] > .001d) SupportingUnits += b.LandUnits;
                var kind = Input.ClassAt(i);
                if (kind == ValleyExpansionPotential.Classification.Candidate || kind == ValleyExpansionPotential.Classification.Priority)
                {
                    CandidateReasonUnits[(int)ReasonAt(i)] += b.LandUnits;
                    if (_cut[i] > .001d) CandidateModifiedUnits += b.LandUnits;
                    if (WidthAfterAt(i) && !WidthBeforeAt(i)) CandidateGainedUnits += b.LandUnits;
                }
                if (ReasonAt(i) == FitReason.WorkLimit) WorkLimitUnits += b.LandUnits;
                ReasonUnits[(int)ReasonAt(i)] += b.LandUnits;
                if (FormAt(i) != Form.Held)
                    SetForm(i, WidthAfterAt(i) ? (WidthBeforeAt(i) ? Form.ExistingFloor : Form.NewFloor)
                        : _cut[i] > .001d ? Form.Transition : Form.Unchanged);
                if (!double.IsFinite(original[i])) continue;
                for (var dir = 0; dir < 2; dir++)
                {
                    var j = Neighbour(i, dir); if (!Face(i, j, dir) || !double.IsFinite(original[j])) continue;
                    var d = (double)original[j] - original[i]; var limit = Limit(i, j, d, Distance(b, m.GetCell(j)), gentle);
                    if (Math.Abs(d + _cut[i] - _cut[j]) > limit + EPSILON)
                        throw new InvalidOperationException("Surface violates connected-face constraints.");
                }
            }
            for (var i = 0; i < n; i++) SetWidthBits(i, (byte)(WidthBitsAt(i) & 3));
            if (LostWidthUnits != 0) throw new InvalidOperationException("Previously width-supported terrain was lost.");
        }

        // Indexed minimum heap with stable index tie break. Each cell appears
        // at most once; decrease-key changes its position, no duplicate pushes.
        private sealed class CutHeap
        {
            private readonly double[] _value;
            private readonly int[] _heap, _position;
            internal int Count { get; private set; }

            internal CutHeap(double[] value, int[] position, double progressFraction)
            {
                _value = value;
                _heap = new int[value.Length];
                _position = position;
                Count = value.Length;
                for (var i = 0; i < Count; i++)
                {
                    if ((i & 65535) == 0) Progress("Prepare connected-face fit", progressFraction);
                    _heap[i] = _position[i] = i;
                }
                for (var i = Count / 2 - 1; i >= 0; i--)
                {
                    if ((i & 65535) == 0) Progress("Prepare connected-face fit", progressFraction);
                    Down(i);
                }
            }

            private bool Less(int a, int b)
                => _value[a] < _value[b] || _value[a] == _value[b] && a < b;

            private void Swap(int a, int b)
            {
                (_heap[a], _heap[b]) = (_heap[b], _heap[a]);
                _position[_heap[a]] = a;
                _position[_heap[b]] = b;
            }

            private void Down(int p)
            {
                while (2 * p + 1 < Count)
                {
                    var q = 2 * p + 1;
                    if (q + 1 < Count && Less(_heap[q + 1], _heap[q])) q++;
                    if (!Less(_heap[q], _heap[p])) break;
                    Swap(p, q);
                    p = q;
                }
            }

            internal int Pop()
            {
                var i = _heap[0];
                Swap(0, Count - 1);
                Count--;
                _position[i] = -1;
                if (Count > 0) Down(0);
                return i;
            }

            internal void Decrease(int i, double value)
            {
                if (value >= _value[i]) return;
                var p = _position[i];
                if (p < 0) throw new InvalidOperationException("Settled surface key decreased.");
                _value[i] = value;
                while (p > 0)
                {
                    var q = (p - 1) / 2;
                    if (!Less(_heap[p], _heap[q])) break;
                    Swap(p, q);
                    p = q;
                }
            }
        }

        // The same measured cardinal-centroid grade is used for original and
        // proposed comparisons, not the original fitted gradient vs new faces.
        internal double GradeAt(int i, bool proposed)
        {
            var m = Input.Input.Morphology;
            var a = m.GetCell(i);
            if (!a.HasConnectedLand || !float.IsFinite(a.MeanHeight)) return double.NaN;
            var count = 0;
            var grade = 0d;
            var floorOnly = proposed && FloorAt(i) == VALLEY_FLOOR;
            for (var dir = 0; dir < 4; dir++)
            {
                var j = Neighbour(i, dir);
                if (!Face(i, j, dir)) continue;
                if (floorOnly && FloorAt(j) != VALLEY_FLOOR) continue;
                var b = m.GetCell(j);
                if (!float.IsFinite(b.MeanHeight)) continue;
                var d = Distance(a, b);
                if (!double.IsFinite(d) || d <= 0d) continue;
                var delta = (double)b.MeanHeight - a.MeanHeight;
                if (proposed) delta += _cut[i] - _cut[j];
                var magnitude = Math.Abs(delta);
                var original = Math.Abs((double)b.MeanHeight - a.MeanHeight);
                if (proposed && Math.Abs(magnitude - original) <= 1e-10d * d)
                    magnitude = original;
                grade = Math.Max(grade, magnitude / d);
                count++;
            }
            return count > 0 ? grade : double.NaN;
        }

        private void MeasureWidth(bool proposed, byte bit, bool regional = false)
        {
            var m = Input.Input.Morphology;
            bool WidthFace(int i, int j, int dir) => regional ? RegionFace(i, j, dir) : Face(i, j, dir);
            var n = _cut.Length;
            var gentle = new byte[n];
            var distance = new int[n];
            var queue = new System.Collections.Generic.Queue<int>(Math.Min(n, 4096));
            var start = proposed ? .70d : .58d;
            var goal = Input.GradePercent / 100d;
            long gentleUnits = 0;
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Measure gentle land", start + .03d * i / n);
                var b = m.GetCell(i);
                // Mixed/partial and disconnected cells excluded from BOTH
                // width comparisons; actual land still included in area report.
                if (b.LandUnits == 0 || b.IsMixed || !b.HasConnectedLand) continue;
                var grade = GradeAt(i, proposed);
                if (!double.IsFinite(grade) || grade > goal + EPSILON) continue;
                gentle[i] = 1;
                gentleUnits += b.LandUnits;
            }
            // Chamfer opening: 3 units per orthogonal step, 4 per diagonal
            // step, so one cell is 3 units and width is the same in every
            // direction. Erode from margins, then dilate back from the cores.
            const int INF = int.MaxValue;
            int StepTarget(int i, int dx, int dz)
            {
                if (dx == 0 || dz == 0)
                {
                    var dir = dx > 0 ? 0 : dz > 0 ? 1 : dx < 0 ? 2 : 3;
                    var j = Neighbour(i, dir);
                    return j >= 0 && WidthFace(i, j, dir) && gentle[j] != 0 ? j : -1;
                }
                var dirX = dx > 0 ? 0 : 2;
                var dirZ = dz > 0 ? 1 : 3;
                var ax = Neighbour(i, dirX);
                var az = Neighbour(i, dirZ);
                if (ax >= 0 && WidthFace(i, ax, dirX) && gentle[ax] != 0)
                {
                    var d = Neighbour(ax, dirZ);
                    if (d >= 0 && WidthFace(ax, d, dirZ) && gentle[d] != 0) return d;
                }
                if (az >= 0 && WidthFace(i, az, dirZ) && gentle[az] != 0)
                {
                    var d = Neighbour(az, dirX);
                    if (d >= 0 && WidthFace(az, d, dirX) && gentle[d] != 0) return d;
                }
                return -1;
            }
            bool RelaxFrom(int[] field, int i, int dx, int dz)
            {
                var j = StepTarget(i, dx, dz);
                if (j < 0 || field[j] == INF) return false;
                var candidate = field[j] + (dx == 0 || dz == 0 ? 3 : 4);
                if (candidate >= field[i]) return false;
                field[i] = candidate;
                return true;
            }
            void Sweep(int[] field)
            {
                var changed = true;
                while (changed)
                {
                    changed = false;
                    for (var i = 0; i < n; i++)
                    {
                        if ((i & 65535) == 0) Progress("Measure interior support distance", start + .04d);
                        if (gentle[i] == 0) continue;
                        changed |= RelaxFrom(field, i, -1, 0);
                        changed |= RelaxFrom(field, i, 0, -1);
                        changed |= RelaxFrom(field, i, -1, -1);
                        changed |= RelaxFrom(field, i, 1, -1);
                    }
                    for (var i = n - 1; i >= 0; i--)
                    {
                        if (gentle[i] == 0) continue;
                        changed |= RelaxFrom(field, i, 1, 0);
                        changed |= RelaxFrom(field, i, 0, 1);
                        changed |= RelaxFrom(field, i, 1, 1);
                        changed |= RelaxFrom(field, i, -1, 1);
                    }
                }
            }
            Array.Fill(distance, INF);
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Locate gentle-region margins", start + .03d);
                if (gentle[i] == 0) continue;
                for (var dir = 0; dir < 4; dir++)
                {
                    var j = Neighbour(i, dir);
                    if (WidthFace(i, j, dir) && gentle[j] != 0) continue;
                    distance[i] = 3;
                    break;
                }
            }
            Sweep(distance);
            var dilation = new int[n];
            Array.Fill(dilation, INF);
            var coreLimit = 3L * MinimumWidth;
            var reach = 3L * Math.Max(0, MinimumWidth / 2 - m.CellSize);
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Register width-supported cores", start + .06d);
                if (gentle[i] != 0 && 2L * distance[i] * m.CellSize >= coreLimit) dilation[i] = 0;
            }
            Sweep(dilation);
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Recover connected supported gentle land", start + .07d);
                if (gentle[i] != 0 && dilation[i] != INF && (long)dilation[i] * m.CellSize <= reach)
                    SetWidthBits(i, (byte)(WidthBitsAt(i) | bit));
            }
            // Label supported connected regions, not arbitrary terrace seeds.
            long units = 0, largest = 0;
            var regions = 0;
            var processed = 0;
            Array.Clear(gentle, 0, n);
            for (var seed = 0; seed < n; seed++)
            {
                if ((seed & 65535) == 0) Progress("Measure connected gentle regions", start + .10d);
                if ((WidthBitsAt(seed) & bit) == 0 || gentle[seed] != 0) continue;
                queue.Clear();
                queue.Enqueue(seed);
                gentle[seed] = 1;
                long componentUnits = 0;
                while (queue.Count > 0)
                {
                    if ((processed++ & 65535) == 0) Progress("Measure connected gentle regions", start + .10d);
                    var i = queue.Dequeue();
                    componentUnits += m.GetCell(i).LandUnits;
                    for (var dir = 0; dir < 4; dir++)
                    {
                        var j = Neighbour(i, dir);
                        if (!WidthFace(i, j, dir) || (WidthBitsAt(j) & bit) == 0 || gentle[j] != 0) continue;
                        gentle[j] = 1;
                        queue.Enqueue(j);
                    }
                }
                units += componentUnits;
                largest = Math.Max(largest, componentUnits);
                regions++;
            }
            if (regional) return;
            if (proposed)
            {
                AfterGentleUnits = gentleUnits;
                AfterWidthUnits = units;
                LargestAfterUnits = largest;
                AfterRegions = regions;
            }
            else
            {
                BeforeGentleUnits = gentleUnits;
                BeforeWidthUnits = units;
                LargestBeforeUnits = largest;
                BeforeRegions = regions;
            }
        }

        private Color32[][] MakePreviews()
        {
            var m = Input.Input.Morphology;
            var g = m.Input.Grid;
            var n = checked(g.PreviewWidth * g.PreviewDepth);
            var result = new Color32[VIEW_COUNT][];
            for (var v = 0; v < VIEW_COUNT; v++) result[v] = new Color32[n];
            // Compute shaded coarse relief and grade once per cell, never per
            // preview pixel. Use a fixed NW-facing illumination for both.
            var relief = new Color32[_cut.Length];
            var grades = new Color32[_cut.Length];
            double[] cutBreaks = { .001d, 5d, 15d, 30d, 60d, 120d };
            Color32[] cutColours = { new(255, 235, 150, 255), new(245, 193, 80, 255),
                new(232, 143, 45, 255), new(210, 92, 39, 255), new(163, 48, 32, 255), new(113, 28, 30, 255) };
            var range = Math.Max(1d, MaxHeight - MinHeight);
            var goal = Input.GradePercent / 100d;
            for (var i = 0; i < _cut.Length; i++)
            {
                if ((i & 65535) == 0) Progress("Render proposed relief and actual grades", .90d + .04d * i / _cut.Length);
                var h = HeightAt(i);
                if (m.GetCell(i).LandUnits == 0 || !double.IsFinite(h)) continue;
                double Difference(int dir)
                {
                    var j = Neighbour(i, dir);
                    if (!Face(i, j, dir)) return 0d;
                    var other = HeightAt(j);
                    return double.IsFinite(other) ? other - h : 0d;
                }
                var dx = (Difference(0) - Difference(2)) / (2d * m.CellSize);
                var dz = (Difference(1) - Difference(3)) / (2d * m.CellSize);
                var normal = new Vector3((float)-dx, 1f, (float)-dz).normalized;
                var shade = .55f + .45f * Mathf.Max(0f, Vector3.Dot(normal,
                    new Vector3(-.6f, .8f, .6f).normalized));
                var baseColour = Color.Lerp(new Color32(92, 130, 74, 255),
                    new Color32(221, 216, 201, 255), Mathf.Sqrt(Mathf.Clamp01((float)((h - MinHeight) / range))));
                relief[i] = new Color(baseColour.r * shade, baseColour.g * shade, baseColour.b * shade, 1f);
                var grade = GradeAt(i, true);
                if (double.IsFinite(grade))
                    grades[i] = grade <= goal ? LOW_GRADE : grade <= .15d
                        ? (Color32)Color.Lerp(LOW_GRADE, MID_GRADE,
                            Mathf.Clamp01((float)((grade - goal) / Math.Max(.001d, .15d - goal))))
                        : (Color32)Color.Lerp(MID_GRADE, HIGH_GRADE,
                            Mathf.Clamp01((float)((grade - .15d) / .30d)));
            }
            for (var p = 0; p < n; p++)
            {
                if ((p & 65535) == 0) Progress("Compose terraced surface maps", .94d + .05d * p / n);
                if (!m.IsPreviewLand(p)) continue;
                var i = m.PreviewCell(p % g.PreviewWidth, p / g.PreviewWidth);
                result[0][p] = relief[i];
                // Actual width gain/loss takes precedence over form in this
                // map, including unchanged adjacent land newly made gentle.
                result[1][p] = WidthAfterAt(i) ? (WidthBeforeAt(i) ? EXISTING : FLOOR)
                    : _cut[i] > .001d ? TRANSITION : default;
                if (_cut[i] > .001d)
                {
                    var c = 0; while (c < cutBreaks.Length - 2 && _cut[i] > cutBreaks[c + 1]) c++;
                    result[2][p] = Color32.Lerp(cutColours[c], cutColours[c + 1],
                        (float)Math.Clamp((_cut[i] - cutBreaks[c]) / (cutBreaks[c + 1] - cutBreaks[c]), 0d, 1d));
                }
                result[4][p] = ReasonAt(i) switch
                {
                    FitReason.Accepted when CoastalPlannedAt(i) && !WidthAfterAt(i) => new Color32(64, 186, 211, 255),
                    FitReason.Accepted when WidthAfterAt(i) => FLOOR,
                    FitReason.AlreadyGentle => EXISTING,
                    FitReason.Protected => HELD,
                    FitReason.DatumOrCap => new Color32(230, 153, 49, 255),
                    FitReason.InfeasibleGrade => new Color32(202, 74, 55, 255),
                    FitReason.WorkLimit => new Color32(188, 70, 168, 255),
                    FitReason.Narrow => new Color32(248, 213, 94, 255),
                    FitReason.MissingEvidence => new Color32(132, 132, 132, 255),
                    _ => default
                };
                result[3][p] = grades[i];
            }
            return result;
        }

        internal static ValleyTerraceProposal Build(ValleyExpansionPotential input,
            float maximumCut, float transitionPercent, int minimumWidth, out Color32[][] pixels)
        {
            if (!float.IsFinite(maximumCut) || maximumCut < 0f || maximumCut > 2000f
                || !float.IsFinite(transitionPercent)
                || transitionPercent < input.GradePercent || transitionPercent > 100f
                || minimumWidth < WIDTH_INCREMENT_METRES || minimumWidth > 1024
                || minimumWidth % WIDTH_INCREMENT_METRES != 0)
                throw new ArgumentOutOfRangeException(nameof(maximumCut), "Invalid terrace proposal settings.");
            var watch = Stopwatch.StartNew();
            var result = new ValleyTerraceProposal(input, maximumCut, transitionPercent, minimumWidth);
            result.FitSurface();
            result.MeasureCoastal();
            pixels = result.MakePreviews();
            result.Seconds = watch.Elapsed.TotalSeconds;
            return result;
        }
    }
}
