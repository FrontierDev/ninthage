using System;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    internal sealed class NativeHydraulicErosion
    {
        internal readonly struct Settings
        {
            internal readonly int Iterations;
            internal readonly float Strength, RainDepth, PrecipitationInfluence, MaximumLowering, MaximumRaising;
            internal Settings(int iterations, float strength, float rainDepth, float precipitationInfluence, float maximumLowering, float maximumRaising)
            {
                if (iterations < 8 || iterations > 64 || !float.IsFinite(strength) || strength < 0f || strength > 1f
                    || !float.IsFinite(rainDepth) || rainDepth < .02f || rainDepth > .5f
                    || !float.IsFinite(precipitationInfluence) || precipitationInfluence < 0f || precipitationInfluence > 1f
                    || !float.IsFinite(maximumLowering) || maximumLowering < 0f || maximumLowering > 32f
                    || !float.IsFinite(maximumRaising) || maximumRaising < 0f || maximumRaising > 16f)
                    throw new ArgumentOutOfRangeException(nameof(iterations), "Invalid hydraulic erosion settings.");
                Iterations = iterations; Strength = strength; RainDepth = rainDepth; PrecipitationInfluence = precipitationInfluence;
                MaximumLowering = maximumLowering; MaximumRaising = maximumRaising;
            }
            internal static Settings Default => new(48, .8f, .20f, .75f, 8f, 4f);
            internal bool IsIdentity => Strength == 0f || MaximumLowering == 0f && MaximumRaising == 0f;
        }

        internal struct CoreMetrics
        {
            internal long Land, Changed, Movable, MissingClimate;
            internal double AbsoluteChange, MaxLowering, MaxRaising, BedRemoved, BedAdded, Suspended, Exported, Water;
        }

        private readonly WorldTerrainRefinement _input;
        private readonly AzgaarEnvironmentalFields _environment;
        private readonly Settings _settings;
        private readonly ComputeShader _shader;
        private readonly int _fluxKernel, _advanceKernel;

        internal NativeHydraulicErosion(WorldTerrainRefinement input, AzgaarEnvironmentalFields environment, Settings settings)
        {
            _input = input ?? throw new ArgumentNullException(nameof(input)); _environment = environment;
            _settings = new Settings(settings.Iterations, settings.Strength, settings.RainDepth, settings.PrecipitationInfluence, settings.MaximumLowering, settings.MaximumRaising);
            if (_settings.IsIdentity) return;
            if (!SystemInfo.supportsComputeShaders) throw new InvalidOperationException("Hydraulic erosion requires compute shader support.");
            _shader = AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/Shaders/WorldEditorV2HydraulicErosion.compute");
            if (_shader == null || !_shader.HasKernel("Flux") || !_shader.HasKernel("Advance"))
                throw new InvalidOperationException("Hydraulic erosion shader or kernels are unavailable; check Unity import and compilation.");
            _fluxKernel = _shader.FindKernel("Flux"); _advanceKernel = _shader.FindKernel("Advance");
        }

        private static void Progress(string text, float fraction)
        {
            if (EditorUtility.DisplayCancelableProgressBar("Hydraulic erosion", text, fraction))
                throw new OperationCanceledException("Hydraulic erosion canceled.");
        }

        private static double Smooth01(double t) { t = Math.Clamp(t, 0d, 1d); return t * t * (3d - 2d * t); }

        internal void ReadRegion(int x, int z, int width, int depth, float[] baseline, float[] eroded, byte[] types, out CoreMetrics metrics)
        {
            metrics = default; var grid = _input.Grid;
            if (x < 0 || z < 0 || width <= 0 || depth <= 0 || width > 512 || depth > 512
                || (long)x + width > grid.Width || (long)z + depth > grid.Depth)
                throw new ArgumentOutOfRangeException(nameof(width), "Invalid hydraulic region.");
            var count = width * depth;
            if (baseline == null || eroded == null || types == null || baseline.Length != count || eroded.Length != count
                || types.Length != count || ReferenceEquals(baseline, eroded)) throw new ArgumentException("Invalid hydraulic region buffers.");
            if (_settings.IsIdentity)
            {
                _input.ReadRegion(x, z, width, depth, baseline, types); Array.Copy(baseline, eroded, count);
                for (var i = 0; i < count; i++) if (types[i] == CoastlineConditionedFields.LAND) metrics.Land++;
                return;
            }
            var halo = 2 * _settings.Iterations + 1; var px = Math.Max(0, x - halo); var pz = Math.Max(0, z - halo);
            var w = (int)Math.Min(grid.Width, (long)x + width + halo) - px;
            var d = (int)Math.Min(grid.Depth, (long)z + depth + halo) - pz; var n = checked(w * d);
            var source = new float[n]; var classes = new byte[n]; _input.ReadRegion(px, pz, w, d, source, classes);
            try
            {
                var proposal = _input.Input; var expansion = proposal.Input; var contours = expansion.Input; var morphology = contours.Morphology;
                var k = TerrainMorphology.CELL_SIZE / grid.Spacing;
                var minX = Math.Max(0, px / k - 2); var minZ = Math.Max(0, pz / k - 2);
                var maxX = Math.Min(morphology.Width - 1, (px + w - 1) / k + 2);
                var maxZ = Math.Min(morphology.Depth - 1, (pz + d - 1) / k + 2);
                var cw = maxX - minX + 1; var cellMobility = new float[cw * (maxZ - minZ + 1)]; var datums = new double[cellMobility.Length];
                for (var cz = minZ; cz <= maxZ; cz++)
                {
                    if (((cz - minZ) & 31) == 0) Progress("Prepare hydraulic geography", .02f);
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
                            TerrainMorphology.Landform.SteepSlope => 1f, TerrainMorphology.Landform.ValleySide => .8f,
                            TerrainMorphology.Landform.RollingSlope => .65f, TerrainMorphology.Landform.ElevatedBench => .25f,
                            TerrainMorphology.Landform.ValleyLowland => .15f, TerrainMorphology.Landform.Plain => .15f, _ => 0f
                        };
                        datums[p] = proposal.DatumAt(i);
                    }
                }
                int Cell(int cx, int cz) => (cz - minZ) * cw + cx - minX;
                var land = CoastlineConditionedFields.LAND; var frozen = new byte[n];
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
                    if ((j & 31) == 0) Progress("Protect gentle triangles", .07f);
                    for (var i = 0; i < w - 1; i++)
                    { var a = j * w + i; var b = a + 1; var c = a + w; var e = c + 1; Triangle(a, b, c); Triangle(e, c, b); }
                }
                var rules = new Vector4[n]; var missing = new byte[n];
                for (var j = 0; j < d; j++)
                {
                    if ((j & 31) == 0) Progress("Prepare hydraulic rules", .12f);
                    for (var i = 0; i < w; i++)
                    {
                        var p = j * w + i; if (!float.IsFinite(source[p])) throw new InvalidOperationException($"Invalid terrain height at ({px + i}, {pz + j}).");
                        if (classes[p] != land) { rules[p] = new Vector4(0f, 0f, 0f, -1f); continue; }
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
                        var normal = 1f;
                        if (_environment == null || !float.IsFinite(_environment.MaxPrecipitation) || _environment.MaxPrecipitation <= 0f) missing[p] = 1;
                        else
                        {
                            var sample = _environment.SampleAt(grid.MinX + gx * (double)grid.Spacing, grid.MinZ + gz * (double)grid.Spacing);
                            if (!sample.HasClimate || !float.IsFinite(sample.PrecipitationIndex) || sample.PrecipitationIndex < 0f) missing[p] = 1;
                            else normal = (float)Math.Clamp(2d * sample.PrecipitationIndex / _environment.MaxPrecipitation, 0d, 2d);
                        }
                        var rain = _settings.RainDepth * (1f + _settings.PrecipitationInfluence * (normal - 1f));
                        var amount = (float)mobility;
                        var lo = (float)Math.Max(-_settings.MaximumLowering * mobility, Math.Min(0d, datum - source[p]));
                        var hi = (float)(_settings.MaximumRaising * mobility);
                        rules[p] = amount == 0f ? new Vector4(0f, 0f, 0f, rain) : new Vector4(lo, hi, amount, rain);
                    }
                }
                var values = Dispatch(source, rules, w, d);
                var offsetX = x - px; var offsetZ = z - pz; var collected = new CoreMetrics();
                for (var j = 0; j < depth; j++) for (var i = 0; i < width; i++)
                {
                    var p = (offsetZ + j) * w + offsetX + i; var s = values[p]; var rule = rules[p]; var b = source[p];
                    if (!float.IsFinite(s.x) || !float.IsFinite(s.y) || !float.IsFinite(s.z) || !float.IsFinite(s.w)
                        || s.y < 0f || s.z < 0f || s.w < 0f || s.x < rule.x || s.x > rule.y
                        || rule.z == 0f && s.x != 0f || rule.w < 0f && (s.x != 0f || s.y != 0f || s.z != 0f || s.w != 0f))
                        throw new InvalidOperationException($"Invalid hydraulic state at ({x + i}, {z + j}).");
                    var value = rule.z == 0f || s.x == 0f ? b : (float)((double)b + s.x);
                    var magnitude = Math.Max(Math.Abs((double)b), Math.Abs((double)value)); var rounded = (float)magnitude;
                    var ulp = Math.Max(float.Epsilon, (double)BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(rounded) + 1) - rounded);
                    var delta = (double)value - b;
                    if (!float.IsFinite(value) || delta < rule.x - ulp || delta > rule.y + ulp
                        || (rule.z == 0f || frozen[p] != 0 || rule.w < 0f)
                            && BitConverter.SingleToInt32Bits(value) != BitConverter.SingleToInt32Bits(b))
                        throw new InvalidOperationException($"Hydraulic elevation exceeds bounds at ({x + i}, {z + j}).");
                    if (classes[p] != land) continue;
                    collected.Land++; if (Math.Abs(delta) > .001d) collected.Changed++;
                    if (rule.z > 0f && (rule.x != 0f || rule.y != 0f)) collected.Movable++;
                    if (missing[p] != 0) collected.MissingClimate++;
                    collected.AbsoluteChange += Math.Abs(delta); collected.MaxLowering = Math.Max(collected.MaxLowering, -delta);
                    collected.MaxRaising = Math.Max(collected.MaxRaising, delta); collected.BedRemoved += Math.Max(0d, -(double)s.x);
                    collected.BedAdded += Math.Max(0d, s.x); collected.Suspended += s.z; collected.Exported += s.w; collected.Water += s.y;
                }
                Progress("Publish hydraulic region", 1f);
                for (var j = 0; j < depth; j++) for (var i = 0; i < width; i++)
                {
                    var p = (offsetZ + j) * w + offsetX + i; var q = j * width + i; var s = values[p];
                    baseline[q] = source[p]; types[q] = classes[p]; eroded[q] = rules[p].z == 0f || s.x == 0f ? source[p] : (float)((double)source[p] + s.x);
                }
                metrics = collected;
            }
            finally { EditorUtility.ClearProgressBar(); }
        }

        private Vector4[] Dispatch(float[] source, Vector4[] rules, int w, int d)
        {
            ComputeBuffer baseBuffer = null, ruleBuffer = null, state = null, next = null, flux = null;
            var values = new Vector4[source.Length];
            try
            {
                var n = source.Length; baseBuffer = new ComputeBuffer(n, sizeof(float), ComputeBufferType.Structured);
                ruleBuffer = new ComputeBuffer(n, 16, ComputeBufferType.Structured); state = new ComputeBuffer(n, 16, ComputeBufferType.Structured);
                next = new ComputeBuffer(n, 16, ComputeBufferType.Structured); flux = new ComputeBuffer(n, 16, ComputeBufferType.Structured);
                baseBuffer.SetData(source); ruleBuffer.SetData(rules); state.SetData(values);
                _shader.SetInt("_Width", w); _shader.SetInt("_Depth", d); _shader.SetFloat("_Spacing", _input.Grid.Spacing); _shader.SetFloat("_Strength", _settings.Strength);
                _shader.SetBuffer(_fluxKernel, "_Base", baseBuffer); _shader.SetBuffer(_fluxKernel, "_Rules", ruleBuffer); _shader.SetBuffer(_fluxKernel, "_FluxWrite", flux);
                _shader.SetBuffer(_advanceKernel, "_Base", baseBuffer); _shader.SetBuffer(_advanceKernel, "_Rules", ruleBuffer); _shader.SetBuffer(_advanceKernel, "_FluxRead", flux);
                var gx = (w + 7) / 8; var gz = (d + 7) / 8;
                for (var iteration = 0; iteration < _settings.Iterations; iteration++)
                {
                    Progress("Hydraulic flow / sediment", .2f + .7f * iteration / _settings.Iterations);
                    _shader.SetBuffer(_fluxKernel, "_State", state); _shader.Dispatch(_fluxKernel, gx, gz, 1);
                    _shader.SetBuffer(_advanceKernel, "_State", state); _shader.SetBuffer(_advanceKernel, "_Next", next); _shader.Dispatch(_advanceKernel, gx, gz, 1);
                    (state, next) = (next, state);
                }
                Progress("Read hydraulic state", .94f); state.GetData(values); Progress("Verify hydraulic state", .98f);
                return values;
            }
            finally { flux?.Release(); next?.Release(); state?.Release(); ruleBuffer?.Release(); baseBuffer?.Release(); }
        }
    }
}
