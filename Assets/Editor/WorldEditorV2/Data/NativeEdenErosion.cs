using System;
using System.Collections.Generic;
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
            internal readonly float HydraulicStrength, WindStrength, TerraceStrength, SmoothStrength, SharpenStrength, MarineStrength;
            internal Settings(int seed, int particlePercent, float maximumLowering, float maximumRaising,
                float hydraulicStrength, float windStrength, float terraceStrength, float smoothStrength, float sharpenStrength, float marineStrength)
            {
                if (particlePercent < 1 || particlePercent > 100 || !float.IsFinite(maximumLowering)
                    || maximumLowering < 0f || maximumLowering > 64f || !float.IsFinite(maximumRaising)
                    || maximumRaising < 0f || maximumRaising > 64f
                    || !Unit(hydraulicStrength) || !Unit(windStrength) || !Unit(terraceStrength)
                    || !Unit(smoothStrength) || !Unit(sharpenStrength) || !Unit(marineStrength)) throw new ArgumentOutOfRangeException(nameof(particlePercent));
                Seed = seed; ParticlePercent = particlePercent;
                MaximumLowering = maximumLowering; MaximumRaising = maximumRaising;
                HydraulicStrength = hydraulicStrength; WindStrength = windStrength;
                TerraceStrength = terraceStrength; SmoothStrength = smoothStrength; SharpenStrength = sharpenStrength;
                MarineStrength = marineStrength;
            }
            private static bool Unit(float value) => float.IsFinite(value) && value >= 0f && value <= 1f;
            internal static Settings Default => new(1, 10, 48f, 16f, 1f, 1f, 1f, 1f, 1f, .35f);
        }

        internal const int MAX_RESOLUTION = 1025, BATCH = 256;
        private const int DISPATCH_GROUP = 4;
        internal const float MAX_CLIFF_RESHAPE_METRES = 192f;
        internal const float MAX_MARINE_DISPLACEMENT_METRES = 8f;
        private const float CLIFF_EDGE_METRES = 32f;
        private const double CLIFF_RESPONSE_FLOOR = .15d;
        private const double CLIFF_PLAYABLE_REDUCTION = .90d;
        private const double BENCH_TERRACE_REDUCTION = .30d;
        private const float CLIFF_RADIUS_METRES = 160f;
        private const float CLIFF_FULL_METRES = 128f;
        private const float CLIFF_EDGE_FADE_METRES = 32f;
        private const float ROCK_SPIKE_PROBE_METRES = 48f;
        private const float SANDSTONE_SPIKE_PROMINENCE_METRES = 24f;
        private const float VOLCANIC_SPIKE_PROMINENCE_METRES = 40f;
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
        private const float SUMMIT_HYDRAULIC_RAMP_METRES = 48f;
        private const float SUMMIT_HYDRAULIC_BONUS = .5f;
        private const float FLOOR_SLOPE_DEGREES = 8f;
        private const float FLOOR_MIN_WIDTH_METRES = 96f;
        private const float FLOOR_EDGE_METRES = 8f;
        private const float BOUNDARY_REACH_METRES = 128f;
        private const float BOUNDARY_SLOPE_START_DEGREES = 30f;
        private const float BOUNDARY_SLOPE_RANGE_DEGREES = 10f;
        private const float SCARP_HEIGHT_METRES = 12f;
        private const float SCARP_RUN_METRES = 8f;
        private const float SCARP_APRON_METRES = 40f;
        private const float SCARP_START_SLOPE_DEGREES = 15f;
        private const float SCARP_FULL_SLOPE_DEGREES = 25f;
        private const float BENCH_COLLAR_METRES = 64f;
        private const float BENCH_BOUND_REDUCTION = .90f;
        private const float BENCH_EROSION_REDUCTION = .95f;
        private const float BENCH_RELAXATION_REDUCTION = .95f;
        private const float RISER_RELAX_START_DEGREES = 36f;
        private const float RISER_RELAX_RANGE_DEGREES = 14f;
        internal int X { get; private set; }
        internal int Z { get; private set; }
        internal readonly int Side;
        internal readonly Settings Applied;
        internal readonly WorldTerrainRefinement Input;
        internal float HeightScale => _heightScale;
        internal int CreatedBuffers { get; private set; }
        internal long GpuBytes { get; private set; }
        internal bool SynchronizationFailed { get; private set; }
        internal string ProgressText => _phase == Phase.Idle || _phase == Phase.Ready || _passes.Length == 0 ? _phase.ToString()
            : $"Pass {_passIndex + 1}/{_passes.Length}: {_passes[Math.Min(_passIndex, _passes.Length - 1)].Operation}, {_res} samples, {_done}/{_work}; {_watch.Elapsed.TotalSeconds:F1}s";
        internal string DiagnosticReport { get; private set; }
        private enum Phase { Idle, Ready, PreparePass, Dispatch, ProjectPass, Complete }
        private Phase _phase = Phase.Idle;
        private readonly ErosionMemoryGuard _guard;
        private readonly ComputeShader _shader;
        private readonly int _clear, _particles, _apply, _terrace, _smooth, _sharpen;
        private readonly int _terraceSoften;
        private readonly int _marineFluxKernel, _marineApplyKernel;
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
        private float[] _playableSurface, _benchProtection, _boundaryProtection;
        private Vector2[] _response;
        private ComputeBuffer _responseBuffer;
        private ComputeBuffer _marineFluxBuffer;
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
        private float[] _summitDelta;
        private float[] _summitHeights;
        private float[] _summitField; // morphology Width*Depth, signed metres
        private readonly SummitRegions _summitRegions;
        internal double SummitCutVolume { get; private set; }
        internal double SummitFillVolume { get; private set; }
        internal double ScarpCutVolume { get; private set; }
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
            + $" Summit material cut / fill {SummitCutVolume:F1} / {SummitFillVolume:F1} m³. Scarp material cut {ScarpCutVolume:F1} m³.";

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
            gpu = checked(36L * capacity + 8L * samples + 8L * BATCH * DISPATCH_GROUP
                + (surfaceAware ? 16L * capacity : 0L));
            total = checked(gpu + 32L * capacity + 8L * BATCH + 100L * samples
                + 192L * samples + 9L * samples
                + 4096L + 2 * ErosionMemoryGuard.MIB + 4096L + 4L * samples + 64L
                + 32L * samples + 20L * samples + 16L * samples
                + (surfaceAware ? 16L * capacity + 16L * samples : 0L) + 16L * samples + 4L * samples + 4L * samples);
        }

        internal NativeEdenErosion(WorldTerrainRefinement input, Settings settings, int side, ErosionMemoryGuard guard,
            GeologyDocument geology, AzgaarEnvironmentalFields climate, bool surfaceAware = false)
        {
            Input = input ?? throw new ArgumentNullException(nameof(input));
            Applied = new Settings(settings.Seed, settings.ParticlePercent, settings.MaximumLowering, settings.MaximumRaising,
                settings.HydraulicStrength, settings.WindStrength, settings.TerraceStrength, settings.SmoothStrength, settings.SharpenStrength, settings.MarineStrength);
            _guard = guard ?? throw new ArgumentNullException(nameof(guard));
            var grid = input.Grid;
            if (geology == null || !geology.HasRegions || climate == null || !climate.HasPrevailingWind || geology.SourceKey != climate.SourceKey
                || geology.MinX != grid.Definition.MinX || geology.MinZ != grid.Definition.MinZ
                || geology.Width != grid.Definition.Width || geology.Depth != grid.Definition.Depth)
                throw new ArgumentException("Saved geology, climate, prevailing winds or EDEN footprint differs.");
            _geology = new GeologyField(geology, calibrateErosion: true);
            _climate = climate;
            _summitRegions = new SummitRegions(input.Input.Input, _guard);
            BuildSummitField();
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
            _marineFluxKernel = Kernel("MarineFlux");
            _marineApplyKernel = Kernel("MarineApply");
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
                _playableSurface = new float[n]; _benchProtection = new float[n]; _boundaryProtection = new float[n];
                _cachedResponses = new EdenMaterialResponse.SurfaceSample[n];
                _nextResponses = new EdenMaterialResponse.SurfaceSample[n];
                _cliffHorizontal = new float[n];
                _cliffHeights = new float[n];
                _cliffDistance = new float[n];
                _summitDelta = new float[n];
                _summitHeights = new float[n];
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
                _marineFluxBuffer = Allocate(n, 8);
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
            BuildPlayableSurfaceMask();
            BuildBoundaryMask();
            BuildCliffTerraces();
            BuildBenchProtection();
            BuildMaterialResponses();
            _phase = Phase.Ready;
            _guard.Check("EDEN region prepared");
        }

        internal bool HasMovableSamples
        {
            get
            {
                for (var p = 0; p < _mobility.Length; p++)
                {
                    if (_lower[p] < _baseline[p] || _upper[p] > _baseline[p]) return true;
                    if (Applied.MarineStrength > 0f && _types[p] == CoastlineConditionedFields.OCEAN) return true;
                }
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

        private void BuildPlayableSurfaceMask()
        {
            var grid = Input.Grid;
            var proposal = Input.Input;
            var contours = proposal.Input.Input;
            var morphology = contours.Morphology;
            var k = morphology.CellSize / grid.Spacing;
            var land = CoastlineConditionedFields.LAND;

            // Broad flat floors at native resolution: gentle ground whose interior
            // is at least FLOOR_MIN_WIDTH_METRES across is fully protected.
            // _cliffDistance and _cliffHorizontal are scratch; BuildCliffTerraces rewrites them.
            var spacing = grid.Spacing;
            for (var j = 0; j < Side; j++)
            {
                if ((j & 31) == 0) _guard.Check("EDEN native floor detection");
                for (var i = 0; i < Side; i++)
                {
                    var p = j * Side + i;
                    var gentleGround = _types[p] == land && _mobility[p] > 0f
                        && EdenMaterialResponse.NativeSlopeAt(_summitHeights, Side, i, j, spacing)
                            < FLOOR_SLOPE_DEGREES;
                    _cliffDistance[p] = !gentleGround ? 0f
                        : i == 0 || j == 0 || i == Side - 1 || j == Side - 1 ? spacing
                        : float.PositiveInfinity;
                }
            }
            ChamferSweeps(_cliffDistance, false);
            for (var p = 0; p < _cliffHorizontal.Length; p++)
                _cliffHorizontal[p] = _cliffDistance[p] >= FLOOR_MIN_WIDTH_METRES * .5f
                    ? 0f : float.PositiveInfinity;
            ChamferSweeps(_cliffHorizontal, true);

            double SupportAt(int cx, int cz)
            {
                var cellIndex = cz * morphology.Width + cx;
                var cell = morphology.GetCell(cellIndex);
                if (!cell.HasConnectedLand || cell.IsMixed || cell.LandUnits == 0)
                    return 0d;

                var natural = cell.Kind == TerrainMorphology.Landform.ElevatedBench
                    || cell.Kind == TerrainMorphology.Landform.Plain
                    || cell.Kind == TerrainMorphology.Landform.ValleyLowland;
                var summit = _summitRegions.GroupAt(cellIndex) != 0
                    && (cell.Kind == TerrainMorphology.Landform.RidgeOrSummit
                        || cell.Kind == TerrainMorphology.Landform.RollingSlope);
                if (!proposal.WidthAfterAt(cellIndex) && !natural && !summit)
                    return 0d;

                // Registered drainage floors are the broad flat playable zones; they are
                // no longer given reduced protection.
                return 1d;
            }

            for (var j = 0; j < Side; j++)
            {
                if ((j & 31) == 0)
                    _guard.Check("EDEN playable surface mask");

                var z = Math.Clamp((Z + j) / (double)k - .5d,
                    0d, morphology.Depth - 1d);
                var z0 = (int)z;
                var z1 = Math.Min(z0 + 1, morphology.Depth - 1);
                var tz = z - z0;

                for (var i = 0; i < Side; i++)
                {
                    var p = j * Side + i;
                    _playableSurface[p] = 0f;
                    if (_types[p] != land || _mobility[p] == 0f)
                        continue;

                    var x = Math.Clamp((X + i) / (double)k - .5d,
                        0d, morphology.Width - 1d);
                    var x0 = (int)x;
                    var x1 = Math.Min(x0 + 1, morphology.Width - 1);
                    var tx = x - x0;

                    var top = SupportAt(x0, z0) * (1d - tx)
                        + SupportAt(x1, z0) * tx;
                    var bottom = SupportAt(x0, z1) * (1d - tx)
                        + SupportAt(x1, z1) * tx;
                    var support = top * (1d - tz) + bottom * tz;
                    var slope = EdenMaterialResponse.NativeSlopeAt(
                        _summitHeights, Side, i, j, grid.Spacing);

                    // Gentle interiors are protected; shoulders fade smoothly
                    // to zero preservation as their native slope approaches 22°.
                    var gentle = 1d - Smooth01((slope - 6d) / 16d);
                    var floorSupport = float.IsFinite(_cliffHorizontal[p])
                        ? Smooth01((_cliffDistance[p] - FLOOR_EDGE_METRES) / FLOOR_EDGE_METRES) : 0d;
                    _playableSurface[p] = (float)Math.Max(support * gentle, floorSupport);
                }
            }
        }

        // Steep faces within BOUNDARY_REACH_METRES of a summit or ridge group are
        // protected from cliff retreat and relaxation. _cliffHorizontal is scratch;
        // BuildCliffTerraces rewrites it.
        private void BuildBoundaryMask()
        {
            var grid = Input.Grid;
            var morphology = Input.Input.Input.Input.Morphology;
            var k = morphology.CellSize / grid.Spacing;
            var land = CoastlineConditionedFields.LAND;
            var spacing = grid.Spacing;

            double HighlandAt(int cx, int cz)
            {
                var cellIndex = cz * morphology.Width + cx;
                var cell = morphology.GetCell(cellIndex);
                if (!cell.HasConnectedLand || cell.IsMixed) return 0d;
                return _summitRegions.GroupAt(cellIndex) != 0
                    || cell.Kind == TerrainMorphology.Landform.RidgeOrSummit ? 1d : 0d;
            }

            for (var j = 0; j < Side; j++)
            {
                if ((j & 31) == 0) _guard.Check("EDEN boundary sources");
                var z = Math.Clamp((Z + j) / (double)k - .5d, 0d, morphology.Depth - 1d);
                var z0 = (int)z;
                var z1 = Math.Min(z0 + 1, morphology.Depth - 1);
                var tz = z - z0;
                for (var i = 0; i < Side; i++)
                {
                    var x = Math.Clamp((X + i) / (double)k - .5d, 0d, morphology.Width - 1d);
                    var x0 = (int)x;
                    var x1 = Math.Min(x0 + 1, morphology.Width - 1);
                    var tx = x - x0;
                    var top = HighlandAt(x0, z0) * (1d - tx) + HighlandAt(x1, z0) * tx;
                    var bottom = HighlandAt(x0, z1) * (1d - tx) + HighlandAt(x1, z1) * tx;
                    _cliffHorizontal[j * Side + i] = top * (1d - tz) + bottom * tz >= .5d
                        ? 0f : float.PositiveInfinity;
                }
            }
            ChamferSweeps(_cliffHorizontal, false);
            BuildBoundaryScarps();

            for (var j = 0; j < Side; j++)
            {
                if ((j & 31) == 0) _guard.Check("EDEN boundary mask");
                for (var i = 0; i < Side; i++)
                {
                    var p = j * Side + i;
                    _boundaryProtection[p] = 0f;
                    if (_types[p] != land || _mobility[p] <= 0f) continue;
                    var slope = EdenMaterialResponse.NativeSlopeAt(_summitHeights, Side, i, j, spacing);
                    var near = 1d - Smooth01(_cliffHorizontal[p] / BOUNDARY_REACH_METRES);
                    var steep = Smooth01((slope - BOUNDARY_SLOPE_START_DEGREES) / BOUNDARY_SLOPE_RANGE_DEGREES);
                    _boundaryProtection[p] = (float)(near * steep * (1d - _playableSurface[p]));
                }
            }
        }

        // Lowers a narrow band just outside steep highland flanks into a scarp.
        // _cliffDistance is scratch holding the unmodified heights for slope
        // measurement; BuildCliffTerraces rewrites it.
        private void BuildBoundaryScarps()
        {
            var grid = Input.Grid;
            var spacing = grid.Spacing;
            var land = CoastlineConditionedFields.LAND;
            var n = Side * Side;
            Array.Copy(_summitHeights, _cliffDistance, n);
            ScarpCutVolume = 0d;
            for (var j = 0; j < Side; j++)
            {
                if ((j & 31) == 0) _guard.Check("EDEN boundary scarps");
                for (var i = 0; i < Side; i++)
                {
                    var p = j * Side + i;
                    var d = _cliffHorizontal[p];
                    if (_types[p] != land || _mobility[p] <= 0f
                        || !(d > 0f && d < SCARP_RUN_METRES + SCARP_APRON_METRES)) continue;
                    var slope = EdenMaterialResponse.NativeSlopeAt(_cliffDistance, Side, i, j, spacing);
                    var steep = Smooth01((slope - SCARP_START_SLOPE_DEGREES)
                        / (SCARP_FULL_SLOPE_DEGREES - SCARP_START_SLOPE_DEGREES));
                    var profile = d <= SCARP_RUN_METRES ? Smooth01(d / SCARP_RUN_METRES)
                        : 1d - Smooth01((d - SCARP_RUN_METRES) / SCARP_APRON_METRES);
                    var cut = SCARP_HEIGHT_METRES * profile * steep * (1d - _playableSurface[p]) * _mobility[p];
                    if (cut <= 0d) continue;
                    _summitHeights[p] -= (float)cut;
                    _lower[p] = (float)Math.Min(_lower[p],
                        _summitHeights[p] - Applied.MaximumLowering * _mobility[p]);
                    ScarpCutVolume += cut * spacing * (double)spacing;
                }
            }
        }

        // Two-sweep 8-neighbour chamfer distance. When restricted, only samples with
        // a nonzero _cliffDistance (gentle ground) receive or pass on distance.
        private void ChamferSweeps(float[] d, bool restrictToGentle)
        {
            var spacing = (float)Input.Grid.Spacing;
            var diagonal = (float)(spacing * Math.Sqrt(2d));
            void Relax(int p, int q, float length)
            {
                var value = d[q] + length;
                if (value < d[p]) d[p] = value;
            }
            for (var z = 0; z < Side; z++)
            {
                if ((z & 31) == 0) _guard.Check("EDEN native floor distance");
                for (var x = 0; x < Side; x++)
                {
                    var p = z * Side + x;
                    if (restrictToGentle && _cliffDistance[p] == 0f) continue;
                    if (x > 0) Relax(p, p - 1, spacing);
                    if (z > 0)
                    {
                        Relax(p, p - Side, spacing);
                        if (x > 0) Relax(p, p - Side - 1, diagonal);
                        if (x + 1 < Side) Relax(p, p - Side + 1, diagonal);
                    }
                }
            }
            for (var z = Side - 1; z >= 0; z--)
            {
                if ((z & 31) == 0) _guard.Check("EDEN native floor distance");
                for (var x = Side - 1; x >= 0; x--)
                {
                    var p = z * Side + x;
                    if (restrictToGentle && _cliffDistance[p] == 0f) continue;
                    if (x + 1 < Side) Relax(p, p + 1, spacing);
                    if (z + 1 < Side)
                    {
                        Relax(p, p + Side, spacing);
                        if (x + 1 < Side) Relax(p, p + Side + 1, diagonal);
                        if (x > 0) Relax(p, p + Side - 1, diagonal);
                    }
                }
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
                    var response = CLIFF_RESPONSE_FLOOR + (1d - CLIFF_RESPONSE_FLOOR) * susceptibility;
                    var candidate = h + (blurred - h)
                        * influence * response
                        * (1d - CLIFF_PLAYABLE_REDUCTION * _playableSurface[p])
                        * (1d - _boundaryProtection[p]);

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

        private sealed class SummitRegions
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

            internal SummitRegions(ValleyExpansionPotential expansion, ErosionMemoryGuard guard)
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
                    if ((z & 31) == 0) guard.Check("EDEN highland connectivity");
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
                        | ValleyExpansionPotential.Protection.Upland)) != 0;
                    _groups[id] = g;
                }

                for (var z = 0; z < depth; z++)
                {
                    if ((z & 31) == 0) guard.Check("EDEN highland escarpments");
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
                if ((flags & (ValleyExpansionPotential.Protection.Drainage
                    | ValleyExpansionPotential.Protection.Shoreline)) != 0) return false;
                var position = _expansion.Input.ValleyPositionAt(i);
                return (flags & (ValleyExpansionPotential.Protection.Ridge
                    | ValleyExpansionPotential.Protection.Upland)) != 0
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

        private void BuildMountainSummits()
        {
            var grid = Input.Grid;
            var spacing = grid.Spacing;
            var morphology = Input.Input.Input.Input.Morphology;
            var k = morphology.CellSize / spacing;
            var land = CoastlineConditionedFields.LAND;
            var n = checked(Side * Side);
            Array.Copy(_baseline, _summitHeights, n);
            Array.Clear(_summitDelta, 0, n);
            SummitCutVolume = SummitFillVolume = 0d;

            var fieldWidth = morphology.Width;
            var fieldDepth = morphology.Depth;
            for (var z = 0; z < Side; z++)
            {
                if ((z & 31) == 0) _guard.Check("EDEN summit sampling");
                for (var x = 0; x < Side; x++)
                {
                    var p = z * Side + x;
                    if (_types[p] != land || _mobility[p] == 0f) continue;
                    var fx = Math.Clamp((X + x) / (double)k - .5d, 0d, fieldWidth - 1d);
                    var fz = Math.Clamp((Z + z) / (double)k - .5d, 0d, fieldDepth - 1d);
                    var x0 = (int)Math.Floor(fx);
                    var z0 = (int)Math.Floor(fz);
                    var x1 = Math.Min(x0 + 1, fieldWidth - 1);
                    var z1 = Math.Min(z0 + 1, fieldDepth - 1);
                    var tx = fx - x0;
                    var tz = fz - z0;
                    var top = _summitField[z0 * fieldWidth + x0] * (1d - tx)
                        + _summitField[z0 * fieldWidth + x1] * tx;
                    var bottom = _summitField[z1 * fieldWidth + x0] * (1d - tx)
                        + _summitField[z1 * fieldWidth + x1] * tx;
                    var requested = top * (1d - tz) + bottom * tz;
                    var h = _baseline[p];
                    var budget = MAX_CLIFF_RESHAPE_METRES * _mobility[p];
                    _summitHeights[p] = (float)Math.Clamp(h + requested, h - budget, h + budget);
                }
            }

            // Publish only the bounded displacement and rebuild the
            // original summit envelope and volume statistics from it.
            for (var p = 0; p < n; p++)
            {
                var value = _summitHeights[p];
                _summitDelta[p] = value - _baseline[p];
                if (_summitDelta[p] == 0f) continue;

                var change = (double)_summitDelta[p];
                if (change < 0d)
                    SummitCutVolume -= change * spacing * (double)spacing;
                else
                    SummitFillVolume += change * spacing * (double)spacing;

                _lower[p] = (float)Math.Min(_lower[p],
                    value - Applied.MaximumLowering * _mobility[p]);
                _upper[p] = (float)Math.Max(_upper[p],
                    value + Applied.MaximumRaising * _mobility[p]);
                if (!float.IsFinite(_lower[p]) || !float.IsFinite(_upper[p]))
                    throw new InvalidOperationException(
                        "Invalid bounded EDEN summit limits.");
            }
        }

        // World-level summit displacement on the morphology grid: receivers and
        // donors, balanced per group, then Gaussian smoothed. Windows only sample it.
        private void BuildSummitField()
        {
            var grid = Input.Grid;
            var sea = grid.Input.Input.Input.Applied.Sea;
            var morphology = Input.Input.Input.Input.Morphology;
            var width = morphology.Width;
            var depth = morphology.Depth;
            var count = checked(width * depth);
            var cellSize = (float)morphology.CellSize;
            var diagonal = (float)(cellSize * Math.Sqrt(2d));
            _summitField = new float[count];
            var dist = new float[count];
            var owner = new int[count];
            var scratch = new float[count];
            _guard.Check("EDEN summit field workspace");

            double Altitude(float height) => SUMMIT_LOWLAND_MULTIPLIER
                + (1d - SUMMIT_LOWLAND_MULTIPLIER) * Smooth01(
                    (height - sea - SUMMIT_ALTITUDE_START_METRES)
                    / (SUMMIT_ALTITUDE_FULL_METRES - SUMMIT_ALTITUDE_START_METRES));

            for (var z = 0; z < depth; z++)
            {
                if ((z & 31) == 0) _guard.Check("EDEN summit receivers");
                for (var x = 0; x < width; x++)
                {
                    var i = z * width + x;
                    var group = _summitRegions.GroupAt(i);
                    if (group != 0)
                    {
                        _summitField[i] = (float)(SUMMIT_MAX_UPLIFT_METRES
                            * _summitRegions.ReceiverWeight(i)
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
                if ((z & 31) == 0) _guard.Check("EDEN summit nearest group");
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
                if ((z & 31) == 0) _guard.Check("EDEN summit nearest group");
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
                if ((z & 31) == 0) _guard.Check("EDEN summit donors");
                for (var x = 0; x < width; x++)
                {
                    var i = z * width + x;
                    var cell = morphology.GetCell(i);
                    if (_summitRegions.GroupAt(i) != 0 || !cell.HasConnectedLand || cell.IsMixed
                        || owner[i] == 0 || dist[i] >= SUMMIT_DONOR_RADIUS_METRES) continue;
                    var gate = Smooth01((cell.SlopeDegrees
                        - (SUMMIT_DONOR_SLOPE_DEGREES - SUMMIT_DONOR_SLOPE_BAND_DEGREES))
                        / SUMMIT_DONOR_SLOPE_BAND_DEGREES);
                    if (gate == 0d) continue;
                    var wx = grid.MinX + (x + .5d) * cellSize;
                    var wz = grid.MinZ + (z + .5d) * cellSize;
                    if (!_geology.TrySampleAt(wx, cell.MeanHeight, wz, out var sample))
                        throw new InvalidOperationException(
                            "Saved geology does not cover movable EDEN terrain.");
                    var rock = sample.Material;
                    var response = Math.Clamp(.50d + .30d * (1d - rock.Competence)
                        + .10d * rock.Weathering + .10d * rock.Fracture, 0d, 1d);
                    _summitField[i] = (float)(-SUMMIT_MAX_CUT_METRES * response * gate
                        * Altitude(cell.MeanHeight)
                        * (1d - Smooth01(dist[i] / SUMMIT_DONOR_RADIUS_METRES)));
                }
            }

            var totals = new Dictionary<int, (double P, double N)>();
            for (var i = 0; i < count; i++)
            {
                if (owner[i] == 0 || _summitField[i] == 0f) continue;
                totals.TryGetValue(owner[i], out var total);
                if (_summitField[i] > 0f) total.P += _summitField[i];
                else total.N -= _summitField[i];
                totals[owner[i]] = total;
            }
            for (var i = 0; i < count; i++)
            {
                if (owner[i] == 0 || _summitField[i] == 0f) continue;
                var (p, nn) = totals[owner[i]];
                var upliftVolume = Math.Min(p, SUMMIT_NET_UPLIFT_RATIO * nn);
                var cutVolume = Math.Min(nn, upliftVolume);
                _summitField[i] = (float)(_summitField[i] * (_summitField[i] > 0f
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
                if ((z & 31) == 0) _guard.Check("EDEN summit smoothing");
                for (var x = 0; x < width; x++)
                {
                    double sum = 0d;
                    for (var j = -radius; j <= radius; j++)
                        sum += weights[j + radius] * _summitField[z * width + Math.Clamp(x + j, 0, width - 1)];
                    scratch[z * width + x] = (float)sum;
                }
            }
            for (var z = 0; z < depth; z++)
            {
                if ((z & 31) == 0) _guard.Check("EDEN summit smoothing");
                for (var x = 0; x < width; x++)
                {
                    double sum = 0d;
                    for (var j = -radius; j <= radius; j++)
                        sum += weights[j + radius] * scratch[Math.Clamp(z + j, 0, depth - 1) * width + x];
                    _summitField[z * width + x] = (float)sum;
                }
            }
            dist = null; owner = null; scratch = null;
            for (var i = 0; i < count; i++)
                if (!float.IsFinite(_summitField[i]))
                    throw new InvalidOperationException("Nonfinite EDEN summit field.");
        }

        private void BuildBenchProtection()
        {
            var land = CoastlineConditionedFields.LAND;
            var spacing = Input.Grid.Spacing;
            var axis = spacing / BENCH_COLLAR_METRES;
            var diagonal = (float)(spacing * Math.Sqrt(2d) / BENCH_COLLAR_METRES);
            for (var p = 0; p < _benchProtection.Length; p++)
                _benchProtection[p] = _types[p] == land && _mobility[p] > 0f ? _playableSurface[p] : 0f;

            for (var z = 0; z < Side; z++)
            {
                if ((z & 31) == 0) _guard.Check("EDEN bench protection");
                for (var x = 0; x < Side; x++)
                {
                    var p = z * Side + x;
                    if (_types[p] != land || _mobility[p] <= 0f) continue;
                    var v = _benchProtection[p];
                    if (x > 0) v = BenchSpread(v, p - 1, axis);
                    if (z > 0)
                    {
                        v = BenchSpread(v, p - Side, axis);
                        if (x > 0) v = BenchSpread(v, p - Side - 1, diagonal);
                        if (x + 1 < Side) v = BenchSpread(v, p - Side + 1, diagonal);
                    }
                    _benchProtection[p] = v;
                }
            }
            for (var z = Side - 1; z >= 0; z--)
            {
                if ((z & 31) == 0) _guard.Check("EDEN bench protection");
                for (var x = Side - 1; x >= 0; x--)
                {
                    var p = z * Side + x;
                    if (_types[p] != land || _mobility[p] <= 0f) continue;
                    var v = _benchProtection[p];
                    if (x + 1 < Side) v = BenchSpread(v, p + 1, axis);
                    if (z + 1 < Side)
                    {
                        v = BenchSpread(v, p + Side, axis);
                        if (x + 1 < Side) v = BenchSpread(v, p + Side + 1, diagonal);
                        if (x > 0) v = BenchSpread(v, p + Side - 1, diagonal);
                    }
                    _benchProtection[p] = v;
                }
            }

            for (var p = 0; p < _benchProtection.Length; p++)
            {
                if (_mobility[p] <= 0f || _benchProtection[p] <= 0f) continue;
                var room = 1d - BENCH_BOUND_REDUCTION * _benchProtection[p];
                double centre = _cliffHeights[p];
                _lower[p] = (float)(centre - (centre - _lower[p]) * room);
                _upper[p] = (float)(centre + (_upper[p] - centre) * room);
            }
        }

        private float BenchSpread(float own, int neighbour, float decay)
        {
            if (_types[neighbour] != CoastlineConditionedFields.LAND || _mobility[neighbour] <= 0f) return own;
            return Math.Max(own, _benchProtection[neighbour] - decay);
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
                    // Existing geological and climate differences remain authoritative.
                    // This reduces erosion of broad gameplay surfaces without freezing them.
                    var keepErosion = 1d - BENCH_EROSION_REDUCTION * _benchProtection[p];
                    var keepRelaxation = 1d - BENCH_RELAXATION_REDUCTION * _benchProtection[p];
                    var riserSlope = EdenMaterialResponse.NativeSlopeAt(_cliffHeights, Side, i, j, grid.Spacing);
                    // Summit uplift is created BEFORE EDEN, so its exposed slopes
                    // need stronger hydraulic weathering and less peak sharpening.
                    // This never turns a zero material response into a nonzero one.
                    var summitExposure = Smooth01(Math.Clamp(
                        _summitDelta[p] / SUMMIT_HYDRAULIC_RAMP_METRES, 0d, 1d));
                    var hydraulicMultiplier = 1d
                        + SUMMIT_HYDRAULIC_BONUS * summitExposure;
                    var cliffInfluence = Applied.TerraceStrength > 0f
                        && float.IsFinite(_cliffDistance[p])
                        ? Smooth01((CLIFF_RADIUS_METRES - _cliffDistance[p])
                            / CLIFF_RADIUS_METRES)
                        : 0d;
                    var sharpenKeep = 1d - Math.Max(summitExposure,
                        .75d * cliffInfluence);
                    _hydraulicResponse[p] = (float)(Math.Clamp(
                        s.Hydraulic * hydraulicMultiplier, 0d, 1d) * keepErosion);
                    _windResponse[p] = (float)(s.Wind * keepErosion);
                    var keepTerrace = 1d - BENCH_TERRACE_REDUCTION * _benchProtection[p];
                    var keepBoundary = 1d - _boundaryProtection[p];
                    _terraceResponse[p] = (float)(s.Terrace * keepTerrace * keepBoundary
                        * Smooth01((riserSlope - RISER_RELAX_START_DEGREES) / RISER_RELAX_RANGE_DEGREES));
                    _smoothResponse[p] = (float)(s.Smooth * keepRelaxation * keepBoundary);
                    _sharpenResponse[p] = (float)(s.Sharpen * sharpenKeep);
                    _terraceTargets[p] = _cliffHeights[p];
                    if (_surfaceAware)
                    {
                        _regolithThickness[p] = sample.Thickness;
                        _soilHydraulic[p] = (float)(Math.Clamp(
                            sample.Hydraulic * hydraulicMultiplier, 0d, 1d) * keepErosion);
                        _soilWind[p] = (float)(sample.Wind * keepErosion);
                        _soilSmooth[p] = (float)(sample.Smooth * keepRelaxation);
                    }

                    if (_hydraulicResponse[p] > 0f
                        || _surfaceAware && _soilHydraulic[p] > 0f)
                        _activeResponses |= HYDRAULIC_ACTIVE;
                    if (_windResponse[p] > 0f
                        || _surfaceAware && _soilWind[p] > 0f)
                        _activeResponses |= WIND_ACTIVE;
                    if (_terraceResponse[p] > 0f) _activeResponses |= TERRACE_ACTIVE;
                    if (_smoothResponse[p] > 0f
                        || _surfaceAware && _soilSmooth[p] > 0f)
                        _activeResponses |= SMOOTH_ACTIVE;
                    if (_sharpenResponse[p] > 0f) _activeResponses |= SHARPEN_ACTIVE;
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

        private void PrepareMarine(EdenErosionSequence.Pass pass)
        {
            var grid = Input.Grid;
            var sea = grid.Input.Input.Input.Applied.Sea;
            var ocean = CoastlineConditionedFields.OCEAN;
            _res = Side; _work = pass.Repetitions; _done = 0;
            Array.Copy(_native, _previousPass, Side * Side);
            for (var z = 0; z < Side; z++) for (var x = 0; x < Side; x++)
            {
                var p = z * Side + x;
                var h = _native[p];
                if (!float.IsFinite(h)) throw new InvalidOperationException("Invalid marine height.");
                var initial = (h - _heightOrigin) / _heightScale;
                var active = _types[p] == ocean && h <= sea - .05f
                    && x >= 2 && z >= 2 && x + 2 < Side && z + 2 < Side
                    && _types[p - 1] == ocean && _types[p + 1] == ocean
                    && _types[p - Side] == ocean && _types[p + Side] == ocean;
                _initial[p] = initial;
                if (!active)
                {
                    _rules[p] = new Vector4(initial, initial, 0f, initial);
                    _response[p] = Vector2.zero;
                    continue;
                }
                var lo = _baseline[p] - MAX_MARINE_DISPLACEMENT_METRES;
                var hi = Math.Min(_baseline[p] + MAX_MARINE_DISPLACEMENT_METRES, sea - .05f);
                if (!float.IsFinite(lo) || !float.IsFinite(hi) || lo > h || hi < h)
                    throw new InvalidOperationException("Invalid marine bounds.");
                var worldX = grid.MinX + (X + x) * (double)grid.Spacing;
                var worldZ = grid.MinZ + (Z + z) * (double)grid.Spacing;
                if (!_geology.TrySampleAt(worldX, h, worldZ, out var rock))
                    throw new InvalidOperationException("Saved geology does not cover the marine bed.");
                var erodibility = CoastlineProfiles.CoastalSusceptibility(rock);
                var wave = (float)Math.Exp(-Math.Max(0d, (double)sea - h) / 30d);
                _rules[p] = new Vector4((lo - _heightOrigin) / _heightScale,
                    (hi - _heightOrigin) / _heightScale, 1f, initial);
                _response[p] = new Vector2(erodibility, wave);
            }
            _heightA.SetData(_initial, 0, 0, Side * Side);
            _ruleBuffer.SetData(_rules, 0, 0, Side * Side);
            _responseBuffer.SetData(_response, 0, 0, Side * Side);
            _current = _heightA; _next = _heightB;
            _shader.SetInt("_Width", Side); _shader.SetInt("_Depth", Side); _shader.SetInt("_Count", Side * Side);
            _shader.SetFloat("_Spacing", grid.Spacing); _shader.SetFloat("_HeightScale", _heightScale);
            _shader.SetFloat("_HeightOrigin", _heightOrigin); _shader.SetFloat("_MarineStrength", Applied.MarineStrength);
            _guard.Check("after marine upload");
            _phase = Phase.Dispatch;
        }

        private void Prepare()
        {
            var pass = _passes[_passIndex];
            if (pass.Operation == EdenErosionSequence.Kernel.Marine)
            {
                if (Applied.MarineStrength == 0f)
                {
                    _passIndex++;
                    _res = _work = _done = 0;
                    _phase = _passIndex == _passes.Length ? Phase.Complete : Phase.PreparePass;
                    return;
                }
                PrepareMarine(pass);
                return;
            }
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
                    if (terrace)
                    {
                        // Terrace passes use the native grid. Relax toward the current
                        // same-land surface without any predefined elevation levels.
                        var sum = 4d * _native[p];
                        var weight = 4d;
                        if (mobility > 0f)
                        {
                            if (i > 0 && _types[p - 1] == CoastlineConditionedFields.LAND
                                && _mobility[p - 1] > 0f)
                            {
                                sum += _native[p - 1];
                                weight++;
                            }
                            if (i + 1 < Side
                                && _types[p + 1] == CoastlineConditionedFields.LAND
                                && _mobility[p + 1] > 0f)
                            {
                                sum += _native[p + 1];
                                weight++;
                            }
                            if (j > 0 && _types[p - Side] == CoastlineConditionedFields.LAND
                                && _mobility[p - Side] > 0f)
                            {
                                sum += _native[p - Side];
                                weight++;
                            }
                            if (j + 1 < Side
                                && _types[p + Side] == CoastlineConditionedFields.LAND
                                && _mobility[p + Side] > 0f)
                            {
                                sum += _native[p + Side];
                                weight++;
                            }
                        }
                        _terraceTargets[p] = (float)(sum / weight);
                    }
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

        private void DispatchMarine()
        {
            var groups = (Side + 7) / 8;
            _shader.SetBuffer(_marineFluxKernel, "_Height", _current);
            _shader.SetBuffer(_marineFluxKernel, "_Rules", _ruleBuffer);
            _shader.SetBuffer(_marineFluxKernel, "_Response", _responseBuffer);
            _shader.SetBuffer(_marineFluxKernel, "_MarineFlux", _marineFluxBuffer);
            _shader.Dispatch(_marineFluxKernel, groups, groups, 1);
            _shader.SetBuffer(_marineApplyKernel, "_Height", _current);
            _shader.SetBuffer(_marineApplyKernel, "_Rules", _ruleBuffer);
            _shader.SetBuffer(_marineApplyKernel, "_MarineFlux", _marineFluxBuffer);
            _shader.SetBuffer(_marineApplyKernel, "_Next", _next);
            _outstanding = _next;
            _shader.Dispatch(_marineApplyKernel, groups, groups, 1);
            _done++;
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
                if (pass.Operation == EdenErosionSequence.Kernel.Marine) DispatchMarine();
                else if (particle)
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
            if (_passes[_passIndex].Operation == EdenErosionSequence.Kernel.Marine)
            {
                var sea = Input.Grid.Input.Input.Input.Applied.Sea;
                double net = 0d, absolute = 0d, magnitude = 1d;
                for (var p = 0; p < Side * Side; p++)
                {
                    if (_rules[p].z == 0f) { _native[p] = _previousPass[p]; continue; }
                    var change = (double)_values[p] - _initial[p];
                    net += change;
                    absolute += Math.Abs(change);
                    magnitude = Math.Max(magnitude, Math.Max(Math.Abs(_values[p]), Math.Abs(_initial[p])));
                    if (_values[p] == _initial[p]) { _native[p] = _previousPass[p]; continue; }
                    var candidate = (float)((double)_previousPass[p] + ((double)_values[p] - _initial[p]) * _heightScale);
                    var lower = _baseline[p] - MAX_MARINE_DISPLACEMENT_METRES;
                    var upper = Math.Min(_baseline[p] + MAX_MARINE_DISPLACEMENT_METRES, sea - .05f);
                    _native[p] = Mathf.Clamp(candidate, lower, upper);
                }
                var tolerance = absolute * 1e-5d + n * 1.1920928955078125e-7d * magnitude * 8d;
                if (Math.Abs(net) > tolerance)
                    throw new InvalidOperationException("Marine GPU transfer did not conserve seabed height.");
                _guard.Check("after marine projection");
                _passIndex++;
                _phase = _passIndex == _passes.Length ? Phase.Complete : Phase.PreparePass;
                return;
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

        private void SuppressNarrowRockSpikes()
        {
            var grid = Input.Grid;
            var radius = Math.Max(1, (int)Math.Ceiling(
                ROCK_SPIKE_PROBE_METRES / grid.Spacing));
            var land = CoastlineConditionedFields.LAND;

            // Immutable final GPU result: a corrected neighbor must never affect
            // the next sample's decision or make results traversal-order-dependent.
            Array.Copy(_native, _cliffHorizontal, _native.Length);

            for (var z = radius; z < Side - radius; z++)
            {
                if ((z & 31) == 0) _guard.Check("EDEN rock spike suppression");
                for (var x = radius; x < Side - radius; x++)
                {
                    var p = z * Side + x;
                    if (_types[p] != land || _mobility[p] == 0f) continue;

                    var west = p - radius;
                    var east = p + radius;
                    var north = p - radius * Side;
                    var south = p + radius * Side;
                    var northWest = north - radius;
                    var northEast = north + radius;
                    var southWest = south - radius;
                    var southEast = south + radius;

                    // Do not sample across water, fixed geometry or the window edge.
                    if (_types[west] != land || _mobility[west] == 0f
                        || _types[east] != land || _mobility[east] == 0f
                        || _types[north] != land || _mobility[north] == 0f
                        || _types[south] != land || _mobility[south] == 0f
                        || _types[northWest] != land || _mobility[northWest] == 0f
                        || _types[northEast] != land || _mobility[northEast] == 0f
                        || _types[southWest] != land || _mobility[southWest] == 0f
                        || _types[southEast] != land || _mobility[southEast] == 0f)
                        continue;

                    // Opposite pairs reproduce an ordinary linear slope at the
                    // center. The largest of four paired supports preserves a ridge
                    // or cliff with an aligned, laterally supported high crest.
                    var support = Math.Max(
                        Math.Max(
                            .5d * (_cliffHorizontal[west] + _cliffHorizontal[east]),
                            .5d * (_cliffHorizontal[north] + _cliffHorizontal[south])),
                        Math.Max(
                            .5d * (_cliffHorizontal[northWest] + _cliffHorizontal[southEast]),
                            .5d * (_cliffHorizontal[northEast] + _cliffHorizontal[southWest])));

                    var height = _cliffHorizontal[p];
                    if (height <= support + SANDSTONE_SPIKE_PROMINENCE_METRES)
                        continue;

                    var worldX = grid.MinX + (X + x) * (double)grid.Spacing;
                    var worldZ = grid.MinZ + (Z + z) * (double)grid.Spacing;
                    if (!_geology.TrySampleAt(worldX, height, worldZ, out var sample))
                        throw new InvalidOperationException(
                            "Saved geology does not cover movable EDEN terrain.");

                    var formation = _geology.Document.GetFormation(sample.FormationID);
                    var allowedProminence = formation.Name switch
                    {
                        "Sandstone-shale sequence" => SANDSTONE_SPIKE_PROMINENCE_METRES,
                        "Volcanic sequence" => VOLCANIC_SPIKE_PROMINENCE_METRES,
                        _ => 0f
                    };
                    if (allowedProminence == 0f
                        || height <= support + allowedProminence)
                        continue;

                    // A downward-only final correction, bounded by the existing
                    // node-specific EDEN lower/upper limits.
                    var target = Math.Min((double)height, support + allowedProminence);
                    _native[p] = (float)Math.Clamp(target, _lower[p], _upper[p]);
                }
            }
        }

        internal void CopyResult(float[] destination)
        {
            if (_disposed || _phase != Phase.Complete || _diagnostic) throw new InvalidOperationException("EDEN result is unavailable.");
            if (destination == null || destination.Length < _native.Length)
                throw new ArgumentException("Insufficient EDEN result storage.", nameof(destination));
            SuppressNarrowRockSpikes();
            var sea = Input.Grid.Input.Input.Input.Applied.Sea;
            for (var i = 0; i < _native.Length; i++)
            {
                var delta = (double)_native[i] - _baseline[i];
                if (_mobility[i] == 0f && (_types[i] != CoastlineConditionedFields.OCEAN || Applied.MarineStrength == 0f))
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
                if (_types[i] == CoastlineConditionedFields.OCEAN && _native[i] != _baseline[i])
                {
                    var magnitude = Math.Max(Math.Abs(_native[i]), Math.Abs(_baseline[i]));
                    var ulp = Math.Max(float.Epsilon, (double)BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(magnitude) + 1) - magnitude);
                    if (Math.Abs(delta) > MAX_MARINE_DISPLACEMENT_METRES + ulp || _native[i] > sea - .05f + ulp)
                        throw new InvalidOperationException("Marine erosion exceeds ocean bounds.");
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
            Release(ref _marineFluxBuffer);
            Release(ref _surfaceResponseBuffer);
            _outstanding = _current = _next = null; _baseline = _native = _previousPass = _lower = _upper = _mobility = _initial = _values = _sync = null;
            _types = _hashScratch = _readScratch = _firstHash = null;
            _rules = null; _starts = null; _intSync = null;
            _response = null; _hydraulicResponse = _windResponse = _terraceResponse = _smoothResponse = _sharpenResponse = _terraceTargets = null;
            _terraceInfluence = null;
            _playableSurface = _benchProtection = _boundaryProtection = null;
            _surfaceResponse = null;
            _regolithThickness = _soilHydraulic = _soilWind = _soilSmooth = null;
            _cachedResponses = _nextResponses = null; _cachedValid = _nextValid = null;
            _cliffHorizontal = _cliffHeights = _cliffDistance = null;
            _summitDelta = null;
            _summitHeights = null;
            _summitField = null;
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
