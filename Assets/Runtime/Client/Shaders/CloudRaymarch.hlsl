#ifndef NINTH_AGE_CLOUD_RAYMARCH_INCLUDED
#define NINTH_AGE_CLOUD_RAYMARCH_INCLUDED

struct CloudResult
{
    float4 color;
    float meanDistance;
};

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
    float thickness = clamp(_CloudThickness,1.0,2000.0);
    float scale = clamp(_CloudScale,100.0,10000.0);
    float baseY = _CloudBaseAltitude;
    float enterT,exitT;
    float extinction = lerp(0.003,0.020,saturate(_CloudWaterContent));
    if (_CloudCoverage <= 0.0 ||
        !CloudInterval(origin,ray,baseY,baseY+thickness,limit,enterT,exitT))
        return result;
    Light sun = GetMainLight();
    bool publishedSun = _NinthAgeCloudSunLight.w >= 0.5;
    float3 sunDirection = publishedSun ?
        _NinthAgeCloudSunDirection.xyz : sun.direction;
    float3 sunlight = max(publishedSun ?
        _NinthAgeCloudSunLight.rgb : sun.color,0.0);
    float windAngle = radians(clamp(_CloudWindDirection,0.0,360.0));
    float2 windDirection = float2(cos(windAngle),sin(windAngle));
    float2 windOffset = windDirection *
        (traceTime*clamp(_CloudWindSpeed,0.0,50.0));
    int sampleBudget = 16 * (int)floor(
        clamp(_CloudPrimarySamples,16.0,64.0)/16.0+0.5);
    float verticalScale = clamp(scale*lerp(0.35,0.15,saturate(_CloudType)),25.0,2000.0);
    float horizontalRate = length(ray.xz)/max(0.04*scale,5.0);
    float verticalRate = abs(ray.y)/max(0.125*verticalScale,5.0);
    float desired = (exitT-enterT)*max(horizontalRate,verticalRate);
    int primarySamples = (int)clamp(ceil(desired),8.0,(float)sampleBudget);
    float dt = (exitT-enterT)/(float)primarySamples;
    float3 stepWS = ray*dt;
    // Interleaved gradient noise with an optional frame offset.
    float jitter = frac(52.9829189*frac(dot(floor(pixel),
        float2(0.06711056,0.00583715))));
    jitter = clamp(frac(jitter+jitterOffset),0.001,0.999);
    float T = 1.0;
    float3 L = 0.0;
    float weightedDistance = 0.0;
    float maxDistance = clamp(_CloudMaxDistance,100.0,40000.0);
    float mu = clamp(dot(ray,sunDirection),-1.0,1.0);
    float phase = CloudDualPhase(mu);
    float multipleStrength = saturate(_CloudMultipleScattering);
    bool hasSunlight = any(sunlight > 0.0);
    bool atmosphereAvailable = _NinthAgeCloudSkyLight.w >= 0.5;
    float3 skyAmbient = max(_NinthAgeCloudSkyLight.rgb,0.0);
    float3 horizonAmbient = max(_NinthAgeCloudHorizonLight.rgb,0.0);
    float3 groundAmbient = max(_NinthAgeCloudGroundLight.rgb,0.0);
    [loop] for (int i=0;i<primarySamples;++i)
    {
        float t = enterT+(i+jitter)*dt;
        float3 p = origin+ray*t;
        float localDensity = CloudDensity(p,baseY,thickness,scale,windOffset,stepWS);
        float density = localDensity;
        if (density <= 0.0)
            continue;
        float h = saturate((p.y-baseY)/thickness);
        float tau = 0.0;
        if (hasSunlight)
            tau = CloudLightOpticalDepth(p,sunDirection,baseY,thickness,
                                        scale,windOffset,extinction);
        float directTransmittance = exp(-tau);
        float multipleFill = 0.0;
        if (multipleStrength > 0.0 && hasSunlight)
        {
            float diffuse = atmosphereAvailable ?
                CloudDiffuseTransmission(tau) : exp(-0.25*tau);
            multipleFill = multipleStrength*max(0.0,diffuse-directTransmittance);
        }
        float3 ambientColor = float3(0.76,0.84,1.0);
        if (atmosphereAvailable)
            ambientColor = CloudDiffuseAmbient(h,localDensity,thickness,
                scale,extinction,skyAmbient,horizonAmbient,groundAmbient);
        float3 source = saturate(_CloudAmbient)*ambientColor
            + sunlight*(phase*directTransmittance+multipleFill);
        float a = 1.0-exp(-extinction*density*dt);
        float contribution = T*a;
        L += contribution*source;
        weightedDistance += contribution*t;
        T *= 1.0-a;
        if (T < 0.01) break;
    }
    float opacity = 1.0-T;
    if (opacity <= 1e-5)
        return result;
    float meanDistance = weightedDistance/opacity;
    float f = saturate(meanDistance/maxDistance);
    float entryFraction = saturate(enterT/maxDistance);
    // In-scattered atmosphere reduces distant cloud contrast. The background
    // is already drawn; fade premultiplied RGB and alpha together toward it.
    float visibility = (1.0-smoothstep(0.40,0.95,f)) *
        (1.0-smoothstep(0.80,1.0,entryFraction));
    result.color = float4(L,opacity)*visibility;
    result.meanDistance = result.color.a > 1e-5 ? meanDistance : 0.0;
    return result;
}

#endif
