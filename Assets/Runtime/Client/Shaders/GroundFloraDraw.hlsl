#ifndef NINTH_AGE_GROUND_FLORA_DRAW_INCLUDED
#define NINTH_AGE_GROUND_FLORA_DRAW_INCLUDED

// The pass that draws ground flowers and mushrooms, in the game (GroundFlora.shader) and in the Tree Studio (GroundFloraPreview.shader,
// which defines FLORA_PREVIEW and takes the plants from a mesh). Lit by URP as flowers and trees are.

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
#include "Weather.hlsl"
#include "GroundFlora.hlsl"

#define FLORA_DETAIL_ENDS 9.0   // metres from which petals and gills are no longer cut out
#define FLORA_THROUGH 0.9       // how strongly the sun shines through petals and leaves

#if defined(FLORA_PREVIEW)
float4 _FloraNumbers[FLORA_STRIDE];
FloraKind FloraKindOf(uint index) { return FloraRead(_FloraNumbers); }

struct FloraAttributes
{
    float4 positionOS : POSITION;   // of the root
    float4 plant : TEXCOORD0;       // which vertex, the plant's own number 0..1, size, level
    float4 stand : TEXCOORD1;       // bend X and Z, turn, height
};
#else
#define UNITY_INDIRECT_DRAW_ARGS IndirectDrawIndexedArgs
#include "UnityIndirect.cginc"
StructuredBuffer<FloraPlant> _FloraPlants;
StructuredBuffer<float4> _FloraKinds;
float4 _TerrainOrigin;
float4 _FloraDraw;                  // level
FloraKind FloraKindOf(uint index)
{
    float4 v[FLORA_STRIDE];
    [unroll] for (uint i = 0u; i < FLORA_STRIDE; i++) v[i] = _FloraKinds[index * FLORA_STRIDE + i];
    return FloraRead(v);
}
#endif

struct FloraVaryings
{
    float4 positionCS : SV_POSITION;
    float3 positionWS : TEXCOORD0;
    float3 normalWS : TEXCOORD1;
    float4 surface : TEXCOORD2;     // part, across, the plant's own number
    nointerpolation uint kind : TEXCOORD3;
    float2 fogOpen : TEXCOORD4;     // fog factor, how much of the sky is seen
};

FloraVaryings FloraShade(FloraKind k, FloraPlant plant, uint id, uint level, float3 rootWS)
{
    FloraVaryings o;
    float own = float(plant.kindSeed >> 16) / 65535.0;
    FloraVertex v = FloraBuild(k, plant, id, level, _WorldSpaceCameraPos - rootWS);
    o.positionWS = rootWS + v.position;
    o.positionCS = TransformWorldToHClip(o.positionWS);
    o.normalWS = v.normal;
    o.surface = float4(v.part, v.across, own);
    o.kind = plant.kindSeed & 0xFFFFu;
    o.fogOpen = float2(ComputeFogFactor(o.positionCS.z), lerp(0.5, 1.0, saturate(v.position.y / 0.15)));   // the grass round it hides the sky
    return o;
}

#if defined(FLORA_PREVIEW)
FloraVaryings FloraVertexProgram(FloraAttributes input)
{
    FloraPlant plant;
    plant.rootHeight = float4(0.0, 0.0, 0.0, input.stand.w);
    plant.kindSeed = (uint)(input.plant.y * 65535.0) << 16;
    plant.sizeWide = FloraPack(float2(input.plant.z, 1.0));
    float sway = _WindStrength * (0.5 + 0.5 * sin(_Time.y * 1.7 + input.plant.y * 6.28));
    plant.bend = FloraPack(input.stand.xy + float2(0.5, 0.3) * sway);
    plant.turn = FloraPack(float2(input.stand.z, 0.0));
    return FloraShade(FloraKindOf(0u), plant, (uint)(input.plant.x + 0.5), (uint)(input.plant.w + 0.5), TransformObjectToWorld(input.positionOS.xyz));
}
#else
FloraVaryings FloraVertexProgram(uint vertexID : SV_VertexID, uint instanceID : SV_InstanceID)
{
    InitIndirectDrawArgs(0);
    FloraPlant plant = _FloraPlants[GetIndirectInstanceID(instanceID)];
    return FloraShade(FloraKindOf(plant.kindSeed & 0xFFFFu), plant, GetIndirectVertexID(vertexID), (uint)_FloraDraw.x, plant.rootHeight.xyz + _TerrainOrigin.xyz);
}
#endif

half4 FloraFragment(FloraVaryings input) : SV_Target
{
    FloraKind k = FloraKindOf(input.kind);
    float3 viewWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
    float3 normalWS = normalize(input.normalWS);
    bool under = dot(normalWS, viewWS) < 0.0;
    if (under) normalWS = -normalWS;
    float away = distance(_WorldSpaceCameraPos, input.positionWS), cut, thin;
    float near = 1.0 - smoothstep(FLORA_DETAIL_ENDS * 0.55, FLORA_DETAIL_ENDS, away);
    float3 albedo = FloraSurface(k, input.surface.x, input.surface.yz, input.surface.w, under, near, cut, thin);
    clip(cut);

    float4 shadowCoord = TransformWorldToShadowCoord(input.positionWS + normalWS * 0.03);
    InputData inputData = (InputData)0;
    inputData.positionWS = input.positionWS;
    inputData.positionCS = input.positionCS;
    inputData.normalWS = normalWS;
    inputData.viewDirectionWS = viewWS;
    inputData.shadowCoord = shadowCoord;
    inputData.fogCoord = input.fogOpen.x;
    inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);
    inputData.shadowMask = half4(1.0h, 1.0h, 1.0h, 1.0h);
    float4 wet = NAWeatherWet(input.positionWS, normalWS, 0.15, albedo, k.form > 0.5 && k.form < 1.5 ? 0.3 : 0.12);
    albedo = wet.rgb;
    inputData.bakedGI = SampleSH(normalWS) * (half)NAWeatherSkyLightScale(input.positionWS);
    half4 colour = UniversalFragmentPBR(inputData, albedo, 0.0h, half3(0.0h, 0.0h, 0.0h), (half)wet.a, (half)input.fogOpen.y, half3(0.0h, 0.0h, 0.0h), 1.0h);
    Light sun = GetMainLight(shadowCoord);
    float through = saturate(dot(-normalWS, sun.direction)) * 0.6 + 0.4 * pow(saturate(dot(-viewWS, sun.direction)), 3.0);
    colour.rgb += albedo * sun.color * (sun.shadowAttenuation * thin * through * FLORA_THROUGH * input.fogOpen.y);
    colour.rgb = MixFog(colour.rgb, input.fogOpen.x);
    return half4(colour.rgb, 1.0h);
}

#endif
