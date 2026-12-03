#ifndef NINTH_AGE_HUMANOID_BODY_INPUT_INCLUDED
#define NINTH_AGE_HUMANOID_BODY_INPUT_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/SurfaceInput.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DBuffer.hlsl"

// Shared unchanged by pass or variant for SRP Batcher compatibility.
CBUFFER_START(UnityPerMaterial)
float4 _BaseMap_TexelSize;
half4 _BaseColor;
half4 _LipColor;
half _LipSmoothness;
half _LipCoverageEnabled;
half _BumpScale;
half _Smoothness;
half _Surface;
UNITY_TEXTURE_STREAMING_DEBUG_VARS;
CBUFFER_END

// Stock Lit passes use this transform; both maps always use unmodified UV0.
#define _BaseMap_ST float4(1.0, 1.0, 0.0, 0.0)

TEXTURE2D(_SkinVariationMap);
SAMPLER(sampler_SkinVariationMap);

inline void InitializeStandardLitSurfaceData(float2 uv, out SurfaceData surfaceData)
{
    surfaceData = (SurfaceData)0;
    float4 variationSample = SAMPLE_TEXTURE2D(_SkinVariationMap, sampler_SkinVariationMap, uv);
    float3 mask = saturate(variationSample.rgb);
    float3 skin = saturate(_BaseColor.rgb);
    skin *= (1.0 - 0.5 * mask.r);
    skin = lerp(skin, float3(1.0, 1.0, 1.0), 0.5 * mask.g);
    skin *= lerp(float3(1.0, 1.0, 1.0), float3(1.25, 0.80, 0.85), mask.b);
    float lipCoverage = saturate(variationSample.a) * saturate(_LipCoverageEnabled);
    surfaceData.albedo = lerp(saturate(skin), saturate(_LipColor.rgb), lipCoverage);
    surfaceData.smoothness = lerp(saturate(_Smoothness), saturate(_LipSmoothness), lipCoverage);
    surfaceData.normalTS = SampleNormal(uv, TEXTURE2D_ARGS(_BumpMap, sampler_BumpMap), _BumpScale);
    surfaceData.alpha = 1.0;
    surfaceData.occlusion = 1.0;
}

#endif
