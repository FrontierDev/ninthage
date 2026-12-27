Shader "Ninth Age/Road Deck"
{
    // The road on a bridge (RoadBridges), drawn by the terrain's own code, so that it looks the same as the road before and after it.
    // The tile's maps come with the property block TerrainTilePaint binds. Tangent = which way is left of the road; UV0 = metres left of
    // its middle, half its width, half its gauge, what it is made of; UV1 = its wear; UV2 = metres to the bank whose plants grow on it.
    Properties
    {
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
            #pragma vertex DeckVertex
            #pragma fragment DeckFragment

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
            #define NA_ROAD_DECK
            #define NA_PAINTED_ONLY   // tiles with roads are always painted: without the rules this compiles many times faster
            #include "TerrainArraySurface.hlsl"

            struct DeckAttributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float4 left : TANGENT;
                float4 place : TEXCOORD0;
                float4 wear : TEXCOORD1;
                float3 bank : TEXCOORD2;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct DeckVaryings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float4 place : TEXCOORD2;
                float4 wear : TEXCOORD3;
                float4 leftAndBank : TEXCOORD4;
                float fogFactor : TEXCOORD5;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            DeckVaryings DeckVertex(DeckAttributes input)
            {
                DeckVaryings output = (DeckVaryings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
                output.positionCS = TransformWorldToHClip(output.positionWS);
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                output.place = input.place;
                output.wear = input.wear;
                output.leftAndBank = float4(input.left.xz, input.bank.xy);
                output.fogFactor = ComputeFogFactor(output.positionCS.z);
                return output;
            }

            half4 DeckFragment(DeckVaryings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
            #if defined(LOD_FADE_CROSSFADE)
                LODFadeCrossFade(input.positionCS);
            #endif
                NARoadDeckXZ = input.positionWS.xz + _NAWorldOffset.xz;
                NARoadDeckAside = input.place.x;
                NARoadDeckLeft = normalize(input.leftAndBank.xy);
                NARoadDeckRoad = input.place.yzw;
                NARoadDeckWear = input.wear;
                NATerrainArraySurface surface = NASampleArraySurface(input.positionWS, normalize(input.normalWS), true, input.leftAndBank.zw, 0.0);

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
