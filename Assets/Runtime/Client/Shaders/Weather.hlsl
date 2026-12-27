#ifndef NINTH_AGE_WEATHER_INCLUDED
#define NINTH_AGE_WEATHER_INCLUDED

// The global values the weather driver (WeatherDriver.cs) sets every frame. Until it runs they are all zero, and
// NAWeatherActive() is false, so every shader looks as it did before weather existed.

// Wind for grass, trees and water: x strength 0..1 (gusts included), y 1 once weather sets it,
// zw unit direction the wind blows towards (sin, cos of the compass angle: 0 = +Z, 90 = +X).
float4 _NAWind;
// x fog extinction at the fog base (per metre), y fog scale height (m), z fog base (world height, m), w 1 while weather drives.
float4 _NAWeatherFog;
// rgb light the fog scatters from the sky and clouds (radiance), w scale for the clear-air aerial perspective light.
float4 _NAWeatherFogLight;
// rgb sunlight that reaches the fog, after the clouds; w unused.
float4 _NAWeatherSunLight;
// xyz unit vector towards the sun; w unused.
float4 _NAWeatherSunDirection;
// x sky brightness scale, y how far the sky is greyed (0 none, 1 grey); zw unused.
float4 _NAWeatherSky;
// rgb lightning light at the strike (radiance), w radius it reaches through the cloud (m).
float4 _NAWeatherFlash;
// xyz where the lightning is (world, m); w unused.
float4 _NAWeatherFlashPosition;
// Each cloud deck's wind offset: xy offset (m) at time z (seconds, Time.time), w 1 once weather sets it.
float4 _NACloudWind0;
float4 _NACloudWind1;
float4 _NACloudWind2;

bool NAWeatherActive()
{
    return _NAWeatherFog.w >= 0.5;
}

// The weather's wind replaces a material's own angle and strength once weather is running.
void NAWeatherWind(inout float2 towards, inout float strength)
{
    if (_NAWind.y < 0.5)
        return;
    towards = _NAWind.zw;
    strength = _NAWind.x;
}

float NAWeatherPhase(float mu, float g)
{
    float denominator = max(1.0 + g * g - 2.0 * g * mu, 1e-3);
    return 0.0795774715 * (1.0 - g * g) / (denominator * sqrt(denominator));
}

// The light one metre of fog sends towards the eye along a view direction, per unit of opacity.
float3 NAWeatherFogRadiance(float3 view)
{
    float mu = dot(view, _NAWeatherSunDirection.xyz);
    // Fog droplets scatter strongly forwards: a bright glow round the sun, a faint one away from it.
    float sun = 4.0 * PI * (0.7 * NAWeatherPhase(mu, 0.75) + 0.3 * NAWeatherPhase(mu, 0.0)) * 0.25;
    return max(_NAWeatherFogLight.rgb, 0.0) + max(_NAWeatherSunLight.rgb, 0.0) * sun;
}

float NAWeatherExponentialMean(float x)
{
    if (x < 0.001)
        return 1.0 - 0.5 * x + x * x / 6.0;
    return (1.0 - exp(-x)) / x;
}

// The fog's optical depth between two points. Its density falls off exponentially above the fog base
// and stays at its base value below it.
float NAWeatherFogDepth(float3 origin, float3 target)
{
    float scaleHeight = max(_NAWeatherFog.y, 1.0);
    float distanceWS = length(target - origin);
    float lo = min(origin.y, target.y) - _NAWeatherFog.z;
    float hi = max(origin.y, target.y) - _NAWeatherFog.z;
    float column;
    if (hi <= 0.0)
        column = distanceWS;
    else if (lo >= 0.0)
        column = distanceWS * exp(-lo / scaleHeight) * NAWeatherExponentialMean((hi - lo) / scaleHeight);
    else
        column = distanceWS * (-lo + hi * NAWeatherExponentialMean(hi / scaleHeight)) / (hi - lo);
    return min(30.0, max(_NAWeatherFog.x, 0.0) * column);
}

// The fog's optical depth from a point out to the sky along a direction.
float NAWeatherFogSkyDepth(float3 origin, float3 direction)
{
    float scaleHeight = max(_NAWeatherFog.y, 1.0);
    float h = origin.y - _NAWeatherFog.z;
    float up = max(direction.y, 0.015);
    float column = h >= 0.0 ? scaleHeight * exp(-h / scaleHeight) : scaleHeight - h;
    return min(30.0, max(_NAWeatherFog.x, 0.0) * column / up);
}

// Weather's look on the sky: dimmed and greyed under cloud, hidden by fog, lit by lightning.
float3 NAWeatherSky(float3 radiance, float3 direction, float3 cameraWS)
{
    if (!NAWeatherActive())
        return radiance;
    float luminance = dot(radiance, float3(0.2126, 0.7152, 0.0722));
    radiance = lerp(radiance, luminance.xxx, saturate(_NAWeatherSky.y)) * max(_NAWeatherSky.x, 0.0);
    float3 toFlash = _NAWeatherFlashPosition.xyz - cameraWS;
    float flashCos = dot(direction, toFlash * rsqrt(max(dot(toFlash, toFlash), 1.0)));
    radiance += _NAWeatherFlash.rgb * (0.02 + 0.1 * pow(saturate(0.5 + 0.5 * flashCos), 6.0));
    float transmittance = exp(-NAWeatherFogSkyDepth(cameraWS, direction));
    return radiance * transmittance + NAWeatherFogRadiance(direction) * (1.0 - transmittance);
}

// Lightning light that a cloud sends back from a point inside it.
float3 NAWeatherFlashGlow(float3 positionWS)
{
    float radius = max(_NAWeatherFlash.w, 1.0);
    float3 delta = positionWS - _NAWeatherFlashPosition.xyz;
    return _NAWeatherFlash.rgb * exp(-dot(delta, delta) / (radius * radius));
}

#endif
