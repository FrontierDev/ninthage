Shader "Ninth Age/Water"
{
    // Water surface baked per tile by TerrainTileWater (flat mesh, UV0 = tile-local 0..1, UV1 = the direction the wind blows
    // towards in world X/Z, one per lake) with that tile's depth map in _DepthMap (R8, metres / 16). What lies under the
    // water is read from the camera's colour and depth textures, bent by the ripples, tinted by the length of water it is seen
    // through and lit by caustics. The surface mirrors the scene and the sky.
    // The waves, foam and caustics are in WaterSurface.hlsl.
    // Rivers are strips in the same mesh: UV2 = seconds travelled, metres left of the middle, white water, how far it has become the
    // water it joins (it fades out over that); UV3 = flow in world X/Z (metres per second), half the width, depth. Both are 0 for lakes.
    // _RockMap lists the boulders standing in the tile's rivers (TerrainTileWaterRocks), which part the current.
    // Pools in marshes have UV2.z = 1 and nothing else: still water stained brown by peat.
    // Weather sets how hard the wind blows, for all water at once, with the global vector _NAWind: x = strength (0 calm,
    // 0.5 a fresh breeze, 1 a storm), y = 1. While nothing sets it, the material's _WindStrength is used.
    // The wind only moves lakes, and rivers where they open into one. Rivers run with their own current. Weather sets how fast with
    // _NARiverFlow: x = the rivers' clock in seconds, y = how fast it runs (1 = as built), w = 1. While nothing sets it they run as built.
    Properties
    {
        [HideInInspector] [NoScaleOffset] _DepthMap("Depth Map (R, metres / 16)", 2D) = "black" {}
        [HideInInspector] [NoScaleOffset] _RockMap("Boulders in the Rivers", 2D) = "black" {}

        [Header(Water)]
        _Scatter("Body Colour (what deep water shows)", Color) = (0.09, 0.28, 0.27, 1)
        _Absorption("Light Lost per Metre (R, G, B)", Vector) = (0.33, 0.108, 0.071, 0)
        _Clarity("Clarity (higher = see deeper)", Range(0.1, 5)) = 1.2
        _Refraction("Refraction", Range(0, 2)) = 1
        _Caustics("Caustics", Range(0, 2)) = 1

        [Header(Waves)]
        _Chop("Wave Steepness", Range(0, 2)) = 0.85
        _WindSpeed("Wave Speed", Range(0, 2)) = 1
        _WindStrength("Wind Strength (until weather sets it)", Range(0, 1)) = 0.5
        _Lap("Shore Lapping (m)", Range(0, 0.3)) = 0.06

        [Header(Rivers)]
        _RiverChop("River Ripples", Range(0, 2)) = 1
        _RiverClarity("River Clarity (share of Clarity)", Range(0.1, 1)) = 0.45
        _Rapids("White Water", Range(0, 2)) = 1
        _Bubbles("Bubbles under White Water (higher = harder to see through)", Range(0, 4)) = 1.4

        [Header(Marshes)]
        _Peat("Marsh Water Colour", Color) = (0.05, 0.034, 0.014, 1)
        _PeatStain("Marsh Water Stain (higher = harder to see through)", Range(0, 3)) = 1

        [Header(Reflection)]
        _SceneMirror("Reflect Nearby Scene", Range(0, 1)) = 1
        _Mirror("Reflection Strength", Range(0, 1)) = 1
        _Glint("Sun Glitter", Range(0, 4)) = 1

        [Header(Foam)]
        _ShoreFoam("Shore Foam", Range(0, 2)) = 0.6
        _FoamReach("Shore Foam Depth (m)", Range(0.01, 1)) = 0.12
        _FoamTint("Foam Colour", Color) = (0.9, 0.95, 0.97, 1)
        _Parting("Current Parts round Boulders", Range(0, 1)) = 1
        _Wakes("Foam round Rocks and Other Objects", Range(0, 2)) = 1
    }

    SubShader
    {
        Tags { "Queue" = "Transparent" "RenderType" = "Transparent" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Back
            // Marks the water's pixels (stencil bit 64), so rain splashes drawn later (Weather Particles) are not drawn
            // on the bed under the water: the water draws its own rain rings on its surface.
            Stencil
            {
                Ref 64
                WriteMask 64
                Comp Always
                Pass Replace
            }

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BOX_PROJECTION
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_ATLAS
            #pragma multi_compile_fragment _ REFLECTION_PROBE_ROTATION
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"

            #define _SURFACE_TYPE_TRANSPARENT 1   // URP then looks shadows up per pixel instead of in the opaque screen-space map
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"
            #include "WaterSurface.hlsl"

            // Rain on the water (set by WeatherDriver.cs; zero until weather runs): x how hard it rains, 0..1.
            float4 _NAWeather;

            uint WaterRainHash(uint x)
            {
                x ^= x >> 16; x *= 0x7feb352du;
                x ^= x >> 15; x *= 0x846ca68bu;
                x ^= x >> 16;
                return x;
            }

            // Rings spreading from where raindrops land: the slope (d height / dx, dz) they add to the surface. Three
            // layers of cells, one drop per cell at a time, each ring growing and fading in under a second, more of the
            // cells live the harder it rains. Too fine to draw beyond about 20 m, where they fade out.
            float2 WaterRainRings(float2 xz, float t)
            {
                float rain = saturate(_NAWeather.x);
                float2 across = fwidth(xz);
                float fade = rain * (1.0 - smoothstep(0.012, 0.035, max(across.x, across.y)));
                float2 slope = float2(0.0, 0.0);
                [branch] if (fade <= 0.0)
                    return slope;
                [unroll] for (uint layer = 0u; layer < 3u; layer++)
                {
                    float cell = 0.55 + 0.21 * (float)layer;
                    float2 g = xz / cell + float2(0.37, 0.71) * (float)layer;
                    float2 id = floor(g);
                    uint seed = WaterRainHash((uint)(int)id.x * 73856093u ^ (uint)(int)id.y * 19349663u ^ layer * 83492791u);
                    float4 h = float4(WaterRainHash(seed), WaterRainHash(seed + 1u), WaterRainHash(seed + 2u), WaterRainHash(seed + 3u)) * (1.0 / 4294967296.0);
                    float period = 0.7 + 0.5 * h.z;
                    float clock = t / period + h.w * 17.0;
                    float age = frac(clock);
                    uint drop = WaterRainHash(seed ^ (uint)floor(clock) * 2654435761u);
                    [branch] if ((float)drop * (1.0 / 4294967296.0) > rain)
                        continue;
                    float2 centre = 0.3 + 0.4 * h.xy;
                    float2 d = (g - id - centre) * cell;
                    float r = max(length(d), 1e-4);
                    float s = r - age * 0.13 * cell;           // distance from the ring
                    float w = 0.022;
                    float k = 6.2831853 / 0.07;
                    float envelope = exp(-(s * s) / (w * w)) * (1.0 - age) * (1.0 - age);
                    float dh = 0.0022 * envelope * (k * cos(k * s) - 2.0 * s / (w * w) * sin(k * s));
                    slope += d / r * dh;
                }
                return slope * fade;
            }

            #define MAX_DEPTH 16.0        // must equal TerrainTileWater.MAX_DEPTH
            #define MIRROR_STEPS 14       // samples along a reflected ray
            #define MIRROR_REFINES 4      // halvings once it passes behind something
            #define SHORE_UNEVEN 0.05     // metres
            #define WAKE_FAR 70.0         // metres from the camera at which water stops looking for objects standing in it

            // The same numbers as in TerrainTileWaterRocks: texels in a row of the rock map and squares along a tile's side, and how far a
            // boulder changes the water in front of it, beside it and behind it, in its own sizes. TAIL is its slack water.
            #define ROCK_SIDE 128
            #define ROCK_SQUARE 2.0       // metres
            #define ROCK_TAIL 3.0
            #define ROCK_REACH 3.0
            #define ROCK_FAR 110.0        // metres from the camera at which boulders stop parting the water

            TEXTURE2D(_DepthMap);
            SAMPLER(sampler_DepthMap);
            TEXTURE2D(_RockMap);

            CBUFFER_START(UnityPerMaterial)
                half4 _Scatter;
                float4 _Absorption;
                half4 _FoamTint;
                half4 _Peat;
                float _PeatStain;
                float _Clarity;
                float _Refraction;
                float _Caustics;
                float _Chop;
                float _WindSpeed;
                float _WindStrength;
                float _Lap;
                float _RiverChop;
                float _RiverClarity;
                float _Rapids;
                float _Bubbles;
                float _SceneMirror;
                float _Mirror;
                float _Glint;
                float _ShoreFoam;
                float _FoamReach;
                float _Parting;
                float _Wakes;
            CBUFFER_END

            float4 _NAWind;   // set by weather; see the top of this file
            float4 _NARiverFlow;

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                float2 wind : TEXCOORD1;
                float4 flow : TEXCOORD2;
                float4 current : TEXCOORD3;
                float3 normalOS : NORMAL;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float2 uv : TEXCOORD1;
                float fogFactor : TEXCOORD2;
                nointerpolation float2 wind : TEXCOORD3;
                float4 flow : TEXCOORD4;
                float4 current : TEXCOORD5;
                float3 normalWS : TEXCOORD6;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
                output.positionCS = TransformWorldToHClip(output.positionWS);
                output.uv = input.uv;
                output.flow = input.flow;
                output.current = input.current;
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                // Water built before the wind was baked, or in a world without one, has none.
                output.wind = dot(input.wind, input.wind) > 0.25 ? input.wind : float2(0.766, 0.643);
                output.fogFactor = ComputeFogFactor(output.positionCS.z);
                return output;
            }

            float SceneDepthAt(float2 uv) { return LinearEyeDepth(SampleSceneDepth(uv), _ZBufferParams); }

            half3 SceneColourAt(float2 uv)
            {
                uv = ClampAndScaleUVForBilinear(UnityStereoTransformScreenSpaceTex(uv), _CameraOpaqueTexture_TexelSize.xy);
                return SAMPLE_TEXTURE2D_X_LOD(_CameraOpaqueTexture, sampler_LinearClamp, uv, 0).rgb;
            }

            float2 ScreenOf(float4 clip) { return float2(clip.x, clip.y * _ProjectionParams.x) / clip.w * 0.5 + 0.5; }

            // Follows the reflected ray through what the camera already drew. xy = where on screen it lands, z = how far to trust it:
            // 0 where the ray leaves the top or bottom of the picture or passes behind something close, so the sky shows instead.
            float3 SceneMirror(float3 positionWS, float3 ray, float distance)
            {
                float4 start = TransformWorldToHClip(positionWS);
                float4 along = mul(UNITY_MATRIX_VP, float4(ray, 0.0));
                float step = max(0.3, distance * 0.04), last = 0.0;
                [loop] for (int i = 0; i < MIRROR_STEPS; i++)
                {
                    float4 at = start + along * step;
                    if (at.w <= _ProjectionParams.y) break;
                    float2 uv = ScreenOf(at);
                    if (uv.y <= 0.0 || uv.y >= 1.0) break;
                    uv.x = clamp(uv.x, 0.002, 0.998);   // past the sides, stretch the last column rather than jump to bright sky
                    if (SceneDepthAt(uv) < at.w)
                    {
                        float high = step;
                        [loop] for (int j = 0; j < MIRROR_REFINES; j++)
                        {
                            float middle = 0.5 * (last + high);
                            float4 there = start + along * middle;
                            float2 thereUV = ScreenOf(there);
                            thereUV.x = clamp(thereUV.x, 0.002, 0.998);
                            if (SceneDepthAt(thereUV) < there.w) high = middle; else last = middle;
                        }
                        float4 hit = start + along * high;
                        uv = ScreenOf(hit);
                        uv.x = clamp(uv.x, 0.002, 0.998);
                        float behind = (hit.w - SceneDepthAt(uv)) / max(high, 0.01);
                        float trust = smoothstep(0.0, 0.09, min(uv.y, 1.0 - uv.y)) * (1.0 - smoothstep(0.12, 0.45, behind));
                        return float3(uv, trust);
                    }
                    last = step;
                    step *= 1.6;
                }
                return float3(0.0, 0.0, 0.0);
            }

            // Whether something the camera drew stands out of the water at a place on its surface, 0..1. Anything counts that is in the depth
            // texture: rocks, posts, a wading player. A flat shore does not, nor something close to the camera that only hides the place.
            float Standing(float3 place)
            {
                float4 clip = TransformWorldToHClip(place);
                if (clip.w <= _ProjectionParams.y) return 0.0;
                float2 uv = ScreenOf(clip);
                if (any(uv <= 0.0) || any(uv >= 1.0)) return 0.0;
                float3 camera = GetCameraPositionWS();
                float3 before = (camera - place) * (1.0 - min(SceneDepthAt(uv) / clip.w, 1.0));   // from the place to what hides it
                return smoothstep(0.03, 0.13, before.y) * (1.0 - smoothstep(0.7, 1.6, length(before.xz)));
            }

            // How the water at a place is disturbed by what stands in it. x: churned water against and behind it. y: water piling up
            // in front of it. along: the way the water runs. pace: 0 still water .. 1 fast. grain: 0..1, different for every patch.
            // trailing: how much of a wake to draw, 0 where the rock map has a better one.
            float2 Wake(float3 place, float2 along, float pace, float grain, float trailing)
            {
                float2 across = float2(-along.y, along.x);
                float close = 0.12 + 0.22 * grain;
                float front = Standing(place + float3(along.x, 0.0, along.y) * close * 1.4);
                float touch = max(front, max(Standing(place + float3(across.x, 0.0, across.y) * close), Standing(place - float3(across.x, 0.0, across.y) * close)));
                float reach = 0.4 + 2.6 * pace, trail = 0.0;   // reach: metres the wake trails
                [branch] if (trailing > 0.0) [unroll] for (int i = 0; i < 4; i++)
                {
                    float share = (float(i) + 0.35 + 0.65 * grain) / 4.0;
                    // The trail closes in behind what makes it.
                    float2 back = place.xz - along * (share * reach) + across * ((grain - 0.5) * 0.5 * share);
                    trail = max(trail, Standing(float3(back.x, place.y, back.y)) * (1.0 - share));
                }
                return float2(max(touch * (0.35 + 0.65 * pace), trail * trailing * (0.25 + 0.75 * pace)), front * pace);
            }

            // What the boulders in a river do to the current at a place.
            struct Parting
            {
                float aside;    // metres the water has been pushed off its line, to the left
                float2 slope;   // of the surface: it piles up in front, stands in ripples there, and leaves a V of low waves behind
                float slack;    // 0..1: sheltered behind a boulder
                float foam;     // 0..1: how much foam it has picked up from breaking on a boulder and carries on past it
                float near;     // 0..1: whether boulders have a say here at all
            };

            float4 RockTexel(int i) { return LOAD_TEXTURE2D(_RockMap, uint2(i & (ROCK_SIDE - 1), uint(i) / uint(ROCK_SIDE))); }

            // The water runs along the stream lines of a flow round each boulder and the slack water behind it: they part in front of it,
            // crowd together beside it and close behind it. local: tile-local metres. drift: from WaterDrift. fine: 1 where ripples show.
            Parting Part(float2 local, float2 drift, float2 heading, float pace, float fine)
            {
                Parting result = (Parting)0;
                int2 square = clamp(int2(local / ROCK_SQUARE), 0, ROCK_SIDE - 1);
                int3 list = int3(LOAD_TEXTURE2D(_RockMap, square).xyz + 0.5);
                float2 within = local - float2(square) * ROCK_SQUARE;
                float uneven = list.z > 0 ? 0.35 * WaterNoise(drift, 256, 883u) + 0.22 * WaterNoise(drift, 512, 887u) : 0.0;
                [loop] for (int i = 0; i < list.z; i++)
                {
                    int texel = list.y * ROCK_SIDE + list.x + 2 * i;
                    float4 place = RockTexel(texel);
                    float4 rock = RockTexel(texel + 1);   // half widths across and along, strength, room
                    float2 from = within - place.xy;
                    float2 at = float2(dot(from, place.zw), dot(from, float2(-place.w, place.z)));
                    float2 reach = float2(at.x < 0.0 ? ROCK_REACH * rock.y : rock.y + (ROCK_TAIL + ROCK_REACH) * rock.x, ROCK_REACH * rock.x) * rock.w;
                    float near = rock.z * (1.0 - smoothstep(0.4, 1.0, length(at / reach)));
                    if (near <= 0.0) continue;

                    // The river may bend on its way from the boulder: measure along the chord. The slack water swings from side to side.
                    float2 along = normalize(place.zw + heading + 1e-4 * place.zw);
                    float2 across = float2(-along.y, along.x);
                    at = float2(dot(from, along), dot(from, across));
                    at.y -= rock.x * 0.28 * saturate(at.x / (4.0 * rock.x)) * sin(NA_WATER_TAU * drift.x / (5.0 * rock.x) + 7.0 * rock.y);
                    at.y += rock.x * uneven * saturate(at.x / (2.0 * rock.x) + 0.3);
                    float2 size = float2(at.x < 0.0 ? rock.y : rock.y + ROCK_TAIL * rock.x, rock.x);
                    float2 share = at / size;
                    float ring = max(length(share), 1e-3);     // 1 at the edge of the boulder and of its slack water
                    float beyond = max(ring - 1.0, 0.0);
                    float2 outward = normalize(share / size + 1e-5);
                    float before = saturate(-share.x / ring), behind = smoothstep(-0.25, 0.25, share.x);

                    float moved = at.y * (ring > 1.0 ? 1.0 / (ring * ring) : ring * ring);
                    result.aside += near * moved;
                    result.near = max(result.near, near);
                    result.slack = max(result.slack, near * behind * (1.0 - smoothstep(0.5, 1.15, ring)) * (1.0 - smoothstep(0.3, 1.0, share.x)));
                    // Water that was heading for the boulder breaks on it, slides off to both sides and keeps its foam for a while.
                    float strip = (at.y - moved) / (0.42 * rock.x);
                    float seam = exp(-strip * strip) * smoothstep(0.8, 1.05, ring) * (1.0 - smoothstep(0.1, 0.95, share.x));
                    result.foam = max(result.foam, near * seam * lerp(1.0 - smoothstep(0.1, 0.55, beyond), 1.0, behind));

                    float2 slope = outward * (before * (0.3 * fine * cos(NA_WATER_TAU * beyond * rock.y / 0.3) * exp(-1.2 * beyond) - 0.55 * exp(-2.5 * beyond)) + 0.22 * seam * behind);
                    float wave = (abs(at.y) - 0.9 * rock.x - 0.36 * at.x) / (0.22 * rock.x + 0.07 * max(at.x, 0.0));
                    slope += float2(-0.34, at.y < 0.0 ? -0.94 : 0.94) * ((-0.45 - 0.5 * uneven) * wave * exp(-wave * wave) * saturate(at.x / (0.6 * rock.x)));
                    result.slope += (along * slope.x + across * slope.y) * (near * pace);
                }
                return result;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float2 screenUV = GetNormalizedScreenSpaceUV(input.positionCS);
                float2 local = input.uv * NA_WATER_TILE;
                float t = _Time.y;
                float2 wind = input.wind;
                float2 force = WaterForce(_NAWind.y > 0.5 ? _NAWind.x : _WindStrength);

                // The view ray: down it to the water, then on to whatever is under the water.
                float3 toWater = input.positionWS - GetCameraPositionWS();
                float distance = length(toWater);
                float3 view = toWater / distance;
                bool river = input.current.z > 0.0;
                float peat = river ? 0.0 : saturate(input.flow.z);
                float still = river ? input.flow.w : 1.0;   // 1 = lake water, 0 = river
                float calm = river ? saturate(input.current.w) : 1.0;   // how far a river has taken on the look of the lake it is near
                // The river's own current. It runs faster and a little whiter while the land is wet.
                float2 clock = _NARiverFlow.w > 0.5 ? _NARiverFlow.xy : float2(t, 1.0);
                float speed = river ? length(input.current.xy) * clock.y : 0.0;
                float2 along = river ? normalize(input.current.xy + 1e-5) : wind;
                float white = river ? saturate(input.flow.z * _Rapids * (0.85 + 0.15 * clock.y)) * (1.0 - still) : 0.0;
                float2 drift = river ? WaterDrift(input.flow.x, input.flow.y, clock.x) : float2(0.0, 0.0);
                // Boulders part the current: the pattern it carries bends round them.
                Parting parting = (Parting)0;
                [branch] if (river && _Parting > 0.0 && distance < ROCK_FAR && input.normalWS.y > 0.8)
                {
                    parting = Part(local, drift, along, saturate(speed / 2.0) * (1.0 - still), 1.0 - smoothstep(12.0, 40.0, distance));
                    float amount = _Parting * (1.0 - smoothstep(0.7 * ROCK_FAR, ROCK_FAR, distance));
                    parting.aside *= amount;
                    parting.slope *= amount;
                    parting.slack *= amount;
                    parting.foam *= amount * saturate(speed / 2.0) * (1.0 - still);
                    parting.near *= amount;
                    drift.y -= parting.aside;
                }
                // White water does not begin or end in a line across the river.
                if (white > 0.0) white = saturate(white + 1.6 * white * (1.0 - white) * (0.8 * WaterNoise(local, 128, 787u) + 0.6 * WaterNoise(local, 256, 797u) + 0.5 * WaterNoise(drift, 512, 809u)));
                white *= 1.0 - 0.9 * parting.slack;
                float3 up = river ? normalize(input.normalWS) : float3(0.0, 1.0, 0.0);
                float mu = max(-dot(view, up), 0.02);
                float eyeDepth = LinearEyeDepth(input.positionWS, GetWorldToViewMatrix());
                float focal = 0.5 * _ScreenParams.y * abs(UNITY_MATRIX_P._m11);
                float pixel = distance / focal;
                float footprint = pixel / sqrt(mu);
                float path = max(0.0, SceneDepthAt(screenUV) - eyeDepth) * distance / eyeDepth;

                // Waves, calmer over the shallows. The baked map is smooth where the scene behind is not.
                float shelf = SAMPLE_TEXTURE2D(_DepthMap, sampler_DepthMap, input.uv).r * MAX_DEPTH;
                // The wind raises no waves on a river until it opens into a lake.
                float chop = _Chop * max(still, 0.6 * calm) * lerp(0.6, 1.0, saturate(shelf / 1.5)) * lerp(1.0, 0.12, peat);
                float2 heading = normalize(view.xz + 1e-5);
                WaterRipples waves = (WaterRipples)0;
                [branch] if (chop > 0.0) waves = WaterWaves(local, t, wind, force, chop, _WindSpeed, heading, pixel, mu);
                // A pixel's size in the pattern the river carries. Seen from low down it is much longer than it is wide, and lines thinner
                // than it would break up into dots.
                float2 grainX = ddx(input.flow.xy) * float2(NA_WATER_PACE, 1.0), grainY = ddy(input.flow.xy) * float2(NA_WATER_PACE, 1.0);
                float grain = max(footprint, max(length(grainX), length(grainY)));
                [branch] if (river)
                {
                    float strength = _RiverChop * (1.0 - still) * (1.0 + 0.8 * parting.near - 1.6 * parting.slack);
                    float3 current = WaterCurrent(drift, local, along, speed, white, grain) * float3(strength, strength, strength * strength);
                    waves.slope += along * current.x + float2(-along.y, along.x) * current.y;
                    waves.slope += parting.slope;
                    waves.variance += current.z + 0.5 * white * white * 0.02;
                }
                // Rocks and other objects: the water piles up in front of them, parts round them and closes in behind.
                float2 wake = float2(0.0, 0.0);
                // A river's upright banks are no rocks. Boulders beside them still break the water (parting).
                float banks = river ? smoothstep(-0.9, -0.4, abs(input.flow.y) - input.current.z) * (1.0 - 0.6 * white) : 0.0;
                float broken = 0.5 + 0.55 * WaterNoise(river ? drift : local - wind * (t * _WindSpeed * 0.3), 256, 821u) + 0.35 * WaterNoise(river ? drift : local, 512, 823u);
                [branch] if (_Wakes > 0.0 && distance < WAKE_FAR && up.y > 0.8)
                {
                    float pace = max(saturate(speed * (1.0 - still) / 2.5), 0.12 * lerp(1.0, force.y, calm));
                    float2 onward = still < 0.5 ? along : wind;
                    wake = Wake(input.positionWS, onward, pace, saturate(broken), 1.0 - saturate(2.0 * parting.near)) * (_Wakes * (1.0 - smoothstep(0.7 * WAKE_FAR, WAKE_FAR, distance)) * (1.0 - banks));
                    waves.slope += onward * (0.2 * wake.y) + WaterNoise3(river ? drift : local, 512, 827u).xy * (0.25 * wake.x);
                }
                // Rain: rings close by, and a fine roughness that dulls the reflection further out.
                waves.slope += WaterRainRings(input.positionWS.xz, _Time.y);
                waves.variance += 0.004 * saturate(_NAWeather.x);
                float3 normalWS = normalize(up + float3(-waves.slope.x, 0.0, -waves.slope.y));

                // Bend the picture under the water. Skip a neighbour that stands in front of the surface.
                float2 tilt = normalWS.xz - up.xz;
                float2 lean = float2(dot(tilt, UNITY_MATRIX_V._m00_m02), dot(tilt, UNITY_MATRIX_V._m10_m12));
                float2 bedUV = screenUV + lean * float2(1.0, _ProjectionParams.x) * _Refraction * min(70.0 / 1080.0 * _ScreenParams.y, 0.32 * focal * min(path, 5.0) / eyeDepth) / _ScreenParams.xy;
                float bedDepth = SceneDepthAt(bedUV);
                if (bedDepth > eyeDepth) path = (bedDepth - eyeDepth) * distance / eyeDepth;
                else bedUV = screenUV;
                float depth = path * mu - _Lap * still * (1.0 - peat) * saturate(0.5 - waves.height / 0.12);   // the waterline moves with the long waves
                // The ground meets the water in straight pieces a metre long. Its own small unevenness hides them.
                float uneven = 0.5 + 0.45 * WaterNoise(local, 512, 829u) + 0.35 * WaterNoise(local, 1024, 839u);
                depth -= SHORE_UNEVEN * saturate(uneven) * still * (1.0 - peat);
                clip(depth);

                Light sun = GetMainLight(TransformWorldToShadowCoord(input.positionWS), input.positionWS, half4(1.0, 1.0, 1.0, 1.0));
                half3 sunlight = sun.color * sun.shadowAttenuation;
                float sunUp = saturate(sun.direction.y);
                half3 ambient = EvaluateAmbientProbeSRGB(half3(0.0, 1.0, 0.0));
                half3 light = ambient + sunlight * sunUp;
                half3 glitter = half3(0.0, 0.0, 0.0);
                float rough2 = 2.0 * (waves.variance + 0.0006);
                float3 mirror = reflect(view, normalWS);
                mirror.y = abs(mirror.y) + 0.01;
                mirror = normalize(mirror);
                glitter += sunlight * exp(-0.5 * (1.0 - dot(mirror, sun.direction)) / rough2) / (16.0 * rough2);

            #if defined(_ADDITIONAL_LIGHTS) || USE_CLUSTER_LIGHT_LOOP
                InputData inputData = (InputData)0;
                inputData.positionWS = input.positionWS;
                inputData.normalizedScreenSpaceUV = screenUV;
                uint lightCount = GetAdditionalLightsCount();
                LIGHT_LOOP_BEGIN(lightCount)
                    Light lamp = GetAdditionalLight(lightIndex, input.positionWS);
                    half3 glow = lamp.color * lamp.distanceAttenuation;
                    light += glow * saturate(lamp.direction.y);
                    glitter += glow * exp(-0.5 * (1.0 - dot(mirror, lamp.direction)) / rough2) / (16.0 * rough2);
                LIGHT_LOOP_END
            #endif

                // Light from the water itself: the body colour, brighter through a crest that stands against the sun.
                float against = saturate(dot(view, sun.direction));
                against *= against;
                half3 body = lerp(_Scatter.rgb, _Peat.rgb, peat) * (light + 0.55 * smoothstep(0.02, 0.12, waves.height) * against * against * sunlight);

                // Bubbles under white water scatter light before it can sink: hardly any in shallow water, more the deeper it is.
                float fall = river ? smoothstep(0.95, 0.4, up.y) * (1.0 - still) : 0.0;
                // It bends over the lip as a clear sheet and breaks up on the way down, some strands long before others.
                float torn = fall > 0.0 ? smoothstep(0.35, 0.85, input.flow.z + 0.45 * WaterNoise(float2(0.12, 1.0) * drift, 512, 863u) + 0.2 * WaterNoise(drift, 640, 757u)) : 0.0;
                float2 rapids = float2(0.0, 0.0);
                [branch] if (white > 0.0) rapids = WaterRapids(drift, local, white, grain);
                float air = max(rapids.y, fall * torn);
                body = lerp(body, _FoamTint.rgb * float3(0.62, 0.8, 0.8) * light, 0.5 * air);

                // The bed: focused sunlight, then red lost first over the way down and back up.
                half3 bed = SceneColourAt(bedUV);
                if (_Caustics > 0.0 && depth < 8.0)
                {
                    float2 toBed = view.xz * path + sun.direction.xz * (depth / max(sun.direction.y, 0.3)) * 0.75;
                    float direct = _Caustics * lerp(saturate(0.4 + 0.4 * speed), min(force.y, 1.0), calm) * (1.0 - air) * (1.0 - 0.85 * saturate(2.5 * white)) * smoothstep(0.0, 0.28, sun.direction.y) * sunlight.g / max(light.g, 1e-3);
                    // A river's ripples carry their light along the bed with them.
                    float focus = 1.0;
                    [branch] if (calm > 0.0) focus = WaterCaustic(local + toBed, t, wind, _WindSpeed, depth, footprint);
                    [branch] if (calm < 1.0)
                    {
                        float2 carried = drift + float2(dot(toBed, along) * NA_WATER_PACE / max(speed / clock.y, 0.2), dot(toBed, float2(-along.y, along.x)));
                        focus = lerp(WaterCaustic(carried, 0.35 * clock.x, float2(1.0, 0.0), 1.0, depth, grain), focus, calm);
                    }
                    bed *= max(0.0, 1.0 + direct * (focus - 1.0));
                }
                half3 loss = _Absorption.rgb / (_Clarity * lerp(_RiverClarity, 1.0, max(calm, 0.8 * saturate(2.0 * white))));
                loss = lerp(loss, float3(1.1, 2.0, 3.6) * _PeatStain, peat);   // peat takes the blue out first
                half3 left = exp(-loss * (path + 0.54 * depth) - _Bubbles * air * path);
                half3 through = lerp(body, bed, left);

                // The mirror: the scene where the ray finds it, otherwise the sky or a reflection probe.
                float share = WaterMirror(saturate(-dot(normalWS, view)), waves.variance) * _Mirror;
                half3 reflected = GlossyEnvironmentReflection(mirror, input.positionWS, sqrt(sqrt(rough2)), 1.0h, screenUV);
                if (_SceneMirror > 0.0 && share > 0.02)
                {
                    // Where a pixel holds many small waves they mirror a tall band of the far shore: three rays instead of one.
                    float sigma = sqrt(waves.variance);
                    int rays = sigma > 0.015 ? 3 : 1;
                    half3 sky = reflected;
                    reflected = half3(0.0, 0.0, 0.0);
                    [loop] for (int i = 0; i < rays; i++)
                    {
                        float2 tilted = waves.slope + heading * (rays == 1 ? 0.0 : (float(i) - 1.0) * min(0.6 * sigma, 0.05));
                        float3 ray = reflect(view, normalize(up + float3(-tilted.x, 0.0, -tilted.y)));
                        ray.y = abs(ray.y) + 0.01;
                        float3 found = SceneMirror(input.positionWS, normalize(ray), distance);
                        half3 seen = sky;
                        if (found.z > 0.0) seen = lerp(sky, SceneColourAt(found.xy), found.z * _SceneMirror);
                        reflected += seen / float(rays);
                    }
                }
                half3 colour = lerp(through, reflected, share) + min(glitter * _Glint * share, 8.0);

                // Foam where the water thins out at the shore. It comes in with one small wave after another and dies away between them, more in
                // some places than in others, and is too thin to see from afar.
                float wash = 1.0 - smoothstep(0.0, _FoamReach * (0.7 + 0.6 * saturate(0.5 + waves.height / 0.12)), depth);
                float beat = 0.5 + 0.5 * sin(NA_WATER_TAU * (0.8 * depth / max(_FoamReach, 0.01) + 0.14 * t * _WindSpeed + 0.9 * WaterNoise(local, 32, 853u)));
                float stretch = smoothstep(-0.35, 0.45, WaterNoise(local - wind * (t * _WindSpeed * 0.1), 32, 857u) + 0.4 * WaterNoise(local, 128, 859u));
                wash *= lerp(1.0, 1.7 * (0.3 + 0.7 * beat) * (0.25 + 0.75 * stretch) * (1.0 - 0.7 * smoothstep(0.06, 0.4, footprint)), calm);
                // River water that stands against something upright does not thin out there.
                float3 under = input.positionWS + view * path;
                float3 facing = cross(ddy(under), ddx(under));
                float thin = river ? lerp(smoothstep(0.35, 0.75, abs(facing.y) / max(length(facing), 1e-9)), 1.0, calm) : 1.0;
                wash *= thin;
                wash *= _ShoreFoam * (1.0 - peat);
                float foam = 0.0;
                [branch] if (calm > 0.0) foam = calm * WaterFoam(local - waves.slope * 0.6 - wind * (t * _WindSpeed * 0.05), wash * lerp(0.4, 1.0, force.y), footprint, 3.0 * footprint);
                [branch] if (calm < 1.0) foam += (1.0 - calm) * WaterFoam(drift * float2(0.8, 1.0), wash * saturate(0.4 + 0.4 * speed) * (0.25 + 0.75 * saturate(2.0 * white)), footprint, 6.0 * footprint);
                foam = max(foam, WaterFoam(river ? drift * float2(0.8, 1.0) : local, saturate(wake.x * (0.1 + 0.8 * broken) + 0.1 * wake.y), footprint, 3.0 * footprint));
                [branch] if (parting.near > 0.0)
                {
                    // Long threads of foam show the way the water takes round a boulder.
                    float thread = WaterNoise(drift * float2(0.16, 1.0), 1024, 877u) + 0.5 * WaterNoise(drift * float2(0.3, 1.0), 2048, 881u);
                    float carried = saturate(parting.foam * (0.4 + 0.85 * broken));
                    foam = max(foam, max(WaterFoam(drift * float2(0.6, 1.0), carried, footprint, 4.0 * footprint), carried * smoothstep(-0.1, 0.55, thread + 0.5 * (carried - 0.6)) * (0.45 + 0.55 * saturate(WaterNoise(local, 1024, 907u) + 0.6))));
                    foam = max(foam, 0.5 * (parting.near - parting.slack) * saturate(speed / 2.5) * smoothstep(0.25, 0.7, thread) * saturate(broken) * (1.0 - smoothstep(0.05, 0.2, footprint)));
                }
                // A river ends at its own ragged edge, not where its mesh does: nothing past it hangs over lower ground.
                float side = 1.0, blend = 1.0 - still;
                if (river)
                {
                    float ragged = WaterNoise(drift, 256, 769u) + 0.6 * WaterNoise(local, 512, 773u);
                    float past = abs(input.flow.y) - input.current.z + (0.15 + 0.35 * white) * ragged;
                    side = 1.0 - smoothstep(0.1, 0.65, past);
                    blend = saturate(blend + 1.6 * still * (1.0 - still) * ragged);   // tongues of river water reach out into the lake
                    foam = max(foam, WaterFoam(local, white * (1.0 - still) * smoothstep(-0.9, 0.1, past) * saturate(0.55 + ragged) * lerp(0.3, 1.0, max(thin, white)), footprint, 6.0 * footprint));
                }
                [branch] if (white > 0.0)
                {
                    foam = max(foam, rapids.x);
                    // Steep water hangs in strands, darker between them, and frays at its sides.
                    float3 curtain = WaterCurtain(drift, footprint);
                    foam = lerp(foam, lerp(0.12, 1.0, torn) * curtain.x, fall);
                    light = lerp(light, ambient + sunlight * saturate(0.35 + 0.65 * dot(up, sun.direction)), fall) * lerp(1.0, curtain.y, max(fall * torn, 0.6 * white * (1.0 - fall)));
                    side = lerp(side, 1.0 - smoothstep(0.2, 0.55, abs(input.flow.y) - input.current.z + curtain.z - 0.16), fall);
                }
                colour = lerp(colour, _FoamTint.rgb * light, foam);

                colour = MixFog(colour, input.fogFactor);
                float alpha = smoothstep(0.0, max(min(0.08, 0.012 + footprint), 0.07 * still * (1.0 - peat)), depth);   // a lake thins out to nothing over its shore
                alpha = max(alpha, foam * still * smoothstep(0.0, 0.015, depth));
                return half4(colour, river ? alpha * side * blend : alpha);
            }
            ENDHLSL
        }
    }
}
