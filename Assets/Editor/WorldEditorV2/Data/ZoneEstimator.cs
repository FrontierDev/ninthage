using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>Proposes zone regions from zone markers by cost-weighted travel over the terrain morphology.</summary>
    internal static class ZoneEstimator
    {
        private const int SNAP_CELLS = 8;
        private const int MIN_COMPONENT_CELLS = 256;
        private const int WATER_FILL_MAX_CELLS = 256;
        private const float DIAGONAL = 1.41421356f;
        private const float BENCH_MULTIPLIER = 1.5f;
        private const float SLOPE_MULTIPLIER = 2f;
        private const float SIDE_MULTIPLIER = 3f;
        private const float STEEP_MULTIPLIER = 12f;
        private const float RIDGE_MULTIPLIER = 30f;
        private const float SLOPE_REFERENCE_DEGREES = 30f;
        private const int SEED_PROTECT_CELLS = 2;

        internal readonly struct Settings
        {
            internal readonly float BarrierStrength;   // multiplies the Steep and Ridge costs; 0.25..4, default 1
            internal readonly int SmoothingCells;      // mode-filter radius in morphology cells; 0..4, default 2
            internal readonly int BarrierTolerance;    // barrier cells a zone may cross on its best path; 0..12, default 4

            internal Settings(float barrierStrength, int smoothingCells, int barrierTolerance)
            {
                BarrierStrength = Mathf.Clamp(barrierStrength, 0.25f, 4f);
                SmoothingCells = Mathf.Clamp(smoothingCells, 0, 4);
                BarrierTolerance = Mathf.Clamp(barrierTolerance, 0, 12);
            }
        }

        internal sealed class ZoneReport
        {
            internal byte ZoneID;
            internal bool Valid;          // false when no non-water cell lies within SNAP_CELLS of the marker
            internal bool Snapped;        // true when the seed moved to a different cell
            internal bool ReachLimited;   // true when the search stopped at least once because a cell lay beyond the reach distance
            internal bool BarrierLimited; // true when the search stopped at least once because a path would cross too many barrier cells
            internal int Nodes;           // document nodes settled by this marker that kept their label after clean-up
        }

        internal sealed class Result
        {
            internal byte[] Zones { get; }
            internal IReadOnlyList<ZoneReport> Reports { get; }

            internal Result(byte[] zones, IReadOnlyList<ZoneReport> reports)
            {
                Zones = zones; Reports = reports;
            }
        }

        private struct Entry
        {
            internal float Distance;
            internal int Cell;
            internal short Marker;
        }

        // Array-backed binary min-heap ordered by distance, then marker index, then cell.
        private sealed class Heap
        {
            private Entry[] _items = new Entry[1024];
            private int _count;
            internal int Count => _count;

            private static bool Less(in Entry a, in Entry b)
                => a.Distance != b.Distance ? a.Distance < b.Distance
                    : a.Marker != b.Marker ? a.Marker < b.Marker : a.Cell < b.Cell;

            internal void Push(Entry entry)
            {
                if (_count == _items.Length) Array.Resize(ref _items, _count * 2);
                var i = _count++;
                while (i > 0)
                {
                    var parent = (i - 1) >> 1;
                    if (!Less(entry, _items[parent])) break;
                    _items[i] = _items[parent];
                    i = parent;
                }
                _items[i] = entry;
            }

            internal Entry Pop()
            {
                var top = _items[0];
                var last = _items[--_count];
                var i = 0;
                while (true)
                {
                    var child = 2 * i + 1;
                    if (child >= _count) break;
                    if (child + 1 < _count && Less(_items[child + 1], _items[child])) child++;
                    if (!Less(_items[child], last)) break;
                    _items[i] = _items[child];
                    i = child;
                }
                if (_count > 0) _items[i] = last;
                return top;
            }
        }

        internal static Result Estimate(TerrainMorphology morphology, ZoneDocument document, Settings settings)
        {
            var width = morphology.Width;
            var depth = morphology.Depth;
            var count = width * depth;
            var markers = new List<ZoneDocument.Zone>();
            foreach (var zone in document.Zones)
                if (zone.Placed) markers.Add(zone);
            var cellSize = (float)morphology.CellSize;

            var water = new bool[count];
            var barrier = new bool[count];
            var cost = new float[count];
            for (var i = 0; i < count; i++)
            {
                var cell = morphology.GetCell(i);
                water[i] = cell.Kind == TerrainMorphology.Landform.Water;
                barrier[i] = cell.Kind == TerrainMorphology.Landform.SteepSlope || cell.Kind == TerrainMorphology.Landform.RidgeOrSummit;
                if (water[i]) continue;
                var ratio = cell.SlopeDegrees / SLOPE_REFERENCE_DEGREES;
                cost[i] = cellSize * Multiplier(cell.Kind, settings.BarrierStrength) * (1f + ratio * ratio);
            }

            var reports = new ZoneReport[markers.Count];
            var seeds = new int[markers.Count];
            var distance = new float[count];
            var crossed = new byte[count];
            var owner = new short[count];
            var pending = new short[count];
            Array.Fill(distance, float.PositiveInfinity);
            Array.Fill(owner, (short)-1);
            Array.Fill(pending, short.MaxValue);
            var heap = new Heap();
            for (var m = 0; m < markers.Count; m++)
            {
                reports[m] = new ZoneReport { ZoneID = markers[m].ID };
                seeds[m] = -1;
                var original = morphology.CellAt(markers[m].MarkerX, markers[m].MarkerZ);
                if (original < 0) continue;
                var seed = original;
                if (water[original])
                {
                    seed = -1;
                    var ox = original % width; var oz = original / width;
                    var best = int.MaxValue;
                    for (var z = Math.Max(0, oz - SNAP_CELLS); z <= Math.Min(depth - 1, oz + SNAP_CELLS); z++)
                        for (var x = Math.Max(0, ox - SNAP_CELLS); x <= Math.Min(width - 1, ox + SNAP_CELLS); x++)
                        {
                            var index = z * width + x;
                            if (water[index]) continue;
                            var d = (x - ox) * (x - ox) + (z - oz) * (z - oz);
                            if (d < best) { best = d; seed = index; }
                        }
                    if (seed < 0) continue;
                }
                reports[m].Valid = true;
                reports[m].Snapped = seed != original;
                seeds[m] = seed;
                if (distance[seed] > 0f)
                {
                    distance[seed] = 0f; pending[seed] = (short)m;
                    heap.Push(new Entry { Distance = 0f, Cell = seed, Marker = (short)m });
                }
            }

            while (heap.Count > 0)
            {
                var entry = heap.Pop();
                if (owner[entry.Cell] >= 0) continue;
                owner[entry.Cell] = entry.Marker;
                var cx = entry.Cell % width; var cz = entry.Cell / width;
                for (var dz = -1; dz <= 1; dz++)
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        if (dx == 0 && dz == 0) continue;
                        var x = cx + dx; var z = cz + dz;
                        if ((uint)x >= (uint)width || (uint)z >= (uint)depth) continue;
                        var next = z * width + x;
                        if (water[next] || owner[next] >= 0) continue;
                        var step = 0.5f * (cost[entry.Cell] + cost[next]) * (dx != 0 && dz != 0 ? DIAGONAL : 1f);
                        var passed = crossed[entry.Cell] + (barrier[next] ? 1 : 0);
                        if (passed > settings.BarrierTolerance) { reports[entry.Marker].BarrierLimited = true; continue; }
                        var total = entry.Distance + step;
                        if (total > distance[next] || total == distance[next] && entry.Marker >= pending[next]) continue;
                        distance[next] = total; pending[next] = entry.Marker; crossed[next] = (byte)passed;
                        heap.Push(new Entry { Distance = total, Cell = next, Marker = entry.Marker });
                    }
            }

            // Phase 2: clip each zone to its reach and keep only the part connected to its seed.
            var label = new byte[count];
            for (var i = 0; i < count; i++)
            {
                var m = owner[i];
                if (m < 0) continue;
                var ex = i % width - seeds[m] % width; var ez = i / width - seeds[m] / width;
                if (Math.Sqrt(ex * ex + ez * ez) * cellSize <= markers[m].Reach) label[i] = markers[m].ID;
                else reports[m].ReachLimited = true;
            }
            var connected = new bool[count];
            var visited = new bool[count];
            var members = new List<int>();
            for (var m = 0; m < markers.Count; m++)
            {
                var id = markers[m].ID;
                if (seeds[m] < 0 || label[seeds[m]] != id || visited[seeds[m]]) continue;
                Flood(seeds[m], width, depth, visited, members, c => label[c] == id);
                foreach (var c in members) connected[c] = true;
            }
            for (var i = 0; i < count; i++)
                if (!connected[i]) label[i] = 0;

            var before = (byte[])label.Clone();
            if (settings.SmoothingCells > 0)
            {
                label = Smooth(label, water, width, depth, settings.SmoothingCells);
                RestoreSeedAreas(label, before, seeds, water, width, depth);
            }
            RemoveIslands(label, seeds, width, depth);
            FillHoles(label, water, width, depth);

            var nodes = new byte[document.Width * document.Depth];
            for (var iz = 0; iz < document.Depth; iz++)
                for (var ix = 0; ix < document.Width; ix++)
                {
                    var cell = morphology.CellAt(document.MinX + ix * document.SpacingX, document.MinZ + iz * document.SpacingZ);
                    if (cell < 0) continue;
                    nodes[iz * document.Width + ix] = label[cell];
                    if (owner[cell] >= 0 && label[cell] == markers[owner[cell]].ID) reports[owner[cell]].Nodes++;
                }
            return new Result(nodes, reports);
        }

        private static float Multiplier(TerrainMorphology.Landform kind, float barrierStrength)
        {
            switch (kind)
            {
                case TerrainMorphology.Landform.ElevatedBench: return BENCH_MULTIPLIER;
                case TerrainMorphology.Landform.RollingSlope:
                case TerrainMorphology.Landform.MixedCoast: return SLOPE_MULTIPLIER;
                case TerrainMorphology.Landform.ValleySide:
                case TerrainMorphology.Landform.Uncertain: return SIDE_MULTIPLIER;
                case TerrainMorphology.Landform.SteepSlope: return STEEP_MULTIPLIER * barrierStrength;
                case TerrainMorphology.Landform.RidgeOrSummit: return RIDGE_MULTIPLIER * barrierStrength;
                default: return 1f;
            }
        }

        // One mode-filter pass over non-water cells within the radius of a labelled cell, from a copy.
        private static byte[] Smooth(byte[] label, bool[] water, int width, int depth, int radius)
        {
            var result = (byte[])label.Clone();
            var votes = new int[256];
            for (var cz = 0; cz < depth; cz++)
                for (var cx = 0; cx < width; cx++)
                {
                    var index = cz * width + cx;
                    if (water[index]) continue;
                    var any = false;
                    for (var z = Math.Max(0, cz - radius); z <= Math.Min(depth - 1, cz + radius); z++)
                        for (var x = Math.Max(0, cx - radius); x <= Math.Min(width - 1, cx + radius); x++)
                        {
                            var n = z * width + x;
                            if (water[n]) continue;
                            votes[label[n]]++;
                            any |= label[n] != 0;
                        }
                    if (any)
                    {
                        var top = 0;
                        for (var id = 0; id < 256; id++) top = Math.Max(top, votes[id]);
                        var chosen = votes[label[index]] == top ? label[index] : 0;
                        if (votes[label[index]] != top)
                            for (var id = 0; id < 256; id++)
                                if (votes[id] == top) { chosen = id; break; }
                        result[index] = (byte)chosen;
                    }
                    for (var z = Math.Max(0, cz - radius); z <= Math.Min(depth - 1, cz + radius); z++)
                        for (var x = Math.Max(0, cx - radius); x <= Math.Min(width - 1, cx + radius); x++)
                            votes[label[z * width + x]] = 0;
                }
            return result;
        }

        // Smoothing may not delete the cells around a marker: restore the pre-smoothing label near each seed.
        private static void RestoreSeedAreas(byte[] label, byte[] before, int[] seeds, bool[] water, int width, int depth)
        {
            foreach (var seed in seeds)
            {
                if (seed < 0 || before[seed] == 0) continue;
                var sx = seed % width; var sz = seed / width;
                for (var z = Math.Max(0, sz - SEED_PROTECT_CELLS); z <= Math.Min(depth - 1, sz + SEED_PROTECT_CELLS); z++)
                    for (var x = Math.Max(0, sx - SEED_PROTECT_CELLS); x <= Math.Min(width - 1, sx + SEED_PROTECT_CELLS); x++)
                    {
                        var c = z * width + x;
                        if (!water[c] && before[c] == before[seed]) label[c] = before[c];
                    }
            }
        }

        // Visits the 8-connected component of cells that satisfy the predicate, starting at start.
        private static int Flood(int start, int width, int depth, bool[] visited, List<int> members, Func<int, bool> inside)
        {
            members.Clear();
            members.Add(start);
            visited[start] = true;
            for (var head = 0; head < members.Count; head++)
            {
                var cx = members[head] % width; var cz = members[head] / width;
                for (var dz = -1; dz <= 1; dz++)
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        var x = cx + dx; var z = cz + dz;
                        if ((uint)x >= (uint)width || (uint)z >= (uint)depth) continue;
                        var next = z * width + x;
                        if (visited[next] || !inside(next)) continue;
                        visited[next] = true;
                        members.Add(next);
                    }
            }
            return members.Count;
        }

        private static void RemoveIslands(byte[] label, int[] seeds, int width, int depth)
        {
            var isSeed = new bool[label.Length];
            foreach (var seed in seeds)
                if (seed >= 0) isSeed[seed] = true;
            var visited = new bool[label.Length];
            var members = new List<int>();
            for (var start = 0; start < label.Length; start++)
            {
                if (visited[start] || label[start] == 0) continue;
                var id = label[start];
                Flood(start, width, depth, visited, members, c => label[c] == id);
                if (members.Count >= MIN_COMPONENT_CELLS) continue;
                var seeded = false;
                foreach (var c in members) seeded |= isSeed[c];
                if (seeded) continue;
                foreach (var c in members) label[c] = 0;
            }
        }

        private static void FillHoles(byte[] label, bool[] water, int width, int depth)
        {
            var count = label.Length;
            var largeWater = new bool[count];
            var smallWater = new bool[count];
            var visited = new bool[count];
            var members = new List<int>();
            for (var start = 0; start < count; start++)
            {
                if (visited[start] || !water[start]) continue;
                Flood(start, width, depth, visited, members, c => water[c]);
                var target = members.Count > WATER_FILL_MAX_CELLS ? largeWater : smallWater;
                foreach (var c in members) target[c] = true;
            }

            bool Fillable(int c) => water[c] ? smallWater[c] : label[c] == 0;
            Array.Clear(visited, 0, count);
            for (var start = 0; start < count; start++)
            {
                if (visited[start] || !Fillable(start)) continue;
                Flood(start, width, depth, visited, members, Fillable);
                var open = false;
                var shared = 0;
                var mixed = false;
                foreach (var c in members)
                {
                    var cx = c % width; var cz = c / width;
                    if (cx == 0 || cz == 0 || cx == width - 1 || cz == depth - 1) open = true;
                    for (var dz = -1; dz <= 1 && !open; dz++)
                        for (var dx = -1; dx <= 1; dx++)
                        {
                            var x = cx + dx; var z = cz + dz;
                            if ((uint)x >= (uint)width || (uint)z >= (uint)depth) continue;
                            var n = z * width + x;
                            if (largeWater[n]) { open = true; break; }
                            if (Fillable(n) || label[n] == 0) continue;
                            if (shared == 0) shared = label[n];
                            else if (shared != label[n]) mixed = true;
                        }
                    if (open) break;
                }
                if (open || mixed || shared == 0) continue;
                foreach (var c in members) label[c] = (byte)shared;
            }
        }
    }
}
