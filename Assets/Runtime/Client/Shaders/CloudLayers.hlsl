#ifndef NINTH_AGE_CLOUD_LAYERS_INCLUDED
#define NINTH_AGE_CLOUD_LAYERS_INCLUDED

struct CloudLayer
{
    float baseY, thickness, scale, type, coverage, extinction;
    float2 windDirection;
    float windSpeed;
    uint slot;
};

CloudLayer MakeCloudLayer(float4 g,float4 w,uint slot,
    inout float top,inout bool anyLayer)
{
    CloudLayer l = (CloudLayer)0;
    l.slot = slot;
    if (!all(isfinite(g)) || !all(isfinite(w)) ||
        w.x <= 0.0 || (anyLayer && g.x < top))
        return l;
    l.baseY = g.x;
    l.thickness = clamp(g.y,1.0,8000.0);
    l.scale = clamp(g.z,100.0,10000.0);
    l.type = saturate(g.w);
    l.coverage = saturate(w.x);
    l.extinction = lerp(0.003,0.020,saturate(w.y))*(slot==2u ? 0.15 : 1.0);
    float angle = radians(clamp(w.z,0.0,360.0));
    l.windDirection = float2(cos(angle),sin(angle));
    l.windSpeed = clamp(w.w,0.0,50.0);
    top = l.baseY+l.thickness;
    anyLayer = true;
    return l;
}

void LoadCloudLayers(out CloudLayer layers[3])
{
    float top = 0.0;
    bool anyLayer = false;
    layers[0] = MakeCloudLayer(
        float4(_CloudBaseAltitude,_CloudThickness,_CloudScale,_CloudType),
        float4(_CloudCoverage,_CloudWaterContent,_CloudWindDirection,_CloudWindSpeed),
        0u,top,anyLayer);
    layers[1] = MakeCloudLayer(_CloudMiddleGeometry,_CloudMiddleWeather,1u,top,anyLayer);
    layers[2] = MakeCloudLayer(_CloudHighGeometry,_CloudHighWeather,2u,top,anyLayer);
}

float2 CloudWindOffset(CloudLayer l,float time)
{
    // Weather changes a deck's wind while it blows, so it keeps the distance the deck has drifted
    // (xy at time z) and the deck goes on from there; time x speed alone would make it jump.
    float4 drift = l.slot==0u ? _NACloudWind0 : l.slot==1u ? _NACloudWind1 : _NACloudWind2;
    if (drift.w >= 0.5)
        return drift.xy+l.windDirection*((time-drift.z)*l.windSpeed);
    return l.windDirection*(time*l.windSpeed);
}

float CloudVerticalScale(CloudLayer l)
{
    return clamp(0.5*l.scale,25.0,4000.0);
}

float3 CloudNoiseDelta(float3 p,CloudLayer l)
{
    if (l.slot != 2u) return p;
    float2 along = l.windDirection;
    float2 across = float2(-along.y,along.x);
    return float3(dot(p.xz,along)*0.25,p.y,dot(p.xz,across));
}

float3 CloudNoiseSeed(uint slot)
{
    return slot==0u ? float3(0,0,0) :
        slot==1u ? float3(0.37,0.19,0.73) : float3(0.71,0.53,0.29);
}

int3 AllocateCloudSamples(int3 desired,int budget,int minimum)
{
    int total = desired.x+desired.y+desired.z;
    if (total <= budget) return desired;
    int3 result = min(desired,minimum);
    int remain = budget-result.x-result.y-result.z;
    int3 extra = desired-result;
    int sum = extra.x+extra.y+extra.z;
    if (remain <= 0 || sum <= 0) return result;
    result += (extra*remain)/sum;
    int left = budget-result.x-result.y-result.z;
    if (left>0 && result.x<desired.x) { ++result.x; --left; }
    if (left>0 && result.y<desired.y) { ++result.y; --left; }
    if (left>0 && result.z<desired.z) { ++result.z; --left; }
    return result;
}

bool CloudInterval(float3 origin, float3 direction, float baseY, float topY,
                   float limit, out float enterT, out float exitT)
{
    enterT = 0.0;
    exitT = limit;
    if (abs(direction.y) < 1e-5)
        return limit > 0.0 && origin.y > baseY && origin.y < topY;
    float a = (baseY-origin.y)/direction.y;
    float b = (topY-origin.y)/direction.y;
    enterT = max(0.0,min(a,b));
    exitT = min(limit,max(a,b));
    return exitT > enterT;
}

#endif
