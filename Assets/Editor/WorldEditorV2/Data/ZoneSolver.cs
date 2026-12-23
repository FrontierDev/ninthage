using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>Partitions the eroded terrain into zones from the zone markers on the GPU, iterating to convergence.</summary>
    internal sealed class ZoneSolver : IDisposable
    {
        internal const string SHADER_PATH = "Assets/Shaders/WorldEditorV2ZoneSolver.compute";
        private const int SMALL_RADIUS_NODES = 8;
        private const int LARGE_RADIUS_NODES = 32;
        private const float MIN_RELIEF = 4f;
        private const float CLIFF_LOW = 30f;
        private const float CLIFF_HIGH = 50f;
        private const float DATA_WEIGHT = 1f;
        private const int SNAP_NODES = 8;
        private const int WATER_FILL_MAX_NODES = 256;
        private const int RELAX_BATCH = 64;
        private const int MAX_RELAX_ITERATIONS = 20000;
        private const int REGULARISE_BATCH = 8;
        private const int MAX_REGULARISE_ROUNDS = 512;
        private const float UNREACHED = 1e30f;
        private const byte LAND = CoastlineConditionedFields.LAND;

        internal readonly struct Settings
        {
            internal readonly float BarrierWeight;     // 0..200, default 40
            internal readonly float RidgeSensitivity;  // 0.5..2, default 1
            internal readonly float Smoothness;        // 0..4, default 1
            internal readonly float BorderBand;        // metres, 250..4000, default 1000; how far refine may move a border
            internal readonly float Stiffness;         // 0..50, default 9; how strongly refine keeps imported borders
            internal readonly float MaxGapArea;        // km², 0..200, default 25; unassigned pockets up to this size are filled

            internal Settings(float barrierWeight, float ridgeSensitivity, float smoothness, float borderBand = 1000f,
                float stiffness = 9f, float maxGapArea = 25f)
            {
                BarrierWeight = Mathf.Clamp(barrierWeight, 0f, 200f);
                RidgeSensitivity = Mathf.Clamp(ridgeSensitivity, 0.5f, 2f);
                Smoothness = Mathf.Clamp(smoothness, 0f, 4f);
                BorderBand = Mathf.Clamp(borderBand, 250f, 4000f);
                Stiffness = Mathf.Clamp(stiffness, 0f, 50f);
                MaxGapArea = Mathf.Clamp(maxGapArea, 0f, 200f);
            }

            internal static Settings Default => new Settings(40f, 1f, 1f);
        }

        internal sealed class ZoneReport
        {
            internal byte ZoneID;
            internal bool Valid;     // false when no land node lies within SNAP_NODES of the marker, or another zone took the node
            internal bool Snapped;   // true when the seed moved to a different node
            internal bool NarrowOnly; // refine only: seeded from the thickest part of its piece, no interior
            internal int Nodes;
        }

        internal sealed class Result
        {
            internal byte[] Zones { get; }
            internal float[] Boundary { get; }
            internal IReadOnlyList<ZoneReport> Reports { get; }
            internal int RelaxIterations { get; }
            internal int RegulariseRounds { get; }
            internal bool Converged { get; }
            internal bool[] BandEdge { get; }   // refine only: nodes on the inner edge of the border search band, else null

            internal Result(byte[] zones, float[] boundary, IReadOnlyList<ZoneReport> reports,
                int relaxIterations, int regulariseRounds, bool converged, bool[] bandEdge)
            {
                BandEdge = bandEdge;
                Zones = zones; Boundary = boundary; Reports = reports;
                RelaxIterations = relaxIterations; RegulariseRounds = regulariseRounds; Converged = converged;
            }
        }

        private enum Stage { Sample, Terrain, Relax, Regularise, Finish, Done }

        private readonly ResampledHeightfields _eroded;
        private readonly ZoneDocument _document;
        private readonly Settings _settings;
        private readonly bool _refine;
        private bool[] _bandEdge, _neutral;
        private byte[] _prior;
        private readonly ComputeShader _shader;
        private readonly int _width, _depth, _count;
        private readonly List<ZoneDocument.Zone> _zones = new();
        private readonly ZoneReport[] _reports;
        private uint[] _seeds;
        private readonly int[] _nodeX;
        private readonly float[] _tileElevation = new float[(ResampledHeightfields.BLOCK_SIZE + 2) * (ResampledHeightfields.BLOCK_SIZE + 2)];
        private readonly byte[] _tileTypes = new byte[(ResampledHeightfields.BLOCK_SIZE + 2) * (ResampledHeightfields.BLOCK_SIZE + 2)];
        private readonly byte[] _scratch = new byte[ResampledHeightfields.BLOCK_SIZE * 4];
        private readonly uint[] _zero = { 0u };
        private readonly uint[] _changedRead = new uint[1];
        private Stage _stage;
        private int _band, _bandCount;
        private float[] _heightSum, _slope;
        private int[] _landCount, _totalCount;
        private uint[] _water;
        private ComputeBuffer _heightBuffer, _slopeBuffer, _waterBuffer, _tempBuffer, _smallBuffer, _largeBuffer;
        private ComputeBuffer _boundaryBuffer, _seedBuffer, _labelBuffer, _changedBuffer, _priorBuffer;
        private ComputeBuffer[] _states;
        private int _stateIn;
        private int _relaxIterations, _regulariseRounds;
        private bool _relaxConverged = true, _regulariseConverged = true;
        private Result _result;
        private bool _disposed;
        private int _kStatsX, _kStatsZ, _kBoundary, _kRelax, _kRegularise;

        internal static string AdmissionError(ZoneDocument document, bool refine = false)
        {
            if (!SystemInfo.supportsComputeShaders) return "Compute shaders are not supported on this device.";
            if (AssetDatabase.LoadAssetAtPath<ComputeShader>(SHADER_PATH) == null) return "Zone solver shader is missing.";
            if (refine)
            {
                var painted = false;
                foreach (var node in document.Nodes)
                    if (node.r != 0 && document.FindZone(node.r) != null) { painted = true; break; }
                if (!painted) return "No zones are painted yet. Paint zones or import Azgaar borders first.";
            }
            var needed = (long)document.Width * document.Depth * 64L;
            var available = (long)SystemInfo.graphicsMemorySize * 1024L * 1024L;
            return needed > available / 2
                ? $"Zone solver needs about {needed / (1024 * 1024)} MB of GPU memory; the device reports {SystemInfo.graphicsMemorySize} MB."
                : null;
        }

        internal ZoneSolver(ResampledHeightfields eroded, ZoneDocument document, Settings settings, bool refine = false)
        {
            _eroded = eroded; _document = document; _settings = settings; _refine = refine;
            _shader = AssetDatabase.LoadAssetAtPath<ComputeShader>(SHADER_PATH);
            _kStatsX = _shader.FindKernel("StatsX"); _kStatsZ = _shader.FindKernel("StatsZ");
            _kBoundary = _shader.FindKernel("Boundary"); _kRelax = _shader.FindKernel("Relax");
            _kRegularise = _shader.FindKernel("Regularise");
            _width = document.Width; _depth = document.Depth; _count = _width * _depth;
            foreach (var zone in document.Zones)
                if (zone.Placed) _zones.Add(zone);
            _reports = new ZoneReport[_zones.Count];
            for (var k = 0; k < _reports.Length; k++) _reports[k] = new ZoneReport { ZoneID = _zones[k].ID };
            _nodeX = new int[eroded.Width];
            for (var x = 0; x < _nodeX.Length; x++)
                _nodeX[x] = Mathf.Clamp((int)Math.Round((eroded.MinX + x * (double)eroded.Spacing - document.MinX) / document.SpacingX), 0, _width - 1);
            _heightSum = new float[_count]; _slope = new float[_count];
            _landCount = new int[_count]; _totalCount = new int[_count];
            _bandCount = (eroded.Depth + ResampledHeightfields.BLOCK_SIZE - 1) / ResampledHeightfields.BLOCK_SIZE;
        }

        internal string Phase => _stage switch
        {
            Stage.Sample => "Sample",
            Stage.Terrain => "Terrain",
            Stage.Relax => "Relax",
            Stage.Regularise => "Regularise",
            _ => "Finish"
        };

        internal float Progress => _stage switch
        {
            Stage.Sample => 0.4f * _band / _bandCount,
            Stage.Terrain => 0.4f,
            Stage.Relax => 0.45f + 0.3f * _relaxIterations / (_relaxIterations + 256f),
            Stage.Regularise => 0.75f + 0.2f * _regulariseRounds / (_regulariseRounds + 16f),
            Stage.Finish => 0.95f,
            _ => 1f
        };

        internal bool Step()
        {
            switch (_stage)
            {
                case Stage.Sample: SampleBand(); break;
                case Stage.Terrain: BuildTerrain(); break;
                case Stage.Relax: RelaxBatch(); break;
                case Stage.Regularise: RegulariseBatch(); break;
                case Stage.Finish: FinishResult(); break;
            }
            return _stage == Stage.Done;
        }

        internal Result Finish() => _result;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            ReleaseTerrainBuffers();
            Release(ref _boundaryBuffer); Release(ref _seedBuffer); Release(ref _labelBuffer); Release(ref _changedBuffer); Release(ref _priorBuffer);
            if (_states != null)
                for (var i = 0; i < _states.Length; i++) { _states[i]?.Release(); _states[i] = null; }
        }

        private static void Release(ref ComputeBuffer buffer)
        {
            buffer?.Release();
            buffer = null;
        }

        private void ReleaseTerrainBuffers()
        {
            Release(ref _heightBuffer); Release(ref _slopeBuffer); Release(ref _waterBuffer);
            Release(ref _tempBuffer); Release(ref _smallBuffer); Release(ref _largeBuffer);
        }

        // Phase 1: accumulate one 1024-row band of native samples into the document nodes.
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
                        _totalCount[node]++;
                        var li = (z - rz0) * rw + x - rx0;
                        if (_tileTypes[li] != LAND) continue;
                        var h = _tileElevation[li];
                        _landCount[node]++;
                        _heightSum[node] += h;
                        float hx0 = h, hx1 = h, hz0 = h, hz1 = h;
                        int ax0 = x, ax1 = x, az0 = z, az1 = z;
                        if (x > 0 && _tileTypes[li - 1] == LAND) { hx0 = _tileElevation[li - 1]; ax0 = x - 1; }
                        if (x + 1 < _eroded.Width && _tileTypes[li + 1] == LAND) { hx1 = _tileElevation[li + 1]; ax1 = x + 1; }
                        if (z > 0 && _tileTypes[li - rw] == LAND) { hz0 = _tileElevation[li - rw]; az0 = z - 1; }
                        if (z + 1 < _eroded.Depth && _tileTypes[li + rw] == LAND) { hz1 = _tileElevation[li + rw]; az1 = z + 1; }
                        var dx = ax1 == ax0 ? 0f : (hx1 - hx0) / ((ax1 - ax0) * spacing);
                        var dz = az1 == az0 ? 0f : (hz1 - hz0) / ((az1 - az0) * spacing);
                        var degrees = Mathf.Atan(Mathf.Sqrt(dx * dx + dz * dz)) * Mathf.Rad2Deg;
                        if (degrees > _slope[node]) _slope[node] = degrees;
                    }
                }
            }
            if (++_band == _bandCount) _stage = Stage.Terrain;
        }

        // Phases 2 and 3: seeds on the CPU, then the terrain boundary strength on the GPU.
        private void BuildTerrain()
        {
            var height = new float[_count];
            _water = new uint[_count];
            for (var i = 0; i < _count; i++)
            {
                height[i] = _landCount[i] > 0 ? _heightSum[i] / _landCount[i] : 0f;
                _water[i] = _landCount[i] * 2 < _totalCount[i] ? 1u : 0u;
            }
            var seeds = new uint[_count];
            bool[] hasInterior = null, narrowOnly = null;
            if (_refine)
            {
                hasInterior = new bool[256]; narrowOnly = new bool[256];
                SeedInteriors(seeds, hasInterior, narrowOnly);
            }
            for (var k = 0; k < _zones.Count; k++)
            {
                var zone = _zones[k];
                if (hasInterior != null)
                {
                    _reports[k].Valid = hasInterior[zone.ID];
                    _reports[k].NarrowOnly = narrowOnly[zone.ID];
                    continue;
                }
                var ox = Mathf.Clamp((int)Math.Round((zone.MarkerX - _document.MinX) / _document.SpacingX), 0, _width - 1);
                var oz = Mathf.Clamp((int)Math.Round((zone.MarkerZ - _document.MinZ) / _document.SpacingZ), 0, _depth - 1);
                var original = oz * _width + ox;
                var seed = original;
                if (_water[original] != 0)
                {
                    seed = -1;
                    var best = int.MaxValue;
                    for (var z = Math.Max(0, oz - SNAP_NODES); z <= Math.Min(_depth - 1, oz + SNAP_NODES); z++)
                        for (var x = Math.Max(0, ox - SNAP_NODES); x <= Math.Min(_width - 1, ox + SNAP_NODES); x++)
                        {
                            var index = z * _width + x;
                            if (_water[index] != 0) continue;
                            var d = (x - ox) * (x - ox) + (z - oz) * (z - oz);
                            if (d < best) { best = d; seed = index; }
                        }
                }
                if (seed < 0 || seeds[seed] != 0) continue;
                seeds[seed] = zone.ID;
                _reports[k].Valid = true;
                _reports[k].Snapped = seed != original;
            }

            // Hand-painted nodes are fixed sources for their zone and win over a marker seed on the same node.
            var locks = _document.Locks; var painted = _document.Nodes;
            for (var i = 0; i < _count; i++)
                if (locks[i] != 0 && painted[i].r != 0) seeds[i] = painted[i].r;
            _seeds = seeds;
            var priorData = new uint[_count];
            if (_prior != null) for (var i = 0; i < _count; i++) priorData[i] = _prior[i];
            _priorBuffer = Buffer(_count, sizeof(uint)); _priorBuffer.SetData(priorData);

            _heightBuffer = Buffer(_count, sizeof(float)); _heightBuffer.SetData(height);
            _slopeBuffer = Buffer(_count, sizeof(float)); _slopeBuffer.SetData(_slope);
            _waterBuffer = Buffer(_count, sizeof(uint)); _waterBuffer.SetData(_water);
            _tempBuffer = Buffer(_count, 4 * sizeof(float));
            _smallBuffer = Buffer(_count, 4 * sizeof(float));
            _largeBuffer = Buffer(_count, 4 * sizeof(float));
            _boundaryBuffer = Buffer(_count, sizeof(float));
            _seedBuffer = Buffer(_count, sizeof(uint)); _seedBuffer.SetData(seeds);
            _heightSum = null; _slope = null; _landCount = null; _totalCount = null;

            _shader.SetInt("_Width", _width); _shader.SetInt("_Depth", _depth);
            _shader.SetFloat("_Spacing", (float)Math.Min(_document.SpacingX, _document.SpacingZ));
            _shader.SetFloat("_MinRelief", MIN_RELIEF);
            _shader.SetFloat("_RidgeLow", 0.75f / _settings.RidgeSensitivity);
            _shader.SetFloat("_RidgeHigh", 1.75f / _settings.RidgeSensitivity);
            _shader.SetFloat("_CliffLow", CLIFF_LOW); _shader.SetFloat("_CliffHigh", CLIFF_HIGH);
            _shader.SetFloat("_BarrierWeight", _settings.BarrierWeight);
            _shader.SetFloat("_DataWeight", DATA_WEIGHT);
            _shader.SetFloat("_Smoothness", _settings.Smoothness);

            BoxSums(SMALL_RADIUS_NODES, _smallBuffer);
            BoxSums(LARGE_RADIUS_NODES, _largeBuffer);
            _shader.SetBuffer(_kBoundary, "_Height", _heightBuffer);
            _shader.SetBuffer(_kBoundary, "_NativeSlope", _slopeBuffer);
            _shader.SetBuffer(_kBoundary, "_Water", _waterBuffer);
            _shader.SetBuffer(_kBoundary, "_StatsSmall", _smallBuffer);
            _shader.SetBuffer(_kBoundary, "_StatsLarge", _largeBuffer);
            _shader.SetBuffer(_kBoundary, "_Boundary", _boundaryBuffer);
            Dispatch(_kBoundary);
            ReleaseTerrainBuffers();

            // Hand-erased nodes are blocked: never assigned and never crossed. A marker seed stays a source.
            for (var i = 0; i < _count; i++)
                if (locks[i] != 0 && painted[i].r == 0 && seeds[i] == 0) _water[i] = 1u;
            if (_neutral != null)
                for (var i = 0; i < _count; i++)
                    if (_neutral[i] && seeds[i] == 0) _water[i] = 1u;
            _waterBuffer = Buffer(_count, sizeof(uint)); _waterBuffer.SetData(_water);

            var initial = new Vector4[_count];
            for (var i = 0; i < _count; i++)
                initial[i] = seeds[i] != 0
                    ? new Vector4(0f, BitConverter.Int32BitsToSingle((int)seeds[i]), UNREACHED, 0f)
                    : new Vector4(UNREACHED, 0f, UNREACHED, 0f);
            _states = new[] { Buffer(_count, 4 * sizeof(float)), Buffer(_count, 4 * sizeof(float)) };
            _states[0].SetData(initial);
            _changedBuffer = Buffer(1, sizeof(uint));
            _stage = Stage.Relax;
        }

        // Refine mode: every piece of every zone keeps a fixed seed, unassigned land beyond the band is blocked
        // (except small gaps), and only the band around each border is solved.
        private void SeedInteriors(uint[] seeds, bool[] hasInterior, bool[] narrowOnly)
        {
            var known = new bool[256];
            foreach (var zone in _document.Zones) known[zone.ID] = true;
            var nodes = _document.Nodes; var locks = _document.Locks;
            var prior = new byte[_count];
            for (var i = 0; i < _count; i++) prior[i] = known[nodes[i].r] ? nodes[i].r : (byte)0;
            _prior = prior;
            var distance = BorderDistance(prior);
            var band = _settings.BorderBand;
            var usable = new bool[_count];
            for (var i = 0; i < _count; i++) usable[i] = _water[i] == 0 && !(locks[i] != 0 && nodes[i].r == 0);
            _bandEdge = new bool[_count];
            _neutral = new bool[_count];
            var interior = new bool[256];
            for (var z = 0; z < _depth; z++)
                for (var x = 0; x < _width; x++)
                {
                    var i = z * _width + x;
                    if (distance[i] < band)
                    {
                        _bandEdge[i] = x > 0 && distance[i - 1] >= band || x < _width - 1 && distance[i + 1] >= band
                            || z > 0 && distance[i - _width] >= band || z < _depth - 1 && distance[i + _width] >= band;
                    }
                    else if (usable[i] && prior[i] != 0)
                    {
                        seeds[i] = prior[i]; hasInterior[prior[i]] = true; interior[prior[i]] = true;
                    }
                }

            var visited = new bool[_count];
            var members = new List<int>();
            for (var start = 0; start < _count; start++)
            {
                if (visited[start] || !usable[start]) continue;
                var p = prior[start];
                Flood(start, visited, members, c => usable[c] && prior[c] == p);
                if (p != 0)
                {
                    var seeded = false; var deepest = 0f;
                    foreach (var m in members)
                    {
                        if (seeds[m] != 0) seeded = true;
                        if (distance[m] > deepest) deepest = distance[m];
                    }
                    if (!seeded)
                    {
                        // A piece with no interior keeps its thickest part.
                        foreach (var m in members) if (distance[m] >= deepest * 0.5f) seeds[m] = p;
                        hasInterior[p] = true;
                        narrowOnly[p] = true;
                    }
                }
                else
                {
                    var area = members.Count * _document.SpacingX * _document.SpacingZ / 1e6;
                    if (area <= _settings.MaxGapArea) continue;
                    foreach (var m in members) if (distance[m] >= band) _neutral[m] = true;
                }
            }
            for (var id = 0; id < 256; id++) if (interior[id]) narrowOnly[id] = false;
        }

        // Two-pass chamfer distance in metres from every node to the nearest node with a differently labelled 4-neighbour.
        private float[] BorderDistance(byte[] prior)
        {
            var orthogonal = (float)Math.Min(_document.SpacingX, _document.SpacingZ);
            var diagonal = orthogonal * 1.41421356f;
            var distance = new float[_count];
            Array.Fill(distance, float.PositiveInfinity);
            for (var z = 0; z < _depth; z++)
                for (var x = 0; x < _width; x++)
                {
                    var i = z * _width + x; var p = prior[i];
                    if (x > 0 && prior[i - 1] != p || x < _width - 1 && prior[i + 1] != p
                        || z > 0 && prior[i - _width] != p || z < _depth - 1 && prior[i + _width] != p)
                        distance[i] = 0f;
                }
            for (var z = 0; z < _depth; z++)
                for (var x = 0; x < _width; x++)
                {
                    var i = z * _width + x; var best = distance[i];
                    if (x > 0) best = Math.Min(best, distance[i - 1] + orthogonal);
                    if (z > 0)
                    {
                        best = Math.Min(best, distance[i - _width] + orthogonal);
                        if (x > 0) best = Math.Min(best, distance[i - _width - 1] + diagonal);
                        if (x < _width - 1) best = Math.Min(best, distance[i - _width + 1] + diagonal);
                    }
                    distance[i] = best;
                }
            for (var z = _depth - 1; z >= 0; z--)
                for (var x = _width - 1; x >= 0; x--)
                {
                    var i = z * _width + x; var best = distance[i];
                    if (x < _width - 1) best = Math.Min(best, distance[i + 1] + orthogonal);
                    if (z < _depth - 1)
                    {
                        best = Math.Min(best, distance[i + _width] + orthogonal);
                        if (x < _width - 1) best = Math.Min(best, distance[i + _width + 1] + diagonal);
                        if (x > 0) best = Math.Min(best, distance[i + _width - 1] + diagonal);
                    }
                    distance[i] = best;
                }
            return distance;
        }

        private void BoxSums(int radius, ComputeBuffer output)
        {
            _shader.SetInt("_Radius", radius);
            _shader.SetBuffer(_kStatsX, "_Height", _heightBuffer);
            _shader.SetBuffer(_kStatsX, "_Water", _waterBuffer);
            _shader.SetBuffer(_kStatsX, "_StatsOut", _tempBuffer);
            Dispatch(_kStatsX);
            _shader.SetBuffer(_kStatsZ, "_StatsIn", _tempBuffer);
            _shader.SetBuffer(_kStatsZ, "_StatsOut", output);
            Dispatch(_kStatsZ);
        }

        private static ComputeBuffer Buffer(int count, int stride)
            => new ComputeBuffer(count, stride, ComputeBufferType.Structured);

        private void Dispatch(int kernel)
            => _shader.Dispatch(kernel, (_width + 7) / 8, (_depth + 7) / 8, 1);

        // Phase 4: Jacobi relaxation of the nearest and second-nearest zone, until a whole iteration changes nothing.
        private void RelaxBatch()
        {
            _shader.SetBuffer(_kRelax, "_Water", _waterBuffer);
            _shader.SetBuffer(_kRelax, "_BoundaryIn", _boundaryBuffer);
            _shader.SetBuffer(_kRelax, "_Seed", _seedBuffer);
            _shader.SetBuffer(_kRelax, "_Changed", _changedBuffer);
            _shader.SetBuffer(_kRelax, "_Prior", _priorBuffer);
            _shader.SetFloat("_Drift", _settings.Stiffness);
            _shader.SetInt("_Refine", _refine ? 1 : 0);
            for (var k = 0; k < RELAX_BATCH && _relaxIterations < MAX_RELAX_ITERATIONS; k++)
            {
                _changedBuffer.SetData(_zero);
                _shader.SetBuffer(_kRelax, "_StateIn", _states[_stateIn]);
                _shader.SetBuffer(_kRelax, "_StateOut", _states[1 - _stateIn]);
                Dispatch(_kRelax);
                _stateIn = 1 - _stateIn;
                _relaxIterations++;
            }
            _changedBuffer.GetData(_changedRead);
            if (_changedRead[0] != 0)
            {
                if (_relaxIterations < MAX_RELAX_ITERATIONS) return;
                _relaxConverged = false;
            }

            var state = new Vector4[_count];
            _states[_stateIn].GetData(state);
            var labels = new uint[_count];
            for (var i = 0; i < _count; i++) labels[i] = (uint)BitConverter.SingleToInt32Bits(state[i].y);
            _labelBuffer = Buffer(_count, sizeof(uint)); _labelBuffer.SetData(labels);
            _states[1 - _stateIn].Release(); _states[1 - _stateIn] = null;
            _stage = Stage.Regularise;
        }

        // Phase 5: four-colour label regularisation, until a whole round changes nothing.
        private void RegulariseBatch()
        {
            _shader.SetBuffer(_kRegularise, "_StateIn", _states[_stateIn]);
            _shader.SetBuffer(_kRegularise, "_BoundaryIn", _boundaryBuffer);
            _shader.SetBuffer(_kRegularise, "_Seed", _seedBuffer);
            _shader.SetBuffer(_kRegularise, "_Water", _waterBuffer);
            _shader.SetBuffer(_kRegularise, "_Label", _labelBuffer);
            _shader.SetBuffer(_kRegularise, "_Changed", _changedBuffer);
            for (var r = 0; r < REGULARISE_BATCH && _regulariseRounds < MAX_REGULARISE_ROUNDS; r++)
            {
                _changedBuffer.SetData(_zero);
                for (var parity = 0; parity < 4; parity++)
                {
                    _shader.SetInt("_Parity", parity);
                    Dispatch(_kRegularise);
                }
                _regulariseRounds++;
            }
            _changedBuffer.GetData(_changedRead);
            if (_changedRead[0] != 0)
            {
                if (_regulariseRounds < MAX_REGULARISE_ROUNDS) return;
                _regulariseConverged = false;
            }
            _stage = Stage.Finish;
        }

        // Phase 6: read back, make every zone one connected region and fill small ponds.
        private void FinishResult()
        {
            var raw = new uint[_count];
            var boundary = new float[_count];
            _labelBuffer.GetData(raw);
            _boundaryBuffer.GetData(boundary);
            var label = new byte[_count];
            for (var i = 0; i < _count; i++) label[i] = (byte)raw[i];
            Dispose();

            Reconnect(label);
            FillSmallWater(label);
            for (var i = 0; i < _count; i++)
                if (_document.Locks[i] != 0) label[i] = _document.Nodes[i].r;
            var counts = new int[256];
            foreach (var value in label) counts[value]++;
            for (var k = 0; k < _reports.Length; k++) _reports[k].Nodes = counts[_reports[k].ZoneID];
            _result = new Result(label, boundary, _reports, _relaxIterations, _regulariseRounds,
                _relaxConverged && _regulariseConverged, _bandEdge);
            _stage = Stage.Done;
        }

        private static readonly int[] OFFSET_X = { -1, 0, 1, -1, 1, -1, 0, 1 };
        private static readonly int[] OFFSET_Z = { -1, -1, -1, 0, 0, 1, 1, 1 };

        // Visits the 8-connected component of start whose nodes satisfy inside; marks visited.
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

        // Pieces of a zone that are not connected to its seed take the label they share the most edges with.
        private void Reconnect(byte[] label)
        {
            var visited = new bool[_count];
            var members = new List<int>();
            var neighbours = new int[256];
            while (true)
            {
                Array.Clear(visited, 0, _count);
                for (var seed = 0; seed < _count; seed++)
                {
                    if (_seeds[seed] == 0 || label[seed] == 0 || visited[seed]) continue;
                    var id = label[seed];
                    Flood(seed, visited, members, c => label[c] == id);
                }
                var any = false;
                for (var start = 0; start < _count; start++)
                {
                    if (visited[start] || label[start] == 0) continue;
                    var own = label[start];
                    Flood(start, visited, members, c => label[c] == own);
                    Array.Clear(neighbours, 0, 256);
                    foreach (var c in members)
                    {
                        var cx = c % _width; var cz = c / _width;
                        for (var d = 0; d < 8; d++)
                        {
                            var x = cx + OFFSET_X[d]; var z = cz + OFFSET_Z[d];
                            if ((uint)x >= (uint)_width || (uint)z >= (uint)_depth) continue;
                            var other = label[z * _width + x];
                            if (other != 0 && other != own) neighbours[other]++;
                        }
                    }
                    var chosen = 0;
                    for (var id = 1; id < 256; id++)
                        if (neighbours[id] > neighbours[chosen]) chosen = id;
                    foreach (var c in members) label[c] = (byte)chosen;
                    any = true;
                }
                if (!any) break;
            }
        }

        // A small water body whose land neighbours all carry one label takes that label.
        private void FillSmallWater(byte[] label)
        {
            var visited = new bool[_count];
            var members = new List<int>();
            for (var start = 0; start < _count; start++)
            {
                if (visited[start] || _water[start] == 0) continue;
                Flood(start, visited, members, c => _water[c] != 0);
                if (members.Count > WATER_FILL_MAX_NODES) continue;
                byte shared = 0;
                var uniform = true;
                foreach (var c in members)
                {
                    var cx = c % _width; var cz = c / _width;
                    for (var d = 0; d < 8 && uniform; d++)
                    {
                        var x = cx + OFFSET_X[d]; var z = cz + OFFSET_Z[d];
                        if ((uint)x >= (uint)_width || (uint)z >= (uint)_depth) continue;
                        var n = z * _width + x;
                        if (_water[n] != 0) continue;
                        if (shared == 0) shared = label[n];
                        if (label[n] != shared) uniform = false;
                    }
                    if (!uniform) break;
                }
                if (!uniform || shared == 0) continue;
                foreach (var c in members) label[c] = shared;
            }
        }
    }
}
