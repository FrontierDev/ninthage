#ifndef NINTH_AGE_TREE_SHADING_INCLUDED
#define NINTH_AGE_TREE_SHADING_INCLUDED

// What a tree surface is: colour, occlusion and bark relief. Lighting is left to the same URP lighting the terrain uses,
// so trees sit in the ground they stand on at every time of day.

// Leaf cards seen edge-on turn into hard lines. Raising the mask cutoff as a card tilts away makes it vanish instead.
// facing = abs(dot(the card's own flat normal, view direction)).
float TreeCardCutoff(float facing, float cutoff)
{
    return lerp(1.01, cutoff, smoothstep(0.08, 0.30, facing));
}

// Four flat colours from deep shade to sunlit tip. Each painted leaf takes one, with a narrow soft step between them.
// exposure: 0 deep in the crown or under a clump .. 1 on top of an outer clump (vertex colour R).
// clumpTone and leafTone: 0..1 variation per card and per painted leaf.
float3 TreeLeafAlbedo(float exposure, float clumpTone, float leafTone, float3 cDark, float3 cMid, float3 cLight, float3 cTip)
{
    float t = exposure * 0.86 + (leafTone - 0.5) * 0.42 + (clumpTone - 0.5) * 0.20;
    float3 c = lerp(cDark, cMid, smoothstep(0.30, 0.40, t));
    c = lerp(c, cLight, smoothstep(0.60, 0.70, t));
    return lerp(c, cTip, smoothstep(0.86, 0.96, t));
}

float TreeLeafOcclusion(float exposure)
{
    return lerp(0.7, 1.0, exposure);
}

// Sunlight coming through thin leaves, seen from the shaded side. Multiply by albedo, sun colour and shadow.
float TreeLeafTransmission(float3 n, float3 viewDir, float3 sunDir, float exposure)
{
    float through = saturate(-dot(n, sunDir) * 0.6 + 0.4) * pow(saturate(dot(-viewDir, sunDir)), 2.0);
    return through * exposure * 0.8;
}

// Bark relief without stored tangents: the frame comes from how position and UV change across the pixel.
float3 TreeBarkNormal(float3 n, float2 packedXY, float3 dpdx, float3 dpdy, float2 duvdx, float2 duvdy)
{
    float3 r1 = cross(dpdy, n), r2 = cross(n, dpdx);
    float3 t = r1 * duvdx.x + r2 * duvdy.x, b = r1 * duvdx.y + r2 * duvdy.y;
    float inv = rsqrt(max(max(dot(t, t), dot(b, b)), 1e-20));
    float2 xy = packedXY * 2.0 - 1.0;
    return normalize(n + (t * xy.x + b * xy.y) * inv * 1.1);
}

// What glows by itself. Solid parts carry how much as a negative card flag; leaf cards and known plants have none.
float3 TreeGlow(float card, float3 glow, float strength, float hash, float time)
{
    return glow * (saturate(-card) * strength * (0.85 + 0.15 * sin(time * 0.8 + hash * 6.2831)));
}

// Fire or light deep in the cracks of the bark. tone: the bark's, 0 in a crack .. 1 on a ridge.
float3 TreeBarkGlow(float tone, float3 glow, float strength, float hash, float time)
{
    float deep = saturate(1.0 - tone * 1.9);
    return glow * (deep * deep * strength * (0.8 + 0.2 * sin(time * 0.8 + hash * 6.2831)));
}

// A number 0..1 of the tree's own, from its turn and scale. Its position would not do: that changes when the floating origin moves.
float TreeHash(float3 objectXAxisWS)
{
    return frac(sin(dot(objectXAxisWS, float3(12.9898, 37.719, 78.233))) * 43758.5453);
}

// Every tree a slightly different green, without a material of its own.
float3 TreeTint(float hash)
{
    float3 r = frac(hash * float3(7.13, 17.77, 31.31)) - 0.5;
    return (1.0 + r * float3(0.12, 0.05, 0.10)) * (1.0 + 0.10 * r.y);
}

// Wind from baked vertex data: weight (vertex colour B), phase (UV1.x), flutter (UV1.y). dir is the world wind direction on XZ,
// strength 0..1. Returns metres to add to the world position. A tree sways as one, with its own timing from TreeHash.
float3 TreeWind(float3 positionOS, float weight, float phase, float flutter, float hash, float time, float2 dir, float strength)
{
    float own = hash * 6.2831;
    float sway = sin(time * 1.1 + own) * 0.5 + sin(time * 0.37 + own * 1.7) * 0.5;
    float branch = sin(time * 2.3 + phase * 6.2831) * 0.18 * flutter;
    float2 push = dir * ((sway * 0.6 + 0.4 + branch) * strength * weight * 0.7);
    float leaf = sin(time * 6.5 + phase * 40.0 + positionOS.x * 2.0) * flutter * weight * strength * 0.05;
    return float3(push.x, leaf, push.y);
}

#endif
