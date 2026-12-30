#ifndef NINTH_AGE_TERRAIN_ARRAY_SURFACE_INCLUDED
#define NINTH_AGE_TERRAIN_ARRAY_SURFACE_INCLUDED

// Paints terrain from the baked per-tile rule maps and the two material arrays. The rules come from TerrainRules.hlsl;
// this file decodes the inputs and samples at most three materials per pixel.
// Terrain: include after TerrainLitInput.hlsl and TerrainLitPasses.hlsl.
// Meshes (exported cliff shells): define NA_ARRAY_MESH and include after URP's Core.hlsl. The terrain-only functions are
// then left out, and the mesh shader calls NASampleArraySurface with its own world position and normal.

#include "TerrainRules.hlsl"
#include "Weather.hlsl"

// Global, bound once.
TEXTURE2D_ARRAY(_NATerrainAlbedoHeight);     // albedo RGB (sRGB), height A
TEXTURE2D_ARRAY(_NATerrainNormalSurface);    // normal X R, normal Y G, smoothness B, AO A (linear)
SAMPLER(sampler_NATerrainAlbedoHeight);
SAMPLER(sampler_NATerrainNormalSurface);
StructuredBuffer<float4> _NATerrainMaterialProps;   // [2m] = (1 / tileSize, normalStrength, metallic, heightContrast), [2m + 1] = (tintVariation, edgeWidth, scatter, surfaceLevel)
float4 _NAWorldOffset;                       // the floating origin: absolute position = positionWS + xyz

// Per tile, in the terrain's splat MaterialPropertyBlock.
TEXTURE2D(_NATileFields);                    // RGBA8 linear, side FieldSide
TEXTURE2D_FLOAT(_NATileIDs);                 // whole numbers: region, rock low, rock high, raw boundary; side 33
SAMPLER(sampler_linear_clamp);
float4 _NATileOrigin;                        // tile min X, tile min Z, field spacing, field side (0 = no data bound)
float4 _NATileIDOrigin;                      // ID map min X, min Z, 16, 33
TEXTURE2D(_NATileControl);                   // Auto-Paint control map: material ids in R, G, B (255 = none), 257 x 257, point
TEXTURE2D(_NATileWeights);                   // their weights in R, G, B; wetness in A (0 dry, 0.5 wet at the waterline, 1 under water)
float4 _NATileControlParams;                 // tile min X, tile min Z, texel spacing 1, side 257; all zero when none is bound
TEXTURE2D(_NATileForm);                      // export form map, RGBA8 linear: R fine convexity, G broad convexity (0.5 = flat),
                                             // B sky visibility, A streaks; 257 x 257, bilinear
float4 _NATileFormParams;                    // tile min X, tile min Z, texel spacing 1, side 257; all zero when none is bound
float4 _NATileRoadMaterials;                 // material ids of the dirt (x) and gravel (y) of roads; below 0 = the biome's own

// Roads are drawn only where the ground is seen, and on bridges (NA_ROAD_DECK). Cliff meshes have none, and the depth and normals pass leaves them out: a
// road does not move the ground's depth, and the pass has to compile fast, because until it has, the terrain is missing
// from the depth texture that the clouds and the grass read.
#if (!defined(NA_ARRAY_MESH) || defined(NA_ROAD_DECK)) && !defined(NA_NO_ROADS)
#define NA_ROADS
#include "TerrainRoad.hlsl"
#endif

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

// Transitions between materials (edge widths and scatter strengths come from the palette, per material).
#define NA_MIN_EDGE_WIDTH 0.01          // guards palettes built before transition styles existed
#define NA_SCATTER_CLUMP_METRES 1.5     // patch size of Scatter materials
#define NA_SCATTER_GRAIN_METRES 0.35    // pebble-scale break-up inside the patches

// Shading and weathering by landform, from the tile form map.
#define NA_FORM_CAVITY_DARK 0.70        // albedo in the deepest fine hollows
#define NA_FORM_EDGE_LIGHT 0.12         // extra albedo on the sharpest fine ridges
#define NA_FORM_GULLY_DARK 0.80         // albedo in the deepest broad hollows
#define NA_FORM_SPUR_LIGHT 0.08         // extra albedo on the highest broad ridges
#define NA_FORM_STREAK_DARK 0.72        // albedo under a full-strength streak
#define NA_FORM_STRATA_METRES 5.0       // height of one strata tint band
#define NA_FORM_STRATA_TINT 0.07        // +- brightness of the bands
#define NA_FORM_STRATA_WARP_METRES 60.0 // size of the noise that bends the bands
#define NA_FORM_STRATA_WARP 1.5         // bands of bend
#define NA_FORM_SKY_DARKEST 0.35        // ambient occlusion with no sky visible
#define NA_FORM_STEEP_FULL_COS 0.707106781   // cos 45 degrees: streaks and bands at full strength
#define NA_FORM_STEEP_NONE_COS 0.866025404   // cos 30 degrees: none
#define NA_FORM_WEATHER_FINE 0.5        // share of a full fine hollow in the weathering
#define NA_FORM_WEATHER_STREAK 0.6      // share of a full streak in the weathering
#define NA_FORM_WEATHER_NORMAL 1.0      // extra detail-normal strength at full weathering (1 = twice as strong)
#define NA_FORM_WEATHER_AO 2.0          // extra power on texture AO at full weathering (2 = AO cubed)
#define NA_FORM_WEATHER_ROUGHEN 0.5     // share of smoothness removed at full weathering

// Wet ground at shores, from the weights map's alpha. Rough ground soaks water up and darkens most; the film on it is shiny.
#define NA_WET_DARKEST 0.55             // albedo of fully porous ground when wet
#define NA_WET_POROUS_SMOOTHNESS 0.55   // smoothness from which ground no longer soaks water up,
#define NA_WET_POROUS_RANGE 0.4         // and how much rougher than that it is when fully porous
#define NA_WET_FILM_SMOOTHNESS 0.58     // smoothness of wet ground above the waterline; much more and the sun burns out white on it
#define NA_WET_FILM_FLATTEN 0.45        // share of the detail normal the film fills in

// Material surface levels: higher materials overlap lower ones at their edges.
#define NA_LEVEL_SCORE 2.0              // blend score per metre of surface level: higher materials overlap lower ones
#define NA_LEVEL_EDGE_SHARPEN 1.0       // blend edge width kept between materials whose levels differ (1 = the materials' own soft edges)
#define NA_LEVEL_STEP 0.04              // level difference (m) that counts as a full step
#define NA_LEVEL_SHADOW_SCORE 0.06      // blend-score distance over which a higher material's shadow fades out on a lower one
#define NA_LEVEL_SHADOW_ALBEDO 0.12     // share of colour lost at the foot of a full step
#define NA_LEVEL_SHADOW_AO 0.3          // share of occlusion lost at the foot of a full step

// Roads (TerrainRoad.hlsl).
#define NA_ROAD_SLOPE_STEP 0.0625       // metres between the heights a road's normal is worked out from; a power of two stays exact far from the origin
#define NA_ROAD_SLOPE_START 50.0        // camera distance where ruts start flattening out, and where they are flat
#define NA_ROAD_SLOPE_END 130.0
#define NA_ROAD_DUST float3(3.6, 2.7, 1.75)   // dry, trodden earth bleaches: its colour as a multiple of the soil's brightness,
#define NA_ROAD_DUST_SHARE 0.62         // how far it goes that way at most,
#define NA_ROAD_DUST_PALE 0.3           // and the brightness of soil that is as pale as dust already
#define NA_ROAD_PACKED_FLATTEN 0.45     // share of the detail normal trodden away
#define NA_ROAD_HOLLOW_DARK 0.25        // share of colour lost at the bottom of a rut,
#define NA_ROAD_HOLLOW_AO 0.35          // and of occlusion
#define NA_ROAD_COBBLE_DEEP_END 14.0    // camera distance up to which cobbles are shifted by their height, to look raised
#define NA_ROAD_COBBLE_HEIGHT 0.03      // metres, as the picture of cobbles was made
#define NA_ROAD_COBBLE_ROCK 1.6         // cobbles read the rock material at this many times its tile density
#define NA_ROAD_SLAB_FROM 50.0          // camera distance at which slabs start being drawn on the ground, and where they fully are;
#define NA_ROAD_SLAB_FULL 100.0         // nearer, the ground between their meshes is earth
#define NA_ROAD_SLAB_SHADE 0.055        // metres round a slab that its side keeps dark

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

#ifndef NA_ARRAY_MESH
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
#endif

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

// Clumped noise for Scatter materials, 0..1: pebble-scale grain over patch-scale clumps, different for every material.
float NAScatterNoise(float2 absoluteXZ, uint id)
{
    return saturate(0.55 * NARuleValueNoise(absoluteXZ / NA_SCATTER_CLUMP_METRES, 700u + id)
        + 0.45 * NARuleValueNoise(absoluteXZ / NA_SCATTER_GRAIN_METRES, 800u + id));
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

uint4 NALoadTileIDs(int2 cell)
{
    return (uint4)round(LOAD_TEXTURE2D(_NATileIDs, clamp(cell, 0, (int)_NATileIDOrigin.w - 1)));
}

// Auto-Paint's control map: the 2 x 2 texels around the position, up to 12 (id, bilinear x weight) pairs, equal ids merged.
// The tile's form map at a position, or flat open ground with no streaks where none is bound.
float4 NASampleForm(float2 absoluteXZ)
{
    if (_NATileFormParams.w == 0.0) return float4(0.5, 0.5, 1.0, 0.0);
    float2 uv = ((absoluteXZ - _NATileFormParams.xy) / _NATileFormParams.z + 0.5) / _NATileFormParams.w;
    return SAMPLE_TEXTURE2D_LOD(_NATileForm, sampler_linear_clamp, uv, 0);
}

// How weathered the surface is, 0..1: broad hollows (gully beds), fine hollows and streaks.
float NAFormWeathering(float4 form)
{
    return saturate(saturate(1.0 - 2.0 * form.g) + NA_FORM_WEATHER_FINE * saturate(1.0 - 2.0 * form.r)
        + NA_FORM_WEATHER_STREAK * form.a);
}

// Colour by landform: darker hollows and gullies, lighter edges and spurs, streaks and strata bands on steep ground; and
// sky visibility as an ambient occlusion factor.
void NAApplyForm(float4 form, float3 absolutePosition, float3 n, inout float3 albedo, out float skyOcclusion)
{
    float fine = form.r * 2.0 - 1.0;
    float broad = form.g * 2.0 - 1.0;
    float steep = 1.0 - smoothstep(NA_FORM_STEEP_FULL_COS, NA_FORM_STEEP_NONE_COS, n.y);

    float shade = lerp(1.0, NA_FORM_CAVITY_DARK, saturate(-fine)) * (1.0 + NA_FORM_EDGE_LIGHT * saturate(fine));
    shade *= lerp(1.0, NA_FORM_GULLY_DARK, saturate(-broad)) * (1.0 + NA_FORM_SPUR_LIGHT * saturate(broad));
    shade *= lerp(1.0, NA_FORM_STREAK_DARK, form.a * steep);
    float warp = NARuleValueNoise(absolutePosition.xz / NA_FORM_STRATA_WARP_METRES, 1601u) * NA_FORM_STRATA_WARP;
    float band = NARuleValueNoise(float2(absolutePosition.y / NA_FORM_STRATA_METRES + warp, 0.5), 1602u);
    shade *= 1.0 + (band - 0.5) * 2.0 * NA_FORM_STRATA_TINT * steep;

    albedo *= shade;
    skyOcclusion = lerp(NA_FORM_SKY_DARKEST, 1.0, form.b);
}

NATerrainRuleResult NAControlLookup(float2 absoluteXZ, out float wetness)
{
    wetness = 0.0;
    float2 t = (NAControlWarpedXZ(absoluteXZ) - _NATileControlParams.xy) / _NATileControlParams.z;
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
        wetness += bilinear[k] * weight.a;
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

NATerrainRuleResult NAControlLookup(float2 absoluteXZ)
{
    float wetness;
    return NAControlLookup(absoluteXZ, wetness);
}

// The per-pixel rule evaluation for tiles without a control map.
NATerrainRuleResult NAEvaluateRulePath(float3 absolutePosition, float3 n)
{
    float2 absoluteXZ = absolutePosition.xz;
    float2 fieldUV = ((absoluteXZ - _NATileOrigin.xy) / _NATileOrigin.z + 0.5) / _NATileOrigin.w;
    NATerrainRuleFields fields = NADecodeRuleFields(SAMPLE_TEXTURE2D_LOD(_NATileFields, sampler_linear_clamp, fieldUV, 0));
    if (_NATileFormParams.w > 0.0) NAApplyRuleForm(fields, NASampleForm(absoluteXZ));

    float2 grid = (NARuleWarpedXZ(absoluteXZ) - _NATileIDOrigin.xy) / _NATileIDOrigin.z;
    int2 cell = (int2)floor(grid);
    float2 f = grid - cell;
    uint4 texel[4] = { NALoadTileIDs(cell), NALoadTileIDs(cell + int2(1, 0)), NALoadTileIDs(cell + int2(0, 1)), NALoadTileIDs(cell + int2(1, 1)) };
    float texelWeight[4] = { (1.0 - f.x) * (1.0 - f.y), f.x * (1.0 - f.y), (1.0 - f.x) * f.y, f.x * f.y };
    return NAEvaluateRegionBlend(absolutePosition, n, fields, texel, texelWeight);
}

#ifdef NA_ROADS
// Lays the road's own earth and gravel over the materials of the ground: those chosen for roads, or else the biome's own.
// `laid` tells which of the three materials are the road's.
NATerrainRuleResult NARoadMaterials(NATerrainRuleResult r, NARoadSurface road, float2 absoluteXZ, out float3 laid)
{
    uint ids[NA_RULE_CANDIDATES];
    float weights[NA_RULE_CANDIDATES];
    for (uint z = 0; z < NA_RULE_CANDIDATES; z++) { ids[z] = 0; weights[z] = 0.0; }
    uint count = 0;
    float covered = 0.0;

    float2 grid = (NARuleWarpedXZ(absoluteXZ) - _NATileIDOrigin.xy) / _NATileIDOrigin.z;
    int2 cell = (int2)floor(grid);
    float2 f = grid - cell;
    [unroll]
    for (uint k = 0; k < 4; k++)
    {
        float share = (k & 1 ? f.x : 1.0 - f.x) * (k >> 1 ? f.y : 1.0 - f.y);
        uint region = NALoadTileIDs(cell + int2(k & 1, k >> 1)).x;
        uint dirt = _NATileRoadMaterials.x >= 0.0 ? (uint)_NATileRoadMaterials.x : NARoadBiomeMaterial(region, 3u);
        uint gravel = _NATileRoadMaterials.y >= 0.0 ? (uint)_NATileRoadMaterials.y : NARoadBiomeMaterial(region, 6u);
        // A biome without dirt walks on its mud, then its gravel, then its sand; one without gravel on its dirt.
        if (dirt == NA_RULE_MISSING) dirt = NARoadBiomeMaterial(region, 7u);
        if (dirt == NA_RULE_MISSING) dirt = gravel;
        if (dirt == NA_RULE_MISSING) dirt = NARoadBiomeMaterial(region, 5u);
        if (gravel == NA_RULE_MISSING) gravel = dirt;
        if (dirt == NA_RULE_MISSING) continue;
        NARuleAccumulate(ids, weights, count, dirt, share * road.share * (1.0 - road.gravel));
        NARuleAccumulate(ids, weights, count, gravel, share * road.share * road.gravel);
        covered += share * road.share;
    }
    uint own = count;
    [unroll]
    for (uint m = 0; m < 3; m++)
        if (r.weights[m] > 0.0) NARuleAccumulate(ids, weights, count, r.materials[m], r.weights[m] * (1.0 - covered));
    NATerrainRuleResult result = NASelectTopThree(ids, weights, count);
    laid = 0.0;
    [unroll]
    for (uint t = 0; t < 3; t++)
        for (uint i = 0; i < own; i++)
            if (ids[i] == result.materials[t]) laid[t] = 1.0;
    return result;
}
#endif

#ifdef NA_ROADS
// Lays the stones of a paved road over the finished ground: cobbles, standing out of the earth as far as `road.soil` leaves them,
// and slabs, which here are only what is seen of them from far off (near by their meshes stand in the same places).
// ground: the slope of the road itself. The rock is the local one, as on cliffs.
void NARoadStones(NARoadSurface road, float3 positionWS, float3 absolutePosition, float3 ground, float3 dpdx, float3 dpdy, float cameraDistance,
    inout float3 albedo, inout float3 normal, inout float smoothness, inout float occlusion)
{
    float2 absoluteXZ = absolutePosition.xz;
    float2 cobbleXZ = positionWS.xz + float2(fmod(_NAWorldOffset.x, NA_ROAD_COBBLES_METRES), fmod(_NAWorldOffset.z, NA_ROAD_COBBLES_METRES));
    float2 across = dpdx.xz / NA_ROAD_COBBLES_METRES, down = dpdy.xz / NA_ROAD_COBBLES_METRES;
    float4 cobble = 0.0;
    float shown = 0.0;
    [branch]
    if (road.cobbled > 0.0)
    {
        float deep = 1.0 - smoothstep(0.6 * NA_ROAD_COBBLE_DEEP_END, NA_ROAD_COBBLE_DEEP_END, cameraDistance);
        [branch]
        if (deep > 0.0)
        {
            // The stones shift with their height along the line of sight. The height is read soft: a sharp one tears their edges.
            float3 view = normalize(GetCameraPositionWS() - positionWS);
            float height = SAMPLE_TEXTURE2D_LOD(_NARoadCobbles, sampler_NATerrainAlbedoHeight, cobbleXZ / NA_ROAD_COBBLES_METRES, 2.5).b;
            cobbleXZ += deep * NA_ROAD_COBBLE_HEIGHT * (max(height, road.soil) - 0.9) * view.xz / max(view.y, 0.4);
        }
        cobble = SAMPLE_TEXTURE2D_GRAD(_NARoadCobbles, sampler_NATerrainAlbedoHeight, cobbleXZ / NA_ROAD_COBBLES_METRES, across, down);
        shown = road.cobbled * smoothstep(road.soil - 0.05, road.soil + 0.12, cobble.b);
    }
    // The foot of a slab is dark, and so are the joints between cobbles.
    occlusion *= lerp(1.0, 0.5, (1.0 - road.slab) * NARoadFall(0.0, NA_ROAD_SLAB_SHADE, road.gap));
    float joint = road.cobbled * (1.0 - smoothstep(road.soil - 0.3, road.soil + 0.05, cobble.b));
    occlusion *= 1.0 - 0.35 * joint;
    float cover = max(shown, road.slab);
    [branch]
    if (cover <= 0.0) return;

    int2 cell = (int2)round((absoluteXZ - _NATileIDOrigin.xy) / _NATileIDOrigin.z);
    uint id = NARuleStoneMaterial(absolutePosition, NADecodeRuleIDs(NALoadTileIDs(cell)));
    if (id == NA_RULE_MISSING) return;
    float4 props = _NATerrainMaterialProps[2 * id];
    float tile = 1.0 / props.x;
    float scale = props.x * (road.slab > shown ? 1.0 : NA_ROAD_COBBLE_ROCK);
    float2 uv = (positionWS.xz + float2(fmod(_NAWorldOffset.x, tile * 5.0), fmod(_NAWorldOffset.z, tile * 5.0))) * scale;
    float4 rock = SAMPLE_TEXTURE2D_ARRAY_GRAD(_NATerrainAlbedoHeight, sampler_NATerrainAlbedoHeight, uv, id, dpdx.xz * scale, dpdy.xz * scale);
    float4 rockSurface = SAMPLE_TEXTURE2D_ARRAY_GRAD(_NATerrainNormalSurface, sampler_NATerrainNormalSurface, uv, id, dpdx.xz * scale, dpdy.xz * scale);

    float isSlab = saturate(road.slab / max(cover, 1e-3));
    float top = lerp(saturate((cobble.b - road.soil) / 0.45), saturate(-road.gap / 0.06), isSlab);
    float own = lerp(cobble.a, 0.5, isSlab);
    float3 stone = rock.rgb;
    float stoneSmoothness = rockSurface.b;
    NARoadStoneWear(absoluteXZ, own, 0.55 * (1.0 - top), road.green, road.packed, albedo, stone, stoneSmoothness);
    float2 slope = lerp((cobble.rg * 2.0 - 1.0) * NA_ROAD_COBBLES_SLOPE, 0.0, isSlab);
    float3 bent = normalize(ground - float3(slope.x, 0.0, slope.y));
    float3 stoneNormal = NAWhiteoutY(NAUnpackArrayNormal(rockSurface, 0.6 * props.y), bent);

    albedo = lerp(albedo, stone, cover);
    normal = normalize(lerp(normal, stoneNormal, cover));
    smoothness = lerp(smoothness, stoneSmoothness, cover);
    occlusion = lerp(occlusion, rockSurface.a * lerp(0.55, 1.0, top), cover);
}
#endif

#ifdef NA_ARRAY_MESH
#define NA_CLIFF_ROCK_FULL_COS 0.55   // cliff mesh faces steeper than this (normal y) wear only the rock face material
#define NA_CLIFF_ROCK_NONE_COS 0.8    // faces flatter than this (ledge tops, the rim) keep the painted materials

// The cliff mesh stands off the terrain by up to several metres, so at a face the control map is read at texels of the
// ground beside or below it (scree, the scree band, grass). Mixed weights there make the height blend draw blotches, and
// the side projection repeats them down the face. Steep faces therefore wear the local rock's Rock face material, the one
// the talus and pebbles use, fading back to the painted materials on flatter faces.
// rock: how much of it there is, 0..1.
NATerrainRuleResult NACliffFaceMaterials(NATerrainRuleResult r, float3 absolutePosition, float rock)
{
    [branch]
    if (rock <= 0.0) return r;
    int2 cell = (int2)round((absolutePosition.xz - _NATileIDOrigin.xy) / _NATileIDOrigin.z);
    uint id = NARuleStoneMaterial(absolutePosition, NADecodeRuleIDs(NALoadTileIDs(cell)));
    if (id == NA_RULE_MISSING) return r;

    uint ids[NA_RULE_CANDIDATES];
    float weights[NA_RULE_CANDIDATES];
    for (uint z = 0; z < NA_RULE_CANDIDATES; z++) { ids[z] = 0; weights[z] = 0.0; }
    uint count = 0;
    NARuleAccumulate(ids, weights, count, id, rock);
    [unroll]
    for (uint m = 0; m < 3; m++)
        if (r.materials[m] != NA_RULE_MISSING && r.weights[m] > 0.0)
            NARuleAccumulate(ids, weights, count, r.materials[m], r.weights[m] * (1.0 - rock));
    return NASelectTopThree(ids, weights, count);
}
#endif

#ifdef NA_CAVE_COVER
// A cave's floor: dirt, gravel and mud from the cave's cover volume (CaveCover.cs), drawn in the local biome's own dirt, gravel
// and mud materials, the ones its roads use. The cave shell's fragment sets these two before it asks for its surface; there the
// ground takes the place of the paint of the land far above.
static float3 naCaveCover = float3(0.0, 0.0, 0.0);   // how much of the place dirt (x), gravel (y) and mud (z) cover, together at most 1
static float naCaveWet = 0.0;                          // how wet it is: 0 dry, 1 soaked

// The palette id of a biome's material for a slot (3 dirt, 5 sand, 6 gravel, 7 mud), or NA_RULE_MISSING when it has none.
uint NACaveBiomeMaterial(uint region, uint slot)
{
    uint word = _NATerrainRegionTable[region * NA_RULE_REGION_STRIDE + 1 + (slot - 2) * NA_RULE_VARIANTS];
    return word == 0 ? (uint)NA_RULE_MISSING : word & 0xFFu;
}

// The cave's ground in place of r. Built directly, without the candidate lists, which cost the most registers. A biome without
// dirt lies on its mud, then its gravel, then its sand; without gravel or mud, on its dirt. r is kept where it has none of them.
NATerrainRuleResult NACaveCoverMaterials(NATerrainRuleResult r, float3 absolutePosition)
{
    int2 cell = (int2)round((absolutePosition.xz - _NATileIDOrigin.xy) / _NATileIDOrigin.z);
    uint region = NALoadTileIDs(cell).x;
    uint dirt = NACaveBiomeMaterial(region, 3u);
    uint gravel = NACaveBiomeMaterial(region, 6u);
    uint mud = NACaveBiomeMaterial(region, 7u);
    if (dirt == NA_RULE_MISSING) dirt = mud;
    if (dirt == NA_RULE_MISSING) dirt = gravel;
    if (dirt == NA_RULE_MISSING) dirt = NACaveBiomeMaterial(region, 5u);
    if (dirt == NA_RULE_MISSING) return r;
    if (gravel == NA_RULE_MISSING) gravel = dirt;
    if (mud == NA_RULE_MISSING) mud = dirt;
    float3 w = naCaveCover / max(naCaveCover.x + naCaveCover.y + naCaveCover.z, 1e-4);
    if (gravel == dirt) { w.x += w.y; w.y = 0.0; }
    if (mud == dirt) { w.x += w.z; w.z = 0.0; }
    else if (mud == gravel) { w.y += w.z; w.z = 0.0; }
    r.materials[0] = dirt;
    r.weights[0] = w.x;
    r.materials[1] = w.y > 0.0 ? gravel : (uint)NA_RULE_MISSING;
    r.weights[1] = w.y;
    r.materials[2] = w.z > 0.0 ? mud : (uint)NA_RULE_MISSING;
    r.weights[2] = w.z;
    return r;
}
#endif

TEXTURE2D_ARRAY(_RockRelief); SAMPLER(sampler_RockRelief);   // slope across and up, height, hollow or ridge

// Bare rock that no cliff mesh draws as rock wears the local rock's Rock face material, projected from the side: the
// same picture again and again down a whole mountainside. These are the beds and cracks of the cliffs' own stone, from
// the pictures the Cliff Array shader follows into (RockSurface.hlsl), laid over that painting as shape alone: the
// slope they give the surface, the shade in their hollows and the pale wear on their edges. The rock path itself is not
// used here. It works out a whole second surface, which neither fits in the terrain fragment's registers nor would be
// worth its cost over the ground a mountainside covers; two texture reads carry the look at these angles.
// A cliff mesh needs them as well. It draws its steep faces with the rock path, but the rest of it (its last metres
// before the terrain takes over, and any face too flat for that path) is painted ground, and without these the painting
// met the terrain's own beds along a drawn line wherever the mesh ended.
#define NA_TERRAIN_BED_PICTURE 1.0      // the layered picture (0 weathered, 1 layered, 2 cracked)
#define NA_TERRAIN_BED_METRES 8.0       // the size of a picture on the ground: the cliff mesh's own grain
#define NA_TERRAIN_BED_DEPTH 0.34       // metres from its lowest to its highest there, as the cliff's
#define NA_TERRAIN_BED_SLOPE 60.0       // must equal RockRelief.MOST_SLOPE, as NA_ROCK_SLOPE does
#define NA_TERRAIN_BED_BROAD 4.7        // the same picture again, so many times larger, for the shape between the beds
#define NA_TERRAIN_BED_BROAD_SHARE 0.6  // how much of the slope that larger picture gives
#define NA_TERRAIN_BED_FLAT_COS 0.9     // ground flatter than this (about 26 degrees) keeps the painted surface, and from
#define NA_TERRAIN_BED_STEEP_COS 0.8    // here (about 37 degrees) the beds are drawn in full
#define NA_TERRAIN_BED_RAGGED 0.12      // noise on that share, so the line where the beds start is broken
#define NA_TERRAIN_BED_DARK 0.42        // how dark the deepest hollow is
#define NA_TERRAIN_BED_PALE 0.55        // how much paler a worn edge is
#define NA_TERRAIN_BED_SHADE 0.55       // how much light a hollow keeps

// How much of the beds this place wears: how much of the painting here is the local rock's own face material, by how
// steep the ground is. 0 on a tile with no ID map, where the painting isn't that rock, and on gentle ground.
float NATerrainRockShare(NATerrainRuleResult r, float3 absolutePosition, float3 n)
{
    [branch]
    if (_NATileIDOrigin.w <= 0.0) return 0.0;
    int2 cell = (int2)round((absolutePosition.xz - _NATileIDOrigin.xy) / _NATileIDOrigin.z);
    uint id = NARuleStoneMaterial(absolutePosition, NADecodeRuleIDs(NALoadTileIDs(cell)));
    if (id == NA_RULE_MISSING) return 0.0;
    float rock = 0.0;
    [unroll]
    for (uint m = 0; m < 3; m++)
        if (r.materials[m] == id) rock += r.weights[m];
    float ragged = NA_TERRAIN_BED_RAGGED * 2.0 * (NARuleValueNoise(absolutePosition.xz / 2.7 + absolutePosition.y * 0.33, 1811u) - 0.5);
    return saturate(rock + ragged) * (1.0 - smoothstep(NA_TERRAIN_BED_STEEP_COS, NA_TERRAIN_BED_FLAT_COS, n.y));
}

// The beds over the painted surface. The pictures are laid on from the side, across the fall line, so the beds lie level
// as they do on a cliff face. The surface is not moved into them (no line of sight is followed) and they cast no shadow
// of their own, so this is two texture reads and no branching work beyond them.
void NATerrainRockBeds(float share, float3 positionWS, float3 n, float3 dpdx, float3 dpdy,
    inout float3 albedo, inout float3 normal, inout float occlusion)
{
    [branch]
    if (share <= 0.0) return;
    bool sideIsX = abs(n.x) > abs(n.z);
    float2 across = sideIsX ? dpdx.zy : dpdx.xy, down = sideIsX ? dpdy.zy : dpdy.xy;
    // Counted from where the pictures of this size begin: far from the world's middle they would be too coarse otherwise.
    float wide = NA_TERRAIN_BED_METRES * NA_TERRAIN_BED_BROAD;
    float3 at = positionWS + float3(fmod(_NAWorldOffset.x, NA_TERRAIN_BED_METRES), fmod(_NAWorldOffset.y, NA_TERRAIN_BED_METRES), fmod(_NAWorldOffset.z, NA_TERRAIN_BED_METRES));
    float3 wideAt = positionWS + float3(fmod(_NAWorldOffset.x, wide), fmod(_NAWorldOffset.y, wide), fmod(_NAWorldOffset.z, wide));
    float4 fine = SAMPLE_TEXTURE2D_ARRAY_GRAD(_RockRelief, sampler_RockRelief, (sideIsX ? at.zy : at.xy) / NA_TERRAIN_BED_METRES,
        NA_TERRAIN_BED_PICTURE, across / NA_TERRAIN_BED_METRES, down / NA_TERRAIN_BED_METRES);
    float4 broad = SAMPLE_TEXTURE2D_ARRAY_GRAD(_RockRelief, sampler_RockRelief, (sideIsX ? wideAt.zy : wideAt.xy) / wide + 0.37,
        NA_TERRAIN_BED_PICTURE, across / wide, down / wide);

    // The slope the beds give the surface, worked out as the rock shader does, turned into the world and taken off the normal.
    float2 fineSlope = fine.rg * 2.0 - 1.0, broadSlope = broad.rg * 2.0 - 1.0;
    float2 along = (fineSlope * abs(fineSlope) + NA_TERRAIN_BED_BROAD_SHARE * broadSlope * abs(broadSlope))
        * (NA_TERRAIN_BED_SLOPE * NA_TERRAIN_BED_DEPTH / NA_TERRAIN_BED_METRES) * share;
    float3 slope = sideIsX ? float3(0.0, along.y, along.x) : float3(along.x, 0.0, along.y);
    slope -= n * dot(slope, n);
    normal = normalize(normal - slope);

    // Dust and damp darken the hollows and clefts; wind and rain keep the edges pale.
    float worn = 0.55 * (2.0 * fine.a - 1.0) + 0.35 * (2.0 * broad.a - 1.0);
    float tint = worn < 0.0 ? lerp(1.0, NA_TERRAIN_BED_DARK, saturate(-worn)) : 1.0 + NA_TERRAIN_BED_PALE * saturate(worn);
    albedo *= lerp(1.0, tint, share);
    occlusion *= lerp(1.0, lerp(NA_TERRAIN_BED_SHADE, 1.0, smoothstep(0.1, 0.55, fine.a + 0.25 * fine.b)), share);
}

// positionWS: world position relative to the floating origin; n: unit geometric world normal. painted: metres from there to the place
// whose painted materials it wears; rock: on meshes that stand on the terrain, how much of it is bare rock instead, 0..1.
NATerrainArraySurface NASampleArraySurface(float3 positionWS, float3 n, bool full, float2 painted, float rock)
{
    float3 dpdx = ddx(positionWS);
    float3 dpdy = ddy(positionWS);

    NATerrainArraySurface surface;
    surface.albedo = 0.5h;   // no data bound for this tile: flat neutral grey
    surface.normalWS = (half3)n;
    surface.metallic = 0.0h;
    surface.smoothness = 0.0h;
    surface.occlusion = 1.0h;
    bool controlled = _NATileControlParams.w > 0.0;
    if (!controlled && _NATileOrigin.w == 0.0) return surface;

    float3 absolutePosition = positionWS + _NAWorldOffset.xyz;
    float2 absoluteXZ = absolutePosition.xz;
    float4 form = NASampleForm(absoluteXZ);
    float weathering = NAFormWeathering(form);
    float skyOcclusion = 1.0;
    float wetness = 0.0;
    NATerrainRuleResult r;
    [branch]
    if (controlled) r = NAControlLookup(absoluteXZ + painted, wetness);
#ifndef NA_PAINTED_ONLY
    else r = NAEvaluateRulePath(absolutePosition, n);
#else
    else return surface;
#endif
#ifdef NA_ARRAY_MESH
    r = NACliffFaceMaterials(r, absolutePosition, rock);
#endif
#ifdef NA_CAVE_COVER
    [branch]
    if (naCaveCover.x + naCaveCover.y + naCaveCover.z > 0.0)
    {
        r = NACaveCoverMaterials(r, absolutePosition);
        wetness = 0.5 * naCaveWet;   // 0.5 is wet ground at the waterline; the land's own wetness is not the cave's
    }
#endif

    float cameraDistance = distance(positionWS, GetCameraPositionWS());
    // The surface the materials lie on: the ground, bent where a road is worn into it.
    float3 base = n;
    float packed = 0.0, hollow = 0.0, dust = 0.0;
    float3 laid = 0.0;
#ifdef NA_ROADS
    NARoadSurface road = (NARoadSurface)0;
    [branch]
    if (_NATileRoadParams.w > 0.0)
    {
        road = NARoadSurfaceAt(absoluteXZ, dpdx.xz, dpdy.xz);
        road.slab *= smoothstep(NA_ROAD_SLAB_FROM, NA_ROAD_SLAB_FULL, cameraDistance);
        [branch]
        if (road.share > 0.0) r = NARoadMaterials(r, road, absoluteXZ, laid);
        packed = road.packed * road.share;
        dust = road.share * (0.4 + 0.6 * road.packed) * (1.0 - road.damp) * (0.45 + 0.9 * NARuleValueNoise(absoluteXZ / 4.3, 1781u));
        hollow = road.hollow;
        wetness = max(wetness, 0.5 * road.damp);
        float bend = 1.0 - smoothstep(NA_ROAD_SLOPE_START, NA_ROAD_SLOPE_END, cameraDistance);
        [branch]
        if (bend > 0.0)
        {
            float here = NARoadHeight(absoluteXZ);
            float2 rise = float2(NARoadHeight(absoluteXZ + float2(NA_ROAD_SLOPE_STEP, 0.0)), NARoadHeight(absoluteXZ + float2(0.0, NA_ROAD_SLOPE_STEP))) - here;
            base = normalize(n - bend / NA_ROAD_SLOPE_STEP * float3(rise.x, 0.0, rise.y));
        }
    }
#endif
    NAProjectionSetup setup;
    setup.dpdx = dpdx;
    setup.dpdy = dpdy;
    setup.sideIsX = abs(n.x) > abs(n.z);
    setup.sideWeight = 1.0 - smoothstep(NA_SIDE_COS_FULL, NA_SIDE_COS_NONE, abs(n.y));
    setup.far = smoothstep(NA_FAR_START_METRES, NA_FAR_END_METRES, cameraDistance);
    // Three offset reads in place of one are how the tiling is hidden in the lit image. The depth-normals pass only feeds
    // screen-space occlusion, which cannot show tiling, so there they are three quarters of its reads for nothing.
    setup.stochastic = full ? 1.0 - smoothstep(NA_STOCHASTIC_START_METRES, NA_STOCHASTIC_END_METRES, cameraDistance) : 0.0;
    setup.topPatch = (NAStochasticPatch)0;
    setup.sidePatch = (NAStochasticPatch)0;
    if (setup.stochastic > 0.0)
    {
        setup.topPatch = NAGetStochasticPatch(absolutePosition.xz);
        if (setup.sideWeight > 0.0) setup.sidePatch = NAGetStochasticPatch(setup.sideIsX ? absolutePosition.zy : absolutePosition.xy);
    }
    // Blend score per used material: rule weight, plus height map x height contrast, plus clumped noise x scatter.
    // The highest score covers the pixel; another material shows only within the narrower of the two edge widths.
    // Without full (DepthNormals) only the normals are needed, so the plain rule weights are used.
    NATerrainLayer layers[3];
    float score[3], width[3], level[3];
    float best = -1e9, bestWidth = 1.0, bestLevel = 0.0;
    [unroll]
    for (uint m = 0; m < 3; m++)
    {
        bool used = r.weights[m] > 0.01;
        uint id = used ? r.materials[m] : (uint)NA_RULE_MISSING;
        layers[m] = NASampleTerrainLayer(id, positionWS, absoluteXZ, base, setup, full);
        float4 transition = _NATerrainMaterialProps[2 * (used ? id : 0u) + 1];
        width[m] = max(transition.y, NA_MIN_EDGE_WIDTH);
        level[m] = used ? transition.w : 0.0;
        float scatter = transition.z * (NAScatterNoise(absoluteXZ, id) - 0.5);
        score[m] = used ? (full ? r.weights[m] + layers[m].height * layers[m].heightContrast + scatter + NA_LEVEL_SCORE * level[m] : r.weights[m]) : -1e9;
        if (score[m] > best) { best = score[m]; bestWidth = width[m]; bestLevel = level[m]; }
    }

    float3 albedo = 0.0, normal = 0.0;
    float metallic = 0.0, smoothness = 0.0, occlusion = 0.0, sum = 0.0, shadow = 0.0, earth = 0.0;
    [unroll]
    for (uint q = 0; q < 3; q++)
    {
        // A step between levels gets a crisp edge instead of the soft blend, and a material standing above the pixel's
        // main one casts a shadow band on it, darkest at the edge and fading out over NA_LEVEL_SHADOW_SCORE.
        float levelStep = saturate(abs(level[q] - bestLevel) / NA_LEVEL_STEP);
        float edge = min(width[q], bestWidth) * lerp(1.0, NA_LEVEL_EDGE_SHARPEN, levelStep);
        float w = score[q] > -1e8 ? (full ? saturate((score[q] - best + edge) / edge) : score[q]) : 0.0;
        if (full && score[q] > -1e8 && level[q] > bestLevel)
            shadow = max(shadow, levelStep * (1.0 - smoothstep(0.0, NA_LEVEL_SHADOW_SCORE, best - score[q])));
        albedo += w * layers[q].albedo;
        normal += w * layers[q].normalWS;
        metallic += w * layers[q].metallic;
        smoothness += w * layers[q].smoothness;
        occlusion += w * layers[q].occlusion;
        earth += w * laid[q];
        sum += w;
    }
    float inverse = 1.0 / max(sum, 1e-4);
    albedo *= inverse;
    albedo *= 1.0 - NA_LEVEL_SHADOW_ALBEDO * shadow;
    occlusion *= 1.0 - NA_LEVEL_SHADOW_AO * shadow;
    // What wear does to the road's own earth, not to the grass that stands in it.
    earth *= inverse;
    packed *= earth;
    float brightness = dot(albedo, float3(0.299, 0.587, 0.114));
    dust *= earth * NA_ROAD_DUST_SHARE * saturate(1.0 - brightness / NA_ROAD_DUST_PALE);
    albedo = lerp(albedo, brightness * NA_ROAD_DUST, saturate(dust)) * (1.0 - NA_ROAD_HOLLOW_DARK * hollow);
    occlusion *= 1.0 - NA_ROAD_HOLLOW_AO * hollow;

    // Bare cliff rock (where the beds below are drawn) is coloured and shaded the way the cliff mesh's rock is: without the
    // landform's darkening, its sky occlusion and its weathering, and without the large-scale mottling. The form map is a
    // picture from above; it cannot see a face, and the rock path never used it, so on the terrain in front of a cliff mesh
    // it made a band the mesh did not have. Occlusion only dims the light from the sky, which is why that band hardly
    // showed in the sun and stood out wherever the face was in shade.
    float rockShare = full ? NATerrainRockShare(r, absolutePosition, n) : 0.0;
    weathering *= 1.0 - rockShare;
    if (full)
    {
        float3 unformed = albedo;
        // Large-scale light and dark mottling, and a slight saturation drift.
        float mottling = NARuleValueNoise(absoluteXZ / NA_MACRO_LARGE_METRES, 601u) * NA_MACRO_LARGE_WEIGHT
            + NARuleValueNoise(absoluteXZ / NA_MACRO_MEDIUM_METRES, 602u) * (1.0 - NA_MACRO_LARGE_WEIGHT);
        albedo *= lerp(NA_MACRO_DARKEST, NA_MACRO_LIGHTEST, mottling);
        float luma = dot(albedo, float3(0.299, 0.587, 0.114));
        albedo = lerp(luma, albedo, 1.0 + (NARuleValueNoise(absoluteXZ / NA_MACRO_SATURATION_METRES, 603u) - 0.5) * 2.0 * NA_MACRO_SATURATION);

        NAApplyForm(form, absolutePosition, n, albedo, skyOcclusion);
        albedo = lerp(albedo, unformed, rockShare);
        skyOcclusion = lerp(skyOcclusion, 1.0, rockShare);
    }

    // Weathered surfaces: detail normals pushed further from the geometric normal, deeper texture AO, rougher.
    float3 detail = normalize(normal * inverse + base * 1e-5);
    detail = normalize(base + (detail - base) * (1.0 + NA_FORM_WEATHER_NORMAL * weathering) * (1.0 - NA_ROAD_PACKED_FLATTEN * packed));

    // Wet ground: darker the more porous it is, and a shiny film above the waterline. Under water it only stays dark: the
    // water surface does the shining.
    float wet = saturate(2.0 * wetness);
    float film = wet * (1.0 - saturate(2.0 * wetness - 1.0));
    float finalSmoothness = smoothness * inverse * (1.0 - NA_FORM_WEATHER_ROUGHEN * weathering);
    float porous = saturate((NA_WET_POROUS_SMOOTHNESS - finalSmoothness) / NA_WET_POROUS_RANGE);
    albedo *= lerp(1.0, lerp(1.0, NA_WET_DARKEST, porous), wet);
    finalSmoothness = lerp(finalSmoothness, max(finalSmoothness, NA_WET_FILM_SMOOTHNESS), film);
    detail = normalize(lerp(detail, base, NA_WET_FILM_FLATTEN * film));

    float finalOcclusion = pow(saturate(occlusion * inverse), 1.0 + NA_FORM_WEATHER_AO * weathering);
#ifdef NA_ROADS
    [branch]
    if (road.cobbled + road.slab > 0.0 || (road.gap > 0.0 && road.gap < NA_ROAD_SLAB_SHADE))
        NARoadStones(road, positionWS, absolutePosition, base, dpdx, dpdy, cameraDistance, albedo, detail, finalSmoothness, finalOcclusion);
#endif
    // Bare rock keeps the beds and cracks of the stone it is. Only in the lit pass: the depth pass stays as cheap as it is.
    [branch]
    if (full) NATerrainRockBeds(rockShare, positionWS, n, dpdx, dpdy, albedo, detail, finalOcclusion);

    surface.albedo = (half3)albedo;
    surface.normalWS = (half3)detail;
    surface.metallic = (half)(metallic * inverse);
    surface.smoothness = (half)finalSmoothness;
    surface.occlusion = (half)(finalOcclusion * skyOcclusion);
    return surface;
}

// The same with the materials of the place itself, and bare rock where a mesh is steep.
NATerrainArraySurface NASampleArraySurface(float3 positionWS, float3 n, bool full)
{
    float rock = 0.0;
#ifdef NA_ARRAY_MESH
    rock = 1.0 - smoothstep(NA_CLIFF_ROCK_FULL_COS, NA_CLIFF_ROCK_NONE_COS, n.y);
#endif
    return NASampleArraySurface(positionWS, n, full, 0.0, rock);
}

#ifndef NA_ARRAY_MESH
NATerrainArraySurface NASampleTerrainArraySurface(Varyings input, bool full)
{
    return NASampleArraySurface(input.positionWS, NATerrainGeometricNormal(input), full);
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
    // Rain wets the ground and fills its hollows; under the low cloud the sky light is the deck's.
    float4 wet = NAWeatherWet(inputData.positionWS, inputData.normalWS, 0.85, surface.albedo, surface.smoothness);
    surface.albedo = (half3)wet.rgb;
    surface.smoothness = (half)wet.a;
    inputData.bakedGI *= (half)NAWeatherSkyLightScale(inputData.positionWS);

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
#endif // NA_ARRAY_MESH

#endif
