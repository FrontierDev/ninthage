#ifndef NINTH_AGE_ROAD_MASONRY_INCLUDED
#define NINTH_AGE_ROAD_MASONRY_INCLUDED

// Stonework on simple meshes (RoadBridges in the editor). The mesh only says where a wall is; its stones, joints and wear are worked
// out for each pixel from pictures of stonework (RoadMasonry in the editor): the surface is moved by their height as the eye passes
// over it, so that stones stand in front of their joints and shade each other. The rock is the local one, turned and shifted on each
// stone. Include after TerrainArraySurface.hlsl, TerrainRoad.hlsl and TerrainRoadStone.hlsl.

#define NA_MASONRY_SIDE 1024.0       // texels along a picture
#define NA_MASONRY_SLOPE 150.0       // as the pictures were made: the steepest slope they hold
#define NA_MASONRY_DEEP_FROM 22.0    // camera distance over which stones cease to be moved by their height
#define NA_MASONRY_DEEP_END 34.0
#define NA_MASONRY_STEPS_LEAST 6.0   // steps along the line of sight, looking straight at a wall and along it
#define NA_MASONRY_STEPS_MOST 20.0
#define NA_MASONRY_SHADE_STEPS 5     // steps towards the sun
#define NA_MASONRY_FLATTEST 0.22     // sine of the smallest angle at which stones are still moved by their whole height
#define NA_MASONRY_WET 0.22          // metres above the water that stay wet,
#define NA_MASONRY_ALGAE 0.7         // and up to which something grows

TEXTURE2D_ARRAY(_Masonry); SAMPLER(sampler_Masonry);   // slope across and up, height 0..1, a number of each stone's own

struct NAMasonry
{
    float2 place;                 // in the picture
    float2 size;                  // metres the picture covers
    float picture, relief;        // which one; metres from its lowest to its highest
    float overgrown, loss;        // 0..1: how much grows on it, how many stones are gone
    float ground, water, earth;   // metres above the ground and the water, and the earth that lies on it 0..1
};

// The height of the stonework, 0..1. Lost stones are holes.
float NAMasonryHeight(NAMasonry m, float2 place, float lod)
{
    float2 stone = SAMPLE_TEXTURE2D_ARRAY_LOD(_Masonry, sampler_Masonry, place, m.picture, lod).ba;
    return stone.x * (stone.y < m.loss ? 0.15 : 1.0);
}

// materials: rock and earth, from NARoadStoneMaterials; n, t, b: unit vectors out of the wall, across it and up it; sun: unit vector towards it.
NATerrainArraySurface NAMasonrySurface(uint2 materials, NAMasonry m, float3 positionWS, float3 n, float3 t, float3 b, float3 sun)
{
    float2 dx = ddx(m.place), dy = ddy(m.place);
    float3 toEye = GetCameraPositionWS() - positionWS;
    float away = length(toEye), shade = 1.0;
    float2 place = m.place;
    float deep = m.relief * (1.0 - smoothstep(NA_MASONRY_DEEP_FROM, NA_MASONRY_DEEP_END, away));
    [branch]
    if (deep > 0.001)
    {
        float3 eye = float3(dot(toEye, t), dot(toEye, b), dot(toEye, n)) / away;
        float2 texelsX = dx * NA_MASONRY_SIDE, texelsY = dy * NA_MASONRY_SIDE;
        float lod = max(0.0, 0.5 * log2(max(1e-6, min(dot(texelsX, texelsX), dot(texelsY, texelsY)))));
        // Down into the wall until the line of sight meets a stone.
        float count = floor(lerp(NA_MASONRY_STEPS_MOST, NA_MASONRY_STEPS_LEAST, saturate(eye.z)));
        float2 run = -eye.xy / max(eye.z, NA_MASONRY_FLATTEST) * deep / m.size;
        float at = 1.0, before = 1.0, under = 0.0, last = 0.0;
        [loop]
        for (float i = 1.0; i <= count; i += 1.0)
        {
            at = 1.0 - i / count;
            under = NAMasonryHeight(m, m.place + run * (1.0 - at), lod);
            if (under >= at) break;
            before = at;
            last = under;
        }
        // Where it met it, between the last two steps.
        float over = before - last, in_ = under - at;
        float met = lerp(before, at, saturate(over / max(1e-4, over + in_)));
        place += run * (1.0 - met);

        // Whether other stones stand between this place and the sun.
        float3 light = float3(dot(sun, t), dot(sun, b), dot(sun, n));
        if (light.z > 0.02)
        {
            float2 way = light.xy / max(light.z, 0.25) * deep / m.size;
            float hidden = 0.0;
            [unroll]
            for (int k = 1; k <= NA_MASONRY_SHADE_STEPS; k++)
            {
                float up = (1.0 - met) * k / (NA_MASONRY_SHADE_STEPS + 1.0);
                hidden = max(hidden, NAMasonryHeight(m, place + way * up, lod) - met - up);
            }
            shade = 1.0 - saturate(5.0 * hidden) * saturate(deep / m.relief);
        }
    }

    float4 stone = SAMPLE_TEXTURE2D_ARRAY_GRAD(_Masonry, sampler_Masonry, place, m.picture, dx, dy);
    float height = stone.b, own = stone.a;
    float gone = own < m.loss ? 1.0 : 0.0;
    height *= 1.0 - 0.85 * gone;
    float2 slope = stone.rg * 2.0 - 1.0;
    slope *= abs(slope) * NA_MASONRY_SLOPE * m.relief / m.size * (1.0 - 0.7 * gone);

    // The rock, turned about and shifted to another part of the material on each stone.
    float4 props = _NATerrainMaterialProps[2 * materials.x];
    float scale = props.x * NA_STONE_UV_SCALE;
    float2 metres = place * m.size;
    float s, c;
    sincos(6.2831853 * own, s, c);
    float2x2 turn = float2x2(c, -s, s, c);
    float2 uv = mul(turn, metres) * scale + 17.0 * float2(frac(own * 13.0), frac(own * 29.0));
    float2 uvX = mul(turn, dx * m.size) * scale, uvY = mul(turn, dy * m.size) * scale;
    float3 albedo = SAMPLE_TEXTURE2D_ARRAY_GRAD(_NATerrainAlbedoHeight, sampler_NATerrainAlbedoHeight, uv, materials.x, uvX, uvY).rgb;
    float4 rock = SAMPLE_TEXTURE2D_ARRAY_GRAD(_NATerrainNormalSurface, sampler_NATerrainNormalSurface, uv, materials.x, uvX, uvY);
    float2 bumps = mul((rock.rg * 2.0 - 1.0) * props.y, turn);   // turned back
    float smoothness = rock.b;

    // The road's earth, in the joints, against the ground and where it lies on the deck.
    float4 soilProps = _NATerrainMaterialProps[2 * materials.y];
    float2 soilUV = metres * soilProps.x;
    float3 soil = SAMPLE_TEXTURE2D_ARRAY_GRAD(_NATerrainAlbedoHeight, sampler_NATerrainAlbedoHeight, soilUV, materials.y, dx * m.size * soilProps.x, dy * m.size * soilProps.x).rgb;
    soil = lerp(soil, dot(soil, float3(0.299, 0.587, 0.114)) * NA_ROAD_DUST, 0.35);

    float patches = 0.6 * NARoadNoise(metres, 0.9, 1821u) + 0.4 * NARoadNoise(metres, 0.23, 1822u);
    float low = NARoadFall(0.0, 0.5, m.ground + 0.5 * (patches - 0.5));
    NARoadStoneWear(metres, own, low, m.overgrown, 0.0, soil, albedo, smoothness);
    float joint = NARoadFall(0.12, 0.42, height);
    albedo = lerp(albedo, 0.8 * soil, 0.75 * joint);
    float buried = max(NARoadFall(-0.03, 0.06, m.ground + 0.12 * (patches - 0.5)), m.earth > 0.0 ? NARuleSS(-0.08, 0.1, m.earth * (0.55 + 0.9 * patches) - height) : 0.0);
    albedo = lerp(albedo, soil, buried);
    slope *= 1.0 - 0.8 * buried;
    bumps *= 1.0 - 0.6 * buried;
    smoothness *= 1.0 - 0.6 * max(joint, buried);

    // Dark and wet at the water, and green a little above it.
    float reach = m.water + 0.35 * (patches - 0.5);
    float wet = NARoadFall(0.4 * NA_MASONRY_WET, NA_MASONRY_WET, reach);
    float algae = NARoadFall(NA_MASONRY_WET, NA_MASONRY_ALGAE, reach) * (0.35 + 0.5 * patches);
    albedo = lerp(albedo, float3(0.062, 0.07, 0.03) * lerp(0.6, 1.4, patches), algae);
    albedo *= 1.0 - 0.5 * wet;
    smoothness = lerp(smoothness, 0.6, 0.7 * wet * smoothstep(-0.1, 0.0, m.water));

    NATerrainArraySurface surface;
    surface.normalWS = (half3)normalize(n + t * (bumps.x - slope.x) + b * (bumps.y - slope.y));
    surface.albedo = (half3)(albedo * lerp(0.4, 1.0, shade));
    surface.metallic = (half)props.z;
    surface.smoothness = (half)smoothness;
    surface.occlusion = (half)(rock.a * lerp(0.42, 1.0, smoothstep(0.05, 0.6, max(height, buried))));
    return surface;
}

#endif
