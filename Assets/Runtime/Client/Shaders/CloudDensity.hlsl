#ifndef NINTH_AGE_CLOUD_DENSITY_INCLUDED
#define NINTH_AGE_CLOUD_DENSITY_INCLUDED

float CloudDensityBase(float3 p, float baseY, float thickness,
                       float scale, float2 windOffset, float3 stepWS,
                       out float vertical)
{
    vertical = 0.0;
    float h = (p.y-baseY)/thickness;
    float coverage = saturate(_CloudCoverage);
    if (h <= 0.0 || h >= 1.0 || coverage <= 0.0)
        return 0.0;

    float type = saturate(_CloudType);
    float baseSoftness = lerp(0.06,0.14,type);
    float topSoftness = lerp(0.40,0.20,type);
    float topWidth = clamp(topSoftness*lerp(1.5,0.5,type),0.02,0.85);
    vertical = smoothstep(0.0,baseSoftness,h) *
        (1.0-smoothstep(1.0-topWidth,1.0,h));
    if (vertical <= 0.0)
        return 0.0;

    float verticalScale = clamp(scale*lerp(0.35,0.15,type),25.0,2000.0);
    float3 q = float3((p.x-windOffset.x)/scale,
                      (p.y-baseY)/verticalScale,
                      (p.z-windOffset.y)/scale)*0.25;
    float3 dq = float3(stepWS.x/scale,stepWS.y/verticalScale,
                       stepWS.z/scale)*0.25;
    float lod = clamp(log2(max(length(dq)*128.0,1.0)),0.0,7.0);
    float4 packed = SAMPLE_TEXTURE3D_LOD(_CloudBaseNoise,
        sampler_CloudBaseNoise,q,lod);
    float cells = dot(packed.gba,float3(0.625,0.25,0.125));
    float billow = lerp(0.85,0.35,type)*lerp(1.0,0.35,type);
    // Signed cellular modulation avoids raising all densities towards one.
    float hybrid = saturate(packed.r+(cells-0.5)*0.65*billow);
    // Expand the fairly narrow gradient-noise distribution around its midpoint.
    float field = saturate((hybrid-0.5)*2.0+0.5);
    float heightPenalty = lerp(0.90,0.30,type) *
        lerp(1.0,0.25,type) * (1.0-coverage) *
        0.35*smoothstep(0.30,1.0,h);
    float threshold = saturate(1.0-coverage+heightPenalty);
    float width = max(min(clamp(_CloudDensityTransitionWidth,0.02,0.3),
                          1.0-threshold),1e-4);
    float shape = saturate((field-threshold)/width);
    return shape*shape*(3.0-2.0*shape);
}

float CloudDensity(float3 p, float baseY, float thickness,
                   float scale, float2 windOffset, float3 stepWS)
{
    float vertical;
    float shape = CloudDensityBase(p,baseY,thickness,scale,windOffset,
                                   stepWS,vertical);
    if (shape <= 0.0 || vertical <= 0.0)
        return 0.0;

    float detailScale = clamp(0.08*scale,10.0,2000.0);
    float stepLength = length(stepWS);
    float type = saturate(_CloudType);
    float detailWeight = lerp(0.45,0.15,type)*lerp(1.0,0.4,type);
    float3 resolved = 1.0-smoothstep(
        detailScale*float3(0.5,0.25,0.125),
        detailScale*float3(1.0,0.5,0.25),stepLength);
    float3 weights = float3(0.625,0.25,0.125)*resolved;
    if (detailWeight <= 0.0 || stepLength >= detailScale || shape >= 1.0)
        return shape*vertical;

    float3 q = float3(p.x-windOffset.x,p.y-baseY,p.z-windOffset.y)/
        (4.0*detailScale);
    float lod = clamp(log2(max(stepLength*32.0/(4.0*detailScale),1.0)),
                      0.0,5.0);
    float3 packed = SAMPLE_TEXTURE3D_LOD(_CloudDetailNoise,
        sampler_CloudDetailNoise,q,lod).rgb;
    float erosion = detailWeight*dot(packed,weights);
    shape = saturate((shape-erosion)/max(1.0-erosion,1e-4));
    return shape*vertical;
}

#endif
