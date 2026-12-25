Shader "Ninth Age/Water"
{
    // Water surface baked per tile by TerrainTileWater (flat mesh, UV0 = tile-local 0..1) with that tile's depth map in _DepthMap
    // (R8, metres / 16). Depth colour, shore fade and foam use the map; waves are analytic in world space so tiles match.
    // No camera depth or opaque texture is read.
    Properties
    {
        [NoScaleOffset] _DepthMap("Depth Map (R, metres / 16)", 2D) = "black" {}
        _ShallowColour("Shallow Colour", Color) = (0.20, 0.62, 0.60, 1)
        _DeepColour("Deep Colour", Color) = (0.02, 0.17, 0.28, 1)
        _ShallowAlpha("Shallow Opacity", Range(0, 1)) = 0.45
        _DeepAlpha("Deep Opacity", Range(0, 1)) = 0.92
        _ColourDepth("Colour Depth (m)", Float) = 3
        _EdgeFade("Shore Fade Depth (m)", Float) = 0.15
        _FoamColour("Foam Colour", Color) = (1, 1, 1, 0.8)
        _FoamDepth("Foam Depth (m)", Float) = 0.5
        _WaveStrength("Wave Strength", Range(0, 2)) = 1
        _WaveSpeed("Wave Speed", Range(0, 3)) = 1
        _Smoothness("Smoothness", Range(0, 1)) = 0.9
        _SpecularStrength("Specular Strength", Range(0, 4)) = 1.5
        _ReflectionStrength("Reflection Strength", Range(0, 1)) = 1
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

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            // Keyword lines copied from URP 6000.3 (17.3) Lit.shader ForwardLit; _FORWARD_PLUS is deprecated there in favour of _CLUSTER_LIGHT_LOOP.
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BOX_PROJECTION
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_ATLAS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ REFLECTION_PROBE_ROTATION
            #pragma multi_compile_fog

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            #define MAX_DEPTH 16.0   // must equal TerrainTileWater.MAX_DEPTH

            TEXTURE2D(_DepthMap);
            SAMPLER(sampler_DepthMap);

            CBUFFER_START(UnityPerMaterial)
                half4 _ShallowColour;
                half4 _DeepColour;
                half4 _FoamColour;
                half _ShallowAlpha;
                half _DeepAlpha;
                float _ColourDepth;
                float _EdgeFade;
                float _FoamDepth;
                half _WaveStrength;
                half _WaveSpeed;
                half _Smoothness;
                half _SpecularStrength;
                half _ReflectionStrength;
            CBUFFER_END

            // Four directional sine waves: direction, wavelength (m), amplitude (m).
            static const float2 WAVE_DIR[4] = { float2(1.0, 0.2), float2(-0.5, 1.0), float2(0.8, -0.9), float2(-1.0, -0.4) };
            static const float WAVE_LENGTH[4] = { 23.0, 11.0, 5.3, 2.7 };
            static const float WAVE_AMPLITUDE[4] = { 0.18, 0.12, 0.05, 0.02 };

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float2 uv : TEXCOORD1;
                half fogCoord : TEXCOORD2;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
                output.positionCS = TransformWorldToHClip(output.positionWS);
                output.uv = input.uv;
                output.fogCoord = ComputeFogFactor(output.positionCS.z);
                return output;
            }

            // Slope of the summed waves (d height / d world x, d height / d world z).
            float2 WaveSlope(float2 p, float t)
            {
                float2 slope = 0;
                [unroll] for (int i = 0; i < 4; i++)
                {
                    float k = 6.2831853 / WAVE_LENGTH[i];
                    float2 d = normalize(WAVE_DIR[i]);
                    float phase = k * dot(d, p) + sqrt(9.81 * k) * t * _WaveSpeed;
                    slope += d * (WAVE_AMPLITUDE[i] * k * cos(phase));
                }
                return slope * _WaveStrength;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float depth = SAMPLE_TEXTURE2D(_DepthMap, sampler_DepthMap, input.uv).r * MAX_DEPTH;
                float t = _Time.y;

                // Calmer in the shallows.
                float2 slope = WaveSlope(input.positionWS.xz, t) * lerp(0.35, 1.0, saturate(depth / 1.5));
                half3 normalWS = normalize(half3(-slope.x, 1.0, -slope.y));
                half3 viewDir = GetWorldSpaceNormalizeViewDir(input.positionWS);
                float2 screenUV = GetNormalizedScreenSpaceUV(input.positionCS);

                float4 shadowCoord = TransformWorldToShadowCoord(input.positionWS);
                Light mainLight = GetMainLight(shadowCoord);
                half3 mainRadiance = mainLight.color * mainLight.shadowAttenuation;

                half deepness = 1.0 - exp(-depth / max(_ColourDepth, 0.01));
                half3 bodyColour = lerp(_ShallowColour.rgb, _DeepColour.rgb, deepness);
                half3 ambient = EvaluateAmbientProbeSRGB(normalWS);   // fully per pixel; needs no EVALUATE_SH keyword
                half3 lit = ambient + mainRadiance * (saturate(dot(normalWS, mainLight.direction)) * 0.5 + 0.25);

                half shininess = exp2(10.0 * _Smoothness + 1.0);
                half3 halfDir = normalize(mainLight.direction + viewDir);
                half3 specular = mainRadiance * pow(saturate(dot(normalWS, halfDir)), shininess) * _SpecularStrength;

            #if defined(_ADDITIONAL_LIGHTS) || USE_CLUSTER_LIGHT_LOOP
                InputData inputData = (InputData)0;
                inputData.positionWS = input.positionWS;
                inputData.normalizedScreenSpaceUV = screenUV;
                uint lightCount = GetAdditionalLightsCount();
                LIGHT_LOOP_BEGIN(lightCount)
                    Light light = GetAdditionalLight(lightIndex, input.positionWS);
                    half3 radiance = light.color * light.distanceAttenuation;
                    lit += radiance * (saturate(dot(normalWS, light.direction)) * 0.5 + 0.25);
                    half3 h = normalize(light.direction + viewDir);
                    specular += radiance * pow(saturate(dot(normalWS, h)), shininess) * _SpecularStrength;
                LIGHT_LOOP_END
            #endif

                half3 colour = bodyColour * lit;

                half3 reflectDir = reflect(-viewDir, normalWS);
                half3 environment = GlossyEnvironmentReflection(reflectDir, input.positionWS, 1.0h - _Smoothness, 1.0h, screenUV);
                half fresnel = lerp(0.02h, 1.0h, pow(1.0h - saturate(dot(normalWS, viewDir)), 5.0h)) * _ReflectionStrength;
                colour = lerp(colour, environment, fresnel) + specular;

                // Foam on the shallows, broken up by a slow world-space pattern.
                float pattern = 0.5 + 0.5 * sin(input.positionWS.x * 1.7 + t * 0.8) * sin(input.positionWS.z * 1.3 - t * 0.6);
                half foam = saturate((1.0 - smoothstep(0.0, max(_FoamDepth, 0.01), depth)) * (0.4 + 0.6 * pattern)) * _FoamColour.a;
                colour = lerp(colour, _FoamColour.rgb * lit, foam);

                half edge = saturate(depth / max(_EdgeFade, 0.001));
                half alpha = saturate(lerp(_ShallowAlpha, _DeepAlpha, deepness) + fresnel * 0.5);
                alpha = max(alpha, foam) * edge;

                colour = MixFog(colour, input.fogCoord);
                return half4(colour, alpha);
            }
            ENDHLSL
        }
    }
}
