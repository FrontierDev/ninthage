#ifndef NINTH_AGE_FLOWER_SHADING_INCLUDED
#define NINTH_AGE_FLOWER_SHADING_INCLUDED

// What a flower's surface is: colour and glow. Lighting is left to URP, as for trees. Include after TreeShading.hlsl.
// part: 0 leaf, 1 stem, 2 petal, 3 heart and its threads. across: 0 in the middle of a petal .. 1 at its edge.
// baked: R open sky, G along a petal or leaf (0 foot .. 1 tip), B wind, A tone.

struct FlowerColours
{
    float3 leafDark, leafMid, leafLight, leafTip;
    float3 stemDark, stemLight;
    float3 petalFoot, petalMid, petalTip;
    float3 heartDark, heartLight;
    float stripe;                       // how strongly a line shows down the middle of each petal
};

float3 FlowerAlbedo(float part, float across, float4 baked, FlowerColours c)
{
    if (part < 0.5) return TreeLeafAlbedo(baked.r, baked.a, lerp(0.75, 0.4, across), c.leafDark, c.leafMid, c.leafLight, c.leafTip);
    if (part < 1.5) return lerp(c.stemDark, c.stemLight, saturate(baked.r + (baked.a - 0.5) * 0.3));
    if (part > 2.5) return lerp(c.heartDark, c.heartLight, smoothstep(0.15, 0.75, baked.g));

    // Three flat colours from foot to tip with narrow soft steps, like brushwork. The step runs farther out in the middle.
    float t = baked.g + (baked.a - 0.5) * 0.22 + (across - 0.5) * 0.16;
    float3 petal = lerp(c.petalFoot, c.petalMid, smoothstep(0.20, 0.34, t));
    petal = lerp(petal, c.petalTip, smoothstep(0.62, 0.80, t));
    float stripe = (1.0 - smoothstep(0.10, 0.26, across + baked.g * 0.12)) * c.stripe;
    petal = lerp(petal, c.petalFoot, stripe);
    return petal * lerp(0.72, 1.0, baked.r) * (0.92 + 0.16 * baked.a);
}

// 0..1: the heart glows first. Spread lets the glow climb from there to the tips of the petals.
float FlowerGlow(float part, float4 baked, float spread)
{
    if (part < 1.5) return 0.0;
    return part > 2.5 ? lerp(0.45, 1.0, baked.g) : saturate(spread * 2.0 - baked.g);
}

// How the current moves a plant under water: slow waves that run down it from side to side, as weed trails in a stream.
// Weight and phase are baked as for wind. Returns metres to add to the world position.
float3 WaterSway(float3 positionOS, float weight, float phase, float hash, float time, float2 downstream, float strength)
{
    float own = hash * 6.2831 + phase * 1.5;
    float run = positionOS.x * 2.6 + positionOS.y * 1.8;
    float side = sin(time * 1.3 - run + own) * 0.7 + sin(time * 0.55 - run * 0.6 + own * 1.7) * 0.5;
    float along = 0.35 + 0.3 * sin(time * 0.8 - run * 0.5 + own);
    float2 push = (float2(-downstream.y, downstream.x) * side * 0.55 + downstream * along) * (strength * weight);
    return float3(push.x, side * strength * weight * 0.12, push.y);
}

// A slow breath, at another moment for each patch.
float FlowerPulse(float hash, float time)
{
    return 0.85 + 0.15 * sin(time * 0.9 + hash * 6.2831);
}

#endif
