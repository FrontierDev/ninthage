using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>Reviewable treatment proposals; never modified terrain.</summary>
    internal sealed class DepressionTreatmentPlan
    {
        internal enum Decision { Unresolved, Correct, Breach, Combined, LakeCandidate, PreserveLake, PreserveDryBasin }
        internal enum Reason { None, Minor, Economical, Requested, LakeHeuristic, ProtectedOrCap, Conflict, SearchLimit, NoCandidate }
        internal enum SearchState { NotRun, Local, Evaluated, Limited }
        private const int MAX_AXIS = 512, MAX_CELLS = 262144, BUFFER = 16, WAYPOINT_RADIUS = 256;
        private const long SEARCH_BUDGET = 64000000L, POLYGON_BUDGET = 250000000L;
        private const byte LAKE = 1, CLOSED = 2;
        private static readonly int[] DX = { 1, 0, -1, 0 };
        private static readonly int[] DZ = { 0, 1, 0, -1 };

        internal readonly struct Settings : IEquatable<Settings>
        {
            internal readonly float FillDepth, CutDepth, Length, Ratio;
            internal Settings(float fill, float cut, float length, float ratio)
            { FillDepth = fill; CutDepth = cut; Length = length; Ratio = ratio; }
            internal static Settings Default => new(2f, 20f, 1024f, 0.8f);
            internal void Validate()
            {
                if (!float.IsFinite(FillDepth) || FillDepth < 0f || FillDepth > 5f
                    || !float.IsFinite(CutDepth) || CutDepth < 1f || CutDepth > 100f
                    || !float.IsFinite(Length) || Length < 32f || Length > 2048f
                    || !float.IsFinite(Ratio) || Ratio < 0.05f || Ratio > 1f)
                    throw new InvalidDataException("Invalid treatment settings.");
            }
            public bool Equals(Settings s) => FillDepth == s.FillDepth && CutDepth == s.CutDepth
                && Length == s.Length && Ratio == s.Ratio;
            internal void Write(BinaryWriter w)
            { w.Write(FillDepth); w.Write(CutDepth); w.Write(Length); w.Write(Ratio); }
            internal static Settings Read(BinaryReader r)
            {
                var s = new Settings(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                s.Validate(); return s;
            }
        }

        internal sealed class Candidate
        {
            internal readonly double Level, FillVolume, CutVolume, MaxFill, MaxCut;
            private readonly int[] _path;
            internal int Count => _path.Length;
            internal int GetPoint(int i) => _path[i];
            internal double Cost => FillVolume + CutVolume;
            internal Candidate(double level, double fill, double cut, double mf, double mc, int[] path)
            { Level = level; FillVolume = fill; CutVolume = cut; MaxFill = mf; MaxCut = mc; _path = path; }
            internal void Write(BinaryWriter w)
            {
                w.Write(Level); w.Write(FillVolume); w.Write(CutVolume); w.Write(MaxFill); w.Write(MaxCut);
                w.Write(Count);
                foreach (var i in _path) w.Write(i);
            }
            internal static Candidate Read(BinaryReader r, ResampledHeightfields g, Settings s)
            {
                var level = r.ReadDouble(); var fill = r.ReadDouble(); var cut = r.ReadDouble();
                var mf = r.ReadDouble(); var mc = r.ReadDouble(); var count = r.ReadInt32();
                if (!double.IsFinite(level) || !double.IsFinite(fill) || fill < 0d
                    || !double.IsFinite(cut) || cut < 0d || !double.IsFinite(mf) || mf < 0d || mf > s.FillDepth
                    || !double.IsFinite(mc) || mc < 0d || mc > s.CutDepth || count < 2 || count - 1 > s.Length / g.Spacing)
                    throw new InvalidDataException("Invalid candidate.");
                var path = new int[count];
                var seen = new HashSet<int>();
                for (var i = 0; i < count; i++)
                {
                    path[i] = r.ReadInt32();
                    if (path[i] < 0 || path[i] >= g.SampleCount || !seen.Add(path[i]))
                        throw new InvalidDataException("Invalid path.");
                    if (i > 0 && Math.Abs(path[i] % g.Width - path[i - 1] % g.Width)
                        + Math.Abs(path[i] / g.Width - path[i - 1] / g.Width) != 1)
                        throw new InvalidDataException("Noncardinal path.");
                }
                return new Candidate(level, fill, cut, mf, mc, path);
            }
        }

        internal sealed class Proposal
        {
            internal DepressionTreatmentIntent Intent;
            internal Decision Kind;
            internal Reason Why;
            internal SearchState Search;
            internal byte PolygonFlags;
            internal int Waypoint = -1;
            internal Candidate Pure, Mixed;
        }

        private readonly Proposal[] _records;
        internal DepressionInventory Input { get; }
        internal string FeatureKey { get; }
        internal string OverrideKey { get; }
        internal string Identity { get; }
        internal Settings Applied { get; }
        internal int UnmatchedBreaches { get; }
        internal double Seconds { get; }
        internal int Count => _records.Length;
        internal Proposal Get(int id) => _records[id - 1];

        private DepressionTreatmentPlan(DepressionInventory input, string feature, string authored,
            string identity, Settings settings, Proposal[] records, int unmatched, double seconds)
        {
            Input = input; FeatureKey = feature; OverrideKey = authored; Identity = identity;
            Applied = settings; _records = records; UnmatchedBreaches = unmatched; Seconds = seconds;
        }

        private static void Progress(string message, double fraction)
        {
            if (EditorUtility.DisplayCancelableProgressBar("Depression treatments", message, Mathf.Clamp01((float)fraction)))
                throw new OperationCanceledException("Treatment analysis canceled.");
        }

        private static double Area(ResampledHeightfields g, int x, int z)
            => g.Spacing * (double)g.Spacing
                * (x == 0 || x == g.Width - 1 ? 0.5d : 1d) * (z == 0 || z == g.Depth - 1 ? 0.5d : 1d);
        private static int X(ResampledHeightfields g, double x) => (int)Math.Clamp(
            Math.Floor((x - g.MinX) / g.Spacing + 0.5d), 0d, g.Width - 1d);
        private static int Z(ResampledHeightfields g, double z) => (int)Math.Clamp(
            Math.Floor((z - g.MinZ) / g.Spacing + 0.5d), 0d, g.Depth - 1d);

        private static bool Inside(TerrainFeatureDefinition f, double x, double z)
        {
            var inside = false;
            for (var i = 0; i < f.VertexCount; i++)
            {
                var a = f.GetVertex(i); var b = f.GetVertex((i + 1) % f.VertexCount);
                var cross = (b.X - a.X) * (z - a.Z) - (b.Z - a.Z) * (x - a.X);
                if (cross == 0d && x >= Math.Min(a.X, b.X) && x <= Math.Max(a.X, b.X)
                    && z >= Math.Min(a.Z, b.Z) && z <= Math.Max(a.Z, b.Z)) return true;
                if ((a.Z > z) != (b.Z > z) && x < (b.X - a.X) * (z - a.Z) / (b.Z - a.Z) + a.X)
                    inside = !inside;
            }
            return inside;
        }

        private static byte[] MapAuthored(DepressionInventory input, TerrainFeatureDocument features,
            Proposal[] records, out int unmatched)
        {
            var drainage = input.Input; var g = drainage.Input;
            var mask = new byte[checked((int)g.SampleCount)];
            unmatched = 0;
            long work = 0;
            for (var fi = 0; fi < features.Count; fi++)
            {
                Progress("Map authored intent", 0.1d * fi / Math.Max(1, features.Count));
                var f = features.GetFeature(fi);
                if (f.HydrologyKind == HydrologicalFeatureKind.DrainageBreach)
                {
                    var v = f.GetVertex(0);
                    var x = X(g, v.X); var z = Z(g, v.Z);
                    var radius = (int)Math.Ceiling(WAYPOINT_RADIUS / (double)g.Spacing) + 1;
                    var x0 = Math.Max(0, x - radius); var z0 = Math.Max(0, z - radius);
                    var w = Math.Min(g.Width, x + radius + 1) - x0;
                    var d = Math.Min(g.Depth, z + radius + 1) - z0;
                    var labels = new int[w * d];
                    drainage.ReadDepressionLabels(x0, z0, w, d, labels);
                    var best = (double)WAYPOINT_RADIUS * WAYPOINT_RADIUS;
                    var id = 0; var bestIndex = int.MaxValue;
                    for (var j = 0; j < labels.Length; j++)
                    {
                        if (labels[j] == 0) continue;
                        var gx = x0 + j % w; var gz = z0 + j / w;
                        var dx = g.MinX + gx * (double)g.Spacing - v.X;
                        var dz = g.MinZ + gz * (double)g.Spacing - v.Z;
                        var dist = dx * dx + dz * dz; var index = gz * g.Width + gx;
                        if (dist > best || dist == best && index >= bestIndex) continue;
                        best = dist; bestIndex = index; id = labels[j];
                    }
                    if (id == 0) { unmatched++; continue; }
                    var p = records[id - 1]; var point = z * g.Width + x;
                    p.Waypoint = p.Waypoint == -1 ? point : p.Waypoint == point ? point : -2;
                    continue;
                }

                var flag = f.HydrologyKind == HydrologicalFeatureKind.Lake ? LAKE
                    : f.HydrologyKind == HydrologicalFeatureKind.ClosedBasin ? CLOSED : (byte)0;
                if (flag == 0) continue;
                var first = f.GetVertex(0);
                var minX = first.X; var maxX = first.X; var minZ = first.Z; var maxZ = first.Z;
                for (var j = 1; j < f.VertexCount; j++)
                {
                    var v = f.GetVertex(j);
                    minX = Math.Min(minX, v.X); maxX = Math.Max(maxX, v.X);
                    minZ = Math.Min(minZ, v.Z); maxZ = Math.Max(maxZ, v.Z);
                }
                var left = Math.Max(0, X(g, minX) - 1);
                var right = Math.Min(g.Width, X(g, maxX) + 2);
                var bottom = Math.Max(0, Z(g, minZ) - 1);
                var top = Math.Min(g.Depth, Z(g, maxZ) + 2);
                work += (long)(right - left) * (top - bottom) * f.VertexCount;
                if (work > POLYGON_BUDGET)
                    throw new InvalidOperationException("Authored polygon rasterization budget exceeded; no constraints omitted.");
                for (var z = bottom; z < top; z += 256)
                    for (var x = left; x < right; x += 256)
                    {
                        Progress("Rasterize preservation polygons", 0.1d * fi / Math.Max(1, features.Count));
                        var w = Math.Min(256, right - x); var d = Math.Min(256, top - z);
                        var labels = new int[w * d];
                        drainage.ReadDepressionLabels(x, z, w, d, labels);
                        for (var j = 0; j < labels.Length; j++)
                        {
                            var gx = x + j % w; var gz = z + j / w;
                            if (!Inside(f, g.MinX + gx * (double)g.Spacing, g.MinZ + gz * (double)g.Spacing)) continue;
                            mask[gz * g.Width + gx] |= flag;
                            if (labels[j] != 0) records[labels[j] - 1].PolygonFlags |= flag;
                        }
                    }
            }
            return mask;
        }

        private sealed class Region
        {
            internal readonly ResampledHeightfields Grid;
            internal readonly int X0, Z0, W, D;
            internal readonly float[] H;
            internal readonly byte[] Types;
            internal readonly int[] Labels;
            internal readonly bool[] Protected;
            internal int Count => H.Length;
            internal int Global(int i) => (Z0 + i / W) * Grid.Width + X0 + i % W;
            internal int Local(int global)
            {
                var x = global % Grid.Width - X0; var z = global / Grid.Width - Z0;
                return (uint)x < (uint)W && (uint)z < (uint)D ? z * W + x : -1;
            }
            internal double CellArea(int i) => Area(Grid, X0 + i % W, Z0 + i / W);
            internal int Neighbour(int i, int k)
            {
                var x = i % W + DX[k]; var z = i / W + DZ[k];
                return (uint)x < (uint)W && (uint)z < (uint)D ? z * W + x : -1;
            }
            internal Region(DrainageFields input, byte[] mask, RectInt b)
            {
                Grid = input.Input; X0 = b.x; Z0 = b.y; W = b.width; D = b.height;
                H = new float[W * D]; Types = new byte[Count]; Labels = new int[Count]; Protected = new bool[Count];
                Grid.ReadRegion(X0, Z0, W, D, H, Types);
                input.ReadDepressionLabels(X0, Z0, W, D, Labels);
                var limit = Math.Max(1, (int)Math.Ceiling(BUFFER / (double)Grid.Spacing));
                var distance = new int[Count];
                for (var i = 0; i < Count; i++)
                    distance[i] = Types[i] == CoastlineConditionedFields.LAND ? limit + 1 : 0;
                for (var z = 0; z < D; z++)
                    for (var x = 0; x < W; x++)
                    {
                        var i = z * W + x;
                        if (x > 0) distance[i] = Math.Min(distance[i], distance[i - 1] + 1);
                        if (z > 0) distance[i] = Math.Min(distance[i], distance[i - W] + 1);
                    }
                for (var z = D - 1; z >= 0; z--)
                    for (var x = W - 1; x >= 0; x--)
                    {
                        var i = z * W + x;
                        if (x + 1 < W) distance[i] = Math.Min(distance[i], distance[i + 1] + 1);
                        if (z + 1 < D) distance[i] = Math.Min(distance[i], distance[i + W] + 1);
                    }
                var steep = Math.Tan(35d * Math.PI / 180d) * Grid.Spacing;
                for (var i = 0; i < Count; i++)
                {
                    var x = i % W; var z = i / W;
                    Protected[i] = mask[Global(i)] != 0 || distance[i] <= limit
                        || x < limit || z < limit || x >= W - limit || z >= D - limit;
                    for (var k = 0; !Protected[i] && k < 4; k++)
                    {
                        var j = Neighbour(i, k);
                        if (j >= 0 && Types[j] == CoastlineConditionedFields.LAND
                            && Math.Abs((double)H[i] - H[j]) >= steep) Protected[i] = true;
                    }
                }
            }
        }

        // Fixed level makes excavation additive. Optional second state layer
        // means the required waypoint has been visited.
        private static Candidate Search(Region r, int id, int start, int waypoint, double level,
            Settings s, double fill, double mf, byte[] mask, double progress, ref bool limited)
        {
            var n = r.Count; var states = waypoint < 0 ? n : 2 * n;
            var cost = new double[states]; var prev = new int[states];
            Array.Fill(cost, double.PositiveInfinity); Array.Fill(prev, -1);
            var queue = new SortedSet<(double Cost, int State)>();
            var initial = start + (waypoint == start ? n : 0);
            cost[initial] = 0d; queue.Add((0d, initial));
            var end = -1; var visits = 0;
            while (queue.Count > 0)
            {
                if ((visits++ & 4095) == 0) Progress($"Search depression {id:N0}", progress);
                var item = queue.Min; queue.Remove(item);
                var i = item.State % n;
                var visited = waypoint < 0 || item.State >= n;
                if (visited && r.Labels[i] == 0 && r.H[i] < level)
                { end = item.State; break; }
                for (var k = 0; k < 4; k++)
                {
                    var j = r.Neighbour(i, k);
                    if (j < 0 || r.Types[j] != CoastlineConditionedFields.LAND
                        || r.Labels[j] != 0 && r.Labels[j] != id || mask[r.Global(j)] != 0) continue;
                    var cut = Math.Max(0d, r.H[j] - level);
                    if (cut > s.CutDepth || cut > 0d && r.Protected[j]) continue;
                    if (r.Labels[j] == 0 && r.H[j] < level && !visited && j != waypoint) continue;
                    var next = j + (waypoint >= 0 && (visited || j == waypoint) ? n : 0);
                    var candidate = item.Cost + cut * r.CellArea(j) + 0.01d * r.Grid.Spacing;
                    if (candidate >= cost[next]) continue;
                    if (!double.IsPositiveInfinity(cost[next])) queue.Remove((cost[next], next));
                    cost[next] = candidate; prev[next] = item.State; queue.Add((candidate, next));
                }
            }
            if (end < 0) return null;
            var path = new List<int>(); var unique = new HashSet<int>();
            var cutVolume = 0d; var maxCut = 0d;
            for (var state = end; state >= 0; state = prev[state])
            {
                var i = state % n;
                if (!unique.Add(i) || path.Count > s.Length / r.Grid.Spacing)
                { limited = true; return null; }
                path.Add(r.Global(i));
                var cut = Math.Max(0d, r.H[i] - level);
                cutVolume += cut * r.CellArea(i); maxCut = Math.Max(maxCut, cut);
            }
            if (path.Count < 2) return null;
            path.Reverse();
            return new Candidate(level, fill, cutVolume, mf, maxCut, path.ToArray());
        }

        private static bool PartialFill(Region r, int id, double level, Settings s, out double fill, out double mf)
        {
            fill = mf = 0d;
            for (var i = 0; i < r.Count; i++)
            {
                if (r.Labels[i] != id) continue;
                var raise = Math.Max(0d, level - r.H[i]);
                if (raise == 0d) continue;
                if (raise > s.FillDepth || r.Protected[i]) return false;
                fill += raise * r.CellArea(i); mf = Math.Max(mf, raise);
            }
            return true;
        }

        private static Candidate Better(Candidate old, Candidate next)
            => next != null && (old == null || next.Cost < old.Cost) ? next : old;

        private static bool Choose(Proposal p, double fullFill, Settings s, bool forced)
        {
            var best = p.Pure; var kind = Decision.Breach;
            if (p.Mixed != null && (best == null || p.Mixed.Cost < best.Cost))
            { best = p.Mixed; kind = Decision.Combined; }
            if (best == null || !forced && best.Cost > fullFill * s.Ratio) return false;
            p.Kind = kind; p.Why = forced ? Reason.Requested : Reason.Economical; return true;
        }

        private static RectInt Bounds(ResampledHeightfields g, RectInt b, double radius)
        {
            var pad = (int)Math.Ceiling((radius + BUFFER) / g.Spacing) + 2;
            var x = Math.Max(0, b.xMin - pad); var z = Math.Max(0, b.yMin - pad);
            return new RectInt(x, z, Math.Min(g.Width, b.xMax + pad) - x, Math.Min(g.Depth, b.yMax + pad) - z);
        }

        private static void Evaluate(DepressionInventory input, DepressionInventory.Entry e, Proposal p,
            Settings s, byte[] mask, double progress, ref long budget)
        {
            var drainage = input.Input; var g = drainage.Input;
            var request = p.Intent;
            var lake = p.PolygonFlags == LAKE; var closed = p.PolygonFlags == CLOSED; var breach = p.Waypoint >= 0;
            if (p.PolygonFlags == (LAKE | CLOSED) || p.Waypoint == -2
                || breach && (lake || closed || request != DepressionTreatmentIntent.Automatic && request != DepressionTreatmentIntent.Drain)
                || lake && request != DepressionTreatmentIntent.Automatic && request != DepressionTreatmentIntent.Lake
                || closed && request != DepressionTreatmentIntent.Automatic && request != DepressionTreatmentIntent.DryBasin)
            { p.Why = Reason.Conflict; return; }
            if (lake || request == DepressionTreatmentIntent.Lake)
            { p.Kind = Decision.PreserveLake; p.Why = Reason.Requested; return; }
            if (closed || request == DepressionTreatmentIntent.DryBasin)
            { p.Kind = Decision.PreserveDryBasin; p.Why = Reason.Requested; return; }

            var forced = breach || request == DepressionTreatmentIntent.Drain;
            var area = e.Area(drainage); var b = e.Bounds;
            var protectedFill = e.Steep || b.xMin == 0 || b.yMin == 0 || b.xMax == g.Width || b.yMax == g.Depth
                || Math.Min(e.OceanSteps, e.LakeSteps) <= Math.Max(1, (int)Math.Ceiling(BUFFER / (double)g.Spacing));
            var minor = area <= DepressionInventory.MINOR_AREA && e.MaximumDepth <= s.FillDepth && !protectedFill;
            if (!forced && (minor || request == DepressionTreatmentIntent.Correct))
            {
                if (minor) { p.Kind = Decision.Correct; p.Why = request == DepressionTreatmentIntent.Correct ? Reason.Requested : Reason.Minor; }
                else p.Why = Reason.ProtectedOrCap;
                return;
            }

            // Start with a small local search; enlarge only if a treatment
            // has not been found. Do not spend a continental window per pit.
            for (var radius = Math.Min(64d, s.Length);; radius = Math.Min(radius * 4d, s.Length))
            {
                var box = Bounds(g, b, radius);
                if (breach && !box.Contains(new Vector2Int(p.Waypoint % g.Width, p.Waypoint / g.Width)))
                {
                    if (radius < s.Length) continue;
                    p.Search = SearchState.Limited; break;
                }
                var cells = (long)box.width * box.height;
                var charge = cells * (breach ? 4 : 2);
                if (box.width > MAX_AXIS || box.height > MAX_AXIS || cells > MAX_CELLS || charge > budget)
                { p.Search = SearchState.Limited; break; }
                budget -= charge;
                var region = new Region(drainage, mask, box);
                var waypoint = breach ? region.Local(p.Waypoint) : -1;
                if (breach && (region.Types[waypoint] != CoastlineConditionedFields.LAND || mask[p.Waypoint] != 0
                    || region.Labels[waypoint] != 0 && region.Labels[waypoint] != e.ID))
                { p.Why = Reason.ProtectedOrCap; return; }
                var start = -1;
                for (var i = 0; i < region.Count; i++)
                    if (region.Labels[i] == e.ID && (start < 0 || region.H[i] < region.H[start])) start = i;
                if (start < 0) throw new InvalidDataException("Depression membership missing.");
                var low = (double)region.H[start]; var limited = false;
                p.Pure = Better(p.Pure, Search(region, e.ID, start, waypoint, low, s, 0d, 0d, mask, progress, ref limited));
                var level = low + Math.Min(s.FillDepth, Math.Min(5d, e.MaximumDepth * 0.25d));
                if (level > low && level < e.Depression.Level
                    && PartialFill(region, e.ID, level, s, out var fill, out var mf))
                    p.Mixed = Better(p.Mixed, Search(region, e.ID, start, waypoint, level, s, fill, mf, mask, progress, ref limited));
                p.Search = limited ? SearchState.Limited : radius == s.Length ? SearchState.Evaluated : SearchState.Local;
                if (Choose(p, e.Volume, s, forced)) return;
                if (radius == s.Length) break;
            }
            if (!forced && p.Search == SearchState.Evaluated && area >= DepressionInventory.SUBSTANTIAL_AREA
                && e.MaximumDepth >= 2f && e.MaximumDepth <= 50f && e.MeanDepth(drainage) >= 1d
                && !e.NearOcean(g.Spacing) && !e.NearLake(g.Spacing)
                && drainage.AreaSquareMetres(e.MaxMemberArea) >= 250000d)
            { p.Kind = Decision.LakeCandidate; p.Why = Reason.LakeHeuristic; return; }
            p.Why = p.Search == SearchState.Limited ? Reason.SearchLimit : Reason.NoCandidate;
        }

        internal static DepressionTreatmentPlan Build(DepressionInventory input, TerrainFeatureDocument features,
            DepressionTreatmentOverrides overrides, Settings settings, out Color32[] pixels)
        {
            settings.Validate();
            var watch = Stopwatch.StartNew();
            var records = new Proposal[input.Count]; var ids = new int[input.Count];
            for (var i = 0; i < records.Length; i++)
            { records[i] = new Proposal { Intent = overrides.Get(i + 1) }; ids[i] = i + 1; }
            var mask = MapAuthored(input, features, records, out var unmatched);
            bool Forced(int id) => records[id - 1].Intent == DepressionTreatmentIntent.Drain || records[id - 1].Waypoint >= 0;
            Array.Sort(ids, (a, b) =>
            {
                var c = Forced(b).CompareTo(Forced(a));
                if (c == 0) c = input.Get(b).MaxMemberArea.CompareTo(input.Get(a).MaxMemberArea);
                return c != 0 ? c : a.CompareTo(b);
            });
            var budget = SEARCH_BUDGET;
            for (var i = 0; i < ids.Length; i++)
            {
                var progress = 0.1d + 0.77d * i / Math.Max(1, ids.Length);
                if ((i & 63) == 0) Progress($"Review {i:N0}/{ids.Length:N0}", progress);
                var id = ids[i];
                Evaluate(input, input.Get(id), records[id - 1], settings, mask, progress, ref budget);
            }
            pixels = Overview(input, records);
            return new DepressionTreatmentPlan(input, features.ContentKey, overrides.ContentKey, overrides.Identity,
                settings, records, unmatched, watch.Elapsed.TotalSeconds);
        }

        internal static Color32 Colour(Decision kind) => kind switch
        {
            Decision.Correct => new Color32(130, 170, 145, 255),
            Decision.Breach => new Color32(240, 160, 70, 255),
            Decision.Combined => new Color32(240, 210, 100, 255),
            Decision.LakeCandidate => new Color32(85, 180, 245, 255),
            Decision.PreserveLake => new Color32(55, 110, 245, 255),
            Decision.PreserveDryBasin => new Color32(185, 140, 230, 255),
            _ => new Color32(215, 90, 90, 255)
        };

        private static int Map(int i, int from, int to)
            => (int)(((long)i * (to - 1) + (from - 1) / 2L) / Math.Max(1, from - 1));

        private static Color32[] Overview(DepressionInventory input, Proposal[] records)
        {
            var drainage = input.Input; var g = drainage.Input;
            var pw = g.PreviewWidth; var pd = g.PreviewDepth;
            var pixels = new Color32[pw * pd]; var best = new int[pixels.Length];
            var block = ResampledHeightfields.BLOCK_SIZE; var total = (long)g.BlocksX * g.BlocksZ;
            for (var bz = 0; bz < g.BlocksZ; bz++)
                for (var bx = 0; bx < g.BlocksX; bx++)
                {
                    Progress("Build proposal overview", 0.87d + 0.12d * ((long)bz * g.BlocksX + bx) / total);
                    var x = bx * block; var z = bz * block;
                    var w = Math.Min(block, g.Width - x); var d = Math.Min(block, g.Depth - z);
                    var labels = new int[w * d]; var h = new float[w * d]; var types = new byte[w * d];
                    drainage.ReadDepressionLabels(x, z, w, d, labels);
                    g.ReadRegion(x, z, w, d, h, types);
                    for (var pz = 0; pz < pd; pz++)
                    {
                        var gz = Map(pz, pd, g.Depth);
                        if (gz < z || gz >= z + d) continue;
                        for (var px = 0; px < pw; px++)
                        {
                            var gx = Map(px, pw, g.Width);
                            if (gx < x || gx >= x + w) continue;
                            var t = types[(gz - z) * w + gx - x];
                            pixels[pz * pw + px] = t == CoastlineConditionedFields.OCEAN ? new Color32(38, 65, 92, 255)
                                : t == CoastlineConditionedFields.INLAND_WATER ? new Color32(75, 120, 166, 255)
                                : new Color32(32, 44, 37, 255);
                        }
                    }
                    for (var j = 0; j < labels.Length; j++)
                    {
                        var id = labels[j];
                        if (id == 0) continue;
                        var p = Map(z + j / w, g.Depth, pd) * pw + Map(x + j % w, g.Width, pw);
                        var old = best[p];
                        if (old == 0 || input.Get(id).Units > input.Get(old).Units
                            || input.Get(id).Units == input.Get(old).Units && id < old) best[p] = id;
                    }
                }
            for (var p = 0; p < pixels.Length; p++)
                if (best[p] != 0 && pixels[p].r == 32) pixels[p] = Colour(records[best[p] - 1].Kind);
            return pixels;
        }

        internal void WriteCheckpoint(BinaryWriter w, Color32[] pixels)
        {
            w.Write(Identity); w.Write(FeatureKey); w.Write(OverrideKey); Applied.Write(w);
            w.Write(Count); w.Write(UnmatchedBreaches); w.Write(Seconds);
            foreach (var p in _records)
            {
                w.Write((byte)p.Intent); w.Write((byte)p.Kind); w.Write((byte)p.Why); w.Write((byte)p.Search);
                w.Write(p.PolygonFlags); w.Write(p.Waypoint);
                w.Write(p.Pure != null); p.Pure?.Write(w);
                w.Write(p.Mixed != null); p.Mixed?.Write(w);
            }
            var bytes = new byte[checked(pixels.Length * 4)];
            for (var i = 0; i < pixels.Length; i++)
            {
                var c = pixels[i]; bytes[4 * i] = c.r; bytes[4 * i + 1] = c.g;
                bytes[4 * i + 2] = c.b; bytes[4 * i + 3] = c.a;
            }
            w.Write(bytes);
        }

        internal static DepressionTreatmentPlan ReadCheckpoint(DepressionInventory input, TerrainFeatureDocument features,
            DepressionTreatmentOverrides overrides, BinaryReader r, out Color32[] pixels)
        {
            var identity = r.ReadString(); var feature = r.ReadString(); var authored = r.ReadString();
            if (identity != overrides.Identity || feature != features.ContentKey || authored != overrides.ContentKey)
                throw new InvalidDataException("Treatment proposals belong to different authored intent.");
            var settings = Settings.Read(r); var count = r.ReadInt32();
            var unmatched = r.ReadInt32(); var seconds = r.ReadDouble();
            if (count != input.Count || unmatched < 0 || unmatched > features.Count || !double.IsFinite(seconds) || seconds < 0d)
                throw new InvalidDataException("Invalid treatment summary.");
            var g = input.Input.Input; var records = new Proposal[count];
            for (var i = 0; i < count; i++)
            {
                var p = new Proposal
                {
                    Intent = (DepressionTreatmentIntent)r.ReadByte(), Kind = (Decision)r.ReadByte(),
                    Why = (Reason)r.ReadByte(), Search = (SearchState)r.ReadByte(),
                    PolygonFlags = r.ReadByte(), Waypoint = r.ReadInt32()
                };
                if (p.Intent != overrides.Get(i + 1) || (uint)p.Kind > (uint)Decision.PreserveDryBasin
                    || (uint)p.Why > (uint)Reason.NoCandidate || (uint)p.Search > (uint)SearchState.Limited
                    || p.PolygonFlags > 3 || p.Waypoint < -2 || p.Waypoint >= g.SampleCount)
                    throw new InvalidDataException("Invalid treatment proposal.");
                if (r.ReadBoolean()) p.Pure = Candidate.Read(r, g, settings);
                if (r.ReadBoolean()) p.Mixed = Candidate.Read(r, g, settings);
                if (p.Kind == Decision.Breach && p.Pure == null || p.Kind == Decision.Combined && p.Mixed == null)
                    throw new InvalidDataException("Missing selected candidate.");
                records[i] = p;
            }
            pixels = new Color32[checked(g.PreviewWidth * g.PreviewDepth)];
            var bytes = WorldPipelineCheckpoints.ReadBytes(r, checked(pixels.Length * 4));
            for (var i = 0; i < pixels.Length; i++)
                pixels[i] = new Color32(bytes[4 * i], bytes[4 * i + 1], bytes[4 * i + 2], bytes[4 * i + 3]);
            return new DepressionTreatmentPlan(input, feature, authored, identity, settings, records, unmatched, seconds);
        }
    }
}
