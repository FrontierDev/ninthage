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
// x rain 0..1, y how wet surfaces are 0..1, z lightning flash 0..1, w wind strength 0..1.
float4 _NAWeather;
// The low cloud deck for the sky light under and over it: x base (m), y top (m), z sky light scale below the deck and
// w above it, both against the light the scene ambient was set for (the camera's). Zero until weather sets it.
float4 _NAWeatherDeck;
// Distant rain falling from the cloud in shafts: x extinction per metre in a shaft, y the raining cloud's base (m),
// z shaft size (m), w 1 while it rains.
float4 _NAWeatherRainShafts;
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

float NAWeatherHash(float2 p)
{
    float3 q = frac(float3(p.xyx) * 0.1031);
    q += dot(q, q.yzx + 33.33);
    return frac((q.x + q.y) * q.z);
}

float NAWeatherValueNoise(float2 p)
{
    float2 i = floor(p);
    float2 f = frac(p);
    f = f * f * (3.0 - 2.0 * f);
    return lerp(lerp(NAWeatherHash(i), NAWeatherHash(i + float2(1.0, 0.0)), f.x),
                lerp(NAWeatherHash(i + float2(0.0, 1.0)), NAWeatherHash(i + float2(1.0, 1.0)), f.x), f.y);
}

// The optical depth of distant rain shafts between two points: rain falling in broken curtains below the raining cloud,
// drifting with the low deck. The nearest 150 m are left to the rain particles.
float NAWeatherRainShaftDepth(float3 origin, float3 target)
{
    if (_NAWeatherRainShafts.w < 0.5 || _NAWeatherRainShafts.x <= 0.0)
        return 0.0;
    float3 delta = target - origin;
    float distanceWS = length(delta);
    const float start = 150.0;
    float end = min(distanceWS, 9000.0);
    if (end <= start)
        return 0.0;
    float3 direction = delta / distanceWS;
    float stepLength = (end - start) / 8.0;
    float cell = max(_NAWeatherRainShafts.z, 100.0);
    float tau = 0.0;
    [unroll] for (int i = 0; i < 8; i++)
    {
        float3 p = origin + direction * (start + (i + 0.5) * stepLength);
        if (p.y > _NAWeatherRainShafts.y)
            continue;
        float2 q = (p.xz - _NACloudWind0.xy) / cell;
        float n = 0.65 * NAWeatherValueNoise(q) + 0.35 * NAWeatherValueNoise(q * 2.7 + 17.0);
        // Curtains thin out towards the cloud base as the rain falls from it.
        float underCloud = saturate((_NAWeatherRainShafts.y - p.y) / 150.0);
        tau += smoothstep(0.42, 0.72, n) * underCloud * stepLength;
    }
    return min(tau * _NAWeatherRainShafts.x, 20.0);
}

// Rain on a lit surface, just before lighting: returns its albedo (rgb) and smoothness (a) when wet. Rain darkens and
// glosses it, most on faces turned to the sky, and pools on flat, porous ground. porosity: 0 sealed .. 1 soil.
float4 NAWeatherWet(float3 positionWS, float3 normalWS, float porosity, float3 albedo, float smoothness)
{
    float wet = NAWeatherActive() ? saturate(_NAWeather.y) * lerp(0.55, 1.0, saturate(normalWS.y)) : 0.0;
    if (wet <= 0.001)
        return float4(albedo, smoothness);
    // Water fills the pores: porous surfaces darken most; every wet surface takes a film of water's gloss.
    albedo *= lerp(1.0, 1.0 - 0.45 * porosity, wet);
    smoothness = lerp(smoothness, max(smoothness, 0.82), wet);
    // Puddles where the ground is flat, in hollows of a slow noise, once it has been raining a while.
    float flat = smoothstep(0.96, 0.995, normalWS.y);
    float hollow = NAWeatherValueNoise(positionWS.xz * 0.35) * 0.7 + NAWeatherValueNoise(positionWS.xz * 1.3) * 0.3;
    float puddle = flat * porosity * smoothstep(0.62, 0.7, hollow + 0.25 * (wet - 1.0)) * saturate(wet * 1.5 - 0.3);
    albedo *= 1.0 - 0.35 * puddle;
    smoothness = lerp(smoothness, 0.96, puddle);
    return float4(albedo, smoothness);
}

// The scale for a surface's sky light (baked GI) at its height: under the low cloud deck dimmed to what the deck lets
// through, above it raised, against the light the scene ambient was set for at the camera. 1 without weather.
float NAWeatherSkyLightScale(float3 positionWS)
{
    if (!NAWeatherActive() || _NAWeatherDeck.y <= _NAWeatherDeck.x)
        return 1.0;
    float above = saturate((positionWS.y - _NAWeatherDeck.x) / (_NAWeatherDeck.y - _NAWeatherDeck.x));
    return lerp(max(_NAWeatherDeck.z, 0.0), max(_NAWeatherDeck.w, 0.0), above);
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
    radiance = radiance * transmittance + NAWeatherFogRadiance(direction) * (1.0 - transmittance);
    // Rain shafts hang in front of the low sky.
    float rain = exp(-NAWeatherRainShaftDepth(cameraWS, cameraWS + direction * 9000.0));
    return radiance * rain + NAWeatherFogRadiance(direction) * (0.7 * (1.0 - rain));
}

// Lightning light that a cloud sends back from a point inside it.
float3 NAWeatherFlashGlow(float3 positionWS)
{
    float radius = max(_NAWeatherFlash.w, 1.0);
    float3 delta = positionWS - _NAWeatherFlashPosition.xyz;
    return _NAWeatherFlash.rgb * exp(-dot(delta, delta) / (radius * radius));
}

#endif
