#ifndef NINTH_AGE_CLOUD_RAYMARCH_INCLUDED
#define NINTH_AGE_CLOUD_RAYMARCH_INCLUDED

struct CloudResult
{
    float4 color;
    float meanDistance;
    uint layerMask;
};

CloudResult TraceCloudDeck(float3 origin,float3 ray,float a,float b,int samples,
    float jitter,float time,CloudLayer layers[3],uint slot,float3 sunDirection,
    float3 sunlight,float phase,float3 skyAmbient,float3 horizonAmbient,
    float3 groundAmbient,bool atmosphereAvailable)
{
    CloudResult result = (CloudResult)0;
    CloudLayer l = layers[slot];
    float dt = (b-a)/(float)samples;
    float3 stepWS = ray*dt;
    float2 windOffset = CloudWindOffset(l,time);
    float T = 1.0;
    float3 L = 0.0;
    float weightedDistance = 0.0;
    float sunScattering = max(_CloudMultipleScattering,0.0);
    float ambientScattering = max(_CloudAmbient,0.0);
    bool hasSunlight = any(sunlight > 0.0);
    // Light reaching the deck from the open sky above it and from the ground below it.
    float3 skyLight = float3(0.76,0.84,1.0);
    float3 groundLight = 0.3*float3(0.76,0.84,1.0);
    if (atmosphereAvailable)
    {
        skyLight = 0.75*skyAmbient+0.25*horizonAmbient;
        groundLight = groundAmbient;
    }
    float tauUp = 0.0;
    float tauDown = 0.0;
    int columnAge = 2;
    [loop] for (int i=0;i<samples;++i)
    {
        float t = a+(i+jitter)*dt;
        float3 p = origin+ray*t;
        float density = CloudDensity(p,l,windOffset,stepWS);
        if (density <= 0.0)
            continue;
        float h = saturate((p.y-l.baseY)/l.thickness);
        // The columns above and below change slowly along the view ray:
        // measure them on the first cloudy sample and then on every second one.
        if (columnAge >= 2)
        {
            tauUp = CloudColumnOpticalDepth(p,l,windOffset,true,3);
            tauDown = CloudColumnOpticalDepth(p,l,windOffset,false,2);
            columnAge = 0;
        }
        ++columnAge;
        float tau = 0.0;
        if (hasSunlight)
            tau = CloudLightOpticalDepth(p,sunDirection,l,windOffset);
        float msSun;
        float msSky;
        float msGround;
        CloudMultipleScattering(tau,tauUp,tauDown,sunDirection.y,h,
            msSun,msSky,msGround);
        float3 source = ambientScattering*(msSky*skyLight+msGround*groundLight);
        if (hasSunlight)
        {
            float externalT = CloudOtherDeckTransmission(p,sunDirection,layers,slot,time);
            source += sunlight*externalT*(phase*exp(-tau)+sunScattering*msSun);
        }
        float alpha = 1.0-exp(-l.extinction*density*dt);
        float contribution = T*alpha;
        L += contribution*source;
        weightedDistance += contribution*t;
        T *= 1.0-alpha;
        // Treat the deck as solid once it lets through less than 1%: stopping early otherwise leaked that 1% of the
        // sky behind it, and the sun's disk is bright enough to show through as a dot.
        if (T < 0.01)
        {
            T = 0.0;
            break;
        }
    }
    float opacity = 1.0-T;
    if (opacity <= 1e-5)
        return result;
    float meanDistance = weightedDistance/opacity;
    float maxDistance = clamp(_CloudMaxDistance,100.0,40000.0);
    float f = saturate(meanDistance/maxDistance);
    float entryFraction = saturate(a/maxDistance);
    // Fade premultiplied radiance and opacity together at the trace boundary.
    float visibility = (1.0-smoothstep(0.40,0.95,f)) *
        (1.0-smoothstep(0.80,1.0,entryFraction));
    result.color = float4(L,opacity)*visibility;
    result.meanDistance = result.color.a > 1e-5 ? meanDistance : 0.0;
    result.layerMask = result.color.a > 1e-5 ? (1u<<slot) : 0u;
    return result;
}

int CloudViewSamples(CloudLayer l,float3 origin,float3 ray,float limit,
    int budget,out float enterT,out float exitT)
{
    enterT = 0.0;
    exitT = 0.0;
    if (l.coverage <= 0.0 ||
        !CloudInterval(origin,ray,l.baseY,l.baseY+l.thickness,limit,enterT,exitT))
        return 0;
    float horizontalRate = length(ray.xz)/max(0.04*l.scale,5.0);
    float verticalRate = abs(ray.y)/max(0.125*CloudVerticalScale(l),5.0);
    return (int)clamp(ceil((exitT-enterT)*max(horizontalRate,verticalRate)),
        8.0,(float)budget);
}

CloudResult TraceCloud(float2 uv, float2 pixel, float raw, float traceTime, float jitterOffset)
{
    CloudResult result = (CloudResult)0;
    float3 origin = GetCameraPositionWS();
    // NDC mid-depth establishes the perspective ray, including over sky.
    float3 mid = ComputeWorldSpacePosition(uv, 0.5, UNITY_MATRIX_I_VP);
    float3 ray = normalize(mid-origin);
    float limit = clamp(_CloudMaxDistance,100.0,40000.0);
    #if UNITY_REVERSED_Z
        bool sky = raw <= 1e-6;
        float ndcDepth = raw;
    #else
        bool sky = raw >= 1.0-1e-6;
        float ndcDepth = lerp(UNITY_NEAR_CLIP_VALUE,1.0,raw);
    #endif
    if (!sky)
    {
        float3 hit = ComputeWorldSpacePosition(uv,ndcDepth,UNITY_MATRIX_I_VP);
        limit = min(limit,max(0.0,dot(hit-origin,ray)));
    }
    CloudLayer layers[3];
    LoadCloudLayers(layers);
    float3 enterT = 0.0;
    float3 exitT = 0.0;
    int sampleBudget = 16 * (int)floor(
        clamp(_CloudPrimarySamples,16.0,64.0)/16.0+0.5);
    int3 desired;
    desired.x = CloudViewSamples(layers[0],origin,ray,limit,sampleBudget,enterT.x,exitT.x);
    desired.y = CloudViewSamples(layers[1],origin,ray,limit,sampleBudget,enterT.y,exitT.y);
    desired.z = CloudViewSamples(layers[2],origin,ray,limit,sampleBudget,enterT.z,exitT.z);
    int hitCount = (desired.x > 0 ? 1 : 0) + (desired.y > 0 ? 1 : 0) +
        (desired.z > 0 ? 1 : 0);
    if (hitCount == 0) return result;
    int3 counts = AllocateCloudSamples(desired,sampleBudget,4);
    Light sun = GetMainLight();
    bool publishedSun = _NinthAgeCloudSunLight.w >= 0.5;
    float3 sunDirection = publishedSun ?
        _NinthAgeCloudSunDirection.xyz : sun.direction;
    float3 sunlight = max(publishedSun ?
        _NinthAgeCloudSunLight.rgb : sun.color,0.0);
    float jitter = frac(52.9829189*frac(dot(floor(pixel),
        float2(0.06711056,0.00583715))));
    if (hitCount > 1) jitterOffset = 0.0;
    jitter = clamp(frac(jitter+jitterOffset),0.001,0.999);
    float phase = CloudDualPhase(clamp(dot(ray,sunDirection),-1.0,1.0));
    bool atmosphereAvailable = _NinthAgeCloudSkyLight.w >= 0.5;
    float3 skyAmbient = max(_NinthAgeCloudSkyLight.rgb,0.0);
    float3 horizonAmbient = max(_NinthAgeCloudHorizonLight.rgb,0.0);
    float3 groundAmbient = max(_NinthAgeCloudGroundLight.rgb,0.0);
    if (hitCount == 1)
    {
        int slot = counts.x > 0 ? 0 : counts.y > 0 ? 1 : 2;
        return TraceCloudDeck(origin,ray,enterT[slot],exitT[slot],counts[slot],
            jitter,traceTime,layers,(uint)slot,sunDirection,sunlight,phase,
            skyAmbient,horizonAmbient,groundAmbient,atmosphereAvailable);
    }
    float T = 1.0;
    float3 L = 0.0;
    float moment = 0.0;
    uint mask = 0u;
    [loop] for (int i=0;i<3;++i)
    {
        int slot = ray.y>=0.0 ? i : 2-i;
        if (counts[slot]<=0) continue;
        CloudResult r = TraceCloudDeck(origin,ray,enterT[slot],exitT[slot],
            counts[slot],jitter,traceTime,layers,(uint)slot,
            sunDirection,sunlight,phase,skyAmbient,horizonAmbient,groundAmbient,
            atmosphereAvailable);
        if (r.color.a<=1e-5) continue;
        float contribution = T*r.color.a;
        L += T*r.color.rgb;
        moment += contribution*r.meanDistance;
        T *= 1.0-r.color.a;
        mask |= r.layerMask;
        if (T<0.01) break;
    }
    float opacity = 1.0-T;
    if (opacity<=1e-5) return result;
    result.color = float4(L,opacity);
    result.meanDistance = moment/opacity;
    result.layerMask = mask;
    return result;
}

#endif
