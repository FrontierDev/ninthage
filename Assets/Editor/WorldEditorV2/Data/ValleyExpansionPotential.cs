using System;
using System.Diagnostics;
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

        internal enum Classification : byte
        {
            Water, Protected, Gentle, Interior, Unresolved, Other, Candidate, Priority
        }

        internal static readonly Color32 PROTECTED = new(115, 77, 146, 230);
        internal static readonly Color32 GENTLE = new(70, 165, 112, 220);
        internal static readonly Color32 COAST_GENTLE = new(66, 174, 182, 230);
        internal static readonly Color32 INTERIOR = new(112, 150, 128, 185);
        internal static readonly Color32 UNRESOLVED = new(133, 133, 133, 200);
        internal static readonly Color32 OTHER = new(150, 145, 127, 105);
        internal static readonly Color32 CANDIDATE = new(213, 157, 73, 220);
        internal static readonly Color32 PRIORITY = new(246, 209, 98, 245);
        internal static readonly Color32 LOW_RISE = new(247, 235, 174, 235);
        internal static readonly Color32 HIGH_RISE = new(151, 60, 42, 245);

        private readonly byte[] _class;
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
        internal long ResultBytes => 13L * _class.LongLength;

        internal Classification ClassAt(int i) => (Classification)_class[i];
        internal float RiseAt(int i) => _rise[i];
        internal float ScoreAt(int i) => _score[i];
        internal int ComponentAt(int i) => _component[i];
        internal long AreaUnits(Classification kind) => _units[(int)kind];

        private ValleyExpansionPotential(TerrainContours input, float gradePercent,
            float riseScale, float scoreCutoff, float minimumArea)
        {
            Input = input;
            GradePercent = gradePercent;
            RiseScale = riseScale;
            ScoreCutoff = scoreCutoff;
            MinimumArea = minimumArea;
            var n = checked(input.Morphology.Width * input.Morphology.Depth);
            _class = new byte[n];
            _rise = new float[n];
            _score = new float[n];
            _component = new int[n];
            Array.Fill(_rise, float.NaN);
            Array.Fill(_score, float.NaN);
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

        private bool ProtectedBarrier(int i, TerrainMorphology.Cell b)
        {
            if (b.Kind == TerrainMorphology.Landform.RidgeOrSummit || Input.RidgeAt(i) != 0)
                return true;
            var coast = Input.Coast;
            // Preserve actual steep/unresolved inland frontage; propagated
            // datum alone is not a shoreline. For ocean retain applied
            // non-gentle profiles and unregistered frontage, not sea-level edits.
            if (float.IsFinite(Input.Morphology.InlandShoreHeightAt(i))
                && coast.InlandKindAt(i) == CoastalMorphology.InlandShoreKind.SteepOrUnresolved)
                return true;
            var c = coast.GetCell(i);
            return c.Frontage && (c.CrossingIndex < 0 || (c.CoastKind != 1 && c.CoastKind != 4));
        }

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
            for (var i = 0; i < _class.Length; i++)
            {
                if ((i & 65535) == 0) Progress("Register original terrain evidence", 0.24d * i / _class.Length);
                var b = m.GetCell(i);
                if (b.LandUnits == 0) continue;
                if (ProtectedBarrier(i, b) || Input.IsPrimaryFloor(i) || Input.IsTributaryFloor(i))
                {
                    _class[i] = (byte)Classification.Protected;
                    continue;
                }
                var grade = Grade(i, b);
                if (!double.IsFinite(grade))
                {
                    _class[i] = (byte)Classification.Unresolved;
                    continue;
                }
                var p = Input.ValleyPositionAt(i);
                var gentle = grade <= goal;
                if (gentle)
                {
                    _class[i] = (byte)Classification.Gentle;
                    if (!float.IsFinite(p)) GentleWithoutPositionUnits += b.LandUnits;
                    if (Input.Coast.GetCell(i).Kind == TerrainMorphology.Landform.CoastalLowland)
                        CoastalGentleUnits += b.LandUnits;
                }
                else if (Input.IsConnectedBottom(i))
                    _class[i] = (byte)Classification.Interior;
                else
                    _class[i] = (byte)(float.IsFinite(p) ? Classification.Other : Classification.Unresolved);

                if (Input.WatershedAt(i) == 0 || !float.IsFinite(p) || p <= LOWER_POSITION)
                    continue;
                var upper = Input.UpperReferenceAt(i);
                var relative = Input.RelativeAt(i);
                if (upper < 0 || !float.IsFinite(relative) || relative < -mismatch)
                {
                    if (!gentle) _class[i] = (byte)Classification.Unresolved;
                    continue;
                }
                var lower = (double)b.MeanHeight - relative;
                var range = m.GetCell(upper).MeanHeight - lower;
                if (!double.IsFinite(range) || range < minimumRelief)
                {
                    if (!gentle) _class[i] = (byte)Classification.Unresolved;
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

        private void Grow(byte[] evidence, int[] queue, bool favourable)
        {
            var flag = favourable ? FAVOURABLE : REACHED;
            var start = favourable ? 0.45d : 0.24d;
            var tail = 0;
            var n = _class.Length;
            // A seed is a real neighbouring hillside cell of connected bottom.
            // No dependence on WallAt or UpperWallAt, nor contour endpoints.
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Register connected lower hillside starts", start + 0.08d * i / n);
                if (!Input.IsConnectedBottom(i)
                    || ProtectedBarrier(i, Input.Morphology.GetCell(i))) continue;
                for (var dir = 0; dir < 4; dir++)
                {
                    var j = Neighbour(i, dir);
                    if (!Connected(i, j, dir) || (evidence[j] & flag) != 0
                        || !Eligible(j, favourable)) continue;
                    evidence[j] |= flag;
                    queue[tail++] = j;
                }
            }
            for (var head = 0; head < tail; head++)
            {
                if ((head & 65535) == 0) Progress(favourable
                    ? "Grow connected favourable hillside" : "Grow connected hillside evidence",
                    start + 0.08d + 0.13d * head / n);
                var i = queue[head];
                for (var dir = 0; dir < 4; dir++)
                {
                    var j = Neighbour(i, dir);
                    if (!Connected(i, j, dir) || (evidence[j] & flag) != 0
                        || !Eligible(j, favourable)) continue;
                    evidence[j] |= flag;
                    queue[tail++] = j;
                }
            }
        }

        private void LabelPriority(byte[] evidence, int[] queue)
        {
            var m = Input.Morphology;
            var n = _class.Length;
            var work = 0;
            for (var seed = 0; seed < n; seed++)
            {
                if ((seed & 65535) == 0) Progress("Measure connected opportunity regions", 0.66d + 0.14d * seed / n);
                if ((evidence[seed] & (FAVOURABLE | VISITED)) != FAVOURABLE) continue;
                var tail = 1;
                queue[0] = seed;
                evidence[seed] |= VISITED;
                long units = 0;
                for (var head = 0; head < tail; head++)
                {
                    if ((work++ & 65535) == 0) Progress("Measure connected opportunity regions", 0.66d + 0.14d * seed / n);
                    var i = queue[head];
                    if (ClassAt(i) != Classification.Gentle) units += m.GetCell(i).LandUnits;
                    for (var dir = 0; dir < 4; dir++)
                    {
                        var j = Neighbour(i, dir);
                        if (!Connected(i, j, dir)
                            || (evidence[j] & (FAVOURABLE | VISITED)) != FAVOURABLE) continue;
                        evidence[j] |= VISITED;
                        queue[tail++] = j;
                    }
                }
                if (units == 0) continue;
                if (m.AreaFromUnits(units) < MinimumArea)
                {
                    SmallComponents++;
                    continue;
                }
                PriorityComponents++;
                LargestPriorityUnits = Math.Max(LargestPriorityUnits, units);
                for (var k = 0; k < tail; k++)
                {
                    if ((k & 65535) == 0) Progress("Register priority region", 0.66d + 0.14d * seed / n);
                    var i = queue[k];
                    if (ClassAt(i) == Classification.Gentle) continue;
                    _class[i] = (byte)Classification.Priority;
                    _component[i] = seed + 1;
                }
            }
        }

        private void FinalizeClasses(byte[] evidence)
        {
            var m = Input.Morphology;
            for (var i = 0; i < _class.Length; i++)
            {
                if ((i & 65535) == 0) Progress("Account for all terrestrial area", 0.80d + 0.05d * i / _class.Length);
                var b = m.GetCell(i);
                if (b.LandUnits == 0) continue;
                if (ClassAt(i) == Classification.Other && float.IsFinite(_score[i]))
                {
                    if ((evidence[i] & REACHED) != 0) _class[i] = (byte)Classification.Candidate;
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

        private static Color32 RegionColour(int id)
        {
            var h = unchecked((uint)id * 2654435761u);
            h ^= h >> 16;
            return new Color32((byte)(90 + (h & 127)),
                (byte)(90 + ((h >> 8) & 127)), (byte)(90 + ((h >> 16) & 127)), 235);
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
                var gentle = Input.Coast.GetCell(i).Kind == TerrainMorphology.Landform.CoastalLowland
                    ? COAST_GENTLE : GENTLE;
                result[0][p] = kind switch
                {
                    Classification.Protected => PROTECTED,
                    Classification.Gentle => gentle,
                    Classification.Interior => INTERIOR,
                    Classification.Unresolved => UNRESOLVED,
                    Classification.Other => OTHER,
                    Classification.Candidate => CANDIDATE,
                    Classification.Priority => PRIORITY,
                    _ => default
                };
                if (kind == Classification.Candidate || kind == Classification.Priority)
                    result[1][p] = (Color32)Color.Lerp(LOW_RISE, HIGH_RISE, Mathf.Clamp01(_rise[i] / RiseScale));
                if (kind == Classification.Priority) result[2][p] = RegionColour(_component[i]);
                if (kind == Classification.Gentle)
                {
                    result[2][p] = gentle;
                    result[3][p] = gentle;
                }
                else if (kind == Classification.Protected) result[3][p] = PROTECTED;
                else if (kind == Classification.Unresolved) result[3][p] = UNRESOLVED;
            }
            return result;
        }

        internal static ValleyExpansionPotential Build(TerrainContours input,
            float gradePercent, float riseScale, float scoreCutoff, float minimumArea,
            out Color32[][] pixels)
        {
            if (!float.IsFinite(gradePercent) || gradePercent < 1f || gradePercent > 15f
                || !float.IsFinite(riseScale) || riseScale < 5f || riseScale > 200f
                || !float.IsFinite(scoreCutoff) || scoreCutoff < .05f || scoreCutoff > .95f
                || !float.IsFinite(minimumArea) || minimumArea < .01f || minimumArea > 2f)
                throw new ArgumentOutOfRangeException(nameof(gradePercent), "Invalid expansion review settings.");
            var watch = Stopwatch.StartNew();
            var result = new ValleyExpansionPotential(input, gradePercent, riseScale, scoreCutoff, minimumArea);
            var evidence = new byte[result._class.Length];
            var queue = new int[result._class.Length];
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
