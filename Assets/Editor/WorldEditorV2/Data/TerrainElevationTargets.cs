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
        internal const double DEFAULT_REVIEW_LIMIT = 30d;
        private const double PROFILE_RADIUS = 256d;

        internal enum Surface : byte
        {
            None, ValleyProfile, UnseededLowland, Plain, ElevatedBench
        }

        internal enum Anchor : byte
        {
            Junction, ExistingOcean, CoastalFreeboard, ExistingLake, ExistingEdge
        }

        internal readonly struct Settings : IEquatable<Settings>
        {
            internal readonly double GradePercent, ReviewLimit;
            internal double Grade => GradePercent / 100d;

            internal Settings(double gradePercent, double reviewLimit)
            {
                GradePercent = gradePercent;
                ReviewLimit = reviewLimit;
            }

            public bool Equals(Settings other)
                => GradePercent.Equals(other.GradePercent) && ReviewLimit.Equals(other.ReviewLimit);
            public override bool Equals(object obj) => obj is Settings other && Equals(other);
            public override int GetHashCode() => HashCode.Combine(GradePercent, ReviewLimit);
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
            internal readonly float Existing;
            internal readonly double Target;
            internal readonly int AxisSlot, SourceSlot;
            internal readonly bool Review;

            internal Cell(Surface kind, float existing, double target, int axisSlot,
                int sourceSlot, bool review)
            {
                Kind = kind;
                Existing = existing;
                Target = target;
                AxisSlot = axisSlot;
                SourceSlot = sourceSlot;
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

        private struct RegionFit
        {
            internal double W, X, Z, H, XX, ZZ, XZ, XH, ZH;

            internal void Add(double w, double x, double z, double h)
            {
                W += w;
                X += w * x;
                Z += w * z;
                H += w * h;
                XX += w * x * x;
                ZZ += w * z * z;
                XZ += w * x * z;
                XH += w * x * h;
                ZH += w * z * h;
            }

            internal Plane Solve(double grade)
            {
                var inv = 1d / W;
                var mx = X * inv;
                var mz = Z * inv;
                var mh = H * inv;
                var xx = Math.Max(0d, XX * inv - mx * mx);
                var zz = Math.Max(0d, ZZ * inv - mz * mz);
                var xz = XZ * inv - mx * mz;
                var xh = XH * inv - mx * mh;
                var zh = ZH * inv - mz * mh;
                var trace = xx + zz;
                var det = xx * zz - xz * xz;
                if (trace <= 0d || det <= 1e-10d * trace * trace)
                    return new Plane(mx, mz, mh, 0d, 0d);
                var dx = (zz * xh - xz * zh) / det;
                var dz = (xx * zh - xz * xh) / det;
                var length = Math.Sqrt(dx * dx + dz * dz);
                var cap = grade * TerrainMorphology.CELL_SIZE;
                if (length > cap)
                {
                    dx *= cap / length;
                    dz *= cap / length;
                }
                return new Plane(mx, mz, mh, dx, dz);
            }
        }

        private readonly struct Plane
        {
            private readonly double _x, _z, _h, _dx, _dz;

            internal Plane(double x, double z, double h, double dx, double dz)
            {
                _x = x;
                _z = z;
                _h = h;
                _dx = dx;
                _dz = dz;
            }

            internal double At(double x, double z) => _h + _dx * (x - _x) + _dz * (z - _z);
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

        private readonly int[] _canonical, _segment, _axis, _source, _profilePreview;
        private readonly float[] _existing;
        private readonly double[] _distance, _profileTarget, _target;
        private readonly byte[] _surface;
        private readonly Profile[] _profiles;
        private readonly long[] _areaBySurface = new long[5];

        internal long ResultBytes => 32L * _canonical.Length + 17L * _axis.Length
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
            _source = new int[n];
            _target = new double[n];
            _surface = new byte[n];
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
            return new Cell((Surface)_surface[index], b.MeanHeight, target,
                _axis[index] - 1, _source[index] - 1,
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
            return checked(48L * morphology.Width * morphology.Depth
                + 96L * network.SelectedSamples + 128L * network.SegmentCount
                + 128L * TerrainMorphology.MAX_REGIONS
                + 32L * g.PreviewWidth * g.PreviewDepth + 128L * 1024L * 1024L);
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

        private double TerminalHeight(ValleyNetwork.Segment s, out Anchor anchor)
        {
            var slot = s.First + s.Count - 1;
            var height = (double)_existing[slot];
            if (s.TerminalDirection == DrainageFields.OCEAN_OUTLET)
            {
                anchor = Anchor.ExistingOcean;
                var c = Coast.GetCell(AnalysisCell(_canonical[slot]));
                if (c.MouthIndex != _canonical[slot] || c.MouthCrossingIndex < 0
                    || c.MouthFrontage < 0) return height;
                Coast.Profiles.GetAppliedCrossing(Coast.Coast.Plan, c.MouthCrossingIndex,
                    out _, out _, out var kind, out var profile);
                if (kind != 1 && kind != 4) return height;
                anchor = Anchor.CoastalFreeboard;
                return (double)Coast.Coast.Applied.Sea + profile.Freeboard;
            }

            anchor = s.TerminalDirection == DrainageFields.LAKE_OUTLET
                ? Anchor.ExistingLake : Anchor.ExistingEdge;
            return height;
        }

        private void SolveReach(int id, double[] smoothed, double progress)
        {
            var s = Network.GetSegment(id);
            var first = s.First;
            var end = first + s.Count - 1;
            _distance[first] = 0d;
            for (var i = first + 1; i <= end; i++)
            {
                if ((i & 65535) == 0) Progress("Measure reach", progress);
                _distance[i] = _distance[i - 1] + EdgeLength(_canonical[i - 1], _canonical[i]);
            }

            var lo = first;
            var hi = first;
            double sum = 0d;
            for (var i = first; i <= end; i++)
            {
                if ((i & 65535) == 0) Progress("Smooth reach", progress);
                while (hi <= end && _distance[hi] <= _distance[i] + PROFILE_RADIUS)
                    sum += _existing[hi++];
                while (lo < hi && _distance[lo] < _distance[i] - PROFILE_RADIUS)
                    sum -= _existing[lo++];
                smoothed[i] = sum / (hi - lo);
            }

            Anchor anchor;
            double endHeight, endExisting;
            if (s.DownstreamID == 0)
            {
                endHeight = TerminalHeight(s, out anchor);
                endExisting = _existing[end];
                _profileTarget[end] = endHeight;
            }
            else
            {
                anchor = Anchor.Junction;
                var next = Network.GetSegment(s.DownstreamID).First;
                endHeight = _profileTarget[next];
                endExisting = _existing[next];
                var edge = EdgeLength(_canonical[end], _canonical[next]);
                _profileTarget[end] = Math.Clamp(smoothed[end], endHeight,
                    endHeight + Applied.Grade * edge);
            }

            for (var i = end - 1; i >= first; i--)
            {
                if ((i & 65535) == 0) Progress("Constrain longitudinal grades", progress);
                var downstream = _profileTarget[i + 1];
                _profileTarget[i] = Math.Clamp(smoothed[i], downstream,
                    downstream + Applied.Grade * (_distance[i + 1] - _distance[i]));
            }

            var min = Math.Min(endHeight, endExisting);
            var max = Math.Max(endHeight, endExisting);
            var change = 0d;
            for (var i = first; i <= end; i++)
            {
                if ((i & 65535) == 0) Progress("Measure axis changes", progress);
                min = Math.Min(min, Math.Min(_existing[i], _profileTarget[i]));
                max = Math.Max(max, Math.Max(_existing[i], _profileTarget[i]));
                var delta = Math.Abs(_profileTarget[i] - _existing[i]);
                change = Math.Max(change, delta);
                if (delta > Applied.ReviewLimit) ReviewAxisSamples++;
            }
            _profiles[id - 1] = new Profile(anchor, endHeight, endExisting, min, max, change);
        }

        private void SolveProfiles()
        {
            var count = Network.SegmentCount;
            var state = new byte[count + 1];
            var stack = new int[count];
            var smoothed = new double[_canonical.Length];
            var solved = 0;
            for (var id = 1; id <= count; id++)
            {
                if (state[id] == 2) continue;
                var current = id;
                var length = 0;
                while (current != 0 && state[current] != 2)
                {
                    if (state[current] == 1) throw new InvalidDataException("Cycle in valley segment graph.");
                    state[current] = 1;
                    stack[length++] = current;
                    current = Network.GetSegment(current).DownstreamID;
                }
                while (length > 0)
                {
                    var next = stack[--length];
                    var progress = 0.20d + 0.25d * solved / Math.Max(1, count);
                    if ((solved & 63) == 0) Progress("Solve connected profiles", progress);
                    SolveReach(next, smoothed, progress);
                    state[next] = 2;
                    solved++;
                }
            }
        }

        private static bool Lowland(TerrainMorphology.Landform kind)
            => kind == TerrainMorphology.Landform.ValleyLowland
                || kind == TerrainMorphology.Landform.CoastalLowland;

        private static Surface RegionalSurface(TerrainMorphology.Landform kind)
            => Lowland(kind) ? Surface.UnseededLowland
                : kind == TerrainMorphology.Landform.Plain ? Surface.Plain
                : kind == TerrainMorphology.Landform.ElevatedBench ? Surface.ElevatedBench
                : Surface.None;

        private void ProjectAxes()
        {
            var g = Morphology.Input.Grid;
            for (var slot = 0; slot < _canonical.Length; slot++)
            {
                if ((slot & 65535) == 0)
                    Progress("Register valley samples", 0.45d + 0.05d * slot / Math.Max(1, _canonical.Length));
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

        private void AssignLowlandSources()
        {
            var w = Morphology.Width;
            var d = Morphology.Depth;
            var n = checked(w * d);
            var queue = new int[n];
            var head = 0;
            var tail = 0;
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Seed lowland targets", 0.50d + 0.05d * i / n);
                if (_axis[i] == 0 || !Lowland(Coast.GetCell(i).Kind)
                    || !Morphology.GetCell(i).HasConnectedLand) continue;
                _source[i] = _axis[i];
                queue[tail++] = i;
            }
            while (head < tail)
            {
                if ((head & 65535) == 0) Progress("Assign connected lowlands", 0.55d + 0.12d * head / n);
                var i = queue[head++];
                var x = i % w;
                var z = i / w;
                void Add(int j, int direction)
                {
                    if (_source[j] != 0 || !Lowland(Coast.GetCell(j).Kind)
                        || !Morphology.CanConnect(i, j, direction)) return;
                    _source[j] = _source[i];
                    queue[tail++] = j;
                }
                if (x + 1 < w) Add(i + 1, 0);
                if (z + 1 < d) Add(i + w, 1);
                if (x > 0) Add(i - 1, 2);
                if (z > 0) Add(i - w, 3);
            }
        }

        private void MakeSurfaces()
        {
            var n = _target.Length;
            var g = Morphology.Input.Grid;
            var fits = new RegionFit[Coast.RegionCount + 1];
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Fit regional trends", 0.67d + 0.10d * i / n);
                var c = Coast.GetCell(i);
                if (_source[i] != 0 || RegionalSurface(c.Kind) == Surface.None) continue;
                var b = Morphology.GetCell(i);
                if (!b.HasConnectedLand) continue;
                fits[c.RegionID].Add(b.LandUnits, (b.LandX - g.MinX) / TerrainMorphology.CELL_SIZE,
                    (b.LandZ - g.MinZ) / TerrainMorphology.CELL_SIZE, b.MeanHeight);
            }
            var planes = new Plane[fits.Length];
            for (var i = 1; i < fits.Length; i++)
            {
                if ((i & 65535) == 0) Progress("Solve regional trends", 0.77d + 0.01d * i / fits.Length);
                if (fits[i].W > 0d) planes[i] = fits[i].Solve(Applied.Grade);
            }

            MinTarget = double.PositiveInfinity;
            MaxTarget = double.NegativeInfinity;
            for (var i = 0; i < n; i++)
            {
                if ((i & 65535) == 0) Progress("Calculate candidate surfaces", 0.78d + 0.14d * i / n);
                var c = Coast.GetCell(i);
                var b = Morphology.GetCell(i);
                if (!b.HasConnectedLand) continue;
                var kind = RegionalSurface(c.Kind);
                if (kind == Surface.None) continue;
                double target;
                if (_source[i] != 0)
                {
                    kind = Surface.ValleyProfile;
                    target = _profileTarget[_source[i] - 1];
                }
                else
                {
                    target = planes[c.RegionID].At((b.LandX - g.MinX) / TerrainMorphology.CELL_SIZE,
                        (b.LandZ - g.MinZ) / TerrainMorphology.CELL_SIZE);
                }

                _surface[i] = (byte)kind;
                _target[i] = target;
                MinTarget = Math.Min(MinTarget, target);
                MaxTarget = Math.Max(MaxTarget, target);
                var units = b.LandUnits;
                _areaBySurface[(int)kind] += units;
                CandidateUnits += units;
                var delta = target - b.MeanHeight;
                if (Math.Abs(delta) > Applied.ReviewLimit) ReviewUnits += units;
                var area = Morphology.AreaFromUnits(units) * 1000000d;
                if (delta > 0d) FillVolumeProxy += delta * area;
                else CutVolumeProxy -= delta * area;
            }

            for (var i = 0; i < _profileTarget.Length; i++)
            {
                if ((i & 65535) == 0) Progress("Measure target range", 0.92d);
                MinTarget = Math.Min(MinTarget, _profileTarget[i]);
                MaxTarget = Math.Max(MaxTarget, _profileTarget[i]);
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
        internal const double SEAM_COLOUR_LIMIT = 5d;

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

        internal double MaximumSeamExcess(int index, out int neighbour,
            out double heightJump, out double gradeAllowance)
        {
            neighbour = -1;
            heightJump = gradeAllowance = double.NaN;
            var target = _target[index];
            if (!double.IsFinite(target)) return double.NaN;

            var a = Morphology.GetCell(index);
            var w = Morphology.Width;
            var d = Morphology.Depth;
            var x = index % w;
            var z = index / w;
            var best = double.NegativeInfinity;
            var bestIndex = -1;
            var bestJump = double.NaN;
            var bestAllowance = double.NaN;

            void Consider(int j, int direction)
            {
                if (!double.IsFinite(_target[j]) || !Morphology.CanConnect(index, j, direction))
                    return;
                var b = Morphology.GetCell(j);
                var dx = b.LandX - a.LandX;
                var dz = b.LandZ - a.LandZ;
                var allowance = Applied.Grade * Math.Sqrt(dx * dx + dz * dz);
                var jump = Math.Abs(_target[j] - target);
                var excess = Math.Max(0d, jump - allowance);
                if (excess < best || excess == best && j >= bestIndex) return;
                best = excess;
                bestIndex = j;
                bestJump = jump;
                bestAllowance = allowance;
            }

            if (x + 1 < w) Consider(index + 1, 0);
            if (z + 1 < d) Consider(index + w, 1);
            if (x > 0) Consider(index - 1, 2);
            if (z > 0) Consider(index - w, 3);

            if (bestIndex < 0) return double.NaN;
            neighbour = bestIndex;
            heightJump = bestJump;
            gradeAllowance = bestAllowance;
            return best;
        }

        private Color32[][] MakePreviews()
        {
            var g = Morphology.Input.Grid;
            var pw = g.PreviewWidth;
            var pd = g.PreviewDepth;
            var pixels = new Color32[5][];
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
                    pixels[4][p] = SeamColour(MaximumSeamExcess(i, out _, out _, out _));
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
                || settings.ReviewLimit < 5d || settings.ReviewLimit > 100d)
                throw new ArgumentOutOfRangeException(nameof(settings));
            var error = AdmissionError(morphology, coast, network);
            if (error != null) throw new InvalidOperationException(error);
            var watch = Stopwatch.StartNew();
            var result = new TerrainElevationTargets(morphology, coast, network, settings);
            result.ReadProfiles();
            result.SolveProfiles();
            result.ProjectAxes();
            result.AssignLowlandSources();
            result.MakeSurfaces();
            pixels = result.MakePreviews();
            result.Seconds = watch.Elapsed.TotalSeconds;
            return result;
        }
    }
}
