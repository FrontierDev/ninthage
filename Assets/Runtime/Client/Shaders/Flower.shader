Shader "Ninth Age/Flower"
{
    // Flowers and water plants of the Tree Studio: solid petals, hearts, stems and leaves in one draw. Colours are the material's; the mesh says
    // which part a face belongs to. Lighting is URP's own, as for the trees and the terrain. The heart can glow, and the petals with it.
    Properties
    {
        [Header(Leaves and stems)]
        _DarkColor("Deep shade", Color) = (0.173, 0.212, 0.118, 1)
        _MidColor("Middle", Color) = (0.243, 0.290, 0.141, 1)
        _LightColor("Light", Color) = (0.361, 0.400, 0.180, 1)
        _TipColor("Sunlit tips", Color) = (0.471, 0.486, 0.220, 1)
        _StemDarkColor("Stem, shaded", Color) = (0.227, 0.275, 0.149, 1)
        _StemLightColor("Stem, lit", Color) = (0.408, 0.455, 0.227, 1)
        [Header(Petals and heart)]
        _PetalFootColor("Petal foot", Color) = (0.808, 0.769, 0.588, 1)
        _PetalMidColor("Petal middle", Color) = (0.910, 0.886, 0.808, 1)
        _PetalTipColor("Petal tip", Color) = (0.965, 0.949, 0.902, 1)
        _Stripe("Stripe down the petals", Range(0, 1)) = 0
        _HeartDarkColor("Heart, foot", Color) = (0.690, 0.439, 0.094, 1)
        _HeartLightColor("Heart, top", Color) = (0.925, 0.729, 0.235, 1)
        [Header(Glow)]
        _GlowColor("Glow", Color) = (1, 0.8, 0.5, 1)
        _GlowStrength("Strength", Range(0, 4)) = 0
        _GlowSpread("Spread into the petals", Range(0, 1)) = 0
        [Header(Light and wind)]
        _Transmission("Light through petals", Range(0, 2)) = 1.2
        _WindAngle("Wind towards (degrees)", Range(0, 360)) = 60
        _WindStrength("Wind strength", Range(0, 1)) = 0.35
        [Toggle] _Current("Under water: the current moves it", Float) = 0
    }

    SubShader
    {
        Tags { "Queue" = "Geometry" "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Cull Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex TreeVertex
            #pragma fragment FlowerFragment
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _LIGHT_LAYERS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile_instancing
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"

            #include "Flower.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            half4 FlowerFragment(TreeVaryings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                FlowerFade(input);
                float3 normalWS = normalize(input.normalWS);
                float3 viewWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
                float part = round(input.uvCard.x), hash = input.fogHash.y;
                float3 albedo = TreeTint(hash) * FlowerAlbedo(part, input.uvCard.y, input.baked, FlowerPalette());

                float4 shadowCoord = TransformWorldToShadowCoord(input.positionWS + normalWS * 0.03);
                InputData inputData = (InputData)0;
                inputData.positionWS = input.positionWS;
                inputData.positionCS = input.positionCS;
                inputData.normalWS = normalWS;
                inputData.viewDirectionWS = viewWS;
                inputData.shadowCoord = shadowCoord;
                inputData.fogCoord = input.fogHash.x;
                inputData.bakedGI = SampleSH(inputData.normalWS);
                inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);
                inputData.shadowMask = half4(1.0h, 1.0h, 1.0h, 1.0h);
                // Wet leaves and petals shine; under the low cloud the sky light is the deck's.
                float4 wet = NAWeatherWet(input.positionWS, inputData.normalWS, 0.15, albedo, 0.15);
                albedo = wet.rgb;
                inputData.bakedGI *= (half)NAWeatherSkyLightScale(input.positionWS);

                half4 colour = UniversalFragmentPBR(inputData, albedo, 0.0h, half3(0.0h, 0.0h, 0.0h), (half)wet.a,
                    TreeLeafOcclusion(input.baked.r), half3(0.0h, 0.0h, 0.0h), 1.0h);

                Light sun = GetMainLight(shadowCoord);
                colour.rgb += albedo * sun.color * (sun.shadowAttenuation * _Transmission * TreeLeafTransmission(normalWS, viewWS, sun.direction, input.baked.r));
                colour.rgb += _GlowColor.rgb * (_GlowStrength * FlowerGlow(part, input.baked, _GlowSpread) * FlowerPulse(hash, _Time.y));
                colour.rgb = MixFog(colour.rgb, input.fogHash.x);
                return half4(colour.rgb, 1.0h);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            Cull Off
            ZWrite On
            ZTest LEqual
            ColorMask 0

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex FlowerShadowVertex
            #pragma fragment FlowerShadowFragment
            #pragma multi_compile_instancing
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW

            #include "Flower.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            float3 _LightDirection;
            float3 _LightPosition;

            TreeVaryings FlowerShadowVertex(TreeAttributes input)
            {
                TreeVaryings output = TreeVertex(input);
            #if _CASTING_PUNCTUAL_LIGHT_SHADOW
                float3 lightWS = normalize(_LightPosition - output.positionWS);
            #else
                float3 lightWS = _LightDirection;
            #endif
                output.positionCS = ApplyShadowClamping(TransformWorldToHClip(ApplyShadowBias(output.positionWS, output.normalWS, lightWS)));
                return output;
            }

            half4 FlowerShadowFragment(TreeVaryings input) : SV_Target
            {
                return 0;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            Cull Off
            ZWrite On
            ColorMask R

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex TreeVertex
            #pragma fragment FlowerDepthFragment
            #pragma multi_compile_instancing
            #pragma multi_compile _ LOD_FADE_CROSSFADE

            #include "Flower.hlsl"

            half FlowerDepthFragment(TreeVaryings input) : SV_Target
            {
                FlowerFade(input);
                return input.positionCS.z;
            }
            ENDHLSL
        }

        // Normals for screen-space ambient occlusion.
        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            Cull Off
            ZWrite On

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex TreeVertex
            #pragma fragment FlowerDepthNormalsFragment
            #pragma multi_compile_instancing
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #pragma multi_compile _ LOD_FADE_CROSSFADE

            #include "Flower.hlsl"

            half4 FlowerDepthNormalsFragment(TreeVaryings input) : SV_Target
            {
                FlowerFade(input);
                float3 normalWS = normalize(input.normalWS);
            #if defined(_GBUFFER_NORMALS_OCT)
                float2 octahedral = PackNormalOctQuadEncode(normalWS);
                return half4(PackFloat2To888(saturate(octahedral * 0.5 + 0.5)), 0.0h);
            #else
                return half4(NormalizeNormalPerPixel(normalWS), 0.0h);
            #endif
            }
            ENDHLSL
        }
    }

    Fallback "Hidden/Universal Render Pipeline/FallbackError"
}
