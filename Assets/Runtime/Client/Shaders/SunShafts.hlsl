#ifndef NINTH_AGE_SUN_SHAFTS_INCLUDED
#define NINTH_AGE_SUN_SHAFTS_INCLUDED

// Sun shafts: sunlight scattered by the haze and fog in the air near the camera, where the air itself is lit. Wherever
// something stands between the air and the sun the air stays dark, so shafts of light and shadow form behind trees,
// buildings, rocks, ridges and the gaps in the clouds. Three things say whether a point in the air sees the sun:
//   - the main light's shadow map (trees, rocks, buildings, characters and the near terrain, within shadow distance);
//   - the terrain's sun horizon (SunShaftsHorizon pass): mountains and ridges, out to the whole 8 km ground height map;
//   - the cloud shadow cookie on the main light.
// The air is the shafts' own haze plus the weather's fog, so mist and fog give strong shafts and clear air faint ones.
// It is traced at half resolution and added to the picture by a depth-aware upsample (Test_AtmosphericPerspectiveFeature).
//
// Sun rays (NASunRays): the screen-space half. Bright sky and cloud near the sun on screen is streaked towards the camera
// across whatever stands in front of the sun, so a low sun behind a tree, a ridge or a broken cloud throws visible rays.

// x strength (0 = off), y the haze's extinction per metre, z how far the shafts reach (m), w 1 when the controller set it.
float4 _NASunShafts;
// The terrain sun horizon map: the height below which a place is in the terrain's shadow. Same area as _NAGroundHeight.
TEXTURE2D(_NASunShaftHorizon);
SAMPLER(sampler_NASunShaftHorizon);
TEXTURE2D(_NAGroundHeight);
SAMPLER(sampler_NAGroundHeight);
float4 _NAGroundHeightRect;   // x, z corner (world), z size (m), w 1 when filled

#define NA_SHAFT_STEPS 20
#define NA_SHAFT_HORIZON_STEPS 40
#define NA_SHAFT_HORIZON_SIZE 256.0
#define NA_RAY_STEPS 32

// x strength (0 = off), y radius around the sun that gives off rays (in screen heights), z fade per step, w 1 when set.
float4 _NASunRays;

bool NASunShaftsOn()
{
    return _NASunShafts.w >= 0.5 && _NASunShafts.x > 0.0;
}

float NAShaftGroundAt(float2 xz)
{
    float2 uv = (xz - _NAGroundHeightRect.xy) / max(_NAGroundHeightRect.z, 1.0);
    if (any(uv < 0.0) || any(uv > 1.0))
        return -10000.0;
    return SAMPLE_TEXTURE2D_LOD(_NAGroundHeight, sampler_NAGroundHeight, uv, 0.0).r;
}

// One texel of the horizon map: the highest a place can be and still have the terrain between it and the sun.
// A point at height y sees the sun over the terrain when, for every distance t towards the sun,
// y + t * tan(sun elevation) stays above the ground there.
float NASunShaftHorizonAt(float2 uv, float3 toSun)
{
    if (_NAGroundHeightRect.w < 0.5)
        return -10000.0;
    float2 xz = _NAGroundHeightRect.xy + uv * _NAGroundHeightRect.z;
    float flat = length(toSun.xz);
    if (toSun.y <= 0.01 || flat < 1e-4)
        return 100000.0;   // the sun is down: every place is in the ground's shadow
    float2 along = toSun.xz / flat;
    float rise = toSun.y / flat;
    float horizon = -10000.0;
    float t = 20.0;
    [loop] for (int i = 0; i < NA_SHAFT_HORIZON_STEPS; i++)
    {
        horizon = max(horizon, NAShaftGroundAt(xz + along * t) - t * rise);
        t *= 1.13;   // 20 m to about 2.7 km
    }
    return horizon;
}

// Whether a point in the air sees the sun over the terrain, 0..1 with a soft edge.
float NAShaftTerrainLight(float3 p)
{
    if (_NAGroundHeightRect.w < 0.5)
        return 1.0;
    float2 uv = (p.xz - _NAGroundHeightRect.xy) / max(_NAGroundHeightRect.z, 1.0);
    if (any(uv < 0.0) || any(uv > 1.0))
        return 1.0;
    float horizon = SAMPLE_TEXTURE2D_LOD(_NASunShaftHorizon, sampler_NASunShaftHorizon, uv, 0.0).r;
    return smoothstep(horizon - 12.0, horizon + 12.0, p.y);
}

// Whether a point in the air sees the sun past the things in the main light's shadow map, 0..1.
float NAShaftShadowLight(float3 p)
{
    half cascade = ComputeCascadeIndex(p);
    if (cascade >= 3.5)
        return 1.0;
    float3 coord = mul(_MainLightWorldToShadow[(int)cascade], float4(p, 1.0)).xyz;
    if (coord.z <= 0.0 || coord.z >= 1.0)
        return 1.0;
    float lit = SAMPLE_TEXTURE2D_SHADOW(_MainLightShadowmapTexture, sampler_LinearClampCompare, coord);
    lit = lerp(1.0, lit, _MainLightShadowParams.x);
    // Shadows fade out towards the shadow distance; beyond it only the terrain horizon and clouds shade the air.
    return lerp(lit, 1.0, GetMainLightShadowFade(p));
}

// How thick the air is at a height: the shafts' haze plus the weather's fog.
float NAShaftExtinction(float y)
{
    float sigma = max(_NASunShafts.y, 0.0);
    if (NAWeatherActive())
    {
        float above = y - _NAWeatherFog.z;
        sigma += max(_NAWeatherFog.x, 0.0) * (above <= 0.0 ? 1.0 : exp(-above / max(_NAWeatherFog.y, 1.0)));
    }
    return sigma;
}

// Interleaved gradient noise: a fixed pattern that a small blur smooths away.
float NAShaftNoise(float2 pixel)
{
    return frac(52.9829189 * frac(dot(pixel, float2(0.06711056, 0.00583715))));
}

// The sunlight the air between the camera and a point sends towards the eye. rgb light, a the distance traced.
float4 NASunShaftTrace(float3 origin, float3 target, bool sky, float2 pixel)
{
    Light sun = GetMainLight();
    float3 ray = target - origin;
    float reach = clamp(_NASunShafts.z, 10.0, 2000.0);
    float limit = sky ? reach : min(length(ray), reach);
    ray = normalize(ray);
    float jitter = NAShaftNoise(pixel);
    float transmittance = 1.0;
    float3 lit = 0.0;
    float previous = 0.0;
    [loop] for (int i = 0; i < NA_SHAFT_STEPS; i++)
    {
        // More steps close by, where shafts are sharpest.
        float u = (i + jitter) / NA_SHAFT_STEPS;
        float t = limit * u * u;
        float next = limit * ((i + 1.0) / NA_SHAFT_STEPS) * ((i + 1.0) / NA_SHAFT_STEPS);
        float dt = next - previous;
        previous = next;
        float3 p = origin + ray * t;
        float sigma = NAShaftExtinction(p.y);
        if (sigma <= 0.0)
            continue;
        float light = NAShaftShadowLight(p) * NAShaftTerrainLight(p);
        float3 color = light;
    #if defined(_LIGHT_COOKIES)
        color *= SampleMainLightCookie(p);
    #endif
        lit += transmittance * sigma * dt * color;
        transmittance *= exp(-sigma * dt);
        if (transmittance < 0.01)
            break;
    }
    // Haze and fog scatter mostly forwards: bright towards the sun, faint away from it.
    float mu = dot(ray, sun.direction);
    float phase = 0.75 * NAWeatherPhase(mu, 0.7) + 0.25 * NAWeatherPhase(mu, 0.0);
    // Added on top of the picture (the haze is thin; the atmosphere pass already dims the distance).
    return float4(lit * sun.color * (phase * PI * _NASunShafts.x), 1.0);
}

// Where the sun is on screen (uv, same convention as ComputeWorldSpacePosition), or false when it is behind the camera.
bool NASunScreenUV(float3 toSun, out float2 uv)
{
    float4 clip = mul(UNITY_MATRIX_VP, float4(GetCameraPositionWS() + toSun * 1000.0, 1.0));
    uv = 0.0;
    if (clip.w <= 1e-4)
        return false;
    uv = clip.xy / clip.w * 0.5 + 0.5;
#if UNITY_UV_STARTS_AT_TOP
    uv.y = 1.0 - uv.y;
#endif
    return true;
}

#endif
