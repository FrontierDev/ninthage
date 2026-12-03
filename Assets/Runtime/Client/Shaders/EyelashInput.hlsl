#ifndef NINTH_AGE_EYELASH_INPUT_INCLUDED
#define NINTH_AGE_EYELASH_INPUT_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/SurfaceInput.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DBuffer.hlsl"

// The same material layout is used in every pass and variant.
CBUFFER_START(UnityPerMaterial)
float4 _BaseMap_TexelSize;
half4 _LashColor;
half _Cutoff;
half _Surface;
UNITY_TEXTURE_STREAMING_DEBUG_VARS;
CBUFFER_END

// Stock passes use fixed UV0 and an untinted alpha multiplier.
#define _BaseMap_ST float4(1.0, 1.0, 0.0, 0.0)
#define _BaseColor half4(1.0, 1.0, 1.0, 1.0)

// URP Alpha can use alpha-to-coverage thresholds when MSAA is available, even
// with AlphaToMask off. Use the exact same hard cutoff in every stock pass.
inline void ClipLashCoverage(half coverage, half cutoff)
{
    clip(coverage - saturate(cutoff));
}
#define Alpha(coverage, color, cutoff) ClipLashCoverage(coverage, cutoff)

inline void InitializeStandardLitSurfaceData(float2 uv, out SurfaceData surfaceData)
{
    surfaceData = (SurfaceData)0;
    half4 baseSample = SampleAlbedoAlpha(uv, TEXTURE2D_ARGS(_BaseMap, sampler_BaseMap));
    ClipLashCoverage(baseSample.a, _Cutoff);
    surfaceData.albedo = baseSample.rgb * _LashColor.rgb;
    surfaceData.normalTS = half3(0.0, 0.0, 1.0);
    surfaceData.smoothness = 0.25;
    surfaceData.occlusion = 1.0;
    surfaceData.alpha = 1.0;
}

#endif
