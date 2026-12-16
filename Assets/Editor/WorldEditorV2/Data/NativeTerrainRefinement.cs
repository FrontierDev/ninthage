using System;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    internal sealed class NativeTerrainRefinement
    {
        internal readonly struct Settings
        {
            internal readonly float Strength, Radius, MaximumDisplacement;
            internal readonly float CliffStrength, CliffPeriod, CliffSlope;
            internal Settings(float strength, float radius, float maximumDisplacement,
                float cliffStrength, float cliffPeriod, float cliffSlope)
            {
                if (!float.IsFinite(strength) || strength < 0f || strength > 1f
                    || !float.IsFinite(radius) || radius < 8f || radius > 32f
                    || !float.IsFinite(maximumDisplacement) || maximumDisplacement < 0f || maximumDisplacement > 8f
                    || !float.IsFinite(cliffStrength) || cliffStrength < 0f || cliffStrength > 1f
                    || !float.IsFinite(cliffPeriod) || cliffPeriod < 96f || cliffPeriod > 192f
                    || !float.IsFinite(cliffSlope) || cliffSlope < 30f || cliffSlope > 55f)
                    throw new ArgumentOutOfRangeException(nameof(strength), "Invalid terrain refinement settings.");
                Strength = strength; Radius = radius; MaximumDisplacement = maximumDisplacement;
                CliffStrength = cliffStrength; CliffPeriod = cliffPeriod; CliffSlope = cliffSlope;
            }
            internal static Settings Default => new(.6f, 24f, 4f, 1f, 128f, 35f);
            internal bool SmoothActive(int spacing) => Strength > 0f && MaximumDisplacement > 0f && Radius >= spacing;
            internal bool CliffActive(int spacing) => CliffStrength > 0f && CliffPeriod >= 12f * spacing;
            internal float CliffMaximumCut => .28f * CliffPeriod;
        }

        private readonly NativeTerraceSurface _input;
        internal NativeTerrainRefinement(NativeTerraceSurface input)
        {
            _input = input ?? throw new ArgumentNullException(nameof(input));
        }

        private static void Progress(string message, float fraction)
        {
            if (EditorUtility.DisplayCancelableProgressBar("Terrain refinement", message, fraction))
                throw new OperationCanceledException("Terrain refinement canceled.");
        }

        private static double Smooth01(double t)
        {
            t = Math.Clamp(t, 0d, 1d);
            return t * t * (3d - 2d * t);
        }

        internal void ReadRegion(int x, int z, int width, int depth, Settings settings,
            float[] original, float[] reconstructed, float[] refined, byte[] types)
        {
            var grid = _input.Grid;
            if (x < 0 || z < 0 || width <= 0 || depth <= 0 || width > 513 || depth > 513
                || (long)x + width > grid.Width || (long)z + depth > grid.Depth)
                throw new ArgumentOutOfRangeException(nameof(width), "Invalid refinement rectangle.");
            var count = width * depth;
            if (original == null || reconstructed == null || refined == null || types == null
                || original.Length != count || reconstructed.Length != count || refined.Length != count || types.Length != count
                || ReferenceEquals(original, reconstructed) || ReferenceEquals(original, refined) || ReferenceEquals(reconstructed, refined))
                throw new ArgumentException("Distinct refinement buffers must match the requested rectangle.");
            settings = new Settings(settings.Strength, settings.Radius, settings.MaximumDisplacement,
                settings.CliffStrength, settings.CliffPeriod, settings.CliffSlope);
            var smoothActive = settings.SmoothActive(grid.Spacing);
            var cliffActive = settings.CliffActive(grid.Spacing);
            if (!smoothActive && !cliffActive)
            {
                _input.ReadRegion(x, z, width, depth, original, reconstructed, types);
                Array.Copy(reconstructed, refined, count);
                return;
            }
            if (!SystemInfo.supportsComputeShaders)
                throw new InvalidOperationException("Terrain refinement requires compute shader support; use a supported graphics device.");
            var shader = AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/Shaders/WorldEditorV2TerrainRefinement.compute");
            if (shader == null) throw new InvalidOperationException("Terrain refinement shader is unavailable; import the project compute shader in Unity.");
            if (!shader.HasKernel("BlurX") || !shader.HasKernel("BlurZ") || !shader.HasKernel("Combine"))
                throw new InvalidOperationException("Terrain refinement shader is missing a required kernel; check its Unity import and compilation.");
            var blurX = shader.FindKernel("BlurX"); var blurZ = shader.FindKernel("BlurZ"); var combine = shader.FindKernel("Combine");
            var cliffKernel = 0;
            if (cliffActive)
            {
                if (!shader.HasKernel("CliffTerrace")) throw new InvalidOperationException("Terrain refinement shader is missing the cliff terrace kernel.");
                cliffKernel = shader.FindKernel("CliffTerrace");
            }
            var radius = Mathf.CeilToInt(settings.Radius / grid.Spacing);
            var nearRadius = Math.Max(1, Mathf.CeilToInt(32f / grid.Spacing));
            var farRadius = Math.Max(nearRadius, Mathf.CeilToInt(64f / grid.Spacing));
            var halo = (smoothActive ? radius : 0) + (cliffActive ? farRadius : 0) + 1;
            var px = Math.Max(0, x - halo); var pz = Math.Max(0, z - halo);
            var endX = (int)Math.Min(grid.Width, (long)x + width + halo);
            var endZ = (int)Math.Min(grid.Depth, (long)z + depth + halo);
            var w = endX - px; var d = endZ - pz; var n = checked(w * d);
            var source = new float[n]; var baseline = new float[n]; var lower = new float[n]; var classes = new byte[n];
            _input.ReadRegion(px, pz, w, d, source, baseline, classes, lower);
            try
            {
                var proposal = _input.Input; var m = proposal.Input.Input.Morphology;
                var k = TerrainMorphology.CELL_SIZE / grid.Spacing;
                var minX = Math.Max(0, px / k - 2); var minZ = Math.Max(0, pz / k - 2);
                var maxX = Math.Min(m.Width - 1, (endX - 1) / k + 2);
                var maxZ = Math.Min(m.Depth - 1, (endZ - 1) / k + 2);
                var cw = maxX - minX + 1; var editable = new bool[cw * (maxZ - minZ + 1)];
                for (var cz = minZ; cz <= maxZ; cz++)
                {
                    if (((cz - minZ) & 31) == 0) Progress("Prepare terrain protection", .02f);
                    for (var cx = minX; cx <= maxX; cx++)
                    {
                        var i = cz * m.Width + cx; var b = m.GetCell(i);
                        editable[(cz - minZ) * cw + cx - minX] = b.HasConnectedLand && !b.IsMixed && b.LandUnits > 0
                            && proposal.FormAt(i) == ValleyTerraceProposal.Form.Transition && proposal.CutAt(i) > 0d
                            && !proposal.PlannedAt(i) && !proposal.WidthBeforeAt(i) && !proposal.WidthAfterAt(i)
                            && !proposal.CoastalReachAt(i) && !proposal.Input.Input.Coast.GentleTargetAt(i)
                            && proposal.Input.ProtectionAt(i) == ValleyExpansionPotential.Protection.None && proposal.NativeCutCapAt(i) > 0d;
                    }
                }
                bool Editable(int cx, int cz) => editable[(cz - minZ) * cw + cx - minX];
                var frozen = new byte[n]; var land = CoastlineConditionedFields.LAND;
                bool Gentle(float[] h, int right, int a, int b)
                {
                    var dx = ((double)h[a] - h[right]) / grid.Spacing;
                    var dz = ((double)h[b] - h[right]) / grid.Spacing;
                    return 100d * Math.Sqrt(dx * dx + dz * dz) <= proposal.Input.GradePercent;
                }
                void FreezeTriangle(int right, int a, int b)
                {
                    if (classes[right] != land || classes[a] != land || classes[b] != land
                        || Gentle(source, right, a, b) || Gentle(baseline, right, a, b))
                    { frozen[right] = frozen[a] = frozen[b] = 1; }
                }
                for (var j = 0; j < d - 1; j++)
                {
                    if ((j & 31) == 0) Progress("Protect gentle triangles", .1f);
                    for (var i = 0; i < w - 1; i++)
                    {
                        var a = j * w + i; var b = a + 1; var c = a + w; var e = c + 1;
                        FreezeTriangle(a, b, c); FreezeTriangle(e, c, b);
                    }
                }
                var constraints = new Vector4[n]; var movable = false;
                for (var j = 0; j < d; j++)
                {
                    if ((j & 31) == 0) Progress("Prepare refinement bounds", .2f);
                    for (var i = 0; i < w; i++)
                    {
                        var p = j * w + i; var b = baseline[p]; var o = source[p]; var l = lower[p];
                        if (!float.IsFinite(b) || !float.IsFinite(o) || !float.IsFinite(l) || l > b || b > o)
                            throw new InvalidOperationException($"Invalid native terrain bounds at ({px + i}, {pz + j}).");
                        var isLand = classes[p] == land; var mobility = isLand && frozen[p] == 0 ? 1d : 0d;
                        var gx = px + i; var gz = pz + j;
                        var ownerX = Math.Min(gx / k, m.Width - 1); var ownerZ = Math.Min(gz / k, m.Depth - 1);
                        var x0 = gx % k == 0 && gx > 0 ? Math.Min(gx / k - 1, ownerX) : ownerX;
                        var z0 = gz % k == 0 && gz > 0 ? Math.Min(gz / k - 1, ownerZ) : ownerZ;
                        for (var cz = z0; cz <= ownerZ && mobility > 0d; cz++)
                            for (var cx = x0; cx <= ownerX; cx++) if (!Editable(cx, cz)) { mobility = 0d; break; }
                        if (mobility > 0d)
                        {
                            var wx = gx * (double)grid.Spacing; var wz = gz * (double)grid.Spacing;
                            for (var cz = Math.Max(0, ownerZ - 2); cz <= Math.Min(m.Depth - 1, ownerZ + 2); cz++)
                            for (var cx = Math.Max(0, ownerX - 2); cx <= Math.Min(m.Width - 1, ownerX + 2); cx++)
                            {
                                if (Editable(cx, cz)) continue;
                                var dx = Math.Max(Math.Max(cx * 32d - wx, 0d), wx - (cx + 1d) * 32d);
                                var dz = Math.Max(Math.Max(cz * 32d - wz, 0d), wz - (cz + 1d) * 32d);
                                var distance = Math.Sqrt(dx * dx + dz * dz);
                                if (distance <= 32d) mobility = Math.Min(mobility, Smooth01(distance / 32d));
                            }
                        }
                        var amount = (float)mobility;
                        if (amount <= 0f) constraints[p] = new Vector4(b, b, 0f, isLand ? 1f : 0f);
                        else
                        {
                            constraints[p] = new Vector4(Mathf.Max(l, b - settings.MaximumDisplacement), Mathf.Min(o, b + settings.MaximumDisplacement), amount, 1f);
                            movable = true;
                        }
                    }
                }
                var result = smoothActive && movable
                    ? Dispatch(shader, blurX, blurZ, combine, baseline, constraints, w, d, radius, grid.Spacing, settings)
                    : baseline;
                Progress("Verify refinement", .98f);
                var ox = x - px; var oz = z - pz;
                for (var j = 0; j < depth; j++)
                for (var i = 0; i < width; i++)
                {
                    var p = (oz + j) * w + ox + i; var c = constraints[p]; var value = result[p];
                    if (!float.IsFinite(value) || value < c.x || value > c.y
                        || (c.z == 0f || c.w == 0f) && BitConverter.SingleToInt32Bits(value) != BitConverter.SingleToInt32Bits(baseline[p]))
                        throw new InvalidOperationException($"Invalid GPU refinement result at ({x + i}, {z + j}).");
                }
                if (cliffActive)
                {
                    var cliffCells = new bool[editable.Length];
                    var cliffDatums = new double[editable.Length];
                    int Cell(int cx, int cz) => (cz - minZ) * cw + cx - minX;
                    for (var cz = minZ; cz <= maxZ; cz++)
                    for (var cx = minX; cx <= maxX; cx++)
                    {
                        var id = cz * m.Width + cx;
                        var b = m.GetCell(id);
                        var c = Cell(cx, cz);
                        cliffCells[c] = b.HasConnectedLand && !b.IsMixed && b.LandUnits > 0
                            && float.IsFinite(b.MeanHeight)
                            && (b.Kind == TerrainMorphology.Landform.SteepSlope
                                || b.Kind == TerrainMorphology.Landform.ValleySide
                                || b.Kind == TerrainMorphology.Landform.RidgeOrSummit)
                            && proposal.FormAt(id) == ValleyTerraceProposal.Form.Unchanged
                            && !proposal.PlannedAt(id) && !proposal.WidthBeforeAt(id) && !proposal.WidthAfterAt(id)
                            && !proposal.CoastalReachAt(id) && !proposal.Input.Input.Coast.GentleTargetAt(id)
                            && proposal.Input.ProtectionAt(id) == ValleyExpansionPotential.Protection.None
                            && !_input.IsNativeFloorAt(id);
                        cliffDatums[c] = proposal.DatumAt(id);
                    }
                    var any = false;
                    for (var j = 0; j < d; j++)
                    {
                        if ((j & 31) == 0) Progress("Prepare natural cliff bounds", .91f);
                        for (var i = 0; i < w; i++)
                        {
                            var p = j * w + i; var h = result[p];
                            var isLand = classes[p] == land;
                            var gx = px + i; var gz = pz + j;
                            var ownerX = Math.Min(gx / k, m.Width - 1);
                            var ownerZ = Math.Min(gz / k, m.Depth - 1);
                            var x0 = gx > 0 && gx % k == 0 ? Math.Min(gx / k - 1, ownerX) : ownerX;
                            var z0 = gz > 0 && gz % k == 0 ? Math.Min(gz / k - 1, ownerZ) : ownerZ;
                            double mobility = isLand && frozen[p] == 0 ? 1d : 0d;
                            var datum = double.NegativeInfinity;
                            for (var cz = z0; cz <= ownerZ; cz++)
                            for (var cx = x0; cx <= ownerX; cx++)
                            {
                                var cell = Cell(cx, cz);
                                if (!cliffCells[cell]) mobility = 0d;
                                datum = Math.Max(datum, cliffDatums[cell]);
                            }
                            if (mobility > 0d)
                            {
                                var wx = gx * (double)grid.Spacing; var wz = gz * (double)grid.Spacing;
                                for (var cz = Math.Max(0, ownerZ - 2); cz <= Math.Min(m.Depth - 1, ownerZ + 2); cz++)
                                for (var cx = Math.Max(0, ownerX - 2); cx <= Math.Min(m.Width - 1, ownerX + 2); cx++)
                                {
                                    if (cliffCells[Cell(cx, cz)]) continue;
                                    var dx = Math.Max(Math.Max(cx * 32d - wx, 0d), wx - (cx + 1d) * 32d);
                                    var dz = Math.Max(Math.Max(cz * 32d - wz, 0d), wz - (cz + 1d) * 32d);
                                    var distance = Math.Sqrt(dx * dx + dz * dz);
                                    if (distance <= 32d) mobility = Math.Min(mobility, Smooth01(distance / 32d));
                                }
                            }
                            var lowerCliff = mobility == 0d ? h : (float)Math.Max(
                                h - settings.CliffMaximumCut * mobility, Math.Min(h, datum));
                            constraints[p] = new Vector4(lowerCliff, h, (float)mobility, isLand ? 1f : 0f);
                            any |= lowerCliff < h;
                        }
                    }
                    if (any)
                    {
                        var before = result;
                        result = DispatchCliff(shader, cliffKernel, before, constraints, w, d,
                            grid.Spacing, nearRadius, farRadius,
                            grid.MinX + px * (double)grid.Spacing, grid.MinZ + pz * (double)grid.Spacing, settings);
                        for (var j = 0; j < depth; j++)
                        for (var i = 0; i < width; i++)
                        {
                            var p = (oz + j) * w + ox + i; var c = constraints[p]; var h = result[p];
                            if (!float.IsFinite(h) || h < c.x || h > c.y
                                || (c.z == 0f || c.w == 0f) && BitConverter.SingleToInt32Bits(h) != BitConverter.SingleToInt32Bits(before[p]))
                                throw new InvalidOperationException("Invalid cliff terrace result.");
                        }
                    }
                }
                Progress("Publish refinement", 1f);
                for (var j = 0; j < depth; j++)
                {
                    var src = (oz + j) * w + ox; var dst = j * width;
                    Array.Copy(source, src, original, dst, width); Array.Copy(baseline, src, reconstructed, dst, width);
                    Array.Copy(result, src, refined, dst, width); Array.Copy(classes, src, types, dst, width);
                }
            }
            finally { EditorUtility.ClearProgressBar(); }
        }

        private static float[] DispatchCliff(ComputeShader shader, int kernel, float[] input,
            Vector4[] constraints, int width, int depth, int spacing, int nearRadius, int farRadius,
            double worldX, double worldZ, Settings settings)
        {
            ComputeBuffer heights = null, mask = null, output = null;
            try
            {
                var n = input.Length;
                heights = new ComputeBuffer(n, 4, ComputeBufferType.Structured);
                mask = new ComputeBuffer(n, 16, ComputeBufferType.Structured);
                output = new ComputeBuffer(n, 4, ComputeBufferType.Structured);
                heights.SetData(input); mask.SetData(constraints);
                shader.SetInt("_Width", width); shader.SetInt("_Depth", depth);
                shader.SetFloat("_Spacing", spacing);
                shader.SetInt("_CliffRadiusNear", nearRadius); shader.SetInt("_CliffRadiusFar", farRadius);
                shader.SetFloat("_CliffStrength", settings.CliffStrength);
                shader.SetFloat("_CliffPeriod", settings.CliffPeriod); shader.SetFloat("_CliffSlope", settings.CliffSlope);
                shader.SetVector("_CliffOrigin", new Vector4((float)worldX, (float)worldZ, 0f, 0f));
                shader.SetBuffer(kernel, "_Input", heights); shader.SetBuffer(kernel, "_Constraints", mask);
                shader.SetBuffer(kernel, "_Output", output);
                Progress("Shape natural cliffs", .94f);
                shader.Dispatch(kernel, (width + 7) / 8, (depth + 7) / 8, 1);
                var result = new float[n]; output.GetData(result);
                Progress("Verify cliff terraces", .98f);
                return result;
            }
            finally { output?.Dispose(); mask?.Dispose(); heights?.Dispose(); }
        }

        private static float[] Dispatch(ComputeShader shader, int blurX, int blurZ, int combine,
            float[] baseline, Vector4[] constraints, int width, int depth, int radius, int spacing, Settings settings)
        {
            ComputeBuffer baseBuffer = null, scratch = null, xz = null, zx = null, mask = null;
            try
            {
                var n = baseline.Length;
                baseBuffer = new ComputeBuffer(n, sizeof(float), ComputeBufferType.Structured);
                scratch = new ComputeBuffer(n, sizeof(float), ComputeBufferType.Structured);
                xz = new ComputeBuffer(n, sizeof(float), ComputeBufferType.Structured);
                zx = new ComputeBuffer(n, sizeof(float), ComputeBufferType.Structured);
                mask = new ComputeBuffer(n, 4 * sizeof(float), ComputeBufferType.Structured);
                baseBuffer.SetData(baseline); mask.SetData(constraints);
                shader.SetInt("_Width", width); shader.SetInt("_Depth", depth); shader.SetInt("_RadiusSamples", radius);
                shader.SetFloat("_Spacing", spacing); shader.SetFloat("_RadiusMetres", settings.Radius); shader.SetFloat("_Strength", settings.Strength);
                foreach (var kernel in new[] { blurX, blurZ, combine })
                { shader.SetBuffer(kernel, "_Base", baseBuffer); shader.SetBuffer(kernel, "_Constraints", mask); }
                var gx = (width + 7) / 8; var gz = (depth + 7) / 8;
                void Blur(int kernel, ComputeBuffer input, ComputeBuffer output, string label, float progress)
                {
                    Progress(label, progress); shader.SetBuffer(kernel, "_Input", input); shader.SetBuffer(kernel, "_Output", output);
                    shader.Dispatch(kernel, gx, gz, 1);
                }
                Blur(blurX, baseBuffer, scratch, "Filter X", .3f); Blur(blurZ, scratch, xz, "Filter X then Z", .4f);
                Blur(blurZ, baseBuffer, scratch, "Filter Z", .5f); Blur(blurX, scratch, zx, "Filter Z then X", .6f);
                Progress("Combine filters", .7f);
                shader.SetBuffer(combine, "_XZ", xz); shader.SetBuffer(combine, "_ZX", zx); shader.SetBuffer(combine, "_Result", scratch);
                shader.Dispatch(combine, gx, gz, 1);
                Progress("Read GPU refinement", .8f);
                var result = new float[n]; scratch.GetData(result); Progress("Read GPU refinement", .9f);
                return result;
            }
            finally { mask?.Dispose(); zx?.Dispose(); xz?.Dispose(); scratch?.Dispose(); baseBuffer?.Dispose(); }
        }
    }
}
