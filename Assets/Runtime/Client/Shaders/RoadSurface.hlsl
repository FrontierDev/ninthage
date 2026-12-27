#ifndef NINTH_AGE_ROAD_SURFACE_INCLUDED
#define NINTH_AGE_ROAD_SURFACE_INCLUDED

// Ninth Age road surface: paving slabs and cobbles drawn from the road's own coordinates (UV0 = metres across and along),
// worn by the per-vertex wear the road mesh carries (TerrainTileRoadMesh). No textures: every pattern is computed.
//   UV0 x,y   metres across the road (left positive) and along it from its start
//   UV1 x,y   how much of the surface is gone 0..1, how overgrown 0..1
//   UV2 x,y   RoadSurface as a number (0 Dirt, 1 Gravel, 2 Cobble, 3 Flagstone), the road's ID
//   Colour    R rut depth, G pothole depth, B washout depth, A 1 on the road falling to 0 at the ragged edge

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
#include "Weather.hlsl"

CBUFFER_START(UnityPerMaterial)
    half4 _FlagstoneColor;
    half4 _CobbleColor;
    half4 _EarthColor;
    half4 _GravelColor;
    half4 _MortarColor;
    half4 _GrowthColor;
    float _SlabWidth;          // metres across a flagstone
    float _SlabLength;         // metres along a flagstone
    float _CobbleSize;         // metres across a cobble
    float _JointWidth;         // metres between paving stones
    float _StoneVariation;     // 0..1 how much stone colours differ
    float _Relief;             // 0..2 scales how much stones tilt and round off
    float _Smoothness;         // dry stone
    float _Wetness;            // 0..1 wet ruts and puddles in potholes
    float _NormalStrength;     // 0..2
CBUFFER_END

struct RoadAttributes
{
    float4 positionOS : POSITION;
    float3 normalOS : NORMAL;
    float2 uv0 : TEXCOORD0;
    float2 wear : TEXCOORD1;
    float2 kind : TEXCOORD2;
    float4 color : COLOR;
};

struct RoadVaryings
{
    float4 positionCS : SV_POSITION;
    float3 positionWS : TEXCOORD0;
    float3 normalWS : TEXCOORD1;
    float2 uv0 : TEXCOORD2;
    float2 wear : TEXCOORD3;
    nointerpolation float2 kind : TEXCOORD4;
    float4 color : TEXCOORD5;
};

RoadVaryings RoadVertex(RoadAttributes input)
{
    RoadVaryings output;
    output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
    output.positionCS = TransformWorldToHClip(output.positionWS);
    output.normalWS = TransformObjectToWorldNormal(input.normalOS);
    output.uv0 = input.uv0;
    output.wear = input.wear;
    output.kind = input.kind;
    output.color = input.color;
    return output;
}

float RoadHash(float2 p)
{
    float3 p3 = frac(float3(p.xyx) * 0.1031);
    p3 += dot(p3, p3.yzx + 33.33);
    return frac((p3.x + p3.y) * p3.z);
}

float RoadHash(float2 p, float salt)
{
    return RoadHash(p + salt * 17.13);
}

float RoadNoise(float2 p)
{
    float2 i = floor(p);
    float2 f = frac(p);
    f = f * f * (3.0 - 2.0 * f);
    return lerp(lerp(RoadHash(i), RoadHash(i + float2(1, 0)), f.x), lerp(RoadHash(i + float2(0, 1)), RoadHash(i + float2(1, 1)), f.x), f.y);
}

// The paving at a place: the height of the stones (metres), how far it is from the nearest joint (metres), and the stone's id.
// Rows run across the road; each row is shifted by its own amount, so joints do not line up.
void RoadPave(float2 uv, float2 size, float tilt, float dome, out float height, out float joint, out float2 id)
{
    float row = floor(uv.y / size.y);
    float shift = RoadHash(float2(row, 3.0));
    float x = uv.x / size.x + shift;
    float col = floor(x);
    float2 f = float2(frac(x), frac(uv.y / size.y));
    id = float2(col, row);
    float2 toEdge = min(f, 1.0 - f) * size;
    joint = min(toEdge.x, toEdge.y);
    float2 slope = (float2(RoadHash(id, 1.0), RoadHash(id, 2.0)) - 0.5) * 2.0 * tilt;
    float2 c = f - 0.5;
    float rounding = saturate(joint / 0.03);
    float bowl = (1.0 - 4.0 * c.x * c.x) * (1.0 - 4.0 * c.y * c.y);
    height = dot(slope, c) + dome * bowl + 0.01 * rounding;
}

struct RoadSurfaceResult
{
    half3 albedo;
    half smoothness;
    float3 normalWS;
};

float RoadClipValue(float4 color, float2 uv0)
{
    return color.a - (0.35 + 0.3 * RoadNoise(uv0 * float2(2.5, 3.5) + 11.0));
}

RoadSurfaceResult RoadEvaluate(RoadVaryings input)
{
    float2 uv = input.uv0;
    float rut = input.color.r;
    float pothole = input.color.g;
    float washout = input.color.b;
    float loss = saturate(input.wear.x + washout * 0.8 + rut * 0.15);
    float growth = input.wear.y;
    int kind = (int)round(input.kind.x);
    float3 normalWS = normalize(input.normalWS);

    // Stone height field and joints (flagstone 3, cobble 2); dirt and gravel have none.
    float height = 0.0, joint = 1.0, gone = 0.0, stoneTint = 1.0;
    float2 id = 0.0;
    half3 stone = _EarthColor.rgb;
    bool paved = kind >= 2;
    float2 grad = 0.0;
    if (paved)
    {
        bool flag = kind == 3;
        float2 size = flag ? float2(_SlabWidth, _SlabLength) : float2(_CobbleSize, _CobbleSize * 1.2);
        float tilt = (flag ? 0.012 : 0.004) * _Relief;
        float dome = (flag ? 0.006 : 0.022) * _Relief;
        RoadPave(uv, size, tilt, dome, height, joint, id);
        const float EPS = 0.015;
        float hx, hy, jx, jy; float2 idx, idy;
        RoadPave(uv + float2(EPS, 0), size, tilt, dome, hx, jx, idx);
        RoadPave(uv + float2(0, EPS), size, tilt, dome, hy, jy, idy);
        grad = float2(hx - height, hy - height) / EPS;
        // A stone that has gone leaves a hollow of earth.
        gone = step(RoadHash(id, 5.0), loss * 0.85 + 0.2 * (RoadNoise(uv * 0.6) - 0.5) * loss) * step(0.0001, loss);
        grad *= 1.0 - gone;
        stoneTint = 1.0 + (RoadHash(id, 4.0) - 0.5) * 2.0 * _StoneVariation;
        stone = (flag ? _FlagstoneColor.rgb : _CobbleColor.rgb) * (stoneTint * (0.9 + 0.2 * RoadNoise(uv * 9.0)));
    }
    float inJoint = paved ? 1.0 - smoothstep(_JointWidth * 0.5, _JointWidth * 1.5, joint) : 0.0;

    // Earth, gravel or mortar where there is no stone.
    float grain = RoadNoise(uv * 14.0) * 0.5 + RoadNoise(uv * 41.0) * 0.5;
    half3 earth = _EarthColor.rgb * (0.8 + 0.4 * RoadNoise(uv * 2.2)) * (0.9 + 0.2 * grain);
    if (kind == 1) earth = lerp(earth, _GravelColor.rgb * (0.7 + 0.6 * RoadHash(floor(uv * 55.0))), 0.8);
    half3 albedo;
    if (paved)
    {
        half3 filler = lerp(_MortarColor.rgb, earth, saturate(loss * 1.5));
        albedo = lerp(stone, filler, saturate(inJoint + gone));
    }
    else albedo = earth;

    // Wear: ruts darken and wet, washouts expose bare earth, potholes hold puddles.
    albedo *= lerp(1.0, 0.62, saturate(rut));
    albedo = lerp(albedo, earth * 0.8, saturate(washout * 1.5));
    float puddle = smoothstep(0.12, 0.35, pothole) * _Wetness;
    float wetRut = saturate(rut * 1.4) * _Wetness;
    albedo *= lerp(1.0, 0.55, puddle);
    half smoothness = _Smoothness * (paved && gone < 0.5 ? 1.0 : 0.35);
    smoothness = lerp(smoothness, 0.92, saturate(puddle + wetRut * 0.6));

    // Growth: weeds in the joints and along the edges, thicker the more overgrown the road.
    float tuft = RoadNoise(uv * 6.0 + 3.0);
    float growthMask = saturate(growth * (0.35 + 1.3 * tuft) * (paved ? (0.35 + 0.9 * inJoint + gone) : 1.0));
    albedo = lerp(albedo, _GrowthColor.rgb * (0.7 + 0.6 * RoadNoise(uv * 18.0)), saturate(growthMask * 1.4 - 0.1));
    smoothness *= 1.0 - growthMask * 0.6;

    // Normal: the stones' slope in the road's own tangent frame (from the screen derivatives of position and UV), plus the
    // hollows of ruts and potholes seen as a slight bowl.
    float3 dpx = ddx(input.positionWS), dpy = ddy(input.positionWS);
    float2 dux = ddx(uv), duy = ddy(uv);
    float3 dpyPerp = cross(dpy, normalWS), dpxPerp = cross(normalWS, dpx);
    float3 tangent = dpyPerp * dux.x + dpxPerp * duy.x;
    float3 bitangent = dpyPerp * dux.y + dpxPerp * duy.y;
    float invMax = rsqrt(max(max(dot(tangent, tangent), dot(bitangent, bitangent)), 1e-12));
    float3 tangentWS = tangent * invMax, bitangentWS = bitangent * invMax;
    float joints = paved ? inJoint : 0.0;
    float2 bump = -grad * _NormalStrength * (1.0 - joints * 0.5);
    normalWS = normalize(normalWS + (tangentWS * bump.x + bitangentWS * bump.y) * 1.0);
    RoadSurfaceResult result;
    result.albedo = (half3)saturate(albedo);
    result.smoothness = (half)saturate(smoothness);
    result.normalWS = normalWS;
    return result;
}

half4 RoadFragmentLit(RoadVaryings input)
{
    clip(RoadClipValue(input.color, input.uv0));
    RoadSurfaceResult surface = RoadEvaluate(input);

    InputData inputData = (InputData)0;
    inputData.positionWS = input.positionWS;
    inputData.normalWS = surface.normalWS;
    inputData.viewDirectionWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
    inputData.shadowCoord = TransformWorldToShadowCoord(input.positionWS);
    inputData.fogCoord = InitializeInputDataFog(float4(input.positionWS, 1.0), 0.0);
    inputData.vertexLighting = half3(0, 0, 0);
    // Rain wets the road and fills its ruts; under the low cloud the sky light is the deck's.
    inputData.bakedGI = SampleSH(surface.normalWS) * (half)NAWeatherSkyLightScale(input.positionWS);
    inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);
    inputData.shadowMask = half4(1, 1, 1, 1);
    float4 wet = NAWeatherWet(input.positionWS, surface.normalWS, 0.7, surface.albedo, surface.smoothness);

    SurfaceData surfaceData = (SurfaceData)0;
    surfaceData.albedo = (half3)wet.rgb;
    surfaceData.metallic = 0.0h;
    surfaceData.specular = half3(0, 0, 0);
    surfaceData.smoothness = (half)wet.a;
    surfaceData.occlusion = (half)lerp(0.75, 1.0, saturate(1.0 - input.color.g * 0.6 - input.color.r * 0.3));
    surfaceData.emission = half3(0, 0, 0);
    surfaceData.alpha = 1.0h;
    half4 color = UniversalFragmentPBR(inputData, surfaceData);
    color.rgb = MixFog(color.rgb, inputData.fogCoord);
    color.a = 1.0h;
    return color;
}

#endif
