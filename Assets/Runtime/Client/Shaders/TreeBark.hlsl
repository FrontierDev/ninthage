#ifndef NINTH_AGE_TREE_BARK_INCLUDED
#define NINTH_AGE_TREE_BARK_INCLUDED

// What every pass of TreeBark.shader shares.

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#if defined(LOD_FADE_CROSSFADE)
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/LODCrossFade.hlsl"
#endif
#include "TreeShading.hlsl"

TEXTURE2D(_BarkMap);
SAMPLER(sampler_BarkMap);

CBUFFER_START(UnityPerMaterial)
    float4 _DarkColor, _LightColor, _GlowColor;
    float _WindAngle, _WindStrength, _GlowStrength;
CBUFFER_END

#include "TreeVertex.hlsl"

#endif
