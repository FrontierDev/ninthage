#ifndef NINTH_AGE_TREE_FOLIAGE_INCLUDED
#define NINTH_AGE_TREE_FOLIAGE_INCLUDED

// What every pass of TreeFoliage.shader shares.

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#if defined(LOD_FADE_CROSSFADE)
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/LODCrossFade.hlsl"
#endif
#include "TreeShading.hlsl"

TEXTURE2D(_LeafMask);
SAMPLER(sampler_LeafMask);

CBUFFER_START(UnityPerMaterial)
    float4 _DarkColor, _MidColor, _LightColor, _TipColor, _GlowColor;
    float _Cutoff, _Transmission, _WindAngle, _WindStrength, _GlowStrength;
CBUFFER_END

#include "TreeVertex.hlsl"

// Cuts the leaf shapes out of a card and fades between distance levels. Returns the tone of the leaf that is left.
float TreeCutLeaves(TreeVaryings input)
{
#if defined(LOD_FADE_CROSSFADE)
    LODFadeCrossFade(input.positionCS);
#endif
    float2 mask = SAMPLE_TEXTURE2D(_LeafMask, sampler_LeafMask, input.uvCard.xy).rg;
    float3 flatNormal = normalize(cross(ddx(input.positionWS), ddy(input.positionWS)));
    float facing = abs(dot(flatNormal, GetWorldSpaceNormalizeViewDir(input.positionWS)));
    if (input.uvCard.z > 0.5) clip(mask.r - TreeCardCutoff(facing, _Cutoff));
    return lerp(0.35, mask.g, saturate(input.uvCard.z));   // below 0 on solid parts that glow
}

#endif
