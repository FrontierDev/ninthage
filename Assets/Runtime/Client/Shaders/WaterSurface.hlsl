#ifndef NA_WATER_SURFACE_INCLUDED
#define NA_WATER_SURFACE_INCLUDED

// Water surface maths for "Ninth Age/Water": ripples, foam, caustics, absorption and rough-water reflection.
// Everything works in tile-local metres (0..256). Wave vectors are rounded to whole waves per tile and the noise wraps at the
// tile side, so two tiles meet without a seam, the floating origin can move without the waves jumping, and centimetre ripples
// stay precise tens of kilometres from the world origin.
//
// The wave spectrum, wind ripples, foam, caustics, absorption and rough Fresnel are adapted from "mote"
// (https://github.com/3merillon/mote, pull request 13), used under the MIT License:
//
// Copyright (c) 2026 3merillon
// Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation
// files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy,
// modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the
// Software is furnished to do so, subject to the following conditions:
// The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE
// WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR
// COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE,
// ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

#define NA_WATER_TILE 256.0          // metres; TerrainChunkExport.CHUNK_METRES
#define NA_WATER_TAU 6.28318531
#define NA_WATER_TRAINS 12
#define NA_WATER_PACE 1.2            // metres per second at which a river's pattern keeps its shape; faster water draws it out

// Wave trains: direction relative to the wind (x along it, y across it), wavelength (m), peak slope.
// The short ones carry most of the slope, as on real water.
static const float4 NA_WATER_WAVES[NA_WATER_TRAINS] =
{
    float4(0.883, 0.469, 16.0, 0.036), float4(0.978, -0.208, 10.2, 0.026), float4(0.719, 0.695, 5.7, 0.033),
    float4(0.469, -0.883, 3.4, 0.027), float4(0.970, 0.242, 1.83, 0.054), float4(0.951, -0.309, 1.1, 0.052),
    float4(0.731, 0.682, 0.76, 0.050), float4(0.423, -0.906, 0.43, 0.043), float4(0.921, 0.391, 0.3, 0.043),
    float4(0.070, 0.998, 0.19, 0.040), float4(0.985, -0.174, 0.12, 0.036), float4(0.225, -0.974, 0.072, 0.032)
};

uint3 WaterHash(int2 cell, uint seed)
{
    uint3 v = uint3(uint(cell.x), uint(cell.y), seed) * 1664525u + 1013904223u;
    v.x += v.y * v.z; v.y += v.z * v.x; v.z += v.x * v.y;
    v ^= v >> 16u;
    v.x += v.y * v.z; v.y += v.z * v.x; v.z += v.x * v.y;
    return v;
}

float3 WaterCorner(int2 cell, int side, uint seed)
{
    return float3(WaterHash(cell & (side - 1), seed) >> 8u) * (2.0 / 16777216.0) - 1.0;
}

// Three smooth values, -1..1. cells = noise cells per tile side, a power of two.
float3 WaterNoise3(float2 p, int cells, uint seed)
{
    float2 at = p * (float(cells) / NA_WATER_TILE);
    float2 whole = floor(at);
    float2 f = at - whole;
    float2 w = f * f * (3.0 - 2.0 * f);
    int2 c = int2(whole);
    return lerp(lerp(WaterCorner(c, cells, seed), WaterCorner(c + int2(1, 0), cells, seed), w.x),
                lerp(WaterCorner(c + int2(0, 1), cells, seed), WaterCorner(c + int2(1, 1), cells, seed), w.x), w.y);
}

// Gradient noise, about -0.9..0.9: crisper than WaterNoise3, for foam.
float WaterNoise(float2 p, int cells, uint seed)
{
    float2 at = p * (float(cells) / NA_WATER_TILE);
    float2 whole = floor(at);
    float2 f = at - whole;
    float2 w = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
    int2 c = int2(whole);
    float a = dot(WaterCorner(c, cells, seed).xy, f);
    float b = dot(WaterCorner(c + int2(1, 0), cells, seed).xy, f - float2(1.0, 0.0));
    float d = dot(WaterCorner(c + int2(0, 1), cells, seed).xy, f - float2(0.0, 1.0));
    float e = dot(WaterCorner(c + int2(1, 1), cells, seed).xy, f - float2(1.0, 1.0));
    return 1.3 * lerp(lerp(a, b, w.x), lerp(d, e, w.x), w.y);
}

float2 WaterTurn(float2 v, float2 wind) { return float2(v.x * wind.x - v.y * wind.y, v.x * wind.y + v.y * wind.x); }

// A train's wave vector (radians per metre), rounded to whole waves per tile.
float2 WaterVector(int i, float2 wind)
{
    float2 along = WaterTurn(NA_WATER_WAVES[i].xy, wind);
    return round(along * (NA_WATER_TILE / NA_WATER_WAVES[i].z)) * (NA_WATER_TAU / NA_WATER_TILE);
}

// How much a wind of this strength (0 calm, 0.5 a fresh breeze, 1 a storm) raises the longest waves (x) and the ripples (y)
// from the slopes in the table, which are for 0.5. Long waves need a strong wind; ripples come with the first breath.
// Only heights change with strength, never the waves' speed: a speed that changed would make them jump.
float2 WaterForce(float strength)
{
    float wind = 2.0 * saturate(strength);
    return float2(wind * sqrt(wind), pow(wind + 1e-6, 0.6));
}

struct WaterRipples
{
    float2 slope;      // d height / d x, d height / d z of the waves this pixel can show
    float variance;    // slope variance of the waves too small for it; they roughen the reflection instead of shimmering
    float height;      // metres, long waves only
};

// p: tile-local metres. wind: unit direction. force: from WaterForce. chop: overall slope. viewFlat: unit horizontal view direction.
// pixel: width of a pixel at the water (m). mu: how steeply it is seen (1 = straight down).
WaterRipples WaterWaves(float2 p, float t, float2 wind, float2 force, float chop, float speed, float2 viewFlat, float pixel, float mu)
{
    WaterRipples result;
    float stretch = 1.0 / (mu * mu) - 1.0;                     // a pixel is 1/mu times longer along the view
    float footprint = pixel / sqrt(mu);

    // Gusts: patches of ruffled and calm water that travel with the wind.
    float2 blow = wind * (t * speed);
    float gust = 0.65 * WaterNoise3(p - blow * 2.6, 8, 47u).x + 0.45 * WaterNoise3(p - blow * 1.7, 32, 197u).x;
    float gain = clamp(1.0 + 0.7 * gust, 0.35, 1.5);

    // Bend the straight trains over a few metres and break them down to a hand's width.
    float3 roll = WaterNoise3(p - blow * 0.6, 64, 231u);
    float2 bent = p + roll.xy * 0.54;
    float3 rough = WaterNoise3(bent - blow * 0.27, 512, 357u) * (1.0 - smoothstep(0.08, 0.25, footprint));
    float3 fine = float3(0.0, 0.0, 0.0);
    if (footprint < 0.06) fine = WaterNoise3(bent + rough.xy * 0.1 - blow * 0.14, 2048, 179u) * (1.0 - smoothstep(0.018, 0.06, footprint));
    float2 drift = roll.xy * 1.02 + rough.xy * 0.138 + fine.xy * 0.032;
    gain *= clamp(0.78 + roll.z * 0.57 + rough.z * 0.30, 0.36, 1.35);

    float2 slope = float2(0.0, 0.0);
    float2 bend = float2(0.0, 0.0);
    float variance = 0.0;
    float height = 0.0;
    for (int i = 0; i < NA_WATER_TRAINS; i++)
    {
        float2 k = WaterVector(i, wind);
        float size = length(k);
        float2 along = k / size;
        float steep = NA_WATER_WAVES[i].w * lerp(force.x, force.y, float(i) / float(NA_WATER_TRAINS - 1));
        float across = dot(along, viewFlat);
        float seen = 1.0 - smoothstep(0.45, 1.9, size * pixel * sqrt(1.0 + across * across * stretch));
        if (seen > 0.0)
        {
            float angle = dot(k, p) - sqrt(9.81 * size) * t * speed + dot(along, drift) * min(size, 32.0) + dot(bend, along);
            float s = sin(angle), c = cos(angle);
            slope += along * (seen * steep * c);
            bend = 0.62 * bend + float2(along.y, -along.x) * (seen * s * 1.7);
            if (i < 4) height += seen * steep / size * s;
        }
        variance += steep * steep * (1.0 - seen * seen);
    }
    result.slope = (slope * gain + (0.048 * rough.xy + 0.075 * fine.xy) * force.y) * chop;
    result.variance = 0.5 * variance * chop * chop * gain * gain;
    result.height = height * chop;
    return result;
}

// Share of the light mirrored by rough water: more than none at a grazing angle, but less than flat glass.
float WaterMirror(float cosine, float variance)
{
    float sigma = sqrt(variance);
    return 0.0204 + 0.9796 * pow(1.0 - cosine, 5.0 * exp(-2.69 * sigma)) / (1.0 + 22.7 * pow(sigma, 1.5));
}

// Lace of foam: dense at 1, breaking into rims, threads and holes as it thins.
// soften: how much the pattern changes across a pixel. Lines thinner than a pixel become wider and fainter with it, not rows of dots.
float WaterFoam(float2 p, float density, float footprint, float soften)
{
    if (density < 0.006) return 0.0;
    float roll = WaterNoise(p, 256, 237u);
    float curl = WaterNoise(p, 512, 57u);
    float2 at = p + 0.18 * float2(curl, roll - curl);
    float eddy = WaterNoise(at, 1024, 349u);
    float detail = 1.0 - smoothstep(0.018, 0.10, footprint);
    float film = detail > 0.0 ? detail * WaterNoise(at, 4096, 659u) : 0.0;
    float air = smoothstep(0.0, 1.0, min(1.0, density));
    float field = abs(roll + 0.62 * curl + 0.35 * eddy + 0.19 * film);
    float aa = clamp(0.014 + 0.68 * footprint, 0.014, 0.18);
    float width = 0.009 + 0.086 * air;
    float rim = (1.0 - smoothstep(width - aa, width + aa + soften, field)) * (width + aa) / (width + aa + 0.5 * soften);
    float threads = (1.0 - smoothstep(0.007, 0.051 + aa + soften, abs(eddy + 0.44 * film + 0.36 * curl))) * (0.051 + aa) / (0.051 + aa + 0.5 * soften);
    float rafts = smoothstep(0.39, 1.16, air + 0.49 * curl + 0.24 * film - 0.52 * field);
    float web = (rim + 0.54 * threads * detail) * (0.44 + 0.28 * film + 0.23 * eddy);
    float coverage = (0.15 + 0.51 * air + 0.49 * sqrt(air)) * (web + 0.69 * rafts + 0.072 * air);
    return saturate(smoothstep(0.0, 0.12, density) * lerp(coverage, 0.36 * air, smoothstep(0.05, 0.23, footprint)));
}

float WaterFoam(float2 p, float density, float footprint) { return WaterFoam(p, density, footprint, 0.0); }

// Where a patch of river water is in the pattern it carries, in metres: x along the flow, y to the left of the middle.
// seconds: how long the water has travelled from the source. t: the rivers' own clock, which runs faster while they are up. Measured in time, so the pattern moves exactly as fast as the water
// everywhere, is drawn out into streaks where it speeds up and over falls, and never has to start again.
float2 WaterDrift(float seconds, float aside, float t) { return float2((seconds - t) * NA_WATER_PACE, aside); }

// Slope of a river's own surface, x along the flow and y to its left: ripples and long streaks the current carries, and in rough water the
// humps that stand still over the stones. z: slope variance of the ripples too small for this pixel.
// drift: from WaterDrift. p: tile-local metres. white: 0 smooth .. 1 white water.
float3 WaterCurrent(float2 drift, float2 p, float2 along, float speed, float white, float footprint)
{
    float strength = 0.12 + 0.5 * saturate(speed / 1.8) + 0.75 * white;
    float middle = 1.0 - smoothstep(0.08, 0.3, footprint), small = 1.0 - smoothstep(0.03, 0.12, footprint), fine = 1.0 - smoothstep(0.01, 0.045, footprint);
    float2 slope = WaterNoise3(drift, 128, 701u).xy * 0.07;
    slope.y += WaterNoise3(drift * float2(0.25, 1.0), 512, 705u).x * 0.09 * middle;
    slope += WaterNoise3(drift + slope * 3.0, 512, 703u).xy * 0.13 * middle;
    slope += WaterNoise3(drift + slope * 1.5, 1024, 709u).xy * 0.12 * small;
    // Close up the smallest ripples break the sun's image into sparks.
    if (fine > 0.0) slope += (WaterNoise3(drift + slope, 2048, 711u).xy * 0.12 + WaterNoise3(drift * float2(0.7, 1.0) + slope, 4096, 715u).xy * 0.12) * fine;
    float hidden = 0.006 + 0.0055 * (1.0 - middle) + 0.0033 * (1.0 - small) + 0.0055 * (1.0 - fine);
    float2 humps = WaterNoise3(p, 128, 719u).xy * 0.16 + WaterNoise3(p, 256, 727u).xy * 0.12;
    humps = float2(dot(humps, along), dot(humps, float2(-along.y, along.x)));
    return float3(slope * strength + humps * white * (1.0 - smoothstep(0.2, 0.8, footprint)), hidden * strength * strength);
}

// Foam on a river, 0..1: lace carried by the current, thick where the water is white and streaming on below it.
// x: foam on the surface. y: bubbles in the water under it, in wider and softer clouds.
float2 WaterRapids(float2 drift, float2 p, float white, float footprint)
{
    if (white < 0.02) return float2(0.0, 0.0);
    float patches = 0.5 + 0.55 * WaterNoise(drift, 64, 733u) + 0.35 * WaterNoise(drift, 256, 739u);
    float standing = 0.5 + 0.6 * WaterNoise(p, 128, 743u);
    float plunge = smoothstep(0.8, 1.0, white);
    float density = white * (1.3 * patches + 0.7 * standing - 0.5 + 0.4 * plunge) - 0.12 * (1.0 - white);
    float lace = WaterFoam(drift * float2(0.8, 1.0), saturate(density), footprint, 6.0 * footprint);
    return float2(saturate(lace + plunge * 0.3 * patches), saturate(white * (0.9 * patches + 0.7 * standing - 0.35 + 0.4 * plunge)));
}

// Falling water. Because drift is measured in time these cells are metres tall on a fall but only a hand wide: strands.
// x: how much of it is white, y: how bright, z: how far it frays in from its sides, as a share of half the width.
float3 WaterCurtain(float2 drift, float footprint)
{
    float broad = WaterNoise(drift, 192, 751u);
    float strands = WaterNoise(drift + float2(0.0, 0.25 * broad), 640, 757u);
    float fine = WaterNoise(drift * float2(1.0, 1.7), 1536, 761u) * (1.0 - smoothstep(0.05, 0.2, footprint));
    float sheet = 0.55 * broad + 0.6 * strands + 0.4 * fine;
    return float3(smoothstep(-0.75, 0.25, sheet), 0.42 + 0.58 * smoothstep(-0.55, 0.6, sheet), 0.35 * saturate(0.45 + broad + 0.6 * strands));
}

// Brightness of sunlight focused on the bed by the ripples above it, around 1. p: tile-local bed position moved up the sun ray.
float WaterCaustic(float2 p, float t, float2 wind, float speed, float depth, float footprint)
{
    float power = smoothstep(0.0, 0.7, depth) * (1.0 - smoothstep(0.035, 0.18, footprint)) * exp(-0.14 * depth);
    if (power <= 0.0) return 1.0;
    float3 warp = WaterNoise3(p - wind * (t * speed * 0.3), 256, 61u);
    float mask = smoothstep(-0.6, 0.3, warp.z);
    float2 q = p + warp.xy * 0.23 + WaterNoise3(p + wind * (t * speed * 0.2), 1024, 73u).xy * 0.05;
    float lens = 0.0;
    for (int i = 3; i < 9; i++)
    {
        float2 k = WaterVector(i, wind);
        lens += sin(dot(k, q) - sqrt(9.81 * length(k)) * t * speed) * (0.25 + 0.035 * float(i));
    }
    float fold = 0.36 - lens;
    return 1.0 + power * (1.1 * exp(-fold * fold * 14.0) * mask - 0.14);
}

#endif
