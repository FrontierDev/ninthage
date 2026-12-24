#ifndef NINTH_AGE_TERRAIN_ARRAY_SURFACE_INCLUDED
#define NINTH_AGE_TERRAIN_ARRAY_SURFACE_INCLUDED

// Paints terrain from the baked per-tile rule maps and the two material arrays. The rules come from TerrainRules.hlsl;
// this file decodes the inputs and samples at most three materials per pixel.
// Terrain: include after TerrainLitInput.hlsl and TerrainLitPasses.hlsl.
// Meshes (exported cliff shells): define NA_ARRAY_MESH and include after URP's Core.hlsl. The terrain-only functions are
// then left out, and the mesh shader calls NASampleArraySurface with its own world position and normal.

#include "TerrainRules.hlsl"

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
TEXTURE2D(_NATileWeights);                   // their weights in R, G, B
float4 _NATileControlParams;                 // tile min X, tile min Z, texel spacing 1, side 257; all zero when none is bound
TEXTURE2D(_NATileForm);                      // export form map, RGBA8 linear: R fine convexity, G broad convexity (0.5 = flat),
                                             // B sky visibility, A streaks; 257 x 257, bilinear
float4 _NATileFormParams;                    // tile min X, tile min Z, texel spacing 1, side 257; all zero when none is bound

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

// Close-range parallax relief and material surface levels.
#define NA_PARALLAX_START_METRES 18.0   // full relief nearer than this
#define NA_PARALLAX_END_METRES 30.0     // no relief beyond this
#define NA_PARALLAX_DEPTH_PER_TILE 0.06 // relief depth per metre of a material's tile size (4 m tile: 0.24 m)
#define NA_PARALLAX_DEPTH_MAX 0.4       // relief depth cap, metres
#define NA_PARALLAX_MIN_STEPS 6         // march steps looking straight at the surface
#define NA_PARALLAX_MAX_STEPS 16        // march steps at grazing angles
#define NA_PARALLAX_MIN_VIEW 0.35       // cosine floor of the view angle, which caps the shift at grazing angles
#define NA_PARALLAX_GRAZING_FADE 0.2    // relief fades out as the view cosine drops below this
#define NA_PARALLAX_SHADOW_STEPS 4      // self-shadow steps towards the sun
#define NA_PARALLAX_SHADOW_SOFT 0.03    // metres of blocking relief for a full shadow
#define NA_PARALLAX_SHADOW_STRENGTH 0.55 // share of colour lost in full relief shadow
#define NA_LEVEL_SCORE 2.0              // blend score per metre of surface level: higher materials overlap lower ones
#define NA_LEVEL_EDGE_SHARPEN 1.0       // blend edge width kept between materials whose levels differ (1 = the materials' own soft edges)
#define NA_LEVEL_STEP 0.04              // level difference (m) that counts as a full step
#define NA_LEVEL_SHADOW_SCORE 0.06      // blend-score distance over which a higher material's shadow fades out on a lower one
#define NA_LEVEL_SHADOW_ALBEDO 0.12     // share of colour lost at the foot of a full step
#define NA_LEVEL_SHADOW_AO 0.3          // share of occlusion lost at the foot of a full step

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
    float3 shift;                 // close-range parallax shift, world metres (each projection uses its own plane of it)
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
        float2 topUV = (p.xz + s.shift.xz) * t;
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
        float3 ps = p + s.shift;
        float2 sideUV = (s.sideIsX ? ps.zy : ps.xy) * t;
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

// One material's relief depth in metres (height map white to black): proportional to its tile size, so big stones get
// deep relief and fine grass shallow relief.
float NAParallaxDepth(uint id)
{
    return min(NA_PARALLAX_DEPTH_PER_TILE / _NATerrainMaterialProps[2 * id].x, NA_PARALLAX_DEPTH_MAX);
}

// The mixed relief surface at a world shift from the pixel, in metres relative to level 0: each used material's height
// map below its surface level, weighted by its rule weight. It reads the top and side projections with the same weights,
// gradients and anti-tiling as the shading, each at the shift projected onto its own plane.
float NAParallaxSurface(NATerrainRuleResult r, float3 positionWS, float3 shift, NAProjectionSetup s)
{
    float z = 0.0, sum = 0.0;
    float topWeight = 1.0 - s.sideWeight;
    [unroll]
    for (uint m = 0; m < 3; m++)
    {
        if (r.weights[m] <= 0.01 || r.materials[m] == NA_RULE_MISSING) continue;
        uint id = r.materials[m];
        float t = _NATerrainMaterialProps[2 * id].x;
        float tileSize = 1.0 / t;
        float3 p = positionWS + shift + float3(fmod(_NAWorldOffset.x, tileSize), 0.0, fmod(_NAWorldOffset.z, tileSize));
        float height = 0.0;
        [branch]
        if (topWeight > 0.0)
            height = topWeight * NASampleAlbedoHeight(p.xz * t, id, s.dpdx.xz * t, s.dpdy.xz * t, s.topPatch, s.stochastic).a;
        [branch]
        if (s.sideWeight > 0.0)
        {
            float2 sideUV = (s.sideIsX ? p.zy : p.xy) * t;
            float2 sideDX = (s.sideIsX ? s.dpdx.zy : s.dpdx.xy) * t, sideDY = (s.sideIsX ? s.dpdy.zy : s.dpdy.xy) * t;
            height += s.sideWeight * NASampleAlbedoHeight(sideUV, id, sideDX, sideDY, s.sidePatch, s.stochastic).a;
        }
        z += r.weights[m] * (_NATerrainMaterialProps[2 * id + 1].w - NAParallaxDepth(id) * (1.0 - height));
        sum += r.weights[m];
    }
    return sum > 0.0 ? z / sum : 0.0;
}

// World shift for close-range parallax: the view ray enters at the highest surface level among the blended materials
// and is marched down through the mixed relief until it meets it. The geometry stands for that level, so lower
// materials (and the dark of each height map) appear sunk below it. More steps are taken at low view angles.
// shadow returns 0..1: how much of the relief between the hit and the sun blocks the main light.
float3 NAParallaxShift(NATerrainRuleResult r, float3 positionWS, float3 n, NAProjectionSetup s, out float shadow)
{
    shadow = 0.0;
    // The entry level eases from the weighted mean level up to a higher material's level as that material's weight
    // grows (full at weight 0.2), so the shift stays continuous where a material starts to blend in.
    float level[3], weight[3];
    float sum = 0.0, mean = 0.0, deepest = 0.0;
    [unroll]
    for (uint m = 0; m < 3; m++)
    {
        bool used = r.weights[m] > 0.01 && r.materials[m] != NA_RULE_MISSING;
        weight[m] = used ? r.weights[m] : 0.0;
        level[m] = used ? _NATerrainMaterialProps[2 * r.materials[m] + 1].w : 0.0;
        if (used) deepest = max(deepest, NAParallaxDepth(r.materials[m]));
        sum += weight[m];
        mean += weight[m] * level[m];
    }
    if (sum <= 0.0) return 0.0;
    mean /= sum;
    float top = mean;
    [unroll]
    for (uint k = 0; k < 3; k++) top = max(top, lerp(mean, level[k], saturate(weight[k] / sum / 0.2)));
    float bottom = mean - deepest;   // the mixed surface never lies below this

    float3 v = normalize(GetCameraPositionWS() - positionWS);
    float vn = dot(v, n);
    if (vn <= 0.0) return 0.0;
    float3 perMetre = -(v - n * vn) / max(vn, NA_PARALLAX_MIN_VIEW);   // world shift per metre the ray descends
    float range = top - bottom;
    uint steps = (uint)lerp((float)NA_PARALLAX_MAX_STEPS, (float)NA_PARALLAX_MIN_STEPS, saturate(vn));
    float previousDepth = 0.0;
    float previousGap = top - NAParallaxSurface(r, positionWS, 0.0, s);
    float hit = 0.0;
    if (previousGap > 0.0)
    {
        hit = range;
        [loop]
        for (uint i = 1; i <= steps; i++)
        {
            float depth = range * i / steps;
            float gap = (top - depth) - NAParallaxSurface(r, positionWS, perMetre * depth, s);
            if (gap <= 0.0)
            {
                hit = previousDepth + (depth - previousDepth) * previousGap / max(previousGap - gap, 1e-5);
                break;
            }
            previousDepth = depth;
            previousGap = gap;
        }
    }
    float3 shift = perMetre * hit;

    // Self-shadow: walk from the hit towards the main light; relief above that path blocks it.
    float3 l = _MainLightPosition.xyz;
    float ln = dot(l, n);
    [branch]
    if (hit > 0.0 && ln > 0.05)
    {
        float3 perMetreUp = (l - n * ln) / max(ln, NA_PARALLAX_MIN_VIEW);   // world shift per metre the light ray rises
        [loop]
        for (uint j = 1; j <= NA_PARALLAX_SHADOW_STEPS; j++)
        {
            float rise = hit * j / (NA_PARALLAX_SHADOW_STEPS + 1);
            float surface = NAParallaxSurface(r, positionWS, shift + perMetreUp * rise, s);
            shadow = max(shadow, saturate((surface - (top - hit + rise)) / NA_PARALLAX_SHADOW_SOFT));
        }
        shadow *= saturate(ln / 0.2);   // no relief shadow when the sun is already behind the slope
    }
    return shift;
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

NATerrainRuleResult NAControlLookup(float2 absoluteXZ)
{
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
    if (_NATileFormParams.w > 0.0) NAApplyRuleForm(fields, NASampleForm(absoluteXZ));

    float2 grid = (NARuleWarpedXZ(absoluteXZ) - _NATileIDOrigin.xy) / _NATileIDOrigin.z;
    int2 cell = (int2)floor(grid);
    float2 f = grid - cell;
    uint4 texel[4] = { NALoadTileIDs(cell), NALoadTileIDs(cell + int2(1, 0)), NALoadTileIDs(cell + int2(0, 1)), NALoadTileIDs(cell + int2(1, 1)) };
    float texelWeight[4] = { (1.0 - f.x) * (1.0 - f.y), f.x * (1.0 - f.y), (1.0 - f.x) * f.y, f.x * f.y };
    return NAEvaluateRegionBlend(absolutePosition, n, fields, texel, texelWeight);
}

// positionWS: world position relative to the floating origin; n: unit geometric world normal.
NATerrainArraySurface NASampleArraySurface(float3 positionWS, float3 n, bool full)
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
    NATerrainRuleResult r;
    [branch]
    if (controlled) r = NAControlLookup(absoluteXZ);
    else r = NAEvaluateRulePath(absolutePosition, n);

    float cameraDistance = distance(positionWS, GetCameraPositionWS());
    NAProjectionSetup setup;
    setup.dpdx = dpdx;
    setup.dpdy = dpdy;
    setup.sideIsX = abs(n.x) > abs(n.z);
    setup.sideWeight = 1.0 - smoothstep(NA_SIDE_COS_FULL, NA_SIDE_COS_NONE, abs(n.y));
    setup.far = smoothstep(NA_FAR_START_METRES, NA_FAR_END_METRES, cameraDistance);
    setup.stochastic = 1.0 - smoothstep(NA_STOCHASTIC_START_METRES, NA_STOCHASTIC_END_METRES, cameraDistance);
    setup.topPatch = (NAStochasticPatch)0;
    setup.sidePatch = (NAStochasticPatch)0;
    if (setup.stochastic > 0.0)
    {
        setup.topPatch = NAGetStochasticPatch(absolutePosition.xz);
        if (setup.sideWeight > 0.0) setup.sidePatch = NAGetStochasticPatch(setup.sideIsX ? absolutePosition.zy : absolutePosition.xy);
    }
    // Close-range parallax on both projections, including steep rock and the cliff meshes.
    setup.shift = 0.0;
    float reliefShadow = 0.0;
    float relief = full ? 1.0 - smoothstep(NA_PARALLAX_START_METRES, NA_PARALLAX_END_METRES, cameraDistance) : 0.0;
    relief *= smoothstep(0.0, NA_PARALLAX_GRAZING_FADE, dot(normalize(GetCameraPositionWS() - positionWS), n));
    [branch]
    if (relief > 0.0)
    {
        setup.shift = relief * NAParallaxShift(r, positionWS, n, setup, reliefShadow);
        reliefShadow *= relief;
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
        layers[m] = NASampleTerrainLayer(id, positionWS, absoluteXZ, n, setup, full);
        float4 transition = _NATerrainMaterialProps[2 * (used ? id : 0u) + 1];
        width[m] = max(transition.y, NA_MIN_EDGE_WIDTH);
        level[m] = used ? transition.w : 0.0;
        float scatter = transition.z * (NAScatterNoise(absoluteXZ, id) - 0.5);
        score[m] = used ? (full ? r.weights[m] + layers[m].height * layers[m].heightContrast + scatter + NA_LEVEL_SCORE * level[m] : r.weights[m]) : -1e9;
        if (score[m] > best) { best = score[m]; bestWidth = width[m]; bestLevel = level[m]; }
    }

    float3 albedo = 0.0, normal = 0.0;
    float metallic = 0.0, smoothness = 0.0, occlusion = 0.0, sum = 0.0, shadow = 0.0;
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
        sum += w;
    }
    float inverse = 1.0 / max(sum, 1e-4);
    albedo *= inverse;
    albedo *= 1.0 - NA_PARALLAX_SHADOW_STRENGTH * reliefShadow;
    albedo *= 1.0 - NA_LEVEL_SHADOW_ALBEDO * shadow;
    occlusion *= 1.0 - NA_LEVEL_SHADOW_AO * shadow;

    if (full)
    {
        // Large-scale light and dark mottling, and a slight saturation drift.
        float mottling = NARuleValueNoise(absoluteXZ / NA_MACRO_LARGE_METRES, 601u) * NA_MACRO_LARGE_WEIGHT
            + NARuleValueNoise(absoluteXZ / NA_MACRO_MEDIUM_METRES, 602u) * (1.0 - NA_MACRO_LARGE_WEIGHT);
        albedo *= lerp(NA_MACRO_DARKEST, NA_MACRO_LIGHTEST, mottling);
        float luma = dot(albedo, float3(0.299, 0.587, 0.114));
        albedo = lerp(luma, albedo, 1.0 + (NARuleValueNoise(absoluteXZ / NA_MACRO_SATURATION_METRES, 603u) - 0.5) * 2.0 * NA_MACRO_SATURATION);

        NAApplyForm(form, absolutePosition, n, albedo, skyOcclusion);
    }

    // Weathered surfaces: detail normals pushed further from the geometric normal, deeper texture AO, rougher.
    float3 detail = normalize(normal * inverse + n * 1e-5);
    detail = normalize(n + (detail - n) * (1.0 + NA_FORM_WEATHER_NORMAL * weathering));

    surface.albedo = (half3)albedo;
    surface.normalWS = (half3)detail;
    surface.metallic = (half)(metallic * inverse);
    surface.smoothness = (half)(smoothness * inverse * (1.0 - NA_FORM_WEATHER_ROUGHEN * weathering));
    surface.occlusion = (half)(pow(saturate(occlusion * inverse), 1.0 + NA_FORM_WEATHER_AO * weathering) * skyOcclusion);
    return surface;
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
