Shader "Ninth Age/Structure"
{
    // Buildings from the Tree Studio. The meshes are block-outs; StructureSurface.hlsl draws their stone, plaster, planks, logs, roofs and
    // trim. The stone is the local rock of the terrain unless a palette rock is named (_StoneMaterial). Which layer a face is, and the
    // size of its stones or boards, is in the mesh (UV1); see the contract at the top of StructureSurface.hlsl.
    // Like rocks, do not batch these statically: the middle of the object is where the local rock is looked up.
    Properties
    {
        [NoScaleOffset] _RockRelief("Relief pictures (unused, for the include)", 2DArray) = "" {}
        _StoneMaterial("Stone: palette id, -1 = the local rock", Float) = -1
        _GroundMaterial("Ground at the foot: palette id, -1 = the one under the middle", Float) = -1
        _Plaster("Plaster", Color) = (0.83, 0.78, 0.66, 1)
        _WoodLight("Wood, light", Color) = (0.52, 0.37, 0.22, 1)
        _WoodDark("Wood, dark", Color) = (0.25, 0.17, 0.10, 1)
        _RoofA("Roof, colour A", Color) = (0.55, 0.30, 0.22, 1)
        _RoofB("Roof, colour B", Color) = (0.42, 0.22, 0.17, 1)
        _Trim("Trim (gold)", Color) = (0.78, 0.58, 0.22, 1)
        _Glow("Window light", Color) = (1.0, 0.62, 0.24, 1)
        _GlowStrength("Window light strength", Range(0, 4)) = 1.2
        _Age("Age", Range(0, 1)) = 0.2
        _Moss("Moss", Range(0, 1)) = 0.2
        _Relief("Relief depth, metres", Range(0.01, 0.12)) = 0.05
        // Read by URP's shadow and depth passes; never shown.
        [HideInInspector] _BaseMap("Base Map", 2D) = "white" {}
        [HideInInspector] _BaseColor("Base Colour", Color) = (1, 1, 1, 1)
        [HideInInspector] _Cutoff("Alpha Cutoff", Range(0, 1)) = 0.5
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
            #pragma vertex StructureVertex
            #pragma fragment StructureFragment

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

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #if defined(LOD_FADE_CROSSFADE)
                #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/LODCrossFade.hlsl"
            #endif
            #define NA_ARRAY_MESH
            #include "TerrainArraySurface.hlsl"
            #include "RockSurface.hlsl"
            #include "StructureSurface.hlsl"

            half4 StructureFragment(StructureVaryings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
            #if defined(LOD_FADE_CROSSFADE)
                LODFadeCrossFade(input.positionCS);
            #endif
                half3 emission;
                NATerrainArraySurface surface = NAStructureSurface(input, _MainLightPosition.xyz, emission);

                InputData inputData = (InputData)0;
                inputData.positionWS = input.positionWS;
                inputData.positionCS = input.positionCS;
                inputData.normalWS = surface.normalWS;
                inputData.viewDirectionWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
                inputData.shadowCoord = TransformWorldToShadowCoord(input.positionWS);
                inputData.fogCoord = input.fogFactor;
                inputData.bakedGI = SampleSH(surface.normalWS);
                inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);
                inputData.shadowMask = half4(1.0h, 1.0h, 1.0h, 1.0h);
                // Rain darkens and glosses it; under the low cloud the sky light is the deck's.
                float4 wet = NAWeatherWet(input.positionWS, surface.normalWS, 0.4, surface.albedo, surface.smoothness);
                surface.albedo = (half3)wet.rgb;
                surface.smoothness = (half)wet.a;
                inputData.bakedGI *= (half)NAWeatherSkyLightScale(input.positionWS);

                half4 colour = UniversalFragmentPBR(inputData, surface.albedo, surface.metallic, half3(0.0h, 0.0h, 0.0h),
                    surface.smoothness, surface.occlusion, emission, 1.0h);
                colour.rgb = MixFog(colour.rgb, input.fogFactor);
                return half4(colour.rgb, 1.0h);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }

            ZWrite On
            ZTest LEqual
            ColorMask 0
            Cull Back

            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex ShadowPassVertex
            #pragma fragment ShadowPassFragment
            #pragma multi_compile_instancing
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #pragma multi_compile _ LOD_FADE_CROSSFADE

            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/ShadowCasterPass.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }

            ZWrite On
            ColorMask R
            Cull Back

            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex DepthOnlyVertex
            #pragma fragment DepthOnlyFragment
            #pragma multi_compile_instancing
            #pragma multi_compile _ LOD_FADE_CROSSFADE

            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/DepthOnlyPass.hlsl"
            ENDHLSL
        }

        // Geometric normals to _CameraNormalsTexture, so SSAO darkens the corners between walls and roofs.
        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }

            ZWrite On
            Cull Back

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex StructureDepthNormalsVertex
            #pragma fragment StructureDepthNormalsFragment
            #pragma multi_compile_instancing
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #pragma multi_compile _ LOD_FADE_CROSSFADE

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #if defined(LOD_FADE_CROSSFADE)
                #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/LODCrossFade.hlsl"
            #endif

            struct StructureDepthAttributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct StructureDepthVaryings
            {
                float4 positionCS : SV_POSITION;
                float3 normalWS : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            StructureDepthVaryings StructureDepthNormalsVertex(StructureDepthAttributes input)
            {
                StructureDepthVaryings output = (StructureDepthVaryings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                return output;
            }

            half4 StructureDepthNormalsFragment(StructureDepthVaryings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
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

        // Albedo and normal for the far impostor bake (FarObjectsBake), drawn only by the bake. The bake clears the tile maps, so the
        // building wears the palette rock named on its material.
        Pass
        {
            Name "FarCapture"
            Tags { "LightMode" = "FarCapture" }
            Cull Back
            ZWrite On

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex StructureVertex
            #pragma fragment StructureFarCaptureFragment

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #define NA_ARRAY_MESH
            #include "TerrainArraySurface.hlsl"
            #include "RockSurface.hlsl"
            #include "StructureSurface.hlsl"

            void StructureFarCaptureFragment(StructureVaryings input, out half4 albedo : SV_Target0, out half4 normal : SV_Target1)
            {
                // Sun straight above, so the relief's own shadows don't fall one way in every view.
                half3 emission;
                NATerrainArraySurface surface = NAStructureSurface(input, float3(0.0, 1.0, 0.0), emission);
                albedo = half4(surface.albedo * sqrt(saturate(surface.occlusion)) + emission * 0.5h, 1.0h);
                normal = half4(normalize(surface.normalWS) * 0.5 + 0.5, 1.0h);
            }
            ENDHLSL
        }
    }

    Fallback "Hidden/Universal Render Pipeline/FallbackError"
}
