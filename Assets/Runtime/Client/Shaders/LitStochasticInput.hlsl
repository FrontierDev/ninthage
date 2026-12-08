#ifndef NINTH_AGE_LIT_STOCHASTIC_INPUT_INCLUDED
#define NINTH_AGE_LIT_STOCHASTIC_INPUT_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/SurfaceInput.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DBuffer.hlsl"

CBUFFER_START(UnityPerMaterial)
float4 _BaseMap_ST;
float4 _BaseMap_TexelSize;
half4 _BaseColor;
half4 _EmissionColor;
float _StochasticStrength;
float _StochasticPatchSize;
half _Metallic;
half _Smoothness;
half _BumpScale;
half _OcclusionStrength;
half _Surface;
float _Cull;
float _UseNormalMap;
float _UseMetallicMap;
float _UseOcclusionMap;
float _UseEmission;
UNITY_TEXTURE_STREAMING_DEBUG_VARS;
CBUFFER_END

TEXTURE2D(_MetallicGlossMap); SAMPLER(sampler_MetallicGlossMap);
TEXTURE2D(_OcclusionMap); SAMPLER(sampler_OcclusionMap);

struct NinthAgeLitPatch
{
    float2 offset0;
    float2 offset1;
    float2 offset2;
    float3 weights;
};

float2 NinthAgeLitPatchOffset(float2 vertex)
{
    // Bounded integer lattice hash; no world-origin dependence.
    float2 key = float2(2.0 * vertex.x + vertex.y, vertex.y);
    float2 period = float2(8192.0, 4096.0);
    key -= floor(key / period) * period;
    float3 h = frac(float3(key.x, key.y, key.x) *
                    float3(0.1031, 0.1030, 0.0973));
    h += dot(h, h.yzx + 33.33);
    return frac((h.xx + h.yz) * h.zy) - 0.5;
}

NinthAgeLitPatch NinthAgeLitGetPatch(float2 uv)
{
    float2 grid = float2(uv.x - 0.5 * uv.y, uv.y) /
                  clamp(_StochasticPatchSize, 0.125, 16.0);
    float2 cell = floor(grid);
    float2 f = grid - cell;
    float2 v0 = cell;
    float2 v1 = cell + float2(1.0, 0.0);
    float2 v2 = cell + float2(0.0, 1.0);
    float3 w = float3(1.0 - f.x - f.y, f.x, f.y);

    if (f.x + f.y > 1.0)
    {
        v0 = cell + float2(1.0, 1.0);
        w = float3(f.x + f.y - 1.0, 1.0 - f.y, 1.0 - f.x);
    }

    w = saturate(w);
    w = w * w * (3.0 - 2.0 * w);
    w /= max(dot(w, float3(1.0, 1.0, 1.0)), 1e-6);

    NinthAgeLitPatch patch;
    patch.offset0 = NinthAgeLitPatchOffset(v0);
    patch.offset1 = NinthAgeLitPatchOffset(v1);
    patch.offset2 = NinthAgeLitPatchOffset(v2);
    patch.weights = w;
    return patch;
}

half4 NinthAgeLitSample(
    TEXTURE2D_PARAM(tex, samp),
    float2 uv, float2 dx, float2 dy,
    NinthAgeLitPatch patch, float strength)
{
    [branch]
    if (strength <= 0.0)
        return SAMPLE_TEXTURE2D_GRAD(tex, samp, uv, dx, dy);

    half4 value =
        patch.weights.x * SAMPLE_TEXTURE2D_GRAD(tex, samp, uv + patch.offset0, dx, dy) +
        patch.weights.y * SAMPLE_TEXTURE2D_GRAD(tex, samp, uv + patch.offset1, dx, dy) +
        patch.weights.z * SAMPLE_TEXTURE2D_GRAD(tex, samp, uv + patch.offset2, dx, dy);

    [branch]
    if (strength >= 1.0)
        return value;

    half4 original = SAMPLE_TEXTURE2D_GRAD(tex, samp, uv, dx, dy);
    return lerp(original, value, strength);
}

float3 NinthAgeLitSampleNormal(
    TEXTURE2D_PARAM(tex, samp),
    float2 uv, float2 dx, float2 dy,
    NinthAgeLitPatch patch, float strength, half scale)
{
    [branch]
    if (strength <= 0.0)
        return UnpackNormalScale(SAMPLE_TEXTURE2D_GRAD(tex, samp, uv, dx, dy), scale);

    float3 n =
        patch.weights.x * UnpackNormalScale(SAMPLE_TEXTURE2D_GRAD(tex, samp, uv + patch.offset0, dx, dy), scale) +
        patch.weights.y * UnpackNormalScale(SAMPLE_TEXTURE2D_GRAD(tex, samp, uv + patch.offset1, dx, dy), scale) +
        patch.weights.z * UnpackNormalScale(SAMPLE_TEXTURE2D_GRAD(tex, samp, uv + patch.offset2, dx, dy), scale);

    [branch]
    if (strength < 1.0)
    {
        float3 original = UnpackNormalScale(SAMPLE_TEXTURE2D_GRAD(tex, samp, uv, dx, dy), scale);
        n = lerp(original, n, strength);
    }

    // Avoid undefined normalization of cancelling normals.
    float lengthSq = dot(n, n);
    return lengthSq > 1e-8 ? n * rsqrt(lengthSq) : float3(0, 0, 1);
}

NinthAgeLitPatch NinthAgeLitPreparePatch(float2 uv, float strength)
{
    NinthAgeLitPatch patch = (NinthAgeLitPatch)0;
    [branch]
    if (strength > 0.0)
        patch = NinthAgeLitGetPatch(uv);
    return patch;
}

half3 NinthAgeDepthNormal(float2 uv, TEXTURE2D_PARAM(tex, samp), half scale)
{
#if defined(_NORMALMAP)
    float2 dx = ddx(uv);
    float2 dy = ddy(uv);
    float strength = saturate(_StochasticStrength);
    NinthAgeLitPatch patch = NinthAgeLitPreparePatch(uv, strength);
    return NinthAgeLitSampleNormal(TEXTURE2D_ARGS(tex, samp), uv, dx, dy,
                                   patch, strength, scale);
#else
    return half3(0, 0, 1);
#endif
}

void InitializeStandardLitSurfaceData(float2 uv, out SurfaceData surfaceData)
{
    // URP passes supply UV0 after _BaseMap_ST; every map shares it.
    float2 dx = ddx(uv);
    float2 dy = ddy(uv);
    float strength = saturate(_StochasticStrength);
    NinthAgeLitPatch patch = NinthAgeLitPreparePatch(uv, strength);
    surfaceData = (SurfaceData)0;

    half4 baseSample = NinthAgeLitSample(
        TEXTURE2D_ARGS(_BaseMap, sampler_BaseMap), uv, dx, dy, patch, strength);
    surfaceData.albedo = baseSample.rgb * _BaseColor.rgb;
    surfaceData.alpha = 1.0h;

#if defined(_METALLICSPECGLOSSMAP)
    half4 metallic = NinthAgeLitSample(
        TEXTURE2D_ARGS(_MetallicGlossMap, sampler_MetallicGlossMap),
        uv, dx, dy, patch, strength);
    surfaceData.metallic = metallic.r;
    surfaceData.smoothness = metallic.a * _Smoothness;
#else
    surfaceData.metallic = _Metallic;
    surfaceData.smoothness = _Smoothness;
#endif
    surfaceData.specular = half3(0, 0, 0);
#if defined(_NORMALMAP)
    surfaceData.normalTS = NinthAgeLitSampleNormal(
        TEXTURE2D_ARGS(_BumpMap, sampler_BumpMap), uv, dx, dy, patch, strength, _BumpScale);
#else
    surfaceData.normalTS = half3(0, 0, 1);
#endif

#if defined(_OCCLUSIONMAP)
    half ao = NinthAgeLitSample(TEXTURE2D_ARGS(_OcclusionMap, sampler_OcclusionMap),
                                uv, dx, dy, patch, strength).g;
    surfaceData.occlusion = lerp(1.0h, ao, _OcclusionStrength);
#else
    surfaceData.occlusion = 1.0h;
#endif

#if defined(_EMISSION)
    surfaceData.emission = NinthAgeLitSample(
        TEXTURE2D_ARGS(_EmissionMap, sampler_EmissionMap),
        uv, dx, dy, patch, strength).rgb * _EmissionColor.rgb;
#endif
    surfaceData.clearCoatMask = 0;
    surfaceData.clearCoatSmoothness = 0;
}

#endif // NINTH_AGE_LIT_STOCHASTIC_INPUT_INCLUDED
