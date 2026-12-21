using System;
using System.Diagnostics;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    internal sealed class ValleyExpansionPotential
    {
        internal const int VIEW_COUNT = 4;
        internal const float DEFAULT_GRADE = 4f, DEFAULT_RISE = 30f,
            DEFAULT_SCORE = 0.40f, DEFAULT_MIN_AREA = 0.10f;
        private const float LOWER_POSITION = 0.25f;
        private const byte REACHED = 1, FAVOURABLE = 2, VISITED = 4;
        private const byte CLASS_MASK = 0x07, PROTECTION_MASK = 0x78;
        private const int PROTECTION_SHIFT = 3;

        internal enum Classification : byte
        {
            Water, Protected, Gentle, Interior, Unresolved, Other, Candidate, Priority
        }

        internal const float DEFAULT_UPLAND_POSITION = 0.85f;
        internal const float MIN_UPLAND_POSITION = 0.50f;
        internal const float MAX_UPLAND_POSITION = 1f;

        [Flags]
        internal enum Protection : byte
        {
            None = 0, Drainage = 1, Ridge = 2, Shoreline = 4, Upland = 8
        }

        internal bool PreserveUplands { get; }
        internal float UplandPosition { get; }
        internal long UplandProtectionUnits { get; private set; }
        internal long AdditionalUplandProtectionUnits { get; private set; }
        internal long DrainageProtectionUnits { get; private set; }
        internal long RidgeProtectionUnits { get; private set; }
        internal long ShorelineProtectionUnits { get; private set; }
        internal Protection ProtectionAt(int i)
            => (Protection)((_classProtection[i] & PROTECTION_MASK) >> PROTECTION_SHIFT);

        // Broad-scale crest cells: RidgeOrSummit found only by the 512 m test.
        // Not ridge-protected for terracing, but still summit ground for EDEN and floodplain erosion.
        internal bool BroadCrestAt(int i)
        {
            var b = Input.Morphology.GetCell(i);
            return b.Kind == TerrainMorphology.Landform.RidgeOrSummit && b.CrestScale != 0;
        }

        internal static readonly Color32 PROTECTED = new(104, 67, 151, 255);
        internal static readonly Color32 GENTLE = new(47, 133, 69, 255);
        internal static readonly Color32 INTERIOR = new(173, 206, 132, 255);
        internal static readonly Color32 UNRESOLVED = new(125, 125, 125, 255);
        internal static readonly Color32 OTHER = new(194, 187, 171, 255);
        internal static readonly Color32 CANDIDATE = new(201, 140, 39, 255);
        internal static readonly Color32 PRIORITY = new(255, 222, 79, 255);
        internal static readonly Color32 DRAINAGE = new(24, 113, 204, 255);
        internal static readonly Color32 RIDGE = new(100, 54, 150, 255);
        internal static readonly Color32 UPLAND = new(67, 45, 99, 255);
        internal static readonly Color32 SHORELINE = new(150, 83, 44, 255);
        internal static readonly Color32 LOW_SCORE = new(173, 46, 36, 255);
        internal static readonly Color32 MID_SCORE = new(233, 174, 44, 255);
        internal static readonly Color32 HIGH_SCORE = new(34, 128, 65, 255);

        private readonly byte[] _classProtection;
        private readonly float[] _rise, _score;
        private readonly int[] _component;
        private readonly long[] _units = new long[8];

        internal TerrainContours Input { get; }
        internal float GradePercent { get; }
        internal float RiseScale { get; }
        internal float ScoreCutoff { get; }
        internal float MinimumArea { get; }
        internal double Seconds { get; private set; }
        internal int PriorityComponents { get; private set; }
        internal int SmallComponents { get; private set; }
        internal long AboveUpperUnits { get; private set; }
        internal long AboveUpperPriorityUnits { get; private set; }
        internal long CoastalGentleUnits { get; private set; }
        internal long GentleWithoutPositionUnits { get; private set; }
        internal long LargestPriorityUnits { get; private set; }
        internal long UnreachedEvidenceUnits { get; private set; }
        internal long ResultBytes => 13L * _classProtection.LongLength;

        internal Classification ClassAt(int i) => (Classification)(_classProtection[i] & CLASS_MASK);
        private void SetClass(int i, Classification kind)
            => _classProtection[i] = (byte)((_classProtection[i] & ~CLASS_MASK) | (byte)kind);
        internal float RiseAt(int i) => _rise[i];
        internal float ScoreAt(int i) => _score[i];
        internal int ComponentAt(int i) => _component[i];
        internal long AreaUnits(Classification kind) => _units[(int)kind];

        private ValleyExpansionPotential(TerrainContours input, float gradePercent,
            float riseScale, float scoreCutoff, float minimumArea, bool preserveUplands, float uplandPosition)
        {
            Input = input;
            GradePercent = gradePercent;
            RiseScale = riseScale;
            ScoreCutoff = scoreCutoff;
            MinimumArea = minimumArea;
            PreserveUplands = preserveUplands;
            UplandPosition = uplandPosition;
            var n = checked(input.Morphology.Width * input.Morphology.Depth);
            _classProtection = new byte[n];
            _rise = new float[n];
            _score = new float[n];
            _component = new int[n];
            Array.Fill(_rise, float.NaN);
            Array.Fill(_score, float.NaN);
        }

        internal void WriteCheckpoint(BinaryWriter writer, Color32[][] pixels)
        {
            writer.Write(GradePercent); writer.Write(RiseScale); writer.Write(ScoreCutoff); writer.Write(MinimumArea);
            writer.Write(PreserveUplands); writer.Write(UplandPosition);
            WorldPipelineCheckpoints.WritePlane(writer, _classProtection);
            WorldPipelineCheckpoints.WritePlane(writer, _rise);
            WorldPipelineCheckpoints.WritePlane(writer, _score);
            WorldPipelineCheckpoints.WritePlane(writer, _component);
            WorldPipelineCheckpoints.WritePlane(writer, _units);
            writer.Write(UplandProtectionUnits); writer.Write(AdditionalUplandProtectionUnits);
            writer.Write(DrainageProtectionUnits); writer.Write(RidgeProtectionUnits); writer.Write(ShorelineProtectionUnits);
            writer.Write(Seconds); writer.Write(PriorityComponents); writer.Write(SmallComponents);
            writer.Write(AboveUpperUnits); writer.Write(AboveUpperPriorityUnits); writer.Write(CoastalGentleUnits);
            writer.Write(GentleWithoutPositionUnits); writer.Write(LargestPriorityUnits); writer.Write(UnreachedEvidenceUnits);
            var g = Input.Morphology.Input.Grid;
            WorldPipelineCheckpoints.WritePreviews(writer, pixels, g.PreviewWidth, g.PreviewDepth);
        }

        internal static ValleyExpansionPotential ReadCheckpoint(TerrainContours input, BinaryReader reader, out Color32[][] pixels)
        {
            var grade = reader.ReadSingle(); var rise = reader.ReadSingle(); var score = reader.ReadSingle();
            var area = reader.ReadSingle(); var preserve = reader.ReadBoolean(); var upland = reader.ReadSingle();
            if (!float.IsFinite(grade) || grade < 1f || grade > 15f
                || !float.IsFinite(rise) || rise < 5f || rise > 200f
                || !float.IsFinite(score) || score < .05f || score > .95f
                || !float.IsFinite(area) || area < .01f || area > 2f
                || !float.IsFinite(upland) || upland < MIN_UPLAND_POSITION || upland > MAX_UPLAND_POSITION)
                throw new InvalidDataException("Invalid expansion checkpoint settings.");
            var result = new ValleyExpansionPotential(input, grade, rise, score, area, preserve, upland);
            WorldPipelineCheckpoints.ReadPlane(reader, result._classProtection);
            WorldPipelineCheckpoints.ReadPlane(reader, result._rise);
            WorldPipelineCheckpoints.ReadPlane(reader, result._score);
            WorldPipelineCheckpoints.ReadPlane(reader, result._component);
            WorldPipelineCheckpoints.ReadPlane(reader, result._units);
            result.UplandProtectionUnits = reader.ReadInt64(); result.AdditionalUplandProtectionUnits = reader.ReadInt64();
            result.DrainageProtectionUnits = reader.ReadInt64(); result.RidgeProtectionUnits = reader.ReadInt64();
            result.ShorelineProtectionUnits = reader.ReadInt64(); result.Seconds = reader.ReadDouble();
            result.PriorityComponents = reader.ReadInt32(); result.SmallComponents = reader.ReadInt32();
            result.AboveUpperUnits = reader.ReadInt64(); result.AboveUpperPriorityUnits = reader.ReadInt64();
            result.CoastalGentleUnits = reader.ReadInt64(); result.GentleWithoutPositionUnits = reader.ReadInt64();
            result.LargestPriorityUnits = reader.ReadInt64(); result.UnreachedEvidenceUnits = reader.ReadInt64();
            var units = new long[result._units.Length];
            for (var i = 0; i < result._classProtection.Length; i++)
            {
                if ((result._classProtection[i] & 0x80) != 0
                    || result._component[i] < 0 || result._component[i] > result._classProtection.Length
                    || float.IsInfinity(result._rise[i]) || float.IsInfinity(result._score[i])
                    || float.IsFinite(result._rise[i]) && result._rise[i] < 0f
                    || float.IsFinite(result._score[i]) && (result._score[i] < 0f || result._score[i] > 1f)
                    || (result.ClassAt(i) == Classification.Protected) != (result.ProtectionAt(i) != Protection.None))
                    throw new InvalidDataException("Invalid expansion checkpoint classification.");
                units[(int)result.ClassAt(i)] += input.Morphology.GetCell(i).LandUnits;
            }
            for (var i = 0; i < units.Length; i++)
                if (units[i] != result._units[i]) throw new InvalidDataException("Invalid expansion checkpoint area accounting.");
            var g = input.Morphology.Input.Grid;
            pixels = WorldPipelineCheckpoints.ReadPreviews(reader, g.PreviewWidth, g.PreviewDepth, VIEW_COUNT);
            return result;
        }

        internal static long EstimatedWorkingBytes(TerrainContours input)
        {
            var m = input.Morphology;
            var g = m.Input.Grid;
            // 13 retained, 1 evidence, 4 queue; margin for managed allocation and
            // four pixel arrays plus four RGBA32 textures at publication.
            return checked(24L * m.Width * m.Depth
                + 48L * g.PreviewWidth * g.PreviewDepth + 32L * 1024L * 1024L);
        }

        private static void Progress(string message, double fraction)
        {
            if (EditorUtility.DisplayCancelableProgressBar("Valley expansion potential",
                    message, Mathf.Clamp01((float)fraction)))
                throw new OperationCanceledException("Valley expansion analysis canceled.");
        }

        private int Neighbour(int i, int dir)
        {
            var m = Input.Morphology;
            var w = m.Width;
            var x = i % w;
            var z = i / w;
            return dir switch
            {
                0 => x + 1 < w ? i + 1 : -1,
                1 => z + 1 < m.Depth ? i + w : -1,
                2 => x > 0 ? i - 1 : -1,
                _ => z > 0 ? i - w : -1
            };
        }

        private bool Connected(int i, int j, int dir)
        {
            if (j < 0 || Input.WatershedAt(i) == 0
                || Input.WatershedAt(i) != Input.WatershedAt(j)
                || (Input.RidgeAt(i) & (1 << dir)) != 0
                || !Input.Morphology.CanConnect(i, j, dir)) return false;
            return Input.RawCatchmentAt(i) == Input.RawCatchmentAt(j)
                || Input.IsCoastalFringe(i) && Input.IsCoastalFringe(j);
        }

        private Protection GetProtection(int i, TerrainMorphology.Cell b)
        {
            var flags = Protection.None;
            if (Input.IsPrimaryFloor(i) || Input.IsTributaryFloor(i))
                flags |= Protection.Drainage;
            if (b.Kind == TerrainMorphology.Landform.RidgeOrSummit && b.CrestScale == 0
                || Input.RidgeAt(i) != 0)
                flags |= Protection.Ridge;

            var coast = Input.Coast;
            var c = coast.GetCell(i);
            if ((float.IsFinite(Input.Morphology.InlandShoreHeightAt(i))
                    && !coast.GentleTargetAt(i))
                || (c.Frontage && (c.CrossingIndex < 0 || (c.CoastKind != 1 && c.CoastKind != 4))))
                flags |= Protection.Shoreline;

            var p = Input.ValleyPositionAt(i);
            if (PreserveUplands && float.IsFinite(p) && p >= UplandPosition)
                flags |= Protection.Upland;

            return flags;
        }

        internal double GradeAt(int i) => Grade(i, Input.Morphology.GetCell(i));

        private double Grade(int i, TerrainMorphology.Cell b)
        {
            if (!b.HasConnectedLand || !float.IsFinite(b.SlopeDegrees)
                || !float.IsFinite(b.MeanHeight)) return double.NaN;
            var grade = Math.Tan(b.SlopeDegrees * Math.PI / 180d);
            var count = 0;
            for (var dir = 0; dir < 4; dir++)
            {
                var j = Neighbour(i, dir);
                if (j < 0 || !Input.Morphology.CanConnect(i, j, dir)) continue;
                var c = Input.Morphology.GetCell(j);
                if (!float.IsFinite(c.MeanHeight)) continue;
                var dx = c.LandX - b.LandX;
                var dz = c.LandZ - b.LandZ;
                var distance = Math.Sqrt(dx * dx + dz * dz);
                if (!double.IsFinite(distance) || distance <= 0d) continue;
                grade = Math.Max(grade, Math.Abs(c.MeanHeight - (double)b.MeanHeight) / distance);
                count++;
            }
            return count > 0 && double.IsFinite(grade) ? grade : double.NaN;
        }

        private void RegisterEvidence()
        {
            var m = Input.Morphology;
            var goal = GradePercent / 100d;
            var minimumRelief = Math.Max(12d, 1.5d * m.Applied.MinimumRelief);
            var mismatch = Math.Max(8d, m.Applied.MinimumRelief);
            for (var i = 0; i < _classProtection.Length; i++)
            {
                if ((i & 65535) == 0) Progress("Register original terrain evidence", 0.24d * i / _classProtection.Length);
                var b = m.GetCell(i);
                if (b.LandUnits == 0) continue;
                var protection = GetProtection(i, b);
                _classProtection[i] = (byte)((_classProtection[i] & CLASS_MASK)
                    | ((byte)protection << PROTECTION_SHIFT));
                if (protection != Protection.None)
                {
                    SetClass(i, Classification.Protected);
                    if ((protection & Protection.Drainage) != 0) DrainageProtectionUnits += b.LandUnits;
                    if ((protection & Protection.Ridge) != 0) RidgeProtectionUnits += b.LandUnits;
                    if ((protection & Protection.Shoreline) != 0) ShorelineProtectionUnits += b.LandUnits;
                    if ((protection & Protection.Upland) != 0) UplandProtectionUnits += b.LandUnits;
                    if (protection == Protection.Upland) AdditionalUplandProtectionUnits += b.LandUnits;
                    continue;
                }
                var grade = Grade(i, b);
                if (!double.IsFinite(grade))
                {
                    SetClass(i, Classification.Unresolved);
                    continue;
                }
                var p = Input.ValleyPositionAt(i);
                var gentle = grade <= goal;
                if (gentle)
                {
                    SetClass(i, Classification.Gentle);
                    if (!float.IsFinite(p)) GentleWithoutPositionUnits += b.LandUnits;
                    if (Input.Coast.GetCell(i).Kind == TerrainMorphology.Landform.CoastalLowland)
                        CoastalGentleUnits += b.LandUnits;
                }
                else if (Input.IsConnectedBottom(i))
                    SetClass(i, Classification.Interior);
                else
                    SetClass(i, float.IsFinite(p) ? Classification.Other : Classification.Unresolved);

                if (Input.WatershedAt(i) == 0 || !float.IsFinite(p) || p <= LOWER_POSITION)
                    continue;
                var upper = Input.UpperReferenceAt(i);
                var relative = Input.RelativeAt(i);
                if (upper < 0 || !float.IsFinite(relative) || relative < -mismatch)
                {
                    if (!gentle) SetClass(i, Classification.Unresolved);
                    continue;
                }
                var lower = (double)b.MeanHeight - relative;
                var range = m.GetCell(upper).MeanHeight - lower;
                if (!double.IsFinite(range) || range < minimumRelief)
                {
                    if (!gentle) SetClass(i, Classification.Unresolved);
                    continue;
                }
                var rise = Math.Max(0d, relative - LOWER_POSITION * range);
                var penalty = Math.Max(0d, (p - Input.UpperPosition) / (1d - Input.UpperPosition));
                _rise[i] = (float)rise;
                _score[i] = (float)(1d / (1d + rise / RiseScale
                    + Math.Max(0d, grade - goal) / 0.20d + 2d * penalty));
            }
        }

        private bool Eligible(int i, bool favourable)
            => float.IsFinite(_score[i]) && (!favourable
                || ClassAt(i) == Classification.Gentle || _score[i] >= ScoreCutoff);

        private void Grow(byte[] evidence, System.Collections.Generic.Queue<int> queue, bool favourable)
        {
            var flag = favourable ? FAVOURABLE : REACHED;
            var start = favourable ? 0.45d : 0.24d;
            var n = _classProtection.Length;
            queue.Clear();
            // A seed is a real neighbouring hillside cell of connected bottom.
            // No dependence on WallAt or UpperWallAt, nor contour endpoints.
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Register connected lower hillside starts", start + 0.08d * i / n);
                if (!Input.IsConnectedBottom(i)
                    || (ProtectionAt(i) & (Protection.Ridge | Protection.Shoreline | Protection.Upland)) != 0)
                    continue;
                for (var dir = 0; dir < 4; dir++)
                {
                    var j = Neighbour(i, dir);
                    if (!Connected(i, j, dir) || (evidence[j] & flag) != 0
                        || !Eligible(j, favourable)) continue;
                    evidence[j] |= flag;
                    queue.Enqueue(j);
                }
            }
            var head = 0;
            while (queue.Count > 0)
            {
                if ((head & 65535) == 0) Progress(favourable
                    ? "Grow connected favourable hillside" : "Grow connected hillside evidence",
                    start + 0.08d + 0.13d * head / n);
                var i = queue.Dequeue();
                head++;
                for (var dir = 0; dir < 4; dir++)
                {
                    var j = Neighbour(i, dir);
                    if (!Connected(i, j, dir) || (evidence[j] & flag) != 0
                        || !Eligible(j, favourable)) continue;
                    evidence[j] |= flag;
                    queue.Enqueue(j);
                }
            }
        }

        private void LabelPriority(byte[] evidence, System.Collections.Generic.Queue<int> queue)
        {
            var m = Input.Morphology;
            var n = _classProtection.Length;
            var work = 0;
            queue.Clear();
            for (var seed = 0; seed < n; seed++)
            {
                if ((seed & 65535) == 0) Progress("Measure connected opportunity regions", 0.66d + 0.14d * seed / n);
                if ((evidence[seed] & (FAVOURABLE | VISITED)) != FAVOURABLE) continue;
                queue.Enqueue(seed);
                evidence[seed] |= VISITED;
                var last = seed;
                long units = 0;
                while (queue.Count > 0)
                {
                    if ((work++ & 65535) == 0) Progress("Measure connected opportunity regions", 0.66d + 0.14d * seed / n);
                    var i = queue.Dequeue();
                    if (ClassAt(i) != Classification.Gentle) units += m.GetCell(i).LandUnits;
                    for (var dir = 0; dir < 4; dir++)
                    {
                        var j = Neighbour(i, dir);
                        if (!Connected(i, j, dir)
                            || (evidence[j] & (FAVOURABLE | VISITED)) != FAVOURABLE) continue;
                        evidence[j] |= VISITED;
                        _component[last] = j + 1;
                        last = j;
                        queue.Enqueue(j);
                    }
                }

                var priority = units != 0 && m.AreaFromUnits(units) >= MinimumArea;
                if (units != 0)
                {
                    if (priority)
                    {
                        PriorityComponents++;
                        LargestPriorityUnits = Math.Max(LargestPriorityUnits, units);
                    }
                    else SmallComponents++;
                }

                var index = seed;
                var k = 0;
                while (true)
                {
                    if (priority && (k & 65535) == 0)
                        Progress("Register priority region", 0.66d + 0.14d * seed / n);
                    var next = _component[index];
                    if (priority && ClassAt(index) != Classification.Gentle)
                    {
                        SetClass(index, Classification.Priority);
                        _component[index] = seed + 1;
                    }
                    else _component[index] = 0;
                    if (next == 0) break;
                    index = next - 1;
                    k++;
                }
            }
        }

        private void FinalizeClasses(byte[] evidence)
        {
            var m = Input.Morphology;
            for (var i = 0; i < _classProtection.Length; i++)
            {
                if ((i & 65535) == 0) Progress("Account for all terrestrial area", 0.80d + 0.05d * i / _classProtection.Length);
                var b = m.GetCell(i);
                if (b.LandUnits == 0) continue;
                if (ClassAt(i) == Classification.Other && float.IsFinite(_score[i]))
                {
                    if ((evidence[i] & REACHED) != 0) SetClass(i, Classification.Candidate);
                    else UnreachedEvidenceUnits += b.LandUnits;
                }
                var kind = ClassAt(i);
                _units[(int)kind] += b.LandUnits;
                if ((kind == Classification.Candidate || kind == Classification.Priority)
                    && Input.ValleyPositionAt(i) > Input.UpperPosition)
                {
                    AboveUpperUnits += b.LandUnits;
                    if (kind == Classification.Priority) AboveUpperPriorityUnits += b.LandUnits;
                }
            }
            long sum = 0;
            foreach (var units in _units) sum += units;
            if (sum != m.TotalLandUnits)
                throw new InvalidOperationException("Expansion review does not account for all terrestrial area.");
        }

        internal static Color32 AllocationColour(Classification kind) => kind switch
        {
            Classification.Protected => PROTECTED,
            Classification.Gentle => GENTLE,
            Classification.Interior => INTERIOR,
            Classification.Unresolved => UNRESOLVED,
            Classification.Other => OTHER,
            Classification.Candidate => CANDIDATE,
            Classification.Priority => PRIORITY,
            _ => default
        };

        private static Color32 SuitabilityColour(float score)
        {
            var s = Mathf.Clamp01(score);
            return s <= 0.5f
                ? (Color32)Color.Lerp(LOW_SCORE, MID_SCORE, 2f * s)
                : (Color32)Color.Lerp(MID_SCORE, HIGH_SCORE, 2f * s - 1f);
        }

        private static Color32 ProtectionColour(Protection flags)
        {
            // One visible colour per cell; full overlapping reasons in Sample.
            if ((flags & Protection.Drainage) != 0) return DRAINAGE;
            if ((flags & Protection.Ridge) != 0) return RIDGE;
            if ((flags & Protection.Shoreline) != 0) return SHORELINE;
            if ((flags & Protection.Upland) != 0) return UPLAND;
            return default;
        }

        private Color32[][] MakePreviews()
        {
            var m = Input.Morphology;
            var g = m.Input.Grid;
            var n = checked(g.PreviewWidth * g.PreviewDepth);
            var result = new Color32[VIEW_COUNT][];
            for (var v = 0; v < VIEW_COUNT; v++) result[v] = new Color32[n];
            for (var p = 0; p < n; p++)
            {
                if ((p & 65535) == 0) Progress("Compose valley opportunity maps", 0.85d + 0.14d * p / n);
                if (!m.IsPreviewLand(p)) continue;
                var i = m.PreviewCell(p % g.PreviewWidth, p / g.PreviewWidth);
                var kind = ClassAt(i);
                result[0][p] = AllocationColour(kind);
                if (kind == Classification.Candidate || kind == Classification.Priority)
                    result[1][p] = SuitabilityColour(_score[i]);
                if (kind == Classification.Protected)
                    result[2][p] = ProtectionColour(ProtectionAt(i));
                else if (kind == Classification.Unresolved)
                    result[2][p] = UNRESOLVED;
                if (kind == Classification.Priority) result[3][p] = PRIORITY;
                else if (kind == Classification.Gentle) result[3][p] = GENTLE;
            }
            return result;
        }

        internal static ValleyExpansionPotential Build(TerrainContours input,
            float gradePercent, float riseScale, float scoreCutoff, float minimumArea,
            bool preserveUplands, float uplandPosition, out Color32[][] pixels)
        {
            if (!float.IsFinite(gradePercent) || gradePercent < 1f || gradePercent > 15f
                || !float.IsFinite(riseScale) || riseScale < 5f || riseScale > 200f
                || !float.IsFinite(scoreCutoff) || scoreCutoff < .05f || scoreCutoff > .95f
                || !float.IsFinite(minimumArea) || minimumArea < .01f || minimumArea > 2f)
                throw new ArgumentOutOfRangeException(nameof(gradePercent), "Invalid expansion review settings.");
            if (!float.IsFinite(uplandPosition) || uplandPosition < MIN_UPLAND_POSITION
                || uplandPosition > MAX_UPLAND_POSITION)
                throw new ArgumentOutOfRangeException(nameof(uplandPosition));
            var watch = Stopwatch.StartNew();
            var result = new ValleyExpansionPotential(input, gradePercent, riseScale, scoreCutoff, minimumArea, preserveUplands, uplandPosition);
            var evidence = new byte[result._classProtection.Length];
            var queue = new System.Collections.Generic.Queue<int>(Math.Min(result._classProtection.Length, 4096));
            result.RegisterEvidence();
            result.Grow(evidence, queue, false);
            result.Grow(evidence, queue, true);
            result.LabelPriority(evidence, queue);
            result.FinalizeClasses(evidence);
            pixels = result.MakePreviews();
            result.Seconds = watch.Elapsed.TotalSeconds;
            return result;
        }
    }
}
