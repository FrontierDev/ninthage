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
TEXTURE2D(_NATileControl);                   // Auto-Paint control map: material ids in R, G, B (255 = none), 257 x 257, point
TEXTURE2D(_NATileWeights);                   // their weights in R, G, B
float4 _NATileControlParams;                 // tile min X, tile min Z, texel spacing 1, side 257; all zero when none is bound

// Region borders: warp the lookup position at two scales, then blend the two strongest regions of the 2 x 2 ID texels.
#define NA_BORDER_JITTER_SCALE 0.6
#define NA_BORDER_WARP_METRES 12.0
#define NA_BORDER_WARP_CELL_METRES 24.0
#define NA_BORDER_BLEND_START 0.35
#define NA_BORDER_BLEND_END 0.65

// Distance detail: a larger-scale copy of each material fades in with distance.
#define NA_FAR_UV_DIVISOR 6.0
#define NA_FAR_START_METRES 40.0
#define NA_FAR_END_METRES 160.0
#define NA_FAR_NORMAL_FADE 0.6

// Large-scale variation of the final albedo.
#define NA_MACRO_LARGE_METRES 180.0
#define NA_MACRO_MEDIUM_METRES 45.0
#define NA_MACRO_SATURATION_METRES 300.0
#define NA_MACRO_LARGE_WEIGHT 0.6
#define NA_MACRO_DARKEST 0.82
#define NA_MACRO_LIGHTEST 1.12
#define NA_MACRO_SATURATION 0.08

// Anti-tiling and side projection follow the Ninth Age/Terrain shader.
#define NA_STOCHASTIC_START_METRES 35.0
#define NA_STOCHASTIC_END_METRES 65.0
#define NA_SIDE_COS_FULL 0.573576436    // cos 55 degrees
#define NA_SIDE_COS_NONE 0.866025404    // cos 30 degrees
#define NA_SIDE_FADE_START_METRES 40.0
#define NA_SIDE_FADE_END_METRES 80.0

struct NAStochasticPatch
{
    float2 offset0;
    float2 offset1;
    float2 offset2;
    float3 weights;
};

// From TerrainSurface.hlsl (NinthAgePatchOffset / NinthAgeGetStochasticPatch), renamed.
float2 NAPatchOffset(float2 vertex)
{
    // Physical lattice vertex coordinates in half-column / row units.
    float2 key = float2(2.0 * vertex.x + vertex.y, vertex.y);
    float2 period = float2(64.0, 32.0);
    key -= floor(key / period) * period;

    // Deterministic bounded hash; no texture or trigonometric hash needed.
    float3 h = frac(float3(key.x, key.y, key.x) *
                    float3(0.1031, 0.1030, 0.0973));
    h += dot(h, h.yzx + 33.33);
    return frac((h.xx + h.yz) * h.zy) - 0.5;
}

NAStochasticPatch NAGetStochasticPatch(float2 position)
{
    float2 grid = float2(position.x - 0.5 * position.y,
                         position.y) / 8.0;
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

    // Smooth each contribution; a shared edge uses the same two
    // vertex offsets and identical weights on either side.
    w = saturate(w);
    w = w * w * (3.0 - 2.0 * w);
    w /= max(dot(w, float3(1.0, 1.0, 1.0)), 1e-6);

    NAStochasticPatch patch;
    patch.offset0 = NAPatchOffset(v0);
    patch.offset1 = NAPatchOffset(v1);
    patch.offset2 = NAPatchOffset(v2);
    patch.weights = w;
    return patch;
}

// What is shared by every material of one pixel.
struct NAProjectionSetup
{
    float3 dpdx;
    float3 dpdy;
    float  sideWeight;            // 0 on flat and mid slopes and beyond 80 m
    bool   sideIsX;
    float  far;                   // distance detail blend
    float  stochastic;            // anti-tiling strength, 1 near and 0 beyond 65 m
    NAStochasticPatch topPatch;
    NAStochasticPatch sidePatch;
};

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

// One array sample, or three offset samples blended by the lattice patch and lerped with the plain sample by strength.
float4 NASampleArrayStochastic(TEXTURE2D_ARRAY_PARAM(tex, samp), float2 uv, uint id, float2 dx, float2 dy,
    NAStochasticPatch patch, float strength)
{
    [branch]
    if (strength <= 0.0)
        return SAMPLE_TEXTURE2D_ARRAY_GRAD(tex, samp, uv, id, dx, dy);

    float4 value =
        patch.weights.x * SAMPLE_TEXTURE2D_ARRAY_GRAD(tex, samp, uv + patch.offset0, id, dx, dy) +
        patch.weights.y * SAMPLE_TEXTURE2D_ARRAY_GRAD(tex, samp, uv + patch.offset1, id, dx, dy) +
        patch.weights.z * SAMPLE_TEXTURE2D_ARRAY_GRAD(tex, samp, uv + patch.offset2, id, dx, dy);

    [branch]
    if (strength >= 1.0)
        return value;
    return lerp(SAMPLE_TEXTURE2D_ARRAY_GRAD(tex, samp, uv, id, dx, dy), value, strength);
}

float4 NASampleNormalSurface(float2 uv, uint id, float2 dx, float2 dy, NAStochasticPatch patch, float strength)
{
    return NASampleArrayStochastic(TEXTURE2D_ARRAY_ARGS(_NATerrainNormalSurface, sampler_NATerrainNormalSurface),
        uv, id, dx, dy, patch, strength);
}

float4 NASampleAlbedoHeight(float2 uv, uint id, float2 dx, float2 dy, NAStochasticPatch patch, float strength)
{
    return NASampleArrayStochastic(TEXTURE2D_ARRAY_ARGS(_NATerrainAlbedoHeight, sampler_NATerrainAlbedoHeight),
        uv, id, dx, dy, patch, strength);
}

// One material: a top projection and, on steep near slopes, one side projection. Gradients are explicit, so the samples are
// safe inside the per-pixel branches. With full == false only the normal-surface array is read.
NATerrainLayer NASampleTerrainLayer(uint id, float3 positionWS, float2 absoluteXZ, float3 n, NAProjectionSetup s, bool full)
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
    float normalStrength = props.y * (1.0 - NA_FAR_NORMAL_FADE * s.far);
    float3 p = positionWS + float3(fmod(_NAWorldOffset.x, tileSize), 0.0, fmod(_NAWorldOffset.z, tileSize));

    float topWeight = 1.0 - s.sideWeight;
    float3 normal = 0.0;
    float smoothness = 0.0, occlusion = 0.0;
    float4 albedoHeight = 0.0;

    [branch]
    if (topWeight > 0.0)
    {
        float2 topUV = p.xz * t;
        float2 topDX = s.dpdx.xz * t, topDY = s.dpdy.xz * t;
        float4 normalSurfaceTop = NASampleNormalSurface(topUV, id, topDX, topDY, s.topPatch, s.stochastic);
        normal = topWeight * NAWhiteoutY(NAUnpackArrayNormal(normalSurfaceTop, normalStrength), n);
        smoothness = topWeight * normalSurfaceTop.b;
        occlusion = topWeight * normalSurfaceTop.a;
        if (full)
        {
            float4 near = NASampleAlbedoHeight(topUV, id, topDX, topDY, s.topPatch, s.stochastic);
            if (s.far > 0.0)
            {
                float3 far = SAMPLE_TEXTURE2D_ARRAY_GRAD(_NATerrainAlbedoHeight, sampler_NATerrainAlbedoHeight,
                    topUV / NA_FAR_UV_DIVISOR, id, topDX / NA_FAR_UV_DIVISOR, topDY / NA_FAR_UV_DIVISOR).rgb;
                near.rgb = lerp(near.rgb, lerp(near.rgb, far, 0.5), s.far);
            }
            albedoHeight = topWeight * near;
        }
    }

    [branch]
    if (s.sideWeight > 0.0)
    {
        float2 sideUV = (s.sideIsX ? p.zy : p.xy) * t;
        float2 sideDX = (s.sideIsX ? s.dpdx.zy : s.dpdx.xy) * t, sideDY = (s.sideIsX ? s.dpdy.zy : s.dpdy.xy) * t;
        float4 normalSurfaceSide = NASampleNormalSurface(sideUV, id, sideDX, sideDY, s.sidePatch, s.stochastic);
        float3 sideNormal = NAUnpackArrayNormal(normalSurfaceSide, normalStrength);
        normal += s.sideWeight * (s.sideIsX ? NAWhiteoutX(sideNormal, n) : NAWhiteoutZ(sideNormal, n));
        smoothness += s.sideWeight * normalSurfaceSide.b;
        occlusion += s.sideWeight * normalSurfaceSide.a;
        if (full) albedoHeight += s.sideWeight * NASampleAlbedoHeight(sideUV, id, sideDX, sideDY, s.sidePatch, s.stochastic);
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

// The three heaviest accumulated materials, renormalised; unused entries are NA_RULE_MISSING.
NATerrainRuleResult NASelectTopThree(uint ids[NA_RULE_CANDIDATES], float weights[NA_RULE_CANDIDATES], uint count)
{
    NATerrainRuleResult result = (NATerrainRuleResult)0;
    uint taken = 0;
    float sum = 0.0;
    [unroll]
    for (uint m = 0; m < 3; m++) { result.materials[m] = NA_RULE_MISSING; result.weights[m] = 0.0; }
    [unroll]
    for (uint k = 0; k < 3; k++)
    {
        int best = -1;
        float bestWeight = 0.0;
        for (uint c = 0; c < count; c++)
            if ((taken & (1u << c)) == 0 && weights[c] > bestWeight) { best = (int)c; bestWeight = weights[c]; }
        if (best < 0) break;
        taken |= 1u << best;
        result.materials[k] = ids[best];
        result.weights[k] = bestWeight;
        sum += bestWeight;
    }
    if (sum > 0.0)
        for (uint w = 0; w < 3; w++) result.weights[w] /= sum;
    else
        result.weights[0] = 1.0;
    return result;
}

// Blends two rule results: weights of equal material ids add, the top three are kept and renormalised.
// t weights a, 1 - t weights b.
NATerrainRuleResult NAMergeRuleResults(NATerrainRuleResult a, NATerrainRuleResult b, float t)
{
    uint ids[NA_RULE_CANDIDATES];
    float weights[NA_RULE_CANDIDATES];
    for (uint z = 0; z < NA_RULE_CANDIDATES; z++) { ids[z] = 0; weights[z] = 0.0; }
    uint count = 0;
    [unroll]
    for (uint i = 0; i < 3; i++)
    {
        NARuleAccumulate(ids, weights, count, a.materials[i], a.weights[i] * t);
        NARuleAccumulate(ids, weights, count, b.materials[i], b.weights[i] * (1.0 - t));
    }
    NATerrainRuleResult result = NASelectTopThree(ids, weights, count);
    result.dominantSlot = a.dominantSlot;
    return result;
}

uint4 NALoadTileIDs(int2 cell)
{
    return (uint4)round(LOAD_TEXTURE2D(_NATileIDs, clamp(cell, 0, (int)_NATileIDOrigin.w - 1)));
}

// Auto-Paint's control map: the 2 x 2 texels around the position, up to 12 (id, bilinear x weight) pairs, equal ids merged.
NATerrainRuleResult NAControlLookup(float2 absoluteXZ)
{
    float2 t = (absoluteXZ - _NATileControlParams.xy) / _NATileControlParams.z;
    float2 base = clamp(floor(t), 0.0, 255.0);
    float2 f = saturate(t - base);
    int2 i0 = (int2)base;
    float bilinear[4] = { (1.0 - f.x) * (1.0 - f.y), f.x * (1.0 - f.y), (1.0 - f.x) * f.y, f.x * f.y };

    uint ids[NA_RULE_CANDIDATES];
    float weights[NA_RULE_CANDIDATES];
    for (uint z = 0; z < NA_RULE_CANDIDATES; z++) { ids[z] = 0; weights[z] = 0.0; }
    uint count = 0;
    [unroll]
    for (uint k = 0; k < 4; k++)
    {
        int2 texel = i0 + int2(k & 1, k >> 1);
        float4 control = LOAD_TEXTURE2D(_NATileControl, texel);
        float4 weight = LOAD_TEXTURE2D(_NATileWeights, texel);
        [unroll]
        for (uint c = 0; c < 3; c++)
        {
            uint id = (uint)round(control[c] * 255.0);
            if (id != 255) NARuleAccumulate(ids, weights, count, id, bilinear[k] * weight[c]);
        }
    }
    NATerrainRuleResult result = NASelectTopThree(ids, weights, count);
    result.dominantSlot = 0;
    return result;
}

// The per-pixel rule evaluation for tiles without a control map.
NATerrainRuleResult NAEvaluateRulePath(float3 absolutePosition, float3 n)
{
    float2 absoluteXZ = absolutePosition.xz;
    float2 fieldUV = ((absoluteXZ - _NATileOrigin.xy) / _NATileOrigin.z + 0.5) / _NATileOrigin.w;
    NATerrainRuleFields fields = NADecodeRuleFields(SAMPLE_TEXTURE2D_LOD(_NATileFields, sampler_linear_clamp, fieldUV, 0));

    // Region borders: two-scale domain warp, then the 2 x 2 ID texels around the warped position.
    float2 warped = absoluteXZ + NA_BORDER_JITTER_SCALE * NARuleBorderJitter(absoluteXZ)
        + NA_BORDER_WARP_METRES * (float2(NARuleValueNoise(absoluteXZ / NA_BORDER_WARP_CELL_METRES, 501u),
                                           NARuleValueNoise(absoluteXZ / NA_BORDER_WARP_CELL_METRES, 502u)) - 0.5);
    float2 grid = (warped - _NATileIDOrigin.xy) / _NATileIDOrigin.z;
    int2 cell = (int2)floor(grid);
    float2 f = grid - cell;
    uint4 texel[4] = { NALoadTileIDs(cell), NALoadTileIDs(cell + int2(1, 0)), NALoadTileIDs(cell + int2(0, 1)), NALoadTileIDs(cell + int2(1, 1)) };
    float texelWeight[4] = { (1.0 - f.x) * (1.0 - f.y), f.x * (1.0 - f.y), (1.0 - f.x) * f.y, f.x * f.y };

    // A texel's identity is its region and rock entries; its summed weight is that of every texel sharing them.
    float summed[4];
    uint first = 0;
    [unroll]
    for (uint i = 0; i < 4; i++)
    {
        summed[i] = 0.0;
        [unroll]
        for (uint j = 0; j < 4; j++)
            if (all(texel[j].xyz == texel[i].xyz)) summed[i] += texelWeight[j];
        if (summed[i] > summed[first]) first = i;
    }
    int second = -1;
    float secondWeight = 0.0;
    [unroll]
    for (uint k = 0; k < 4; k++)
        if (any(texel[k].xyz != texel[first].xyz) && summed[k] > secondWeight) { second = (int)k; secondWeight = summed[k]; }

    NATerrainRuleResult r = NAEvaluateTerrainRules(absolutePosition, n, fields, NADecodeRuleIDs(texel[first]), 3);
    if (second >= 0)
    {
        float blend = smoothstep(NA_BORDER_BLEND_START, NA_BORDER_BLEND_END, summed[first]);
        if (blend < 1.0)
        {
            NATerrainRuleResult other = NAEvaluateTerrainRules(absolutePosition, n, fields, NADecodeRuleIDs(texel[second]), 3);
            r = NAMergeRuleResults(r, other, blend);
        }
    }
    return r;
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
    bool controlled = _NATileControlParams.w > 0.0;
    if (!controlled && _NATileOrigin.w == 0.0) return surface;

    float3 absolutePosition = input.positionWS + _NAWorldOffset.xyz;
    float2 absoluteXZ = absolutePosition.xz;
    NATerrainRuleResult r;
    [branch]
    if (controlled) r = NAControlLookup(absoluteXZ);
    else r = NAEvaluateRulePath(absolutePosition, n);

    float cameraDistance = distance(input.positionWS, GetCameraPositionWS());
    NAProjectionSetup setup;
    setup.dpdx = dpdx;
    setup.dpdy = dpdy;
    setup.sideIsX = abs(n.x) > abs(n.z);
    setup.sideWeight = (1.0 - smoothstep(NA_SIDE_COS_FULL, NA_SIDE_COS_NONE, abs(n.y)))
        * (1.0 - smoothstep(NA_SIDE_FADE_START_METRES, NA_SIDE_FADE_END_METRES, cameraDistance));
    setup.far = smoothstep(NA_FAR_START_METRES, NA_FAR_END_METRES, cameraDistance);
    setup.stochastic = 1.0 - smoothstep(NA_STOCHASTIC_START_METRES, NA_STOCHASTIC_END_METRES, cameraDistance);
    setup.topPatch = (NAStochasticPatch)0;
    setup.sidePatch = (NAStochasticPatch)0;
    if (setup.stochastic > 0.0)
    {
        setup.topPatch = NAGetStochasticPatch(absolutePosition.xz);
        if (setup.sideWeight > 0.0) setup.sidePatch = NAGetStochasticPatch(setup.sideIsX ? absolutePosition.zy : absolutePosition.xy);
    }

    // Height blend over the used materials, or plain rule weights when only the normal is needed.
    NATerrainLayer layers[3];
    float blend[3];
    float best = -1e9;
    [unroll]
    for (uint m = 0; m < 3; m++)
    {
        bool used = r.weights[m] > 0.01;
        layers[m] = NASampleTerrainLayer(used ? r.materials[m] : (uint)NA_RULE_MISSING, input.positionWS, absoluteXZ, n, setup, full);
        blend[m] = used ? (full ? r.weights[m] + layers[m].height * layers[m].heightContrast : r.weights[m]) : -1e9;
        best = max(best, blend[m]);
    }

    float3 albedo = 0.0, normal = 0.0;
    float metallic = 0.0, smoothness = 0.0, occlusion = 0.0, sum = 0.0;
    [unroll]
    for (uint q = 0; q < 3; q++)
    {
        float w = blend[q] > -1e8 ? (full ? max(blend[q] - best + 0.2, 0.0) : blend[q]) : 0.0;
        albedo += w * layers[q].albedo;
        normal += w * layers[q].normalWS;
        metallic += w * layers[q].metallic;
        smoothness += w * layers[q].smoothness;
        occlusion += w * layers[q].occlusion;
        sum += w;
    }
    float inverse = 1.0 / max(sum, 1e-4);
    albedo *= inverse;

    if (full)
    {
        // Large-scale light and dark mottling, and a slight saturation drift.
        float mottling = NARuleValueNoise(absoluteXZ / NA_MACRO_LARGE_METRES, 601u) * NA_MACRO_LARGE_WEIGHT
            + NARuleValueNoise(absoluteXZ / NA_MACRO_MEDIUM_METRES, 602u) * (1.0 - NA_MACRO_LARGE_WEIGHT);
        albedo *= lerp(NA_MACRO_DARKEST, NA_MACRO_LIGHTEST, mottling);
        float luma = dot(albedo, float3(0.299, 0.587, 0.114));
        albedo = lerp(luma, albedo, 1.0 + (NARuleValueNoise(absoluteXZ / NA_MACRO_SATURATION_METRES, 603u) - 0.5) * 2.0 * NA_MACRO_SATURATION);
    }

    surface.albedo = (half3)albedo;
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
