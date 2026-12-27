Shader "Ninth Age/Masonry"
{
    // Stonework on simple meshes, such as bridges (RoadBridges): every stone, joint and bump is worked out for each pixel, in
    // RoadMasonry.hlsl. The tile's maps come with the property block TerrainTilePaint binds. What the mesh gives is described there
    // at NAMasonry: UV0 = place in the picture, metres it covers; UV1 = picture, relief, overgrown, loss; UV2 = metres above the
    // ground and the water, earth; UV3 = the middle of the bridge (terrain-local X, Z).
    Properties
    {
        [NoScaleOffset] _Masonry("Pictures of stonework", 2DArray) = "" {}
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
            #pragma vertex MasonryVertex
            #pragma fragment MasonryFragment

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
            #define NA_PAINTED_ONLY   // tiles with roads are always painted: without the rules this compiles many times faster
            #include "TerrainArraySurface.hlsl"

            #include "TerrainRoad.hlsl"
            #include "TerrainRoadStone.hlsl"
            #include "RoadMasonry.hlsl"

            struct MasonryAttributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float4 tangentOS : TANGENT;
                float4 place : TEXCOORD0;
                float4 stones : TEXCOORD1;
                float3 soils : TEXCOORD2;
                float2 middle : TEXCOORD3;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct MasonryVaryings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float4 tangentWS : TEXCOORD2;
                float2 place : TEXCOORD3;
                nointerpolation float2 size : TEXCOORD4;
                nointerpolation float4 stones : TEXCOORD5;
                float3 soils : TEXCOORD6;
                nointerpolation uint2 materials : TEXCOORD7;   // rock, earth (palette ids)
                float fogFactor : TEXCOORD8;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            MasonryVaryings MasonryVertex(MasonryAttributes input)
            {
                MasonryVaryings output = (MasonryVaryings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
                output.positionCS = TransformWorldToHClip(output.positionWS);
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                output.tangentWS = float4(TransformObjectToWorldDir(input.tangentOS.xyz), input.tangentOS.w);
                output.place = input.place.xy;
                output.size = input.place.zw;
                output.stones = input.stones;
                output.soils = input.soils;
                // One rock for the whole bridge: that at its middle, at the height of the water.
                output.materials = NARoadStoneMaterials(input.middle, output.positionWS.y - input.soils.y, 0.0);
                output.fogFactor = ComputeFogFactor(output.positionCS.z);
                return output;
            }

            half4 MasonryFragment(MasonryVaryings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
            #if defined(LOD_FADE_CROSSFADE)
                LODFadeCrossFade(input.positionCS);
            #endif
                float3 n = normalize(input.normalWS);
                float3 t = normalize(input.tangentWS.xyz - n * dot(input.tangentWS.xyz, n));
                float3 b = cross(n, t) * input.tangentWS.w;
                NAMasonry masonry;
                masonry.place = input.place;
                masonry.size = input.size;
                masonry.picture = input.stones.x;
                masonry.relief = input.stones.y;
                masonry.overgrown = input.stones.z;
                masonry.loss = input.stones.w;
                masonry.ground = input.soils.x;
                masonry.water = input.soils.y;
                masonry.earth = input.soils.z;
                NATerrainArraySurface surface = NAMasonrySurface(input.materials, masonry, input.positionWS, n, t, b, _MainLightPosition.xyz);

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

                half4 colour = UniversalFragmentPBR(inputData, surface.albedo, surface.metallic, half3(0.0h, 0.0h, 0.0h),
                    surface.smoothness, surface.occlusion, half3(0.0h, 0.0h, 0.0h), 1.0h);
                colour.rgb = MixFog(colour.rgb, input.fogFactor);
                return half4(colour.rgb, 1.0h);
            }
            ENDHLSL
        }

        UsePass "Ninth Age/Road Stone/SHADOWCASTER"
        UsePass "Ninth Age/Road Stone/DEPTHONLY"
        UsePass "Ninth Age/Road Stone/DEPTHNORMALS"
    }

    Fallback "Hidden/Universal Render Pipeline/FallbackError"
}
