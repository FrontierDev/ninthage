#ifndef NINTH_AGE_CLOUD_DENSITY_INCLUDED
#define NINTH_AGE_CLOUD_DENSITY_INCLUDED

float CloudDensityBase(float3 p, float baseY, float thickness,
                       float scale, float windOffset, float3 stepWS,
                       out float vertical)
{
    vertical = 0.0;
    float h = (p.y-baseY)/thickness;
    float coverage = saturate(_CloudCoverage);
    if (h <= 0.0 || h >= 1.0 || coverage <= 0.0)
        return 0.0;

    float type = saturate(_CloudType);
    float baseSoftness = clamp(_CloudBaseSoftness,0.02,0.5);
    float topSoftness = clamp(_CloudTopSoftness,0.02,0.7);
    float topWidth = clamp(topSoftness*lerp(1.5,0.5,type),0.02,0.85);
    vertical = smoothstep(0.0,baseSoftness,h) *
        (1.0-smoothstep(1.0-topWidth,1.0,h));
    if (vertical <= 0.0)
        return 0.0;

    // Four low-frequency cells span one tile. Vertical coordinate is slab-relative.
    float3 q = float3((p.x-windOffset)/scale,h,p.z/scale)*0.25;
    float3 dq = float3(stepWS.x/scale,stepWS.y/thickness,stepWS.z/scale)*0.25;
    float lod = clamp(log2(max(length(dq)*128.0,1.0)),0.0,7.0);
    float4 packed = SAMPLE_TEXTURE3D_LOD(_CloudBaseNoise,
        sampler_CloudBaseNoise,q,lod);
    float cells = dot(packed.gba,float3(0.625,0.25,0.125));
    float billow = saturate(_CloudBillowingStrength)*lerp(1.0,0.35,type);
    float hybrid = lerp(packed.r,lerp(packed.r,1.0,cells),billow);
    float threshold = 1.0-coverage;
    float width = max(min(0.20,coverage),1e-4);
    float shape = saturate((hybrid-threshold)/width);
    return shape*shape*(3.0-2.0*shape);
}

float CloudDensity(float3 p, float baseY, float thickness,
                   float scale, float windOffset, float3 stepWS)
{
    float vertical;
    float shape = CloudDensityBase(p,baseY,thickness,scale,windOffset,
                                   stepWS,vertical);
    if (shape <= 0.0 || vertical <= 0.0)
        return 0.0;

    float detailScale = clamp(_CloudDetailScale,10.0,2000.0);
    float stepLength = length(stepWS);
    float detailWeight = saturate(_CloudErosionStrength) *
        lerp(1.0,0.4,saturate(_CloudType)) *
        (1.0-smoothstep(0.5*detailScale,detailScale,stepLength));
    // No erosion fetch for empty space, disabled/undersampled detail, or a full core.
    if (detailWeight <= 0.0 || shape >= 1.0)
        return shape*vertical;

    float3 q = float3(p.x-windOffset,p.y-baseY,p.z)/(4.0*detailScale);
    float lod = clamp(log2(max(stepLength*32.0/(4.0*detailScale),1.0)),
                      0.0,5.0);
    float3 packed = SAMPLE_TEXTURE3D_LOD(_CloudDetailNoise,
        sampler_CloudDetailNoise,q,lod).rgb;
    float erosion = detailWeight*dot(packed,float3(0.625,0.25,0.125));
    shape = saturate((shape-erosion)/max(1.0-erosion,1e-4));
    return shape*vertical;
}

#endif
