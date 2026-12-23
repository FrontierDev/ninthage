using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>Derives zones from ground a player can walk on: cliffs, steep faces and water are borders, and large areas split at narrow passes.</summary>
    internal sealed class WalkableZoning
    {
        private const float SPECK_AREA_KM2 = 0.05f;
        private const float HOLE_AREA_KM2 = 0.02f;
        private const byte LAND = CoastlineConditionedFields.LAND;
        private static readonly int[] OFFSET_X = { -1, 0, 1, -1, 1, -1, 0, 1 };
        private static readonly int[] OFFSET_Z = { -1, -1, -1, 0, 0, 1, 1, 1 };

        internal readonly struct Settings
        {
            internal readonly float MaxSlope;     // degrees, 20..60, default NavMesh agentSlope
            internal readonly float SplitRatio;   // 0.3..0.9, default 0.6: split where a passage is narrower than this share of the smaller side's widest point
            internal readonly float MinZoneArea;  // km², 0.5..100, default 5

            internal Settings(float maxSlope, float splitRatio = 0.6f, float minZoneArea = 5f)
            {
                MaxSlope = Mathf.Clamp(maxSlope, 20f, 60f);
                SplitRatio = Mathf.Clamp(splitRatio, 0.3f, 0.9f);
                MinZoneArea = Mathf.Clamp(minZoneArea, 0.5f, 100f);
            }

            internal static Settings Default => new Settings(UnityEngine.AI.NavMesh.GetSettingsByIndex(0).agentSlope);
        }

        internal sealed class Region
        {
            internal int Nodes;
            internal int PeakNode;
            internal float PeakWidth;
        }

        internal sealed class Result
        {
            internal int[] Labels { get; }              // 0 = water/none, else region index + 1
            internal bool[] Walkable { get; }
            internal IReadOnlyList<Region> Regions { get; }
            internal string Note { get; }               // set when the zone cap was applied

            internal Result(int[] labels, bool[] walkable, IReadOnlyList<Region> regions, string note)
            {
                Labels = labels; Walkable = walkable; Regions = regions; Note = note;
            }
        }

        private enum Stage { Sample, Clean, Width, Basins, Merge, Steep, Regions, Done }

        private readonly ResampledHeightfields _eroded;
        private readonly ZoneDocument _document;
        private readonly Settings _settings;
        private readonly int _width, _depth, _count, _bandCount;
        private readonly int[] _nodeX;
        private readonly float[] _tileElevation = new float[(ResampledHeightfields.BLOCK_SIZE + 2) * (ResampledHeightfields.BLOCK_SIZE + 2)];
        private readonly byte[] _tileTypes = new byte[(ResampledHeightfields.BLOCK_SIZE + 2) * (ResampledHeightfields.BLOCK_SIZE + 2)];
        private readonly byte[] _scratch = new byte[ResampledHeightfields.BLOCK_SIZE * 4];
        private Stage _stage;
        private int _band;
        private int[] _total, _land, _walk;
        private bool[] _water, _walkable, _core;
        private float[] _w;
        private int[] _basin, _labels;
        private readonly List<int> _parent = new();
        private Dictionary<int, Dictionary<int, float>> _adjacency;
        private int[] _groupNodes;
        private List<int> _kept;
        private string _note;
        private Result _result;

        internal WalkableZoning(ResampledHeightfields eroded, ZoneDocument document, Settings settings)
        {
            _eroded = eroded; _document = document; _settings = settings;
            _width = document.Width; _depth = document.Depth; _count = _width * _depth;
            _nodeX = new int[eroded.Width];
            for (var x = 0; x < _nodeX.Length; x++)
                _nodeX[x] = Mathf.Clamp((int)Math.Round((eroded.MinX + x * (double)eroded.Spacing - document.MinX) / document.SpacingX), 0, _width - 1);
            _total = new int[_count]; _land = new int[_count]; _walk = new int[_count];
            _bandCount = (eroded.Depth + ResampledHeightfields.BLOCK_SIZE - 1) / ResampledHeightfields.BLOCK_SIZE;
        }

        internal string Phase => _stage switch
        {
            Stage.Sample => "Sample",
            Stage.Clean => "Clean",
            Stage.Width => "Width field",
            Stage.Basins => "Basins",
            Stage.Merge => "Merge small zones",
            Stage.Steep => "Steep land",
            _ => "Regions"
        };

        internal float Progress => _stage switch
        {
            Stage.Sample => 0.6f * _band / _bandCount,
            Stage.Clean => 0.6f,
            Stage.Width => 0.7f,
            Stage.Basins => 0.8f,
            Stage.Merge => 0.9f,
            Stage.Steep => 0.95f,
            Stage.Regions => 0.98f,
            _ => 1f
        };

        internal bool Step()
        {
            switch (_stage)
            {
                case Stage.Sample: SampleBand(); break;
                case Stage.Clean: Clean(); _stage = Stage.Width; break;
                case Stage.Width: BuildWidth(); _stage = Stage.Basins; break;
                case Stage.Basins: FloodBasins(); _stage = Stage.Merge; break;
                case Stage.Merge: MergeSmall(); _stage = Stage.Steep; break;
                case Stage.Steep: GrowSteep(); _stage = Stage.Regions; break;
                case Stage.Regions: BuildRegions(); _stage = Stage.Done; break;
            }
            return _stage == Stage.Done;
        }

        internal Result Finish() => _result;

        private double Area(int nodes) => nodes * _document.SpacingX * _document.SpacingZ / 1e6;

        // Phase 1: count native samples per document node: total, land and land within the slope limit.
        private void SampleBand()
        {
            var block = ResampledHeightfields.BLOCK_SIZE;
            var z0 = _band * block;
            var rows = Math.Min(block, _eroded.Depth - z0);
            var spacing = (float)_eroded.Spacing;
            for (var x0 = 0; x0 < _eroded.Width; x0 += block)
            {
                var w = Math.Min(block, _eroded.Width - x0);
                var rx0 = Math.Max(0, x0 - 1); var rz0 = Math.Max(0, z0 - 1);
                var rx1 = Math.Min(_eroded.Width, x0 + w + 1); var rz1 = Math.Min(_eroded.Depth, z0 + rows + 1);
                var rw = rx1 - rx0;
                _eroded.ReadRegionInto(rx0, rz0, rw, rz1 - rz0, _tileElevation, _tileTypes, _scratch);
                for (var z = z0; z < z0 + rows; z++)
                {
                    var nz = Mathf.Clamp((int)Math.Round((_eroded.MinZ + z * (double)_eroded.Spacing - _document.MinZ) / _document.SpacingZ), 0, _depth - 1);
                    for (var x = x0; x < x0 + w; x++)
                    {
                        var node = nz * _width + _nodeX[x];
                        _total[node]++;
                        var li = (z - rz0) * rw + x - rx0;
                        if (_tileTypes[li] != LAND) continue;
                        var h = _tileElevation[li];
                        _land[node]++;
                        float hx0 = h, hx1 = h, hz0 = h, hz1 = h;
                        int ax0 = x, ax1 = x, az0 = z, az1 = z;
                        if (x > 0 && _tileTypes[li - 1] == LAND) { hx0 = _tileElevation[li - 1]; ax0 = x - 1; }
                        if (x + 1 < _eroded.Width && _tileTypes[li + 1] == LAND) { hx1 = _tileElevation[li + 1]; ax1 = x + 1; }
                        if (z > 0 && _tileTypes[li - rw] == LAND) { hz0 = _tileElevation[li - rw]; az0 = z - 1; }
                        if (z + 1 < _eroded.Depth && _tileTypes[li + rw] == LAND) { hz1 = _tileElevation[li + rw]; az1 = z + 1; }
                        var dx = ax1 == ax0 ? 0f : (hx1 - hx0) / ((ax1 - ax0) * spacing);
                        var dz = az1 == az0 ? 0f : (hz1 - hz0) / ((az1 - az0) * spacing);
                        var degrees = Mathf.Atan(Mathf.Sqrt(dx * dx + dz * dz)) * Mathf.Rad2Deg;
                        if (degrees <= _settings.MaxSlope) _walk[node]++;
                    }
                }
            }
            if (++_band == _bandCount) _stage = Stage.Clean;
        }

        // Phase 2: classify nodes, then remove walkable specks and fill small enclosed steep holes.
        private void Clean()
        {
            _water = new bool[_count]; _walkable = new bool[_count];
            for (var i = 0; i < _count; i++)
            {
                _water[i] = _land[i] * 2 < _total[i];
                _walkable[i] = _total[i] > 0 && _walk[i] * 2 >= _total[i];
            }
            _total = _land = _walk = null;

            var visited = new bool[_count];
            var members = new List<int>();
            for (var start = 0; start < _count; start++)
            {
                if (visited[start] || !_walkable[start]) continue;
                Flood(start, visited, members, c => _walkable[c]);
                if (Area(members.Count) < SPECK_AREA_KM2)
                    foreach (var m in members) _walkable[m] = false;
            }

            Array.Clear(visited, 0, visited.Length);
            for (var start = 0; start < _count; start++)
            {
                if (visited[start] || _water[start] || _walkable[start]) continue;
                Flood(start, visited, members, c => !_water[c] && !_walkable[c]);
                if (Area(members.Count) >= HOLE_AREA_KM2 || !Enclosed(members)) continue;
                foreach (var m in members) _walkable[m] = true;
            }
        }

        // True when every neighbour of the component, outside it, is walkable: no water and not the grid edge.
        private bool Enclosed(List<int> members)
        {
            foreach (var m in members)
            {
                var cx = m % _width; var cz = m / _width;
                for (var d = 0; d < 8; d++)
                {
                    var x = cx + OFFSET_X[d]; var z = cz + OFFSET_Z[d];
                    if ((uint)x >= (uint)_width || (uint)z >= (uint)_depth) return false;
                    if (_water[z * _width + x]) return false;
                }
            }
            return true;
        }

        private void Flood(int start, bool[] visited, List<int> members, Func<int, bool> inside)
        {
            members.Clear();
            members.Add(start);
            visited[start] = true;
            for (var head = 0; head < members.Count; head++)
            {
                var cx = members[head] % _width; var cz = members[head] / _width;
                for (var d = 0; d < 8; d++)
                {
                    var x = cx + OFFSET_X[d]; var z = cz + OFFSET_Z[d];
                    if ((uint)x >= (uint)_width || (uint)z >= (uint)_depth) continue;
                    var next = z * _width + x;
                    if (visited[next] || !inside(next)) continue;
                    visited[next] = true;
                    members.Add(next);
                }
            }
        }

        // Phase 3: two-pass 3-4 chamfer distance in metres from every walkable node to the nearest non-walkable node or the grid edge.
        private void BuildWidth()
        {
            var orthogonal = (float)Math.Min(_document.SpacingX, _document.SpacingZ);
            var diagonal = orthogonal * 4f / 3f;
            _w = new float[_count];
            for (var z = 0; z < _depth; z++)
                for (var x = 0; x < _width; x++)
                {
                    var i = z * _width + x;
                    if (!_walkable[i]) continue;
                    _w[i] = x == 0 || z == 0 || x == _width - 1 || z == _depth - 1 ? orthogonal : float.PositiveInfinity;
                }
            for (var z = 0; z < _depth; z++)
                for (var x = 0; x < _width; x++)
                {
                    var i = z * _width + x; var best = _w[i];
                    if (x > 0) best = Math.Min(best, _w[i - 1] + orthogonal);
                    if (z > 0)
                    {
                        best = Math.Min(best, _w[i - _width] + orthogonal);
                        if (x > 0) best = Math.Min(best, _w[i - _width - 1] + diagonal);
                        if (x < _width - 1) best = Math.Min(best, _w[i - _width + 1] + diagonal);
                    }
                    _w[i] = best;
                }
            for (var z = _depth - 1; z >= 0; z--)
                for (var x = _width - 1; x >= 0; x--)
                {
                    var i = z * _width + x; var best = _w[i];
                    if (x < _width - 1) best = Math.Min(best, _w[i + 1] + orthogonal);
                    if (z < _depth - 1)
                    {
                        best = Math.Min(best, _w[i + _width] + orthogonal);
                        if (x < _width - 1) best = Math.Min(best, _w[i + _width + 1] + diagonal);
                        if (x > 0) best = Math.Min(best, _w[i + _width - 1] + diagonal);
                    }
                    _w[i] = best;
                }
        }

        private int Find(int basin)
        {
            var root = basin;
            while (_parent[root] != root) root = _parent[root];
            while (_parent[basin] != root) { var next = _parent[basin]; _parent[basin] = root; basin = next; }
            return root;
        }

        // Phase 4: visit walkable nodes from the widest to the narrowest; basins merge across wide openings and stay apart across narrow passes.
        private void FloodBasins()
        {
            var peak = new List<float>();
            var maxBucket = 0;
            for (var i = 0; i < _count; i++)
                if (_walkable[i]) maxBucket = Math.Max(maxBucket, (int)_w[i]);
            var starts = new int[maxBucket + 2];
            var walkableNodes = 0;
            for (var i = 0; i < _count; i++)
                if (_walkable[i]) { starts[maxBucket - (int)_w[i] + 1]++; walkableNodes++; }
            for (var b = 1; b < starts.Length; b++) starts[b] += starts[b - 1];
            var order = new int[walkableNodes];
            for (var i = 0; i < _count; i++)
                if (_walkable[i]) order[starts[maxBucket - (int)_w[i]]++] = i;

            _basin = new int[_count];
            Array.Fill(_basin, -1);
            var saddles = new Dictionary<long, float>();
            var roots = new List<int>(8);
            var ratio = _settings.SplitRatio;
            foreach (var i in order)
            {
                roots.Clear();
                var cx = i % _width; var cz = i / _width;
                for (var d = 0; d < 8; d++)
                {
                    var x = cx + OFFSET_X[d]; var z = cz + OFFSET_Z[d];
                    if ((uint)x >= (uint)_width || (uint)z >= (uint)_depth) continue;
                    var b = _basin[z * _width + x];
                    if (b < 0) continue;
                    var root = Find(b);
                    if (!roots.Contains(root)) roots.Add(root);
                }
                var here = _w[i];
                if (roots.Count == 0)
                {
                    _basin[i] = _parent.Count;
                    _parent.Add(_parent.Count);
                    peak.Add(here);
                    continue;
                }
                for (var a = 0; a < roots.Count; a++)
                    for (var c = a + 1; c < roots.Count; c++)
                    {
                        var ra = Find(roots[a]); var rb = Find(roots[c]);
                        if (ra == rb) continue;
                        if (here >= ratio * Math.Min(peak[ra], peak[rb]))
                        {
                            _parent[rb] = ra;
                            peak[ra] = Math.Max(peak[ra], peak[rb]);
                        }
                        else
                        {
                            var key = ((long)Math.Min(ra, rb) << 32) | (uint)Math.Max(ra, rb);
                            saddles[key] = saddles.TryGetValue(key, out var old) ? Math.Max(old, here) : here;
                        }
                    }
                var best = Find(roots[0]);
                for (var a = 1; a < roots.Count; a++)
                {
                    var r = Find(roots[a]);
                    if (peak[r] > peak[best]) best = r;
                }
                _basin[i] = best;
            }

            _groupNodes = new int[_parent.Count];
            for (var i = 0; i < _count; i++)
                if (_basin[i] >= 0) _groupNodes[Find(_basin[i])]++;
            _adjacency = new Dictionary<int, Dictionary<int, float>>();
            foreach (var pair in saddles)
            {
                var ra = Find((int)(pair.Key >> 32)); var rb = Find((int)(pair.Key & 0xFFFFFFFF));
                if (ra == rb) continue;
                Connect(ra, rb, pair.Value);
            }
        }

        private void Connect(int a, int b, float saddle)
        {
            if (!_adjacency.TryGetValue(a, out var ofA)) _adjacency[a] = ofA = new Dictionary<int, float>();
            if (!_adjacency.TryGetValue(b, out var ofB)) _adjacency[b] = ofB = new Dictionary<int, float>();
            ofA[b] = ofA.TryGetValue(b, out var old) ? Math.Max(old, saddle) : saddle;
            ofB[a] = ofA[b];
        }

        // Phase 5: merge zones below the minimum area, then enforce the zone cap, into the neighbour with the widest saddle.
        private void MergeSmall()
        {
            var minNodes = (int)Math.Ceiling(_settings.MinZoneArea * 1e6 / (_document.SpacingX * _document.SpacingZ));
            var alive = new HashSet<int>();
            for (var r = 0; r < _parent.Count; r++)
                if (_parent[r] == r && _groupNodes[r] > 0) alive.Add(r);
            var queue = new SortedSet<(int Size, int ID)>();
            foreach (var r in alive)
                if (_adjacency.ContainsKey(r)) queue.Add((_groupNodes[r], r));

            while (queue.Count > 0 && queue.Min.Size < minNodes) MergeInto(queue.Min.ID, alive, queue);
            if (alive.Count > ZoneDocument.MAX_ID) _note = "Capped at 255 zones; raise the minimum zone area.";
            while (alive.Count > ZoneDocument.MAX_ID && queue.Count > 0) MergeInto(queue.Min.ID, alive, queue);

            _kept = new List<int>(alive);
            if (_kept.Count > ZoneDocument.MAX_ID)
            {
                _kept.Sort((a, b) => _groupNodes[b] != _groupNodes[a] ? _groupNodes[b].CompareTo(_groupNodes[a]) : a.CompareTo(b));
                _kept.RemoveRange(ZoneDocument.MAX_ID, _kept.Count - ZoneDocument.MAX_ID);
            }
            _adjacency = null;
        }

        private void MergeInto(int small, HashSet<int> alive, SortedSet<(int Size, int ID)> queue)
        {
            var neighbours = _adjacency[small];
            var target = -1; var widest = float.NegativeInfinity;
            foreach (var pair in neighbours)
                if (pair.Value > widest || pair.Value == widest && pair.Key < target) { widest = pair.Value; target = pair.Key; }

            queue.Remove((_groupNodes[small], small));
            queue.Remove((_groupNodes[target], target));
            _parent[small] = target;
            _groupNodes[target] += _groupNodes[small];
            alive.Remove(small);
            var ofTarget = _adjacency[target];
            ofTarget.Remove(small);
            foreach (var pair in neighbours)
            {
                if (pair.Key == target) continue;
                var ofOther = _adjacency[pair.Key];
                ofOther.Remove(small);
                ofTarget[pair.Key] = ofTarget.TryGetValue(pair.Key, out var old) ? Math.Max(old, pair.Value) : pair.Value;
                ofOther[target] = ofTarget[pair.Key];
            }
            _adjacency.Remove(small);
            if (ofTarget.Count > 0) queue.Add((_groupNodes[target], target));
            else _adjacency.Remove(target);
        }

        // Phase 6: every land node takes the nearest zone, so no gap is left where a player could fall.
        private void GrowSteep()
        {
            var map = new Dictionary<int, int>();
            foreach (var r in _kept) map[r] = 0;
            _labels = new int[_count];
            _core = new bool[_count];
            var next = 0;
            var frontier = new List<int>();
            for (var i = 0; i < _count; i++)
            {
                if (_basin[i] < 0) continue;
                var root = Find(_basin[i]);
                if (!map.TryGetValue(root, out var label)) continue;
                if (label == 0) map[root] = label = ++next;
                _labels[i] = label; _core[i] = true;
                frontier.Add(i);
            }
            var candidate = new int[_count];
            var upcoming = new List<int>();
            while (frontier.Count > 0)
            {
                upcoming.Clear();
                foreach (var f in frontier)
                {
                    var cx = f % _width; var cz = f / _width;
                    for (var d = 0; d < 8; d++)
                    {
                        var x = cx + OFFSET_X[d]; var z = cz + OFFSET_Z[d];
                        if ((uint)x >= (uint)_width || (uint)z >= (uint)_depth) continue;
                        var n = z * _width + x;
                        if (_labels[n] != 0 || _water[n]) continue;
                        if (candidate[n] == 0) { candidate[n] = _labels[f]; upcoming.Add(n); }
                        else if (_labels[f] < candidate[n]) candidate[n] = _labels[f];
                    }
                }
                foreach (var n in upcoming) { _labels[n] = candidate[n]; candidate[n] = 0; }
                (frontier, upcoming) = (upcoming, frontier);
            }
        }

        // Phase 7: node counts and the most open walkable node of every zone.
        private void BuildRegions()
        {
            var regions = new List<Region>();
            for (var i = 0; i < _count; i++)
            {
                var label = _labels[i];
                if (label == 0) continue;
                while (regions.Count < label) regions.Add(new Region { PeakNode = -1 });
                var region = regions[label - 1];
                region.Nodes++;
                if (_core[i] && (region.PeakNode < 0 || _w[i] > region.PeakWidth))
                {
                    region.PeakWidth = _w[i]; region.PeakNode = i;
                }
            }
            _result = new Result(_labels, _walkable, regions, _note);
        }
    }
}
