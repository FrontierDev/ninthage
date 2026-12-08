#ifndef NINTH_AGE_CLOUD_DENSITY_INCLUDED
#define NINTH_AGE_CLOUD_DENSITY_INCLUDED

float CloudHash(float3 p)
{
    p = frac(p * 0.1031);
    p += dot(p, p.yzx + 33.33);
    return frac((p.x + p.y) * p.z);
}

float CloudNoise(float3 p)
{
    float3 i = floor(p);
    float3 f = frac(p);
    f = f*f*(3.0 - 2.0*f);
    float n00 = lerp(CloudHash(i), CloudHash(i+float3(1,0,0)), f.x);
    float n10 = lerp(CloudHash(i+float3(0,1,0)), CloudHash(i+float3(1,1,0)), f.x);
    float n01 = lerp(CloudHash(i+float3(0,0,1)), CloudHash(i+float3(1,0,1)), f.x);
    float n11 = lerp(CloudHash(i+float3(0,1,1)), CloudHash(i+float3(1,1,1)), f.x);
    return lerp(lerp(n00,n10,f.y), lerp(n01,n11,f.y),f.z);
}

float CloudDensity(float3 p, float baseY, float thickness, float scale, float windOffset)
{
    float h = (p.y-baseY)/thickness;
    if (h <= 0.0 || h >= 1.0 || _CloudCoverage <= 0.0)
        return 0.0;
    float3 q = float3((p.x-windOffset)/scale, h*0.65, p.z/scale);
    float n = 0.57*CloudNoise(q)
            + 0.28*CloudNoise(q*2.03+float3(17,11,7))
            + 0.15*CloudNoise(q*4.07+float3(5,19,23));
    float threshold = 1.0-saturate(_CloudCoverage);
    float shape = smoothstep(threshold, threshold+0.20, n);
    float vertical = smoothstep(0.0,0.18,h) * (1.0-smoothstep(0.65,1.0,h));
    return shape*vertical;
}

#endif
