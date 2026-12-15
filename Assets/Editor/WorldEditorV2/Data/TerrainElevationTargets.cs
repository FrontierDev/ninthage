using System;
using System.Diagnostics;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    internal sealed class TerrainElevationTargets
    {
        internal const double DEFAULT_GRADE_PERCENT = 2d;
        internal const double DEFAULT_REVIEW_LIMIT = 10d;
        internal const double DEFAULT_CHANGE_LIMIT = 20d;
        private const int MAX_SWEEPS = 48;
        private const double UPDATE_TOLERANCE = 0.005d;
        private const double TERRAIN_WEIGHT = 8d, BOUNDARY_WEIGHT = 12d, AXIS_WEIGHT = 2d;
        private const double RELIEF_START = 0.08d, RELIEF_FULL = 0.25d;
        private const double CORRECTION_GRADE = 0.10d, BOUNDARY_CORRECTION_GRADE = 0.04d;
        private const double NEW_GRADE_ALLOWANCE = 0.02d;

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
            None, Shoreline, Terminal
        }

        internal readonly struct Settings : IEquatable<Settings>
        {
            internal readonly double GradePercent, ReviewLimit, ChangeLimit;
            internal double Grade => GradePercent / 100d;

            internal Settings(double gradePercent, double reviewLimit, double changeLimit)
            {
                GradePercent = gradePercent;
                ReviewLimit = reviewLimit;
                ChangeLimit = changeLimit;
            }

            public bool Equals(Settings other)
                => GradePercent.Equals(other.GradePercent) && ReviewLimit.Equals(other.ReviewLimit)
                    && ChangeLimit.Equals(other.ChangeLimit);
            public override bool Equals(object obj) => obj is Settings other && Equals(other);
            public override int GetHashCode() => HashCode.Combine(GradePercent, ReviewLimit, ChangeLimit);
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
        internal int AssistedAxisEdges { get; private set; }
        internal int UphillBefore { get; private set; }
        internal int UphillAfter { get; private set; }
        internal int OverGradeBefore { get; private set; }
        internal int OverGradeAfter { get; private set; }
        internal int AxisBelowSeaBefore { get; private set; }
        internal int AxisBelowSeaAfter { get; private set; }
        internal double MinSurface { get; private set; } = double.NaN;
        internal double MinAxis { get; private set; } = double.NaN;
        internal double MaxAbsChange { get; private set; }
        internal int Sweeps { get; private set; }
        internal double LastMaxUpdate { get; private set; }
        internal bool SmallUpdates { get; private set; }
        internal double InitialEnergy { get; private set; }
        internal double FinalEnergy { get; private set; }
        private readonly Profile[] _profiles;
        private readonly long[] _areaBySurface = new long[5];

        internal long ResultBytes => 32L * _canonical.Length + 26L * _axis.Length
            + 48L * _profiles.Length + 4L * _profilePreview.Length + 40L;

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
            return checked(160L * morphology.Width * morphology.Depth
                + 96L * network.SelectedSamples + 128L * network.SegmentCount
                + 40L * g.PreviewWidth * g.PreviewDepth + 128L * 1024L * 1024L);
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

        private struct Face
        {
            internal double Weight, Wanted, Lower, Upper;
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

        private void MarkCandidates(float[] weight, double[] lower)
        {
            var sea = (double)Coast.Coast.Applied.Sea;
            var n = _target.Length;
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Mark candidate land", 0.24d + 0.05d * i / n);
                var b = Morphology.GetCell(i);
                weight[i] = b.LandFraction;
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

        private double PreferredJump(double jump, double distance)
        {
            var limited = Math.Clamp(jump, -Applied.Grade * distance, Applied.Grade * distance);
            var t = Math.Clamp((Math.Abs(jump) / distance - RELIEF_START)
                / (RELIEF_FULL - RELIEF_START), 0d, 1d);
            t = t * t * (3d - 2d * t);
            return limited + t * (jump - limited);
        }

        private void CollectAxisHints(Face[] east, Face[] north)
        {
            var w = Morphology.Width;
            for (var id = 1; id <= Network.SegmentCount; id++)
            {
                var s = Network.GetSegment(id);
                var end = s.First + s.Count - 1;
                var junction = s.DownstreamID == 0 ? -1 : Network.GetSegment(s.DownstreamID).First;
                for (var slot = s.First; slot <= end; slot++)
                {
                    if ((slot & 65535) == 0)
                        Progress("Collect local valley direction", 0.30d + 0.04d * slot / Math.Max(1, _canonical.Length));
                    var next = slot < end ? slot + 1 : junction;
                    if (next < 0) continue;
                    AxisEdges++;
                    var a = AnalysisCell(_canonical[slot]);
                    var b = AnalysisCell(_canonical[next]);
                    if (a == b || !Editable(a) || !Editable(b)) continue;

                    var lo = Math.Min(a, b);
                    var hi = Math.Max(a, b);
                    var horizontal = hi - lo == 1 && lo / w == hi / w;
                    var vertical = !horizontal && hi - lo == w;
                    if (!horizontal && !vertical) continue;
                    if (!Morphology.CanConnect(lo, hi, horizontal ? 0 : 1)) continue;

                    var length = EdgeLength(_canonical[slot], _canonical[next]);
                    var drop = (double)_existing[slot] - _existing[next];
                    var preferred = drop < 0d ? 0d : PreferredJump(drop, length);
                    // d_down - d_up = original drop - preferred drop.
                    var wanted = (drop - preferred) * (a == lo ? 1d : -1d);
                    ref var f = ref (horizontal ? ref east[lo] : ref north[lo]);
                    f.Weight += 1d;
                    f.Wanted += wanted;
                    AssistedAxisEdges++;
                }
            }
        }

        private Face MakeFace(int i, int j, int direction, Face hints, float[] weight)
        {
            var aEditable = Editable(i);
            var bEditable = Editable(j);
            if ((!aEditable && !bEditable) || !Morphology.CanConnect(i, j, direction))
                return default;
            var a = Morphology.GetCell(i);
            var b = Morphology.GetCell(j);
            var dx = b.LandX - a.LandX;
            var dz = b.LandZ - a.LandZ;
            var length = Math.Sqrt(dx * dx + dz * dz);
            if (length <= 0d) return default; // coincident coarse centroids, no resolved edge
            var jump = (double)b.MeanHeight - a.MeanHeight;
            var boundary = !aEditable || !bEditable;
            var fraction = Math.Min(weight[i], weight[j]);
            var baseWeight = fraction * (boundary ? BOUNDARY_WEIGHT : TERRAIN_WEIGHT);
            var wanted = boundary ? 0d : PreferredJump(jump, length) - jump;
            var axisWeight = !boundary && hints.Weight > 0d ? AXIS_WEIGHT * fraction : 0d;
            if (axisWeight > 0d)
                wanted = (baseWeight * wanted + axisWeight * (hints.Wanted / hints.Weight))
                    / (baseWeight + axisWeight);

            var cap = length * (boundary ? BOUNDARY_CORRECTION_GRADE : CORRECTION_GRADE);
            var maxJump = Math.Max(Math.Abs(jump) + NEW_GRADE_ALLOWANCE * length, Applied.Grade * length);
            return new Face
            {
                Weight = baseWeight + axisWeight,
                Wanted = wanted,
                Lower = Math.Max(-cap, -maxJump - jump),
                Upper = Math.Min(cap, maxJump - jump)
            };
        }

        private int BuildFaces(Face[] east, Face[] north, float[] weight, int[] active)
        {
            var w = Morphology.Width;
            var d = Morphology.Depth;
            var n = _target.Length;
            var count = 0;
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Build local terrain constraints", 0.34d + 0.10d * i / n);
                if (Editable(i)) active[count++] = i;
                var x = i % w;
                var z = i / w;
                if (x + 1 < w) east[i] = MakeFace(i, i + 1, 0, east[i], weight);
                if (z + 1 < d) north[i] = MakeFace(i, i + w, 1, north[i], weight);
            }
            return count;
        }

        private void Relax(Face[] east, Face[] north, float[] weight, double[] lower,
            double[] shift, int[] active, int count)
        {
            var w = Morphology.Width;
            var d = Morphology.Depth;
            var stable = 0;
            for (var sweep = 0; sweep < MAX_SWEEPS; sweep++)
            {
                var fraction = 0.44d + 0.34d * sweep / MAX_SWEEPS;
                Progress("Fit local terrain gradients", fraction);
                var maxUpdate = 0d;
                for (var p = 0; p < count; p++)
                {
                    if ((p & 65535) == 0)
                        Progress("Fit local terrain gradients", fraction + 0.34d / MAX_SWEEPS * p / Math.Max(1, count));
                    var i = active[(sweep & 1) == 0 ? p : count - 1 - p];
                    var x = i % w;
                    var z = i / w;
                    var lo = lower[i];
                    var hi = Applied.ChangeLimit;
                    var numerator = 0d;
                    double denominator = weight[i]; // fidelity to original: desired correction zero

                    void Add(Face face, int j, bool currentIsFirst)
                    {
                        if (face.Weight <= 0d) return;
                        var neighbour = shift[j];
                        if (currentIsFirst)
                        {
                            numerator += face.Weight * (neighbour - face.Wanted);
                            lo = Math.Max(lo, neighbour - face.Upper);
                            hi = Math.Min(hi, neighbour - face.Lower);
                        }
                        else
                        {
                            numerator += face.Weight * (neighbour + face.Wanted);
                            lo = Math.Max(lo, neighbour + face.Lower);
                            hi = Math.Min(hi, neighbour + face.Upper);
                        }
                        denominator += face.Weight;
                    }

                    if (x + 1 < w) Add(east[i], i + 1, true);
                    if (z + 1 < d) Add(north[i], i + w, true);
                    if (x > 0) Add(east[i - 1], i - 1, false);
                    if (z > 0) Add(north[i - w], i - w, false);

                    // Previous shift is feasible. A materially empty interval is a bug,
                    // not permission to violate the hard geometric constraints.
                    if (lo > hi)
                    {
                        if (lo - hi > 1e-8d)
                            throw new InvalidDataException("Inconsistent local terrain constraints.");
                        continue; // floating point roundoff at an active bound
                    }
                    var value = Math.Clamp(numerator / denominator, lo, hi);
                    maxUpdate = Math.Max(maxUpdate, Math.Abs(value - shift[i]));
                    shift[i] = value;
                }
                Sweeps = sweep + 1;
                LastMaxUpdate = maxUpdate;
                stable = maxUpdate <= UPDATE_TOLERANCE ? stable + 1 : 0;
                if (stable >= 2)
                {
                    SmallUpdates = true;
                    break;
                }
            }
        }

        private void MeasureEnergy(Face[] east, Face[] north, float[] weight, double[] shift)
        {
            var w = Morphology.Width;
            var d = Morphology.Depth;
            var n = _target.Length;
            double initial = 0d, final = 0d;
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Measure local objective", 0.78d + 0.01d * i / n);
                final += weight[i] * shift[i] * shift[i];
                void Add(Face face, int j)
                {
                    if (face.Weight <= 0d) return;
                    initial += face.Weight * face.Wanted * face.Wanted;
                    var error = shift[j] - shift[i] - face.Wanted;
                    final += face.Weight * error * error;
                }
                if (i % w + 1 < w) Add(east[i], i + 1);
                if (i / w + 1 < d) Add(north[i], i + w);
            }
            InitialEnergy = initial;
            FinalEnergy = final;
        }

        private void FitSurfaces()
        {
            var n = _target.Length;
            var east = new Face[n];
            var north = new Face[n];
            var weight = new float[n];
            var lower = new double[n];
            var shift = new double[n];
            var active = new int[n];
            MarkCandidates(weight, lower);
            CollectAxisHints(east, north);
            var count = BuildFaces(east, north, weight, active);
            Relax(east, north, weight, lower, shift, active, count);
            MeasureEnergy(east, north, weight, shift);

            for (var p = 0; p < count; p++)
            {
                if ((p & 65535) == 0)
                    Progress("Finalize bounded corrections", 0.79d + 0.01d * p / Math.Max(1, count));
                var i = active[p];
                _target[i] += shift[i];
            }
            // Held candidates retain original means; excluded cells retain NaN.
            // All scratch above is local to this operation, never exposed/persisted.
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
                var allowance = Math.Max(original, Applied.Grade * length);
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
                Mathf.Clamp01((float)(Math.Abs(delta) / Applied.ReviewLimit)));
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
            var pixels = new Color32[6][];
            for (var v = 0; v < pixels.Length; v++) pixels[v] = new Color32[checked(pw * pd)];
            for (var z = 0; z < pd; z++)
            {
                if ((z & 31) == 0) Progress("Render elevation proposals", 0.92d + 0.05d * z / pd);
                for (var x = 0; x < pw; x++)
                {
                    var p = z * pw + x;
                    if (!Morphology.IsPreviewLand(p)) continue;
                    var i = Morphology.PreviewCell(x, z);
                    if (_surface[i] == 0) continue;
                    pixels[1][p] = ElevationColour(_target[i]);
                    var delta = _target[i] - Morphology.GetCell(i).MeanHeight;
                    pixels[2][p] = ChangeColour(delta);
                    pixels[3][p] = Math.Abs(delta) > Applied.ReviewLimit ? REVIEW_EXCEEDED : REVIEW_WITHIN;
                    pixels[4][p] = SeamColour(_newExcess[i]);
                    pixels[5][p] = GradeColour(_afterGrade[i]);
                }
            }

            for (var slot = 0; slot < _canonical.Length; slot++)
            {
                if ((slot & 65535) == 0)
                    Progress("Render longitudinal profiles", 0.97d + 0.02d * slot / Math.Max(1, _canonical.Length));
                var index = _canonical[slot];
                var x = DrainageFields.MapIndex(index % g.Width, g.Width, pw);
                var z = DrainageFields.MapIndex(index / g.Width, g.Depth, pd);
                var p = z * pw + x;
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
                || !double.IsFinite(settings.ChangeLimit)
                || settings.ChangeLimit < 5d || settings.ChangeLimit > 60d)
                throw new ArgumentOutOfRangeException(nameof(settings));
            var error = AdmissionError(morphology, coast, network);
            if (error != null) throw new InvalidOperationException(error);
            var watch = Stopwatch.StartNew();
            var result = new TerrainElevationTargets(morphology, coast, network, settings);
            result.ReadProfiles();
            result.ProjectAxes();
            result.FitSurfaces();
            result.MeasureSurfaces();
            result.MeasureProfiles();
            pixels = result.MakePreviews();
            result.Seconds = watch.Elapsed.TotalSeconds;
            return result;
        }
    }
}
