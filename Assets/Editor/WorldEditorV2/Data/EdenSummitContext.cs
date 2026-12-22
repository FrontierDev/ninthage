using System;
using System.Collections.Generic;
using System.Threading;
using static Game.Editor.WorldEditorV2.Data.NativeEdenErosion;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>World-level EDEN summit data shared by every erosion instance built from the same input.</summary>
    internal sealed class EdenSummitContext
    {
        private const float SUMMIT_NEAR_DROP_METRES = 16f;
        private const float SUMMIT_BROAD_SLOPE_DEGREES = 24f;
        private const float SUMMIT_DONOR_SLOPE_DEGREES = 18f;
        private const float SUMMIT_DONOR_SLOPE_BAND_DEGREES = 8f;
        private const float SUMMIT_SMOOTH_METRES = 96f; // Gaussian sigma of the summit displacement
        private const float SUMMIT_NET_UPLIFT_RATIO = 3f; // uplift volume may be up to 3x the donor volume
        private const float SUMMIT_MIN_RELIEF_METRES = 96f;
        private const float SUMMIT_DONOR_RADIUS_METRES = 160f;
        private const float SUMMIT_MAX_CUT_METRES = 80f;
        private const float SUMMIT_MAX_UPLIFT_METRES = 160f;
        private const float SUMMIT_LOWLAND_MULTIPLIER = .15f;
        private const float SUMMIT_ALTITUDE_START_METRES = 128f;
        private const float SUMMIT_ALTITUDE_FULL_METRES = 1024f;

        internal WorldTerrainRefinement Input { get; }
        internal GeologyDocument Document { get; }
        internal GeologyField Geology { get; }
        internal SummitRegions Regions { get; }
        internal float[] SummitField { get; }

        private EdenSummitContext(WorldTerrainRefinement input, GeologyDocument document, GeologyField geology,
            SummitRegions regions, float[] field)
        {
            Input = input; Document = document; Geology = geology; Regions = regions; SummitField = field;
        }

        /// <summary>Builds the summit field. Runs on a worker thread: no Unity API and no memory guard.</summary>
        internal static EdenSummitContext Build(WorldTerrainRefinement input, GeologyDocument document,
            CancellationToken token)
        {
            var geology = new GeologyField(document, calibrateErosion: true);
            var regions = new SummitRegions(input.Input.Input, token);
            return new EdenSummitContext(input, document, geology, regions,
                BuildSummitField(input, geology, regions, token));
        }

        // World-level summit displacement on the morphology grid: receivers and
        // donors, balanced per group, then Gaussian smoothed. Windows only sample it.
        private static float[] BuildSummitField(WorldTerrainRefinement input, GeologyField geology,
            SummitRegions regions, CancellationToken token)
        {
            var grid = input.Grid;
            var sea = grid.Input.Input.Input.Applied.Sea;
            var morphology = input.Input.Input.Input.Morphology;
            var width = morphology.Width;
            var depth = morphology.Depth;
            var count = checked(width * depth);
            var cellSize = (float)morphology.CellSize;
            var diagonal = (float)(cellSize * Math.Sqrt(2d));
            var field = new float[count];
            var dist = new float[count];
            var owner = new int[count];
            var scratch = new float[count];
            token.ThrowIfCancellationRequested();

            double Altitude(float height) => SUMMIT_LOWLAND_MULTIPLIER
                + (1d - SUMMIT_LOWLAND_MULTIPLIER) * Smooth01(
                    (height - sea - SUMMIT_ALTITUDE_START_METRES)
                    / (SUMMIT_ALTITUDE_FULL_METRES - SUMMIT_ALTITUDE_START_METRES));

            for (var z = 0; z < depth; z++)
            {
                if ((z & 31) == 0) token.ThrowIfCancellationRequested();
                for (var x = 0; x < width; x++)
                {
                    var i = z * width + x;
                    var group = regions.GroupAt(i);
                    if (group != 0)
                    {
                        field[i] = (float)(SUMMIT_MAX_UPLIFT_METRES
                            * regions.ReceiverWeight(i)
                            * Altitude(morphology.GetCell(i).MeanHeight));
                        owner[i] = group;
                        dist[i] = 0f;
                    }
                    else dist[i] = float.PositiveInfinity;
                }
            }

            void Relax(int p, int q, float length)
            {
                if (!morphology.GetCell(q).HasConnectedLand) return;
                var value = dist[q] + length;
                if (value >= dist[p]) return;
                dist[p] = value;
                owner[p] = owner[q];
            }
            for (var z = 0; z < depth; z++)
            {
                if ((z & 31) == 0) token.ThrowIfCancellationRequested();
                for (var x = 0; x < width; x++)
                {
                    var p = z * width + x;
                    if (!morphology.GetCell(p).HasConnectedLand) continue;
                    if (x > 0) Relax(p, p - 1, cellSize);
                    if (z > 0) Relax(p, p - width, cellSize);
                    if (x > 0 && z > 0) Relax(p, p - width - 1, diagonal);
                    if (x + 1 < width && z > 0) Relax(p, p - width + 1, diagonal);
                }
            }
            for (var z = depth - 1; z >= 0; z--)
            {
                if ((z & 31) == 0) token.ThrowIfCancellationRequested();
                for (var x = width - 1; x >= 0; x--)
                {
                    var p = z * width + x;
                    if (!morphology.GetCell(p).HasConnectedLand) continue;
                    if (x + 1 < width) Relax(p, p + 1, cellSize);
                    if (z + 1 < depth) Relax(p, p + width, cellSize);
                    if (x + 1 < width && z + 1 < depth) Relax(p, p + width + 1, diagonal);
                    if (x > 0 && z + 1 < depth) Relax(p, p + width - 1, diagonal);
                }
            }

            for (var z = 0; z < depth; z++)
            {
                if ((z & 31) == 0) token.ThrowIfCancellationRequested();
                for (var x = 0; x < width; x++)
                {
                    var i = z * width + x;
                    var cell = morphology.GetCell(i);
                    if (regions.GroupAt(i) != 0 || !cell.HasConnectedLand || cell.IsMixed || cell.LandUnits == 0
                        || !float.IsFinite(cell.MeanHeight) || !float.IsFinite(cell.SlopeDegrees)
                        || owner[i] == 0 || dist[i] >= SUMMIT_DONOR_RADIUS_METRES) continue;
                    var gate = Smooth01((cell.SlopeDegrees
                        - (SUMMIT_DONOR_SLOPE_DEGREES - SUMMIT_DONOR_SLOPE_BAND_DEGREES))
                        / SUMMIT_DONOR_SLOPE_BAND_DEGREES);
                    if (gate == 0d) continue;
                    var wx = grid.MinX + (x + .5d) * cellSize;
                    var wz = grid.MinZ + (z + .5d) * cellSize;
                    if (!geology.TrySampleAt(wx, cell.MeanHeight, wz, out var sample))
                        throw new InvalidOperationException(
                            "Saved geology does not cover movable EDEN terrain.");
                    var rock = sample.Material;
                    var response = Math.Clamp(.50d + .30d * (1d - rock.Competence)
                        + .10d * rock.Weathering + .10d * rock.Fracture, 0d, 1d);
                    if (!double.IsFinite(response))
                        throw new InvalidOperationException(
                            "Saved geology returned a nonfinite material for EDEN summit donors.");
                    field[i] = (float)(-SUMMIT_MAX_CUT_METRES * response * gate
                        * Altitude(cell.MeanHeight)
                        * (1d - Smooth01(dist[i] / SUMMIT_DONOR_RADIUS_METRES)));
                }
            }

            var totals = new Dictionary<int, (double P, double N)>();
            for (var i = 0; i < count; i++)
            {
                if (owner[i] == 0 || field[i] == 0f) continue;
                totals.TryGetValue(owner[i], out var total);
                if (field[i] > 0f) total.P += field[i];
                else total.N -= field[i];
                totals[owner[i]] = total;
            }
            for (var i = 0; i < count; i++)
            {
                if (owner[i] == 0 || field[i] == 0f) continue;
                var (p, nn) = totals[owner[i]];
                var upliftVolume = Math.Min(p, SUMMIT_NET_UPLIFT_RATIO * nn);
                var cutVolume = Math.Min(nn, upliftVolume);
                field[i] = (float)(field[i] * (field[i] > 0f
                    ? p > 0d ? upliftVolume / p : 1d
                    : nn > 0d ? cutVolume / nn : 1d));
            }

            var sigma = SUMMIT_SMOOTH_METRES / cellSize;
            var radius = (int)Math.Ceiling(3d * sigma);
            var weights = new double[2 * radius + 1];
            var weightSum = 0d;
            for (var j = -radius; j <= radius; j++)
                weightSum += weights[j + radius] = Math.Exp(-j * (double)j / (2d * sigma * sigma));
            for (var j = 0; j < weights.Length; j++) weights[j] /= weightSum;
            for (var z = 0; z < depth; z++)
            {
                if ((z & 31) == 0) token.ThrowIfCancellationRequested();
                for (var x = 0; x < width; x++)
                {
                    double sum = 0d;
                    for (var j = -radius; j <= radius; j++)
                        sum += weights[j + radius] * field[z * width + Math.Clamp(x + j, 0, width - 1)];
                    scratch[z * width + x] = (float)sum;
                }
            }
            for (var z = 0; z < depth; z++)
            {
                if ((z & 31) == 0) token.ThrowIfCancellationRequested();
                for (var x = 0; x < width; x++)
                {
                    double sum = 0d;
                    for (var j = -radius; j <= radius; j++)
                        sum += weights[j + radius] * scratch[Math.Clamp(z + j, 0, depth - 1) * width + x];
                    field[z * width + x] = (float)sum;
                }
            }
            dist = null; owner = null; scratch = null;
            for (var i = 0; i < count; i++)
                if (!float.IsFinite(field[i]))
                    throw new InvalidOperationException("Nonfinite EDEN summit field.");
            return field;
        }

        internal sealed class SummitRegions
        {
            private struct Group
            {
                internal int Cells, MinX, MinZ, MaxX, MaxZ;
                internal bool HasProtection, HasRim;
            }

            private readonly ValleyExpansionPotential _expansion;
            private readonly TerrainMorphology _morphology;
            private readonly int[] _parent;
            private readonly Group[] _groups;

            internal SummitRegions(ValleyExpansionPotential expansion, CancellationToken token)
            {
                _expansion = expansion;
                _morphology = expansion.Input.Morphology;
                _parent = new int[_morphology.RegionCount + 1];
                _groups = new Group[_parent.Length];
                for (var i = 1; i < _parent.Length; i++)
                {
                    _parent[i] = i;
                    _groups[i].MinX = _groups[i].MinZ = int.MaxValue;
                }

                var width = _morphology.Width;
                var depth = _morphology.Depth;
                for (var z = 0; z < depth; z++)
                {
                    if ((z & 31) == 0) token.ThrowIfCancellationRequested();
                    for (var x = 0; x < width; x++)
                    {
                        var i = z * width + x;
                        if (!Candidate(i)) continue;
                        var cell = _morphology.GetCell(i);
                        if (x + 1 < width && Candidate(i + 1))
                        {
                            var east = _morphology.GetCell(i + 1);
                            if (Math.Abs((double)cell.MeanHeight - east.MeanHeight) <= 48d)
                                Union(cell.RegionID, east.RegionID);
                        }
                        if (z + 1 < depth && Candidate(i + width))
                        {
                            var south = _morphology.GetCell(i + width);
                            if (Math.Abs((double)cell.MeanHeight - south.MeanHeight) <= 48d)
                                Union(cell.RegionID, south.RegionID);
                        }
                    }
                }

                for (var z = 0; z < depth; z++)
                for (var x = 0; x < width; x++)
                {
                    var i = z * width + x;
                    if (!Candidate(i)) continue;
                    var id = Root(_morphology.GetCell(i).RegionID);
                    var g = _groups[id];
                    g.Cells++;
                    g.MinX = Math.Min(g.MinX, x);
                    g.MinZ = Math.Min(g.MinZ, z);
                    g.MaxX = Math.Max(g.MaxX, x);
                    g.MaxZ = Math.Max(g.MaxZ, z);
                    var flags = _expansion.ProtectionAt(i);
                    g.HasProtection |= (flags & (ValleyExpansionPotential.Protection.Ridge
                        | ValleyExpansionPotential.Protection.Upland)) != 0 || _expansion.SummitGroundAt(i);
                    _groups[id] = g;
                }

                for (var z = 0; z < depth; z++)
                {
                    if ((z & 31) == 0) token.ThrowIfCancellationRequested();
                    for (var x = 0; x < width; x++)
                    {
                        var i = z * width + x;
                        if (!Candidate(i)) continue;
                        var id = Root(_morphology.GetCell(i).RegionID);
                        var g = _groups[id];
                        if (!g.HasProtection || g.Cells < 64 || g.HasRim) continue;
                        var h = _morphology.GetCell(i).MeanHeight;
                        bool Drop(int dx, int dz)
                        {
                            var ax = x + dx;
                            var az = z + dz;
                            var bx = x + dx * 4;
                            var bz = z + dz * 4;
                            if ((uint)ax >= (uint)width || (uint)az >= (uint)depth
                                || (uint)bx >= (uint)width || (uint)bz >= (uint)depth)
                                return false;
                            var a = az * width + ax;
                            var b = bz * width + bx;
                            var near = _morphology.GetCell(a);
                            var far = _morphology.GetCell(b);
                            if (!near.HasConnectedLand || !far.HasConnectedLand
                                || !float.IsFinite(near.MeanHeight) || !float.IsFinite(far.MeanHeight))
                                return false;
                            if (Candidate(b) && Root(far.RegionID) == id) return false;
                            return h - near.MeanHeight >= SUMMIT_NEAR_DROP_METRES
                                && h - far.MeanHeight >= SUMMIT_MIN_RELIEF_METRES;
                        }
                        if (Drop(-1, 0) || Drop(1, 0) || Drop(0, -1) || Drop(0, 1))
                        {
                            g.HasRim = true;
                            _groups[id] = g;
                        }
                    }
                }
            }

            private int Root(int id)
            {
                while (_parent[id] != id)
                {
                    _parent[id] = _parent[_parent[id]];
                    id = _parent[id];
                }
                return id;
            }

            private void Union(int first, int second)
            {
                first = Root(first);
                second = Root(second);
                if (first == second) return;
                // The lowest existing morphology region ID owns the merged highland.
                if (first < second) _parent[second] = first;
                else _parent[first] = second;
            }

            private bool Candidate(int i)
            {
                var c = _morphology.GetCell(i);
                if (c.RegionID <= 0 || !c.HasConnectedLand || c.IsMixed || c.LandUnits == 0
                    || !float.IsFinite(c.MeanHeight) || !float.IsFinite(c.SlopeDegrees)
                    || c.SlopeDegrees > SUMMIT_BROAD_SLOPE_DEGREES)
                    return false;
                if (c.Kind != TerrainMorphology.Landform.RidgeOrSummit
                    && c.Kind != TerrainMorphology.Landform.ElevatedBench
                    && c.Kind != TerrainMorphology.Landform.Plain
                    && c.Kind != TerrainMorphology.Landform.RollingSlope)
                    return false;
                var flags = _expansion.ProtectionAt(i);
                var contours = _expansion.Input;
                if (contours.IsPrimaryFloor(i) || contours.IsTributaryFloor(i)
                    || (flags & ValleyExpansionPotential.Protection.Shoreline) != 0) return false;
                var position = _expansion.Input.ValleyPositionAt(i);
                return (flags & (ValleyExpansionPotential.Protection.Ridge
                    | ValleyExpansionPotential.Protection.Upland)) != 0
                    || _expansion.SummitGroundAt(i)
                    || float.IsFinite(position)
                        && position >= _expansion.UplandPosition - .08f;
            }

            internal int GroupAt(int index)
            {
                if (index < 0 || index >= _morphology.Width * _morphology.Depth
                    || !Candidate(index)) return 0;
                var id = Root(_morphology.GetCell(index).RegionID);
                var g = _groups[id];
                return g.HasProtection && g.HasRim && g.Cells >= 64
                    && g.MaxX - g.MinX >= 8 && g.MaxZ - g.MinZ >= 8 ? id : 0;
            }

            internal double ReceiverWeight(int index)
            {
                var id = GroupAt(index);
                if (id == 0) return 0d;
                var g = _groups[id];
                var x = index % _morphology.Width;
                var z = index / _morphology.Width;
                var inset = Math.Min(Math.Min(x - g.MinX, g.MaxX - x),
                    Math.Min(z - g.MinZ, g.MaxZ - z));
                var radius = .5d * Math.Min(g.MaxX - g.MinX, g.MaxZ - g.MinZ);
                var depth = Math.Clamp(inset / Math.Max(1d, radius), 0d, 1d);
                var crest = Smooth01(depth);
                return crest
                    * (_morphology.GetCell(index).Kind
                        == TerrainMorphology.Landform.RidgeOrSummit ? 1.10d : 1d);
            }
        }
    }
}
