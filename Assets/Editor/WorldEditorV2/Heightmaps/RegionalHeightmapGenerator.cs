using Game.Editor.WorldEditorV2.Data;
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Heightmaps
{
    /// <summary>Runs one bounded regional synthesis operation on the GPU.</summary>
    public static class RegionalHeightmapGenerator
    {
        private static Vector4[] PackAuthoredMountains(RegionalSynthesisDefinition settings, Vector2Int workMin,
            Vector2Int workMax, out int count)
        {
            var packed = new List<Vector4>();
            for (var i = 0; i < settings.AuthoredMountainCount; i++)
            {
                var m = settings.GetAuthoredMountain(i);
                var r = (double)m.SupportRadius + 2d;
                if (m.X + r < 2d * workMin.x || m.X - r > 2d * workMax.x
                    || m.Z + r < 2d * workMin.y || m.Z - r > 2d * workMax.y) continue;
                var a = m.Rotation * Mathf.Deg2Rad;
                packed.Add(new Vector4(m.X, m.Z, m.MajorRadius, m.MinorRadius));
                packed.Add(new Vector4(Mathf.Cos(a), Mathf.Sin(a), m.Uplift, m.BaseHeight));
                packed.Add(new Vector4(m.Profile, m.Irregularity, m.AlongBias, m.CrossBias));
                packed.Add(new Vector4(m.MaskDepth, m.Incision, 0f, 0f));
            }
            count = packed.Count / 4;
            if (count == 0) packed.Add(Vector4.zero);
            return packed.ToArray();
        }

        /// <summary>Generates a regional core from the committed processed source.</summary>
        public static float[] Generate(HeightmapTileProvider source, RegionalSynthesisDefinition settings,
            Vector2Int region, ComputeShader shader, out Vector2Int coreSize)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            settings.ValidateCurrent(source);
            if (!settings.DeviceMatches) throw new InvalidOperationException("Graphics device differs from the committed regional profile; new generation is disabled.");
            if (!SystemInfo.supportsComputeShaders || shader == null) throw new NotSupportedException("Regional synthesis requires the compute shader and compute support.");
            if (!string.Equals(AssetDatabase.GetAssetPath(shader), settings.ComputeShaderPath, StringComparison.Ordinal))
                throw new InvalidOperationException($"Algorithm {settings.Algorithm} requires '{settings.ComputeShaderPath}'.");
            var initialize = shader.FindKernel("Initialize"); var waterFlux = shader.FindKernel("WaterFlux");
            var waterGather = shader.FindKernel("WaterGather"); var talusFlux = shader.FindKernel("TalusFlux");
            var talusGather = shader.FindKernel("TalusGather"); var extract = shader.FindKernel("ExtractCore");
            var definition = source.Definition;
            RegionalHeightmapProvider.GetBounds(definition, region, out var coreMin, out var coreMax, out var workMin, out var workMax);
            coreSize = coreMax - coreMin + Vector2Int.one;
            var workSize = workMax - workMin + Vector2Int.one;
            var xIndices = new int[workSize.x]; var zIndices = new int[workSize.y];
            var xFractions = new float[workSize.x]; var zFractions = new float[workSize.y];
            for (var i = 0; i < workSize.x; i++)
            {
                var sample = Math.Clamp(2d * ((long)workMin.x + i) / definition.Width, 0d, 1d) * (definition.SourceWidth - 1d);
                xIndices[i] = (int)Math.Floor(sample); xFractions[i] = (float)(sample - xIndices[i]);
            }
            for (var i = 0; i < workSize.y; i++)
            {
                var sample = Math.Clamp(2d * ((long)workMin.y + i) / definition.Depth, 0d, 1d) * (definition.SourceHeight - 1d);
                zIndices[i] = (int)Math.Floor(sample); zFractions[i] = (float)(sample - zIndices[i]);
            }
            var x0 = Math.Max(0, xIndices[0] - 1); var z0 = Math.Max(0, zIndices[0] - 1);
            var x1 = (int)Math.Min((long)definition.SourceWidth - 1, (long)xIndices[workSize.x - 1] + 2);
            var z1 = (int)Math.Min((long)definition.SourceHeight - 1, (long)zIndices[workSize.y - 1] + 2);
            var sw = x1 - x0 + 1; var sh = z1 - z0 + 1;
            if (sw > 1024 || sh > 1024) throw new InvalidOperationException("Regional source rectangle exceeds the 1024 by 1024 limit.");
            var sourceData = new float[checked(sw * sh)];
            var scratch = new float[1024];
            for (var z = 0; z < sh; z++)
                for (var x = 0; x < sw; x += 1024)
                {
                    var count = Math.Min(1024, sw - x);
                    source.ReadSourceRowSegment(z0 + z, x0 + x, scratch, count);
                    for (var i = 0; i < count; i++)
                    {
                        var value = scratch[i];
                        if (!float.IsFinite(value) || value < 0f || value > 1f) throw new InvalidDataException("Processed source contains an invalid height.");
                        sourceData[z * sw + x + i] = value;
                    }
                }
            var xAxis = new Vector2[workSize.x]; var zAxis = new Vector2[workSize.y];
            for (var i = 0; i < xAxis.Length; i++) xAxis[i] = new Vector2(xIndices[i] - x0, xFractions[i]);
            for (var i = 0; i < zAxis.Length; i++) zAxis[i] = new Vector2(zIndices[i] - z0, zFractions[i]);
            ComputeBuffer sourceBuffer = null, xBuffer = null, zBuffer = null, a = null, b = null, limits = null, flux = null, core = null;
            ComputeBuffer authoredMountainBuffer = null;
            var authoredMountainCount = 0;
            try
            {
                if (EditorUtility.DisplayCancelableProgressBar("Regional synthesis", "Initializing", 0f)) throw new OperationCanceledException("Regional generation canceled.");
                var workCount = checked(workSize.x * workSize.y);
                var coreCount = checked(coreSize.x * coreSize.y);
                sourceBuffer = new ComputeBuffer(sourceData.Length, sizeof(float));
                xBuffer = new ComputeBuffer(xAxis.Length, sizeof(float) * 2); zBuffer = new ComputeBuffer(zAxis.Length, sizeof(float) * 2);
                a = new ComputeBuffer(workCount, sizeof(float) * 4); b = new ComputeBuffer(workCount, sizeof(float) * 4);
                limits = new ComputeBuffer(workCount, sizeof(float) * 4); flux = new ComputeBuffer(workCount, sizeof(float) * 4);
                core = new ComputeBuffer(coreCount, sizeof(float));
                sourceBuffer.SetData(sourceData); xBuffer.SetData(xAxis); zBuffer.SetData(zAxis);
                shader.SetInts("_Size", workSize.x, workSize.y); shader.SetInts("_Origin", workMin.x, workMin.y);
                shader.SetInts("_SourceSize", sw, sh); shader.SetInts("_CoreOffset", coreMin.x - workMin.x, coreMin.y - workMin.y);
                shader.SetInts("_CoreSize", coreSize.x, coreSize.y);
                shader.SetFloat("_MinHeight", definition.MinHeight);
                shader.SetFloat("_HeightRange", definition.MaxHeight - definition.MinHeight);
                shader.SetFloat("_Sea", source.Processing.SeaLevel);
                if (settings.IsAuthoredMountainPlan)
                {
                    var packed = PackAuthoredMountains(settings, workMin, workMax, out authoredMountainCount);
                    authoredMountainBuffer = new ComputeBuffer(packed.Length, sizeof(float) * 4);
                    authoredMountainBuffer.SetData(packed);
                    shader.SetBuffer(initialize, "_AuthoredMountains", authoredMountainBuffer);
                    shader.SetInt("_AuthoredMountainCount", authoredMountainCount);
                }
                else
                {
                    shader.SetInt("_Seed", settings.Seed);
                    var angle = settings.DirectionDegrees * Math.PI / 180d;
                    shader.SetVector("_Direction", new Vector4((float)Math.Cos(angle), (float)Math.Sin(angle), 0, 0));
                    shader.SetFloat("_RidgeAmplitude", settings.RidgeAmplitude);
                    shader.SetFloat("_ValleyAmplitude", settings.ValleyAmplitude);
                    shader.SetFloat("_ReliefLimit", settings.ReliefLimit);
                }
                shader.SetFloat("_Rain", settings.Rain); shader.SetFloat("_Evaporation", settings.Evaporation);
                shader.SetFloat("_Capacity", settings.Capacity); shader.SetFloat("_ErosionRate", settings.ErosionRate);
                shader.SetFloat("_DepositionRate", settings.DepositionRate); shader.SetFloat("_Talus", settings.Talus);
                shader.SetFloat("_ThermalRate", settings.ThermalRate);
                shader.SetBuffer(initialize, "_Source", sourceBuffer); shader.SetBuffer(initialize, "_XAxis", xBuffer);
                shader.SetBuffer(initialize, "_ZAxis", zBuffer); shader.SetBuffer(initialize, "_StateOut", a);
                shader.SetBuffer(initialize, "_LimitsOut", limits);
                var gx = (workSize.x + 7) / 8; var gz = (workSize.y + 7) / 8;
                shader.Dispatch(initialize, gx, gz, 1);
                var emptyPlan = settings.IsAuthoredMountainPlan && authoredMountainCount == 0;
                var waterIterations = emptyPlan ? 0 : settings.WaterIterations;
                var total = waterIterations + (emptyPlan ? 0 : settings.ThermalIterations);
                for (var i = 0; i < total; i++)
                {
                    if (EditorUtility.DisplayCancelableProgressBar("Regional synthesis", $"Iteration {i + 1} of {total}", (float)i / Math.Max(1, total)))
                        throw new OperationCanceledException("Regional generation canceled.");
                    var f = i < waterIterations ? waterFlux : talusFlux;
                    var g = i < waterIterations ? waterGather : talusGather;
                    shader.SetBuffer(f, "_State", a); shader.SetBuffer(f, "_Limits", limits); shader.SetBuffer(f, "_FluxOut", flux);
                    shader.Dispatch(f, gx, gz, 1);
                    shader.SetBuffer(g, "_State", a); shader.SetBuffer(g, "_Limits", limits); shader.SetBuffer(g, "_Flux", flux);
                    shader.SetBuffer(g, "_StateOut", b); shader.Dispatch(g, gx, gz, 1);
                    (a, b) = (b, a);
                }
                if (EditorUtility.DisplayCancelableProgressBar("Regional synthesis", "Reading core", 0.98f)) throw new OperationCanceledException("Regional generation canceled.");
                shader.SetBuffer(extract, "_State", a); shader.SetBuffer(extract, "_Core", core);
                shader.Dispatch(extract, (coreSize.x + 7) / 8, (coreSize.y + 7) / 8, 1);
                var result = new float[coreCount]; core.GetData(result);
                for (var i = 0; i < result.Length; i++)
                {
                    if (!float.IsFinite(result[i]) || result[i] < -1e-6f || result[i] > 1f + 1e-6f)
                        throw new InvalidDataException("Regional GPU result contains an invalid height.");
                    result[i] = Math.Clamp(result[i], 0f, 1f);
                }
                return result;
            }
            finally
            {
                sourceBuffer?.Dispose(); xBuffer?.Dispose(); zBuffer?.Dispose(); a?.Dispose(); b?.Dispose();
                limits?.Dispose(); flux?.Dispose(); core?.Dispose();
                authoredMountainBuffer?.Dispose();
                EditorUtility.ClearProgressBar();
            }
        }
    }
}
