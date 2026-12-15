using System;
using System.Diagnostics;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    internal sealed class ValleyTerraceProposal
    {
        internal const int VIEW_COUNT = 4;
        internal const float DEFAULT_STEP = 40f, DEFAULT_CUT = 30f, DEFAULT_TRANSITION = 45f;
        internal const int DEFAULT_WIDTH = 256;
        private const double FLOOR_FRACTION = 0.70d, RESIDUAL = 0.10d;
        private const double EPSILON = 0.000001d;
        internal static readonly Color32 FLOOR = new(53, 161, 98, 255);
        internal static readonly Color32 EXISTING = new(36, 105, 66, 255);
        internal static readonly Color32 TRANSITION = new(202, 139, 43, 255);
        internal static readonly Color32 LIMITED = new(170, 90, 68, 255);
        internal static readonly Color32 HELD = new(100, 79, 133, 255);
        internal static readonly Color32 LOW_CUT = new(250, 229, 164, 255);
        internal static readonly Color32 HIGH_CUT = new(159, 44, 29, 255);
        internal static readonly Color32 LOW_GRADE = new(52, 152, 86, 255);
        internal static readonly Color32 MID_GRADE = new(229, 174, 54, 255);
        internal static readonly Color32 HIGH_GRADE = new(150, 73, 51, 255);
        internal static readonly Color32 LOST = new(183, 56, 122, 255);

        internal enum Form : byte { Water, Held, Unchanged, ExistingFloor, NewFloor, Transition, Limited }
        private readonly double[] _cut;
        private readonly int[] _band;
        private readonly byte[] _form, _width;
        internal ValleyExpansionPotential Input { get; }
        internal float Step { get; }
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
        internal double RequestedVolume { get; private set; }
        internal double CutVolume { get; private set; }
        internal double LargestCut { get; private set; }
        internal double MinHeight { get; private set; } = double.PositiveInfinity;
        internal double MaxHeight { get; private set; } = double.NegativeInfinity;
        internal double Seconds { get; private set; }
        internal long ResultBytes => 14L * _cut.LongLength;
        internal double CutAt(int i) => _cut[i];
        internal double HeightAt(int i) => Input.Input.Morphology.GetCell(i).MeanHeight - _cut[i];
        internal int BandAt(int i) => _band[i];
        internal Form FormAt(int i) => (Form)_form[i];
        internal bool WidthBeforeAt(int i) => (_width[i] & 1) != 0;
        internal bool WidthAfterAt(int i) => (_width[i] & 2) != 0;

        private ValleyTerraceProposal(ValleyExpansionPotential input, float step,
            float maximumCut, float transitionPercent, int minimumWidth)
        {
            Input = input;
            Step = step;
            MaximumCut = maximumCut;
            TransitionPercent = transitionPercent;
            MinimumWidth = minimumWidth;
            var m = input.Input.Morphology;
            var n = checked(m.Width * m.Depth);
            _cut = new double[n];
            _band = new int[n];
            Array.Fill(_band, -1);
            _form = new byte[n];
            _width = new byte[n];
        }

        internal static long EstimatedWorkingBytes(ValleyExpansionPotential input)
        {
            var m = input.Input.Morphology;
            var g = m.Input.Grid;
            // Retained 14/cell, temporary reference buffers 24/cell,
            // heap/positions 8/cell, grade/width work and queues, plus margin.
            return checked(72L * m.Width * m.Depth
                + 48L * g.PreviewWidth * g.PreviewDepth + 64L * 1024L * 1024L);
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

        private bool DatumFace(int i, int j, int dir)
        {
            var t = Input.Input;
            return Face(i, j, dir) && t.WatershedAt(i) != 0
                && t.WatershedAt(i) == t.WatershedAt(j)
                && t.RawCatchmentAt(i) == t.RawCatchmentAt(j)
                && (t.RidgeAt(i) & (1 << dir)) == 0;
        }

        private bool IsFloor(int i)
            => Input.Input.IsPrimaryFloor(i) || Input.Input.IsTributaryFloor(i);

        private bool Editable(int i, TerrainMorphology.Cell b)
        {
            var kind = Input.ClassAt(i);
            return (kind == ValleyExpansionPotential.Classification.Interior
                    || kind == ValleyExpansionPotential.Classification.Candidate
                    || kind == ValleyExpansionPotential.Classification.Priority)
                && b.HasConnectedLand && !b.IsMixed && float.IsFinite(b.MeanHeight)
                && !Input.Input.Coast.GetCell(i).Frontage
                && !float.IsFinite(Input.Input.Morphology.InlandShoreHeightAt(i));
        }

        private void RequestCuts()
        {
            var t = Input.Input;
            var m = t.Morphology;
            var n = _cut.Length;
            var source = new double[n];
            var datum = new double[n];
            var next = new double[n];
            Array.Fill(source, double.NaN);
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Register original drainage-relative datum", 0.05d * i / n);
                var b = m.GetCell(i);
                if (!b.HasConnectedLand || !float.IsFinite(b.MeanHeight)
                    || t.WatershedAt(i) == 0) continue;
                if (IsFloor(i)) source[i] = b.MeanHeight;
                else if (float.IsFinite(t.RelativeAt(i)) && float.IsFinite(t.ValleyPositionAt(i))
                    && t.RelativeAt(i) >= 0f)
                    source[i] = (double)b.MeanHeight - t.RelativeAt(i);
            }
            Array.Copy(source, datum, n);
            // Bound reference reconciliation to one quarter step from original.
            // Fixed seeds and raw catchment identity preserve local descent;
            // the actual final face fit below guarantees coarse edge order.
            for (var pass = 0; pass < 8; pass++)
            {
                for (var i = 0; i < n; i++)
                {
                    if ((i & 65535) == 0) Progress("Reconcile local terrace datum", .05d + .12d * (pass + i / (double)n) / 8d);
                    var b = source[i];
                    next[i] = b;
                    if (!double.IsFinite(b) || IsFloor(i)) continue;
                    var sum = 2d * b;
                    var weight = 2d;
                    for (var dir = 0; dir < 4; dir++)
                    {
                        var j = Neighbour(i, dir);
                        if (!DatumFace(i, j, dir) || !double.IsFinite(datum[j])) continue;
                        sum += datum[j];
                        weight++;
                    }
                    next[i] = Math.Min(m.GetCell(i).MeanHeight,
                        Math.Clamp(sum / weight, b - Step * .25d, b + Step * .25d));
                }
                (datum, next) = (next, datum);
            }

            var sea = (double)t.Coast.Coast.Applied.Sea;
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Lay continuous relative-elevation terraces", .17d + .07d * i / n);
                var b = m.GetCell(i);
                if (b.LandUnits == 0) continue;
                _form[i] = (byte)Form.Held;
                if (!Editable(i, b) || !double.IsFinite(datum[i])) continue;
                _form[i] = (byte)Form.Unchanged;
                EligibleUnits += b.LandUnits;
                var r = Math.Max(0d, b.MeanHeight - datum[i]);
                var band = checked((int)Math.Floor(r / Step));
                var q = r - band * (double)Step;
                _band[i] = band;
                var a = FLOOR_FRACTION * Step;
                var cut = (1d - RESIDUAL) * q;
                if (q > a)
                {
                    var x = (q - a) / (Step - a);
                    // Continuous at the two interval endpoints; no upward
                    // overshoot. Floor is gently rising, transition steeper.
                    cut *= 1d - x * x * (3d - 2d * x);
                }
                var score = Input.ScoreAt(i);
                var cap = MaximumCut * (float.IsFinite(score) ? .5d + .5d * score : 1d);
                var datumLimit = sea;
                var inland = t.Coast.InlandDatumAt(i);
                if (float.IsFinite(inland)) datumLimit = Math.Max(datumLimit, inland);
                _cut[i] = Math.Min(cut, Math.Min(cap, Math.Max(0d, b.MeanHeight - datumLimit)));
                // Actual terrestrial area, not full-cell area.
                RequestedVolume += _cut[i] * m.AreaFromUnits(b.LandUnits) * 1000000d;
            }
        }

        // Indexed minimum heap with stable index tie break. Each cell appears
        // at most once; decrease-key changes its position, no duplicate pushes.
        private sealed class CutHeap
        {
            private readonly double[] _value;
            private readonly int[] _heap, _position;
            internal int Count { get; private set; }

            internal CutHeap(double[] value)
            {
                _value = value;
                _heap = new int[value.Length];
                _position = new int[value.Length];
                Count = value.Length;
                for (var i = 0; i < Count; i++)
                {
                    if ((i & 65535) == 0) Progress("Prepare connected-face fit", .24d);
                    _heap[i] = _position[i] = i;
                }
                for (var i = Count / 2 - 1; i >= 0; i--)
                {
                    if ((i & 65535) == 0) Progress("Prepare connected-face fit", .24d);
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
                if (p < 0) throw new InvalidOperationException("Settled terrace cut decreased.");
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

        private void FitConnectedFaces()
        {
            var m = Input.Input.Morphology;
            var heap = new CutHeap(_cut);
            var n = _cut.Length;
            while (heap.Count > 0)
            {
                if ((heap.Count & 65535) == 0) Progress("Fit cuts to connected original terrain", .24d + .34d * (n - heap.Count) / n);
                var i = heap.Pop();
                var a = m.GetCell(i);
                if (!a.HasConnectedLand || !float.IsFinite(a.MeanHeight)) continue;
                for (var dir = 0; dir < 4; dir++)
                {
                    var j = Neighbour(i, dir);
                    if (!Face(i, j, dir)) continue;
                    var b = m.GetCell(j);
                    if (!float.IsFinite(b.MeanHeight)) continue;
                    var d = (double)b.MeanHeight - a.MeanHeight;
                    var distance = Distance(a, b);
                    // Invalid centroid distance cannot justify any additional
                    // height difference. Equal original height also held equal.
                    var cost = d > 0d ? .95d * d
                        : d < 0d && double.IsFinite(distance) && distance > 0d
                            ? Math.Max(0d, TransitionPercent * .01d * distance + d) : 0d;
                    heap.Decrease(j, _cut[i] + cost);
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
            for (var dir = 0; dir < 4; dir++)
            {
                var j = Neighbour(i, dir);
                if (!Face(i, j, dir)) continue;
                var b = m.GetCell(j);
                if (!float.IsFinite(b.MeanHeight)) continue;
                var d = Distance(a, b);
                if (!double.IsFinite(d) || d <= 0d) continue;
                var delta = (double)b.MeanHeight - a.MeanHeight;
                if (proposed) delta += _cut[i] - _cut[j];
                grade = Math.Max(grade, Math.Abs(delta) / d);
                count++;
            }
            return count > 0 ? grade : double.NaN;
        }

        private void MeasureWidth(bool proposed, byte bit)
        {
            var m = Input.Input.Morphology;
            var n = _cut.Length;
            var gentle = new byte[n];
            var distance = new int[n];
            var queue = new int[n];
            Array.Fill(distance, -1);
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
            // Conservative discrete opening: erode by graph distance from
            // all non-gentle/disconnected/world-edge faces, then dilate back
            // within gentle land by the same radius. No square seed patches.
            var tail = 0;
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Locate gentle-region margins", start + .03d);
                if (gentle[i] == 0) continue;
                for (var dir = 0; dir < 4; dir++)
                {
                    var j = Neighbour(i, dir);
                    if (Face(i, j, dir) && gentle[j] != 0) continue;
                    distance[i] = 0;
                    queue[tail++] = i;
                    break;
                }
            }
            var radius = (MinimumWidth + 2 * TerrainMorphology.CELL_SIZE - 1) / (2 * TerrainMorphology.CELL_SIZE);
            for (var head = 0; head < tail; head++)
            {
                if ((head & 65535) == 0) Progress("Measure interior support distance", start + .04d);
                var i = queue[head];
                if (distance[i] >= radius) continue;
                for (var dir = 0; dir < 4; dir++)
                {
                    var j = Neighbour(i, dir);
                    if (!Face(i, j, dir) || gentle[j] == 0 || distance[j] >= 0) continue;
                    distance[j] = distance[i] + 1;
                    queue[tail++] = j;
                }
            }
            tail = 0;
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Register width-supported cores", start + .06d);
                if (gentle[i] != 0 && (distance[i] < 0 || distance[i] >= radius))
                {
                    queue[tail++] = i;
                    _width[i] |= bit;
                    distance[i] = 0;
                }
                else distance[i] = -1;
            }
            for (var head = 0; head < tail; head++)
            {
                if ((head & 65535) == 0) Progress("Recover connected supported gentle land", start + .07d);
                var i = queue[head];
                if (distance[i] >= radius) continue;
                for (var dir = 0; dir < 4; dir++)
                {
                    var j = Neighbour(i, dir);
                    if (!Face(i, j, dir) || gentle[j] == 0 || distance[j] >= 0) continue;
                    distance[j] = distance[i] + 1;
                    _width[j] |= bit;
                    queue[tail++] = j;
                }
            }
            // Label supported connected regions, not arbitrary terrace seeds.
            long units = 0, largest = 0;
            var regions = 0;
            var processed = 0;
            Array.Clear(gentle, 0, n);
            for (var seed = 0; seed < n; seed++)
            {
                if ((seed & 65535) == 0) Progress("Measure connected gentle regions", start + .10d);
                if ((_width[seed] & bit) == 0 || gentle[seed] != 0) continue;
                tail = 1;
                queue[0] = seed;
                gentle[seed] = 1;
                long componentUnits = 0;
                for (var head = 0; head < tail; head++)
                {
                    if ((processed++ & 65535) == 0) Progress("Measure connected gentle regions", start + .10d);
                    var i = queue[head];
                    componentUnits += m.GetCell(i).LandUnits;
                    for (var dir = 0; dir < 4; dir++)
                    {
                        var j = Neighbour(i, dir);
                        if (!Face(i, j, dir) || (_width[j] & bit) == 0 || gentle[j] != 0) continue;
                        gentle[j] = 1;
                        queue[tail++] = j;
                    }
                }
                units += componentUnits;
                largest = Math.Max(largest, componentUnits);
                regions++;
            }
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

        private void Finish()
        {
            var m = Input.Input.Morphology;
            var n = _cut.Length;
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Verify proposal and measure changes", .82d + .07d * i / n);
                var b = m.GetCell(i);
                if (b.LandUnits == 0) continue;
                var h = HeightAt(i);
                if (double.IsFinite(h))
                {
                    MinHeight = Math.Min(MinHeight, h);
                    MaxHeight = Math.Max(MaxHeight, h);
                }
                if (_cut[i] > .001d) ModifiedUnits += b.LandUnits;
                CutVolume += _cut[i] * m.AreaFromUnits(b.LandUnits) * 1000000d;
                LargestCut = Math.Max(LargestCut, _cut[i]);
                var before = WidthBeforeAt(i);
                var after = WidthAfterAt(i);
                if (after && !before) GainedWidthUnits += b.LandUnits;
                if (before && !after) LostWidthUnits += b.LandUnits;
                if (FormAt(i) == Form.Held)
                {
                    if (_cut[i] != 0d) throw new InvalidOperationException("Held land changed.");
                    continue;
                }
                if (after) _form[i] = (byte)(before ? Form.ExistingFloor : Form.NewFloor);
                else if (_cut[i] > .001d)
                {
                    var grade = GradeAt(i, true);
                    _form[i] = (byte)(double.IsFinite(grade)
                        && grade <= Input.GradePercent / 100d + EPSILON
                        ? Form.Limited : Form.Transition);
                }
            }

            // Verify each original connected undirected face once. This
            // includes candidate/held, watershed and chunk interfaces.
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Verify connected-face constraints", .89d);
                var a = m.GetCell(i);
                if (!a.HasConnectedLand || !float.IsFinite(a.MeanHeight)) continue;
                for (var dir = 0; dir < 2; dir++)
                {
                    var j = Neighbour(i, dir);
                    if (!Face(i, j, dir)) continue;
                    var b = m.GetCell(j);
                    if (!float.IsFinite(b.MeanHeight)) continue;
                    var d = (double)b.MeanHeight - a.MeanHeight;
                    var after = d + _cut[i] - _cut[j];
                    var length = Distance(a, b);
                    var limit = Math.Abs(d);
                    if (d != 0d && double.IsFinite(length) && length > 0d)
                        limit = Math.Max(limit, TransitionPercent * .01d * length);
                    var signed = d < 0d ? -after : after;
                    if (Math.Abs(after) > limit + EPSILON
                        || d != 0d && signed + EPSILON < .05d * Math.Abs(d))
                        throw new InvalidOperationException("Terrace proposal violates connected-face constraint.");
                }
            }
            if (AfterWidthUnits - BeforeWidthUnits != GainedWidthUnits - LostWidthUnits)
                throw new InvalidOperationException("Terrace width-area accounting differs.");
        }

        internal Color32 FormColour(int i) => FormAt(i) switch
        {
            Form.Held => HELD,
            Form.ExistingFloor => EXISTING,
            Form.NewFloor => FLOOR,
            Form.Transition => TRANSITION,
            Form.Limited => LIMITED,
            _ => default
        };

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
                var dx = (Difference(0) - Difference(2)) / (2d * TerrainMorphology.CELL_SIZE);
                var dz = (Difference(1) - Difference(3)) / (2d * TerrainMorphology.CELL_SIZE);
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
                result[1][p] = WidthBeforeAt(i) && !WidthAfterAt(i) ? LOST
                    : WidthAfterAt(i) && !WidthBeforeAt(i) ? FLOOR
                    : WidthAfterAt(i) ? EXISTING : FormColour(i);
                if (_cut[i] > .001d)
                    result[2][p] = (Color32)Color.Lerp(LOW_CUT, HIGH_CUT, Mathf.Clamp01((float)(_cut[i] / MaximumCut)));
                result[3][p] = grades[i];
            }
            return result;
        }

        internal static ValleyTerraceProposal Build(ValleyExpansionPotential input,
            float step, float maximumCut, float transitionPercent, int minimumWidth, out Color32[][] pixels)
        {
            if (!float.IsFinite(step) || step < 20f || step > 100f
                || !float.IsFinite(maximumCut) || maximumCut < 5f || maximumCut > 80f
                || !float.IsFinite(transitionPercent) || transitionPercent < 10f
                || transitionPercent > 100f || transitionPercent <= input.GradePercent
                || minimumWidth < 128 || minimumWidth > 512 || minimumWidth % TerrainMorphology.CELL_SIZE != 0)
                throw new ArgumentOutOfRangeException(nameof(step), "Invalid terrace proposal settings.");
            var watch = Stopwatch.StartNew();
            var result = new ValleyTerraceProposal(input, step, maximumCut, transitionPercent, minimumWidth);
            result.RequestCuts();
            result.FitConnectedFaces();
            result.MeasureWidth(false, 1);
            result.MeasureWidth(true, 2);
            result.Finish();
            pixels = result.MakePreviews();
            result.Seconds = watch.Elapsed.TotalSeconds;
            return result;
        }
    }
}
