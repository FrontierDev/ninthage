#ifndef NINTH_AGE_FLOWER_INCLUDED
#define NINTH_AGE_FLOWER_INCLUDED

// What every pass of Flower.shader shares.

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#if defined(LOD_FADE_CROSSFADE)
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/LODCrossFade.hlsl"
#endif
#include "TreeShading.hlsl"
#include "FlowerShading.hlsl"

CBUFFER_START(UnityPerMaterial)
    float4 _DarkColor, _MidColor, _LightColor, _TipColor;
    float4 _StemDarkColor, _StemLightColor;
    float4 _PetalFootColor, _PetalMidColor, _PetalTipColor;
    float4 _HeartDarkColor, _HeartLightColor;
    float4 _GlowColor;
    float _Stripe, _GlowStrength, _GlowSpread;
    float _Transmission, _WindAngle, _WindStrength, _Current;
CBUFFER_END

// The rivers' clock, which runs faster after rain: X its seconds, W 1 once the weather sets it (see TerrainWater.shader).
float4 _NARiverFlow;

// Plants under water ride the current and feel no wind. Downstream is their own +X.
#define TREE_IN_WATER
float3 TreeInWater(float3 inAir, float3 positionOS, float weight, float phase, float hash)
{
    float2 downstream = normalize(TransformObjectToWorldDir(float3(1, 0, 0), false).xz + float2(1e-5, 0));
    float clock = _NARiverFlow.w > 0.5 ? _NARiverFlow.x : _Time.y;
    return _Current > 0.5 ? WaterSway(positionOS, weight, phase, hash, clock, downstream, _WindStrength) : inAir;
}

#include "TreeVertex.hlsl"   // for flowers, UV0 is: X the part, Y 0 in the middle of a petal .. 1 at its edge

void FlowerFade(TreeVaryings input)
{
#if defined(LOD_FADE_CROSSFADE)
    LODFadeCrossFade(input.positionCS);
#endif
}

FlowerColours FlowerPalette()
{
    FlowerColours c;
    c.leafDark = _DarkColor.rgb;
    c.leafMid = _MidColor.rgb;
    c.leafLight = _LightColor.rgb;
    c.leafTip = _TipColor.rgb;
    c.stemDark = _StemDarkColor.rgb;
    c.stemLight = _StemLightColor.rgb;
    c.petalFoot = _PetalFootColor.rgb;
    c.petalMid = _PetalMidColor.rgb;
    c.petalTip = _PetalTipColor.rgb;
    c.heartDark = _HeartDarkColor.rgb;
    c.heartLight = _HeartLightColor.rgb;
    c.stripe = _Stripe;
    return c;
}

#endif
