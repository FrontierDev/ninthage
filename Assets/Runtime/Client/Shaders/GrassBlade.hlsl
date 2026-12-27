#ifndef NINTH_AGE_GRASS_BLADE_INCLUDED
#define NINTH_AGE_GRASS_BLADE_INCLUDED

// One blade, written by GrassGeneration.compute and drawn by Grass.shader. Two 16-bit floats share each uint.
struct GrassBlade
{
    float4 rootHeight; // terrain-local xyz, blade height
    uint widthTint;    // full base width in metres; colour of its tuft, 0..1
    uint right;        // unit XZ direction the blade's width lies along
    uint bend;         // XZ direction the blade bends towards, times the angle at its tip in radians
    uint groundGust;   // X and Z of the ground normal, the gust passing over it, 0..1, and where its land lies, as 10, 10, 7 and 5 bits
};

uint GrassPack(float2 v)
{
    return f32tof16(v.x) | (f32tof16(v.y) << 16);
}

float2 GrassUnpack(uint v)
{
    return float2(f16tof32(v & 0xFFFFu), f16tof32(v >> 16));
}

// land: the XZ direction in which the land lies that a blade at a stream's edge belongs to, or 0 for a blade that stands on its own land.
uint GrassPackGround(float2 normalXZ, float gust, float2 land)
{
    uint3 q = (uint3)(saturate(float3(normalXZ * 0.5 + 0.5, gust)) * float3(1023.0, 1023.0, 127.0) + 0.5);
    uint towards = 0u;
    if (dot(land, land) > 1e-6)
        towards = 1u + (uint)(frac(atan2(land.y, land.x) / 6.2831853 + 1.0) * 31.0 + 0.5) % 31u;
    return q.x | (q.y << 10) | (q.z << 20) | (towards << 27);
}

float3 GrassUnpackGround(uint v)
{
    float3 q = float3(v & 1023u, (v >> 10) & 1023u, (v >> 20) & 127u) / float3(1023.0, 1023.0, 127.0);
    return float3(q.xy * 2.0 - 1.0, q.z);
}

float2 GrassUnpackLand(uint v)
{
    uint towards = v >> 27;
    float2 land;
    sincos((float(towards) - 1.0) * (6.2831853 / 31.0), land.y, land.x);
    return towards == 0u ? 0.0 : land;
}

#endif
