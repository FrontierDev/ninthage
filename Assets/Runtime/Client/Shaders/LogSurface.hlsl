#ifndef NINTH_AGE_LOG_SURFACE_INCLUDED
#define NINTH_AGE_LOG_SURFACE_INCLUDED

// The surface of the studio's logs, stumps and piles. Their meshes are simple; furrows, scales, grain and rings are worked out for each
// pixel from pictures of wood (WoodRelief in the editor), into which the line of sight is followed. Bark comes off in patches and shows
// the wood under it, moss grows on top, and the ground's own material climbs onto the lower side as it does on rocks.
// Include after RockSurface.hlsl.

#define NA_LOG_BARK 0u               // LogPart
#define NA_LOG_WOOD 1u
#define NA_LOG_END 2u
#define NA_LOG_FUNGUS 3u
#define NA_LOG_BARE 2.0              // which picture is bare wood, and which a sawn end
#define NA_LOG_RINGS 3.0
#define NA_LOG_METRES 4.0            // must equal LogMeshData.MOST_METRES
#define NA_LOG_DEPTH 0.042           // from the lowest place of bark to its highest, as a share of the picture's width
#define NA_LOG_WOOD_DEPTH 0.02       // the same for wood
#define NA_LOG_DEEP_FROM 14.0        // camera distance over which the surface ceases to be moved by its height
#define NA_LOG_DEEP_END 24.0
#define NA_LOG_SOIL 0.22             // metres above the ground up to which soil lies on it
#define NA_LOG_DAMP 0.7              // and up to which it is darkened by damp

TEXTURE2D_ARRAY(_WoodRelief); SAMPLER(sampler_WoodRelief);   // as _RockRelief: slope across and up, height, hollow or ridge

struct NALog
{
    float3 positionWS;
    float3 normalWS;                 // of the mesh
    float4 tangentWS;                // the way U runs; w: to which side of it V runs
    float2 uv;                       // in pictures
    float4 baked;                    // open to the sky, bark lost, part, metres in a picture (LogMeshData)
    uint ground;                     // palette id
    float bark;                      // which picture its bark is
    float barkLost, mossy;           // 0..1
    float3 barkDark, barkLight, wood, moss, fungus, glow;
    float crackGlow, fungusGlow;
};

// Follows the line of sight into a picture. eye: towards the camera, along U, along V and out of the surface. Returns how far the place moves, in pictures.
float2 NALogDeep(float2 uv, float3 eye, float picture, float depth, float lod)
{
    float count = floor(lerp(NA_ROCK_STEPS_MOST, NA_ROCK_STEPS_LEAST, saturate(eye.z)));
    float2 run = -eye.xy * (depth / max(eye.z, NA_ROCK_FLATTEST));
    float at = 1.0, before = 1.0, under = 0.0, last = 0.0;
    [loop]
    for (float i = 1.0; i <= count; i += 1.0)
    {
        at = 1.0 - i / count;
        under = SAMPLE_TEXTURE2D_ARRAY_LOD(_WoodRelief, sampler_WoodRelief, uv + run * (1.0 - at), picture, lod).b;
        if (under >= at) break;
        before = at;
        last = under;
    }
    float over = before - last, in_ = under - at;
    return run * (1.0 - lerp(before, at, saturate(over / max(1e-4, over + in_))));
}

// grey: how long the weather has had it.
float3 NALogWood(float3 wood, float height, float coarse, float grey)
{
    wood *= lerp(0.42, 1.1, saturate(0.5 + 0.9 * (height - 0.5) + 0.45 * (coarse - 0.5)));
    return lerp(wood, dot(wood, float3(0.3, 0.55, 0.15)) * float3(1.02, 1.0, 0.96), grey);
}

// sun: unit vector towards it. glow: what the place shines with by itself.
NATerrainArraySurface NALogSurface(NALog l, float3 sun, out float3 glow)
{
    float3 n = normalize(l.normalWS), t = normalize(l.tangentWS.xyz - n * dot(l.tangentWS.xyz, n)), b = cross(n, t) * l.tangentWS.w;
    float3 p = l.positionWS + _NAWorldOffset.xyz;   // only for noise
    float3 dx = ddx(l.positionWS), dy = ddy(l.positionWS), eye = GetCameraPositionWS() - l.positionWS;
    float2 du = ddx(l.uv), dv = ddy(l.uv);
    float away = length(eye);
    eye /= away;
    float deep = 1.0 - smoothstep(NA_LOG_DEEP_FROM, NA_LOG_DEEP_END, away);
    uint part = (uint)round(3.0 * l.baked.b);
    bool barked = part == NA_LOG_BARK && l.bark != NA_LOG_BARE;
    float picture = part == NA_LOG_BARK ? l.bark : part == NA_LOG_END ? NA_LOG_RINGS : NA_LOG_BARE;
    float depth = barked ? NA_LOG_DEPTH : NA_LOG_WOOD_DEPTH;
    float lod = max(0.0, log2(max(1e-5, min(length(du), length(dv)) * NA_ROCK_SIDE)));
    float ground = NARockGroundY(l.positionWS.xz, 0.0), above = l.positionWS.y - ground;
    float patches = 0.6 * NARuleValueNoise(float2(p.x + p.z, p.y - p.z) * 1.7, 1771u) + 0.4 * NARuleValueNoise(float2(p.x - p.z, p.y + p.x) * 5.3, 1772u);

    float3 albedo, normal = n;
    float height = 0.5, hollow = 0.5, smoothness = 0.12, occlusion = 1.0, shade = 1.0, crack = 0.0;
    [branch]
    if (part == NA_LOG_FUNGUS)
    {
        // Shelves in bands, pale at the rim and below.
        float band = 0.5 + 0.5 * sin(l.uv.x * 17.0 + 2.0 * patches);
        albedo = l.fungus * lerp(0.62, 1.15, band * 0.5 + 0.5 * smoothstep(0.55, 1.0, l.uv.x)) * lerp(1.25, 1.0, l.baked.g);
        smoothness = 0.3;
    }
    else
    {
        float3 looks = float3(dot(eye, t), dot(eye, b), dot(eye, n));
        float2 uv = l.uv;
        [branch]
        if (deep > 0.0) uv += NALogDeep(uv, looks, picture, depth * deep, lod);
        float4 relief = SAMPLE_TEXTURE2D_ARRAY_GRAD(_WoodRelief, sampler_WoodRelief, uv, picture, du, dv);
        height = relief.b;
        hollow = relief.a;
        float2 slope = NARockSlope(relief.rg) * depth;
        float coarse = NARuleValueNoise(uv * float2(3.0, 1.3) + 7.0, 1773u);   // streaks along the wood

        float3 bare = NALogWood(l.wood, height, coarse, part == NA_LOG_BARK ? 0.45 : 0.3);
        if (part == NA_LOG_END)
        {
            // The heart is darker than the wood round it, and there is bark round the edge.
            float r = 2.0 * length(l.uv - 0.5);
            bare *= lerp(0.72, 1.08, smoothstep(0.25, 0.62, r + 0.12 * (patches - 0.5)));
            if (l.bark != NA_LOG_BARE) bare = lerp(bare, lerp(l.barkDark, l.barkLight, 0.7 * height), smoothstep(0.885, 0.91, r));
        }
        albedo = bare;
        if (part == NA_LOG_BARK)
        {
            float tone = saturate(0.1 + 0.75 * height + 0.5 * (hollow - 0.5) + 0.3 * (coarse - 0.5) + 0.25 * (patches - 0.5));
            float3 bark = lerp(l.barkDark, l.barkLight, tone);
            [branch]
            if (barked)
            {
                // Where the bark has come off. It breaks along its own furrows, and stands higher than the wood under it.
                float lost = 1.3 * (l.barkLost + l.baked.g) - 0.15, whole = 0.62 * NARuleValueNoise(l.uv * float2(4.0, 1.6), 1774u) + 0.23 * patches + 0.3 * height;
                float off = (lost - whole) / 0.05;
                [branch]
                if (off > -1.0)
                {
                    float4 under = SAMPLE_TEXTURE2D_ARRAY_GRAD(_WoodRelief, sampler_WoodRelief, l.uv, NA_LOG_BARE, du, dv);
                    float3 bareAt = NALogWood(l.wood, under.b, coarse, 0.45);
                    float gone = saturate(off), rim = gone * (1.0 - smoothstep(1.0, 3.0, off));
                    bark = lerp(bark, bareAt * (1.0 - 0.6 * rim), gone);
                    slope = lerp(slope, NARockSlope(under.rg) * NA_LOG_WOOD_DEPTH, gone);
                    height = lerp(height, 0.45 * under.b, gone);
                    hollow = lerp(hollow, under.a, gone);
                    crack = gone;
                }
            }
            albedo = bark;
        }
        // Whether something stands between this place and the sun.
        float rise = dot(sun, n);
        [branch]
        if (deep > 0.0 && rise > 0.02)
        {
            float2 way = float2(dot(sun, t), dot(sun, b)) * (depth / max(rise, 0.3));
            float hidden = 0.0;
            [unroll]
            for (int k = 1; k <= NA_ROCK_SHADE_STEPS; k++)
            {
                float up = (1.0 - relief.b) * k / (NA_ROCK_SHADE_STEPS + 1.0);
                hidden = max(hidden, SAMPLE_TEXTURE2D_ARRAY_LOD(_WoodRelief, sampler_WoodRelief, uv + way * up, picture, lod).b - relief.b - up);
            }
            shade = 1.0 - saturate(5.0 * hidden) * deep * (1.0 - crack);
        }
        // Light in the depths of the furrows, on the bark and in the cracks of the wood.
        crack = saturate(1.0 - 2.6 * relief.b) * (1.0 - crack);
        normal = normalize(n - t * slope.x - b * slope.y);
        occlusion = lerp(0.3, 1.0, smoothstep(0.05, 0.5, hollow + 0.3 * height));
    }
    glow = part == NA_LOG_FUNGUS ? l.glow * l.fungusGlow * (l.baked.g > 0.5 ? 0.25 : 1.0) : l.glow * (l.crackGlow * crack * crack);

    // Damp climbs into the wood from the ground.
    albedo *= lerp(0.62, 1.0, smoothstep(0.0, NA_LOG_DAMP, above + 0.3 * (patches - 0.5)));
    float open = l.baked.r;
    occlusion *= lerp(0.25, 1.0, open);

    // Moss: cushions on top, first where it is shaded and where the bark holds water.
    if (part != NA_LOG_FUNGUS && l.mossy > 0.0)
    {
        float2 q = l.uv * (NA_LOG_METRES * l.baked.a);   // metres on the surface
        float fine = NARuleValueNoise(q * 31.0, 1775u), tuft = NARuleValueNoise(q * 9.0 + 3.0, 1776u);
        float lies = 0.55 * n.y + 0.9 * patches + 0.3 * tuft + 0.35 * (height - 0.5) - (part == NA_LOG_BARK ? 0.0 : 0.35);
        float mossy = smoothstep(0.0, 0.16, lies - lerp(1.75, 0.42, l.mossy)) * smoothstep(0.1, 0.35, open);
        float3 green = l.moss * lerp(0.3, 1.0, 0.6 * fine + 0.4 * tuft) * lerp(0.7, 1.1, hollow);
        green = lerp(green, dot(green, float3(0.35, 0.5, 0.15)) * float3(1.2, 1.05, 0.6), 0.45 * patches);   // dry in places
        albedo = lerp(albedo, green, mossy);
        normal = normalize(lerp(normal, normalize(n + 0.35 * (normal - n) + 0.45 * float3(fine - 0.5, 0.2, tuft - 0.5)), mossy));
        occlusion = lerp(occlusion, lerp(0.45, 1.0, 0.5 * fine + 0.5 * tuft) * lerp(0.4, 1.0, open), mossy);
        smoothness = lerp(smoothness, 0.05, mossy);
        shade = lerp(shade, 1.0, 0.6 * mossy);
        glow *= 1.0 - mossy;
    }

    // The ground's own material climbs onto the lower side, and lies on the floor of a hollow log.
    float foot = 1.0 - smoothstep(-0.1, 1.0, above / NA_LOG_SOIL - 1.0 * (patches - 0.5) + 0.7 * (height - 0.5));
    foot = max(foot, 1.0 - smoothstep(0.1, 0.55, above / NA_LOG_SOIL + 0.3 * (height - 0.5)));
    [branch]
    if (foot > 0.0 && part != NA_LOG_FUNGUS && l.ground != NA_RULE_MISSING)
    {
        NARockLay(l.ground, foot, l.positionWS, dx, dy, n, ground, above, NA_LOG_SOIL, open, albedo, normal, smoothness, occlusion, shade);
        glow *= 1.0 - foot;
    }
    occlusion *= lerp(0.6, 1.0, saturate(above / (2.0 * NA_LOG_SOIL)));

    NATerrainArraySurface surface;
    surface.albedo = (half3)(albedo * lerp(0.45, 1.0, shade));
    surface.normalWS = (half3)normal;
    surface.metallic = 0.0h;
    surface.smoothness = (half)smoothness;
    surface.occlusion = (half)occlusion;
    return surface;
}

#endif
