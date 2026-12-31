Shader "Ninth Age/Tree Bark"
{
    // Trunks and limbs of the Tree Studio's trees: one shared bark texture between two colours, lit like the terrain.
    // It has no shadow pass: each tree's hidden shadow mesh casts for the whole tree.
    Properties
    {
        [NoScaleOffset] _BarkMap("Bark (R tone, GB normal, A occlusion)", 2D) = "grey" {}
        _DarkColor("Cracks", Color) = (0.196, 0.165, 0.141, 1)
        _LightColor("Plates", Color) = (0.478, 0.416, 0.353, 1)
        _GlowColor("Glow", Color) = (1, 1, 1, 1)
        _GlowStrength("Glow strength in the cracks", Range(0, 4)) = 0
        _WindAngle("Wind towards (degrees)", Range(0, 360)) = 60
        _WindStrength("Wind strength", Range(0, 1)) = 0.35
    }

    SubShader
    {
        Tags { "Queue" = "Geometry" "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Cull Back

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex TreeVertex
            #pragma fragment TreeBarkFragment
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

            #include "TreeBark.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            half4 TreeBarkFragment(TreeVaryings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
            #if defined(LOD_FADE_CROSSFADE)
                LODFadeCrossFade(input.positionCS);
            #endif
                float4 bark = SAMPLE_TEXTURE2D(_BarkMap, sampler_BarkMap, input.uvCard.xy);
                float3 meshNormalWS = normalize(input.normalWS);
                float3 normalWS = TreeBarkNormal(meshNormalWS, bark.gb, ddx(input.positionWS), ddy(input.positionWS), ddx(input.uvCard.xy), ddy(input.uvCard.xy));
                float3 viewWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
                float3 albedo = lerp(_DarkColor.rgb, _LightColor.rgb, saturate(bark.r + (input.baked.a - 0.5) * 0.12)) * lerp(0.6, 1.0, input.baked.r);

                InputData inputData = (InputData)0;
                inputData.positionWS = input.positionWS;
                inputData.positionCS = input.positionCS;
                inputData.normalWS = normalWS;
                inputData.viewDirectionWS = viewWS;
                inputData.shadowCoord = TransformWorldToShadowCoord(input.positionWS + meshNormalWS * 0.05);
                inputData.fogCoord = input.fogHash.x;
                inputData.bakedGI = SampleSH(inputData.normalWS);
                inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);
                inputData.shadowMask = half4(1.0h, 1.0h, 1.0h, 1.0h);
                // Rain darkens and glosses the bark; under the low cloud the sky light is the deck's.
                float4 wet = NAWeatherWet(input.positionWS, inputData.normalWS, 0.7, albedo, 0.12);
                albedo = wet.rgb;
                inputData.bakedGI *= (half)NAWeatherSkyLightScale(input.positionWS);

                half4 colour = UniversalFragmentPBR(inputData, albedo, 0.0h, half3(0.0h, 0.0h, 0.0h), (half)wet.a,
                    bark.a * input.baked.r, half3(0.0h, 0.0h, 0.0h), 1.0h);
                colour.rgb += TreeBarkGlow(bark.r, _GlowColor.rgb, _GlowStrength, input.fogHash.y, _Time.y);
                colour.rgb = MixFog(colour.rgb, input.fogHash.x);
                return half4(colour.rgb, 1.0h);
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            Cull Back
            ZWrite On
            ColorMask R

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex TreeVertex
            #pragma fragment TreeDepthFragment
            #pragma multi_compile_instancing
            #pragma multi_compile _ LOD_FADE_CROSSFADE

            #include "TreeBark.hlsl"

            half TreeDepthFragment(TreeVaryings input) : SV_Target
            {
            #if defined(LOD_FADE_CROSSFADE)
                LODFadeCrossFade(input.positionCS);
            #endif
                return input.positionCS.z;
            }
            ENDHLSL
        }

        // Normals for screen-space ambient occlusion.
        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            Cull Back
            ZWrite On

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex TreeVertex
            #pragma fragment TreeDepthNormalsFragment
            #pragma multi_compile_instancing
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #pragma multi_compile _ LOD_FADE_CROSSFADE

            #include "TreeBark.hlsl"

            half4 TreeDepthNormalsFragment(TreeVaryings input) : SV_Target
            {
            #if defined(LOD_FADE_CROSSFADE)
                LODFadeCrossFade(input.positionCS);
            #endif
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

        // Albedo and normal for the far impostor bake (FarObjectsBake), drawn only by the bake, never by a camera.
        Pass
        {
            Name "FarCapture"
            Tags { "LightMode" = "FarCapture" }
            Cull Back
            ZWrite On

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex TreeVertex
            #pragma fragment TreeFarCaptureFragment
            #define NA_FAR_CAPTURE

            #include "TreeBark.hlsl"

            void TreeFarCaptureFragment(TreeVaryings input, out half4 albedo : SV_Target0, out half4 normal : SV_Target1)
            {
                float4 bark = SAMPLE_TEXTURE2D(_BarkMap, sampler_BarkMap, input.uvCard.xy);
                float3 meshNormalWS = normalize(input.normalWS);
                float3 normalWS = TreeBarkNormal(meshNormalWS, bark.gb, ddx(input.positionWS), ddy(input.positionWS), ddx(input.uvCard.xy), ddy(input.uvCard.xy));
                float3 colour = lerp(_DarkColor.rgb, _LightColor.rgb, saturate(bark.r + (input.baked.a - 0.5) * 0.12)) * lerp(0.6, 1.0, input.baked.r);
                albedo = half4(colour * sqrt(saturate(bark.a * input.baked.r)), 1.0h);
                normal = half4(normalWS * 0.5 + 0.5, 1.0h);
            }
            ENDHLSL
        }
    }

    Fallback "Hidden/Universal Render Pipeline/FallbackError"
}
