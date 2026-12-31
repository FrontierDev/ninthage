Shader "Ninth Age/Tree Foliage"
{
    // Leaves of the Tree Studio's trees: masked cards over dark solid cores. Colour comes from four palette colours picked by the
    // light data baked in the mesh; lighting is URP's own, the same as the terrain's, so trees match the ground they stand on.
    // The hidden shadow mesh of each tree uses this material too, and is the only part that casts a shadow.
    Properties
    {
        [NoScaleOffset] _LeafMask("Leaf mask (R coverage, G tone)", 2D) = "white" {}
        _DarkColor("Deep shade", Color) = (0.173, 0.204, 0.118, 1)
        _MidColor("Middle", Color) = (0.227, 0.259, 0.125, 1)
        _LightColor("Light", Color) = (0.361, 0.384, 0.165, 1)
        _TipColor("Sunlit tips", Color) = (0.494, 0.486, 0.204, 1)
        _Cutoff("Mask cutoff", Range(0.1, 0.9)) = 0.42
        _Transmission("Light through leaves", Range(0, 2)) = 0.8
        _GlowColor("Glow", Color) = (1, 1, 1, 1)
        _GlowStrength("Glow strength of fruit and crystals", Range(0, 4)) = 0
        _WindAngle("Wind towards (degrees)", Range(0, 360)) = 60
        _WindStrength("Wind strength", Range(0, 1)) = 0.35
    }

    SubShader
    {
        Tags { "Queue" = "AlphaTest" "RenderType" = "TransparentCutout" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Cull Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex TreeVertex
            #pragma fragment TreeFoliageFragment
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

            #include "TreeFoliage.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            half4 TreeFoliageFragment(TreeVaryings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float leafTone = TreeCutLeaves(input);
                float3 normalWS = normalize(input.normalWS);
                float3 viewWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
                float3 tint = TreeTint(input.fogHash.y);
                float3 albedo = tint * TreeLeafAlbedo(input.baked.r, input.baked.a, leafTone, _DarkColor.rgb, _MidColor.rgb, _LightColor.rgb, _TipColor.rgb);

                // Shadows are read a little outside the leaves, because the shadow mesh lies among them.
                float4 shadowCoord = TransformWorldToShadowCoord(input.positionWS + normalWS * 0.45);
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
                float4 wet = NAWeatherWet(input.positionWS, inputData.normalWS, 0.15, albedo, 0.12);
                albedo = wet.rgb;
                inputData.bakedGI *= (half)NAWeatherSkyLightScale(input.positionWS);

                half4 colour = UniversalFragmentPBR(inputData, albedo, 0.0h, half3(0.0h, 0.0h, 0.0h), (half)wet.a,
                    TreeLeafOcclusion(input.baked.r), half3(0.0h, 0.0h, 0.0h), 1.0h);

                Light sun = GetMainLight(shadowCoord);
                colour.rgb += albedo * sun.color * (sun.shadowAttenuation * _Transmission * TreeLeafTransmission(normalWS, viewWS, sun.direction, input.baked.r));
                colour.rgb += TreeGlow(input.uvCard.z, _GlowColor.rgb, _GlowStrength, input.fogHash.y, _Time.y);
                colour.rgb = MixFog(colour.rgb, input.fogHash.x);
                return half4(colour.rgb, 1.0h);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            Cull Back
            ZWrite On
            ZTest LEqual
            ColorMask 0

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex TreeShadowVertex
            #pragma fragment TreeShadowFragment
            #pragma multi_compile_instancing
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW

            #include "TreeFoliage.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            float3 _LightDirection;
            float3 _LightPosition;

            TreeVaryings TreeShadowVertex(TreeAttributes input)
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

            half4 TreeShadowFragment(TreeVaryings input) : SV_Target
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
            #pragma fragment TreeDepthFragment
            #pragma multi_compile_instancing
            #pragma multi_compile _ LOD_FADE_CROSSFADE

            #include "TreeFoliage.hlsl"

            half TreeDepthFragment(TreeVaryings input) : SV_Target
            {
                TreeCutLeaves(input);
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
            #pragma fragment TreeDepthNormalsFragment
            #pragma multi_compile_instancing
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #pragma multi_compile _ LOD_FADE_CROSSFADE

            #include "TreeFoliage.hlsl"

            half4 TreeDepthNormalsFragment(TreeVaryings input) : SV_Target
            {
                TreeCutLeaves(input);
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
            Cull Off
            ZWrite On

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex TreeVertex
            #pragma fragment TreeFarCaptureFragment
            #define NA_FAR_CAPTURE

            #include "TreeFoliage.hlsl"

            void TreeFarCaptureFragment(TreeVaryings input, out half4 albedo : SV_Target0, out half4 normal : SV_Target1)
            {
                float leafTone = TreeCutLeaves(input);
                float3 normalWS = normalize(input.normalWS);
                float3 colour = TreeTint(input.fogHash.y) * TreeLeafAlbedo(input.baked.r, input.baked.a, leafTone, _DarkColor.rgb, _MidColor.rgb, _LightColor.rgb, _TipColor.rgb);
                // The impostor has no ambient occlusion of its own, so a softened share of it goes into the colour.
                albedo = half4(colour * sqrt(saturate(TreeLeafOcclusion(input.baked.r))), 1.0h);
                normal = half4(normalWS * 0.5 + 0.5, 1.0h);
            }
            ENDHLSL
        }
    }

    Fallback "Hidden/Universal Render Pipeline/FallbackError"
}
