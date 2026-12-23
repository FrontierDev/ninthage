#ifndef NINTH_AGE_TERRAIN_ARRAY_SURFACE_INCLUDED
#define NINTH_AGE_TERRAIN_ARRAY_SURFACE_INCLUDED

// Paints terrain from the baked per-tile rule maps and the two material arrays. The rules come from TerrainRules.hlsl;
// this file decodes the inputs and samples at most three materials per pixel.
// Include after TerrainLitInput.hlsl and TerrainLitPasses.hlsl.

#include "TerrainRules.hlsl"

// Global, bound once.
TEXTURE2D_ARRAY(_NATerrainAlbedoHeight);     // albedo RGB (sRGB), height A
TEXTURE2D_ARRAY(_NATerrainNormalSurface);    // normal X R, normal Y G, smoothness B, AO A (linear)
SAMPLER(sampler_NATerrainAlbedoHeight);
SAMPLER(sampler_NATerrainNormalSurface);
StructuredBuffer<float4> _NATerrainMaterialProps;   // [2m] = (1 / tileSize, normalStrength, metallic, heightContrast), [2m + 1] = (tintVariation, 0, 0, 0)
float4 _NAWorldOffset;                       // the floating origin: absolute position = positionWS + xyz

// Per tile, in the terrain's splat MaterialPropertyBlock.
TEXTURE2D(_NATileFields);                    // RGBA8 linear, side FieldSide
TEXTURE2D_FLOAT(_NATileIDs);                 // whole numbers: region, rock low, rock high, raw boundary; side 33
SAMPLER(sampler_linear_clamp);
float4 _NATileOrigin;                        // tile min X, tile min Z, field spacing, field side (0 = no data bound)
float4 _NATileIDOrigin;                      // ID map min X, min Z, 16, 33

struct NATerrainLayer
{
    float3 albedo;
    float  height;
    float3 normalWS;
    float  smoothness;
    float  occlusion;
    float  metallic;
    float  heightContrast;
};

struct NATerrainArraySurface
{
    half3 albedo;
    half3 normalWS;
    half  metallic;
    half  smoothness;
    half  occlusion;
};

// The terrain's geometric world normal: the instanced per-pixel normal map when it is on, otherwise the vertex normal.
float3 NATerrainGeometricNormal(Varyings input)
{
#if defined(ENABLE_TERRAIN_PERPIXEL_NORMAL)
    float2 uv = (input.uvMainAndLM.xy / _TerrainHeightmapRecipSize.zw + 0.5f) * _TerrainHeightmapRecipSize.xy;
    return normalize(TransformObjectToWorldNormal(normalize(
        SAMPLE_TEXTURE2D(_TerrainNormalmapTexture, sampler_TerrainNormalmapTexture, uv).rgb * 2 - 1)));
#else
    return normalize(input.normal.xyz);
#endif
}

float3 NAUnpackArrayNormal(float4 normalSurface, float strength)
{
    float2 xy = (normalSurface.rg * 2.0 - 1.0) * strength;
    return float3(xy, sqrt(saturate(1.0 - dot(xy, xy))));
}

// Whiteout blends of a tangent-space normal with the world normal for each projection axis.
float3 NAWhiteoutY(float3 t, float3 n) { t = float3(t.xy + n.xz, abs(t.z) * n.y); return t.xzy; }
float3 NAWhiteoutX(float3 t, float3 n) { t = float3(t.xy + n.zy, abs(t.z) * n.x); return t.zyx; }
float3 NAWhiteoutZ(float3 t, float3 n) { t = float3(t.xy + n.xy, abs(t.z) * n.z); return t.xyz; }

// One material: a top projection and, on slopes, one side projection. Gradients are explicit, so the samples are safe
// inside the per-pixel branches. With full == false only the normal-surface array is read.
NATerrainLayer NASampleTerrainLayer(uint id, float3 positionWS, float2 absoluteXZ, float3 n, float3 dpdx, float3 dpdy, bool full)
{
    NATerrainLayer layer;
    layer.albedo = float3(1.0, 0.0, 1.0);   // a missing material draws magenta
    layer.height = 0.0;
    layer.normalWS = n;
    layer.smoothness = 0.0;
    layer.occlusion = 1.0;
    layer.metallic = 0.0;
    layer.heightContrast = 0.0;
    if (id == NA_RULE_MISSING) return layer;

    float4 props = _NATerrainMaterialProps[2 * id];
    float tintVariation = _NATerrainMaterialProps[2 * id + 1].x;
    float t = props.x;
    float tileSize = 1.0 / t;
    float3 p = positionWS + float3(fmod(_NAWorldOffset.x, tileSize), 0.0, fmod(_NAWorldOffset.z, tileSize));

    float sideWeight = 1.0 - smoothstep(0.75, 0.9, abs(n.y));
    float topWeight = 1.0 - sideWeight;
    bool sideIsX = abs(n.x) > abs(n.z);

    float2 topUV = p.xz * t;
    float2 topDX = dpdx.xz * t, topDY = dpdy.xz * t;
    float4 normalSurfaceTop = SAMPLE_TEXTURE2D_ARRAY_GRAD(_NATerrainNormalSurface, sampler_NATerrainNormalSurface, topUV, id, topDX, topDY);
    float3 normal = topWeight * NAWhiteoutY(NAUnpackArrayNormal(normalSurfaceTop, props.y), n);
    float smoothness = topWeight * normalSurfaceTop.b;
    float occlusion = topWeight * normalSurfaceTop.a;
    float4 albedoHeight = 0.0;
    if (full) albedoHeight = topWeight * SAMPLE_TEXTURE2D_ARRAY_GRAD(_NATerrainAlbedoHeight, sampler_NATerrainAlbedoHeight, topUV, id, topDX, topDY);

    [branch]
    if (sideWeight > 0.0)
    {
        float2 sideUV = (sideIsX ? p.zy : p.xy) * t;
        float2 sideDX = (sideIsX ? dpdx.zy : dpdx.xy) * t, sideDY = (sideIsX ? dpdy.zy : dpdy.xy) * t;
        float4 normalSurfaceSide = SAMPLE_TEXTURE2D_ARRAY_GRAD(_NATerrainNormalSurface, sampler_NATerrainNormalSurface, sideUV, id, sideDX, sideDY);
        float3 sideNormal = NAUnpackArrayNormal(normalSurfaceSide, props.y);
        normal += sideWeight * (sideIsX ? NAWhiteoutX(sideNormal, n) : NAWhiteoutZ(sideNormal, n));
        smoothness += sideWeight * normalSurfaceSide.b;
        occlusion += sideWeight * normalSurfaceSide.a;
        if (full) albedoHeight += sideWeight * SAMPLE_TEXTURE2D_ARRAY_GRAD(_NATerrainAlbedoHeight, sampler_NATerrainAlbedoHeight, sideUV, id, sideDX, sideDY);
    }

    layer.normalWS = normalize(normal);
    layer.smoothness = smoothness;
    layer.occlusion = occlusion;
    layer.metallic = props.z;
    layer.heightContrast = props.w;
    layer.height = albedoHeight.a;
    layer.albedo = albedoHeight.rgb * (1.0 + (NARuleValueNoise(absoluteXZ / 24.0, 300u + id) - 0.5) * 2.0 * tintVariation);
    return layer;
}

NATerrainArraySurface NASampleTerrainArraySurface(Varyings input, bool full)
{
    float3 dpdx = ddx(input.positionWS);
    float3 dpdy = ddy(input.positionWS);
    float3 n = NATerrainGeometricNormal(input);

    NATerrainArraySurface surface;
    surface.albedo = 0.5h;   // no data bound for this tile: flat neutral grey
    surface.normalWS = (half3)n;
    surface.metallic = 0.0h;
    surface.smoothness = 0.0h;
    surface.occlusion = 1.0h;
    if (_NATileOrigin.w == 0.0) return surface;

    float3 absolutePosition = input.positionWS + _NAWorldOffset.xyz;
    float2 fieldUV = ((absolutePosition.xz - _NATileOrigin.xy) / _NATileOrigin.z + 0.5) / _NATileOrigin.w;
    NATerrainRuleFields fields = NADecodeRuleFields(SAMPLE_TEXTURE2D_LOD(_NATileFields, sampler_linear_clamp, fieldUV, 0));

    float2 jittered = absolutePosition.xz + NARuleBorderJitter(absolutePosition.xz);
    int2 idCell = (int2)clamp(round((jittered - _NATileIDOrigin.xy) / _NATileIDOrigin.z), 0.0, _NATileIDOrigin.w - 1.0);
    NATerrainRuleIDs ids = NADecodeRuleIDs((uint4)round(LOAD_TEXTURE2D(_NATileIDs, idCell)));

    NATerrainRuleResult r = NAEvaluateTerrainRules(absolutePosition, n, fields, ids, 3);

    // Height blend over the used materials, or plain rule weights when only the normal is needed.
    NATerrainLayer layers[3];
    float blend[3];
    float best = -1e9;
    [unroll]
    for (uint i = 0; i < 3; i++)
    {
        bool used = r.weights[i] > 0.01;
        layers[i] = NASampleTerrainLayer(used ? r.materials[i] : (uint)NA_RULE_MISSING, input.positionWS, absolutePosition.xz, n, dpdx, dpdy, full);
        blend[i] = used ? (full ? r.weights[i] + layers[i].height * layers[i].heightContrast : r.weights[i]) : -1e9;
        best = max(best, blend[i]);
    }

    float3 albedo = 0.0, normal = 0.0;
    float metallic = 0.0, smoothness = 0.0, occlusion = 0.0, sum = 0.0;
    [unroll]
    for (uint j = 0; j < 3; j++)
    {
        float w = blend[j] > -1e8 ? (full ? max(blend[j] - best + 0.2, 0.0) : blend[j]) : 0.0;
        albedo += w * layers[j].albedo;
        normal += w * layers[j].normalWS;
        metallic += w * layers[j].metallic;
        smoothness += w * layers[j].smoothness;
        occlusion += w * layers[j].occlusion;
        sum += w;
    }
    float inverse = 1.0 / max(sum, 1e-4);
    surface.albedo = (half3)(albedo * inverse);
    surface.normalWS = (half3)normalize(normal * inverse + n * 1e-5);
    surface.metallic = (half)(metallic * inverse);
    surface.smoothness = (half)(smoothness * inverse);
    surface.occlusion = (half)(occlusion * inverse);
    return surface;
}

void NinthAgeTerrainArrayFragment(
    Varyings input,
    out half4 outColor : SV_Target0
#if defined(_WRITE_RENDERING_LAYERS)
    , out uint outRenderingLayers : SV_Target1
#endif
)
{
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
#if defined(_ALPHATEST_ON)
    ClipHoles(input.uvMainAndLM.xy);
#endif

    NATerrainArraySurface surface = NASampleTerrainArraySurface(input, true);

    InputData inputData;
    InitializeInputData(input, half3(0.0h, 0.0h, 1.0h), inputData);
    inputData.normalWS = surface.normalWS;
    SetupTerrainDebugTextureData(inputData, input.uvMainAndLM.xy);

#if defined(_DBUFFER)
    half3 decalSpecular = half3(0.0h, 0.0h, 0.0h);
    ApplyDecal(input.clipPos, surface.albedo, decalSpecular,
               inputData.normalWS, surface.metallic,
               surface.occlusion, surface.smoothness);
#endif

    InitializeBakedGIData(input, inputData);

    half4 colour = UniversalFragmentPBR(
        inputData, surface.albedo, surface.metallic,
        half3(0.0h, 0.0h, 0.0h), surface.smoothness,
        surface.occlusion, half3(0.0h, 0.0h, 0.0h),
        1.0h);

    SplatmapFinalColor(colour, inputData.fogCoord);
    outColor = half4(colour.rgb, 1.0h);

#if defined(_WRITE_RENDERING_LAYERS)
    outRenderingLayers = EncodeMeshRenderingLayer();
#endif
}

void NinthAgeTerrainArrayDepthNormalsFragment(
    Varyings input,
    out half4 outNormalWS : SV_Target0
#if defined(_WRITE_RENDERING_LAYERS)
    , out uint outRenderingLayers : SV_Target1
#endif
)
{
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
#if defined(_ALPHATEST_ON)
    ClipHoles(input.uvMainAndLM.xy);
#endif
    NATerrainArraySurface surface = NASampleTerrainArraySurface(input, false);
    outNormalWS = half4(surface.normalWS, 0.0h);
#if defined(_WRITE_RENDERING_LAYERS)
    outRenderingLayers = EncodeMeshRenderingLayer();
#endif
}

#endif
