Shader "Ninth Age/Atmospheric Perspective"
{
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            Name "AtmosphericOpaque"
            ZTest Always
            ZWrite Off
            Cull Off
            Blend One OneMinusSrcAlpha
            ColorMask RGB

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment FragAtmosphericOpaque
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
            #include "AtmosphericPerspective.hlsl"

            TEXTURE2D(_NinthAgeAtmosphericDepth);
            float4 _NinthAgeAtmosphericSize;

            float4 FragAtmosphericOpaque(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                uint2 pixel = min((uint2)input.positionCS.xy,
                    (uint2)_NinthAgeAtmosphericSize.xy-1u);
                float raw = LOAD_TEXTURE2D(_NinthAgeAtmosphericDepth,pixel).r;
                // Skip the cleared depth value, not a broad far-plane epsilon.
            #if UNITY_REVERSED_Z
                if (raw <= 0.0) return 0.0;
                float ndcDepth = raw;
            #else
                if (raw >= 1.0) return 0.0;
                float ndcDepth = lerp(UNITY_NEAR_CLIP_VALUE,1.0,raw);
            #endif
                float2 uv = ((float2)pixel+0.5)*_NinthAgeAtmosphericSize.zw;
                float3 target = ComputeWorldSpacePosition(uv,ndcDepth,UNITY_MATRIX_I_VP);
                float transmission;
                float3 atmosphere;
                NinthAgeAtmosphericPerspective(GetCameraPositionWS(),target,
                    transmission,atmosphere);
                float opacity = 1.0-transmission;
                return float4(atmosphere*opacity,opacity);
            }
            ENDHLSL
        }

        // Sun shafts (SunShafts.hlsl). 1: the terrain's sun horizon over the ground height map, 256 x 256.
        Pass
        {
            Name "SunShaftsHorizon"
            ZTest Always
            ZWrite Off
            Cull Off
            Blend Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment FragHorizon
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
            #include "AtmosphericPerspective.hlsl"
            #include "SunShafts.hlsl"

            float4 FragHorizon(Varyings input) : SV_Target
            {
                float2 uv = input.positionCS.xy / NA_SHAFT_HORIZON_SIZE;
                return NASunShaftHorizonAt(uv, GetMainLight().direction).xxxx;
            }
            ENDHLSL
        }

        // 2: the shafts traced at half resolution: rgb light, a the distance traced.
        Pass
        {
            Name "SunShaftsTrace"
            ZTest Always
            ZWrite Off
            Cull Off
            Blend Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment FragTrace
            #pragma multi_compile_fragment _ _LIGHT_COOKIES
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
            #include "AtmosphericPerspective.hlsl"
            #include "SunShafts.hlsl"

            TEXTURE2D(_NinthAgeAtmosphericDepth);
            float4 _NinthAgeAtmosphericSize;   // full resolution: width, height, 1/width, 1/height

            float4 FragTrace(Varyings input) : SV_Target
            {
                uint2 halfPixel = (uint2)input.positionCS.xy;
                uint2 pixel = min(halfPixel * 2u, (uint2)_NinthAgeAtmosphericSize.xy - 1u);
                float raw = LOAD_TEXTURE2D(_NinthAgeAtmosphericDepth, pixel).r;
            #if UNITY_REVERSED_Z
                bool sky = raw <= 0.0;
                float ndcDepth = sky ? 1e-6 : raw;
            #else
                bool sky = raw >= 1.0;
                float ndcDepth = lerp(UNITY_NEAR_CLIP_VALUE, 1.0, sky ? 1.0 - 1e-6 : raw);
            #endif
                float2 uv = ((float2)pixel + 0.5) * _NinthAgeAtmosphericSize.zw;
                float3 target = ComputeWorldSpacePosition(uv, ndcDepth, UNITY_MATRIX_I_VP);
                return NASunShaftTrace(GetCameraPositionWS(), target, sky, (float2)halfPixel);
            }
            ENDHLSL
        }

        // 3: the sun's rays at half resolution: bright sky and cloud near the sun, streaked towards the camera.
        Pass
        {
            Name "SunShaftsRays"
            ZTest Always
            ZWrite Off
            Cull Off
            Blend Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment FragRays
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
            #include "AtmosphericPerspective.hlsl"
            #include "SunShafts.hlsl"

            TEXTURE2D(_NinthAgeAtmosphericDepth);
            TEXTURE2D(_NASunShaftScene);
            float4 _NinthAgeAtmosphericSize;
            float4 _NASunShaftLightSize;

            // Only open sky and cloud (no depth written) gives off rays: anything nearer blocks them.
            float RaySource(float2 uv)
            {
                if (any(uv < 0.0) || any(uv > 1.0))
                    return 0.0;
                uint2 pixel = min((uint2)(uv * _NinthAgeAtmosphericSize.xy), (uint2)_NinthAgeAtmosphericSize.xy - 1u);
                float raw = LOAD_TEXTURE2D(_NinthAgeAtmosphericDepth, pixel).r;
            #if UNITY_REVERSED_Z
                if (raw > 0.0)
                    return 0.0;
            #else
                if (raw < 1.0)
                    return 0.0;
            #endif
                return dot(LOAD_TEXTURE2D(_NASunShaftScene, pixel).rgb, float3(0.2126, 0.7152, 0.0722));
            }

            float4 FragRays(Varyings input) : SV_Target
            {
                if (_NASunRays.w < 0.5 || _NASunRays.x <= 0.0)
                    return 0.0;
                Light sun = GetMainLight();
                float2 sunUV;
                if (sun.direction.y < -0.05 || !NASunScreenUV(sun.direction, sunUV))
                    return 0.0;
                float2 halfPixel = floor(input.positionCS.xy);
                float2 uv = (halfPixel + 0.5) * _NASunShaftLightSize.zw;
                float aspect = _NinthAgeAtmosphericSize.x * _NinthAgeAtmosphericSize.w;
                float radius = max(_NASunRays.y, 0.01);
                float decay = saturate(_NASunRays.z);
                float jitter = NAShaftNoise(halfPixel);
                float2 toSun = sunUV - uv;
                float sum = 0.0;
                float fade = 1.0;
                [loop] for (int i = 0; i < NA_RAY_STEPS; i++)
                {
                    float2 s = uv + toSun * ((i + jitter) / NA_RAY_STEPS * 0.85);
                    float2 fromSun = (s - sunUV) * float2(aspect, 1.0);
                    sum += RaySource(s) * exp(-dot(fromSun, fromSun) / (radius * radius)) * fade;
                    fade *= decay;
                }
                float3 tint = sun.color / max(max(sun.color.r, max(sun.color.g, sun.color.b)), 1e-4);
                // Fades in as the sun clears the horizon.
                float rise = smoothstep(-0.05, 0.03, sun.direction.y);
                return float4(tint * (sum / NA_RAY_STEPS * _NASunRays.x * rise), 1.0);
            }
            ENDHLSL
        }

        // 4: added to the picture at full resolution: shafts + rays, smoothed over
        // 4 x 4 half-resolution texels that lie at about the same depth, so the effect stops cleanly at edges and the
        // traces' dither pattern is blurred away.
        Pass
        {
            Name "SunShaftsComposite"
            ZTest Always
            ZWrite Off
            Cull Off
            Blend One One
            ColorMask RGB

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment FragComposite
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

            TEXTURE2D(_NinthAgeAtmosphericDepth);
            float4 _NinthAgeAtmosphericSize;
            TEXTURE2D(_NASunShaftLight);
            TEXTURE2D(_NASunRayLight);
            float4 _NASunShaftLightSize;       // half resolution: width, height, 1/width, 1/height
            float4 _NASunShaftParts;           // x 1 when the shafts were traced, y 1 when the rays were

            float EyeDepthAt(uint2 pixel)
            {
                pixel = min(pixel, (uint2)_NinthAgeAtmosphericSize.xy - 1u);
                return max(LinearEyeDepth(LOAD_TEXTURE2D(_NinthAgeAtmosphericDepth, pixel).r, _ZBufferParams), 1e-3);
            }

            float4 FragComposite(Varyings input) : SV_Target
            {
                uint2 pixel = (uint2)input.positionCS.xy;
                float here = log2(EyeDepthAt(pixel));
                int2 centre = (int2)floor(((float2)pixel + 0.5) * 0.5 - 0.5);
                int2 last = (int2)_NASunShaftLightSize.xy - 1;
                float3 shaft = 0.0;
                float3 rays = 0.0;
                float weights = 0.0;
                [unroll] for (int y = -1; y <= 2; y++)
                [unroll] for (int x = -1; x <= 2; x++)
                {
                    int2 tap = clamp(centre + int2(x, y), 0, last);
                    float2 offset = (float2)tap + 0.5 - ((float2)pixel + 0.5) * 0.5;
                    float there = log2(EyeDepthAt((uint2)tap * 2u));
                    float w = exp(-0.6 * dot(offset, offset)) * exp(-8.0 * abs(there - here));
                    if (_NASunShaftParts.x > 0.5)
                        shaft += LOAD_TEXTURE2D(_NASunShaftLight, tap).rgb * w;
                    if (_NASunShaftParts.y > 0.5)
                        rays += LOAD_TEXTURE2D(_NASunRayLight, tap).rgb * w;
                    weights += w;
                }
                float scale = weights > 1e-6 ? 1.0 / weights : 0.0;
                return float4((shaft + rays) * scale, 0.0);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
