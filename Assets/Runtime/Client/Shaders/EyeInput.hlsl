#ifndef NINTH_AGE_EYE_INPUT_INCLUDED
#define NINTH_AGE_EYE_INPUT_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/SurfaceInput.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DBuffer.hlsl"

// Identical material layout in every pass and variant.
CBUFFER_START(UnityPerMaterial)
float4 _BaseMap_TexelSize;
half4 _IrisColor;
half4 _ScleraColor;
half _BumpScale;
half _Smoothness;
half _Surface;
UNITY_TEXTURE_STREAMING_DEBUG_VARS;
CBUFFER_END

// URP's forward and depth-normal passes share identity UV0 and clamped normal strength.
#define _BaseMap_ST float4(1.0, 1.0, 0.0, 0.0)
#define _BumpScale saturate(_BumpScale)

TEXTURE2D(_EyeMask);
SAMPLER(sampler_EyeMask);

inline void InitializeStandardLitSurfaceData(float2 uv, out SurfaceData surfaceData)
{
    surfaceData = (SurfaceData)0;
    float3 baseRGB = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, uv).rgb;
    float2 mask = SAMPLE_TEXTURE2D(_EyeMask, sampler_EyeMask, uv).rg;
    float iris = saturate(mask.r);
    float sclera = min(saturate(mask.g), 1.0 - iris);
    float untinted = 1.0 - iris - sclera;
    float3 tint = untinted.xxx + iris * _IrisColor.rgb + sclera * _ScleraColor.rgb;
    surfaceData.albedo = baseRGB * tint;
    surfaceData.normalTS = SampleNormal(uv, TEXTURE2D_ARGS(_BumpMap, sampler_BumpMap), _BumpScale);
    surfaceData.smoothness = saturate(_Smoothness);
    surfaceData.occlusion = 1.0;
    surfaceData.alpha = 1.0;
}

#endif
