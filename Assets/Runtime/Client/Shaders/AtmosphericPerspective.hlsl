#ifndef NINTH_AGE_ATMOSPHERIC_PERSPECTIVE_INCLUDED
#define NINTH_AGE_ATMOSPHERIC_PERSPECTIVE_INCLUDED

#include "Atmosphere.hlsl"
#include "Weather.hlsl"

float4 _NinthAgeAtmosphericFog;
float4 _NinthAgeCloudSkyLight;
float4 _NinthAgeCloudHorizonLight;

bool NinthAgeAtmosphereOwned()
{
    return _NinthAgeAtmosphericFog.w >= 0.5;
}

float NinthAgeExponentialMean(float x)
{
    // x >= 0; avoid loss of precision on horizontal/short segments.
    if (x < 0.001)
        return 1.0 - 0.5*x + x*x/6.0;
    return (1.0-exp(-x))/x;
}

float NinthAgeAtmosphericColumn(float3 origin, float3 target, float scaleHeight)
{
    float distanceWS = length(target-origin);
    float lo = min(origin.y,target.y);
    float hi = max(origin.y,target.y);
    // Density is capped at its datum value below Y=0.
    if (hi <= 0.0)
        return distanceWS;
    if (lo >= 0.0)
        return distanceWS*exp(-lo/scaleHeight)*
            NinthAgeExponentialMean((hi-lo)/scaleHeight);

    // Split at datum; each segment's fraction equals its height fraction.
    float mean = (-lo+hi*NinthAgeExponentialMean(hi/scaleHeight))/(hi-lo);
    return distanceWS*mean;
}

void NinthAgeAtmosphericPerspective(float3 origin, float3 target,
    out float transmission, out float3 atmosphere)
{
    transmission = 1.0;
    atmosphere = 0.0;
    if (!NinthAgeAtmosphereOwned() || _NinthAgeAtmosphericFog.z < 0.5 ||
        _NinthAgeAtmosphericFog.x <= 0.0 || _NinthAgeCloudSkyLight.w < 0.5)
        return;
    float3 delta = target-origin;
    float distanceWS = length(delta);
    if (distanceWS <= 1e-5)
        return;
    // With the atmosphere tables ready, both callers pass the camera position as origin,
    // and the aerial perspective table is built from that camera.
    float3 inscatter;
    float tableTransmission;
    if (NAAerialPerspective(target,inscatter,tableTransmission))
    {
        transmission = tableTransmission;
    }
    else
    {
        float scaleHeight = clamp(_NinthAgeAtmosphericFog.y,100.0,8000.0);
        float column = NinthAgeAtmosphericColumn(origin,target,scaleHeight);
        float tau = min(20.0,max(0.0,_NinthAgeAtmosphericFog.x*column));
        transmission = exp(-tau);
        float up = saturate(delta.y/distanceWS);
        inscatter = lerp(max(_NinthAgeCloudHorizonLight.rgb,0.0),
            max(_NinthAgeCloudSkyLight.rgb,0.0),up)*(1.0-transmission);
    }
    if (NAWeatherActive())
    {
        // Under cloud the clear air is lit less. The weather's fog lies in front of it, nearer the ground.
        inscatter *= max(_NAWeatherFogLight.w,0.0);
        float fogTransmission = exp(-NAWeatherFogDepth(origin,target));
        inscatter = inscatter*fogTransmission+
            NAWeatherFogRadiance(delta/distanceWS)*(1.0-fogTransmission);
        transmission *= fogTransmission;
        // Distant rain shafts under the cloud, lit a little greyer than fog.
        float rainTransmission = exp(-NAWeatherRainShaftDepth(origin,target));
        inscatter = inscatter*rainTransmission+
            NAWeatherFogRadiance(delta/distanceWS)*(0.7*(1.0-rainTransmission));
        transmission *= rainTransmission;
    }
    float opacity = 1.0-transmission;
    atmosphere = opacity > 1e-4 ? inscatter/opacity : 0.0;
}

float3 NinthAgeFogOpaque(float3 radiance,float3 origin,float3 target)
{
    float transmission;
    float3 atmosphere;
    NinthAgeAtmosphericPerspective(origin,target,transmission,atmosphere);
    return radiance*transmission+atmosphere*(1.0-transmission);
}

#endif
