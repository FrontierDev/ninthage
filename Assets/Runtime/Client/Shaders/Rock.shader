Shader "Ninth Age/Rock"
{
    // Boulders and rock formations from the Tree Studio. The meshes are simple (180 to 900 triangles close up); RockSurface.hlsl draws
    // their chips, beds and cracks, wears the local rock's own Rock face material, and lets the ground climb onto their foot.
    // Which rock and which ground is looked up at the middle of the object, from the maps of the tile it stands on (TerrainRock binds
    // them). Do not batch these objects statically, because their middle would be lost.
    // COLOR = open to the sky, edge, height, grain (RockMeshData).
    Properties
    {
        [NoScaleOffset] _RockRelief("Relief pictures", 2DArray) = "" {}
        [IntRange] _Picture("Picture (0 weathered, 1 layered, 2 cracked)", Range(0, 2)) = 0
        _Overgrown("Overgrown", Range(0, 1)) = 0.3
        // Palette ids to wear where there is no tile to ask, as in the Tree Studio's view; ground -1 = none.
        [HideInInspector] _RockMaterial("Rock", Float) = 0
        [HideInInspector] _GroundMaterial("Ground", Float) = -1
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
            #pragma vertex RockVertex
            #pragma fragment RockFragment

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

            CBUFFER_START(UnityPerMaterial)
                float _Picture;
                float _Overgrown;
                float _RockMaterial;
                float _GroundMaterial;
            CBUFFER_END

            struct RockAttributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float4 baked : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct RockVaryings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float4 baked : TEXCOORD2;
                nointerpolation uint2 materials : TEXCOORD3;   // rock, ground (palette ids)
                float fogFactor : TEXCOORD4;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            // The palette ids a rock wears: the local rock's Rock face (else Scree) material from the tile's ID map, and the
            // strongest ground material under its middle from the control map.
            uint2 NARockMaterials()
            {
                if (_NATileIDOrigin.w <= 0.0) return uint2((uint)_RockMaterial, _GroundMaterial < 0.0 ? NA_RULE_MISSING : (uint)_GroundMaterial);
                float3 middle = TransformObjectToWorld(float3(0.0, 0.0, 0.0)) + _NAWorldOffset.xyz;
                int2 cell = (int2)round((middle.xz - _NATileIDOrigin.xy) / _NATileIDOrigin.z);
                uint rock = NARuleStoneMaterial(middle, NADecodeRuleIDs(NALoadTileIDs(cell)));
                uint ground = _NATileControlParams.w > 0.0 ? NAControlLookup(middle.xz).materials[0] : NA_RULE_MISSING;
                if (rock == NA_RULE_MISSING) rock = ground == NA_RULE_MISSING ? 0u : ground;
                return uint2(rock, ground);
            }

            RockVaryings RockVertex(RockAttributes input)
            {
                RockVaryings output = (RockVaryings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
                output.positionCS = TransformWorldToHClip(output.positionWS);
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                output.baked = input.baked;
                output.materials = NARockMaterials();
                output.fogFactor = ComputeFogFactor(output.positionCS.z);
                return output;
            }

            half4 RockFragment(RockVaryings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
            #if defined(LOD_FADE_CROSSFADE)
                LODFadeCrossFade(input.positionCS);
            #endif
                NARock rock;
                rock.positionWS = input.positionWS;
                rock.normalWS = input.normalWS;
                rock.baked = input.baked;
                rock.rock = input.materials.x;
                rock.ground = input.materials.y;
                rock.picture = round(_Picture);
                rock.overgrown = _Overgrown;
                NATerrainArraySurface surface = NARockSurface(rock, _MainLightPosition.xyz);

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
                float4 wet = NAWeatherWet(input.positionWS, surface.normalWS, 0.45, surface.albedo, surface.smoothness);
                surface.albedo = (half3)wet.rgb;
                surface.smoothness = (half)wet.a;
                inputData.bakedGI *= (half)NAWeatherSkyLightScale(input.positionWS);

                half4 colour = UniversalFragmentPBR(inputData, surface.albedo, surface.metallic, half3(0.0h, 0.0h, 0.0h),
                    surface.smoothness, surface.occlusion, half3(0.0h, 0.0h, 0.0h), 1.0h);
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

        // Geometric normals to _CameraNormalsTexture, so SSAO darkens the gaps between rocks.
        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }

            ZWrite On
            Cull Back

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex RockDepthNormalsVertex
            #pragma fragment RockDepthNormalsFragment
            #pragma multi_compile_instancing
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #pragma multi_compile _ LOD_FADE_CROSSFADE

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #if defined(LOD_FADE_CROSSFADE)
                #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/LODCrossFade.hlsl"
            #endif

            struct RockDepthAttributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct RockDepthVaryings
            {
                float4 positionCS : SV_POSITION;
                float3 normalWS : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            RockDepthVaryings RockDepthNormalsVertex(RockDepthAttributes input)
            {
                RockDepthVaryings output = (RockDepthVaryings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                return output;
            }

            half4 RockDepthNormalsFragment(RockDepthVaryings input) : SV_Target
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

        // Albedo and normal for the far impostor bake (FarObjectsBake), drawn only by the bake, never by a camera. The
        // bake clears the tile maps, so the rock wears its own _RockMaterial.
        Pass
        {
            Name "FarCapture"
            Tags { "LightMode" = "FarCapture" }
            Cull Back
            ZWrite On

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex RockVertex
            #pragma fragment RockFarCaptureFragment

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #define NA_ARRAY_MESH
            #include "TerrainArraySurface.hlsl"
            #include "RockSurface.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float _Picture;
                float _Overgrown;
                float _RockMaterial;
                float _GroundMaterial;
            CBUFFER_END

            struct RockAttributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float4 baked : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct RockVaryings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float4 baked : TEXCOORD2;
                nointerpolation uint2 materials : TEXCOORD3;   // rock, ground (palette ids)
                float fogFactor : TEXCOORD4;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            // The palette ids a rock wears: the local rock's Rock face (else Scree) material from the tile's ID map, and the
            // strongest ground material under its middle from the control map.
            uint2 NARockMaterials()
            {
                if (_NATileIDOrigin.w <= 0.0) return uint2((uint)_RockMaterial, _GroundMaterial < 0.0 ? NA_RULE_MISSING : (uint)_GroundMaterial);
                float3 middle = TransformObjectToWorld(float3(0.0, 0.0, 0.0)) + _NAWorldOffset.xyz;
                int2 cell = (int2)round((middle.xz - _NATileIDOrigin.xy) / _NATileIDOrigin.z);
                uint rock = NARuleStoneMaterial(middle, NADecodeRuleIDs(NALoadTileIDs(cell)));
                uint ground = _NATileControlParams.w > 0.0 ? NAControlLookup(middle.xz).materials[0] : NA_RULE_MISSING;
                if (rock == NA_RULE_MISSING) rock = ground == NA_RULE_MISSING ? 0u : ground;
                return uint2(rock, ground);
            }

            RockVaryings RockVertex(RockAttributes input)
            {
                RockVaryings output = (RockVaryings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
                output.positionCS = TransformWorldToHClip(output.positionWS);
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                output.baked = input.baked;
                output.materials = NARockMaterials();
                output.fogFactor = ComputeFogFactor(output.positionCS.z);
                return output;
            }

            void RockFarCaptureFragment(RockVaryings input, out half4 albedo : SV_Target0, out half4 normal : SV_Target1)
            {
                NARock rock;
                rock.positionWS = input.positionWS;
                rock.normalWS = input.normalWS;
                rock.baked = input.baked;
                rock.rock = input.materials.x;
                rock.ground = input.materials.y;
                rock.picture = round(_Picture);
                rock.overgrown = _Overgrown;
                // Sun straight above, so the relief's own shadows don't fall one way in every view.
                NATerrainArraySurface surface = NARockSurface(rock, float3(0.0, 1.0, 0.0));
                albedo = half4(surface.albedo * sqrt(saturate(surface.occlusion)), 1.0h);
                normal = half4(normalize(surface.normalWS) * 0.5 + 0.5, 1.0h);
            }
            ENDHLSL
        }
    }

    Fallback "Hidden/Universal Render Pipeline/FallbackError"
}
