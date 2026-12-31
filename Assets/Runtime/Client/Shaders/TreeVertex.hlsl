#ifndef NINTH_AGE_TREE_VERTEX_INCLUDED
#define NINTH_AGE_TREE_VERTEX_INCLUDED

// The mesh streams of a Tree Studio tree and the vertex stage its leaves and bark share, so both move with the same wind.
// Include after the material's constant buffer, which has to have _WindAngle and _WindStrength.
// Once weather runs, its wind (_NAWind) replaces the material's angle and strength.

#include "Weather.hlsl"

struct TreeAttributes
{
    float4 positionOS : POSITION;
    float3 normalOS : NORMAL;
    float4 baked : COLOR;          // R open sky, G height, B wind weight, A tone
    float2 uv : TEXCOORD0;
    float2 wind : TEXCOORD1;       // X wind phase, Y 1 on leaf cards, 0 on solid parts, below 0 on solid parts that glow
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct TreeVaryings
{
    float4 positionCS : SV_POSITION;
    float3 positionWS : TEXCOORD0;
    float3 normalWS : TEXCOORD1;
    float4 baked : TEXCOORD2;
    float3 uvCard : TEXCOORD3;     // Z: 1 on leaf cards
    float2 fogHash : TEXCOORD4;    // fog factor, the tree's own number
    UNITY_VERTEX_OUTPUT_STEREO
};

TreeVaryings TreeVertex(TreeAttributes input)
{
    TreeVaryings output = (TreeVaryings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
    float hash = TreeHash(TransformObjectToWorldDir(float3(1, 0, 0), false));
    float angle = _WindAngle * (PI / 180.0);
    float2 windTowards = float2(sin(angle), cos(angle));
    float windStrength = _WindStrength;
    NAWeatherWind(windTowards, windStrength);
#if defined(NA_FAR_CAPTURE)
    windStrength = 0.0;   // far impostors are captured standing still
#endif
    float3 sway = TreeWind(input.positionOS.xyz, input.baked.b, input.wind.x, input.wind.y, hash, _Time.y, windTowards, windStrength);
#if defined(TREE_IN_WATER)
    sway = TreeInWater(sway, input.positionOS.xyz, input.baked.b, input.wind.x, hash);
#endif
    output.positionWS = TransformObjectToWorld(input.positionOS.xyz) + sway;
    output.positionCS = TransformWorldToHClip(output.positionWS);
    output.normalWS = TransformObjectToWorldNormal(input.normalOS);
    output.baked = input.baked;
    output.uvCard = float3(input.uv, input.wind.y);
    output.fogHash = float2(ComputeFogFactor(output.positionCS.z), hash);
    return output;
}

#endif
