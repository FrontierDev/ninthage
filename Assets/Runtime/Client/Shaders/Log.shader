Shader "Ninth Age/Log"
{
    // Logs, stumps and piles from the Tree Studio. The meshes are simple (60 to 1,000 triangles close up); LogSurface.hlsl draws their bark,
    // grain, rings and moss, and lets the ground they lie on climb onto them.
    // Which ground is looked up at the middle of the object, from the maps of the tile it stands on (TerrainRock binds them). Do not
    // batch these objects statically, because their middle would be lost.
    // UV = pictures, COLOR = open to the sky, bark lost, part, metres in a picture (LogMeshData).
    Properties
    {
        [NoScaleOffset] _WoodRelief("Wood pictures", 2DArray) = "" {}
        [IntRange] _Bark("Bark (0 furrowed, 1 plated, 2 none)", Range(0, 2)) = 0
        _BarkDark("Furrows", Color) = (0.2, 0.16, 0.14, 1)
        _BarkLight("Ridges", Color) = (0.48, 0.42, 0.35, 1)
        _WoodColor("Wood", Color) = (0.61, 0.52, 0.38, 1)
        _MossColor("Moss", Color) = (0.37, 0.44, 0.19, 1)
        _FungusColor("Fungus", Color) = (0.75, 0.55, 0.33, 1)
        _GlowColor("Glow", Color) = (1, 0.75, 0.44, 1)
        _BarkLost("Bark lost", Range(0, 1)) = 0.25
        _Mossy("Mossy", Range(0, 1)) = 0.5
        _CrackGlow("Glow of the cracks", Range(0, 4)) = 0
        _FungusGlow("Glow of the fungus", Range(0, 4)) = 0
        // Palette id of the ground to wear where there is no tile to ask, as in the Tree Studio's view; -1 = none.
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
            #pragma vertex LogVertex
            #pragma fragment LogFragment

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
            #include "LogSurface.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _BarkDark, _BarkLight, _WoodColor, _MossColor, _FungusColor, _GlowColor;
                float _Bark, _BarkLost, _Mossy, _CrackGlow, _FungusGlow;
                float _GroundMaterial;
            CBUFFER_END

            struct LogAttributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float4 tangentOS : TANGENT;
                float2 uv : TEXCOORD0;                         // in sixteenths of what it counts
                float4 baked : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct LogVaryings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float4 tangentWS : TEXCOORD2;
                float4 baked : TEXCOORD3;
                float3 uvFog : TEXCOORD4;
                nointerpolation uint ground : TEXCOORD5;       // palette id
                UNITY_VERTEX_OUTPUT_STEREO
            };

            // The strongest ground material under its middle, from the tile's control map.
            uint NALogGround()
            {
                if (_NATileControlParams.w <= 0.0) return _GroundMaterial < 0.0 ? NA_RULE_MISSING : (uint)_GroundMaterial;
                return NAControlLookup((TransformObjectToWorld(float3(0.0, 0.0, 0.0)) + _NAWorldOffset.xyz).xz).materials[0];
            }

            LogVaryings LogVertex(LogAttributes input)
            {
                LogVaryings output = (LogVaryings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
                output.positionCS = TransformWorldToHClip(output.positionWS);
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                output.tangentWS = float4(TransformObjectToWorldDir(input.tangentOS.xyz), input.tangentOS.w);
                output.baked = input.baked;
                output.uvFog = float3(input.uv * 16.0, ComputeFogFactor(output.positionCS.z));   // 16 = LogMeshData.MOST_PICTURES
                output.ground = NALogGround();
                return output;
            }

            half4 LogFragment(LogVaryings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
            #if defined(LOD_FADE_CROSSFADE)
                LODFadeCrossFade(input.positionCS);
            #endif
                NALog wood;
                wood.positionWS = input.positionWS;
                wood.normalWS = input.normalWS;
                wood.tangentWS = input.tangentWS;
                wood.uv = input.uvFog.xy;
                wood.baked = input.baked;
                wood.ground = input.ground;
                wood.bark = round(_Bark);
                wood.barkLost = _BarkLost;
                wood.mossy = _Mossy;
                wood.barkDark = _BarkDark.rgb;
                wood.barkLight = _BarkLight.rgb;
                wood.wood = _WoodColor.rgb;
                wood.moss = _MossColor.rgb;
                wood.fungus = _FungusColor.rgb;
                wood.glow = _GlowColor.rgb;
                wood.crackGlow = _CrackGlow;
                wood.fungusGlow = _FungusGlow;
                float3 glow;
                NATerrainArraySurface surface = NALogSurface(wood, _MainLightPosition.xyz, glow);

                InputData inputData = (InputData)0;
                inputData.positionWS = input.positionWS;
                inputData.positionCS = input.positionCS;
                inputData.normalWS = surface.normalWS;
                inputData.viewDirectionWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
                inputData.shadowCoord = TransformWorldToShadowCoord(input.positionWS);
                inputData.fogCoord = input.uvFog.z;
                inputData.bakedGI = SampleSH(surface.normalWS);
                inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);
                inputData.shadowMask = half4(1.0h, 1.0h, 1.0h, 1.0h);
                // Rain darkens and glosses it; under the low cloud the sky light is the deck's.
                float4 wet = NAWeatherWet(input.positionWS, surface.normalWS, 0.8, surface.albedo, surface.smoothness);
                surface.albedo = (half3)wet.rgb;
                surface.smoothness = (half)wet.a;
                inputData.bakedGI *= (half)NAWeatherSkyLightScale(input.positionWS);

                half4 colour = UniversalFragmentPBR(inputData, surface.albedo, surface.metallic, half3(0.0h, 0.0h, 0.0h),
                    surface.smoothness, surface.occlusion, (half3)glow, 1.0h);
                colour.rgb = MixFog(colour.rgb, input.uvFog.z);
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

        // Geometric normals to _CameraNormalsTexture, so SSAO darkens the gaps between logs.
        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }

            ZWrite On
            Cull Back

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex LogDepthNormalsVertex
            #pragma fragment LogDepthNormalsFragment
            #pragma multi_compile_instancing
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #pragma multi_compile _ LOD_FADE_CROSSFADE

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #if defined(LOD_FADE_CROSSFADE)
                #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/LODCrossFade.hlsl"
            #endif

            struct LogDepthAttributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct LogDepthVaryings
            {
                float4 positionCS : SV_POSITION;
                float3 normalWS : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            LogDepthVaryings LogDepthNormalsVertex(LogDepthAttributes input)
            {
                LogDepthVaryings output = (LogDepthVaryings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                return output;
            }

            half4 LogDepthNormalsFragment(LogDepthVaryings input) : SV_Target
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
    }

    Fallback "Hidden/Universal Render Pipeline/FallbackError"
}
