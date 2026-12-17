using System;
using System.Diagnostics;
using System.Security.Cryptography;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    internal sealed class NativeEdenErosion : IDisposable
    {
        internal readonly struct Settings
        {
            internal readonly int Seed, ParticlePercent;
            internal readonly float MaximumLowering, MaximumRaising;
            internal readonly float HydraulicStrength, WindStrength, TerraceStrength, SmoothStrength, SharpenStrength;
            internal Settings(int seed, int particlePercent, float maximumLowering, float maximumRaising,
                float hydraulicStrength, float windStrength, float terraceStrength, float smoothStrength, float sharpenStrength)
            {
                if (particlePercent < 1 || particlePercent > 100 || !float.IsFinite(maximumLowering)
                    || maximumLowering < 0f || maximumLowering > 64f || !float.IsFinite(maximumRaising)
                    || maximumRaising < 0f || maximumRaising > 64f
                    || !Unit(hydraulicStrength) || !Unit(windStrength) || !Unit(terraceStrength)
                    || !Unit(smoothStrength) || !Unit(sharpenStrength)) throw new ArgumentOutOfRangeException(nameof(particlePercent));
                Seed = seed; ParticlePercent = particlePercent;
                MaximumLowering = maximumLowering; MaximumRaising = maximumRaising;
                HydraulicStrength = hydraulicStrength; WindStrength = windStrength;
                TerraceStrength = terraceStrength; SmoothStrength = smoothStrength; SharpenStrength = sharpenStrength;
            }
            private static bool Unit(float value) => float.IsFinite(value) && value >= 0f && value <= 1f;
            internal static Settings Default => new(1, 10, 48f, 16f, 1f, 1f, 1f, 1f, 1f);
        }

        internal const int MAX_RESOLUTION = 1025, BATCH = 256;
        private const int DISPATCH_GROUP = 4;
        internal const float MAX_CLIFF_RESHAPE_METRES = 192f;
        private const float CLIFF_EDGE_METRES = 32f;
        private const float CLIFF_RADIUS_METRES = 160f;
        private const float CLIFF_FULL_METRES = 128f;
        private const float CLIFF_EDGE_FADE_METRES = 32f;
        private const float CLIFF_CONTACT_CAPTURE_METRES = 18f;
        private const float SUMMIT_PROBE_METRES = 128f;
        private const float SUMMIT_NEAR_PROBE_METRES = 32f;
        private const float SUMMIT_NEAR_DROP_METRES = 16f;
        private const float SUMMIT_SUPPORT_HEIGHT_METRES = 48f;
        private const float SUMMIT_BROAD_SLOPE_DEGREES = 24f;
        private const float SUMMIT_DONOR_SLOPE_DEGREES = 18f;
        private const int SUMMIT_SUPPORT_CELLS = 3;
        private const float SUMMIT_MIN_RELIEF_METRES = 96f;
        private const float SUMMIT_DONOR_RADIUS_METRES = 160f;
        private const float SUMMIT_RECEIVER_START_METRES = 160f;
        private const float SUMMIT_RECEIVER_END_METRES = 768f;
        private const float SUMMIT_WINDOW_MARGIN_METRES = 768f;
        private const float SUMMIT_WINDOW_FADE_METRES = 160f;
        private const float SUMMIT_MAX_CUT_METRES = 80f;
        internal int X { get; private set; }
        internal int Z { get; private set; }
        internal readonly int Side;
        internal readonly Settings Applied;
        internal readonly WorldTerrainRefinement Input;
        internal float HeightScale => _heightScale;
        internal int CreatedBuffers { get; private set; }
        internal long GpuBytes { get; private set; }
        internal bool SynchronizationFailed { get; private set; }
        internal string ProgressText => _phase == Phase.Idle || _phase == Phase.Ready ? _phase.ToString()
            : $"Pass {_passIndex + 1}/{_passes.Length}: {_passes[Math.Min(_passIndex, _passes.Length - 1)].Operation}, {_res} samples, {_done}/{_work}; {_watch.Elapsed.TotalSeconds:F1}s";
        internal string DiagnosticReport { get; private set; }
        private enum Phase { Idle, Ready, PreparePass, Dispatch, ProjectPass, Complete }
        private Phase _phase = Phase.Idle;
        private readonly ErosionMemoryGuard _guard;
        private readonly ComputeShader _shader;
        private readonly int _clear, _particles, _apply, _terrace, _smooth, _sharpen;
        private readonly int _terraceSoften;
        private EdenErosionSequence.Pass[] _passes;
        private readonly EdenErosionSequence.Pass[] _sequence, _diagnosticPasses;
        private readonly GeologyField _geology;
        private readonly AzgaarEnvironmentalFields _climate;
        private readonly bool _surfaceAware;
        private float[] _regolithThickness, _soilHydraulic, _soilWind, _soilSmooth;
        private Vector4[] _surfaceResponse;
        private ComputeBuffer _surfaceResponseBuffer;
        private float[] _hydraulicResponse, _windResponse, _terraceResponse, _smoothResponse, _sharpenResponse, _terraceTargets;
        private float[] _terraceInfluence;
        private Vector2[] _response;
        private ComputeBuffer _responseBuffer;
        private EdenMaterialResponse.SurfaceSample[] _cachedResponses, _nextResponses;
        private byte[] _cachedValid, _nextValid;
        private int _cachedX, _cachedZ;
        private bool _hasResponseCache;
        private int _activeResponses;
        private const int HYDRAULIC_ACTIVE = 1, WIND_ACTIVE = 2, TERRACE_ACTIVE = 4,
            SMOOTH_ACTIVE = 8, SHARPEN_ACTIVE = 16;
        private const int TERRACE_SOFTEN_ACTIVE = 32;
        private bool _diagnostic;
        private readonly Stopwatch _watch = new();
        private readonly float _heightOrigin, _heightScale;
        private float[] _baseline, _native, _previousPass, _lower, _upper, _mobility, _initial, _values, _sync;
        private float[] _cliffHorizontal, _cliffHeights, _cliffDistance;
        private float[] _summitDistance, _summitRimHeight, _summitWeight, _summitDelta;
        private float[] _summitHeights, _summitCellMean, _summitCellSlope;
        private byte[] _summitSeed, _summitPlateau;
        internal double SummitCutVolume { get; private set; }
        internal double SummitFillVolume { get; private set; }
        private float[] _cachedHeights, _nextHeights;
        private byte[] _types, _hashScratch, _readScratch;
        private Vector4[] _rules;
        private Vector2Int[] _starts;
        private int[] _intSync;
        private ComputeBuffer _heightA, _heightB, _ruleBuffer, _accum, _current, _next, _outstanding;
        private ComputeBuffer[] _startsBuffers;
        private int _passIndex, _res, _work, _done;
        private uint _rng;
        private bool _disposed;
        private byte[] _firstHash;
        private ErosionMemoryGuard.Sample _midpoint;
        private double _absoluteChange, _maxLowering, _maxRaising;
        private int _fixedCount, _lowerSaturated, _upperSaturated;
        internal string ResultReport => $"Elapsed {_watch.Elapsed.TotalSeconds:F1}s; mean absolute displacement {_absoluteChange / (Side * (double)Side):F3} m; maximum lower / raise {_maxLowering:F3} / {_maxRaising:F3} m; fixed {_fixedCount:N0}; lower / upper bound reached {_lowerSaturated:N0} / {_upperSaturated:N0}."
            + $" Summit material cut / fill {SummitCutVolume:F1} / {SummitFillVolume:F1} m³.";

        internal static void Region(WorldTerrainRefinement input, int cell, int extent, out int x, out int z, out int side)
        {
            if (extent != 512 && extent != 1024 && extent != 2048 && extent != 4096) throw new ArgumentOutOfRangeException(nameof(extent));
            var grid = input.Grid; var m = input.Input.Input.Input.Morphology;
            if (cell < 0 || cell >= (long)m.Width * m.Depth) throw new ArgumentOutOfRangeException(nameof(cell));
            var k = m.CellSize / grid.Spacing;
            var cells = Math.Min(extent / m.CellSize, Math.Min(m.Width, m.Depth));
            x = Math.Clamp(cell % m.Width - cells / 2, 0, m.Width - cells) * k;
            z = Math.Clamp(cell / m.Width - cells / 2, 0, m.Depth - cells) * k;
            side = checked(cells * k + 1);
            if (side < 2 || side > 513 || x + side > grid.Width || z + side > grid.Depth)
                throw new InvalidOperationException("Selected EDEN extent exceeds the native preview domain or 513 samples.");
        }

        internal static void EstimateWorkspace(int side, out long total, out long gpu,
            bool surfaceAware = false)
        {
            if (side < 2 || side > 513) throw new ArgumentOutOfRangeException(nameof(side));
            long capacity = (long)MAX_RESOLUTION * MAX_RESOLUTION;
            long samples = (long)side * side;
            gpu = checked(36L * capacity + 8L * BATCH * DISPATCH_GROUP
                + (surfaceAware ? 16L * capacity : 0L));
            total = checked(gpu + 32L * capacity + 8L * BATCH + 100L * samples
                + 192L * samples + 9L * samples
                + 4096L + 2 * ErosionMemoryGuard.MIB + 4096L + 4L * samples + 64L
                + 32L * samples + 20L * samples + 16L * samples
                + (surfaceAware ? 16L * capacity + 16L * samples : 0L) + 16L * samples);
        }

        internal NativeEdenErosion(WorldTerrainRefinement input, Settings settings, int side, ErosionMemoryGuard guard,
            GeologyDocument geology, AzgaarEnvironmentalFields climate, bool surfaceAware = false)
        {
            Input = input ?? throw new ArgumentNullException(nameof(input));
            Applied = new Settings(settings.Seed, settings.ParticlePercent, settings.MaximumLowering, settings.MaximumRaising,
                settings.HydraulicStrength, settings.WindStrength, settings.TerraceStrength, settings.SmoothStrength, settings.SharpenStrength);
            _guard = guard ?? throw new ArgumentNullException(nameof(guard));
            var grid = input.Grid;
            if (geology == null || !geology.HasRegions || climate == null || !climate.HasPrevailingWind || geology.SourceKey != climate.SourceKey
                || geology.MinX != grid.Definition.MinX || geology.MinZ != grid.Definition.MinZ
                || geology.Width != grid.Definition.Width || geology.Depth != grid.Definition.Depth)
                throw new ArgumentException("Saved geology, climate, prevailing winds or EDEN footprint differs.");
            _geology = new GeologyField(geology, calibrateErosion: true);
            _climate = climate;
            _surfaceAware = surfaceAware;
            var k = input.Input.Input.Input.Morphology.CellSize / grid.Spacing;
            if (side < 2 || side > 513 || side > grid.Width || side > grid.Depth || (side - 1) % k != 0)
                throw new ArgumentOutOfRangeException(nameof(side));
            Side = side;
            var origin = (double)grid.MinElevation;
            var scale = Math.Max(1d, Math.Max((double)grid.MaxElevation - origin,
                MAX_CLIFF_RESHAPE_METRES + Math.Max(settings.MaximumLowering, settings.MaximumRaising)));
            _heightOrigin = (float)origin; _heightScale = (float)scale;
            if (!float.IsFinite(_heightOrigin) || !float.IsFinite(_heightScale) || _heightScale <= 0f) throw new InvalidOperationException("Invalid EDEN normalization.");
            if (!SystemInfo.supportsComputeShaders) throw new InvalidOperationException("EDEN requires compute shader support.");
            _shader = AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/Shaders/WorldEditorV2EdenErosion.compute");
            if (_shader == null) throw new InvalidOperationException("EDEN shader is unavailable.");
            int Kernel(string name)
            {
                if (!_shader.HasKernel(name)) throw new InvalidOperationException("Missing EDEN kernel: " + name);
                var kernel = _shader.FindKernel(name);
                if (!_shader.IsSupported(kernel)) throw new InvalidOperationException("Unsupported EDEN kernel: " + name);
                return kernel;
            }
            _clear = Kernel("Clear");
            _particles = Kernel(_surfaceAware ? "SurfaceParticles" : "Particles");
            _apply = Kernel("Apply");
            _terrace = Kernel(_surfaceAware ? "SurfaceTerrace" : "Terrace");
            _smooth = Kernel(_surfaceAware ? "SurfaceSmooth" : "Smooth");
            _sharpen = Kernel(_surfaceAware ? "SurfaceSharpen" : "Sharpen");
            _terraceSoften = Kernel("TerraceSoften");
            foreach (var message in ShaderUtil.GetComputeShaderMessages(_shader))
                if (message.severity == UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error)
                    throw new InvalidOperationException("EDEN shader compilation failed: " + message.message);
            _sequence = EdenErosionSequence.Create();
            _diagnosticPasses = new[] {
                new EdenErosionSequence.Pass(EdenErosionSequence.Kernel.Hydraulic, resolution: 1025, count: 8192),
                new EdenErosionSequence.Pass(EdenErosionSequence.Kernel.Hydraulic, resolution: 1025, count: 8192),
                new EdenErosionSequence.Pass(EdenErosionSequence.Kernel.Terrace),
                new EdenErosionSequence.Pass(EdenErosionSequence.Kernel.Smooth, width: 1),
                new EdenErosionSequence.Pass(EdenErosionSequence.Kernel.Sharpen, a: .85f, b: .7f),
                new EdenErosionSequence.Pass(EdenErosionSequence.Kernel.Wind, resolution: 1025, count: 256),
                new EdenErosionSequence.Pass(EdenErosionSequence.Kernel.TerraceSoften)
            };
            try
            {
                var n = checked(Side * Side); var capacity = MAX_RESOLUTION * MAX_RESOLUTION;
                _baseline = new float[n]; _native = new float[n]; _previousPass = new float[n];
                _lower = new float[n]; _upper = new float[n]; _mobility = new float[n];
                _hydraulicResponse = new float[n]; _windResponse = new float[n]; _terraceResponse = new float[n];
                _smoothResponse = new float[n]; _sharpenResponse = new float[n]; _terraceTargets = new float[n];
                _terraceInfluence = new float[n];
                _cachedResponses = new EdenMaterialResponse.SurfaceSample[n];
                _nextResponses = new EdenMaterialResponse.SurfaceSample[n];
                _cliffHorizontal = new float[n];
                _cliffHeights = new float[n];
                _cliffDistance = new float[n];
                _summitDistance = new float[n];
                _summitRimHeight = new float[n];
                _summitWeight = new float[n];
                _summitDelta = new float[n];
                var coarseSide = (Side - 1) / k + 1;
                var coarseCount = checked(coarseSide * coarseSide);
                _summitHeights = new float[n];
                _summitCellMean = new float[coarseCount];
                _summitCellSlope = new float[coarseCount];
                _summitSeed = new byte[coarseCount];
                _summitPlateau = new byte[coarseCount];
                _cachedHeights = new float[n];
                _nextHeights = new float[n];
                if (_surfaceAware)
                {
                    _regolithThickness = new float[n];
                    _soilHydraulic = new float[n];
                    _soilWind = new float[n];
                    _soilSmooth = new float[n];
                    _surfaceResponse = new Vector4[capacity];
                }
                _cachedValid = new byte[n]; _nextValid = new byte[n];
                _response = new Vector2[capacity];
                _types = new byte[n]; _initial = new float[capacity]; _values = new float[capacity];
                _rules = new Vector4[capacity]; _starts = new Vector2Int[BATCH]; _sync = new float[1]; _intSync = new int[1];
                _hashScratch = new byte[MAX_RESOLUTION * sizeof(float)];
                _readScratch = new byte[ResampledHeightfields.BLOCK_SIZE * sizeof(float)];
                _guard.Check("EDEN CPU workspace");
                ComputeBuffer Allocate(int count, int stride)
                {
                    var buffer = new ComputeBuffer(count, stride, ComputeBufferType.Structured);
                    CreatedBuffers++; GpuBytes += (long)count * stride; return buffer;
                }
                _heightA = Allocate(capacity, 4); _heightB = Allocate(capacity, 4); _ruleBuffer = Allocate(capacity, 16);
                _accum = Allocate(capacity, 4);
                _startsBuffers = new ComputeBuffer[DISPATCH_GROUP];
                for (var i = 0; i < DISPATCH_GROUP; i++) _startsBuffers[i] = Allocate(BATCH, 8);
                _responseBuffer = Allocate(capacity, 8);
                if (_surfaceAware) _surfaceResponseBuffer = Allocate(capacity, 16);
                _guard.Check("EDEN GPU workspace");
            }
            catch { Dispose(); if (SynchronizationFailed) SessionState.SetBool(ErosionMemoryGuard.SAFETY_FAULT, true); throw; }
        }

        internal void BeginRegion(int x, int z)
        {
            if (_disposed || (_phase != Phase.Idle && _phase != Phase.Ready))
                throw new InvalidOperationException("EDEN workspace is busy.");
            var grid = Input.Grid;
            var k = Input.Input.Input.Input.Morphology.CellSize / grid.Spacing;
            if (x < 0 || z < 0 || (long)x + Side > grid.Width || (long)z + Side > grid.Depth || x % k != 0 || z % k != 0)
                throw new ArgumentOutOfRangeException(nameof(x));
            X = x; Z = z;
            _guard.Check("EDEN region");
            grid.ReadRegionInto(X, Z, Side, Side, _baseline, _types, _readScratch);
            Array.Copy(_baseline, _native, _baseline.Length);
            BuildErosionBounds();
            BuildMountainSummits();
            BuildCliffTerraces();
            BuildMaterialResponses();
            _phase = Phase.Ready;
            _guard.Check("EDEN region prepared");
        }

        internal bool HasMovableSamples
        {
            get
            {
                for (var p = 0; p < _mobility.Length; p++)
                    if (_lower[p] < _baseline[p] || _upper[p] > _baseline[p]) return true;
                return false;
            }
        }
        internal void CopyBaseline(float[] baseline)
        {
            if (_phase == Phase.Idle || _disposed) throw new InvalidOperationException();
            Array.Copy(_baseline, baseline, _baseline.Length);
        }

        internal void CopySummitDelta(float[] delta)
        {
            if (_phase == Phase.Idle || _disposed) throw new InvalidOperationException();
            Array.Copy(_summitDelta, delta, _summitDelta.Length);
        }

        internal void BeginSequence() => BeginPasses(_sequence, false);
        internal void BeginDiagnostic() => BeginPasses(_diagnosticPasses, true);

        private void BeginPasses(EdenErosionSequence.Pass[] passes, bool diagnostic)
        {
            if (_disposed || _phase != Phase.Ready) throw new InvalidOperationException();
            Array.Copy(_cliffHeights, _native, _native.Length);
            Array.Clear(_terraceInfluence, 0, _terraceInfluence.Length);
            _activeResponses &= ~TERRACE_SOFTEN_ACTIVE;
            _passes = passes; _diagnostic = diagnostic;
            _passIndex = _res = _work = _done = 0;
            _firstHash = null; _midpoint = default; DiagnosticReport = null;
            _absoluteChange = _maxLowering = _maxRaising = 0d;
            _fixedCount = _lowerSaturated = _upperSaturated = 0;
            _watch.Restart();
            _phase = Phase.PreparePass;
        }

        private static double Smooth01(double t) { t = Math.Clamp(t, 0d, 1d); return t * t * (3d - 2d * t); }
        private void BuildErosionBounds()
        {
            var grid = Input.Grid;
            var land = CoastlineConditionedFields.LAND;
            for (var j = 0; j < Side; j++)
            for (var i = 0; i < Side; i++)
            {
                var p = j * Side + i;
                var h = _baseline[p];
                if (!float.IsFinite(h))
                    throw new InvalidOperationException("Nonfinite EDEN input height.");

                var amount = _types[p] == land
                    ? Smooth01(Math.Min(Math.Min(i, j),
                        Math.Min(Side - 1 - i, Side - 1 - j))
                        * (double)grid.Spacing / Math.Max(32, 4 * grid.Spacing))
                    : 0d;

                _mobility[p] = (float)amount;
                _lower[p] = amount == 0d
                    ? h : (float)(h - Applied.MaximumLowering * amount);
                _upper[p] = amount == 0d
                    ? h : (float)(h + Applied.MaximumRaising * amount);
                if (!float.IsFinite(_lower[p]) || !float.IsFinite(_upper[p]))
                    throw new InvalidOperationException("Invalid EDEN bounds.");
            }
        }

        private void BuildCliffTerraces()
        {
            var grid = Input.Grid;
            var spacing = grid.Spacing;
            var land = CoastlineConditionedFields.LAND;
            var n = checked(Side * Side);
            Array.Copy(_summitHeights, _cliffHeights, n);
            if (Applied.TerraceStrength == 0f) return;

            var hasCliff = false;
            for (var j = 0; j < Side; j++)
            {
                if ((j & 31) == 0) _guard.Check("EDEN cliff detection");
                for (var i = 0; i < Side; i++)
                {
                    var p = j * Side + i;
                    _cliffDistance[p] = float.PositiveInfinity;
                    if (_types[p] != land || _mobility[p] == 0f) continue;
                    var h = _summitHeights[p];
                    var steep = i > 0 && _types[p - 1] == land
                        && Math.Abs((double)h - _summitHeights[p - 1]) >= CLIFF_EDGE_METRES;
                    steep |= i + 1 < Side && _types[p + 1] == land
                        && Math.Abs((double)h - _summitHeights[p + 1]) >= CLIFF_EDGE_METRES;
                    steep |= j > 0 && _types[p - Side] == land
                        && Math.Abs((double)h - _summitHeights[p - Side]) >= CLIFF_EDGE_METRES;
                    steep |= j + 1 < Side && _types[p + Side] == land
                        && Math.Abs((double)h - _summitHeights[p + Side]) >= CLIFF_EDGE_METRES;
                    if (!steep) continue;
                    _cliffDistance[p] = 0f;
                    hasCliff = true;
                }
            }
            if (!hasCliff) return;

            var radius = Math.Max(1, (int)Math.Ceiling(CLIFF_RADIUS_METRES / spacing));
            for (var z = 0; z < Side; z++)
            {
                if ((z & 31) == 0) _guard.Check("EDEN horizontal cliff filter");
                double sum = 0d;
                var count = 0;
                for (var x = 0; x <= Math.Min(radius, Side - 1); x++)
                {
                    var p = z * Side + x;
                    if (_types[p] == land) { sum += _summitHeights[p]; count++; }
                }
                for (var x = 0; x < Side; x++)
                {
                    var p = z * Side + x;
                    _cliffHorizontal[p] = count > 0 ? (float)(sum / count) : _summitHeights[p];
                    var remove = x - radius;
                    var add = x + radius + 1;
                    if (remove >= 0)
                    {
                        var old = z * Side + remove;
                        if (_types[old] == land) { sum -= _summitHeights[old]; count--; }
                    }
                    if (add < Side)
                    {
                        var next = z * Side + add;
                        if (_types[next] == land) { sum += _summitHeights[next]; count++; }
                    }
                }
            }
            for (var x = 0; x < Side; x++)
            {
                if ((x & 31) == 0) _guard.Check("EDEN vertical cliff filter");
                double sum = 0d;
                var count = 0;
                for (var z = 0; z <= Math.Min(radius, Side - 1); z++)
                {
                    var p = z * Side + x;
                    if (_types[p] == land) { sum += _cliffHorizontal[p]; count++; }
                }
                for (var z = 0; z < Side; z++)
                {
                    var p = z * Side + x;
                    _cliffHeights[p] = count > 0 ? (float)(sum / count) : _summitHeights[p];
                    var remove = z - radius;
                    var add = z + radius + 1;
                    if (remove >= 0)
                    {
                        var old = remove * Side + x;
                        if (_types[old] == land) { sum -= _cliffHorizontal[old]; count--; }
                    }
                    if (add < Side)
                    {
                        var next = add * Side + x;
                        if (_types[next] == land) { sum += _cliffHorizontal[next]; count++; }
                    }
                }
            }

            var diagonal = (float)(spacing * Math.Sqrt(2d));
            for (var z = 0; z < Side; z++)
            for (var x = 0; x < Side; x++)
            {
                var p = z * Side + x;
                if (_types[p] != land) continue;
                var d = _cliffDistance[p];
                if (x > 0 && _types[p - 1] == land) d = Math.Min(d, _cliffDistance[p - 1] + spacing);
                if (z > 0 && _types[p - Side] == land) d = Math.Min(d, _cliffDistance[p - Side] + spacing);
                if (x > 0 && z > 0 && _types[p - Side - 1] == land)
                    d = Math.Min(d, _cliffDistance[p - Side - 1] + diagonal);
                if (x + 1 < Side && z > 0 && _types[p - Side + 1] == land)
                    d = Math.Min(d, _cliffDistance[p - Side + 1] + diagonal);
                _cliffDistance[p] = d;
            }
            for (var z = Side - 1; z >= 0; z--)
            for (var x = Side - 1; x >= 0; x--)
            {
                var p = z * Side + x;
                if (_types[p] != land) continue;
                var d = _cliffDistance[p];
                if (x + 1 < Side && _types[p + 1] == land) d = Math.Min(d, _cliffDistance[p + 1] + spacing);
                if (z + 1 < Side && _types[p + Side] == land) d = Math.Min(d, _cliffDistance[p + Side] + spacing);
                if (x + 1 < Side && z + 1 < Side && _types[p + Side + 1] == land)
                    d = Math.Min(d, _cliffDistance[p + Side + 1] + diagonal);
                if (x > 0 && z + 1 < Side && _types[p + Side - 1] == land)
                    d = Math.Min(d, _cliffDistance[p + Side - 1] + diagonal);
                _cliffDistance[p] = d;
            }

            for (var j = 0; j < Side; j++)
            {
                if ((j & 31) == 0) _guard.Check("EDEN geological cliff retreat");
                for (var i = 0; i < Side; i++)
                {
                    var p = j * Side + i;
                    var h = _summitHeights[p];
                    var blurred = _cliffHeights[p];
                    _cliffHeights[p] = h;
                    var distance = _cliffDistance[p];
                    if (_types[p] != land || _mobility[p] == 0f
                        || distance >= CLIFF_RADIUS_METRES) continue;

                    var edge = Math.Min(Math.Min(i, j),
                        Math.Min(Side - 1 - i, Side - 1 - j)) * (double)spacing;
                    if (edge <= CLIFF_RADIUS_METRES) continue;

                    var spatial = (1d - Smooth01((distance - CLIFF_FULL_METRES)
                        / (CLIFF_RADIUS_METRES - CLIFF_FULL_METRES)))
                        * Smooth01((edge - CLIFF_RADIUS_METRES) / CLIFF_EDGE_FADE_METRES);
                    var influence = spatial * Applied.TerraceStrength;
                    if (influence <= 0d) continue;

                    var wx = grid.MinX + (X + i) * (double)spacing;
                    var wz = grid.MinZ + (Z + j) * (double)spacing;
                    if (!_geology.TrySampleAt(wx, h, wz, out var geology))
                        throw new InvalidOperationException(
                            "Saved geology does not cover movable EDEN terrain.");

                    var rock = geology.Material;
                    var susceptibility = Math.Clamp(
                        .65d * (1d - rock.Competence)
                        + .20d * rock.Weathering
                        + .15d * rock.Fracture, 0d, 1d);
                    var candidate = h + (blurred - h)
                        * influence * susceptibility * susceptibility;

                    if (geology.HasBedding)
                    {
                        var contact = EdenMaterialResponse.At(_geology, _climate,
                            Applied, wx, (float)candidate, wz);
                        var offset = (double)contact.TerraceTarget - candidate;
                        if (contact.Terrace > 0f
                            && Math.Abs(offset) <= CLIFF_CONTACT_CAPTURE_METRES)
                            candidate += offset * contact.Terrace * spatial;
                    }

                    var bound = MAX_CLIFF_RESHAPE_METRES * _mobility[p];
                    var seeded = (float)Math.Clamp(candidate,
                        _baseline[p] - bound, _baseline[p] + bound);
                    if (!float.IsFinite(seeded))
                        throw new InvalidOperationException("Nonfinite EDEN cliff terrace height.");
                    _cliffHeights[p] = seeded;
                    _lower[p] = (float)Math.Min(_lower[p],
                        seeded - Applied.MaximumLowering * _mobility[p]);
                    _upper[p] = (float)Math.Max(_upper[p],
                        seeded + Applied.MaximumRaising * _mobility[p]);
                    if (!float.IsFinite(_lower[p]) || !float.IsFinite(_upper[p]))
                        throw new InvalidOperationException("Invalid EDEN cliff terrace bounds.");
                }
            }
        }

        private void BuildMountainSummits()
        {
            var grid = Input.Grid;
            var spacing = grid.Spacing;
            var expansion = Input.Input.Input;
            var morphology = expansion.Input.Morphology;
            var k = morphology.CellSize / spacing;
            var coarseSide = (Side - 1) / k + 1;
            var land = CoastlineConditionedFields.LAND;
            var n = checked(Side * Side);
            var far = Math.Max(1, (int)Math.Ceiling(SUMMIT_PROBE_METRES / spacing));
            var near = Math.Max(1, (int)Math.Ceiling(SUMMIT_NEAR_PROBE_METRES / spacing));
            Array.Copy(_baseline, _summitHeights, n);
            Array.Clear(_summitDelta, 0, n);
            Array.Clear(_summitWeight, 0, n);
            SummitCutVolume = SummitFillVolume = 0d;

            // Sample existing 32 m landforms and protection only once per coarse cell.
            for (var cz = 0; cz < coarseSide; cz++)
            {
                if ((cz & 31) == 0) _guard.Check("EDEN summit terrain evidence");
                for (var cx = 0; cx < coarseSide; cx++)
                {
                    var q = cz * coarseSide + cx;
                    var gx = Math.Min(X / k + cx, morphology.Width - 1);
                    var gz = Math.Min(Z / k + cz, morphology.Depth - 1);
                    var at = gz * morphology.Width + gx;
                    var cell = morphology.GetCell(at);
                    var flags = expansion.ProtectionAt(at);
                    var valid = cell.HasConnectedLand && !cell.IsMixed && cell.LandUnits > 0
                        && float.IsFinite(cell.MeanHeight) && float.IsFinite(cell.SlopeDegrees)
                        && (flags & (ValleyExpansionPotential.Protection.Drainage
                            | ValleyExpansionPotential.Protection.Shoreline)) == 0;
                    _summitCellMean[q] = valid ? cell.MeanHeight : float.NaN;
                    _summitCellSlope[q] = valid ? cell.SlopeDegrees : float.PositiveInfinity;
                    _summitSeed[q] = (byte)(valid
                        && (flags & (ValleyExpansionPotential.Protection.Ridge
                            | ValleyExpansionPotential.Protection.Upland)) != 0 ? 1 : 0);
                }
            }

            // A broad 3x3 coarse slope rejects mountainsides, not 8 m bumps.
            // Nearby high protected cells allow unprotected elevated-bench interiors.
            for (var cz = 0; cz < coarseSide; cz++)
            for (var cx = 0; cx < coarseSide; cx++)
            {
                var q = cz * coarseSide + cx;
                _summitPlateau[q] = 0;
                var mean = _summitCellMean[q];
                if (!float.IsFinite(mean)) continue;
                var gx = Math.Min(X / k + cx, morphology.Width - 1);
                var gz = Math.Min(Z / k + cz, morphology.Depth - 1);
                var cell = morphology.GetCell(gz * morphology.Width + gx);
                var allowed = cell.Kind == TerrainMorphology.Landform.RidgeOrSummit
                    || cell.Kind == TerrainMorphology.Landform.ElevatedBench
                    || cell.Kind == TerrainMorphology.Landform.Plain
                    || cell.Kind == TerrainMorphology.Landform.RollingSlope;
                if (!allowed) continue;
                double slopeSum = 0d;
                var slopeCount = 0;
                for (var dz = -1; dz <= 1; dz++)
                for (var dx = -1; dx <= 1; dx++)
                {
                    var ax = cx + dx;
                    var az = cz + dz;
                    if ((uint)ax >= (uint)coarseSide || (uint)az >= (uint)coarseSide)
                        continue;
                    var slope = _summitCellSlope[az * coarseSide + ax];
                    if (float.IsFinite(slope)) { slopeSum += slope; slopeCount++; }
                }
                if (slopeCount < 5
                    || slopeSum / slopeCount > SUMMIT_BROAD_SLOPE_DEGREES) continue;

                var supported = _summitSeed[q] != 0;
                for (var dz = -SUMMIT_SUPPORT_CELLS; !supported && dz <= SUMMIT_SUPPORT_CELLS; dz++)
                for (var dx = -SUMMIT_SUPPORT_CELLS; !supported && dx <= SUMMIT_SUPPORT_CELLS; dx++)
                {
                    var ax = cx + dx;
                    var az = cz + dz;
                    if ((uint)ax >= (uint)coarseSide || (uint)az >= (uint)coarseSide)
                        continue;
                    var at = az * coarseSide + ax;
                    if (_summitSeed[at] == 0) continue;
                    if (Math.Abs((double)mean - _summitCellMean[at])
                        <= SUMMIT_SUPPORT_HEIGHT_METRES) supported = true;
                }
                if (supported)
                    _summitPlateau[q] = (byte)(cell.Kind
                        == TerrainMorphology.Landform.RidgeOrSummit ? 2 : 1);
            }

            var hasRim = false;
            for (var z = 0; z < Side; z++)
            {
                if ((z & 31) == 0) _guard.Check("EDEN summit plateau rims");
                for (var x = 0; x < Side; x++)
                {
                    var p = z * Side + x;
                    _summitDistance[p] = float.PositiveInfinity;
                    _summitRimHeight[p] = float.NaN;
                    if (_types[p] != land || _mobility[p] == 0f
                        || _summitPlateau[(z / k) * coarseSide + x / k] == 0)
                        continue;
                    var h = _baseline[p];
                    bool UpperRim(int dx, int dz)
                    {
                        var ax = x + dx * near;
                        var az = z + dz * near;
                        var bx = x + dx * far;
                        var bz = z + dz * far;
                        if ((uint)ax >= (uint)Side || (uint)az >= (uint)Side
                            || (uint)bx >= (uint)Side || (uint)bz >= (uint)Side)
                            return false;
                        var a = az * Side + ax;
                        var b = bz * Side + bx;
                        return _types[a] == land && _types[b] == land
                            && _summitPlateau[(bz / k) * coarseSide + bx / k] == 0
                            && h - _baseline[a] >= SUMMIT_NEAR_DROP_METRES
                            && h - _baseline[b] >= SUMMIT_MIN_RELIEF_METRES;
                    }
                    if (!UpperRim(-1, 0) && !UpperRim(1, 0)
                        && !UpperRim(0, -1) && !UpperRim(0, 1)) continue;
                    _summitDistance[p] = 0f;
                    _summitRimHeight[p] = h;
                    hasRim = true;
                }
            }
            if (!hasRim) return;

            var diagonal = (float)(spacing * Math.Sqrt(2d));
            void Relax(int p, int q, float length)
            {
                if (_types[q] != land || !float.IsFinite(_summitDistance[q])) return;
                var candidate = _summitDistance[q] + length;
                if (candidate >= _summitDistance[p]) return;
                _summitDistance[p] = candidate;
                _summitRimHeight[p] = _summitRimHeight[q];
            }

            for (var z = 0; z < Side; z++)
            for (var x = 0; x < Side; x++)
            {
                var p = z * Side + x;
                if (_types[p] != land) continue;
                if (x > 0) Relax(p, p - 1, spacing);
                if (z > 0) Relax(p, p - Side, spacing);
                if (x > 0 && z > 0) Relax(p, p - Side - 1, diagonal);
                if (x + 1 < Side && z > 0) Relax(p, p - Side + 1, diagonal);
            }
            for (var z = Side - 1; z >= 0; z--)
            for (var x = Side - 1; x >= 0; x--)
            {
                var p = z * Side + x;
                if (_types[p] != land) continue;
                if (x + 1 < Side) Relax(p, p + 1, spacing);
                if (z + 1 < Side) Relax(p, p + Side, spacing);
                if (x + 1 < Side && z + 1 < Side) Relax(p, p + Side + 1, diagonal);
                if (x > 0 && z + 1 < Side) Relax(p, p + Side - 1, diagonal);
            }

            double donorTotal = 0d;
            double receiverTotal = 0d;
            for (var z = 0; z < Side; z++)
            {
                if ((z & 31) == 0) _guard.Check("EDEN summit material weights");
                for (var x = 0; x < Side; x++)
                {
                    var p = z * Side + x;
                    var distance = _summitDistance[p];
                    if (_types[p] != land || _mobility[p] == 0f
                        || !float.IsFinite(distance) || distance >= SUMMIT_RECEIVER_END_METRES)
                        continue;
                    var edge = Math.Min(Math.Min(x, z),
                        Math.Min(Side - 1 - x, Side - 1 - z)) * (double)spacing;
                    if (edge <= SUMMIT_WINDOW_MARGIN_METRES) continue;
                    var window = Smooth01((edge - SUMMIT_WINDOW_MARGIN_METRES)
                        / SUMMIT_WINDOW_FADE_METRES);
                    var h = _baseline[p];
                    var rim = _summitRimHeight[p];
                    var plateau = _summitPlateau[(z / k) * coarseSide + x / k];

                    if (distance < SUMMIT_DONOR_RADIUS_METRES
                        && (plateau == 0 || distance < SUMMIT_NEAR_PROBE_METRES)
                        && h >= rim - 96d && h <= rim + 16d
                        && EdenMaterialResponse.NativeSlopeAt(
                            _baseline, Side, x, z, spacing) >= SUMMIT_DONOR_SLOPE_DEGREES)
                    {
                        var wx = grid.MinX + (X + x) * (double)spacing;
                        var wz = grid.MinZ + (Z + z) * (double)spacing;
                        if (!_geology.TrySampleAt(wx, h, wz, out var sample))
                            throw new InvalidOperationException(
                                "Saved geology does not cover movable EDEN terrain.");
                        var rock = sample.Material;
                        var response = Math.Clamp(.50d + .30d * (1d - rock.Competence)
                            + .10d * rock.Weathering + .10d * rock.Fracture, 0d, 1d);
                        var room = MAX_CLIFF_RESHAPE_METRES * _mobility[p];
                        var cut = Math.Min(room, SUMMIT_MAX_CUT_METRES * response * window
                            * (1d - Smooth01(distance / SUMMIT_DONOR_RADIUS_METRES)));
                        _summitDelta[p] = (float)-cut;
                        donorTotal += cut;
                    }
                    else if (plateau != 0
                        && distance >= SUMMIT_RECEIVER_START_METRES
                        && h >= rim - 64d && h <= rim + 64d)
                    {
                        var preference = plateau == 2 ? 1.10d : 1d;
                        var weight = preference * window
                            * Smooth01((distance - SUMMIT_RECEIVER_START_METRES) / 224d)
                            * (1d - Smooth01((distance - 640d) / 128d));
                        var room = MAX_CLIFF_RESHAPE_METRES * _mobility[p];
                        _summitWeight[p] = (float)(weight * room);
                        receiverTotal += _summitWeight[p];
                    }
                }
            }

            var transfer = Math.Min(donorTotal, receiverTotal);
            if (transfer <= 0d)
            {
                Array.Clear(_summitDelta, 0, n);
                return;
            }

            var donorScale = transfer / donorTotal;
            var receiverScale = transfer / receiverTotal;
            double cutTotal = 0d, fillTotal = 0d;
            for (var p = 0; p < n; p++)
            {
                var requested = _summitDelta[p] < 0f
                    ? _summitDelta[p] * donorScale
                    : _summitWeight[p] * receiverScale;
                if (requested == 0d) continue;
                var h = _baseline[p];
                var bound = MAX_CLIFF_RESHAPE_METRES * _mobility[p];
                var value = (float)Math.Clamp((double)h + requested,
                    h - bound, h + bound);
                if (!float.IsFinite(value))
                    throw new InvalidOperationException("Nonfinite EDEN summit reconstruction.");
                _summitHeights[p] = value;
                var actual = (double)value - h;
                _summitDelta[p] = (float)actual;
                if (actual < 0d) cutTotal -= actual;
                else fillTotal += actual;
            }

            // Requested metres are not conserved after independent float projection.
            // Reconcile only the larger ACTUAL side, toward the unchanged baseline.
            if (cutTotal == 0d || fillTotal == 0d)
            {
                Array.Copy(_baseline, _summitHeights, n);
                Array.Clear(_summitDelta, 0, n);
                return;
            }

            var tolerance = Math.Max(.5d, 1e-5d * Math.Max(cutTotal, fillTotal));
            if (Math.Abs(cutTotal - fillTotal) > tolerance)
            {
                var reduceCuts = cutTotal > fillTotal;
                var target = Math.Min(cutTotal, fillTotal);
                var low = 0d;
                var high = 1d;
                var bestFactor = 1d;
                var bestError = Math.Abs(cutTotal - fillTotal);
                for (var iteration = 0; iteration < 32; iteration++)
                {
                    var factor = (low + high) * .5d;
                    double amount = 0d;
                    for (var p = 0; p < n; p++)
                    {
                        var oldDelta = _summitDelta[p];
                        if (reduceCuts ? oldDelta >= 0f : oldDelta <= 0f) continue;
                        var h = _baseline[p];
                        var original = _summitHeights[p];
                        var value = (float)((double)h + ((double)original - h) * factor);
                        var actual = (double)value - h;
                        amount += reduceCuts ? -actual : actual;
                    }
                    var error = Math.Abs(amount - target);
                    if (error < bestError)
                    {
                        bestError = error;
                        bestFactor = factor;
                    }
                    if (amount > target) high = factor;
                    else low = factor;
                }

                if (bestError > tolerance)
                    throw new InvalidOperationException(
                        $"EDEN summit float reconciliation failed: cut {cutTotal:R}, "
                        + $"fill {fillTotal:R}, best residual {bestError:R}, "
                        + $"tolerance {tolerance:R} metres of summed height.");

                for (var p = 0; p < n; p++)
                {
                    var oldDelta = _summitDelta[p];
                    if (reduceCuts ? oldDelta >= 0f : oldDelta <= 0f) continue;
                    var h = _baseline[p];
                    var original = _summitHeights[p];
                    var value = (float)((double)h + ((double)original - h) * bestFactor);
                    _summitHeights[p] = value;
                    _summitDelta[p] = (float)((double)value - h);
                }
            }

            // Recompute from the final stored float heights and only then extend
            // GPU bounds. Never publish an unbalanced summit seed.
            cutTotal = fillTotal = 0d;
            for (var p = 0; p < n; p++)
            {
                var h = _baseline[p];
                var value = _summitHeights[p];
                var actual = (double)value - h;
                _summitDelta[p] = (float)actual;
                if (actual == 0d) continue;
                if (actual < 0d) cutTotal -= actual;
                else fillTotal += actual;

                var bound = MAX_CLIFF_RESHAPE_METRES * _mobility[p];
                if (!float.IsFinite(value)
                    || value < (double)h - bound - .001d
                    || value > (double)h + bound + .001d)
                    throw new InvalidOperationException("EDEN summit reshaping exceeded its bound.");
                _lower[p] = (float)Math.Min(_lower[p],
                    value - Applied.MaximumLowering * _mobility[p]);
                _upper[p] = (float)Math.Max(_upper[p],
                    value + Applied.MaximumRaising * _mobility[p]);
                if (!float.IsFinite(_lower[p]) || !float.IsFinite(_upper[p]))
                    throw new InvalidOperationException("Invalid EDEN summit bounds.");
            }

            var discrepancy = Math.Abs(cutTotal - fillTotal);
            tolerance = Math.Max(.5d, 1e-5d * Math.Max(cutTotal, fillTotal));
            if (discrepancy > tolerance)
                throw new InvalidOperationException(
                    $"EDEN summit material was not conserved: cut {cutTotal:R}, "
                    + $"fill {fillTotal:R}, residual {discrepancy:R}, "
                    + $"tolerance {tolerance:R} metres of summed height.");
            var area = spacing * (double)spacing;
            SummitCutVolume = cutTotal * area;
            SummitFillVolume = fillTotal * area;
        }

        private void BuildMaterialResponses()
        {
            var grid = Input.Grid;
            _activeResponses = 0;
            Array.Clear(_nextValid, 0, _nextValid.Length);
            for (var j = 0; j < Side; j++)
            {
                if ((j & 31) == 0) _guard.Check("EDEN material sampling");
                for (var i = 0; i < Side; i++)
                {
                    var p = j * Side + i;
                    if (_mobility[p] == 0f)
                    {
                        _hydraulicResponse[p] = _windResponse[p] = _terraceResponse[p] =
                            _smoothResponse[p] = _sharpenResponse[p] = 0f;
                        _terraceTargets[p] = _baseline[p];
                        if (_surfaceAware)
                            _regolithThickness[p] = _soilHydraulic[p] = _soilWind[p] = _soilSmooth[p] = 0f;
                        continue;
                    }

                    var gx = X + i;
                    var gz = Z + j;
                    var ox = gx - _cachedX;
                    var oz = gz - _cachedZ;
                    EdenMaterialResponse.SurfaceSample sample;
                    if (_hasResponseCache && (uint)ox < (uint)Side && (uint)oz < (uint)Side
                        && _cachedValid[oz * Side + ox] != 0
                        && BitConverter.SingleToInt32Bits(_cachedHeights[oz * Side + ox])
                            == BitConverter.SingleToInt32Bits(_cliffHeights[p]))
                    {
                        sample = _cachedResponses[oz * Side + ox];
                    }
                    else
                    {
                        var slope = _surfaceAware
                            ? EdenMaterialResponse.NativeSlopeAt(_cliffHeights, Side, i, j, grid.Spacing) : 0d;
                        sample = EdenMaterialResponse.SurfaceAt(_geology, _climate, Applied,
                            grid.MinX + gx * (double)grid.Spacing, _cliffHeights[p],
                            grid.MinZ + gz * (double)grid.Spacing, slope);
                    }

                    _nextResponses[p] = sample;
                    _nextHeights[p] = _cliffHeights[p];
                    _nextValid[p] = 1;
                    var s = sample.Bedrock;
                    _hydraulicResponse[p] = s.Hydraulic;
                    _windResponse[p] = s.Wind;
                    _terraceResponse[p] = s.Terrace;
                    _smoothResponse[p] = s.Smooth;
                    _sharpenResponse[p] = s.Sharpen;
                    _terraceTargets[p] = s.TerraceTarget;
                    if (_surfaceAware)
                    {
                        _regolithThickness[p] = sample.Thickness;
                        _soilHydraulic[p] = sample.Hydraulic;
                        _soilWind[p] = sample.Wind;
                        _soilSmooth[p] = sample.Smooth;
                    }

                    if (s.Hydraulic > 0f || _surfaceAware && sample.Hydraulic > 0f)
                        _activeResponses |= HYDRAULIC_ACTIVE;
                    if (s.Wind > 0f || _surfaceAware && sample.Wind > 0f)
                        _activeResponses |= WIND_ACTIVE;
                    if (s.Terrace > 0f) _activeResponses |= TERRACE_ACTIVE;
                    if (s.Smooth > 0f || _surfaceAware && sample.Smooth > 0f)
                        _activeResponses |= SMOOTH_ACTIVE;
                    if (s.Sharpen > 0f) _activeResponses |= SHARPEN_ACTIVE;
                }
            }

            (_cachedResponses, _nextResponses) = (_nextResponses, _cachedResponses);
            (_cachedValid, _nextValid) = (_nextValid, _cachedValid);
            (_cachedHeights, _nextHeights) = (_nextHeights, _cachedHeights);
            _cachedX = X;
            _cachedZ = Z;
            _hasResponseCache = true;
        }

        private static double Bilinear(float[] values, int width, double x, double z)
        {
            var x0 = Math.Min((int)x, width - 1); var z0 = Math.Min((int)z, width - 1);
            var fx = x - x0; var fz = z - z0;
            if (fx == 0d && fz == 0d) return values[z0 * width + x0];
            var x1 = Math.Min(x0 + 1, width - 1); var z1 = Math.Min(z0 + 1, width - 1);
            var a = values[z0 * width + x0] * (1d - fx) + values[z0 * width + x1] * fx;
            var b = values[z1 * width + x0] * (1d - fx) + values[z1 * width + x1] * fx;
            return a * (1d - fz) + b * fz;
        }

        private void Prepare()
        {
            var pass = _passes[_passIndex];
            var flag = pass.Operation switch
            {
                EdenErosionSequence.Kernel.Hydraulic => HYDRAULIC_ACTIVE,
                EdenErosionSequence.Kernel.Wind => WIND_ACTIVE,
                EdenErosionSequence.Kernel.Terrace => TERRACE_ACTIVE,
                EdenErosionSequence.Kernel.Smooth => SMOOTH_ACTIVE,
                EdenErosionSequence.Kernel.Sharpen => SHARPEN_ACTIVE,
                EdenErosionSequence.Kernel.TerraceSoften => TERRACE_SOFTEN_ACTIVE,
                _ => throw new InvalidOperationException("Unknown EDEN operation.")
            };
            if (!_diagnostic && (_activeResponses & flag) == 0)
            {
                _passIndex++;
                _res = _work = _done = 0;
                _phase = _passIndex == _passes.Length ? Phase.Complete : Phase.PreparePass;
                return;
            }
            _res = pass.Resolution > 0 ? pass.Resolution : Side;
            var n = checked(_res * _res); var factor = (Side - 1d) / (_res - 1d);
            var response = pass.Operation switch
            {
                EdenErosionSequence.Kernel.Hydraulic => _hydraulicResponse,
                EdenErosionSequence.Kernel.Wind => _windResponse,
                EdenErosionSequence.Kernel.Terrace => _terraceResponse,
                EdenErosionSequence.Kernel.Smooth => _smoothResponse,
                EdenErosionSequence.Kernel.Sharpen => _sharpenResponse,
                EdenErosionSequence.Kernel.TerraceSoften => _terraceInfluence,
                _ => throw new InvalidOperationException("Unknown EDEN operation.")
            };
            var useSurface = _surfaceAware && pass.Operation != EdenErosionSequence.Kernel.TerraceSoften;
            var soilResponse = pass.Operation switch
            {
                EdenErosionSequence.Kernel.Hydraulic => _soilHydraulic,
                EdenErosionSequence.Kernel.Wind => _soilWind,
                EdenErosionSequence.Kernel.Smooth => _soilSmooth,
                _ => null
            };
            if ((pass.Operation == EdenErosionSequence.Kernel.Terrace
                || pass.Operation == EdenErosionSequence.Kernel.TerraceSoften)
                && _res != Side)
                throw new InvalidOperationException("Geological terracing and softening require native resolution.");
            Array.Copy(_native, _previousPass, _native.Length);
            var wind = pass.Operation == EdenErosionSequence.Kernel.Wind;
            var terrace = pass.Operation == EdenErosionSequence.Kernel.Terrace;
            for (var j = 0; j < _res; j++)
            {
                var v = j * factor;
                // Absolute position in the same source-registered native grid.
                // Latitude-only winds require one query per row, not per vertex.
                var heading = wind
                    ? _climate.WindHeadingAt(Input.Grid.MinZ
                        + (Z + v) * Input.Grid.Spacing)
                    : 0f;
                for (var i = 0; i < _res; i++)
                {
                    var p = j * _res + i;
                    var u = i * factor;
                    var h = Bilinear(_native, Side, u, v);
                    var initial = (float)((h - _heightOrigin) / _heightScale);
                    var lo = (float)((Bilinear(_lower, Side, u, v) - _heightOrigin) / _heightScale);
                    var hi = (float)((Bilinear(_upper, Side, u, v) - _heightOrigin) / _heightScale);
                    float mobility;
                    if (_res == Side) mobility = _mobility[p];
                    else
                    {
                        mobility = 1f;
                        var x0 = Math.Max(0, (int)Math.Floor(u - factor));
                        var x1 = Math.Min(Side - 1, (int)Math.Ceiling(u + factor));
                        var z0 = Math.Max(0, (int)Math.Floor(v - factor));
                        var z1 = Math.Min(Side - 1, (int)Math.Ceiling(v + factor));
                        for (var z = z0; z <= z1; z++)
                        for (var x = x0; x <= x1; x++)
                            mobility = Math.Min(mobility, _mobility[z * Side + x]);
                    }
                    if (!float.IsFinite(initial) || !float.IsFinite(lo) || !float.IsFinite(hi)
                        || lo > initial || initial > hi || lo < -1f || hi > 2f)
                        throw new InvalidOperationException("Invalid normalized EDEN input or bounds.");
                    _initial[p] = initial;
                    _rules[p] = mobility == 0f ? new Vector4(initial, initial, 0f, initial)
                        : new Vector4(lo, hi, mobility, initial);
                    var strength = mobility == 0f ? 0f : _res == Side ? response[p]
                        : (float)Math.Clamp(Bilinear(response, Side, u, v), 0d, 1d);
                    var secondary = terrace
                        ? (float)((Math.Clamp((double)_terraceTargets[p], _lower[p], _upper[p])
                            - _heightOrigin) / _heightScale)
                        : heading;
                    _response[p] = new Vector2(strength, secondary);
                    if (useSurface)
                    {
                        var baseline = (float)((Bilinear(_baseline, Side, u, v) - _heightOrigin) / _heightScale);
                        var thickness = mobility == 0f ? 0f
                            : (float)Math.Clamp(Bilinear(_regolithThickness, Side, u, v), 0d,
                                EdenMaterialResponse.MAX_REGOLITH_THICKNESS);
                        var soil = mobility == 0f ? 0f
                            : terrace ? strength
                            : soilResponse == null ? 0f
                            : (float)Math.Clamp(Bilinear(soilResponse, Side, u, v), 0d, 1d);
                        _surfaceResponse[p] = new Vector4(baseline, thickness, soil, 0f);
                    }
                }
            }
            _guard.Check("before EDEN upload");
            _heightA.SetData(_initial, 0, 0, n); _ruleBuffer.SetData(_rules, 0, 0, n);
            _responseBuffer.SetData(_response, 0, 0, n);
            if (useSurface) _surfaceResponseBuffer.SetData(_surfaceResponse, 0, 0, n);
            _current = _heightA; _next = _heightB;
            _shader.SetInt("_Width", _res); _shader.SetInt("_Depth", _res); _shader.SetInt("_Count", n);
            _shader.SetFloat("_Spacing", (float)((Side - 1d) * Input.Grid.Spacing / (_res - 1)));
            _shader.SetFloat("_HeightScale", _heightScale); _shader.SetFloat("_HeightOrigin", _heightOrigin);
            var wx = (float)(Input.Grid.MinX + X * (double)Input.Grid.Spacing);
            var wz = (float)(Input.Grid.MinZ + Z * (double)Input.Grid.Spacing);
            if (!float.IsFinite(wx) || !float.IsFinite(wz)) throw new InvalidOperationException("Invalid EDEN world origin.");
            _shader.SetVector("_WorldOrigin", new Vector4(wx, wz, 0f, 0f));
            _shader.SetInt("_SmoothWidth", pass.Width); _shader.SetFloat("_SharpenStrength", pass.A); _shader.SetFloat("_PeakMix", pass.B);
            _done = 0;
            _work = pass.Operation == EdenErosionSequence.Kernel.Hydraulic || pass.Operation == EdenErosionSequence.Kernel.Wind
                ? (_diagnostic ? pass.Count : Math.Max(1, (pass.Count * Applied.ParticlePercent + 99) / 100)) : pass.Repetitions;
            Seed(Applied.Seed, _diagnostic && _passIndex == 1 ? 0 : _passIndex);
            _guard.Check("after EDEN upload"); _phase = Phase.Dispatch;
        }

        private uint NextRandom()
        {
            unchecked { _rng ^= _rng << 13; _rng ^= _rng >> 17; _rng ^= _rng << 5; }
            return _rng;
        }
        private void Seed(int seed, int pass)
        {
            unchecked
            {
                _rng = (uint)seed ^ (uint)X * 0x9E3779B9u ^ (uint)Z * 0x85EBCA6Bu ^ (uint)(pass + 1) * 0xC2B2AE35u;
                if (_rng == 0) _rng = 0xA341316Cu;
            }
        }

        private void Dispatch()
        {
            _guard.Check("before EDEN dispatch group");
            var pass = _passes[_passIndex];
            var n = _res * _res;
            var particle = pass.Operation == EdenErosionSequence.Kernel.Hydraulic
                || pass.Operation == EdenErosionSequence.Kernel.Wind;
            var radius = pass.Operation == EdenErosionSequence.Kernel.Wind ? 2 : 3;
            if (particle && _res <= 2 * radius + 1)
                throw new InvalidOperationException("EDEN particle domain is too small.");

            for (var slot=0;slot<DISPATCH_GROUP && _done<_work;slot++)
            {
                if (particle)
                {
                    var batch=Math.Min(BATCH,_work-_done);
                    var range=(uint)(_res-2*radius-1);
                    for (var i=0;i<batch;i++)
                        _starts[i]=new Vector2Int(radius+(int)(NextRandom()%range),
                            radius+(int)(NextRandom()%range));
                    var starts=_startsBuffers[slot];
                    starts.SetData(_starts,0,0,batch);
                    _shader.SetInt("_ParticleCount",batch);
                    _shader.SetInt("_Wind",radius==2?1:0);
                    if (_done==0)
                    {
                        _shader.SetBuffer(_clear,"_Accum",_accum);
                        _outstanding=_accum;
                        _shader.Dispatch(_clear,(n+255)/256,1,1);
                    }
                    _shader.SetBuffer(_particles,"_Height",_current);
                    _shader.SetBuffer(_particles,"_Rules",_ruleBuffer);
                    _shader.SetBuffer(_particles,"_Response",_responseBuffer);
                    if (_surfaceAware)
                        _shader.SetBuffer(_particles, "_SurfaceResponse", _surfaceResponseBuffer);
                    _shader.SetBuffer(_particles,"_Starts",starts);
                    _shader.SetBuffer(_particles,"_Accum",_accum);
                    _outstanding=_accum;
                    _shader.Dispatch(_particles,(batch+63)/64,1,1);
                    _shader.SetBuffer(_apply,"_Height",_current);
                    _shader.SetBuffer(_apply,"_Rules",_ruleBuffer);
                    _shader.SetBuffer(_apply,"_Accum",_accum);
                    _shader.SetBuffer(_apply,"_Next",_next);
                    _outstanding=_next;
                    _shader.Dispatch(_apply,(n+255)/256,1,1);
                    _done+=batch;
                }
                else
                {
                    var kernel = pass.Operation switch
                    {
                        EdenErosionSequence.Kernel.Terrace => _terrace,
                        EdenErosionSequence.Kernel.Smooth => _smooth,
                        EdenErosionSequence.Kernel.Sharpen => _sharpen,
                        EdenErosionSequence.Kernel.TerraceSoften => _terraceSoften,
                        _ => throw new InvalidOperationException("Unknown EDEN stencil operation.")
                    };
                    _shader.SetBuffer(kernel,"_Height",_current);
                    _shader.SetBuffer(kernel,"_Rules",_ruleBuffer);
                    _shader.SetBuffer(kernel,"_Next",_next);
                    _shader.SetBuffer(kernel,"_Response",_responseBuffer);
                    if (_surfaceAware && pass.Operation != EdenErosionSequence.Kernel.TerraceSoften)
                        _shader.SetBuffer(kernel, "_SurfaceResponse", _surfaceResponseBuffer);
                    _outstanding=_next;
                    _shader.Dispatch(kernel,(_res+7)/8,(_res+7)/8,1);
                    _done++;
                }
                (_current,_next)=(_next,_current);
            }

            try
            {
                if (_done==_work) _current.GetData(_values,0,0,n);
                else _current.GetData(_sync,0,0,1);
                _outstanding=null;
            }
            catch { SynchronizationFailed=true; throw; }
            _guard.Check("after EDEN dispatch group");
            if (_done==_work) _phase=Phase.ProjectPass;
        }

        private void Project()
        {
            _guard.Check("before EDEN projection");
            var n = _res * _res;
            for (var i = 0; i < n; i++)
            {
                var h = _values[i]; var r = _rules[i];
                if (!float.IsFinite(h) || h < r.x || h > r.y || r.z == 0f && BitConverter.SingleToInt32Bits(h) != BitConverter.SingleToInt32Bits(_initial[i]))
                    throw new InvalidOperationException($"Invalid EDEN GPU value at {i}.");
            }
            if (_diagnostic && _passIndex < 2)
            {
                using var hash = SHA256.Create();
                for (var j = 0; j < _res; j++)
                {
                    Buffer.BlockCopy(_values, j * _res * sizeof(float), _hashScratch, 0, _res * sizeof(float));
                    hash.TransformBlock(_hashScratch, 0, _res * sizeof(float), _hashScratch, 0);
                }
                hash.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                if (_passIndex == 0) { _firstHash = hash.Hash; _midpoint = _guard.Last; }
                else
                {
                    if (!System.Linq.Enumerable.SequenceEqual(_firstHash, hash.Hash)) throw new InvalidOperationException("Repeated EDEN hash differs.");
                    if (_guard.Last.Private - _midpoint.Private > 128 * ErosionMemoryGuard.MIB || _guard.Last.Handles - _midpoint.Handles > 256)
                        throw new InvalidOperationException("EDEN second-half memory or handle growth exceeded its limit.");
                    DiagnosticReport = "Repeated 32-batch SHA256: " + BitConverter.ToString(_firstHash).Replace("-", "");
                }
                Array.Copy(_cliffHeights, _native, _native.Length);
            }
            else
            {
                var trackTerrace = _passes[_passIndex].Operation == EdenErosionSequence.Kernel.Terrace;
                for (var j = 0; j < Side; j++) for (var i = 0; i < Side; i++)
                {
                    var p = j * Side + i;
                    if (_mobility[p] == 0f) { _native[p] = _baseline[p]; continue; }
                    var u = i * (double)(_res - 1) / (Side - 1); var v = j * (double)(_res - 1) / (Side - 1);
                    var delta = (Bilinear(_values, _res, u, v) - Bilinear(_initial, _res, u, v)) * _heightScale;
                    if (!double.IsFinite(delta)) throw new InvalidOperationException("Nonfinite EDEN change.");
                    _native[p] = (float)Math.Clamp((double)_previousPass[p] + delta, _lower[p], _upper[p]);
                    var value = _native[p];
                    var magnitude = (float)Math.Max(Math.Abs((double)_lower[p]), Math.Abs((double)_upper[p]));
                    var ulp = Math.Max(float.Epsilon, (double)BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(magnitude) + 1) - magnitude);
                    if (!float.IsFinite(value) || value < _lower[p] - ulp || value > _upper[p] + ulp)
                        throw new InvalidOperationException("EDEN native output exceeds its bounds.");
                    if (trackTerrace)
                    {
                        var displacement = Math.Abs((double)value - _previousPass[p]);
                        var influence = (float)Smooth01((displacement - .5d) / 3.5d);
                        _terraceInfluence[p] = Math.Max(_terraceInfluence[p], influence);
                        if (influence > 0f) _activeResponses |= TERRACE_SOFTEN_ACTIVE;
                    }
                }
            }
            _guard.Check("after EDEN projection");
            _passIndex++; _phase = _passIndex == _passes.Length ? Phase.Complete : Phase.PreparePass;
        }

        internal bool Step()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(NativeEdenErosion));
            if (_phase == Phase.Complete) return true;
            if (_phase != Phase.PreparePass && _phase != Phase.Dispatch && _phase != Phase.ProjectPass)
                throw new InvalidOperationException("EDEN workspace has no active pass.");
            switch (_phase)
            {
                case Phase.PreparePass: Prepare(); break;
                case Phase.Dispatch: Dispatch(); break;
                case Phase.ProjectPass: Project(); break;
            }
            if (_diagnostic && _passIndex == 1 && _firstHash != null
                && (_guard.Last.Private - _midpoint.Private > 128 * ErosionMemoryGuard.MIB
                    || _guard.Last.Handles - _midpoint.Handles > 256))
                throw new InvalidOperationException("EDEN second-half memory or handle growth exceeded its limit.");
            return _phase == Phase.Complete;
        }
        internal void CopyResult(float[] destination)
        {
            if (_disposed || _phase != Phase.Complete || _diagnostic) throw new InvalidOperationException("EDEN result is unavailable.");
            if (destination == null || destination.Length < _native.Length)
                throw new ArgumentException("Insufficient EDEN result storage.", nameof(destination));
            for (var i = 0; i < _native.Length; i++)
            {
                var delta = (double)_native[i] - _baseline[i];
                if (_mobility[i] == 0f)
                {
                    _fixedCount++;
                    if (BitConverter.SingleToInt32Bits(_native[i]) != BitConverter.SingleToInt32Bits(_baseline[i]))
                        throw new InvalidOperationException("EDEN changed a fixed native sample.");
                }
                else
                {
                    if (_lower[i] < _baseline[i] && _native[i] == _lower[i]) _lowerSaturated++;
                    if (_upper[i] > _baseline[i] && _native[i] == _upper[i]) _upperSaturated++;
                }
                _absoluteChange += Math.Abs(delta); _maxLowering = Math.Max(_maxLowering, -delta); _maxRaising = Math.Max(_maxRaising, delta);
            }
            Array.Copy(_native, destination, _native.Length);
            _watch.Stop(); _phase = Phase.Ready;
        }
        internal string CompleteDiagnostic()
        {
            if (_disposed || _phase != Phase.Complete || !_diagnostic || DiagnosticReport == null)
                throw new InvalidOperationException("EDEN diagnostic is unavailable.");
            _watch.Stop(); _phase = Phase.Ready;
            return DiagnosticReport;
        }
        public void Dispose()
        {
            if (_disposed) return; _disposed = true;
            if (_outstanding != null && !SynchronizationFailed)
            {
                try { if (ReferenceEquals(_outstanding, _accum)) _outstanding.GetData(_intSync, 0, 0, 1); else _outstanding.GetData(_sync, 0, 0, 1); }
                catch (Exception e) { SynchronizationFailed = true; UnityEngine.Debug.LogError("EDEN GPU drain failed: " + e.Message); }
            }
            if (_startsBuffers != null)
            {
                for (var i = 0; i < _startsBuffers.Length; i++) Release(ref _startsBuffers[i]);
                _startsBuffers = null;
            }
            Release(ref _accum); Release(ref _ruleBuffer); Release(ref _heightB); Release(ref _heightA);
            Release(ref _responseBuffer);
            Release(ref _surfaceResponseBuffer);
            _outstanding = _current = _next = null; _baseline = _native = _previousPass = _lower = _upper = _mobility = _initial = _values = _sync = null;
            _types = _hashScratch = _readScratch = _firstHash = null;
            _rules = null; _starts = null; _intSync = null;
            _response = null; _hydraulicResponse = _windResponse = _terraceResponse = _smoothResponse = _sharpenResponse = _terraceTargets = null;
            _terraceInfluence = null;
            _surfaceResponse = null;
            _regolithThickness = _soilHydraulic = _soilWind = _soilSmooth = null;
            _cachedResponses = _nextResponses = null; _cachedValid = _nextValid = null;
            _cliffHorizontal = _cliffHeights = _cliffDistance = null;
            _summitDistance = _summitRimHeight = _summitWeight = _summitDelta = null;
            _summitHeights = _summitCellMean = _summitCellSlope = null;
            _summitSeed = _summitPlateau = null;
            _cachedHeights = _nextHeights = null;
        }
        private void Release(ref ComputeBuffer buffer)
        {
            var owned = buffer; buffer = null;
            try { owned?.Release(); }
            catch (Exception e) { SynchronizationFailed = true; UnityEngine.Debug.LogError("EDEN buffer release failed: " + e.Message); }
        }
    }
}
