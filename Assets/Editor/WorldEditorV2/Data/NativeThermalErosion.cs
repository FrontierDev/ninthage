using System;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    internal sealed class NativeThermalErosion : IDisposable
    {
        internal readonly struct Settings
        {
            internal readonly int Iterations;
            internal readonly float Strength, TalusAngle, MaximumLowering, MaximumRaising;
            internal Settings(int iterations, float strength, float talusAngle,
                float maximumLowering, float maximumRaising)
            {
                if (iterations < 8 || iterations > 64
                    || !float.IsFinite(strength) || strength < 0f || strength > 1f
                    || !float.IsFinite(talusAngle) || talusAngle < 15f || talusAngle > 60f
                    || !float.IsFinite(maximumLowering) || maximumLowering < 0f || maximumLowering > 32f
                    || !float.IsFinite(maximumRaising) || maximumRaising < 0f || maximumRaising > 32f)
                    throw new ArgumentOutOfRangeException(nameof(iterations), "Invalid thermal erosion settings.");
                Iterations = iterations; Strength = strength; TalusAngle = talusAngle;
                MaximumLowering = maximumLowering; MaximumRaising = maximumRaising;
            }
            internal static Settings Default => new(32, .5f, 35f, 8f, 8f);
            internal bool IsIdentity => Strength == 0f || MaximumLowering == 0f || MaximumRaising == 0f;
        }

        internal struct CoreMetrics
        {
            internal long Land, Changed, Movable;
            internal double AbsoluteChange, MaxLowering, MaxRaising, Removed, Added;
        }

        private readonly WorldHydraulicErosion _input;
        private readonly Settings _settings;
        private readonly HydraulicMemoryGuard _guard;
        private readonly ComputeShader _shader;
        private readonly int _relaxKernel;
        private float[] _source, _cellMobility, _values, _sync;
        private double[] _datums;
        private byte[] _classes, _frozen, _io;
        private Vector4[] _rules;
        private ComputeBuffer _baseBuffer, _ruleBuffer, _stateA, _stateB;
        private ComputeBuffer _current, _next, _outstanding;
        private int _x, _z, _width, _depth, _px, _pz, _w, _d, _n, _iterations;
        private bool _active, _disposed;
        internal bool SynchronizationFailed { get; private set; }
        internal int CreatedBuffers { get; private set; }
        internal long GpuBytes { get; private set; }

        internal static void WorkspaceDimensions(WorldHydraulicErosion input, Settings settings,
            out int capacity, out int cells)
        {
            var g = input.Grid;
            var m = input.Input.Input.Input.Input.Morphology;
            var k = TerrainMorphology.CELL_SIZE / g.Spacing;
            var halo = settings.IsIdentity ? 0 : settings.Iterations + 1;
            var mw = Math.Min(g.Width, 512 + 2 * halo);
            var md = Math.Min(g.Depth, 512 + 2 * halo);
            capacity = checked(mw * md);
            cells = checked(Math.Min(m.Width, (mw + k - 1) / k + 5)
                * Math.Min(m.Depth, (md + k - 1) / k + 5));
        }
        internal static void EstimateWorkspace(WorldHydraulicErosion input, Settings settings,
            out long totalBytes, out long gpuBytes)
        {
            WorkspaceDimensions(input, settings, out var capacity, out var cells);
            var g = input.Grid;
            gpuBytes = settings.IsIdentity ? 0L : 28L * capacity;
            var cpu = checked((settings.IsIdentity ? 5L : 26L) * capacity
                + (settings.IsIdentity ? 0L : 12L * cells) + 4096L
                + 9L * 512 * 512 + 9L * 1024 * 1024
                + 13L * g.PreviewWidth * g.PreviewDepth
                + 4L * (g.PreviewWidth + (long)g.PreviewDepth)
                + 2 * HydraulicMemoryGuard.MIB);
            totalBytes = checked(cpu + gpuBytes);
        }

        internal NativeThermalErosion(WorldHydraulicErosion input, Settings settings, HydraulicMemoryGuard guard)
        {
            _input = input ?? throw new ArgumentNullException(nameof(input));
            _settings = new Settings(settings.Iterations, settings.Strength, settings.TalusAngle, settings.MaximumLowering, settings.MaximumRaising);
            _guard = guard ?? throw new ArgumentNullException(nameof(guard));
            if (!_settings.IsIdentity)
            {
                if (!SystemInfo.supportsComputeShaders) throw new InvalidOperationException("Thermal erosion requires compute shader support.");
                _shader = AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/Shaders/WorldEditorV2ThermalErosion.compute");
                if (_shader == null || !_shader.HasKernel("Relax")) throw new InvalidOperationException("Thermal erosion shader or kernel is unavailable.");
                _relaxKernel = _shader.FindKernel("Relax"); var supported = _shader.IsSupported(_relaxKernel);
                foreach (var message in ShaderUtil.GetComputeShaderMessages(_shader))
                    if (message.severity == UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error)
                        throw new InvalidOperationException("Thermal erosion shader compilation failed: " + message.message);
                if (!supported) throw new InvalidOperationException("Thermal erosion kernel is unsupported or failed to compile.");
            }
            try
            {
                WorkspaceDimensions(input, _settings, out var capacity, out var cells);
                _source = new float[capacity]; _classes = new byte[capacity]; _io = new byte[ResampledHeightfields.BLOCK_SIZE * sizeof(float)];
                if (!_settings.IsIdentity)
                {
                    _frozen = new byte[capacity]; _rules = new Vector4[capacity]; _values = new float[capacity]; _sync = new float[1];
                    _cellMobility = new float[cells]; _datums = new double[cells]; _guard.Check("CPU thermal workspace");
                    ComputeBuffer Allocate(int stride)
                    {
                        var b = new ComputeBuffer(capacity, stride, ComputeBufferType.Structured);
                        CreatedBuffers++; GpuBytes += (long)capacity * stride; return b;
                    }
                    _baseBuffer = Allocate(4); _ruleBuffer = Allocate(16); _stateA = Allocate(4); _stateB = Allocate(4);
                }
                _guard.Check("thermal workspace allocated");
            }
            catch
            {
                Dispose();
                if (SynchronizationFailed) SessionState.SetBool("NinthAge.WorldEditorV2.HydraulicSafetyFault", true);
                throw;
            }
        }

        private static double Smooth01(double t) { t = Math.Clamp(t, 0d, 1d); return t * t * (3d - 2d * t); }

        internal void BeginRegion(int x, int z, int width, int depth)
        {
            if (_active || _disposed) throw new InvalidOperationException();
            var grid = _input.Grid;
            if (x < 0 || z < 0 || width <= 0 || depth <= 0 || width > 512 || depth > 512
                || (long)x + width > grid.Width || (long)z + depth > grid.Depth)
                throw new ArgumentOutOfRangeException(nameof(width), "Invalid thermal region.");
            _x = x; _z = z; _width = width; _depth = depth;
            var halo = _settings.IsIdentity ? 0 : _settings.Iterations + 1;
            var px = _px = Math.Max(0, x - halo); var pz = _pz = Math.Max(0, z - halo);
            var w = _w = (int)Math.Min(grid.Width, (long)x + width + halo) - px;
            var d = _d = (int)Math.Min(grid.Depth, (long)z + depth + halo) - pz;
            var n = _n = checked(w * d);
            var source = _source; var classes = _classes;
            grid.ReadRegionInto(px, pz, w, d, source, classes, _io);
            if (!_settings.IsIdentity)
            {
                var proposal = _input.Input.Input; var expansion = proposal.Input; var contours = expansion.Input; var morphology = contours.Morphology;
                var k = TerrainMorphology.CELL_SIZE / grid.Spacing;
                var minX = Math.Max(0, px / k - 2); var minZ = Math.Max(0, pz / k - 2);
                var maxX = Math.Min(morphology.Width - 1, (px + w - 1) / k + 2);
                var maxZ = Math.Min(morphology.Depth - 1, (pz + d - 1) / k + 2);
                var cw = maxX - minX + 1; var cellMobility = _cellMobility; var datums = _datums;
                for (var cz = minZ; cz <= maxZ; cz++)
                {
                    for (var cx = minX; cx <= maxX; cx++)
                    {
                        var i = cz * morphology.Width + cx; var b = morphology.GetCell(i); var protection = expansion.ProtectionAt(i);
                        var fixedFlags = ValleyExpansionPotential.Protection.Drainage | ValleyExpansionPotential.Protection.Ridge | ValleyExpansionPotential.Protection.Shoreline;
                        var fixedBed = !b.HasConnectedLand || b.IsMixed || b.LandUnits == 0 || !float.IsFinite(b.MeanHeight)
                            || b.Kind == TerrainMorphology.Landform.Uncertain || b.Kind == TerrainMorphology.Landform.RidgeOrSummit
                            || b.Kind == TerrainMorphology.Landform.CoastalLowland || (protection & fixedFlags) != 0
                            || proposal.PlannedAt(i) || proposal.WidthBeforeAt(i) || proposal.WidthAfterAt(i)
                            || proposal.CoastalReachAt(i) || contours.Coast.GentleTargetAt(i);
                        var p = (cz - minZ) * cw + cx - minX;
                        cellMobility[p] = fixedBed ? 0f : b.Kind switch
                        {
                            TerrainMorphology.Landform.SteepSlope => 1f, TerrainMorphology.Landform.ValleySide => .65f,
                            TerrainMorphology.Landform.RollingSlope => .35f, TerrainMorphology.Landform.ElevatedBench => .20f,
                            TerrainMorphology.Landform.ValleyLowland => .15f, TerrainMorphology.Landform.Plain => .10f, _ => 0f
                        };
                        datums[p] = proposal.DatumAt(i);
                    }
                }
                int Cell(int cx, int cz) => (cz - minZ) * cw + cx - minX;
                var land = CoastlineConditionedFields.LAND; var frozen = _frozen; Array.Clear(frozen, 0, n);
                void Triangle(int r, int a, int b)
                {
                    var fixedTriangle = classes[r] != land || classes[a] != land || classes[b] != land;
                    if (!fixedTriangle)
                    {
                        var dx = ((double)source[a] - source[r]) / grid.Spacing; var dz = ((double)source[b] - source[r]) / grid.Spacing;
                        fixedTriangle = 100d * Math.Sqrt(dx * dx + dz * dz) <= expansion.GradePercent;
                    }
                    if (fixedTriangle) frozen[r] = frozen[a] = frozen[b] = 1;
                }
                for (var j = 0; j < d - 1; j++)
                {
                    for (var i = 0; i < w - 1; i++)
                    { var a = j * w + i; var b = a + 1; var c = a + w; var e = c + 1; Triangle(a, b, c); Triangle(e, c, b); }
                }
                var rules = _rules;
                for (var j = 0; j < d; j++)
                {
                    for (var i = 0; i < w; i++)
                    {
                        var p = j * w + i; if (!float.IsFinite(source[p])) throw new InvalidOperationException($"Invalid terrain height at ({px + i}, {pz + j}).");
                        if (classes[p] != land) { rules[p] = Vector4.zero; continue; }
                        var gx = px + i; var gz = pz + j; var ox = Math.Min(gx / k, morphology.Width - 1); var oz = Math.Min(gz / k, morphology.Depth - 1);
                        var x0 = gx > 0 && gx % k == 0 ? Math.Min(gx / k - 1, ox) : ox;
                        var z0 = gz > 0 && gz % k == 0 ? Math.Min(gz / k - 1, oz) : oz;
                        double mobility = frozen[p] == 0 ? 1d : 0d; var datum = double.NegativeInfinity;
                        for (var cz = z0; cz <= oz; cz++) for (var cx = x0; cx <= ox; cx++)
                        { var c = Cell(cx, cz); mobility = Math.Min(mobility, cellMobility[c]); datum = Math.Max(datum, datums[c]); }
                        if (mobility > 0d)
                        {
                            var wx = gx * (double)grid.Spacing; var wz = gz * (double)grid.Spacing;
                            for (var cz = Math.Max(0, oz - 2); cz <= Math.Min(morphology.Depth - 1, oz + 2); cz++)
                            for (var cx = Math.Max(0, ox - 2); cx <= Math.Min(morphology.Width - 1, ox + 2); cx++)
                            {
                                if (cellMobility[Cell(cx, cz)] != 0f) continue;
                                var dx = Math.Max(Math.Max(cx * 32d - wx, 0d), wx - (cx + 1d) * 32d);
                                var dz = Math.Max(Math.Max(cz * 32d - wz, 0d), wz - (cz + 1d) * 32d);
                                var distance = Math.Sqrt(dx * dx + dz * dz);
                                if (distance <= 32d) mobility = Math.Min(mobility, Smooth01(distance / 32d));
                            }
                        }
                        var amount = (float)mobility;
                        var lo = (float)Math.Max(-_settings.MaximumLowering * mobility, Math.Min(0d, datum - source[p]));
                        var hi = (float)(_settings.MaximumRaising * mobility);
                        rules[p] = amount == 0f ? Vector4.zero : new Vector4(lo, hi, amount, 0f);
                    }
                }
            }
            _iterations = 0; _active = true;
            if (_settings.IsIdentity) { _iterations = _settings.Iterations; return; }
            Array.Clear(_values, 0, _n);
            _guard.Check("upload thermal core");
            _baseBuffer.SetData(_source, 0, 0, _n);
            _ruleBuffer.SetData(_rules, 0, 0, _n);
            _stateA.SetData(_values, 0, 0, _n);
            _current = _stateA; _next = _stateB;
            _shader.SetInt("_Width", _w); _shader.SetInt("_Depth", _d);
            _shader.SetFloat("_TalusRise", (float)(_input.Grid.Spacing
                * Math.Tan(_settings.TalusAngle * Math.PI / 180d)));
            _shader.SetFloat("_Strength", _settings.Strength);
            _shader.SetBuffer(_relaxKernel, "_Base", _baseBuffer);
            _shader.SetBuffer(_relaxKernel, "_Rules", _ruleBuffer);
            _guard.Check("uploaded thermal core");
        }

        internal bool AdvanceBatch()
        {
            if (!_active || _disposed) throw new InvalidOperationException();
            if (_iterations == _settings.Iterations) return true;
            _guard.Check("before thermal GPU batch");
            var end = Math.Min(_iterations + 8, _settings.Iterations);
            var gx = (_w + 7) / 8; var gz = (_d + 7) / 8;
            while (_iterations < end)
            {
                _shader.SetBuffer(_relaxKernel, "_State", _current);
                _shader.SetBuffer(_relaxKernel, "_Next", _next);
                _outstanding = _next;
                _shader.Dispatch(_relaxKernel, gx, gz, 1);
                (_current, _next) = (_next, _current);
                _iterations++;
            }
            try
            {
                if (_iterations == _settings.Iterations)
                    _current.GetData(_values, 0, 0, _n);
                else
                    _current.GetData(_sync, 0, 0, 1);
                _outstanding = null;
            }
            catch { SynchronizationFailed = true; throw; }
            _guard.Check("after thermal GPU batch");
            return _iterations == _settings.Iterations;
        }

        internal CoreMetrics FinishRegion(float[] baseline, float[] eroded, byte[] types)
        {
            if (!_active || _disposed || _iterations != _settings.Iterations) throw new InvalidOperationException();
            var count = _width * _depth;
            if (baseline == null || eroded == null || types == null || baseline.Length < count || eroded.Length < count
                || types.Length < count || ReferenceEquals(baseline, eroded)) throw new ArgumentException("Invalid thermal region buffers.");
            if (_settings.IsIdentity)
            {
                Array.Copy(_source, baseline, count); Array.Copy(_source, eroded, count); Array.Copy(_classes, types, count);
                var identity = new CoreMetrics();
                for (var i = 0; i < count; i++) if (types[i] == CoastlineConditionedFields.LAND) identity.Land++;
                _active = false; return identity;
            }
            var collected = new CoreMetrics();
            for (var j = 0; j < _depth; j++)
            for (var i = 0; i < _width; i++)
            {
                var p = (_z - _pz + j) * _w + _x - _px + i;
                var q = j * _width + i;
                var delta = _values[p]; var rule = _rules[p]; var b = _source[p];
                if (!float.IsFinite(delta) || delta < rule.x || delta > rule.y
                    || rule.z == 0f && delta != 0f)
                    throw new InvalidOperationException($"Invalid thermal state at ({_x+i}, {_z+j}).");
                var value = delta == 0f ? b : (float)((double)b + delta);
                var magnitude = (float)Math.Max(Math.Abs((double)b), Math.Abs((double)value));
                var ulp = Math.Max(float.Epsilon, (double)BitConverter.Int32BitsToSingle(
                    BitConverter.SingleToInt32Bits(magnitude) + 1) - magnitude);
                var change = (double)value - b;
                if (!float.IsFinite(value) || change < rule.x - ulp || change > rule.y + ulp
                    || (rule.z == 0f || _frozen[p] != 0 || _classes[p] != CoastlineConditionedFields.LAND)
                       && BitConverter.SingleToInt32Bits(value) != BitConverter.SingleToInt32Bits(b))
                    throw new InvalidOperationException($"Thermal elevation exceeds bounds at ({_x+i}, {_z+j}).");
                baseline[q] = b; eroded[q] = value; types[q] = _classes[p];
                if (types[q] != CoastlineConditionedFields.LAND) continue;
                collected.Land++;
                if (Math.Abs(change) > .001d) collected.Changed++;
                if (rule.z > 0f && (rule.x != 0f || rule.y != 0f)) collected.Movable++;
                collected.AbsoluteChange += Math.Abs(change);
                collected.MaxLowering = Math.Max(collected.MaxLowering, -change);
                collected.MaxRaising = Math.Max(collected.MaxRaising, change);
                collected.Removed += Math.Max(0d, -(double)delta);
                collected.Added += Math.Max(0d, (double)delta);
            }
            _active = false;
            return collected;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                if (_outstanding != null && !SynchronizationFailed)
                {
                    try { _outstanding.GetData(_sync, 0, 0, 1); }
                    catch (Exception e)
                    {
                        SynchronizationFailed = true;
                        Debug.LogError("Thermal GPU drain failed: " + e.Message);
                    }
                }
            }
            finally
            {
                // Release original owners, not swapped aliases.
                Release(ref _stateB); Release(ref _stateA);
                Release(ref _ruleBuffer); Release(ref _baseBuffer);
                _outstanding = _current = _next = null;
                _source = _cellMobility = null; _datums = null;
                _classes = _frozen = _io = null;
                _rules = null; _values = _sync = null;
                _active = false;
            }
        }
        private void Release(ref ComputeBuffer buffer)
        {
            var owned = buffer; buffer = null;
            try { owned?.Release(); }
            catch (Exception e)
            {
                SynchronizationFailed = true;
                Debug.LogError("Thermal buffer release failed: " + e.Message);
            }
        }

    }
}
