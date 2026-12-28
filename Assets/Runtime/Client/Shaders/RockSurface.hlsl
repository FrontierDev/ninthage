#ifndef NINTH_AGE_ROCK_SURFACE_INCLUDED
#define NINTH_AGE_ROCK_SURFACE_INCLUDED

// The surface of the studio's boulders and rock formations. Their meshes are simple; chips, beds and cracks are worked out for each
// pixel from pictures of broken stone (RockRelief in the editor), into which the line of sight is followed. The rock itself is the
// local one, from the terrain's own materials, and the ground's own material climbs onto its foot and lies on top of it.
// Include after TerrainArraySurface.hlsl, with NA_ARRAY_MESH defined.

#define NA_ROCK_SLOPE 60.0           // must equal RockRelief.MOST_SLOPE
#define NA_ROCK_SIDE 1024.0          // texels along a picture
#define NA_ROCK_METRES 4.0           // the size of a picture on a large rock; smaller rocks have a finer grain
#define NA_ROCK_DEPTH 0.17           // metres from its lowest to its highest there
#define NA_ROCK_DEEP_FROM 20.0       // camera distance over which the surface ceases to be moved by its height
#define NA_ROCK_DEEP_END 34.0
#define NA_ROCK_STEPS_LEAST 5.0      // steps along the line of sight, looking straight at the rock and along it
#define NA_ROCK_STEPS_MOST 16.0
#define NA_ROCK_SHADE_STEPS 4        // steps towards the sun
#define NA_ROCK_FLATTEST 0.28        // sine of the smallest angle at which the surface is still moved by its whole height
#define NA_ROCK_BROAD 4.7            // the same picture again, so many times larger, for the shape between the mesh and the grain
#define NA_ROCK_LEAST_SHARE 0.04     // sides that face a direction less than this are not drawn from it
#define NA_ROCK_SOIL 0.45            // metres above the ground up to which soil lies in the hollows
#define NA_ROCK_GROUND_STEP 0.75     // metres to either side at which the slope of the ground is measured

TEXTURE2D_ARRAY(_RockRelief); SAMPLER(sampler_RockRelief);   // slope across and up, height, hollow or ridge
TEXTURE2D(_NATileHeight);            // the tile's terrain heightmap (TerrainTilePaint), 257 x 257, 1 m
float4 _NATileHeightParams;          // terrain world Y, terrain height range, 1 when bound (else 0), unused

struct NARock
{
    float3 positionWS;
    float3 normalWS;                 // of the mesh
    float4 baked;                    // open to the sky, edge, height, grain (RockMeshData)
    uint rock, ground;               // palette ids
    float picture;                   // which one
    float overgrown;                 // 0..1: how much of the ground lies on its top
};

float NARockGroundY(float2 positionXZ, float otherwise)
{
    if (_NATileHeightParams.z <= 0.0) return otherwise;
    float2 uv = (clamp(positionXZ + _NAWorldOffset.xz - _NATileControlParams.xy, 0.0, 256.0) + 0.5) / 257.0;
    float h = UnpackHeightmap(SAMPLE_TEXTURE2D_LOD(_NATileHeight, sampler_linear_clamp, uv, 0)) * (65535.0 / 32766.0);
    return _NATileHeightParams.x + saturate(h) * _NATileHeightParams.y;
}

// What one of the three directions along the axes sees of the rock.
struct NARockSide
{
    float3 albedo;
    float3 normal;                   // the material's, laid on the mesh
    float3 slope;                    // metres of height per metre along the rock, as a direction in the world
    float height, hollow, broad, smoothness, occlusion;
};

// A place counted from where the pictures of this size begin: far from the world's middle it would be too coarse otherwise.
float3 NARockWrap(float3 positionWS, float period) { return positionWS + float3(fmod(_NAWorldOffset.x, period), fmod(_NAWorldOffset.y, period), fmod(_NAWorldOffset.z, period)); }

float2 NARockPlace(float3 p, uint axis) { return axis == 0 ? p.zy : axis == 1 ? p.xz : p.xy; }
float3 NARockSpread(float2 along, uint axis) { return axis == 0 ? float3(0.0, along.y, along.x) : axis == 1 ? float3(along.x, 0.0, along.y) : float3(along, 0.0); }

float2 NARockSlope(float2 packed)
{
    float2 s = packed * 2.0 - 1.0;
    return s * abs(s) * NA_ROCK_SLOPE;
}

// Follows the line of sight into the picture of one side. p: place, from NARockWrap; eye: unit vector towards the camera.
float3 NARockDeep(float3 p, float3 n, float3 eye, uint axis, float picture, float size, float depth, float lod)
{
    float facing = saturate(dot(eye, n));
    float count = floor(lerp(NA_ROCK_STEPS_MOST, NA_ROCK_STEPS_LEAST, facing));
    float3 run = -eye * (depth / max(facing, NA_ROCK_FLATTEST));
    float at = 1.0, before = 1.0, under = 0.0, last = 0.0;
    [loop]
    for (float i = 1.0; i <= count; i += 1.0)
    {
        at = 1.0 - i / count;
        under = SAMPLE_TEXTURE2D_ARRAY_LOD(_RockRelief, sampler_RockRelief, NARockPlace(p + run * (1.0 - at), axis) / size, picture, lod).b;
        if (under >= at) break;
        before = at;
        last = under;
    }
    float over = before - last, in_ = under - at;
    float met = lerp(before, at, saturate(over / max(1e-4, over + in_)));
    return run * (1.0 - met);
}

NARockSide NARockSideOf(NARock r, float3 p, float3 n, float3 dx, float3 dy, uint axis, float picture, float size, float depth, float detail)
{
    float2 place = NARockPlace(NARockWrap(p, size), axis), across = NARockPlace(dx, axis), down = NARockPlace(dy, axis);
    float4 relief = SAMPLE_TEXTURE2D_ARRAY_GRAD(_RockRelief, sampler_RockRelief, place / size, picture, across / size, down / size);
    float broadSize = size * NA_ROCK_BROAD;
    float4 broad = SAMPLE_TEXTURE2D_ARRAY_GRAD(_RockRelief, sampler_RockRelief, NARockPlace(NARockWrap(p, broadSize), axis) / broadSize + 0.37, picture, across / broadSize, down / broadSize);
    float4 props = _NATerrainMaterialProps[2 * r.rock];
    float t = props.x * max(1.0, 0.75 * detail);
    place = NARockPlace(NARockWrap(p, 1.0 / t), axis);
    float4 albedoHeight = SAMPLE_TEXTURE2D_ARRAY_GRAD(_NATerrainAlbedoHeight, sampler_NATerrainAlbedoHeight, place * t, r.rock, across * t, down * t);
    float4 surface = SAMPLE_TEXTURE2D_ARRAY_GRAD(_NATerrainNormalSurface, sampler_NATerrainNormalSurface, place * t, r.rock, across * t, down * t);
    float3 bumps = NAUnpackArrayNormal(surface, props.y);

    NARockSide side;
    side.albedo = albedoHeight.rgb;
    side.normal = axis == 0 ? NAWhiteoutX(bumps, n) : axis == 1 ? NAWhiteoutY(bumps, n) : NAWhiteoutZ(bumps, n);
    side.slope = NARockSpread(NARockSlope(relief.rg) * (depth / size) + NARockSlope(broad.rg) * (0.6 * depth / size), axis);
    side.height = relief.b;
    side.hollow = relief.a;
    side.broad = broad.a;
    side.smoothness = surface.b;
    side.occlusion = surface.a;
    return side;
}

// Lays the ground's own material on something that stands in it: a rock, a log. material: palette id; cover: how much of it, 0..1; n: the mesh's
// normal; ground: the terrain's height there, above: metres over it; soil: how high the ground climbs; open: how much sky the place sees.
void NARockLay(uint material, float cover, float3 positionWS, float3 dx, float3 dy, float3 n, float ground, float above, float soil, float open,
    inout float3 albedo, inout float3 normal, inout float smoothness, inout float occlusion, inout float shade)
{
    float4 props = _NATerrainMaterialProps[2 * material];
    float3 at = NARockWrap(positionWS, 1.0 / props.x) * props.x;
    float3 lies = pow(abs(n), 4.0);
    lies = max(lies / (lies.x + lies.y + lies.z) - NA_ROCK_LEAST_SHARE, 0.0);
    lies /= lies.x + lies.y + lies.z;
    float4 soilAlbedo = 0.0, soilSurface = 0.0;
    [loop]   // not unrolled: three copies of this and of the one below exhaust the terrain shader's registers
    for (uint side = 0; side < 3; side++)
    {
        [branch]
        if (lies[side] > 0.0)
        {
            float2 place = NARockPlace(at, side), across = NARockPlace(dx, side) * props.x, down = NARockPlace(dy, side) * props.x;
            soilAlbedo += lies[side] * SAMPLE_TEXTURE2D_ARRAY_GRAD(_NATerrainAlbedoHeight, sampler_NATerrainAlbedoHeight, place, material, across, down);
            soilSurface += lies[side] * SAMPLE_TEXTURE2D_ARRAY_GRAD(_NATerrainNormalSurface, sampler_NATerrainNormalSurface, place, material, across, down);
        }
    }
    float3 level = n;
    if (_NATileHeightParams.z > 0.0)
    {
        float2 q = positionWS.xz;
        level = normalize(float3(NARockGroundY(q - float2(NA_ROCK_GROUND_STEP, 0.0), ground) - NARockGroundY(q + float2(NA_ROCK_GROUND_STEP, 0.0), ground), 2.0 * NA_ROCK_GROUND_STEP,
            NARockGroundY(q - float2(0.0, NA_ROCK_GROUND_STEP), ground) - NARockGroundY(q + float2(0.0, NA_ROCK_GROUND_STEP), ground)));
    }
    else level = float3(0.0, 1.0, 0.0);
    // Right at the ground it is lit as the ground is, higher up as the rock under it.
    float lying = 1.0 - smoothstep(0.0, 1.4 * soil, above);
    float3 bent = normalize(lerp(normalize(n + 0.5 * (normal - n) + float3(0.0, 0.4, 0.0)), level, lying));
    float3 soilNormal = normalize(NAWhiteoutY(NAUnpackArrayNormal(soilSurface, props.y), bent));
    float shown = smoothstep(0.0, 1.0, saturate(cover * (0.7 + 0.6 * soilAlbedo.a)));
    albedo = lerp(albedo, soilAlbedo.rgb, shown);
    normal = normalize(lerp(normal, soilNormal, shown));
    smoothness = lerp(smoothness, soilSurface.b, shown);
    occlusion = lerp(occlusion, soilSurface.a * lerp(1.0, open, 0.5), shown);
    shade = lerp(shade, 1.0, shown);
}

// sun: unit vector towards it; ground: world height (relative to the floating origin) of the ground the rock stands in, from
// which soil climbs onto its foot.
// dx, dy: the screen derivatives of the position. Taking them as arguments lets a caller work the rock out inside a
// branch: every read below is by explicit gradient or level, so none of it needs the quad.
NATerrainArraySurface NARockSurfaceWith(NARock r, float3 sun, float ground, float3 dx, float3 dy)
{
    float3 n = normalize(r.normalWS);
    // Exactly the same for every pixel of a rock: far from the world's middle the least difference would shift the pictures.
    float detail = max(round(16.0 * r.baked.a) * 0.25, 0.5);
    float size = NA_ROCK_METRES / detail, depth = NA_ROCK_DEPTH / detail;
    float3 p = r.positionWS + _NAWorldOffset.xyz;   // only for noise
    float3 eye = GetCameraPositionWS() - r.positionWS;
    float away = length(eye);
    eye /= away;

    // Beds lie flat, so from above a layered rock shows only what is worn.
    float3 pictures = float3(r.picture, r.picture == 1.0 ? 0.0 : r.picture, r.picture);
    float3 share = pow(abs(n), 5.0);
    share /= share.x + share.y + share.z;
    share = max(share - NA_ROCK_LEAST_SHARE, 0.0);

    float deep = 1.0 - smoothstep(NA_ROCK_DEEP_FROM, NA_ROCK_DEEP_END, away);
    float lod = max(0.0, log2(max(1e-5, min(length(dx), length(dy)) * NA_ROCK_SIDE / size)));
    float3 albedo = 0.0, normal = 0.0, slope = 0.0;
    float height = 0.0, hollow = 0.0, broad = 0.0, smoothness = 0.0, occlusion = 0.0, sum = 0.0, shade = 0.0;
    [loop]   // not unrolled: three copies of the whole body exceed the terrain shader's register limit
    for (uint axis = 0; axis < 3; axis++)
    {
        [branch]
        if (share[axis] > 0.0)
        {
            float3 at = r.positionWS;
            [branch]
            if (deep > 0.0) at += NARockDeep(NARockWrap(at, size), n, eye, axis, pictures[axis], size, depth * deep, lod);
            NARockSide side = NARockSideOf(r, at, n, dx, dy, axis, pictures[axis], size, depth, detail);
            // Whether something stands between this place and the sun.
            float lit = 1.0, rise = dot(sun, n);
            [branch]
            if (deep > 0.0 && rise > 0.02)
            {
                float3 way = sun * (depth / max(rise, 0.3));
                float hidden = 0.0;
                [unroll]
                for (int k = 1; k <= NA_ROCK_SHADE_STEPS; k++)
                {
                    float up = (1.0 - side.height) * k / (NA_ROCK_SHADE_STEPS + 1.0);
                    hidden = max(hidden, SAMPLE_TEXTURE2D_ARRAY_LOD(_RockRelief, sampler_RockRelief, NARockPlace(NARockWrap(at, size) + way * up, axis) / size, pictures[axis], lod).b - side.height - up);
                }
                lit = 1.0 - saturate(6.0 * hidden) * deep;
            }
            // Where two directions meet, the one that stands higher shows.
            float w = share[axis] * (0.1 + side.height * side.height);
            albedo += w * side.albedo;
            normal += w * side.normal;
            slope += w * side.slope;
            height += w * side.height;
            hollow += w * side.hollow;
            broad += w * side.broad;
            smoothness += w * side.smoothness;
            occlusion += w * side.occlusion;
            shade += w * lit;
            sum += w;
        }
    }
    float one = 1.0 / sum;
    albedo *= one; slope *= one; height *= one; hollow *= one; broad *= one; smoothness *= one; occlusion *= one; shade *= one;
    normal = normalize(normal);
    slope -= n * dot(slope, n);
    normal = normalize(normal - slope);

    // Dust and damp darken hollows and clefts, and wind and rain keep edges pale.
    float edge = 2.0 * r.baked.g - 1.0;
    float worn = 0.55 * (2.0 * hollow - 1.0) + 0.35 * (2.0 * broad - 1.0) + 0.4 * edge;
    albedo *= worn < 0.0 ? lerp(1.0, 0.42, saturate(-worn)) : 1.0 + 0.55 * saturate(worn);
    float2 absoluteXZ = p.xz;
    float mottling = NARuleValueNoise(absoluteXZ / NA_MACRO_LARGE_METRES, 601u) * NA_MACRO_LARGE_WEIGHT + NARuleValueNoise(absoluteXZ / NA_MACRO_MEDIUM_METRES, 602u) * (1.0 - NA_MACRO_LARGE_WEIGHT);
    float macro = lerp(NA_MACRO_DARKEST, NA_MACRO_LIGHTEST, mottling);
    // Rain runs down steep sides in streaks.
    float streak = NARuleValueNoise(float2((abs(n.x) > abs(n.z) ? p.z : p.x) * 1.3 * detail, p.y * 0.12 * detail), 1761u);
    albedo *= 1.0 - 0.3 * smoothstep(0.55, 0.9, streak) * (1.0 - abs(n.y));
    occlusion *= lerp(0.35, 1.0, r.baked.r) * lerp(0.55, 1.0, smoothstep(0.1, 0.55, hollow + 0.25 * height));

    // The ground's own material: it climbs onto the foot, lies in the hollows above that, and on the top where it is flat.
    float above = r.positionWS.y - ground;
    float patches = 0.6 * NARuleValueNoise(p.xz * 1.1 + p.y * 0.7, 1762u) + 0.4 * NARuleValueNoise(p.xz * 3.7 - p.y * 2.1, 1763u);
    float soil = NA_ROCK_SOIL / detail;
    float foot = 1.0 - smoothstep(-0.15, 1.0, above / soil - 1.1 * (patches - 0.5) + 0.9 * (height - 0.5));
    // Right at the ground there is nothing else, so that no line shows where the two meet.
    foot = max(foot, 1.0 - smoothstep(0.1, 0.6, above / soil + 0.4 * (height - 0.5)));
    float top = r.overgrown * smoothstep(0.62, 0.9, n.y - 0.35 * dot(slope, slope));
    top = smoothstep(0.0, 0.35, top * (0.75 + 0.8 * patches) - 0.75 * (height - 0.25) - 0.25 * (1.0 - r.overgrown) - 0.25 * saturate(edge));
    float cover = max(foot, top);
    [branch]
    if (cover > 0.0 && r.ground != NA_RULE_MISSING)
        NARockLay(r.ground, cover, r.positionWS, dx, dy, n, ground, above, soil, r.baked.r, albedo, normal, smoothness, occlusion, shade);
    // The rock keeps the sky from the ground at its foot, and the ground from the rock.
    occlusion *= lerp(0.6, 1.0, saturate(above / (2.0 * soil)));

    NATerrainArraySurface surface;
    surface.albedo = (half3)(albedo * macro * lerp(0.45, 1.0, shade));
    surface.normalWS = (half3)normal;
    surface.metallic = 0.0h;
    surface.smoothness = (half)smoothness;
    surface.occlusion = (half)occlusion;
    return surface;
}

// The same, taking the derivatives here, for a caller that draws the rock at every pixel.
NATerrainArraySurface NARockSurfaceOn(NARock r, float3 sun, float ground)
{
    return NARockSurfaceWith(r, sun, ground, ddx(r.positionWS), ddy(r.positionWS));
}

// The same, for a rock standing in the terrain under the place itself.
NATerrainArraySurface NARockSurface(NARock r, float3 sun)
{
    return NARockSurfaceOn(r, sun, NARockGroundY(r.positionWS.xz, 0.0));
}

#endif
