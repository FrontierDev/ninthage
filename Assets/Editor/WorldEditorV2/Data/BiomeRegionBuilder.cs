using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>Refines the Azgaar biome raster onto the eroded terrain, then splits each biome into separate regions.</summary>
    internal static class BiomeRegionBuilder
    {
        private const int TARGET_CELL_METRES = 32;   // node spacing, doubled until a side fits MAX_GRID_SIDE
        private const int MAX_GRID_SIDE = 4096;
        private const int SMALL_RADIUS_NODES = 8;
        private const int LARGE_RADIUS_NODES = 32;
        private const float MIN_RELIEF = 4f;
        private const float CLIFF_LOW = 30f;
        private const float CLIFF_HIGH = 50f;
        private const float DATA_WEIGHT = 1f;
        private const int MAX_REGULARISE_ROUNDS = 512;
        private const float UNREACHED = 1e30f;
        private const int PROGRESS_POPS = 65536;
        private const byte LAND = CoastlineConditionedFields.LAND;
        private static readonly int[] OFFSET_X = { -1, 0, 1, -1, 1, -1, 0, 1 };
        private static readonly int[] OFFSET_Z = { -1, -1, -1, 0, 0, 1, 1, 1 };

        private static int NodeCount(double extent)
        {
            double spacing = TARGET_CELL_METRES;
            while (Math.Ceiling(extent / spacing) + 1d > MAX_GRID_SIDE) spacing *= 2d;
            return (int)Math.Ceiling(extent / spacing) + 1;
        }

        internal readonly struct Settings
        {
            internal readonly float BarrierWeight;     // 0..200, default 40
            internal readonly float RidgeSensitivity;  // 0.5..2, default 1
            internal readonly float Smoothness;        // 0..4, default 1
            internal readonly float BorderBand;        // metres, 250..4000, default 1000
            internal readonly float Stiffness;         // 0..50, default 9
            internal readonly float MaxGapArea;        // km², 0..200, default 25
            internal readonly float MinRegionKm2;      // km², 0..10000, default 25

            internal Settings(float barrierWeight, float ridgeSensitivity, float smoothness, float borderBand = 1000f,
                float stiffness = 9f, float maxGapArea = 25f, float minRegionKm2 = 25f)
            {
                BarrierWeight = Mathf.Clamp(barrierWeight, 0f, 200f);
                RidgeSensitivity = Mathf.Clamp(ridgeSensitivity, 0.5f, 2f);
                Smoothness = Mathf.Clamp(smoothness, 0f, 4f);
                BorderBand = Mathf.Clamp(borderBand, 250f, 4000f);
                Stiffness = Mathf.Clamp(stiffness, 0f, 50f);
                MaxGapArea = Mathf.Clamp(maxGapArea, 0f, 200f);
                MinRegionKm2 = Mathf.Clamp(minRegionKm2, 0f, 10000f);
            }

            internal static Settings Default => new Settings(40f, 1f, 1f);
        }

        internal sealed class Result
        {
            internal BiomeRegionGrid Grid { get; }
            internal bool Converged { get; }        // relaxation and regularisation both finished within their limits
            internal int RegulariseRounds { get; }
            internal int MovedNodes { get; }        // land nodes whose refined biome differs from the Azgaar biome

            internal Result(BiomeRegionGrid grid, bool converged, int regulariseRounds, int movedNodes)
            {
                Grid = grid; Converged = converged; RegulariseRounds = regulariseRounds; MovedNodes = movedNodes;
            }
        }

        internal static Result Build(ResampledHeightfields eroded, WorldAuthoringDefinition world,
            AzgaarEnvironmentalFields environment, Settings settings, Action<string, float> progress)
            => new Job(eroded, world, environment, settings, progress).Run();

        private struct Entry
        {
            internal float Distance;
            internal int Node;
            internal ushort Label;
        }

        private sealed class Job
        {
            private readonly ResampledHeightfields _eroded;
            private readonly WorldAuthoringDefinition _world;
            private readonly AzgaarEnvironmentalFields _environment;
            private readonly Settings _settings;
            private readonly Action<string, float> _progress;
            private readonly int _w, _d, _count;
            private readonly double _sx, _sz;
            private readonly float _spacing;
            private bool[] _water;
            private float[] _boundary;
            private ushort[] _prior, _seed, _label;
            private int _maxBiome;
            private float[] _d1, _d2;
            private ushort[] _l1, _l2;

            internal Job(ResampledHeightfields eroded, WorldAuthoringDefinition world, AzgaarEnvironmentalFields environment,
                Settings settings, Action<string, float> progress)
            {
                _eroded = eroded; _world = world; _environment = environment; _settings = settings; _progress = progress;
                _w = NodeCount(world.Width);
                _d = NodeCount(world.Depth);
                _count = _w * _d;
                _sx = world.Width / (_w - 1);
                _sz = world.Depth / (_d - 1);
                _spacing = (float)Math.Min(_sx, _sz);
            }

            internal Result Run()
            {
                var height = new float[_count];
                var slope = new float[_count];
                _water = new bool[_count];
                SampleTerrain(height, slope);
                BuildBoundary(height, slope);
                BuildPrior();
                var originalWater = (bool[])_water.Clone();
                SeedInteriors();
                var converged = Relax();
                var rounds = Regularise(out var regularised);
                converged &= regularised;
                _progress("Reconnect", 0f);
                Reconnect();
                _progress("Reconnect", 1f);
                var moved = 0;
                for (var i = 0; i < _count; i++)
                    if (!originalWater[i] && _label[i] != _prior[i]) moved++;
                var grid = NumberRegions();
                return new Result(grid, converged, rounds, moved);
            }

            // Step 2: per node mean land height, maximum native slope and water.
            private void SampleTerrain(float[] height, float[] slope)
            {
                var total = new int[_count]; var land = new int[_count];
                var nodeX = new int[_eroded.Width];
                for (var x = 0; x < nodeX.Length; x++)
                    nodeX[x] = Mathf.Clamp((int)Math.Round((_eroded.MinX + x * (double)_eroded.Spacing - _world.MinX) / _sx), 0, _w - 1);
                var block = ResampledHeightfields.BLOCK_SIZE;
                var elevation = new float[(block + 2) * (block + 2)];
                var types = new byte[(block + 2) * (block + 2)];
                var scratch = new byte[block * 4];
                var spacing = (float)_eroded.Spacing;
                for (var z0 = 0; z0 < _eroded.Depth; z0 += block)
                {
                    _progress("Sample terrain", (float)z0 / _eroded.Depth);
                    var rows = Math.Min(block, _eroded.Depth - z0);
                    for (var x0 = 0; x0 < _eroded.Width; x0 += block)
                    {
                        var w = Math.Min(block, _eroded.Width - x0);
                        var rx0 = Math.Max(0, x0 - 1); var rz0 = Math.Max(0, z0 - 1);
                        var rx1 = Math.Min(_eroded.Width, x0 + w + 1); var rz1 = Math.Min(_eroded.Depth, z0 + rows + 1);
                        var rw = rx1 - rx0;
                        _eroded.ReadRegionInto(rx0, rz0, rw, rz1 - rz0, elevation, types, scratch);
                        for (var z = z0; z < z0 + rows; z++)
                        {
                            var nz = Mathf.Clamp((int)Math.Round((_eroded.MinZ + z * (double)_eroded.Spacing - _world.MinZ) / _sz), 0, _d - 1);
                            for (var x = x0; x < x0 + w; x++)
                            {
                                var node = nz * _w + nodeX[x];
                                total[node]++;
                                var li = (z - rz0) * rw + x - rx0;
                                if (types[li] != LAND) continue;
                                var h = elevation[li];
                                land[node]++;
                                height[node] += h;
                                float hx0 = h, hx1 = h, hz0 = h, hz1 = h;
                                int ax0 = x, ax1 = x, az0 = z, az1 = z;
                                if (x > 0 && types[li - 1] == LAND) { hx0 = elevation[li - 1]; ax0 = x - 1; }
                                if (x + 1 < _eroded.Width && types[li + 1] == LAND) { hx1 = elevation[li + 1]; ax1 = x + 1; }
                                if (z > 0 && types[li - rw] == LAND) { hz0 = elevation[li - rw]; az0 = z - 1; }
                                if (z + 1 < _eroded.Depth && types[li + rw] == LAND) { hz1 = elevation[li + rw]; az1 = z + 1; }
                                var dx = ax1 == ax0 ? 0f : (hx1 - hx0) / ((ax1 - ax0) * spacing);
                                var dz = az1 == az0 ? 0f : (hz1 - hz0) / ((az1 - az0) * spacing);
                                var degrees = Mathf.Atan(Mathf.Sqrt(dx * dx + dz * dz)) * Mathf.Rad2Deg;
                                if (degrees > slope[node]) slope[node] = degrees;
                            }
                        }
                    }
                }
                for (var i = 0; i < _count; i++)
                {
                    height[i] = land[i] > 0 ? height[i] / land[i] : 0f;
                    _water[i] = land[i] * 2 < total[i];
                }
            }

            // Step 3: crest and cliff strength; water gets -1.
            private void BuildBoundary(float[] height, float[] slope)
            {
                _progress("Boundary strength", 0f);
                var tpiSmall = BoxTpi(height, SMALL_RADIUS_NODES);
                _progress("Boundary strength", 0.5f);
                var tpiLarge = BoxTpi(height, LARGE_RADIUS_NODES);
                var low = 0.75f / _settings.RidgeSensitivity; var high = 1.75f / _settings.RidgeSensitivity;
                _boundary = new float[_count];
                for (var i = 0; i < _count; i++)
                {
                    if (_water[i]) { _boundary[i] = -1f; continue; }
                    var crest = Math.Max(Smooth(low, high, tpiSmall[i]), Smooth(low, high, tpiLarge[i]));
                    var cliff = Smooth(CLIFF_LOW, CLIFF_HIGH, slope[i]);
                    _boundary[i] = Math.Max(crest, cliff);
                }
                _progress("Boundary strength", 1f);
            }

            private static float Smooth(float a, float b, float x)
            {
                var t = Mathf.Clamp01((x - a) / (b - a));
                return t * t * (3f - 2f * t);
            }

            // Separable box sums of the non-water heights, turned into the topographic position index of every node.
            private float[] BoxTpi(float[] height, int radius)
            {
                var sum = new float[_count]; var square = new float[_count]; var number = new float[_count];
                for (var z = 0; z < _d; z++)
                {
                    double s = 0d, q = 0d; var n = 0;
                    var row = z * _w;
                    for (var x = -radius; x < _w; x++)
                    {
                        var add = x + radius;
                        if (add < _w && !_water[row + add]) { var h = height[row + add]; s += h; q += (double)h * h; n++; }
                        var drop = x - radius - 1;
                        if (drop >= 0 && !_water[row + drop]) { var h = height[row + drop]; s -= h; q -= (double)h * h; n--; }
                        if (x < 0) continue;
                        sum[row + x] = (float)s; square[row + x] = (float)q; number[row + x] = n;
                    }
                }
                var tpi = new float[_count];
                for (var x = 0; x < _w; x++)
                {
                    double s = 0d, q = 0d, n = 0d;
                    for (var z = -radius; z < _d; z++)
                    {
                        var add = z + radius;
                        if (add < _d) { var k = add * _w + x; s += sum[k]; q += square[k]; n += number[k]; }
                        var drop = z - radius - 1;
                        if (drop >= 0) { var k = drop * _w + x; s -= sum[k]; q -= square[k]; n -= number[k]; }
                        if (z < 0) continue;
                        var i = z * _w + x;
                        if (_water[i] || n <= 0d) continue;
                        var mean = s / n;
                        var sigma = Math.Sqrt(Math.Max(q / n - mean * mean, 0d));
                        tpi[i] = (float)((height[i] - mean) / Math.Max(sigma, MIN_RELIEF));
                    }
                }
                return tpi;
            }

            // Step 4: the Azgaar biome of every node; 0 for marine or unknown.
            private void BuildPrior()
            {
                _prior = new ushort[_count];
                for (var z = 0; z < _d; z++)
                {
                    if ((z & 255) == 0) _progress("Biome baseline", (float)z / _d);
                    for (var x = 0; x < _w; x++)
                    {
                        var id = _environment.SampleAt(_world.MinX + x * _sx, _world.MinZ + z * _sz).BiomeID;
                        if (id == 0 || id == AzgaarEnvironmentalFields.UNKNOWN) continue;
                        _prior[z * _w + x] = id;
                        if (id > _maxBiome) _maxBiome = id;
                    }
                }
                _progress("Biome baseline", 1f);
            }

            // Step 5: biome interiors become fixed seeds; large unassigned pockets beyond the band are blocked.
            private void SeedInteriors()
            {
                _progress("Seed interiors", 0f);
                _seed = new ushort[_count];
                var distance = BorderDistance(_prior);
                var band = _settings.BorderBand;
                var usable = new bool[_count];
                for (var i = 0; i < _count; i++) usable[i] = !_water[i];
                for (var i = 0; i < _count; i++)
                    if (distance[i] >= band && usable[i] && _prior[i] != 0) _seed[i] = _prior[i];

                var blocked = new bool[_count];
                var visited = new bool[_count];
                var members = new List<int>();
                for (var start = 0; start < _count; start++)
                {
                    if (visited[start] || !usable[start]) continue;
                    var p = _prior[start];
                    Flood(start, visited, members, c => usable[c] && _prior[c] == p);
                    if (p != 0)
                    {
                        var seeded = false; var deepest = 0f;
                        foreach (var m in members)
                        {
                            if (_seed[m] != 0) seeded = true;
                            if (distance[m] > deepest) deepest = distance[m];
                        }
                        // A piece with no interior keeps its thickest part.
                        if (!seeded)
                            foreach (var m in members) if (distance[m] >= deepest * 0.5f) _seed[m] = p;
                    }
                    else
                    {
                        if (members.Count * _sx * _sz / 1e6 <= _settings.MaxGapArea) continue;
                        foreach (var m in members) if (distance[m] >= band) blocked[m] = true;
                    }
                }
                for (var i = 0; i < _count; i++)
                    if (blocked[i] && _seed[i] == 0) _water[i] = true;
                _progress("Seed interiors", 1f);
            }

            // Two-pass chamfer distance in metres from every node to the nearest node with a differently labelled 4-neighbour.
            private float[] BorderDistance(ushort[] prior)
            {
                var orthogonal = _spacing;
                var diagonal = orthogonal * 1.41421356f;
                var distance = new float[_count];
                Array.Fill(distance, float.PositiveInfinity);
                for (var z = 0; z < _d; z++)
                    for (var x = 0; x < _w; x++)
                    {
                        var i = z * _w + x; var p = prior[i];
                        if (x > 0 && prior[i - 1] != p || x < _w - 1 && prior[i + 1] != p
                            || z > 0 && prior[i - _w] != p || z < _d - 1 && prior[i + _w] != p)
                            distance[i] = 0f;
                    }
                for (var z = 0; z < _d; z++)
                    for (var x = 0; x < _w; x++)
                    {
                        var i = z * _w + x; var best = distance[i];
                        if (x > 0) best = Math.Min(best, distance[i - 1] + orthogonal);
                        if (z > 0)
                        {
                            best = Math.Min(best, distance[i - _w] + orthogonal);
                            if (x > 0) best = Math.Min(best, distance[i - _w - 1] + diagonal);
                            if (x < _w - 1) best = Math.Min(best, distance[i - _w + 1] + diagonal);
                        }
                        distance[i] = best;
                    }
                for (var z = _d - 1; z >= 0; z--)
                    for (var x = _w - 1; x >= 0; x--)
                    {
                        var i = z * _w + x; var best = distance[i];
                        if (x < _w - 1) best = Math.Min(best, distance[i + 1] + orthogonal);
                        if (z < _d - 1)
                        {
                            best = Math.Min(best, distance[i + _w] + orthogonal);
                            if (x < _w - 1) best = Math.Min(best, distance[i + _w + 1] + diagonal);
                            if (x > 0) best = Math.Min(best, distance[i + _w - 1] + diagonal);
                        }
                        distance[i] = best;
                    }
                return distance;
            }

            private void Flood(int start, bool[] visited, List<int> members, Func<int, bool> inside)
            {
                members.Clear();
                members.Add(start);
                visited[start] = true;
                for (var head = 0; head < members.Count; head++)
                {
                    var cx = members[head] % _w; var cz = members[head] / _w;
                    for (var d = 0; d < 8; d++)
                    {
                        var x = cx + OFFSET_X[d]; var z = cz + OFFSET_Z[d];
                        if ((uint)x >= (uint)_w || (uint)z >= (uint)_d) continue;
                        var next = z * _w + x;
                        if (visited[next] || !inside(next)) continue;
                        visited[next] = true;
                        members.Add(next);
                    }
                }
            }

            private float LabelCost(int node, ushort label)
            {
                var b = _boundary[node];
                var barrier = _settings.BarrierWeight * b * b;
                var prior = _prior[node];
                if (prior == label) return barrier;
                if (prior == 0) return 1f + barrier;
                return 1f + _settings.Stiffness + barrier;
            }

            private static bool Less(Entry a, Entry b)
                => a.Distance < b.Distance || a.Distance == b.Distance
                    && (a.Label < b.Label || a.Label == b.Label && a.Node < b.Node);

            // Step 6: the fixed point of the nearest and second-nearest biome per node, by Dijkstra.
            private bool Relax()
            {
                _d1 = new float[_count]; _d2 = new float[_count];
                _l1 = new ushort[_count]; _l2 = new ushort[_count];
                Array.Fill(_d1, UNREACHED); Array.Fill(_d2, UNREACHED);
                var heap = new List<Entry>();
                for (var i = 0; i < _count; i++)
                    if (_seed[i] != 0) Push(heap, new Entry { Distance = 0f, Node = i, Label = _seed[i] });
                var pops = 0L;
                var diagonal = _spacing * 1.41421356f;
                while (heap.Count > 0)
                {
                    var entry = Pop(heap);
                    if ((++pops & (PROGRESS_POPS - 1)) == 0) _progress("Relax", pops / (pops + heap.Count + 1f));
                    var n = entry.Node; var a = entry.Label;
                    if (_water[n] || _seed[n] != 0 && _seed[n] != a) continue;
                    if (_l1[n] == 0) { _l1[n] = a; _d1[n] = entry.Distance; }
                    else if (_l1[n] != a && _l2[n] == 0 && _seed[n] == 0) { _l2[n] = a; _d2[n] = entry.Distance; }
                    else continue;
                    var cx = n % _w; var cz = n / _w;
                    var costN = LabelCost(n, a);
                    for (var d = 0; d < 8; d++)
                    {
                        var x = cx + OFFSET_X[d]; var z = cz + OFFSET_Z[d];
                        if ((uint)x >= (uint)_w || (uint)z >= (uint)_d) continue;
                        var i = z * _w + x;
                        if (_water[i] || _seed[i] != 0 && _seed[i] != a) continue;
                        if (_l1[i] == a || _l2[i] == a || _l2[i] != 0) continue;
                        var len = (OFFSET_X[d] != 0 && OFFSET_Z[d] != 0) ? diagonal : _spacing;
                        Push(heap, new Entry { Distance = entry.Distance + len * 0.5f * (LabelCost(i, a) + costN), Node = i, Label = a });
                    }
                }
                _progress("Relax", 1f);
                return true;
            }

            private static void Push(List<Entry> heap, Entry entry)
            {
                heap.Add(entry);
                var child = heap.Count - 1;
                while (child > 0)
                {
                    var parent = (child - 1) >> 1;
                    if (!Less(entry, heap[parent])) break;
                    heap[child] = heap[parent];
                    child = parent;
                }
                heap[child] = entry;
            }

            private static Entry Pop(List<Entry> heap)
            {
                var top = heap[0];
                var last = heap[heap.Count - 1];
                heap.RemoveAt(heap.Count - 1);
                if (heap.Count == 0) return top;
                var at = 0;
                while (true)
                {
                    var child = 2 * at + 1;
                    if (child >= heap.Count) break;
                    if (child + 1 < heap.Count && Less(heap[child + 1], heap[child])) child++;
                    if (!Less(heap[child], last)) break;
                    heap[at] = heap[child];
                    at = child;
                }
                heap[at] = last;
                return top;
            }

            // Step 7: four-colour label regularisation to convergence.
            private int Regularise(out bool converged)
            {
                _label = new ushort[_count];
                var active = new List<int>[4];
                for (var p = 0; p < 4; p++) active[p] = new List<int>();
                for (var i = 0; i < _count; i++)
                {
                    if (_water[i]) continue;
                    _label[i] = _l1[i];
                    if (_seed[i] != 0 || _l1[i] == 0) continue;
                    active[(i % _w & 1) + 2 * (i / _w & 1)].Add(i);
                }
                var rounds = 0;
                converged = false;
                while (rounds < MAX_REGULARISE_ROUNDS)
                {
                    var changed = 0;
                    for (var parity = 0; parity < 4; parity++)
                        foreach (var i in active[parity])
                            if (RegulariseNode(i)) changed++;
                    rounds++;
                    _progress("Regularise", rounds / (rounds + 16f));
                    if (changed == 0) { converged = true; break; }
                }
                _progress("Regularise", 1f);
                return rounds;
            }

            private bool RegulariseNode(int i)
            {
                var l1 = _l1[i]; var l2 = _l2[i]; var d1 = _d1[i]; var d2 = _d2[i];
                var current = _label[i];
                ushort best = 0;
                var bestEnergy = 0f;
                // Candidate order: current first, so ties keep it; otherwise the lower ID wins.
                for (var k = 0; k < 3; k++)
                {
                    var candidate = k == 0 ? current : (k == 1 ? l1 : l2);
                    var d = candidate == l1 ? d1 : d2;
                    if (candidate == 0 || d >= 1e29f) continue;
                    if (candidate != l1 && candidate != l2) continue;
                    if (k > 0 && candidate == current) continue;
                    if (k == 2 && candidate == l1) continue;
                    var e = Energy(i, candidate, d, d1);
                    if (best == 0 || e < bestEnergy || e == bestEnergy && best != current && candidate < best)
                    {
                        best = candidate;
                        bestEnergy = e;
                    }
                }
                if (best == 0 || best == current) return false;
                _label[i] = best;
                return true;
            }

            private float Energy(int i, ushort candidate, float d, float d1)
            {
                var pair = 0f;
                var bi = _boundary[i];
                var cx = i % _w; var cz = i / _w;
                for (var k = 0; k < 8; k++)
                {
                    var x = cx + OFFSET_X[k]; var z = cz + OFFSET_Z[k];
                    if ((uint)x >= (uint)_w || (uint)z >= (uint)_d) continue;
                    var n = z * _w + x;
                    if (_water[n]) continue;
                    var weight = (OFFSET_X[k] != 0 && OFFSET_Z[k] != 0) ? 0.70710678f : 1f;
                    if (_label[n] != candidate) pair += weight * (1f - Math.Max(bi, _boundary[n]));
                }
                return DATA_WEIGHT * (d - d1) / _spacing + _settings.Smoothness * pair;
            }

            // Step 8: a piece of a biome not connected to one of its seeds takes the biome it shares the most edges with.
            private void Reconnect()
            {
                var visited = new bool[_count];
                var members = new List<int>();
                var neighbours = new int[_maxBiome + 1];
                while (true)
                {
                    Array.Clear(visited, 0, _count);
                    for (var seed = 0; seed < _count; seed++)
                    {
                        if (_seed[seed] == 0 || _label[seed] == 0 || visited[seed]) continue;
                        var id = _label[seed];
                        Flood(seed, visited, members, c => _label[c] == id);
                    }
                    var any = false;
                    for (var start = 0; start < _count; start++)
                    {
                        if (visited[start] || _label[start] == 0) continue;
                        var own = _label[start];
                        Flood(start, visited, members, c => _label[c] == own);
                        Array.Clear(neighbours, 0, neighbours.Length);
                        foreach (var c in members)
                        {
                            var cx = c % _w; var cz = c / _w;
                            for (var d = 0; d < 8; d++)
                            {
                                var x = cx + OFFSET_X[d]; var z = cz + OFFSET_Z[d];
                                if ((uint)x >= (uint)_w || (uint)z >= (uint)_d) continue;
                                var other = _label[z * _w + x];
                                if (other != 0 && other != own) neighbours[other]++;
                            }
                        }
                        var chosen = 0;
                        for (var id = 1; id < neighbours.Length; id++)
                            if (neighbours[id] > neighbours[chosen]) chosen = id;
                        foreach (var c in members) _label[c] = (ushort)chosen;
                        any = true;
                    }
                    if (!any) break;
                }
            }

            // Step 9: every connected area of a refined biome becomes a region; small areas join the nearest large one.
            private BiomeRegionGrid NumberRegions()
            {
                _progress("Number regions", 0f);
                var area = new int[_count];
                var areaBiome = new List<ushort>();
                var areaCount = new List<int>();
                var areaFirst = new List<int>();
                var stack = new int[_count];
                for (var start = 0; start < _count; start++)
                {
                    if (_label[start] == 0 || area[start] != 0) continue;
                    var biome = _label[start];
                    var id = areaBiome.Count + 1;
                    var top = 0; var cells = 0;
                    stack[top++] = start; area[start] = id;
                    while (top > 0)
                    {
                        var node = stack[--top]; cells++;
                        var cx = node % _w; var cz = node / _w;
                        if (cx > 0 && area[node - 1] == 0 && _label[node - 1] == biome) { area[node - 1] = id; stack[top++] = node - 1; }
                        if (cx < _w - 1 && area[node + 1] == 0 && _label[node + 1] == biome) { area[node + 1] = id; stack[top++] = node + 1; }
                        if (cz > 0 && area[node - _w] == 0 && _label[node - _w] == biome) { area[node - _w] = id; stack[top++] = node - _w; }
                        if (cz < _d - 1 && area[node + _w] == 0 && _label[node + _w] == biome) { area[node + _w] = id; stack[top++] = node + _w; }
                    }
                    areaBiome.Add(biome); areaCount.Add(cells); areaFirst.Add(start);
                }

                var total = areaBiome.Count;
                var minCells = _settings.MinRegionKm2 * 1e6;
                var large = new bool[total];
                for (var a = 0; a < total; a++) large[a] = areaCount[a] * _sx * _sz >= minCells;
                var target = new int[total];
                for (var a = 0; a < total; a++) target[a] = a;
                var biomes = new SortedSet<ushort>();
                for (var a = 0; a < total; a++) if (!large[a]) biomes.Add(areaBiome[a]);
                var owner = biomes.Count > 0 ? new int[_count] : null;
                foreach (var biome in biomes)
                {
                    var anyLarge = false;
                    for (var a = 0; a < total; a++) if (large[a] && areaBiome[a] == biome) { anyLarge = true; break; }
                    if (anyLarge)
                    {
                        Array.Fill(owner, -1);
                        var queue = stack; var head = 0; var tail = 0;
                        for (var i = 0; i < _count; i++)
                        {
                            var a = area[i] - 1;
                            if (a >= 0 && large[a] && areaBiome[a] == biome) { owner[i] = a; queue[tail++] = i; }
                        }
                        while (head < tail)
                        {
                            var node = queue[head++];
                            var cx = node % _w; var cz = node / _w;
                            var mine = owner[node];
                            if (cx > 0 && owner[node - 1] < 0) { owner[node - 1] = mine; queue[tail++] = node - 1; }
                            if (cx < _w - 1 && owner[node + 1] < 0) { owner[node + 1] = mine; queue[tail++] = node + 1; }
                            if (cz > 0 && owner[node - _w] < 0) { owner[node - _w] = mine; queue[tail++] = node - _w; }
                            if (cz < _d - 1 && owner[node + _w] < 0) { owner[node + _w] = mine; queue[tail++] = node + _w; }
                        }
                        for (var a = 0; a < total; a++)
                            if (!large[a] && areaBiome[a] == biome) target[a] = owner[areaFirst[a]];
                    }
                    else
                    {
                        var largest = -1;
                        for (var a = 0; a < total; a++)
                            if (areaBiome[a] == biome && (largest < 0 || areaCount[a] > areaCount[largest])) largest = a;
                        for (var a = 0; a < total; a++)
                            if (areaBiome[a] == biome) target[a] = largest;
                    }
                }

                var regionOf = new int[total];
                var regionCount = 0;
                for (var a = 0; a < total; a++)
                    if (target[a] == a) regionOf[a] = ++regionCount;
                if (regionCount > ushort.MaxValue)
                    throw new InvalidOperationException("Too many biome regions. Raise the minimum region area.");

                var labels = new ushort[_count];
                var cellTotals = new int[regionCount];
                var sumX = new double[regionCount]; var sumZ = new double[regionCount];
                for (var z = 0; z < _d; z++)
                    for (var x = 0; x < _w; x++)
                    {
                        var i = z * _w + x;
                        if (area[i] == 0) continue;
                        var r = regionOf[target[area[i] - 1]];
                        labels[i] = (ushort)r;
                        cellTotals[r - 1]++;
                        sumX[r - 1] += _world.MinX + x * _sx; sumZ[r - 1] += _world.MinZ + z * _sz;
                    }
                var regions = new BiomeRegionGrid.Region[regionCount];
                for (var a = 0; a < total; a++)
                {
                    if (target[a] != a) continue;
                    var r = regionOf[a];
                    regions[r - 1] = new BiomeRegionGrid.Region((ushort)r, areaBiome[a], cellTotals[r - 1],
                        sumX[r - 1] / cellTotals[r - 1], sumZ[r - 1] / cellTotals[r - 1]);
                }
                _progress("Number regions", 1f);
                return new BiomeRegionGrid(_world.MinX, _world.MinZ, _world.Width, _world.Depth, _w, _d, _settings.MinRegionKm2, labels, regions);
            }
        }
    }
}
