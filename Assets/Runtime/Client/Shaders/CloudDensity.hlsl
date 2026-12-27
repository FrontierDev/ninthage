#ifndef NINTH_AGE_CLOUD_DENSITY_INCLUDED
#define NINTH_AGE_CLOUD_DENSITY_INCLUDED

// Height profile of each cloud kind, as (rise starts, rise ends, fall starts, fall ends)
// in deck height 0..1. Index 0 is stratus and 3 is towering cumulus (cumulonimbus).
static const float4 CLOUD_PROFILES[4] =
{
    float4(0.00,0.06,0.10,0.16),
    float4(0.00,0.12,0.35,0.50),
    float4(0.00,0.07,0.55,0.85),
    float4(0.00,0.05,0.80,1.00)
};

// Coverage and cloud kind at this point of the deck, from one very low frequency tap of the
// base noise that drifts with the deck's wind. towering is 0 for stratus and 1 for cumulonimbus.
void CloudWeather(float3 p, CloudLayer l, float2 windOffset,
    out float coverage, out float towering)
{
    float scale = clamp(_CloudWeatherScale,2000.0,100000.0);
    float3 q = float3((p.x-windOffset.x)/scale,0.37,(p.z-windOffset.y)/scale) +
        CloudNoiseSeed(l.slot);
    // A coarse mip: the pattern is kilometres wide, and the tap stays cheap in the sun march.
    float4 w = SAMPLE_TEXTURE3D_LOD(_CloudBaseNoise,sampler_CloudBaseNoise,q,2.0);
    float coverageVariation = saturate(_CloudCoverageVariation);
    float typeVariation = saturate(_CloudTypeVariation);
    coverage = saturate(l.coverage+(w.g-0.5)*2.0*coverageVariation+
        (w.r-0.5)*coverageVariation);
    towering = saturate((1.0-l.type)+(w.b-0.5)*2.0*typeVariation);
}

float CloudHeightProfile(float h, float towering)
{
    float x = towering*3.0;
    int i = min((int)x,2);
    float4 profile = lerp(CLOUD_PROFILES[i],CLOUD_PROFILES[i+1],x-(float)i);
    return smoothstep(profile.x,profile.y+1e-4,h) *
        (1.0-smoothstep(profile.z,profile.w+1e-4,h));
}

float CloudDensityBase(float3 p, CloudLayer l, float2 windOffset, float3 stepWS,
                       out float vertical)
{
    vertical = 0.0;
    float h = (p.y-l.baseY)/l.thickness;
    if (h <= 0.0 || h >= 1.0 || l.coverage <= 0.0)
        return 0.0;
    vertical = 1.0;

    float coverage;
    float towering;
    CloudWeather(p,l,windOffset,coverage,towering);
    float profile = CloudHeightProfile(h,towering);
    if (profile <= 0.0 || coverage <= 0.0)
        return 0.0;

    float3 local = CloudNoiseDelta(float3(p.x-windOffset.x,
        p.y-l.baseY,p.z-windOffset.y),l);
    float3 denom = float3(l.scale,CloudVerticalScale(l),l.scale);
    float3 q = local/denom*0.25+CloudNoiseSeed(l.slot);
    float3 dq = CloudNoiseDelta(stepWS,l)/denom*0.25;
    float lod = clamp(log2(max(length(dq)*128.0,1.0)),0.0,7.0);
    float4 packed = SAMPLE_TEXTURE3D_LOD(_CloudBaseNoise,
        sampler_CloudBaseNoise,q,lod);
    // Gradient noise carved by the cellular octaves (remap of R from -(1-cells) to 1).
    float cells = dot(packed.gba,float3(0.625,0.25,0.125));
    float base = saturate((packed.r+1.0-cells)/(2.0-cells));
    base *= profile;
    // Towering cells spread out into an anvil near the top of the deck.
    float anvil = smoothstep(0.75,1.0,towering)*smoothstep(0.65,0.85,h);
    float c = saturate(coverage*(1.0+0.6*anvil));
    return saturate((base-(1.0-c))/max(c,1e-4))*c;
}

float CloudDensity(float3 p, CloudLayer l, float2 windOffset, float3 stepWS)
{
    float vertical;
    float base = CloudDensityBase(p,l,windOffset,stepWS,vertical);
    if (base <= 0.0)
        return 0.0;

    float detailScale = clamp(0.36*l.scale,10.0,4000.0);
    float stepLength = length(CloudNoiseDelta(stepWS,l));
    if (stepLength >= detailScale)
        return base;

    float h = saturate((p.y-l.baseY)/l.thickness);
    float3 local = CloudNoiseDelta(float3(p.x-windOffset.x,
        p.y-l.baseY,p.z-windOffset.y),l);
    float3 q = local/(4.0*detailScale)+CloudNoiseSeed(l.slot);
    float lod = clamp(log2(max(stepLength*32.0/(4.0*detailScale),1.0)),
                      0.0,5.0);
    // Swirl the detail coordinates, most at the cloud base, for torn edges.
    float3 swirl = SAMPLE_TEXTURE3D_LOD(_CloudDetailNoise,
        sampler_CloudDetailNoise,q*0.25,lod).rgb-0.5;
    q += swirl*(1.0-h)*0.2;
    float3 packed = SAMPLE_TEXTURE3D_LOD(_CloudDetailNoise,
        sampler_CloudDetailNoise,q,lod).rgb;
    float detail = dot(packed,float3(0.625,0.25,0.125));
    // Billowy at the base, wispy towards the top.
    float erosion = 0.22*lerp(detail,1.0-detail,smoothstep(0.3,0.9,h));
    // Fade the erosion out where the step is too long to resolve it.
    erosion *= 1.0-smoothstep(0.5*detailScale,detailScale,stepLength);
    return saturate((base-erosion)/max(1.0-erosion,1e-4));
}

#endif
